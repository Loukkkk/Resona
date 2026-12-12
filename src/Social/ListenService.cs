using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Resona.Models;
using Resona.Services;

namespace Resona.Social;

/// <summary>Un ami (identifiant public). Confirmed = il a accepte (ou j'ai accepte sa demande) ; sinon ma demande est en attente.</summary>
public sealed class FriendEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "?";
    public bool Confirmed { get; set; }
    /// <summary>Cle publique de l'ami (SPKI, base64) : sert a chiffrer les messages pour lui. Vide tant qu'on ne la connait pas (ancien ami : elle est apprise a son premier message).</summary>
    public string Key { get; set; } = "";
}

/// <summary>Reglages propres a "Ecoute a deux" (fichier listen.json, separe de settings.json).</summary>
public sealed class ListenSettings
{
    public string SelfId { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Fonction amis activee (presence et invitations par les relais MQTT publics, sans serveur a configurer).</summary>
    public bool PresenceEnabled { get; set; } = true;
    public bool DoNotDisturb { get; set; } = false;
    public List<FriendEntry> Friends { get; set; } = new();
    public string Name { get; set; } = Environment.UserName;
    public int DelayMs { get; set; } = 800;
    /// <summary>Option "Alterner les sons" : gardee d'une session a l'autre ; a la connexion, elle est activee pour tous si au moins l'un des deux l'avait activee.</summary>
    public bool AlternateMix { get; set; } = false;
    public int BitrateKbps { get; set; } = 128;
    public bool AllowRemoteControl { get; set; } = true;
    public double CalibrationMs { get; set; } = 0;
    /// <summary>Valeurs d'avant la session du mode soiree / saut des silences (null = aucune session en cours) : restaurees a la deconnexion, meme apres un arret brutal.</summary>
    public bool? FxRestoreParty { get; set; }
    public bool? FxRestoreSkip { get; set; }
}

/// <summary>
/// Chef d'orchestre de l'ecoute a deux : un seul pair a la fois (v1), file partagee, chaque morceau est streame par son
/// proprietaire. Toute la lecture passe par ListenOutput : le moteur audio principal reste intact.
///
/// Modele : Current = le son en cours (identique chez les deux pairs), Queue = les sons A VENIR uniquement (identique chez les deux).
/// L'interface (lecteur, file d'attente, Up next) est celle de l'app : MainWindow.Together.cs la branche sur ce service.
/// Quand un son se termine : 1) la file commune est jouee en priorite ; 2) si elle est vide, c'est la personne qui a lance / passe un son
/// manuellement en dernier (Driver) qui enchaine avec SES propres sons, selon SES reglages (FallbackAdvance).
/// </summary>
public sealed partial class ListenService
{
    public static ListenService Instance { get; } = new();

    private readonly object _gate = new();
    private readonly string _settingsPath = Path.Combine(AppPaths.AppDataDir, "listen.json");
    private readonly Dictionary<string, string> _localFiles = new();   // uid -> chemin local (jamais envoye)
    private readonly Dictionary<string, Track> _localTracks = new();   // uid -> Track de ma bibliotheque (pochette, etc.)
    private readonly ClockSync _clock = new();
    private readonly List<QueueItem> _history = new();   // sons deja joues pendant la session (le plus recent en dernier) : suit les memes evenements chez les deux pairs, sert au bouton "precedent"
    private const int MaxHistory = 100;
    private readonly Dictionary<string, List<QueueItem>> _upcomingBy = new();     // sons a venir annonces par chaque autre participant (cle = son identifiant) quand c'est LUI le "Driver" ou avec l'alternance (affichage seulement : jamais joues d'ici)
    private string _lastUpSig = "";                    // signature de la derniere liste annoncee (evite de renvoyer la meme)
    private ListenOutput? _output;
    private ListenStreamReceiver? _receiver;
    private ListenStreamSender? _sender;
    private ListenStreamSender? _tail;                  // flux precedent qui finit de jouer pendant un fondu enchaine
    private int _pendingOverlapFadeMs;                  // fondu demande pour le prochain StartStreaming (enchainement anticipe)
    private string _xfTriggeredUid = "";                // son pour lequel l'enchainement anticipe (fondu) a deja ete lance
    private string _effEndUid = "";                     // fin utile du son en cours (silence final ignore), commune aux deux pairs
    private double _effEndMs;
    private bool _fxActive, _fxParty, _fxSkip;          // options communes de la session : mode soiree / saut des silences
    private bool _lastSeenParty, _lastSeenSkip;         // derniere valeur lue dans MES reglages (detecte un changement fait pendant la session)
    private ISessionPeer? _peer;
    private PeerLink? _link;                           // la liaison avec l'autre participant (peer + horloge + identite) ; _peer en est l'acces direct
    /// <summary>Version du protocole de session (3 = sessions a plusieurs). Annoncee dans "hello".</summary>
    public const int ProtocolVersion = 3;
    private long _lastRxTick;                          // dernier message recu de l'ami (TickCount64) : sert a detecter un ami disparu sans prevenir
    private const int PeerTimeoutMs = 30000;           // ping toutes les 2 s : 30 s sans rien recevoir (message, audio ou fichier) = ami parti (crash, coupure reseau)
    private CancellationTokenSource? _pingCts;
    private bool _sessionActive;
    private double _masterVolume = 1.0;                                       // volume du lecteur principal (0..1) : l'ecoute a deux le suit, pas de reglage propre
    private readonly HashSet<string> _coverSent = new();                      // uid dont j'ai deja envoye la pochette
    private readonly Dictionary<string, string> _coverFiles = new();          // uid -> pochette recue de l'ami (fichier temporaire)
    private readonly Dictionary<string, string?[]> _coverParts = new();       // uid -> morceaux en cours de reception

    public ListenSettings Settings { get; private set; } = new();
    /// <summary>Sons a venir (sans le son en cours). Lire via SnapshotQueue() depuis un autre thread.</summary>
    public List<QueueItem> Queue { get; } = new();
    public QueueItem? Current { get; private set; }
    public string PeerName { get; private set; } = "";
    public string PeerId { get; private set; } = "";
    /// <summary>Participants de la session, moi en premier. (Pour l'instant : moi + l'autre ; en session a plusieurs : la liste annoncee par l'hote.)</summary>
    public List<SessionMember> Members
    {
        get
        {
            lock (_gate)
            {
                var list = new List<SessionMember> { new SessionMember { Id = Settings.SelfId, Name = Settings.Name } };
                var hub = _hub;
                if (hub != null)
                {
                    foreach (var l in hub.Links) if (l.Identified) list.Add(new SessionMember { Id = l.Id, Name = l.Name, Rtt = RoundRtt(l.Clock.RttMs) });
                    return list;
                }
                var roster = _roster;
                if (roster != null) return roster.ToList();
                var lk = _link;
                if (lk != null && !string.IsNullOrEmpty(lk.Id)) list.Add(new SessionMember { Id = lk.Id, Name = lk.Name });
                return list;
            }
        }
    }
    /// <summary>Identifiant de la derniere personne ayant lance / passe un son manuellement (c'est elle qui enchaine quand la file est vide).</summary>
    public string Driver { get; private set; } = "";
    /// <summary>Qui enchaine quand la file commune est vide : le Driver, sinon le proprietaire du son en cours (meme regle que l'enchainement automatique).</summary>
    public string EffectiveDriverId { get { lock (_gate) return string.IsNullOrEmpty(Driver) ? (Current?.OwnerId ?? "") : Driver; } }
    public bool IsDriverMe => EffectiveDriverId == Settings.SelfId;

    /// <summary>
    /// Option commune "Alterner les sons" (desactivee par defaut, gardee d'une session a l'autre) : quand la file commune est vide, les sons s'enchainent
    /// un de chacun (le mien, puis celui de l'ami, etc.). L'activer ou la desactiver chez l'un le fait chez l'autre. A la connexion, elle est activee pour tous si au moins l'un des deux l'avait activee. L'activer ou la desactiver
    /// ensuite chez l'un le fait chez l'autre (avec une notification). La file commune reste prioritaire.
    /// </summary>
    public bool AlternateMix { get => Settings.AlternateMix; private set => Settings.AlternateMix = value; }

    /// <summary>Qui lance le son suivant quand la file commune est vide : avec l'alternance, l'AUTRE personne que celle qui vient de jouer ; sinon le Driver.</summary>
    private string ChainerId(string? lastOwnerId)
    {
        if (AlternateMix && !string.IsNullOrEmpty(lastOwnerId))
        {
            string? next = NextMemberAfter(lastOwnerId);   // tour de role entre tous les participants (a deux : l'autre personne)
            if (next != null) return next;
        }
        return string.IsNullOrEmpty(Driver) ? (lastOwnerId ?? "") : Driver;
    }

    /// <summary>Id de celui qui lancera le son qui suit la file commune (apres le dernier son de la file, sinon apres le son en cours). Sert au Up next.</summary>
    public string NextChainerId
    {
        get { lock (_gate) return ChainerId(Queue.Count > 0 ? Queue[Queue.Count - 1].OwnerId : Current?.OwnerId); }
    }

    /// <summary>Active / desactive l'alternance pour les deux pairs.</summary>
    public void SetAlternateMix(bool on)
    {
        lock (_gate)
        {
            if (AlternateMix == on) return;
            AlternateMix = on;
            _lastUpSig = "";   // chacun reannonce sa suite (les deux en ont besoin pour le Up next)
        }
        SaveSettings();   // gardee pour la prochaine session
        _peer?.SendControl(new CtlMsg { T = "alt", A = on ? 1 : 0 });
        Changed();
    }

    private volatile bool _chainPassed;   // vrai pendant un enchainement que l'ami m'a passe (on ne le lui repasse pas : pas de ping-pong)

    // ---- Mode de lecture commun (lecture simple / repeter la liste / repeter le morceau / aleatoire) -------------------------
    private volatile bool _isInviter;   // vrai si c'est moi qui ai cree l'invitation : a la connexion, mon mode de lecture s'impose aux deux
    /// <summary>Renvoie le mode de lecture actuel (entier, voir PlaybackMode de la fenetre principale) : fourni par la fenetre principale.</summary>
    public Func<int>? RepeatModeProvider { get; set; }
    /// <summary>L'ami a annonce ou change le mode de lecture (a la connexion : celui de la personne qui invite) : la fenetre principale l'applique.</summary>
    public event Action<int>? RepeatModeReceived;
    /// <summary>J'ai change mon mode de lecture : l'ami le prend aussi.</summary>
    public void SendRepeatMode(int mode) => _peer?.SendControl(new CtlMsg { T = "rep", A = mode });

    /// <summary>
    /// Appele par l'interface quand c'etait a moi d'enchainer mais que je n'ai aucun son suivant (pas de liste de lecture en cours, fin de liste...). Avec l'alternance,
    /// l'ami prend le relais (une seule fois) au lieu de laisser la lecture s'arreter, ce qui obligeait a appuyer sur lecture.
    /// </summary>
    public void PassFallbackToPeer()
    {
        if (!AlternateMix || _chainPassed) return;
        _peer?.SendControl(new CtlMsg { T = "chain", To = NextMemberAfterMe() });
    }
    public bool IsConnected => _peer?.IsConnected == true;
    public bool IsStreamingMine => _sender != null;
    public bool IsPaused { get; private set; }
    /// <summary>Un son partage est en cours et n'est pas en pause (sert aux animations de lecture des listes de sons).</summary>
    public bool IsSharedPlaying => _sessionActive && Current != null && !IsPaused;
    /// <summary>Niveau RMS (0..1) de la sortie de l'ecoute a deux.</summary>
    public float SharedRmsLevel => _output?.CurrentRms ?? 0f;
    public ClockSync Clock => _clock;
    public string Status { get; private set; } = "";

    /// <summary>Appele (sur le thread UI de l'app) quand la file est vide et que c'est a moi d'enchainer avec mes propres sons.</summary>
    public Action? FallbackAdvance { get; set; }

    /// <summary>Appele depuis des threads quelconques : l'abonne doit repasser sur le thread UI.</summary>
    public event Action? StateChanged;
    public event Action<string, string>? Notification;
    /// <summary>La session vient de demarrer (true) ou de se terminer (false).</summary>
    public event Action<bool>? SessionChanged;
    /// <summary>Reaction recue de l'ami : (pseudo, emoji, titre du son concerne).</summary>
    public event Action<string, string, string>? ReactionReceived;
    /// <summary>La pochette d'un son de l'ami vient d'arriver : (uid, chemin du fichier).</summary>
    public event Action<string, string>? CoverReceived;

    private ListenService()
    {
        LoadSettings();
        try { if (Directory.Exists(StreamCopyDir)) Directory.Delete(StreamCopyDir, true); } catch { }   // copies de diffusion d'une session precedente interrompue
        // Fermeture normale de l'appli (Alt+F4, croix...) sans passer par "Quitter la session" : on previent l'ami tout de suite au lieu de le laisser attendre.
        try { AppDomain.CurrentDomain.ProcessExit += (s, e) => SayByeOnExit(); } catch { }
        // L'identifiant de session est l'identifiant public de l'identite signee (celui vu par les amis).
        try { Settings.SelfId = ListenIdentity.Instance.Id; } catch (Exception ex) { try { LogService.Write("Listen", ex, "Identite"); } catch { } }
    }

