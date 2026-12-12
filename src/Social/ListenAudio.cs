using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Concentus;
using Concentus.Enums;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Resona.Models;
using Resona.Services;

namespace Resona.Social;

// =====================================================================================================================
// Systeme audio DEDIE a "Ecoute a deux". Totalement independant d'AudioEngineService : le moteur global n'est pas modifie.
// On ne reutilise que des briques publiques existantes (SafeAudioReader, OpusSampleProvider, AudioOutputConfig).
// =====================================================================================================================

/// <summary>Horloge monotone locale en millisecondes (base commune de toute la synchro).</summary>
public static class ListenClock
{
    private static readonly long T0 = Stopwatch.GetTimestamp();
    public static double NowMs => (Stopwatch.GetTimestamp() - T0) * 1000.0 / Stopwatch.Frequency;
}

/// <summary>Estimation du decalage d'horloge avec le pair (type NTP) : remote = local + OffsetMs.</summary>
public sealed class ClockSync
{
    public double OffsetMs { get; private set; }
    public double RttMs { get; private set; } = double.NaN;
    public int Samples { get; private set; }
    private double _bestRtt = double.MaxValue;

    public void AddSample(double t0Local, double t1Remote, double t2Local)
    {
        if (_fixed) return;
        double rtt = t2Local - t0Local;
        if (rtt < 0) return;
        double off = t1Remote - (t0Local + rtt / 2.0);
        // On privilegie les echantillons au RTT minimal (moins de gigue asymetrique).
        if (Samples == 0) OffsetMs = off;
        else if (rtt <= _bestRtt * 1.25 + 2.0)
        {
            // Convergence rapide au debut (pings tous les 250 ms), puis lissage fort : le decalage ne saute plus a chaque ping (toutes les 2 s).
            double a = Samples < 12 ? 0.3 : 0.1;
            OffsetMs += (off - OffsetMs) * a;
        }
        else if (_bestRtt < double.MaxValue) _bestRtt *= 1.01;   // le meilleur RTT s'assouplit lentement si le trajet reseau change
        _bestRtt = Math.Min(_bestRtt, rtt);
        RttMs = rtt;
        Samples++;
    }

    /// <summary>Horloge assez stable pour caler un flux : une poignee d'echantillons de ping (les premiers, tres bruites, sont lisses par les suivants).</summary>
    public bool IsSettled => Samples >= 8;

    public void Reset() { _fixed = false; OffsetMs = 0; RttMs = double.NaN; Samples = 0; _bestRtt = double.MaxValue; }

    private bool _fixed;

    /// <summary>Horloge d'identite (cote hote : c'est LUI la reference de la session) : decalage nul, toujours consideree comme calee. Remise a zero par Reset.</summary>
    public void SetIdentity() { _fixed = true; OffsetMs = 0; RttMs = 0; Samples = 100; }
}

/// <summary>
/// Lecteur PCM "horodate" : chaque trame (20 ms, 48 kHz stereo) porte l'instant local auquel elle doit etre AUDIBLE.
/// Les trames en retard sont jetees, les trames en avance precedees de silence : les deux pairs restent alignes
/// tant que le delai de synchro depasse latence reseau + gigue.
///
/// Plusieurs "voies" (une par flux) peuvent coexister : c'est ce qui permet le fondu enchaine. Une voie qui demarre avec un fondu (BeginLane
/// avec fadeMs &gt; 0) entre en fondu (sin) a partir de son premier instant audible, pendant que la voie precedente sort (cos) : puissance
/// constante. Le calcul ne depend que des horodatages, donc il est identique chez les deux pairs.
/// </summary>
public sealed class TimedPcmPlayer : ISampleProvider
{
    private sealed class Frame { public double PlayAtMs; public float[] Pcm = Array.Empty<float>(); }

    private sealed class Lane
    {
        public int Sid;
        public double FadeMs;                       // > 0 : cette voie entre en fondu enchaine / en mix (la precedente sort) ; = duree du mix
        public int Beats;                           // > 0 : mix "DJ" cale sur les temps (sinon fondu equal-power)
        public double BeatMs;                       // duree d'un temps (ms de sortie)
        public DjCrossover? Xo;                     // separateur graves / aigus (mix cale)
        public double StartMs = double.MaxValue;    // instant audible de sa premiere trame
        public readonly Queue<Frame> Queue = new();
        public Frame? Cur;
        public int CurPos;
        public float Gain = float.NaN;              // gain de normalisation actuellement applique (NaN : pas encore pose)
    }

    private const double ToleranceMs = 40.0;
    private const double MsPerSample = 1000.0 / (48000.0 * 2.0);

    private readonly object _lock = new();
    private readonly List<Lane> _lanes = new();
    private float[] _scratch = new float[8192];
    private readonly Dictionary<int, float> _gains = new();   // flux -> gain de normalisation (lineaire), garde meme quand les voies sont videes

    /// <summary>Gain de normalisation d'un flux (en dB), calcule par celui qui le diffuse. Applique seulement si MA normalisation est activee.</summary>
    public void SetStreamGain(int sid, double gainDb)
    {
        if (!double.IsFinite(gainDb)) return;
        lock (_lock)
        {
            if (_gains.Count > 256) _gains.Clear();
            _gains[sid] = (float)Math.Pow(10.0, Math.Clamp(gainDb, -30.0, 30.0) / 20.0);
        }
    }

    private void ApplyNormalization(Lane lane, float[] pcm, int count, double emitMs)
    {
        // Ma cible de volume (parametres) s'ajoute au gain calcule par le diffuseur.
        float target = App.Settings?.Current?.NormalizationEnabled == true && _gains.TryGetValue(lane.Sid, out float g)
            ? g * (float)Math.Pow(10.0, NormalizationService.TargetOffsetDb / 20.0)
            : 1f;
        float from = lane.Gain;
        float to = target;
        if (float.IsNaN(from) || emitMs < lane.StartMs) from = target;   // pas encore audible : pose directement
        else
        {
            // Gain arrive en cours de son (analyse terminee apres le debut) : glissement d'environ 6 dB par seconde, sans saut de volume.
            float step = (float)Math.Pow(10.0, count * MsPerSample * 0.006 / 20.0);
            to = Math.Clamp(target, from / step, from * step);
        }
        lane.Gain = to;
        if (from == 1f && to == 1f) return;
        for (int i = 0; i < count; i++) pcm[i] *= from + (to - from) * i / count;
    }
    private readonly double _outputLatencyMs;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public int DroppedFrames { get; private set; }
    public int Underflows { get; private set; }
    /// <summary>Reglage fin (ms) ajoute a la latence de sortie supposee, pour compenser une carte son plus lente.</summary>
    public double CalibrationMs { get; set; }

    public TimedPcmPlayer(double outputLatencyMs = AudioOutputConfig.SharedLatencyMs) { _outputLatencyMs = outputLatencyMs; }

    public double BufferedMs
    {
        get
        {
            lock (_lock)
            {
                double total = 0;
                foreach (var l in _lanes) total += l.Queue.Count * 20.0 + (l.Cur != null ? (l.Cur.Pcm.Length - l.CurPos) * MsPerSample : 0);
                return total;
            }
        }
    }

