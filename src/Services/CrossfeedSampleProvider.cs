using NAudio.Wave;

namespace Resona.Services;

/// <summary>
/// Crossfeed pour l'ecoute au casque : une partie des graves/mediums de chaque canal passe dans l'autre, avec un tres leger retard,
/// comme avec deux enceintes. Seule la difference entre les canaux, dans les graves/mediums, est reduite : un son centre reste
/// strictement identique et le volume ne monte pas.
/// Les reglages sont relus a chaque bloc, un changement s'entend donc tout de suite (avec une transition douce, sans clic).
/// </summary>
public class CrossfeedSampleProvider : ISampleProvider
{
    private const double CutoffHz = 700.0;          // au-dessus, les canaux restent separes (la tete arrete les aigus)
    private const double DelaySeconds = 0.0003;     // trajet supplementaire jusqu'a l'oreille opposee
    private const double WeakestFeedDb = 12.0;      // intensite 0 % : canal oppose 12 dB plus faible
    private const double StrongestFeedDb = 3.0;     // intensite 100 % : 3 dB plus faible

    private readonly ISampleProvider _source;
    private readonly Func<double> _level;           // intensite 0..1, negative = desactive
    private readonly bool _stereo;
    private readonly float _lowCoef;
    private readonly float _smoothCoef;
    private readonly float[] _delayL, _delayR;
    private int _delayPos;
    private float _lowL, _lowR;
    private float _mix;                             // part redistribuee actuelle, de 0 (rien) vers sa cible

    public CrossfeedSampleProvider(ISampleProvider source, Func<double>? level = null)
    {
        _source = source;
        _level = level ?? LevelFromSettings;
        _stereo = source.WaveFormat.Channels == 2;
        int rate = Math.Max(1, source.WaveFormat.SampleRate);
        _lowCoef = (float)(1.0 - Math.Exp(-2.0 * Math.PI * CutoffHz / rate));
        _smoothCoef = (float)(1.0 - Math.Exp(-1.0 / (0.020 * rate)));   // transition ~20 ms
        int delay = Math.Max(1, (int)Math.Round(DelaySeconds * rate));
        _delayL = new float[delay];
        _delayR = new float[delay];
        _mix = TargetMix();                         // un nouveau son demarre directement au bon reglage
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    private static double LevelFromSettings()
    {
        var s = App.Settings?.Current;
        return s != null && s.CrossfeedEnabled ? s.CrossfeedAmount / 100.0 : -1.0;
    }

    private float TargetMix()
    {
        double level = _level();
        if (level < 0.0) return 0f;
        double feedDb = WeakestFeedDb + (StrongestFeedDb - WeakestFeedDb) * Math.Min(1.0, level);
        double g = Math.Pow(10.0, -feedDb / 20.0);
        return (float)(g / (1.0 + g));              // direct + croise = niveau d'origine
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int samples = _source.Read(buffer, offset, count);
        if (!_stereo) return samples;

        float target = TargetMix();
        for (int i = offset; i + 1 < offset + samples; i += 2)
        {
            _lowL += _lowCoef * (buffer[i] - _lowL);
            _lowR += _lowCoef * (buffer[i + 1] - _lowR);
            float farL = _delayL[_delayPos];
            float farR = _delayR[_delayPos];
            _delayL[_delayPos] = _lowL;
            _delayR[_delayPos] = _lowR;
            if (++_delayPos == _delayL.Length) _delayPos = 0;

            _mix += _smoothCoef * (target - _mix);
            if (target == 0f && _mix < 1e-5f) _mix = 0f;
            if (_mix == 0f) continue;               // desactive : le son passe intact

            float moved = _mix * (farR - farL);     // nul quand les deux canaux sont identiques : le centre reste intact
            buffer[i] += moved;
            buffer[i + 1] -= moved;
        }
        return samples;
    }
}