    // ---- Reglages ---------------------------------------------------------------------------------------------------

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
                Settings = JsonSerializer.Deserialize<ListenSettings>(File.ReadAllText(_settingsPath)) ?? new ListenSettings();
        }
        catch { Settings = new ListenSettings(); }
#if DEBUG
        // Test a deux sur le meme PC : pseudo distinct par instance + serveur de presence repris d'une instance voisine (voir DebugInstances).
        try { DebugInstances.SeedSettings(Settings); }
        catch (Exception ex) { try { LogService.Write("Listen", ex, "Debug : reglages de l'instance"); } catch { } }
#endif
    }

    public void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataDir);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Settings));
        }
        catch { }
        if (_output != null) _output.Player.CalibrationMs = Settings.CalibrationMs;
    }

    /// <summary>Le volume du lecteur principal change : la sortie de l'ecoute a deux le suit (meme curseur, comme sans connexion).</summary>
    public void SetMasterVolume(double volume)
    {
        _masterVolume = Math.Clamp(volume, 0.0, 1.0);
        try { if (_output != null) _output.Volume = (float)_masterVolume; } catch { }
    }

    /// <summary>L'egaliseur de l'utilisateur change : la sortie de l'ecoute a deux le suit (traitement propre a chacun).</summary>
    public void SetEqualizerEnabled(bool enabled) => _output?.SetEqualizerEnabled(enabled);
    public void SetEqualizerBand(int index, float gainDb) => _output?.SetEqualizerBand(index, gainDb);

    private void Changed() { try { StateChanged?.Invoke(); } catch { } }

    private void SetStatus(string s) { Status = s; Changed(); }

    // ---- Acces thread-safe pour l'interface -------------------------------------------------------------------------

    public List<QueueItem> SnapshotQueue() { lock (_gate) return Queue.ToList(); }

    /// <summary>Sons a venir annonces par l'ami (quand c'est lui le Driver). Affichage seulement.</summary>
    /// <summary>Sons a venir annonces par les autres participants, mis bout a bout. Affichage seulement.</summary>
    public List<QueueItem> SnapshotPeerUpcoming() { lock (_gate) return _upcomingBy.Values.SelectMany(v => v).ToList(); }

    /// <summary>Sons a venir annonces par un participant precis (quand il enchaine, ou avec l'alternance). Affichage seulement : jamais joues d'ici.</summary>
    public List<QueueItem> SnapshotUpcomingOf(string id) { lock (_gate) return _upcomingBy.TryGetValue(id, out var l) ? l.ToList() : new List<QueueItem>(); }

    /// <summary>Le Driver (moi) annonce a l'ami la suite de MES sons (celle que j'enchainerai), pour qu'il l'affiche dans Up next. Rien n'est envoye si la liste n'a pas change.</summary>
    public void PublishUpcoming(List<QueueItem> items, IList<string?>? coverPaths = null)
    {
        var peer = _peer;
        if (peer == null || !_sessionActive) return;
        string sig = string.Join("\n", items.Select(i => i.Uid + "|" + i.Title + "|" + i.Artist + "|" + i.Album + "|" + i.DurMs));
        lock (_gate) { if (sig == _lastUpSig) return; _lastUpSig = sig; }
        peer.SendControl(new CtlMsg { T = "up", Queue = items });
        if (coverPaths != null) SendUpcomingCovers(items, coverPaths);
    }

    /// <summary>
    /// Pochettes des sons a venir : une miniature par son (uid stable = jamais renvoyee tant que la session dure), envoyees l'une apres l'autre dans l'ordre de la liste
    /// et espacees, pour ne pas retarder les messages de lecture (play / pause / position) qui passent par le meme canal.
    /// </summary>
    private void SendUpcomingCovers(List<QueueItem> items, IList<string?> coverPaths)
    {
        var peer = _peer;
        if (peer == null) return;
        var todo = new List<(string Uid, string Path)>();
        lock (_gate)
        {
            for (int i = 0; i < items.Count && i < coverPaths.Count; i++)
            {
                string? path = coverPaths[i];
                if (string.IsNullOrEmpty(path)) continue;
                if (_coverSent.Add(items[i].Uid)) todo.Add((items[i].Uid, path));
            }
        }
        if (todo.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var (uid, path) in todo)
            {
                try
                {
                    byte[]? jpg = await ListenCover.EncodeThumbnailAsync(path);
                    if (jpg != null) lock (_gate) _coverBytes[uid] = jpg;
                    if (jpg == null) continue;
                    string b64 = Convert.ToBase64String(jpg);
                    int total = (b64.Length + ListenCover.ChunkChars - 1) / ListenCover.ChunkChars;
                    for (int i = 0; i < total; i++)
                    {
                        int start = i * ListenCover.ChunkChars;
                        string part = b64.Substring(start, Math.Min(ListenCover.ChunkChars, b64.Length - start));
                        await WaitSendIdleAsync(peer);
                        peer.SendControl(new CtlMsg { T = "cov", Id = uid, A = i, B = total, Text = part });
                        if ((i & 3) == 3) await Task.Delay(5);
                    }
                }
                catch (Exception ex) { try { LogService.Write("Listen", ex, "Envoi de pochette (a venir)"); } catch { } }
                await Task.Delay(60);
            }
        });
    }

    public bool IsMine(QueueItem item) => item.OwnerId == Settings.SelfId;

    /// <summary>Le Track de MA bibliotheque correspondant a un element de la file (pochette, fichier...), s'il m'appartient.</summary>
    public bool TryGetLocalTrack(string uid, out Track? track)
    {
        lock (_gate)
        {
            bool ok = _localTracks.TryGetValue(uid, out var t);
            track = ok ? t : null;
            return ok;
        }
    }

    // ---- Connexion --------------------------------------------------------------------------------------------------

    private ListenPeer NewPeer(bool asHost = false, string? friendId = null)
    {
        bool addToSession;
        lock (_gate) addToSession = asHost && _hub != null && _sessionActive;   // un invite de plus pour une session deja ouverte : on ne coupe rien
        if (!addToSession) Disconnect(false);
        var p = new ListenPeer();
        if (asHost)
        {
            // Cote hote : une liaison par invite, toutes regroupees derriere le GroupHub (qui joue le role de "_peer").
            var hostLink = new PeerLink(p, new ClockSync()) { PendingFor = friendId };
            Volatile.Write(ref hostLink.LastRxTick, Environment.TickCount64);
            GroupHub hub;
            lock (_gate)
            {
                if (_hub == null) { _hub = new GroupHub(); _hub.SlowChanged += HostOnLinkSlow; _peer = _hub; _clock.SetIdentity(); }
                hub = _hub;
            }
            hub.Add(hostLink);
            p.ConnectionChanged += c => OnHostLinkConnection(hostLink, c);
            p.Control += m => OnHostLinkControl(hostLink, m);
            p.Audio += pkt => { Volatile.Write(ref hostLink.LastRxTick, Environment.TickCount64); OnHostLinkAudio(hostLink, pkt); };
            p.FileData += _ => Volatile.Write(ref hostLink.LastRxTick, Environment.TickCount64);   // un transfert en cours prouve aussi que l'ami est la
        }
        else
        {
            p.ConnectionChanged += OnConnectionChanged;
            p.Control += m => { Volatile.Write(ref _lastRxTick, Environment.TickCount64); OnControl(m); };
            p.Audio += pkt => { Volatile.Write(ref _lastRxTick, Environment.TickCount64); _receiver?.OnPacket(pkt); };
            p.FileData += _ => Volatile.Write(ref _lastRxTick, Environment.TickCount64);
        }
        // Les octets d'un fichier sont ecrits sur disque dans une tache a part : le thread de reception reseau (partage avec l'audio) n'est jamais bloque par le disque.
        var fileQueue = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = Task.Run(async () =>
        {
            try { await foreach (var chunk in fileQueue.Reader.ReadAllAsync()) OnFileData(chunk); }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "File de reception de fichier"); } catch { } }
        });
        p.FileData += data =>
        {
            if (asHost)
            {
                // Octets d'un fichier envoye par un invite a un AUTRE invite : l'hote ne fait que les transmettre (jamais ecrits chez lui).
                var fromLink = _hub?.Links.FirstOrDefault(x => ReferenceEquals(x.Peer, p));
                if (fromLink != null && HostRelayFile(fromLink, data)) return;
            }
            fileQueue.Writer.TryWrite(data);
        };
        if (!asHost) { _peer = p; _link = new PeerLink(p, _clock); }
        return p;
    }

    public async Task<string> CreateInviteAsync(string? friendId = null)
    {
        var p = NewPeer(true, friendId);
        SetStatus(Strings.Current.IsFr ? "Préparation de l'invitation…" : "Preparing invitation…");
        _isInviter = true;
        string code = await p.CreateInviteAsync();
        SetStatus(Strings.Current.IsFr ? "Invitation prête : envoie le code, puis colle la réponse." : "Invitation ready: send the code, then paste the reply.");
        return code;
    }

    public async Task<string> AcceptInviteAsync(string code)
    {
        var p = NewPeer();
        SetStatus(Strings.Current.IsFr ? "Préparation de la réponse…" : "Preparing reply…");
        _isInviter = false;
        string reply = await p.AcceptInviteAsync(code);
        SetStatus(Strings.Current.IsFr ? "Réponse prête : renvoie-la à ton ami." : "Reply ready: send it back to your friend.");
        return reply;
    }

    public void CompleteInvite(string replyCode, string? friendId = null)
    {
        var hub = _hub;
        var target = hub != null ? hub.FindPending(friendId)?.Peer : _peer as ListenPeer;
        if (target == null) throw new InvalidOperationException(Strings.Current.IsFr ? "Aucune invitation en cours." : "No invitation in progress.");
        target.CompleteInvite(replyCode);
        SetStatus(Strings.Current.IsFr ? "Connexion en cours…" : "Connecting…");
    }

    public void Disconnect(bool notify = true)
    {
        ISessionPeer? p;
        bool was;
        lock (_gate)
        {
            was = _sessionActive;
            _sessionActive = false;
            p = _peer; _peer = null; _link = null; _hub = null; _roster = null; _curSid = 0;
            try { _pingCts?.Cancel(); } catch { }
            _pingCts = null;
            StopSenderLocked();
            StopTailLocked();
            _xfTriggeredUid = ""; _effEndUid = ""; _effEndMs = 0;
            Interlocked.Exchange(ref _pendingOverlapFadeMs, 0);
            _grids.Clear(); _deferredNext = null; _pendingBeatMix = false;
            Interlocked.Increment(ref _planEpoch);
            try { _output?.Stop(); } catch { }
            _receiver?.Reset();
            Queue.Clear();
            _localFiles.Clear();
            _history.Clear();
            AbortReceive();
            _localTracks.Clear();
            _coverSent.Clear();
            _coverFiles.Clear();
            _coverParts.Clear();
            ClearGroupCaches();
            try { if (Directory.Exists(ListenCover.CacheDir)) Directory.Delete(ListenCover.CacheDir, true); } catch { }
            ScheduleStreamCopiesCleanup();
            Current = null;
            IsPaused = false;
            Driver = "";
            _upcomingBy.Clear(); _lastUpSig = "";
            PeerName = ""; PeerId = "";
            _clock.Reset();
            Volatile.Write(ref _peerFadeMs, 0); _lastSentFade = -1; _nzBy.Clear(); _xfBy.Clear(); _peerWantsNormalization = false;
        }
        if (p != null)
        {
            if (p is ListenPeer lp) lp.ConnectionChanged -= OnConnectionChanged;
            if (notify && was)
            {
                // Depart voulu (« Quitter la session ») : on previent l'ami pour qu'il ait sa bulle « a quitte la session », puis on ferme la liaison apres un court delai (le temps que le message parte).
                try { p.SendControl(new CtlMsg { T = "bye" }); } catch { }
                var closing = p;
                _ = Task.Run(async () => { await Task.Delay(200); try { closing.Dispose(); } catch { } });
            }
            else
            {
                try { p.Dispose(); } catch { }
            }
        }
        EndSessionFx();   // remet mes reglages d'avant la session (mode soiree, silences)
        if (notify) SetStatus(Strings.Current.IsFr ? "Déconnecté." : "Disconnected.");
        if (was) { try { SessionChanged?.Invoke(false); } catch { } }
    }

    private void OnConnectionChanged(bool connected)
    {
        if (connected)
        {
            EnsureOutput();
            lock (_gate) { if (_sessionActive) return; _sessionActive = true; _lastUpSig = ""; }
            try { LogService.Write("Listen", "Session connectee (canal fichiers pret : " + (_peer?.IsFileReady == true) + ", moi : " + Settings.SelfId + ")"); } catch { }
            // Prechauffage : la 1re ouverture de la sortie WASAPI (+ suivi des peripheriques) et le 1er passage dans le codec Opus (compilation JIT) peuvent prendre
            // des centaines de ms. Faits au moment du 1er son, ils retardaient les premieres trames qui etaient alors jetees (debut du tout premier son de la session
            // coupe pendant plusieurs secondes, alors que le temps defile). On les fait des la connexion, en arriere-plan.
            var warmOutput = _output;
            _ = Task.Run(() =>
            {
                ListenWarmup.Opus();
                try { warmOutput?.Start(); } catch { }
            });
            Volatile.Write(ref _lastRxTick, Environment.TickCount64);
            BeginSessionFx();   // mode soiree / silences desactives des deux cotes ; ensuite ils se reglent en commun
            _peer?.SendControl(new CtlMsg { T = "hello", Id = Settings.SelfId, Name = Settings.Name, V = ProtocolVersion });
            StartPing();
            SetStatus(Strings.Current.IsFr ? "Connecté." : "Connected.");
            try { SessionChanged?.Invoke(true); } catch { }
        }
        else
        {
            try { LogService.Write("Listen", "Liaison perdue / fermee (session active : " + _sessionActive + ")"); } catch { }
            bool leftWhileActive; string leaverName;
            lock (_gate) { leftWhileActive = _sessionActive; leaverName = PeerName; }
            Disconnect(false);
            SetStatus(Strings.Current.IsFr ? "Connexion perdue." : "Connection lost.");
            // La liaison s'est fermee en pleine session sans message d'au revoir (crash, coupure reseau...) : bulle pour l'autre personne.
            if (leftWhileActive) NotifyUser(string.IsNullOrWhiteSpace(leaverName) ? "?" : leaverName, Strings.Current.IsFr ? "a quitté la session (connexion perdue)." : "left the session (connection lost).");
        }
    }

    private void EnsureOutput()
    {
        if (_output == null)
        {
            _output = new ListenOutput { Volume = (float)_masterVolume };
            _output.Player.CalibrationMs = Settings.CalibrationMs;
            _receiver = new ListenStreamReceiver(_output.Player, _clock);
        }
    }

    private void StartPing()
    {
        try { _pingCts?.Cancel(); } catch { }
        var cts = new CancellationTokenSource();
        _pingCts = cts;
        _sentNormalization = -1;   // nouvelle liaison : je redis a l'ami si je veux la normalisation
        _ = Task.Run(async () =>
        {
            int n = 0;
            while (!cts.IsCancellationRequested)
            {
                _peer?.SendControl(new CtlMsg { T = "ping", A = ListenClock.NowMs });
                if (n == 0) _peer?.SendControl(new CtlMsg { T = "alt", A = AlternateMix ? 1 : 0, B = _isInviter ? 0 : 1 });   // reconciliation de l'alternance a la connexion
                if (n == 0 && _isInviter && RepeatModeProvider != null)   // mode de lecture : celui de la personne qui invite devient celui des deux
                {
                    try { _peer?.SendControl(new CtlMsg { T = "rep", A = RepeatModeProvider(), B = 1 }); } catch { }
                }
                n++;
                try { await Task.Delay(n < 16 ? 100 : 2000, cts.Token); } catch { break; }   // synchro d'horloge rapide au debut (~1,6 s) puis ping lent
            }
        });
        // Surveillance rapide : changement d'options communes + declenchement du fondu enchaine (quelques dixiemes de seconde de precision).
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { WatchNormalization(); WatchLocalFx(); WatchFade(); CrossfadeTick(); WatchPeerAlive(); }
                catch (Exception ex) { try { LogService.Write("Listen", ex, "Fondu / options"); } catch { } }
                try { await Task.Delay(100, cts.Token); } catch { break; }
            }
        });
    }

    // ---- Messages ---------------------------------------------------------------------------------------------------

    private void OnControl(CtlMsg m)
    {
        try
        {
            switch (m.T)
            {
                case "hello":
                    PeerId = m.Id ?? ""; if (_roster == null) PeerName = string.IsNullOrWhiteSpace(m.Name) ? "?" : m.Name!;
                    { var lk = _link; if (lk != null) { lk.Id = PeerId; lk.Name = PeerName; lk.Protocol = m.V ?? 2; } }
                    Changed();
                    break;
                case "nz":
                    // L'ami veut (ou ne veut plus) la normalisation : s'il la veut, je calcule le gain de MON son en cours.
                    // Un participant veut (ou ne veut plus) la normalisation : je calcule le gain de MON son en cours des qu'au moins un le veut.
                    { bool want = (m.A ?? 0) > 0.5; lock (_gate) { _nzBy[m.From ?? PeerId] = want; _peerWantsNormalization = _nzBy.Values.Any(v => v); } }
                    if (_peerWantsNormalization) PublishGain();
                    break;
                case "ng":
                    // Gain du son que l'ami me diffuse.
                    if (m.Sid.HasValue && m.A.HasValue) { EnsureOutput(); _output!.Player.SetStreamGain(m.Sid.Value, m.A.Value); }
                    break;
                case "getfile":
                    if (m.Id != null) lock (_promptGate) _fileRequester[m.Id] = m.From ?? PeerId;   // qui demande ce son (en session a plusieurs, l'hote relaie avec l'expediteur d'origine)
                    HandleFileRequest(m.Id);
                    break;
                case "fileinfo": BeginReceive(m); break;
                case "filego": _fileGo?.TrySetResult(true); break;
                case "filefail":
                {
                    FileRecv? failing;
                    lock (_recvGate) failing = _recv;
                    if (failing != null && failing.Uid == m.Id)
                        FailReceive(failing, string.IsNullOrWhiteSpace(m.Text) ? (Strings.Current.IsFr ? "Ton ami n'a pas pu envoyer ce fichier." : "Your friend could not send this file.") : m.Text!);
                    break;
                }
                case "bye":
                {
                    // L'ami quitte (fermeture de l'appli...) : on sort de la session tout de suite.
                    string who = PeerName;
                    _ = Task.Run(() => EndByPeer(who, false));
                    break;
                }
                case "ping":
                    _peer?.SendControl(new CtlMsg { T = "pong", A = m.A, B = ListenClock.NowMs });
                    break;
                case "pong":
                    if (m.A.HasValue && m.B.HasValue) { _clock.AddSample(m.A.Value, m.B.Value, ListenClock.NowMs); Changed(); }
                    break;
                case "nudge":
                    NotifyUser(NameOf(m.From), string.IsNullOrWhiteSpace(m.Text) ? (Strings.Current.IsFr ? "t'envoie un signe 👋" : "nudged you 👋") : m.Text!);
                    break;
                case "react":
                    try { ReactionReceived?.Invoke(NameOf(m.From), m.Text ?? "", m.Name ?? ""); } catch { }
                    FlashTaskbar();
                    break;
                case "chain":
                {
                    // L'ami n'avait aucun son a enchainer : c'est a moi (si plus rien ne joue et que la file commune est vide).
                    bool idle;
                    lock (_gate) idle = Current == null && _sender == null && Queue.Count == 0;
                    var chainWin = App.MainWindowInstance;
                    if (!idle || !AlternateMix || chainWin == null) break;
                    chainWin.DispatcherQueue.TryEnqueue(() =>
                    {
                        bool still;
                        lock (_gate) still = Current == null && _sender == null && Queue.Count == 0;
                        if (!still) return;
                        _chainPassed = true;
                        try { FallbackAdvance?.Invoke(); }
                        catch (Exception ex) { try { LogService.Write("Listen", ex, "Enchainement (relais)"); } catch { } }
                        finally { _chainPassed = false; }
                    });
                    break;
                }
                case "alt":
                    {
                        // B = 1 : annonce a la connexion (reconciliation : active si l'un des deux l'avait) ; sinon : l'ami vient de la changer.
                        bool theirs = (m.A ?? 0) > 0.5;
                        bool hello = (m.B ?? 0) > 0.5;
                        bool altBefore, altAfter;
                        lock (_gate) { altBefore = AlternateMix; AlternateMix = hello ? (AlternateMix || theirs) : theirs; altAfter = AlternateMix; _lastUpSig = ""; }
                        SaveSettings();
                        if (altBefore != altAfter)
                            NotifyUser(NameOf(m.From), altAfter
                                ? (Strings.Current.IsFr ? "Alternance des sons activée." : "Alternate tracks turned on.")
                                : (Strings.Current.IsFr ? "Alternance des sons désactivée." : "Alternate tracks turned off."));
                        Changed();
                    }
                    break;
                case "rep":
                    {
                        int repMode = (int)Math.Round(m.A ?? 0);
                        try { RepeatModeReceived?.Invoke(repMode); } catch { }
                    }
                    break;
                case "drv":
                    lock (_gate) { Driver = m.Id ?? ""; if (!AlternateMix) _upcomingBy.Clear(); }   // (avec l'alternance, la suite de l'ami reste valable)   // la liste annoncee avant ne vaut plus : le nouveau Driver renvoie la sienne
                    Changed();
                    break;
                case "up":
                    // Sons a venir du Driver (l'ami) : seulement affiches dans Up next.
                    lock (_gate) _upcomingBy[m.From ?? PeerId] = m.Queue ?? new();
                    Changed();
                    break;
                case "qadd":
                    if (m.Item != null)
                    {
                        lock (_gate) { if (Current?.Uid != m.Item.Uid && !Queue.Any(q => q.Uid == m.Item.Uid)) Queue.Add(m.Item); }
                        Changed();
                        StartNextIfMine();
                    }
                    break;
                case "qrem":
                    if (m.Id != null) RemoveItem(m.Id, false);
                    break;
                case "qset":
                    lock (_gate)
                    {
                        Queue.Clear();
                        if (m.Queue != null) Queue.AddRange(m.Queue.Where(q => q.Uid != Current?.Uid));
                    }
                    Changed();
                    StartNextIfMine();
                    break;
                case "play":
                    if (m.Item != null)
                    {
                        int fade = (int)(m.A ?? 0);
                        bool overlap;
                        CancelPlans();                       // l'ami lance un son : mes plans de mix en attente tombent
                        lock (_gate) _deferredNext = null;
                        lock (_gate)
                        {
                            // Fondu enchaine annonce par l'ami : son ancien flux (le mien ou le sien) finit de jouer, les deux sont mixes.
                            overlap = fade > 0 && Current != null && !IsPaused;
                            if (overlap) MoveToTailLocked(fade, (m.K ?? 0) > 0 ? 2500 : 0);
                            else { StopSenderLocked(); StopTailLocked(); }   // l'ami a pris la main : je ne diffuse plus rien
                            if (m.Act == "back") RemoveFromHistoryLocked(m.Item.Uid);                                  // retour en arriere : le son revient d'entre les deja-joues
                            else if (Current != null && Current.Uid != m.Item.Uid) PushHistoryLocked(Current);   // le son remplace entre dans l'historique
                            Current = m.Item; _curSid = m.Sid ?? 0;
                            IsPaused = false;
                            Queue.RemoveAll(q => q.Uid == m.Item.Uid);
                            Interlocked.Increment(ref _startEpoch);
                            _xfTriggeredUid = ""; _effEndUid = ""; _effEndMs = 0;
                        }
                        EnsureOutput();
                        _output!.Start();
                        if (!overlap) { _receiver!.RetireAll(m.Sid ?? int.MinValue); _receiver.ResetForNewStream(m.Sid ?? int.MinValue); }   // paquets en retard de l'ancien flux : ignores ; les trames du nouveau flux deja arrivees (avant "play") sont gardees
                        _receiver!.CurrentSid = m.Sid ?? int.MinValue;
                        _output.Player.BeginLane(m.Sid ?? 0, overlap ? ((m.K ?? 0) > 0 ? fade : OwnFadeIn(fade)) : 0, overlap ? (m.K ?? 0) : 0, m.Bm ?? 0);
                        PauseMainEngine();
                        Changed();
                    }
                    break;
                case "fx":
                    // L'ami change le mode soiree / le saut des silences : meme valeur chez moi (et dans mes reglages).
                    if (_fxActive)
                    {
                        _fxParty = (m.A ?? 0) > 0.5;
                        _fxSkip = (m.B ?? 0) > 0.5;
                        ApplyFxToSettings(_fxParty, _fxSkip);
                    }
                    break;
                case "xf":
                    // Duree de fondu enchaine de l'ami (0 = desactive) : le fondu est actif des qu'UN des deux l'a active.
                    if (m.A.HasValue) { int fv = (int)Math.Clamp(m.A.Value, 0, 12000); lock (_gate) { _xfBy[m.From ?? PeerId] = fv; Volatile.Write(ref _peerFadeMs, _xfBy.Values.DefaultIfEmpty(0).Max()); } }   // le plus long de tous
                    break;
                case "eff":
                    // Fin utile du son en cours (apres suppression du silence final), pour declencher le fondu au bon moment.
                    if (m.Id != null && m.A.HasValue) lock (_gate) { _effEndUid = m.Id; _effEndMs = m.A.Value; }
                    break;
                case "grid":
                    // Grille de temps du son en cours, analysee par son proprietaire (tempo + position d'un temps vers la fin) : sert au mix cale.
                    if (m.Id != null && m.A.HasValue && m.B.HasValue) lock (_gate) { _grids[m.Id] = (m.A.Value, m.B.Value); }
                    break;
                case "cov":
                    HandleCoverChunk(m);
                    break;
                case "flush":
                    CancelPlans();
                    lock (_gate) StopTailLocked();
                    _receiver?.FlushForSeek(m.A);   // A = position visee (deplacement) : la barre y va directement, sans repasser par 0
                    break;
                case "state":
                    IsPaused = m.Act == "pause";
                    if (IsPaused) CancelPlans();
                    Changed();
                    break;
                case "end":
                {
                    string? lastOwner;
                    bool stale;
                    lock (_gate)
                    {
                        // Fin d'un ancien flux deja remplace par le son suivant (fondu enchaine) : on ne touche pas au son en cours.
                        stale = m.Id != null && Current != null && Current.Uid != m.Id;
                        lastOwner = string.IsNullOrEmpty(Current?.OwnerId) ? (m.From ?? PeerId) : Current!.OwnerId;   // celui qui envoie "end" est le proprietaire du son (Current peut deja etre vide : sans ca l'alternance retombait sur le Driver)
                        if (!stale && Current != null && m.Act != "fail") PushHistoryLocked(Current);
                        if (m.Id != null) Queue.RemoveAll(q => q.Uid == m.Id);
                        if (!stale) { Current = null; IsPaused = false; }
                    }
                    if (stale) break;
                    Changed();
                    if (m.Act == "fail") break;   // le son de l'ami n'a pas pu etre lu : on n'enchaine pas avec un autre son a sa place
                    AfterEnded(lastOwner);
                    break;
                }
                case "upreq":
                    lock (_gate) _lastUpSig = "";   // un nouvel arrivant a besoin de ma suite : je la reannonce
                    Changed();
                    break;
                case "slow":
                    // L'hote m'a prevenu que ma connexion est trop lente pour suivre : il ne m'envoie plus l'audio en retard (les autres ne sont pas touches).
                    NotifyUser("Resona", Strings.Current.IsFr ? "Ta connexion ne suit pas : le son saute chez toi, pas chez les autres. Rapproche-toi du Wi-Fi ou coupe ce qui utilise le réseau." : "Your connection can't keep up: audio skips on your side, not for the others. Move closer to the Wi-Fi or stop other network use.");
                    break;
                case "roster":
                    HandleRoster(m.Members);   // session a plusieurs : liste des participants annoncee par l'hote
                    break;
                case "full":
                    HandleRefused(m.Text);     // l'hote refuse mon arrivee (session pleine, version trop ancienne...)
                    break;
                case "req":
                    HandleRemoteRequest(m);
                    break;
            }
        }
        catch (Exception ex) { try { LogService.Write("Listen", ex, "Controle"); } catch { } }
    }

    private void HandleRemoteRequest(CtlMsg m)
    {
        if (!Settings.AllowRemoteControl) return;
        switch (m.Act)
        {
            case "pause": if (_sender != null) TogglePause(true); break;
            case "resume": if (_sender != null) TogglePause(false); break;
            case "next": if (_sender != null) SkipCurrent(false); break;   // le demandeur a deja annonce qu'il est le "Driver"
            case "seek": if (_sender != null && m.A.HasValue) Seek(TimeSpan.FromMilliseconds(m.A.Value)); break;
            case "playitem": PlayQueueItemLocal(m.Id); break;
            case "playprev": PlayHistoryLocal(m.Id); break;   // le demandeur a deja annonce qu'il est le "Driver"
        }
    }

    // ---- File partagee ----------------------------------------------------------------------------------------------

    private void BroadcastQueue()
    {
        List<QueueItem> copy;
        lock (_gate) copy = Queue.ToList();
        _peer?.SendControl(new CtlMsg { T = "qset", Queue = copy });
    }

    public void AddOwnTrack(Track track)
    {
        if (!IsConnected || string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath)) return;
        var item = new QueueItem
        {
            OwnerId = Settings.SelfId,
            Title = track.Title ?? "",
            Artist = track.Artist ?? "",
            Album = track.Album ?? "",
            DurMs = (int)track.Duration.TotalMilliseconds
        };
        lock (_gate) { Queue.Add(item); _localFiles[item.Uid] = track.FilePath; _localTracks[item.Uid] = track; }
        _peer?.SendControl(new CtlMsg { T = "qadd", Item = item });
        SendCover(item, track);
        Changed();
        StartNextIfMine();
    }

    public void RemoveItem(string uid, bool broadcast = true)
    {
        bool wasCurrentMine = false;
        lock (_gate)
        {
            Queue.RemoveAll(q => q.Uid == uid);
            if (Current?.Uid == uid && _sender != null) wasCurrentMine = true;
            else { _localFiles.Remove(uid); _localTracks.Remove(uid); }
        }
        if (broadcast) _peer?.SendControl(new CtlMsg { T = "qrem", Id = uid });
        if (wasCurrentMine) SkipCurrent(false);
        Changed();
    }

    public void ClearQueue()
    {
        lock (_gate)
        {
            foreach (var q in Queue) { _localFiles.Remove(q.Uid); _localTracks.Remove(q.Uid); }
            Queue.Clear();
        }
        BroadcastQueue();
        Changed();
    }

    /// <summary>Applique un nouvel ordre (glisser-deposer) a la file commune et le propage a l'ami.</summary>
    public void ReorderQueue(IEnumerable<string> orderedUids)
    {
        lock (_gate)
        {
            var map = Queue.ToDictionary(q => q.Uid);
            var ordered = new List<QueueItem>();
            foreach (string uid in orderedUids)
                if (map.Remove(uid, out var it)) ordered.Add(it);
            ordered.AddRange(map.Values);   // ce qui n'etait pas dans la liste (ajout simultane) reste a la fin
            Queue.Clear();
            Queue.AddRange(ordered);
        }
        BroadcastQueue();
        Changed();
    }

    /// <summary>Lance tout de suite un son de MA bibliotheque (clic sur un son, lecture d'une liste...). manual = false pour un enchainement automatique.</summary>
    public void PlayOwnNow(Track track, bool manual)
    {
        if (!IsConnected || string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath))
        {
            try { LogService.Write("Listen", "Lecture ignoree (" + track.Title + ") : session connectee = " + IsConnected + ", fichier present = " + (!string.IsNullOrEmpty(track.FilePath) && File.Exists(track.FilePath))); } catch { }
            return;
        }
        PlayOwnNowCore(track, manual);
    }

    private void PlayOwnNowCore(Track track, bool manual)
    {
        if (!IsConnected || string.IsNullOrEmpty(track.FilePath) || !File.Exists(track.FilePath)) return;
        var item = new QueueItem
        {
            OwnerId = Settings.SelfId,
            Title = track.Title ?? "",
            Artist = track.Artist ?? "",
            Album = track.Album ?? "",
            DurMs = (int)track.Duration.TotalMilliseconds
        };
        lock (_gate) { _localFiles[item.Uid] = track.FilePath; _localTracks[item.Uid] = track; }
        if (manual) SetDriverSelf();
        if (_pendingBeatMix)
        {
            // Enchainement anticipe en mode soiree : le son est choisi, mais son lancement est planifie (mix cale sur les temps).
            _pendingBeatMix = false;
            QueueItem? curNow;
            lock (_gate) curNow = Current;
            if (curNow != null) { BeginBeatMix(curNow, item, track.FilePath, true); return; }
        }
        StartStreaming(item, track.FilePath);
    }

    /// <summary>Clic sur un son de la file commune : il passe tout de suite (c'est son proprietaire qui le diffuse).</summary>
    public void PlayQueueItemNow(string uid)
    {
        QueueItem? it;
        string? path = null;
        lock (_gate) it = Queue.FirstOrDefault(q => q.Uid == uid);
        if (it == null) return;
        SetDriverSelf();
        bool mine;
        lock (_gate) mine = it.OwnerId == Settings.SelfId && _localFiles.TryGetValue(uid, out path);
        if (mine && path != null) StartStreaming(it, path);
        else _peer?.SendControl(new CtlMsg { T = "req", Act = "playitem", Id = uid, To = Tgt(OwnerOfUid(uid)) });
    }

    private void PlayQueueItemLocal(string? uid)
    {
        if (uid == null) return;
        QueueItem? it;
        string? path = null;
        lock (_gate)
        {
            it = Queue.FirstOrDefault(q => q.Uid == uid);
            if (it == null || it.OwnerId != Settings.SelfId || !_localFiles.TryGetValue(uid, out path)) return;
        }
        if (path != null) StartStreaming(it, path);
    }

    private void SetDriverSelf()
    {
        lock (_gate) { Driver = Settings.SelfId; if (!AlternateMix) _upcomingBy.Clear(); _lastUpSig = ""; }
        _peer?.SendControl(new CtlMsg { T = "drv", Id = Settings.SelfId });
    }

    private void StartNextIfMine()
    {
        QueueItem? next;
        string? path = null;
        lock (_gate)
        {
            if (Current != null || _sender != null || Queue.Count == 0) return;
            next = Queue[0];
            if (next.OwnerId != Settings.SelfId) return;     // c'est a l'autre pair de lancer
            if (!_localFiles.TryGetValue(next.Uid, out path)) return;
        }
        StartStreaming(next, path);
    }

    /// <summary>Un son vient de se terminer (ou d'etre passe) : file commune en priorite, sinon la personne "Driver" enchaine avec ses propres sons.</summary>
    private void AfterEnded(string? lastOwnerId)
    {
        (QueueItem Item, string Path)? def;
        lock (_gate) { def = _deferredNext; _deferredNext = null; }
        if (def.HasValue) { StartStreaming(def.Value.Item, def.Value.Path); return; }   // son deja choisi a l'avance, mix annule : on l'enchaine normalement
        StartNextIfMine();
        bool needFallback;
        lock (_gate) needFallback = Current == null && _sender == null && Queue.Count == 0;
        if (!needFallback) return;
        string driver = ChainerId(lastOwnerId);
        if (driver != Settings.SelfId) return;
        var win = App.MainWindowInstance;
        if (win == null) return;
        win.DispatcherQueue.TryEnqueue(() =>
        {
            bool still;
            lock (_gate) still = Current == null && _sender == null && Queue.Count == 0;
            if (still) { try { FallbackAdvance?.Invoke(); } catch (Exception ex) { try { LogService.Write("Listen", ex, "Enchainement"); } catch { } } }
        });
    }

    private void StartStreaming(QueueItem item, string path, ListenBeatPlan? plan = null, bool back = false)
    {
        CancelPlans();
        path = MakeStreamCopy(path);   // le son est diffuse depuis une copie : l'original reste libre (modification des tags / de la pochette pendant la diffusion)
        int pendingFade = Interlocked.Exchange(ref _pendingOverlapFadeMs, 0);   // > 0 : enchainement anticipe avec fondu enchaine
        int fadeMs = plan != null ? (int)plan.MixMs : pendingFade;              // mix cale : la voie entrante dure le temps du mix
        EnsureOutput();
        PauseMainEngine();
        int sid = Random.Shared.Next(1, int.MaxValue);
        var peer = _peer;
        if (peer == null) return;
        bool overlap;
        lock (_gate) overlap = fadeMs > 0 && Current != null && !IsPaused;
        if (!overlap) plan = null;                                  // rien a mixer (le son precedent est deja fini) : lecture normale
        _output!.Start();
        if (!overlap) _output.Player.Flush();                      // pas de fondu : on repart de zero ; sinon l'ancien son continue de jouer pendant le fondu
        if (!overlap) _receiver?.RetireAll(sid);   // paquets en retard de l'ancien flux de l'ami : ignores (sinon ils se melangent au nouveau son)
        _output.Player.BeginLane(sid, overlap ? (plan == null ? OwnFadeIn(fadeMs) : fadeMs) : 0, plan?.Beats ?? 0, plan?.BeatMs ?? 0);
        ListenStreamSender? sender = null;
        sender = new ListenStreamSender(
            path, sid, Settings.DelayMs, Settings.BitrateKbps * 1000,
            pkt => peer.SendAudio(pkt),
            () => peer.BufferedAmount,
            (pcm, playAt) => _output.Player.Enqueue(sid, playAt, pcm),
            seekMs => { _output.Player.Flush(); peer.SendControl(new CtlMsg { T = "flush", A = seekMs }); },
            item.DurMs, plan == null && TrimNow(), ms => OnEffectiveEnd(item.Uid, ms), plan);
        sender.Ended += () => OnSenderEnded(item, sender);
        if (plan == null) sender.StartGate = () => _clock.IsSettled;   // 1er son juste apres la connexion : on attend l'horloge (mix cale : jamais, son horaire deja fixe)
        lock (_gate)
        {
            if (overlap) MoveToTailLocked(fadeMs, plan != null ? 2500 : 0);
            else { StopSenderLocked(); StopTailLocked(); }
            Queue.RemoveAll(q => q.Uid == item.Uid);
            if (back) RemoveFromHistoryLocked(item.Uid);
            else if (Current != null && Current.Uid != item.Uid) PushHistoryLocked(Current);
            _sender = sender; Current = item; IsPaused = false; _curSid = sid;
            Interlocked.Increment(ref _startEpoch);
            _xfTriggeredUid = ""; _effEndUid = ""; _effEndMs = 0;
            _deferredNext = null;
        }
        peer.SendControl(new CtlMsg { T = "play", Item = item, Sid = sid, A = overlap ? fadeMs : (double?)null, K = plan?.Beats, Bm = plan?.BeatMs, Act = back ? "back" : null });
        Track? ownTrack;
        lock (_gate) _localTracks.TryGetValue(item.Uid, out ownTrack);
        SendCover(item, ownTrack);
        _gainStream = (sid, item.Uid, path);
        PublishGain();
        sender.Start(TimeSpan.Zero);
        // Mode soiree : j'analyse MON fichier pour annoncer sa grille de temps a l'ami (utile si le mix suivant est cale sur les temps).
        if (_fxParty) _ = Task.Run(() => AnnounceGrid(item, path));
        Changed();
    }

    // ---- Normalisation ---------------------------------------------------------------------------------------------
    // Seul celui qui diffuse a le fichier : c'est lui qui calcule le gain, des qu'un des deux a la normalisation activee.
    // Chacun l'applique ensuite (ou non) selon son propre reglage.

    // ---- Copie de diffusion ----------------------------------------------------------------------------------------------
    // Le son diffuse est lu depuis une COPIE du fichier. Modifier les tags / la pochette de l'original pendant qu'il passe dans la session reecrivait le fichier sous les pieds du
    // decodeur : ecriture refusee ("fichier utilise par un autre processus") ou octets decales en cours de lecture (son coupe chez tout le monde, plantage possible).

    private static string StreamCopyDir => Path.Combine(AppPaths.AppDataDir, "together-stream");
    private readonly List<string> _streamCopies = new();
    private const long MaxStreamCopyBytes = 400L * 1024 * 1024;

    private string MakeStreamCopy(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > MaxStreamCopyBytes) return path;
            Directory.CreateDirectory(StreamCopyDir);
            string dest = Path.Combine(StreamCopyDir, Guid.NewGuid().ToString("N") + fi.Extension);
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                src.CopyTo(dst, 1 << 20);
            List<string> stale;
            lock (_gate)
            {
                _streamCopies.Add(dest);
                int extra = _streamCopies.Count - 3;   // le flux en cours, la queue d'un fondu et le precedent
                stale = extra > 0 ? _streamCopies.GetRange(0, extra) : new List<string>();
                if (extra > 0) _streamCopies.RemoveRange(0, extra);
            }
            foreach (string old in stale) { try { File.Delete(old); } catch { } }   // encore lue : elle sera supprimee avec le dossier
            return dest;
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Copie de diffusion : lecture directe du fichier"); } catch { }
            return path;
        }
    }

    /// <summary>Fin de session : les copies de diffusion sont supprimees (apres un court delai, le temps que les lecteurs ferment leurs fichiers).</summary>
    private void ScheduleStreamCopiesCleanup()
    {
        lock (_gate) _streamCopies.Clear();
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            if (_sessionActive) return;
            try { if (Directory.Exists(StreamCopyDir)) Directory.Delete(StreamCopyDir, true); } catch { }
        });
    }

    private int _sentNormalization = -1;
    private volatile bool _peerWantsNormalization;
    private (int Sid, string Uid, string Path)? _gainStream;   // dernier flux que J'AI diffuse

    private void WatchNormalization()
    {
        int mine = App.Settings?.Current?.NormalizationEnabled == true ? 1 : 0;
        if (mine == _sentNormalization) return;
        _sentNormalization = mine;
        _peer?.SendControl(new CtlMsg { T = "nz", A = mine });
        if (mine == 1) PublishGain();
    }

    private void PublishGain()
    {
        var stream = _gainStream;
        bool mine = App.Settings?.Current?.NormalizationEnabled == true;
        if (stream == null || (!mine && !_peerWantsNormalization)) return;
        var (sid, uid, path) = stream.Value;
        Track? track;
        lock (_gate) _localTracks.TryGetValue(uid, out track);
        _ = Task.Run(async () =>
        {
            try
            {
                double gain;
                if (track != null && track.IsAnalyzed) gain = track.NormalizationGainDb;
                else
                {
                    gain = await App.Normalization.AnalyzeAsync(path, highPriority: true);
                    if (track != null)
                    {
                        track.NormalizationGainDb = gain;
                        track.IsAnalyzed = true;
                        if (!track.IsExternal) await App.Cache.UpdateTrackAsync(track);
                    }
                }
                if (!double.IsFinite(gain)) return;
                _output?.Player.SetStreamGain(sid, gain);
                if (_peerWantsNormalization) _peer?.SendControl(new CtlMsg { T = "ng", Sid = sid, A = gain });
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Normalisation"); } catch { } }
        });
    }

    private void OnSenderEnded(QueueItem item, ListenStreamSender? which)
    {
        lock (_gate)
        {
            if (which != null && !ReferenceEquals(_sender, which)) return;   // ce flux a deja ete remplace
            StopSenderLocked();
            Queue.RemoveAll(q => q.Uid == item.Uid);
            if (which == null || !which.Failed) PushHistoryLocked(item);   // le son termine rejoint l'historique (bouton "precedent")
            // (_localFiles / _localTracks gardes jusqu'a la fin de la session : il faut pouvoir rejouer ce son avec "precedent")
            Current = null;
            IsPaused = false;
        }
        _peer?.SendControl(new CtlMsg { T = "end", Id = item.Uid, Act = (which != null && which.Failed) ? "fail" : null });
        Changed();
        if (which != null && which.Failed)
        {
            // Son illisible : on ne lance PAS un autre son a la place (la chaine d'enchainement retombait sur un son tire au hasard).
            try { LogService.Write("Listen", "Lecture impossible : " + item.Title); } catch { }
            NotifyUser(item.Title, Strings.Current.IsFr ? "Impossible de lire ce son." : "Could not play this track.");
            StartNextIfMine();   // la file commune (choisie par vous) continue normalement
            return;
        }
        AfterEnded(item.OwnerId);
    }

    // ---- Pochettes ---------------------------------------------------------------------------------------------------

    /// <summary>Chemin de la pochette recue de l'ami pour un element de la file, si elle est deja arrivee.</summary>
    public bool TryGetCoverPath(string uid, out string path)
    {
        lock (_gate)
        {
            bool ok = _coverFiles.TryGetValue(uid, out var p);
            path = ok ? p! : "";
            return ok;
        }
    }

    /// <summary>Envoie a l'ami une miniature de la pochette de MON son (le fichier audio ne part jamais, seulement ~30 Ko d'image).</summary>
    private void SendCover(QueueItem item, Track? track)
    {
        var peer = _peer;
        string? coverPath = track?.CoverArtPath;
        if (peer == null || string.IsNullOrEmpty(coverPath)) return;
        lock (_gate) { if (!_coverSent.Add(item.Uid)) return; }
        _ = Task.Run(async () =>
        {
            try
            {
                byte[]? jpg = await ListenCover.EncodeThumbnailAsync(coverPath);
                if (jpg != null) lock (_gate) _coverBytes[item.Uid] = jpg;   // gardee pour un invite qui arrivera plus tard (voir HostSendCovers)
                if (jpg == null) return;
                string b64 = Convert.ToBase64String(jpg);
                int total = (b64.Length + ListenCover.ChunkChars - 1) / ListenCover.ChunkChars;
                for (int i = 0; i < total; i++)
                {
                    int start = i * ListenCover.ChunkChars;
                    string part = b64.Substring(start, Math.Min(ListenCover.ChunkChars, b64.Length - start));
                    await WaitSendIdleAsync(peer);
                    peer.SendControl(new CtlMsg { T = "cov", Id = item.Uid, A = i, B = total, Text = part });
                    if ((i & 3) == 3) await Task.Delay(5);
                }
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Envoi de pochette"); } catch { } }
        });
    }

    /// <summary>
    /// Les pochettes passent par la MEME file d'envoi SCTP que l'audio (SIPSorcery n'a qu'une file FIFO pour tous les canaux, sans priorite, et une fenetre de congestion
    /// minuscule au debut de la connexion). Des centaines de Ko de pochettes en attente retardaient donc les paquets audio de plusieurs secondes (trames jetees,
    /// debut du 1er son coupe) et faisaient depasser le seuil de tampon de l'emetteur audio (qui s'arretait de lire). Les pochettes ne partent donc que quand la file est vide.
    /// </summary>
    private static async Task WaitSendIdleAsync(ISessionPeer peer, int maxWaitMs = 20000)
    {
        double until = ListenClock.NowMs + maxWaitMs;
        while (peer.BufferedAmount > 4096UL && ListenClock.NowMs < until) await Task.Delay(15);
    }

    private void HandleCoverChunk(CtlMsg m)
    {
        string? uid = m.Id;
        if (string.IsNullOrEmpty(uid) || uid.Length > 64 || !uid.All(Uri.IsHexDigit)) return;   // l'identifiant sert de nom de fichier
        if (!m.A.HasValue || !m.B.HasValue || m.Text == null) return;
        int index = (int)m.A.Value, total = (int)m.B.Value;
        if (total < 1 || total > 64 || index < 0 || index >= total) return;
        string? path;
        lock (_gate)
        {
            if (!_coverParts.TryGetValue(uid, out var parts) || parts.Length != total)
            {
                parts = new string?[total];
                _coverParts[uid] = parts;
            }
            parts[index] = m.Text;
            if (parts.Any(p => p == null)) return;
            _coverParts.Remove(uid);
            try
            {
                byte[] jpg = Convert.FromBase64String(string.Concat(parts));
                if (jpg.Length > 512 * 1024) return;
                Directory.CreateDirectory(ListenCover.CacheDir);
                path = Path.Combine(ListenCover.CacheDir, uid + ".jpg");
                File.WriteAllBytes(path, jpg);
                _coverFiles[uid] = path;
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Reception de pochette"); } catch { } return; }
        }
        try { CoverReceived?.Invoke(uid, path); } catch { }
    }

    private void StopSenderLocked()
    {
        var s = _sender;
        _sender = null;
        if (s != null) { try { s.Dispose(); } catch { } }
    }

    // ---- Fondu enchaine partage --------------------------------------------------------------------------------------
    // Principe : quelques instants avant la fin du son en cours (duree du fondu + delai de synchro), celui qui doit diffuser le son suivant
    // (proprietaire du son de la file, sinon le "Driver") le lance SANS arreter l'ancien flux. Le message "play" porte la duree du fondu :
    // les deux pairs mixent alors les deux flux avec la meme enveloppe (voir TimedPcmPlayer). La duree est celle de l'emetteur du son suivant.

    private void StopTailLocked()
    {
        var t = _tail;
        _tail = null;
        if (t != null) { try { t.Dispose(); } catch { } }
    }

    /// <summary>L'ancien flux (le mien) devient la "queue" qui finit de jouer pendant le fondu ; il est coupe une fois le fondu termine.</summary>
    private void MoveToTailLocked(int fadeMs, int extraMs = 0)
    {
        var old = _sender;
        _sender = null;
        StopTailLocked();
        if (old == null) return;
        _tail = old;
        int disposeAfter = Settings.DelayMs + fadeMs + 1500 + extraMs;
        _ = Task.Run(async () =>
        {
            await Task.Delay(disposeAfter);
            lock (_gate) { if (ReferenceEquals(_tail, old)) _tail = null; }
            try { old.Dispose(); } catch { }
        });
    }

    /// <summary>Duree du fondu enchaine de MES sons (ms) : mode soiree = 3 s ; sinon mon reglage de fondu ; 0 = pas de fondu.</summary>
    private int LocalFadeMs()
    {
        if (_fxParty) return 3000;
        var cfg = App.Settings?.Current;
        if (cfg == null || !cfg.EnableCrossfade) return 0;
        int ms = cfg.CrossfadeDurationSeconds;
        if (ms <= 0) ms = 500;
        else if (ms < 100) ms *= 1000;      // anciens reglages exprimes en secondes
        return Math.Clamp(ms, 100, 12000);
    }

    /// <summary>Duree d'apparition du nouveau son CHEZ MOI. La fenetre de chevauchement (sharedMs) est commune, car celui qui envoie le son suivant
    /// le lance en avance de la duree la plus longue des deux ; mais chacun regle l'entree du nouveau son selon SON reglage. Fondu desactive chez moi :
    /// entree courte (1 s max) plutot qu'une coupure franche. L'ancien son, lui, finit de s'eteindre sur toute la fenetre (rien n'est coupe).</summary>
    private int OwnFadeIn(int sharedMs)
    {
        if (sharedMs <= 0) return 0;
        int own = LocalFadeMs();
        return Math.Min(sharedMs, own > 0 ? own : Math.Min(1000, sharedMs));
    }

    /// <summary>Annonce a l'ami MON reglage de fondu enchaine (a la connexion et a chaque changement).</summary>
    private void WatchFade()
    {
        if (!IsConnected) return;
        int f = LocalFadeMs();
        if (f == _lastSentFade) return;
        _lastSentFade = f;
        _peer?.SendControl(new CtlMsg { T = "xf", A = f });
    }

    private void CrossfadeTick()
    {
        if (!IsConnected) return;
        QueueItem? cur, next;
        double effEnd;
        bool hasGrid;
        (QueueItem Item, string Path)? deferred;
        lock (_gate)
        {
            cur = Current;
            if (cur == null || IsPaused || _xfTriggeredUid == cur.Uid) return;
            next = Queue.Count > 0 ? Queue[0] : null;
            effEnd = (_effEndUid == cur.Uid && _effEndMs > 0) ? _effEndMs : cur.DurMs;
            hasGrid = _grids.ContainsKey(cur.Uid);
            deferred = _deferredNext;
        }
        int fade = Math.Max(LocalFadeMs(), Volatile.Read(ref _peerFadeMs));   // actif des que l'un des deux l'a active
        if (fade <= 0 || effEnd < fade * 2 + 4000) return;      // pas de fondu, ou son trop court
        // Mode soiree + grille de temps connue : mix cale sur les temps (planifie ~30 s a l'avance, le son suivant etant analyse par son proprietaire).
        // Sinon : fondu enchaine simple, declenche juste avant la fin.
        bool beat = _fxParty && hasGrid && effEnd > 40000;
        double remaining = effEnd - PositionMs;
        double lead = beat ? 32000.0 : fade + Settings.DelayMs + 150;
        if (remaining <= 0 || remaining > lead) return;

        if (next != null)
        {
            if (next.OwnerId != Settings.SelfId) return;        // c'est a l'autre pair de lancer le son suivant
            string? path;
            lock (_gate) { if (!_localFiles.TryGetValue(next.Uid, out path)) return; _xfTriggeredUid = cur.Uid; }
            if (beat) BeginBeatMix(cur, next, path, false);
            else { Interlocked.Exchange(ref _pendingOverlapFadeMs, fade); StartStreaming(next, path); }
            return;
        }

        string driver = ChainerId(cur.OwnerId);
        if (driver != Settings.SelfId) return;
        if (deferred.HasValue)       // son deja choisi a l'avance (plan annule puis relance) : pas de nouveau choix
        {
            lock (_gate) _xfTriggeredUid = cur.Uid;
            if (beat) BeginBeatMix(cur, deferred.Value.Item, deferred.Value.Path, true);
            else { Interlocked.Exchange(ref _pendingOverlapFadeMs, fade); StartStreaming(deferred.Value.Item, deferred.Value.Path); }
            return;
        }
        var win = App.MainWindowInstance;
        if (win == null) return;
        lock (_gate) _xfTriggeredUid = cur.Uid;
        if (beat) _pendingBeatMix = true; else Interlocked.Exchange(ref _pendingOverlapFadeMs, fade);
        int advEpoch = Volatile.Read(ref _startEpoch);   // un son lance entre-temps (clic, ami) ne doit pas etre ecrase par cet enchainement
        win.DispatcherQueue.TryEnqueue(() =>
        {
            try { if (advEpoch == Volatile.Read(ref _startEpoch)) FallbackAdvance?.Invoke(); }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Enchainement"); } catch { } }
            finally { _pendingBeatMix = false; Interlocked.Exchange(ref _pendingOverlapFadeMs, 0); }
        });
    }

    /// <summary>Fin utile de mon son (silence final ignore) : annoncee a l'ami, qui en a besoin pour declencher le fondu au bon moment.</summary>
    private void OnEffectiveEnd(string uid, int ms)
    {
        lock (_gate) { _effEndUid = uid; _effEndMs = ms; }
        _peer?.SendControl(new CtlMsg { T = "eff", Id = uid, A = ms });
    }

    // ---- Mix DJ partage (mode soiree) ----------------------------------------------------------------------------------------
    // Chaque pair analyse SES propres fichiers (moteur DJ : BPM, grille des temps ponderee sur les basses) :
    //  - le son en cours annonce sa grille (message "grid") : tempo + position d'un temps vers la fin du son ;
    //  - le proprietaire du son SUIVANT analyse le sien, calcule le plan (temps de depart, etirement, nombre de temps) et le diffuse a l'heure voulue ;
    //    le message "play" annonce le mix (k temps de bm ms) : les deux pairs mixent pareil, a partir des horodatages (voir TimedPcmPlayer).
    // Si le rythme n'est pas net ou si le plan n'est pas realisable : fondu simple de 3 s.

    private readonly Dictionary<string, (double Bpm, double Phase)> _grids = new();
    private (QueueItem Item, string Path)? _deferredNext;     // son choisi a l'avance (enchainement automatique) mais pas encore lance
    private bool _pendingBeatMix;                             // le prochain PlayOwnNow (enchainement anticipe) doit etre planifie en mix cale
    private int _peerFadeMs;                              // fondu enchaine de l'ami (ms, 0 = desactive)
    private int _lastSentFade = -1;
    private int _startEpoch;                               // change a chaque demarrage de flux (le mien ou celui de l'ami) : un enchainement automatique planifie avant ne doit pas ecraser un clic
    private int _planEpoch;                                   // change quand pause / deplacement / saut annulent un plan en attente

    /// <summary>Pause, deplacement, saut ou son lance par l'ami : les mix planifies en attente sont abandonnes (le declenchement pourra etre re-evalue).</summary>
    private void CancelPlans()
    {
        Interlocked.Increment(ref _planEpoch);
        lock (_gate) _xfTriggeredUid = "";
    }

    private double EffEndMs(QueueItem cur)
    {
        lock (_gate) return (_effEndUid == cur.Uid && _effEndMs > 0) ? _effEndMs : cur.DurMs;
    }

    private bool PlanValid(int epoch, QueueItem cur)
    {
        if (epoch != Volatile.Read(ref _planEpoch) || !IsConnected || IsPaused) return false;
        lock (_gate) return Current?.Uid == cur.Uid;
    }

    private async Task<bool> WaitUntilClockAsync(double targetMs, int epoch, QueueItem cur)
    {
        while (ListenClock.NowMs < targetMs)
        {
            if (!PlanValid(epoch, cur)) return false;
            await Task.Delay((int)Math.Clamp(targetMs - ListenClock.NowMs, 5.0, 100.0));
        }
        return PlanValid(epoch, cur);
    }

    private async Task<bool> WaitForRemainingAsync(double thresholdMs, int epoch, QueueItem cur)
    {
        while (EffEndMs(cur) - PositionMs > thresholdMs)
        {
            if (!PlanValid(epoch, cur)) return false;
            await Task.Delay(50);
        }
        return PlanValid(epoch, cur);
    }

    /// <summary>Analyse MON son (BPM + grille de temps vers sa fin) et l'annonce a l'ami : c'est lui qui en a besoin pour caler son mix si son propre son suit.</summary>
    private void AnnounceGrid(QueueItem item, string path)
    {
        try
        {
            var dur = TimeSpan.FromMilliseconds(Math.Max(0, item.DurMs));
            double total = dur.TotalSeconds;
            if (total < 40) return;
            double bpm = DjAnalysis.GetBpm(path, dur);
            if (bpm <= 0) return;                       // rythme pas assez net : pas de mix cale
            double start = Math.Max(0, total - 45);
            double len = Math.Min(40, total - start - 1);
            var env = DjAnalysis.Envelope(path, dur, start, len, out double act);
            double phase = act + DjAnalysis.BeatPhaseSeconds(env, bpm, out double peak);
            if (peak < DjAnalysis.MinPhasePeak) return;
            lock (_gate) _grids[item.Uid] = (bpm, phase);
            _peer?.SendControl(new CtlMsg { T = "grid", Id = item.Uid, A = bpm, B = phase });
        }
        catch (Exception ex) { try { LogService.Write("Listen", ex, "Analyse du rythme"); } catch { } }
    }

    /// <summary>Planifie le lancement de MON son comme son suivant en mix cale (ou, a defaut, en fondu simple de 3 s au bon moment).</summary>
    private void BeginBeatMix(QueueItem cur, QueueItem item, string path, bool fromFallback)
    {
        int epoch = Volatile.Read(ref _planEpoch);
        int fade = Math.Max(500, LocalFadeMs());
        if (fromFallback) lock (_gate) _deferredNext = (item, path);      // retombe sur la fin naturelle du son si le plan est annule
        _ = Task.Run(async () =>
        {
            try
            {
                ListenBeatPlan? plan = null;
                try { plan = BuildBeatPlan(cur, item, path); }
                catch (Exception ex) { try { LogService.Write("Listen", ex, "Plan de mix"); } catch { } }
                if (!PlanValid(epoch, cur)) return;
                if (plan != null)
                {
                    // Le flux demarre un peu avant le temps du mix (delai de synchro + marge), pas plus tot : le lecteur n'affiche le son suivant qu'a ce moment.
                    if (!await WaitUntilClockAsync(plan.BaseMs - Settings.DelayMs - 1200, epoch, cur)) return;
                    StartStreaming(item, path, plan);
                }
                else
                {
                    if (!await WaitForRemainingAsync(fade + Settings.DelayMs + 150, epoch, cur)) return;
                    Interlocked.Exchange(ref _pendingOverlapFadeMs, fade);
                    StartStreaming(item, path);
                }
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Mix"); } catch { } }
        });
    }

    /// <summary>Plan du mix (meme logique que DjMixerEngine.BuildPlan) : grille du son sortant fournie par son proprietaire, analyse du son entrant faite ici.</summary>
    private ListenBeatPlan? BuildBeatPlan(QueueItem cur, QueueItem item, string pathB)
    {
        double bpmA, phA;
        lock (_gate)
        {
            if (!_grids.TryGetValue(cur.Uid, out var g)) return null;
            bpmA = g.Bpm; phA = g.Phase;
        }
        var durB = TimeSpan.FromMilliseconds(Math.Max(0, item.DurMs));
        double bpmB = DjAnalysis.GetBpm(pathB, durB);
        if (bpmA <= 0 || bpmB <= 0) return null;
        var envB = DjAnalysis.Envelope(pathB, durB, 0, 30, out double actB);
        if (envB.Length < 600) return null;

        // Etirement : le son entrant prend le tempo du sortant (x2 / x0,5 si plus proche) ; trop eloignes : mix court "a la coupe".
        double rb = bpmA / bpmB, best = rb;
        foreach (double c in new[] { rb * 2, rb / 2 })
            if (Math.Abs(c - 1) < Math.Abs(best - 1)) best = c;
        rb = best;
        bool cut = Math.Abs(rb - 1) > 0.08;
        if (cut) rb = 1.0;
        bool stretch = !cut && Math.Abs(rb - 1) > 0.002;
        if (!stretch) rb = 1.0;

        // Un temps du son sortant, assez loin pour lancer le flux (delai de synchro + marge) et assez tot pour que le mix finisse avant la fin du son.
        double periodA = 60.0 / bpmA;
        double totA = EffEndMs(cur) / 1000.0;
        double minTa = PositionMs / 1000.0 + Settings.DelayMs / 1000.0 + 1.8;
        int beats = 0; double ta = 0;
        foreach (int k in cut ? new[] { 2 } : new[] { 4, 2 })
        {
            double latest = totA - 0.6 - k * periodA;
            if (latest < minTa) continue;
            double cand = phA + Math.Floor((latest - phA) / periodA) * periodA;
            if (cand < minTa) continue;
            beats = k; ta = cand; break;
        }
        if (beats == 0) return null;

        // Grille du son entrant (debut du morceau), calee sur les basses, puis premier temps qui porte un vrai coup.
        double periodB = 60.0 / bpmB;
        double phB = actB + DjAnalysis.BeatPhaseSeconds(envB, bpmB, out double peakB);
        if (peakB < DjAnalysis.MinPhasePeak) return null;
        float max = 0;
        foreach (float v in envB) if (v > max) max = v;
        if (max <= 0) return null;
        int first = 0;
        while (first < envB.Length && envB[first] < 0.15f * max) first++;
        double tSound = Math.Max(0, first * DjAnalysis.HopSec + actB - 0.03);
        double firstK = tSound <= phB ? 0 : Math.Ceiling((tSound - phB) / periodB);
        double tb = -1;
        for (int kk = 0; kk < 24; kk++)
        {
            double cand = phB + (firstK + kk) * periodB;
            if (cand > 12) break;                       // intro trop longue / incertaine : fondu simple
            int ci = (int)Math.Round((cand - actB) / DjAnalysis.HopSec);
            float hit = 0;
            for (int j = Math.Max(0, ci - 8); j <= Math.Min(envB.Length - 1, ci + 8); j++)
                if (envB[j] > hit) hit = envB[j];
            if (hit >= 0.25f * max) { tb = cand; break; }
        }
        if (tb < 0) return null;

        // Instant LOCAL auquel le temps ta du son sortant est audible (il joue a vitesse normale).
        double baseMs = ListenClock.NowMs + (ta * 1000.0 - PositionMs);
        return new ListenBeatPlan { StartSec = tb, Stretch = stretch, Rate = rb, BaseMs = baseMs, Beats = beats, BeatMs = periodA * 1000.0 };
    }

    // ---- Options de traitement communes (mode soiree, saut des silences) -------------------------------------------------
    // Pendant la session ces deux options sont COMMUNES : desactivees des deux cotes a la connexion (mes valeurs sont gardees),
    // un changement fait par l'un (Parametres > Traitement audio) s'applique a l'autre, et a la deconnexion chacun retrouve ses valeurs.

    private bool TrimNow() => _fxParty || _fxSkip;

    private void ApplyFxToSettings(bool party, bool skip)
    {
        var cfg = App.Settings?.Current;
        if (cfg == null) return;
        cfg.PartyModeEnabled = party;
        cfg.SkipSilenceEnabled = skip;
        _lastSeenParty = party; _lastSeenSkip = skip;
        try { _ = App.Settings.SaveAsync(); } catch { }
        try
        {
            var win = App.MainWindowInstance;
            win?.DispatcherQueue.TryEnqueue(() => { try { win.RefreshSettingsAudioUi(); } catch { } });
        }
        catch { }
    }

    private void BeginSessionFx()
    {
        var cfg = App.Settings?.Current;
        if (cfg == null) return;
        lock (_gate)
        {
            if (_fxActive) return;
            _fxActive = true;
            Settings.FxRestoreParty = cfg.PartyModeEnabled;
            Settings.FxRestoreSkip = cfg.SkipSilenceEnabled;
            _fxParty = false; _fxSkip = false;
        }
        SaveSettings();   // les valeurs d'avant sont gardees sur disque : restaurees meme si l'appli est fermee en pleine session
        ApplyFxToSettings(false, false);
    }

    private void EndSessionFx()
    {
        bool? party, skip;
        lock (_gate)
        {
            if (!_fxActive) return;
            _fxActive = false;
            _fxParty = false; _fxSkip = false;
            party = Settings.FxRestoreParty; skip = Settings.FxRestoreSkip;
            Settings.FxRestoreParty = null; Settings.FxRestoreSkip = null;
        }
        SaveSettings();
        if (party.HasValue && skip.HasValue) ApplyFxToSettings(party.Value, skip.Value);
    }

    /// <summary>Au demarrage de l'appli : si une session s'est terminee brutalement, remet les reglages d'avant (mode soiree, silences).</summary>
    public void RestoreFxIfPending()
    {
        bool? party, skip;
        lock (_gate)
        {
            if (_sessionActive || _fxActive) return;
            party = Settings.FxRestoreParty; skip = Settings.FxRestoreSkip;
            if (!party.HasValue || !skip.HasValue) return;
            Settings.FxRestoreParty = null; Settings.FxRestoreSkip = null;
        }
        SaveSettings();
        ApplyFxToSettings(party.Value, skip.Value);
    }

    /// <summary>Un changement fait dans MES reglages pendant la session est envoye a l'ami (meme valeur des deux cotes).</summary>
    private void WatchLocalFx()
    {
        if (!_fxActive) return;
        var cfg = App.Settings?.Current;
        if (cfg == null) return;
        bool p = cfg.PartyModeEnabled, s = cfg.SkipSilenceEnabled;
        if (p == _lastSeenParty && s == _lastSeenSkip) return;
        _lastSeenParty = p; _lastSeenSkip = s;
        _fxParty = p; _fxSkip = s;
        _peer?.SendControl(new CtlMsg { T = "fx", A = p ? 1 : 0, B = s ? 1 : 0 });
    }

    // ---- Controles ---------------------------------------------------------------------------------------------------

    public double PositionMs
    {
        get
        {
            var s = _sender;
            if (s != null) return s.PositionMs;
            var r = _receiver;
            if (r == null || Current == null) return 0;
            return Math.Max(0, r.PositionMs);
        }
    }

    /// <summary>Dernier deplacement confirme par l'ami qui diffuse : (compteur, position visee en ms).</summary>
    public (int Count, double TargetMs) RemoteSeekAck
    {
        get
        {
            var r = _receiver;
            return r == null ? (0, double.NaN) : (r.SeekCount, r.LastSeekTargetMs);
        }
    }

    public void TogglePause(bool pause)
    {
        var s = _sender;
        if (s != null)
        {
            if (pause) { s.Pause(); CancelPlans(); lock (_gate) StopTailLocked(); } else s.Resume();
            IsPaused = pause;
            _peer?.SendControl(new CtlMsg { T = "state", Act = pause ? "pause" : "resume" });
            Changed();
        }
        else if (Current != null)
        {
            _peer?.SendControl(new CtlMsg { T = "req", Act = pause ? "pause" : "resume", To = Tgt(Current?.OwnerId) });
        }
    }

    public void Seek(TimeSpan position)
    {
        var s = _sender;
        if (s != null) { CancelPlans(); lock (_gate) StopTailLocked(); s.Seek(position); }
        else if (Current != null) _peer?.SendControl(new CtlMsg { T = "req", Act = "seek", A = position.TotalMilliseconds, To = Tgt(Current?.OwnerId) });
    }

    /// <summary>Passe au son suivant. manual = true : c'est moi qui "prends la main" (j'enchainerai avec mes sons si la file est vide).</summary>
    public void SkipCurrent(bool manual = true)
    {
        QueueItem? cur;
        lock (_gate) cur = Current;
        if (cur == null) { AdvanceIfIdle(manual); return; }
        if (manual) SetDriverSelf();
        if (_sender != null)
        {
            _output?.Player.Flush();
            _peer?.SendControl(new CtlMsg { T = "flush" });
            CancelPlans();
            lock (_gate) StopTailLocked();
            OnSenderEnded(cur, null);
        }
        else _peer?.SendControl(new CtlMsg { T = "req", Act = "next", To = Tgt(cur.OwnerId) });
    }

    // ---- Historique / "precedent" ---------------------------------------------------------------------------------------

    private void PushHistoryLocked(QueueItem? it)
    {
        if (it == null) return;
        if (_history.Count > 0 && _history[_history.Count - 1].Uid == it.Uid) return;   // deja note (fin + remplacement du meme son)
        _history.Add(it);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
    }

    private void RemoveFromHistoryLocked(string uid)
    {
        int i = _history.FindLastIndex(h => h.Uid == uid);
        if (i >= 0) _history.RemoveAt(i);
    }

    /// <summary>Un son precedent existe (sert a savoir si "precedent" change de son ou relance seulement celui-ci).</summary>
    public bool CanSkipBack { get { lock (_gate) return _history.Count > 0; } }

    /// <summary>
    /// Revient au son d'avant (le dernier joue pendant la session, par l'un ou l'autre). Son proprietaire le rediffuse : moi directement, sinon je le lui demande.
    /// Le son interrompu repasse en tete de la file commune, pour que "suivant" le rejoue. Renvoie faux s'il n'y a pas d'historique.
    /// </summary>
    public bool SkipBack()
    {
        QueueItem? prev;
        lock (_gate) prev = _history.Count > 0 ? _history[_history.Count - 1] : null;
        if (prev == null) return false;
        SetDriverSelf();   // je "prends la main" : j'enchainerai avec mes sons si la file est vide
        if (prev.OwnerId == Settings.SelfId) PlayHistoryLocal(prev.Uid);
        else _peer?.SendControl(new CtlMsg { T = "req", Act = "playprev", Id = prev.Uid, To = Tgt(prev.OwnerId) });
        return true;
    }

    private void PlayHistoryLocal(string? uid)
    {
        if (uid == null) return;
        QueueItem? it, cur;
        string? path = null;
        lock (_gate)
        {
            it = _history.FindLast(h => h.Uid == uid);
            if (it == null || it.OwnerId != Settings.SelfId || !_localFiles.TryGetValue(uid, out path)) return;
            cur = Current;
        }
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
        StartStreaming(it, path, null, back: true);
        if (cur != null && cur.Uid != it.Uid)
        {
            // Le son interrompu repasse en tete de la file commune (chez les deux) : "suivant" le rejoue.
            lock (_gate) { if (!Queue.Any(q => q.Uid == cur.Uid)) Queue.Insert(0, cur); }
            BroadcastQueue();
            Changed();
        }
    }

    // ---- Telechargement d'un son de l'ami ------------------------------------------------------------------------------------
    // Le fichier part du PC de son proprietaire par un canal de donnees dedie ("fil"), sur demande de l'autre uniquement et seulement pour un son partage dans
    // la session. Il est envoye avec ses metadonnees (titre, artiste, album, genre, annee, piste) et sa pochette, que le receveur ecrit dans le fichier.
    // Deroulement : getfile (receveur) -> fileinfo (proprietaire : taille + metadonnees) -> filego (receveur pret) -> octets sur "fil" (audio, puis pochette).

    private sealed class FileMeta
    {
        public string Name { get; set; } = "";
        public string? Title { get; set; }
        public string? Artist { get; set; }
        public string? Album { get; set; }
        public string? Genre { get; set; }
        public int Year { get; set; }
        public int TrackNumber { get; set; }
    }

    private sealed class FileRecv
    {
        public string Uid = "";
        public string Title = "";
        public bool Started;
        public string OwnerId = "";      // proprietaire du son (a qui je dis "filego" : en session a plusieurs, ce n'est pas forcement l'hote)
        public FileStream? Audio;
        public string AudioTemp = "";
        public FileStream? Cover;
        public string CoverTemp = "";
        public long AudioLeft, CoverLeft;
        public string DestPath = "";
        public FileMeta Meta = new();
        public long Total, Received;     // octets (fichier + pochette) : progression
        public long LastReportTick;      // limite la frequence des mises a jour de la bulle
    }

    private FileRecv? _recv;                       // telechargement en cours chez moi (un seul a la fois)
    private readonly object _recvGate = new();
    private int _fileSending;                      // 1 pendant que j'envoie un fichier a l'ami (un seul a la fois)
    private TaskCompletionSource<bool>? _fileGo;   // l'ami est pret a recevoir

    // Autorisation : l'ami ne recoit rien tant que je n'ai pas clique "Autoriser" dans la bulle (une seule demande a la fois).
    private const int FilePromptTimeoutMs = 45000;   // sans reponse de ma part, la demande est refusee (le receveur attend 60 s au maximum)
    private readonly object _promptGate = new();
    private string? _promptUid;                      // son demande par l'ami, en attente de ma reponse
    private int _promptToken;                        // invalide le delai d'une demande deja traitee

    /// <summary>Un ami demande le fichier d'un de MES sons : (uid, nom de l'ami, titre). L'interface doit afficher une bulle puis appeler RespondFileRequest.</summary>
    public event Action<string, string, string>? FileRequestPending;
    /// <summary>La demande en attente n'a plus lieu d'etre (delai ecoule, session terminee, reponse donnee) : l'interface ferme la bulle.</summary>
    public event Action<string>? FileRequestCancelled;
    /// <summary>Telechargement d'un son de l'ami en cours chez moi : (titre, octets recus, octets au total). Sert a la bulle de progression.</summary>
    public event Action<string, long, long>? FileDownloadProgress;
    /// <summary>Le telechargement est termine, a echoue ou a ete abandonne : la bulle de progression se ferme.</summary>
    public event Action? FileDownloadEnded;

    /// <summary>Information sans alerte sonore ni clignotement de la barre des taches (retour de ma propre action).</summary>
    private void Toast(string title, string text) { try { Notification?.Invoke(title, text); } catch { } }

    private static string DownloadFolder()
    {
        string? f = App.Settings?.Current?.DownloadFolder;
        if (string.IsNullOrWhiteSpace(f)) f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Resona");
        return f;
    }

    private static string SafeFileName(string? name, string fallbackTitle)
    {
        string n = Path.GetFileName(name ?? "");   // jamais de chemin venant de l'ami
        foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.Trim().TrimEnd('.');
        if (n.Length == 0 || n.Length > 200) n = (string.IsNullOrWhiteSpace(fallbackTitle) ? "track" : fallbackTitle) + ".mp3";
        foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return n;
    }

    private static string UniquePath(string folder, string name)
    {
        string baseName = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        string p = Path.Combine(folder, name);
        for (int i = 1; File.Exists(p) || File.Exists(p + ".part"); i++) p = Path.Combine(folder, baseName + " (" + i + ")" + ext);
        return p;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // ---- Cote receveur ----

    /// <summary>Demande le fichier d'un son de l'ami (uid de la file commune). Renvoie un message d'erreur, ou null si la demande est partie.</summary>
    public string? RequestDownload(string uid, string title)
    {
        bool fr = Strings.Current.IsFr;
        var peer = _peer;
        if (peer == null || !_sessionActive) return fr ? "Tu n'es pas en session." : "You are not in a session.";
        if (!peer.IsFileReady) return fr ? "Ton ami doit d'abord mettre Resona à jour pour pouvoir envoyer des fichiers." : "Your friend needs to update Resona first to be able to send files.";
        string? fileOwner = OwnerOfUid(uid);
        FileRecv r;
        lock (_recvGate)
        {
            if (_recv != null) return fr ? "Un téléchargement est déjà en cours." : "A download is already in progress.";
            _recv = r = new FileRecv { Uid = uid, Title = title, OwnerId = fileOwner ?? "" };
        }
        if (IsHost && !string.IsNullOrEmpty(fileOwner) && fileOwner != Settings.SelfId) HostNoteFileRequest(uid, Settings.SelfId, fileOwner);   // la reponse du proprietaire ne me concerne que moi
        peer.SendControl(new CtlMsg { T = "getfile", Id = uid, To = Tgt(fileOwner) });
        Toast(fr ? "Téléchargement" : "Download", fr ? "Demande envoyée : « " + title + " »…" : "Request sent: \"" + title + "\"…");
        _ = Task.Run(async () =>
        {
            await Task.Delay(60000);   // l'ami doit avoir le temps d'autoriser (sa bulle se referme seule a 45 s)
            bool stuck;
            lock (_recvGate) stuck = ReferenceEquals(_recv, r) && !r.Started;
            if (stuck) FailReceive(r, fr ? "Ton ami n'a pas répondu à ta demande." : "Your friend did not answer your request.");
        });
        return null;
    }

    private void BeginReceive(CtlMsg m)
    {
        FileRecv? r;
        lock (_recvGate) r = _recv;
        if (r == null || r.Uid != m.Id || r.Started) return;
        try
        {
            var meta = string.IsNullOrEmpty(m.Text) ? new FileMeta() : (JsonSerializer.Deserialize<FileMeta>(m.Text) ?? new FileMeta());
            long audio = (long)(m.A ?? 0), cover = (long)(m.B ?? 0);
            if (audio <= 0 || audio > 4L * 1024 * 1024 * 1024) throw new InvalidOperationException(Strings.Current.IsFr ? "Fichier invalide." : "Invalid file.");
            string folder = DownloadFolder();
            Directory.CreateDirectory(folder);
            string dest = UniquePath(folder, SafeFileName(meta.Name, r.Title));
            r.Meta = meta;
            r.DestPath = dest;
            r.AudioTemp = dest + ".part";
            r.Audio = new FileStream(r.AudioTemp, FileMode.Create, FileAccess.Write, FileShare.None);
            r.AudioLeft = audio;
            if (cover > 0 && cover <= 16L * 1024 * 1024)
            {
                r.CoverTemp = Path.Combine(Path.GetTempPath(), "resona_dl_" + Guid.NewGuid().ToString("N") + ".img");
                r.Cover = new FileStream(r.CoverTemp, FileMode.Create, FileAccess.Write, FileShare.None);
                r.CoverLeft = cover;
            }
            r.Total = r.AudioLeft + r.CoverLeft;
            r.Started = true;
            _peer?.SendControl(new CtlMsg { T = "filego", Id = r.Uid, To = Tgt(r.OwnerId) });   // les octets ne partent qu'une fois que je suis pret
            try { FileDownloadProgress?.Invoke(r.Title, 0, r.Total); } catch { }   // la bulle de progression apparait des que l'ami a autorise
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Debut de telechargement"); } catch { }
            FailReceive(r, ex.Message);
        }
    }

    private void OnFileData(byte[] data)
    {
        FileRecv? done = null;
        long reportDone = -1, reportTotal = 0;
        string reportTitle = "";
        lock (_recvGate)
        {
            var r = _recv;
            if (r == null || !r.Started) return;
            try
            {
                int off = 0;
                if (r.AudioLeft > 0)
                {
                    int n = (int)Math.Min(r.AudioLeft, data.Length);
                    r.Audio!.Write(data, 0, n);
                    r.AudioLeft -= n;
                    off = n;
                    if (r.AudioLeft == 0) { r.Audio.Dispose(); r.Audio = null; }
                }
                if (off < data.Length && r.CoverLeft > 0)
                {
                    int n = (int)Math.Min(r.CoverLeft, data.Length - off);
                    r.Cover!.Write(data, off, n);
                    r.CoverLeft -= n;
                    if (r.CoverLeft == 0) { r.Cover.Dispose(); r.Cover = null; }
                }
                if (r.AudioLeft == 0 && r.CoverLeft == 0) { _recv = null; done = r; }
                r.Received += data.Length;
                long nowTick = Environment.TickCount64;
                if (done == null && nowTick - r.LastReportTick >= 120)
                {
                    r.LastReportTick = nowTick;
                    reportDone = r.Received; reportTotal = r.Total; reportTitle = r.Title;
                }
            }
            catch (Exception ex)
            {
                try { LogService.Write("Listen", ex, "Reception de fichier"); } catch { }
                FailReceive(r, ex.Message);
                return;
            }
        }
        if (reportDone >= 0) { try { FileDownloadProgress?.Invoke(reportTitle, reportDone, reportTotal); } catch { } }
        if (done != null) { try { FileDownloadEnded?.Invoke(); } catch { } var d = done; _ = Task.Run(() => FinishReceive(d)); }
    }

    private void FinishReceive(FileRecv r)
    {
        bool fr = Strings.Current.IsFr;
        try
        {
            File.Move(r.AudioTemp, r.DestPath);
            // Metadonnees de l'ami ecrites dans le fichier (le titre, l'artiste... peuvent n'exister que dans sa bibliotheque, pas dans le fichier).
            try
            {
                var tag = new AutoTagResult
                {
                    Title = NullIfEmpty(r.Meta.Title),
                    Artist = NullIfEmpty(r.Meta.Artist),
                    Album = NullIfEmpty(r.Meta.Album),
                    Genre = NullIfEmpty(r.Meta.Genre),
                    Year = r.Meta.Year > 0 ? r.Meta.Year : (int?)null,
                    TrackNumber = r.Meta.TrackNumber > 0 ? r.Meta.TrackNumber : (int?)null,
                    CoverPath = string.IsNullOrEmpty(r.CoverTemp) ? null : r.CoverTemp
                };
                AutoTagService.WriteMetadata(r.DestPath, tag);
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Ecriture des metadonnees (telechargement)"); } catch { } }
            var win = App.MainWindowInstance;
            win?.DispatcherQueue.TryEnqueue(() => { try { win.TriggerLibraryRescan(); } catch { } });   // le son apparait dans la bibliotheque
            Toast(fr ? "Son téléchargé" : "Track downloaded", Path.GetFileName(r.DestPath));
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Fin de telechargement"); } catch { }
            Toast(fr ? "Téléchargement impossible" : "Download failed", ex.Message);
            try { if (File.Exists(r.AudioTemp)) File.Delete(r.AudioTemp); } catch { }
        }
        finally
        {
            try { if (!string.IsNullOrEmpty(r.CoverTemp) && File.Exists(r.CoverTemp)) File.Delete(r.CoverTemp); } catch { }
        }
    }

    private static void CloseRecvFiles(FileRecv r)
    {
        try { r.Audio?.Dispose(); } catch { }
        try { r.Cover?.Dispose(); } catch { }
        r.Audio = null; r.Cover = null;
        try { if (!string.IsNullOrEmpty(r.AudioTemp) && File.Exists(r.AudioTemp)) File.Delete(r.AudioTemp); } catch { }
        try { if (!string.IsNullOrEmpty(r.CoverTemp) && File.Exists(r.CoverTemp)) File.Delete(r.CoverTemp); } catch { }
    }

    private void FailReceive(FileRecv r, string reason)
    {
        lock (_recvGate)
        {
            if (!ReferenceEquals(_recv, r)) return;
            _recv = null;
            CloseRecvFiles(r);
        }
        Toast(Strings.Current.IsFr ? "Téléchargement impossible" : "Download failed", reason);
        try { FileDownloadEnded?.Invoke(); } catch { }
    }

    /// <summary>Fin de session : un telechargement en cours est abandonne (fichier partiel supprime).</summary>
    private void AbortReceive()
    {
        lock (_recvGate)
        {
            var r = _recv;
            _recv = null;
            if (r != null) CloseRecvFiles(r);
        }
        try { FileDownloadEnded?.Invoke(); } catch { }
        _fileGo?.TrySetResult(false);
        CancelFilePrompt();
    }

    // ---- Cote proprietaire ----

    /// <summary>L'ami demande un de mes sons : rien ne part sans mon accord. Verifications rapides, puis bulle "Autoriser / Refuser" (voir RespondFileRequest).</summary>
    private void HandleFileRequest(string? uid)
    {
        var peer = _peer;
        if (peer == null || string.IsNullOrEmpty(uid) || !_sessionActive) return;
        bool fr = Strings.Current.IsFr;
        string? path = null;
        Track? tr = null;
        bool ok;
        lock (_gate)
        {
            ok = _localFiles.TryGetValue(uid, out path);   // uniquement MES sons partages dans cette session
            _localTracks.TryGetValue(uid, out tr);
        }
        if (!ok || string.IsNullOrEmpty(path) || !File.Exists(path) || !peer.IsFileReady)
        {
            peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ce son n'est plus disponible chez ton ami." : "This track is no longer available on your friend's PC." });
            return;
        }
        if (FileRequestPending == null)
        {
            // Personne pour afficher la bulle : on refuse plutot que d'envoyer sans accord.
            peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ton ami n'a pas pu t'autoriser le téléchargement." : "Your friend could not authorize the download." });
            return;
        }
        int token;
        lock (_promptGate)
        {
            if (_promptUid != null)
            {
                peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ton ami n'a pas encore répondu à une autre demande." : "Your friend has not answered another request yet." });
                return;
            }
            _promptUid = uid;
            token = ++_promptToken;
        }
        string label = string.IsNullOrWhiteSpace(tr?.Title) ? Path.GetFileName(path) : tr!.Title!;
        string? requesterId;
        lock (_promptGate) _fileRequester.TryGetValue(uid, out requesterId);
        string who = NameOf(requesterId);
        FlashTaskbar();   // la bulle attend une reponse : on previent aussi par la barre des taches
        try { FileRequestPending?.Invoke(uid, who, label); } catch { }
        _ = Task.Run(async () =>
        {
            await Task.Delay(FilePromptTimeoutMs);
            if (!TakePrompt(uid, token)) return;   // deja repondu (ou session terminee)
            try { FileRequestCancelled?.Invoke(uid); } catch { }
            var p = _peer;
            if (p != null && _sessionActive)
                p.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ton ami n'a pas répondu à ta demande." : "Your friend did not answer your request." });
        });
    }

    /// <summary>Retire la demande en attente si c'est bien celle-la (et, si token fourni, la meme instance). Faux si elle a deja ete traitee.</summary>
    private bool TakePrompt(string uid, int? token)
    {
        lock (_promptGate)
        {
            if (_promptUid != uid || (token.HasValue && token.Value != _promptToken)) return false;
            _promptUid = null;
            return true;
        }
    }

    /// <summary>Ma reponse a la bulle : Autoriser = l'envoi demarre, Refuser = l'ami est prevenu et rien n'est envoye.</summary>
    public void RespondFileRequest(string uid, bool allow)
    {
        if (!TakePrompt(uid, null)) return;
        var peer = _peer;
        if (peer == null || !_sessionActive) return;
        if (!allow)
        {
            bool fr = Strings.Current.IsFr;
            peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ton ami a refusé le téléchargement." : "Your friend declined the download." });
            return;
        }
        StartFileSend(uid);
    }

    /// <summary>Fin de session : la demande en attente disparait et sa bulle est fermee.</summary>
    private void CancelFilePrompt()
    {
        string? uid;
        lock (_promptGate) { uid = _promptUid; _promptUid = null; _promptToken++; }
        if (uid != null) { try { FileRequestCancelled?.Invoke(uid); } catch { } }
    }

    /// <summary>Envoi du fichier (apres autorisation). Revalide le son : il peut avoir disparu, ou un autre envoi etre en cours.</summary>
    private void StartFileSend(string? uid)
    {
        var peer = _peer;
        if (peer == null || string.IsNullOrEmpty(uid) || !_sessionActive) return;
        bool fr = Strings.Current.IsFr;
        string? path = null;
        Track? tr = null;
        bool ok;
        lock (_gate)
        {
            ok = _localFiles.TryGetValue(uid, out path);   // uniquement MES sons partages dans cette session
            _localTracks.TryGetValue(uid, out tr);
        }
        if (!ok || string.IsNullOrEmpty(path) || !File.Exists(path) || !peer.IsFileReady)
        {
            peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ce son n'est plus disponible chez ton ami." : "This track is no longer available on your friend's PC." });
            return;
        }
        if (Interlocked.CompareExchange(ref _fileSending, 1, 0) != 0)
        {
            peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Ton ami envoie déjà un fichier : réessaie dans un instant." : "Your friend is already sending a file: try again in a moment." });
            return;
        }
        if (peer is GroupHub fileHub) { string? rid; lock (_promptGate) _fileRequester.TryGetValue(uid, out rid); fileHub.FileTargetId = rid; }   // les octets ne vont qu'a celui qui les a demandes
        string filePath = path;
        _ = Task.Run(async () =>
        {
            try { await SendFileAsync(peer, uid, filePath, tr); }
            catch (Exception ex)
            {
                try { LogService.Write("Listen", ex, "Envoi de fichier"); } catch { }
                peer.SendControl(new CtlMsg { T = "filefail", Id = uid, Text = fr ? "L'envoi du fichier a échoué." : "Sending the file failed." });
            }
            finally { Interlocked.Exchange(ref _fileSending, 0); }
        });
    }

    private async Task SendFileAsync(ISessionPeer peer, string uid, string path, Track? tr)
    {
        var meta = new FileMeta
        {
            Name = Path.GetFileName(path),
            Title = tr?.Title,
            Artist = tr?.Artist,
            Album = tr?.Album,
            Genre = tr?.Genre,
            Year = tr?.Year ?? 0,
            TrackNumber = tr?.TrackNumber ?? 0
        };
        string? coverPath = tr?.CoverArtPath;
        long coverLen = 0;
        if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
        {
            long len = new FileInfo(coverPath).Length;
            if (len > 0 && len <= 16L * 1024 * 1024) coverLen = len; else coverPath = null;
        }
        else coverPath = null;
        long audioLen = new FileInfo(path).Length;

        var go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fileGo = go;
        peer.SendControl(new CtlMsg { T = "fileinfo", Id = uid, A = audioLen, B = coverLen, Text = JsonSerializer.Serialize(meta) });

        var finished = await Task.WhenAny(go.Task, Task.Delay(10000));
        if (finished != go.Task || !go.Task.Result) return;   // l'ami n'a pas repondu / la session s'est terminee

        await PumpFileAsync(peer, path);
        if (coverLen > 0 && coverPath != null) await PumpFileAsync(peer, coverPath);
    }

    private async Task PumpFileAsync(ISessionPeer peer, string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[16 * 1024];
        int n;
        // Debit adaptatif (voir FilePacer) : le fichier ne sature jamais la liaison montante, l'audio et les pings gardent leur place.
        var pacer = new FilePacer(() => FileTargetRttMs(peer));
        bool Alive() => ReferenceEquals(_peer, peer) && _sessionActive;
        while ((n = await fs.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            if (!await pacer.PaceAsync(n, () => peer.FileBufferedAmount, Alive)) return;
            var chunk = new byte[n];
            Buffer.BlockCopy(buf, 0, chunk, 0, n);
            peer.SendFile(chunk);
        }
    }

    /// <summary>Latence vers celui qui recoit le fichier : son lien chez l'hote, sinon ma liaison vers l'hote.</summary>
    private double FileTargetRttMs(ISessionPeer peer)
    {
        if (peer is GroupHub hub)
        {
            string? target = hub.FileTargetId;
            var link = string.IsNullOrEmpty(target) ? null : hub.Find(target);
            return link?.Clock.RttMs ?? double.NaN;
        }
        return _clock.RttMs;
    }


    // ---- Ami parti sans prevenir ---------------------------------------------------------------------------------------------

    /// <summary>Fermeture du processus pendant une session : message d'au revoir + fermeture propre de la liaison (au mieux : le delai de silence prend le relais).</summary>
    private void SayByeOnExit()
    {
        try
        {
            var p = _peer;
            if (p == null || !_sessionActive) return;
            p.SendControl(new CtlMsg { T = "bye" });
            Thread.Sleep(150);   // laisse partir le message
            p.Dispose();
        }
        catch { }
    }

    /// <summary>Surveille la liaison : plus aucun message de l'ami (pas meme un ping) depuis PeerTimeoutMs = il est parti sans se deconnecter. Appele par la boucle rapide.</summary>
    private void WatchPeerAlive()
    {
        if (!_sessionActive || _peer == null) return;
        if (_hub != null) { HostWatchAlive(); return; }
        if (Environment.TickCount64 - Volatile.Read(ref _lastRxTick) < PeerTimeoutMs) return;
        try { LogService.Write("Listen", "Plus de nouvelles de l'ami depuis " + PeerTimeoutMs / 1000 + " s : session terminee."); } catch { }
        EndByPeer(PeerName, true);
    }

    /// <summary>L'ami a quitte (lost = faux : il l'a dit) ou ne repond plus (lost = vrai) : fin de session propre (l'interface revient au lecteur normal) et information.</summary>
    private void EndByPeer(string who, bool lost)
    {
        if (!_sessionActive) return;
        Disconnect(false);
        if (string.IsNullOrWhiteSpace(who)) who = "?";
        bool fr = Strings.Current.IsFr;
        string msg = lost
            ? (fr ? "ne répond plus : la session est terminée." : "is not responding: the session has ended.")
            : (fr ? "a quitté la session." : "left the session.");
        SetStatus(who + " " + msg);
        NotifyUser(who, msg);
    }

    /// <summary>Rien ne joue : relance la lecture (file commune, sinon enchainement local).</summary>
    public void AdvanceIfIdle(bool manual = true)
    {
        if (manual) SetDriverSelf();
        AfterEnded(null);
    }

    public void SendNudge(string? text = null) => _peer?.SendControl(new CtlMsg { T = "nudge", Text = text });
    public void SendReaction(string emoji, string? trackTitle = null) => _peer?.SendControl(new CtlMsg { T = "react", Text = emoji, Name = trackTitle });

    public (double bufferedMs, int dropped, int underflows) PlayerStats()
    {
        var p = _output?.Player;
        return p == null ? (0, 0, 0) : (p.BufferedMs, p.DroppedFrames, p.Underflows);
    }

    // ---- Integration avec le reste de l'app (sans toucher au moteur audio) ------------------------------------------

    /// <summary>Met le lecteur principal en pause (son local) pendant que l'ecoute a deux diffuse.</summary>
    private static void PauseMainEngine()
    {
        try
        {
            var win = App.MainWindowInstance;
            if (win == null) return;
            win.DispatcherQueue.TryEnqueue(() =>
            {
                try { win.PauseLocalPlaybackForTogether(); } catch { }
            });
        }
        catch { }
    }

    /// <summary>Notification venant du serveur de presence (signe d'un ami, demande, invitation) : bandeau + clignotement de la barre des taches.</summary>
    public void NotifyExternal(string title, string text) => NotifyUser(title, text);

    /// <summary>Clignotement de la barre des taches seul (la bulle est affichee par la fenetre principale, avec ses boutons).</summary>
    public void FlashTaskbarExternal() => FlashTaskbar();

    private void NotifyUser(string title, string text)
    {
        try { Notification?.Invoke(title, text); } catch { }
        FlashTaskbar();
    }

    [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    private static void FlashTaskbar()
    {
        try
        {
            var win = App.MainWindowInstance;
            if (win == null) return;
            var fi = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = WinRT.Interop.WindowNative.GetWindowHandle(win),
                dwFlags = 0x0000000C /* FLASHW_TIMERNOFG */ | 0x00000002 /* FLASHW_TRAY */,
                uCount = 3,
                dwTimeout = 0
            };
            FlashWindowEx(ref fi);
        }
        catch { }
    }
}