    private Lane GetLane(int sid)
    {
        foreach (var l in _lanes) if (l.Sid == sid) return l;
        var lane = new Lane { Sid = sid };
        _lanes.Add(lane);
        return lane;
    }

    /// <summary>
    /// Declare (ou retrouve) la voie d'un flux. fadeMs &gt; 0 : elle demarre en fondu enchaine avec la voie precedente.
    /// beats &gt; 0 (et beatMs) : mix "DJ" cale sur les temps (aigus par marches, echange des basses) au lieu du fondu simple ; fadeMs = duree du mix.
    /// </summary>
    public void BeginLane(int sid, double fadeMs, int beats = 0, double beatMs = 0)
    {
        lock (_lock)
        {
            var lane = GetLane(sid);
            lane.FadeMs = Math.Max(0.0, fadeMs);
            lane.Beats = fadeMs > 0 && beats > 0 && beatMs > 0 ? beats : 0;
            lane.BeatMs = beatMs;
            if (lane.Beats > 0)
            {
                lane.Xo ??= new DjCrossover(200.0, 48000);
                int idx = _lanes.IndexOf(lane);
                if (idx > 0) _lanes[idx - 1].Xo ??= new DjCrossover(200.0, 48000);   // voie sortante : filtre chauffe avant le mix
            }
        }
    }

    public void Enqueue(int sid, double playAtLocalMs, float[] pcm)
    {
        lock (_lock)
        {
            var lane = GetLane(sid);
            if (playAtLocalMs < lane.StartMs) lane.StartMs = playAtLocalMs;
            lane.Queue.Enqueue(new Frame { PlayAtMs = playAtLocalMs, Pcm = pcm });
        }
    }

    public void Flush()
    {
        lock (_lock) _lanes.Clear();
    }

    /// <summary>Vide toutes les voies SAUF celle du flux indique : ses premieres trames ont pu arriver avant le message "play" (canaux independants) et ne doivent pas etre jetees.</summary>
    public void FlushExcept(int keepSid)
    {
        lock (_lock) _lanes.RemoveAll(l => l.Sid != keepSid);
    }

    /// <summary>Retire les voies terminees : videes (queue de fin de son) ou deja entierement sorties du fondu.</summary>
    private void PruneLanes(double emitMs)
    {
        for (int i = _lanes.Count - 2; i >= 0; i--)
        {
            var lane = _lanes[i];
            var next = _lanes[i + 1];
            bool drained = lane.Queue.Count == 0 && lane.Cur == null;
            bool faded = next.FadeMs > 0 && next.StartMs < double.MaxValue && emitMs > next.StartMs + next.FadeMs;
            if (drained || faded) _lanes.RemoveAt(i);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_lock)
        {
            double emitMs = ListenClock.NowMs + _outputLatencyMs + CalibrationMs;
            PruneLanes(emitMs);
            // NAudio (SampleToWaveProvider) passe ici un byte[] deguise en float[] : Array.Clear / Array.Copy y sont faux ou levent
            // ArrayTypeMismatchException. Les Span<float> ecrivent bien des floats a l'emplacement voulu.
            var outSpan = buffer.AsSpan(offset, count);
            if (_lanes.Count == 0) { Underflows++; outSpan.Clear(); return count; }
            if (_scratch.Length < count) _scratch = new float[count];

            for (int li = 0; li < _lanes.Count; li++)
            {
                var lane = _lanes[li];
                bool isLast = li == _lanes.Count - 1;
                Lane? next = isLast ? null : _lanes[li + 1];
                FillLane(lane, _scratch, count, emitMs, isLast);
                ApplyNormalization(lane, _scratch, count, emitMs);
                ApplyFade(lane, next, _scratch, count, emitMs);
                if (li == 0) _scratch.AsSpan(0, count).CopyTo(outSpan);
                else for (int i = 0; i < count; i++) outSpan[i] += _scratch[i];
            }
        }
        return count;   // flux continu : le silence remplace les trous
    }

    private void FillLane(Lane lane, float[] dest, int count, double emitMs, bool isLast)
    {
        int written = 0;
        while (written < count)
        {
            if (lane.Cur == null)
            {
                if (lane.Queue.Count == 0) { if (isLast) Underflows++; break; }
                var head = lane.Queue.Peek();
                double err = head.PlayAtMs - (emitMs + written * MsPerSample);
                if (err > ToleranceMs)
                {
                    // Trame en avance : silence jusqu'a son instant (entier de frames stereo).
                    int silence = (int)Math.Min(count - written, err / MsPerSample);
                    silence &= ~1;
                    if (silence <= 0) silence = Math.Min(2, count - written);
                    dest.AsSpan(written, silence).Clear();
                    written += silence;
                    continue;
                }
                if (err < -ToleranceMs) { lane.Queue.Dequeue(); DroppedFrames++; continue; }
                lane.Cur = lane.Queue.Dequeue();
                lane.CurPos = 0;
            }
            int n = Math.Min(count - written, lane.Cur.Pcm.Length - lane.CurPos);
            lane.Cur.Pcm.AsSpan(lane.CurPos, n).CopyTo(dest.AsSpan(written, n));
            lane.CurPos += n;
            written += n;
            if (lane.CurPos >= lane.Cur.Pcm.Length) lane.Cur = null;
        }
        if (written < count) dest.AsSpan(written, count - written).Clear();
    }

    // ---- Mix cale sur les temps (copie de DjMixerEngine : memes gains par bande) ----------------------------------------------

    private static float Smooth(double x)
    {
        x = Math.Clamp(x, 0.0, 1.0);
        return (float)(x * x * (3 - 2 * x));
    }

    /// <summary>Nombre de marches (une par temps entier dans [from, to]) deja franchies a la position u (en temps) ; chaque marche monte en 0,05 temps.</summary>
    private static double Stair(double u, int from, int to)
    {
        const double W = 0.05;
        int last = (int)Math.Floor(u);
        double n = Math.Clamp(last, from - 1, to) - (from - 1);
        int nx = last + 1;
        if (nx >= from && nx <= to && nx - u < W) n += Smooth((u - (nx - W)) / W);
        return n;
    }

    /// <summary>Gains par bande du mix cale (u = position en temps, K = nombre de temps, K/2 = temps du "drop" ou les basses s'echangent).</summary>
    private static void BeatGains(double u, int K, out float aLow, out float aHigh, out float bLow, out float bHigh)
    {
        int h = K / 2;
        const double WS = 0.03;
        double bH = Stair(u, 0, h) / (h + 1);
        double bL = Smooth((u - (h - WS)) / WS);
        double down = Stair(u, h, K - 1) / (h + 1);
        double fin = Smooth((u - (K - 0.5)) / 0.5) / (h + 1);
        double aH = (1 - 0.3 * bH) * (1 - down - fin);
        aLow = (float)(1 - bL);
        aHigh = (float)Math.Max(0, aH);
        bLow = (float)bL;
        bHigh = (float)bH;
    }

    /// <summary>Enveloppe du mix : fondu equal-power (puissance constante) ou mix cale sur les temps, entree de cette voie / sortie quand la suivante demarre.</summary>
    private static void ApplyFade(Lane lane, Lane? next, float[] dest, int count, double emitMs)
    {
        bool fin = lane.FadeMs > 0 && lane.StartMs < double.MaxValue;
        bool fout = next != null && next.FadeMs > 0;
        bool outStarted = fout && next!.StartMs < double.MaxValue;
        bool beatOut = fout && next!.Beats > 0 && lane.Xo != null;
        bool beatIn = !beatOut && fin && lane.Beats > 0 && lane.Xo != null;

        if (beatOut)
        {
            var xo = lane.Xo!;
            double s0 = next!.StartMs;
            for (int i = 0; i + 1 < count; i += 2)
            {
                double t = emitMs + i * MsPerSample;
                xo.Process(dest[i], dest[i + 1], out float lL, out float lR, out float hL, out float hR);
                if (t < s0) continue;                       // avant le mix : on chauffe seulement le filtre, le son passe tel quel
                BeatGains((t - s0) / next.BeatMs, next.Beats, out float aLow, out float aHigh, out _, out _);
                dest[i] = lL * aLow + hL * aHigh;
                dest[i + 1] = lR * aLow + hR * aHigh;
            }
            return;
        }
        if (beatIn)
        {
            var xo = lane.Xo!;
            double s0 = lane.StartMs, end = s0 + lane.FadeMs;
            if (emitMs >= end) return;
            for (int i = 0; i + 1 < count; i += 2)
            {
                double t = emitMs + i * MsPerSample;
                if (t >= end) break;
                xo.Process(dest[i], dest[i + 1], out float lL, out float lR, out float hL, out float hR);
                if (t < s0) continue;
                BeatGains((t - s0) / lane.BeatMs, lane.Beats, out _, out _, out float bLow, out float bHigh);
                dest[i] = lL * bLow + hL * bHigh;
                dest[i + 1] = lR * bLow + hR * bHigh;
            }
            return;
        }

        if (!fin && !outStarted) return;
        double blockEnd = emitMs + count * MsPerSample;
        bool inActive = fin && emitMs < lane.StartMs + lane.FadeMs && blockEnd > lane.StartMs;
        bool outActive = outStarted && blockEnd > next!.StartMs;
        if (!inActive && !outActive) return;
        for (int i = 0; i + 1 < count; i += 2)
        {
            double t = emitMs + i * MsPerSample;
            double g = 1.0;
            if (fin)
            {
                double p = (t - lane.StartMs) / lane.FadeMs;
                if (p < 1.0) g *= Math.Sin(Math.Max(0.0, p) * Math.PI / 2.0);
            }
            if (outStarted)
            {
                double p = (t - next!.StartMs) / next.FadeMs;
                if (p >= 1.0) g = 0.0;
                else if (p > 0.0) g *= Math.Cos(p * Math.PI / 2.0);
            }
            float gf = (float)g;
            dest[i] *= gf;
            dest[i + 1] *= gf;
        }
    }
}

/// <summary>Mesure le niveau RMS du dernier bloc lu (en fin de chaine, apres volume / egaliseur / limiteur) sans rien modifier au signal.</summary>
public sealed class ListenRmsMeter : ISampleProvider
{
    private readonly ISampleProvider _src;
    private float _level;

    public ListenRmsMeter(ISampleProvider src) { _src = src; }

    public WaveFormat WaveFormat => _src.WaveFormat;
    public float Level => Volatile.Read(ref _level);

    public int Read(float[] buffer, int offset, int count)
    {
        int n = _src.Read(buffer, offset, count);
        if (n > 0)
        {
            // Acces par index (comme SafetyLimiterSampleProvider) : le buffer peut etre un byte[] deguise en float[] par NAudio.
            double sum = 0;
            for (int i = 0; i < n; i++) { float v = buffer[offset + i]; sum += v * v; }
            Volatile.Write(ref _level, (float)Math.Sqrt(sum / n));
        }
        return n;
    }
}

/// <summary>Sortie WASAPI propre a l'ecoute a deux (le moteur audio principal n'est pas touche).</summary>
public sealed class ListenOutput : IDisposable
{
    private readonly VolumeSampleProvider _vol;
    private readonly EqualizerSampleProvider _eq;
    private readonly ISampleProvider _final;
    private readonly ListenRmsMeter _meter;
    private WasapiOut? _out;

    public TimedPcmPlayer Player { get; } = new();

    /// <summary>Niveau RMS (0..1) du dernier bloc envoye a la carte son : sert aux barres animees des listes de sons.</summary>
    public float CurrentRms => _meter.Level;

    public float Volume
    {
        get => _vol.Volume;
        set => _vol.Volume = Math.Clamp(value, 0f, 1f);
    }

    public bool IsRunning => _out != null;

    public ListenOutput()
    {
        _vol = new VolumeSampleProvider(Player) { Volume = 1f };
        // Meme chaine que le lecteur principal (volume -> ducking -> egaliseur -> limiteur) : ces traitements restent propres a chaque utilisateur.
        DuckingService.EnsureStarted();
        _eq = new EqualizerSampleProvider(new DuckingSampleProvider(_vol));
        _final = _meter = new ListenRmsMeter(new SafetyLimiterSampleProvider(new CrossfeedSampleProvider(_eq)));
        RefreshEqualizer();
    }

    /// <summary>Relit l'egaliseur de l'utilisateur (active + 10 bandes) depuis ses reglages.</summary>
    public void RefreshEqualizer()
    {
        try
        {
            var cfg = App.Settings?.Current;
            if (cfg == null) return;
            _eq.SetEnabled(cfg.EqualizerEnabled);
            if (cfg.EqualizerEnabled)
            {
                var bands = cfg.EqualizerBands;
                for (int i = 0; i < bands.Length && i < 10; i++) _eq.SetBand(i, (float)bands[i]);
            }
        }
        catch { }
    }

    public void SetEqualizerEnabled(bool enabled) { try { _eq.SetEnabled(enabled); } catch { } }
    public void SetEqualizerBand(int index, float gainDb) { try { _eq.SetBand(index, gainDb); } catch { } }

    public void Start()
    {
        lock (_devLock)
        {
            if (_out != null) return;
            _wantRunning = true;
            try { _out = CreateAndPlay(); }
            catch (Exception ex)
            {
                _wantRunning = false;
                LogService.Write("Listen", ex, "Demarrage de la sortie audio");
                throw;
            }
        }
        RegisterDeviceWatcher();
    }

    public void Stop()
    {
        WasapiOut? o;
        lock (_devLock)
        {
            _wantRunning = false;
            o = _out;
            _out = null;
        }
        Interlocked.Increment(ref _restartToken);   // annule une relance en attente
        UnregisterDeviceWatcher();
        if (o != null)
        {
            try { o.Stop(); } catch { }
            try { o.Dispose(); } catch { }
        }
        Player.Flush();
    }

    public void Dispose() => Stop();

    // ---- Suivi du peripherique de sortie Windows ----------------------------------------------------------------------------
    // Une sortie WASAPI reste liee au peripherique qui etait par defaut a sa creation : si l'utilisateur change de peripherique par defaut
    // (casque branche, enceintes Bluetooth...) ou si le peripherique disparait, le son restait sur l'ancien (ou s'arretait). La sortie est donc
    // relancee sur le peripherique par defaut actuel. Le lecteur horodate (Player) n'est pas touche : il garde sa ligne de temps commune avec
    // l'ami, seule la fraction de seconde de la bascule est perdue de notre cote.

    private readonly object _devLock = new();
    private volatile bool _wantRunning;
    private int _restartToken;
    private MMDeviceEnumerator? _enumerator;
    private DeviceNotificationClient? _notify;

    private WasapiOut CreateAndPlay()
    {
        var o = new WasapiOut(AudioClientShareMode.Shared, true, AudioOutputConfig.SharedLatencyMs);
        o.PlaybackStopped += (s, e) => OnOutputStopped(o, e);
        try
        {
            o.Init(_final);
            o.Play();
        }
        catch
        {
            try { o.Dispose(); } catch { }
            throw;
        }
        return o;
    }

    private void OnOutputStopped(WasapiOut o, StoppedEventArgs e)
    {
        LogService.Write("Listen", e.Exception != null ? "Sortie audio arretee : " + e.Exception : "Sortie audio arretee");
        // Arret NON voulu (peripherique retire ou invalide) : on repart sur le peripherique par defaut actuel.
        if (_wantRunning && ReferenceEquals(_out, o)) ScheduleRestart("arret inattendu de la sortie");
    }

    private void RegisterDeviceWatcher()
    {
        lock (_devLock)
        {
            if (_notify != null) return;
            try
            {
                var enumerator = new MMDeviceEnumerator();
                var client = new DeviceNotificationClient(this);
                enumerator.RegisterEndpointNotificationCallback(client);
                _enumerator = enumerator;
                _notify = client;
            }
            catch (Exception ex)
            {
                _enumerator = null;
                _notify = null;
                LogService.Write("Listen", ex, "Suivi des peripheriques audio");
            }
        }
    }

    private void UnregisterDeviceWatcher()
    {
        MMDeviceEnumerator? enumerator;
        DeviceNotificationClient? client;
        lock (_devLock)
        {
            enumerator = _enumerator;
            client = _notify;
            _enumerator = null;
            _notify = null;
        }
        if (enumerator == null) return;
        try { if (client != null) enumerator.UnregisterEndpointNotificationCallback(client); } catch { }
        try { (enumerator as IDisposable)?.Dispose(); } catch { }
    }

    /// <summary>Relance la sortie sur le peripherique par defaut actuel. Windows envoie plusieurs notifications pour un seul changement : on regroupe.</summary>
    private void ScheduleRestart(string reason)
    {
        if (!_wantRunning) return;
        int token = Interlocked.Increment(ref _restartToken);
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);
            if (token != Volatile.Read(ref _restartToken)) return;
            try { RestartOutput(reason); }
            catch (Exception ex) { LogService.Write("Listen", ex, "Suivi du peripherique audio"); }
        });
    }

    private void RestartOutput(string reason)
    {
        lock (_devLock)
        {
            if (!_wantRunning) return;
            var old = _out;
            _out = null;   // son eventuel "PlaybackStopped" est ignore (voir OnOutputStopped)
            if (old != null)
            {
                try { old.Stop(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }
        // Le nouveau peripherique peut mettre un instant a etre pret : quelques essais.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            lock (_devLock)
            {
                if (!_wantRunning || _out != null) return;
                try
                {
                    _out = CreateAndPlay();
                    LogService.Write("Listen", "Sortie audio relancee (" + reason + ")");
                    return;
                }
                catch (Exception ex) { LogService.Write("Listen", ex, "Relance de la sortie audio"); }
            }
            Thread.Sleep(400);
        }
    }

    private sealed class DeviceNotificationClient : NAudio.CoreAudioApi.Interfaces.IMMNotificationClient
    {
        private readonly ListenOutput _owner;
        public DeviceNotificationClient(ListenOutput owner) { _owner = owner; }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && (role == Role.Console || role == Role.Multimedia)) _owner.ScheduleRestart("changement du peripherique par defaut");
        }

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) { }
        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }
        public void OnPropertyValueChanged(string pwstrDeviceId, NAudio.CoreAudioApi.PropertyKey key) { }
    }
}

/// <summary>Format des paquets audio : 0xA1 | streamId(int32) | mediaMs(int32) | playAtHostMs(double) | octets Opus.</summary>
public static class ListenPacket
{
    public const byte Magic = 0xA1;
    public const int HeaderSize = 17;

    public static byte[] Build(int streamId, int mediaMs, double playAtHostMs, byte[] opus, int opusLen)
    {
        var p = new byte[HeaderSize + opusLen];
        p[0] = Magic;
        BitConverter.TryWriteBytes(p.AsSpan(1, 4), streamId);
        BitConverter.TryWriteBytes(p.AsSpan(5, 4), mediaMs);
        BitConverter.TryWriteBytes(p.AsSpan(9, 8), playAtHostMs);
        Buffer.BlockCopy(opus, 0, p, HeaderSize, opusLen);
        return p;
    }
}

/// <summary>
/// Plan d'un mix "DJ" cale sur les temps, calcule par le proprietaire du son ENTRANT (il analyse son propre fichier) : il demarre sur un temps de sa
/// grille (StartSec), eventuellement etire a la vitesse du son sortant, et sa premiere trame est audible pile sur un temps du son sortant (BaseMs).
/// </summary>
public sealed class ListenBeatPlan
{
    public double StartSec;     // position de depart dans le son entrant (un temps de sa grille, sur un vrai coup)
    public bool Stretch;        // etirement temporel pour caler son tempo sur celui du son sortant
    public double Rate;         // vitesse (1.0 = normale)
    public double BaseMs;       // instant LOCAL (ListenClock) auquel la 1re trame est audible = un temps du son sortant
    public int Beats;           // nombre de temps du mix
    public double BeatMs;       // duree d'un temps (ms de sortie)
    public double MixMs => Beats * BeatMs;
}

/// <summary>
/// Cote "streamer" : lit un fichier de la bibliotheque (lecture independante), l'encode en Opus par trames de 20 ms,
/// l'envoie au pair et joue la MEME trame localement avec le meme delai : les deux cotes entendent en meme temps.
/// Avec trimSilence (option commune de la session : saut des silences / mode soiree), le silence du debut est ignore et la fin utile du son
/// est mesuree : le son s'arrete des qu'elle est atteinte (et la fin utile est annoncee aux deux pairs pour declencher le fondu au bon moment).
/// Avec un ListenBeatPlan (mode soiree, mix cale sur les temps), la lecture passe par une platine du moteur DJ (DjDeck) : depart exact sur un temps,
/// etirement temporel, puis retour progressif a la vitesse normale apres le mix.
/// </summary>
public sealed class ListenStreamSender : IDisposable
{
    public const int FrameMs = 20;
    public const int FrameSamples = 960;     // par canal, a 48 kHz
    private const double LeadMs = 250.0;     // avance maximale de l'envoi sur le temps reel
    private const float SilenceThreshold = 0.003f;      // ~ -50 dBFS, comme SilenceTrimSampleProvider
    private const double MaxLeadingSkipMs = 60000.0;    // un son qui commence par plus d'une minute de silence est joue tel quel
    private const int StartRebaseFrames = 150;          // fenetre de debut de son (3 s) dans laquelle un retard de lecture decale la ligne de temps au lieu de jeter des trames
    private const double StartLagToleranceMs = 120.0;   // retard toléré (gigue normale du thread) avant de decaler la ligne de temps

    private readonly string _path;
    private readonly int _streamId;
    private readonly double _delayMs;
    private readonly int _bitrate;
    private readonly Action<byte[]> _send;
    private readonly Func<ulong> _buffered;
    private readonly Action<float[], double> _local;
    private readonly Action<long> _onFlush;      // deplacement : position visee (ms), annoncee a l'ami
    private readonly int _durMs;
    private readonly bool _trimSilence;
    private readonly Action<int>? _onEffectiveEnd;
    private readonly CancellationTokenSource _cts = new();

    private volatile bool _paused;
    private long _pendingSeekMs = -1;
    private double _segStartMediaMs;
    private double _baseMs;
    private int _frameIndex;
    private volatile bool _ended;
    private double _endLimitMs;          // > 0 : fin utile du son (silence final ignore)
    private bool _trimLeading;
    private double _leadSkippedMs;
    private ListenBeatPlan? _plan;
    private volatile bool _beatMode;     // lecture par DjDeck : la position se deduit des trames envoyees (horodatage), pas d'une formule lineaire
    private readonly object _ringLock = new();
    private readonly Queue<(double PlayAt, double Media)> _ring = new();

    public event Action? Ended;

    /// <summary>
    /// Condition d'attente avant d'envoyer la 1re trame (4 s max) : evite de caler le son sur une horloge pas encore convergee, ce qui faisait griller puis
    /// couper le debut d'un son lance juste apres la connexion (les horodatages bougeaient de dizaines de ms pendant les premieres secondes).
    /// </summary>
    public Func<bool>? StartGate { get; set; }

    /// <summary>Vrai si le flux s'est arrete sur une erreur (ou n'a rien pu lire) plutot qu'en arrivant a la fin du son.</summary>
    public bool Failed { get; private set; }

    public ListenStreamSender(string path, int streamId, double delayMs, int bitrate, Action<byte[]> send, Func<ulong> bufferedAmount,
                              Action<float[], double> localFrame, Action<long> onFlush, int durMs = 0, bool trimSilence = false, Action<int>? onEffectiveEnd = null,
                              ListenBeatPlan? beatPlan = null)
    {
        _path = path; _streamId = streamId; _delayMs = delayMs; _bitrate = bitrate;
        _send = send; _buffered = bufferedAmount; _local = localFrame; _onFlush = onFlush;
        _durMs = durMs; _trimSilence = trimSilence; _onEffectiveEnd = onEffectiveEnd;
        _plan = beatPlan; _beatMode = beatPlan != null;
    }

    /// <summary>Position approximative actuellement audible (ms).</summary>
    public double PositionMs
    {
        get
        {
            var plan = _plan;
            if (_beatMode && plan != null)
            {
                // Mix cale : position = media de la derniere trame deja audible (la vitesse peut differer de 1 a cause de l'etirement).
                double now = ListenClock.NowMs, media = plan.StartSec * 1000.0;
                lock (_ringLock)
                {
                    foreach (var e in _ring) { if (e.PlayAt <= now) media = e.Media; else break; }
                }
                return media;
            }
            if (_paused || _ended) return _segStartMediaMs + Math.Max(0, (_frameIndex * FrameMs) - _delayMs);
            return _segStartMediaMs + Math.Max(0, ListenClock.NowMs - _baseMs);
        }
    }

    public bool IsPaused => _paused;

    public void Start(TimeSpan startAt) => _ = Task.Factory.StartNew(() => Run(startAt), TaskCreationOptions.LongRunning);

    public void Pause() { _paused = true; }
    public void Resume() { if (_paused) { _resumeRequested = true; _paused = false; } }
    private volatile bool _resumeRequested;
    public void Seek(TimeSpan position) { Interlocked.Exchange(ref _pendingSeekMs, (long)position.TotalMilliseconds); }

    private bool _ffmpegMode;   // lecture via un WAV decode par ffmpeg (repli) : un deplacement ne redecode pas le fichier

    private static bool IsAacFamily(string e) => e is ".m4a" or ".aac" or ".mp4" or ".m4b";

    /// <summary>Decode tout le fichier avec ffmpeg (decodeur tolerant) : meme repli que le lecteur principal pour les fichiers que Media Foundation / le lecteur Opus ne savent pas lire.</summary>
    private (ISampleProvider Src, IDisposable? Owner) OpenViaFfmpeg(TimeSpan startAt)
    {
        var wav = SafeAudioReader.CreateViaFfmpegAsync(_path).GetAwaiter().GetResult();   // thread dedie sans contexte de synchro : pas de blocage
        if (wav == null) throw new InvalidOperationException("Decodage ffmpeg impossible : " + Path.GetFileName(_path));
        _ffmpegMode = true;
        if (startAt > TimeSpan.Zero) { try { wav.CurrentTime = startAt; } catch { } }
        ISampleProvider fs = wav.ToSampleProvider();
        if (fs.WaveFormat.SampleRate != 48000) fs = new WdlResamplingSampleProvider(fs, 48000);
        return (fs, wav);
    }

    private (ISampleProvider Src, IDisposable? Owner) Open(TimeSpan startAt, bool forceFfmpeg = false)
    {
        if (forceFfmpeg) return OpenViaFfmpeg(startAt);
        string rawExt = Path.GetExtension(_path).ToLowerInvariant();
        string ext = Path.GetExtension(LibraryScannerService.ResolveRealExtension(_path)).ToLowerInvariant();
        // ResolveRealExtension renvoie ".ogg" pour tout conteneur Ogg : un vrai fichier .opus n'arrivait donc jamais au lecteur Opus et tombait
        // sur le lecteur Media Foundation, qui ne sait pas le lire (le son s'arretait aussitot). On regarde aussi l'extension d'origine.
        if (rawExt == ".opus" || ext == ".opus")
        {
            var op = new OpusSampleProvider(_path, TimeSpan.FromMilliseconds(Math.Max(0, _durMs)));
            if (startAt > TimeSpan.Zero) { try { op.CurrentTime = startAt; } catch { } }
            return (op, op);
        }
        // Meme ordre que le lecteur principal : AudioFileReader, puis Mp3FileReader (mp3), puis Media Foundation / ffmpeg (SafeAudioReader).
        NAudio.Wave.WaveStream? ws = null;
        ISampleProvider? s = null;
        try { var afr = new AudioFileReader(_path); ws = afr; s = afr; }
        catch
        {
            if (ext == ".mp3")
            {
                try { var mp3 = new Mp3FileReader(_path); ws = mp3; s = mp3.ToSampleProvider(); } catch { }
            }
        }
        if (ws == null || s == null)
        {
            ws = SafeAudioReader.Create(_path);
            s = ws.ToSampleProvider();
        }
        // AAC/M4A : Media Foundation peut ouvrir le fichier mais le decoder en silence ou en erreur (fichiers valides, souvent issus de YouTube).
        // Meme test que le lecteur principal (DecoderLooksBroken), puis repli ffmpeg.
        if (IsAacFamily(ext) || IsAacFamily(rawExt))
        {
            bool broken = AudioEngineService.DecoderLooksBroken(ws, s);
            if (broken)
            {
                try { ws.Dispose(); } catch { }
                try { LogService.Write("Listen", "Decodage Media Foundation muet ou en erreur, repli sur ffmpeg : " + Path.GetFileName(_path)); } catch { }
                return OpenViaFfmpeg(startAt);
            }
        }
        if (startAt > TimeSpan.Zero)
        {
            // WAV / MP3 / AIFF : le deplacement direct est exact. Les autres formats (FLAC, M4A, WMA...) passent par Media Foundation, dont le repositionnement
            // est parfois ignore SANS erreur (le son repartait alors du debut alors que la barre affichait le bon endroit) : on lit et on jette les
            // echantillons jusqu'au point voulu, ce qui est exact quel que soit le decodeur.
            bool directSeek = ext is ".wav" or ".mp3" or ".aif" or ".aiff" && rawExt is ".wav" or ".mp3" or ".aif" or ".aiff";
            if (directSeek) { try { ws.CurrentTime = startAt; } catch { } }
            else
            {
                try { SkipSamples(s, startAt); }
                catch (Exception skipEx) { try { LogService.Write("Listen", skipEx, "Deplacement par lecture impossible : " + Path.GetFileName(_path)); } catch { } }
            }
        }
        if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
        else if (s.WaveFormat.Channels > 2) s = new MultiplexingSampleProvider(new[] { s }, 2);
        if (s.WaveFormat.SampleRate != 48000) s = new WdlResamplingSampleProvider(s, 48000);
        return (s, ws);
    }

    /// <summary>Avance une source jusqu'a <paramref name="startAt"/> en decodant et en jetant les echantillons (deplacement exact, independant du decodeur).</summary>
    private static void SkipSamples(ISampleProvider s, TimeSpan startAt)
    {
        long remaining = (long)(startAt.TotalSeconds * s.WaveFormat.SampleRate) * s.WaveFormat.Channels;
        var buf = new float[s.WaveFormat.SampleRate * s.WaveFormat.Channels / 2];
        while (remaining > 0)
        {
            int n = s.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
            if (n <= 0) break;
            remaining -= n;
        }
    }

    private static bool IsSilent(float[] pcm, int count)
    {
        for (int i = 0; i < count; i++)
        {
            float v = pcm[i];
            if (v > SilenceThreshold || v < -SilenceThreshold) return false;
        }
        return true;
    }

    private void Run(TimeSpan startAt)
    {
        var ct = _cts.Token;
        try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; } catch { }   // l'encodage temps reel ne doit pas etre ralenti par l'interface / les analyses
        _baseMs = ListenClock.NowMs + _delayMs;   // valeur provisoire : la position affichee reste proche de 0 pendant l'attente
        var gate = StartGate;
        if (gate != null)
        {
            double giveUp = ListenClock.NowMs + 4000;
            while (!ct.IsCancellationRequested && !gate() && ListenClock.NowMs < giveUp) Thread.Sleep(20);
        }
        IDisposable? owner = null;
        try
        {
            var enc = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
            enc.Bitrate = _bitrate;
            enc.UseVBR = true;
            enc.Complexity = 5;

            if (_trimSilence && _plan == null)
            {
                _trimLeading = startAt <= TimeSpan.Zero;
                try
                {
                    // Mesure sur un lecteur separe (comme le lecteur principal) : fin utile du son, sans le silence final.
                    var end = AudioEngineService.ScanAudibleEnd(_path, TimeSpan.FromMilliseconds(Math.Max(0, _durMs)));
                    if (end.HasValue && end.Value > TimeSpan.Zero)
                    {
                        _endLimitMs = end.Value.TotalMilliseconds;
                        _onEffectiveEnd?.Invoke((int)_endLimitMs);
                    }
                }
                catch { }
            }

            ISampleProvider? src = null;
            DjDeck? deck = null;
            if (_plan != null)
            {
                // Mix cale : platine du moteur DJ (depart EXACT sur le temps choisi, etirement WSOLA eventuel).
                var dsrc = DjSource.Open(_path, TimeSpan.FromMilliseconds(Math.Max(0, _durMs)));
                deck = new DjDeck(new Track { Title = Path.GetFileName(_path), FilePath = _path }, dsrc, _plan.StartSec, _plan.Stretch, _plan.Rate, exact: true);
                owner = deck;
                _segStartMediaMs = _plan.StartSec * 1000.0;
                _frameIndex = 0;
                _baseMs = _plan.BaseMs;
            }
            else
            {
                (ISampleProvider Src, IDisposable? Owner) opened;
                try { opened = Open(startAt); }
                catch (Exception openEx)
                {
                    try { LogService.Write("Listen", openEx, "Ouverture directe impossible, repli ffmpeg : " + Path.GetFileName(_path)); } catch { }
                    opened = Open(startAt, true);
                }
                src = opened.Src;
                owner = opened.Owner;
                _segStartMediaMs = startAt.TotalMilliseconds;
                _frameIndex = 0;
                _baseMs = ListenClock.NowMs + _delayMs;
            }

            var pcm = new float[FrameSamples * 2];
            var outBuf = new byte[1500];
            bool eof = false;

            while (!ct.IsCancellationRequested)
            {
                long seekMs = Interlocked.Exchange(ref _pendingSeekMs, -1);
                if (seekMs >= 0)
                {
                    deck = null;
                    _beatMode = false;      // apres un deplacement : lecture normale (plus de plan de mix)
                    _plan = null;
                    if (_ffmpegMode && owner is NAudio.Wave.WaveStream wavOwner)
                    {
                        try { wavOwner.CurrentTime = TimeSpan.FromMilliseconds(seekMs); } catch { }   // WAV deja decode : pas de redecodage
                    }
                    else
                    {
                        owner?.Dispose();
                        var reopened = Open(TimeSpan.FromMilliseconds(seekMs));
                        src = reopened.Src;
                        owner = reopened.Owner;
                    }
                    _onFlush(seekMs);
                    _segStartMediaMs = seekMs;
                    _frameIndex = 0;
                    _baseMs = ListenClock.NowMs + _delayMs;
                    _trimLeading = false;   // apres un deplacement, on ne saute plus de silence de debut
                    eof = false;
                    _ended = false;
                    continue;
                }

                if (_paused) { Thread.Sleep(10); continue; }
                if (_resumeRequested)
                {
                    // Reprise : nouvelle origine de temps, au delai de synchro pres.
                    _resumeRequested = false;
                    _segStartMediaMs += _frameIndex * FrameMs;
                    _frameIndex = 0;
                    _baseMs = ListenClock.NowMs + _delayMs;
                }

                if (eof)
                {
                    // Attendre que la derniere trame soit audible chez tout le monde.
                    if (ListenClock.NowMs >= _baseMs + _frameIndex * FrameMs) break;
                    Thread.Sleep(10);
                    continue;
                }

                double sendAt = _baseMs + _frameIndex * FrameMs - _delayMs + LeadMs;
                double wait = sendAt - ListenClock.NowMs;
                if (wait > 1) { Thread.Sleep((int)Math.Min(wait, 10)); continue; }
                if (_buffered() > 256 * 1024) { Thread.Sleep(5); continue; }

                // Fin utile atteinte (silence final ignore) : le son est termine.
                if (_endLimitMs > 0 && _segStartMediaMs + _frameIndex * FrameMs >= _endLimitMs) { eof = true; continue; }

                int read = 0;
                bool readFailed = false;
                try
                {
                    while (read < pcm.Length)
                    {
                        int n = deck != null ? deck.Read(pcm, read, pcm.Length - read) : src!.Read(pcm, read, pcm.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                }
                catch (Exception readEx) when (deck == null && !_ffmpegMode && _frameIndex == 0)
                {
                    try { LogService.Write("Listen", readEx, "Lecture directe en erreur, repli ffmpeg : " + Path.GetFileName(_path)); } catch { }
                    readFailed = true;
                }
                if (read <= 0 && deck == null && !_ffmpegMode && _frameIndex == 0 && _leadSkippedMs <= 0) readFailed = true;   // rien de lisible des le debut
                if (readFailed)
                {
                    // Le lecteur direct (Media Foundation / Opus) ne sait pas lire ce fichier : decodage complet par ffmpeg, une seule tentative.
                    try
                    {
                        owner?.Dispose();
                        var alt = Open(startAt, true);
                        src = alt.Src;
                        owner = alt.Owner;
                        _segStartMediaMs = startAt.TotalMilliseconds;
                        _baseMs = ListenClock.NowMs + _delayMs;
                        continue;
                    }
                    catch (Exception ffEx)
                    {
                        try { LogService.Write("Listen", ffEx, "Repli ffmpeg impossible : " + Path.GetFileName(_path)); } catch { }
                        Failed = true; eof = true; continue;
                    }
                }
                if (read <= 0)
                {
                    // Une platine peut rendre 0 sans etre finie (decodeur qui n'a pas encore de donnees) : trame de silence, on re-essaie.
                    if (deck != null && !deck.Ended) { Array.Clear(pcm, 0, pcm.Length); read = pcm.Length; }
                    else { if (_frameIndex == 0 && _leadSkippedMs <= 0) Failed = true; eof = true; continue; }
                }
                if (read < pcm.Length) Array.Clear(pcm, read, pcm.Length - read);

                if (_trimLeading)
                {
                    // Silence du debut : trames lues puis jetees (la position dans le fichier avance, la ligne de temps partagee non).
                    if (IsSilent(pcm, read) && _leadSkippedMs < MaxLeadingSkipMs)
                    {
                        _segStartMediaMs += FrameMs;
                        _leadSkippedMs += FrameMs;
                        if (read < pcm.Length) eof = true;
                        continue;
                    }
                    _trimLeading = false;
                }

                // Demarrage tardif (1re lecture lente : decodeur qui s'initialise, disque, antivirus, analyse du rythme en parallele...) : la trame est deja
                // en retard sur la ligne de temps commune. Sans correction, les trames en retard sont jetees des DEUX cotes (TimedPcmPlayer) pendant que la
                // position continue d'avancer : le debut du son est muet pendant plusieurs secondes. On decale donc la ligne de temps de ce retard : le son
                // demarre un peu plus tard mais en entier, et les deux pairs restent alignes (l'horodatage voyage dans chaque paquet).
                if (!_beatMode && _frameIndex < StartRebaseFrames)
                {
                    double lag = ListenClock.NowMs - (_baseMs + _frameIndex * FrameMs - _delayMs + LeadMs);
                    if (lag > StartLagToleranceMs) _baseMs += lag;
                }

                int len = enc.Encode(pcm.AsSpan(), FrameSamples, outBuf.AsSpan(), outBuf.Length);
                double playAt = _baseMs + _frameIndex * FrameMs;
                double mediaD = deck != null ? deck.PositionSec * 1000.0 : _segStartMediaMs + _frameIndex * FrameMs;
                int mediaMs = (int)mediaD;
                if (len > 0) _send(ListenPacket.Build(_streamId, mediaMs, playAt, outBuf, len));
                _local((float[])pcm.Clone(), playAt);
                if (_beatMode && _plan != null)
                {
                    lock (_ringLock)
                    {
                        _ring.Enqueue((playAt, mediaD));
                        while (_ring.Count > 400) _ring.Dequeue();
                    }
                    // Apres le mix, la piste etiree revient doucement a sa vitesse normale (~12 s), comme dans le moteur DJ.
                    if (deck?.Stretch != null && _frameIndex * FrameMs > _plan.MixMs)
                    {
                        double rr = deck.Stretch.Rate;
                        if (Math.Abs(rr - 1.0) > 0.0004)
                        {
                            double step = 0.0065 * FrameMs / 1000.0;
                            rr = rr > 1 ? Math.Max(1.0, rr - step) : Math.Min(1.0, rr + step);
                        }
                        else rr = 1.0;
                        deck.SetRate(rr);
                    }
                }
                _frameIndex++;
                if (read < pcm.Length) eof = true;
            }

            if (!ct.IsCancellationRequested)
            {
                _ended = true;
                // Le gestionnaire de fin enchaine le son suivant (ouverture de fichier, reseau...) : une exception ici ne doit ni etre prise pour une erreur de lecture (fin signalee 2 fois)
                // ni remonter hors du thread (plantage de l'appli).
                try { Ended?.Invoke(); } catch (Exception endEx) { try { LogService.Write("Listen", endEx, "Fin de flux"); } catch { } }
            }
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Streamer"); } catch { }
            if (!ct.IsCancellationRequested) Failed = true;
            if (!ct.IsCancellationRequested)
            {
                _ended = true;
                try { Ended?.Invoke(); } catch (Exception endEx) { try { LogService.Write("Listen", endEx, "Fin de flux (apres erreur)"); } catch { } }
            }
        }
        finally
        {
            try { owner?.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
    }
}

/// <summary>Prechauffage du codec Opus (1er encodage / decodage = compilation JIT, plusieurs centaines de ms) pour que le tout premier son d'une session ne soit pas retarde.</summary>
public static class ListenWarmup
{
    private static int _done;

    public static void Opus()
    {
        if (Interlocked.Exchange(ref _done, 1) == 1) return;
        try
        {
            // Le codec Opus (Concentus) est du code manage : au 1er son, ses methodes tournent d'abord en JIT "rapide" (lent), le temps d'etre recompilees
            // optimisees (appel repete + delai). Un encodage trop lent retardait les trames du tout premier son. On l'exerce donc assez longtemps, sur un
            // signal charge (bruit module : proche d'une musique dense), pour qu'il soit deja optimise quand le 1er son demarre.
            var enc = OpusCodecFactory.CreateEncoder(48000, 2, OpusApplication.OPUS_APPLICATION_AUDIO);
            enc.Bitrate = 128000;
            enc.UseVBR = true;
            enc.Complexity = 5;
            var dec = OpusCodecFactory.CreateDecoder(48000, 2);
            var rnd = new Random(12345);
            var pcm = new float[ListenStreamSender.FrameSamples * 2];
            var buf = new byte[1500];
            var outPcm = new float[ListenStreamSender.FrameSamples * 2];
            for (int k = 0; k < 400; k++)
            {
                for (int i = 0; i < pcm.Length; i++)
                    pcm[i] = (float)(Math.Sin((i + k * 7) * 0.031) * 0.25 + Math.Sin((i + k * 3) * 0.57) * 0.1 + (rnd.NextDouble() - 0.5) * 0.15);
                int len = enc.Encode(pcm.AsSpan(), ListenStreamSender.FrameSamples, buf.AsSpan(), buf.Length);
                if (len > 0) dec.Decode(buf.AsSpan(0, len), outPcm.AsSpan(), ListenStreamSender.FrameSamples, false);
                if ((k & 15) == 15) Thread.Sleep(8);   // laisse le temps au compilateur JIT de promouvoir les methodes
            }
        }
        catch { }
    }
}

/// <summary>Cote "auditeur" : decode les paquets Opus (un decodeur par flux, pour les fondus enchaines) et alimente le lecteur horodate.</summary>
public sealed class ListenStreamReceiver
{
    private readonly Dictionary<int, IOpusDecoder> _decs = new();
    private readonly TimedPcmPlayer _player;
    private readonly ClockSync _clock;
    private int _currentSid = int.MinValue;
    private int _noClockDrops;
    private readonly HashSet<int> _retired = new();   // flux remplaces par un nouveau son sans fondu : leurs paquets en retard sont ignores

    /// <summary>Un nouveau flux demarre sans fondu : les paquets encore en route de tous les flux connus (sauf exceptSid) ne doivent plus etre joues.</summary>
    public void RetireAll(int exceptSid)
    {
        lock (_decs)
        {
            foreach (int sid in _decs.Keys) if (sid != exceptSid) _retired.Add(sid);
            if (_currentSid != int.MinValue && _currentSid != exceptSid) _retired.Add(_currentSid);
            if (_retired.Count > 256) _retired.Clear();
        }
    }

    public int LastMediaMs { get; private set; }
    public double LastPlayAtLocalMs { get; private set; }
    public int PacketsReceived { get; private set; }

    /// <summary>Flux "courant" (celui du son affiche) : seul lui alimente la position. Pendant un fondu, l'ancien flux continue d'etre decode et mixe.</summary>
    public int CurrentSid
    {
        get => _currentSid;
        set { _currentSid = value; ClearSeekHold(); LastMediaMs = 0; LastPlayAtLocalMs = 0; }
    }

    // ---- Position affichee autour d'un deplacement --------------------------------------------------------------------
    private double _holdMs;                       // plancher de position : point vise tant que le nouveau son n'est pas encore audible
    private double _awaitTargetMs = double.NaN;   // deplacement annonce : on attend les paquets de la nouvelle position
    private double _awaitSinceMs;

    /// <summary>Nombre de "flush" recus et position visee par le dernier (NaN si non precisee).</summary>
    public int SeekCount { get; private set; }
    public double LastSeekTargetMs { get; private set; } = double.NaN;

    /// <summary>Position actuellement audible (ms). Ne retombe pas a 0 pendant un deplacement et ne passe jamais sous le point vise.</summary>
    public double PositionMs
    {
        get
        {
            double playAt = LastPlayAtLocalMs;
            if (playAt == 0) return _holdMs;
            double ahead = Math.Max(0, playAt - ListenClock.NowMs);
            return Math.Max(_holdMs, LastMediaMs - ahead);
        }
    }

    private void ClearSeekHold() { _holdMs = 0; _awaitTargetMs = double.NaN; }

    /// <summary>Message "flush" de l'ami (deplacement ou son passe) : vide l'audio en attente SANS perdre la position affichee.</summary>
    public void FlushForSeek(double? targetMs)
    {
        double hold = targetMs ?? PositionMs;
        Reset();
        _holdMs = hold;
        _awaitTargetMs = targetMs ?? double.NaN;
        _awaitSinceMs = ListenClock.NowMs;
        LastSeekTargetMs = targetMs ?? double.NaN;
        SeekCount++;
    }

    public ListenStreamReceiver(TimedPcmPlayer player, ClockSync clock) { _player = player; _clock = clock; }

    public void Reset()
    {
        lock (_decs) _decs.Clear();
        _currentSid = int.MinValue;
        ClearSeekHold();
        LastMediaMs = 0;
        LastPlayAtLocalMs = 0;
        _player.Flush();
    }

    /// <summary>
    /// Nouveau son annonce par "play" (sans fondu) : comme Reset, mais le flux <paramref name="keepSid"/> est conserve. Les paquets audio et le message de controle
    /// voyagent sur des canaux differents : les premieres trames du nouveau son peuvent arriver AVANT "play". Un Reset complet les effacait, d'ou un debut
    /// de son coupe / muet de temps en temps.
    /// </summary>
    public void ResetForNewStream(int keepSid)
    {
        lock (_decs)
        {
            foreach (int sid in _decs.Keys.ToList()) if (sid != keepSid) _decs.Remove(sid);
        }
        _currentSid = int.MinValue;
        ClearSeekHold();
        LastMediaMs = 0;
        LastPlayAtLocalMs = 0;
        _player.FlushExcept(keepSid);
    }

    private IOpusDecoder GetDecoder(int sid)
    {
        lock (_decs)
        {
            if (_decs.TryGetValue(sid, out var dec)) return dec;
            if (_decs.Count >= 3)
            {
                foreach (var key in _decs.Keys) { _decs.Remove(key); break; }   // le plus ancien : un flux termine depuis longtemps
            }
            dec = OpusCodecFactory.CreateDecoder(48000, 2);
            _decs[sid] = dec;
            return dec;
        }
    }

    public void OnPacket(byte[] data)
    {
        if (data.Length <= ListenPacket.HeaderSize || data[0] != ListenPacket.Magic) return;
        if (_clock.Samples == 0)
        {
            // horloge pas encore synchronisee : les horodatages seraient faux (son decale de plusieurs minutes)
            if (Interlocked.Increment(ref _noClockDrops) == 1) { try { LogService.Write("Listen", "Paquet audio recu avant la synchro d'horloge : ignore (aucun pong recu pour l'instant)"); } catch { } }
            return;
        }
        int sid = BitConverter.ToInt32(data, 1);
        int mediaMs = BitConverter.ToInt32(data, 5);
        double playAtHost = BitConverter.ToDouble(data, 9);
        lock (_decs) { if (_retired.Contains(sid)) return; }
        var dec = GetDecoder(sid);
        var pcm = new float[ListenStreamSender.FrameSamples * 2];
        int n;
        try { n = dec.Decode(data.AsSpan(ListenPacket.HeaderSize), pcm.AsSpan(), ListenStreamSender.FrameSamples, false); }
        catch { return; }
        if (n <= 0) return;
        double playAtLocal = playAtHost - _clock.OffsetMs;
        _player.Enqueue(sid, playAtLocal, pcm);
        // Apres un deplacement, un paquet de l'ancienne position encore en route ne doit pas ramener la barre en arriere (3 s maximum).
        bool stalePosition = !double.IsNaN(_awaitTargetMs) && ListenClock.NowMs - _awaitSinceMs < 3000
            && (mediaMs < _awaitTargetMs - 100 || mediaMs > _awaitTargetMs + 3000);
        if (!stalePosition && (_currentSid == int.MinValue || sid == _currentSid))
        {
            _awaitTargetMs = double.NaN;
            LastMediaMs = mediaMs;
            LastPlayAtLocalMs = playAtLocal;
        }
        PacketsReceived++;
    }
}
