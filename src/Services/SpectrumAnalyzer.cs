using System;
using System.Diagnostics;

namespace Resona.Services;

/// <summary>
/// Analyseur de spectre (FFT) pour l'equalizer visuel de la grosse cover centrale.
/// Prend les derniers echantillons mono captures par RmsCaptureSampleProvider, applique une fenetre de Hann, calcule la FFT,
/// regroupe les bins en bandes a echelle logarithmique (40 Hz - 16 kHz) puis renvoie un niveau 0..1 par bande.
///
/// Rendu volontairement "fidele" au son : chaque barre correspond a une vraie plage de frequences, avec
///  - une compensation de pente de +3 dB/octave (la musique est naturellement plus forte dans les graves, sans ca seules les barres de gauche bougent),
///  - une echelle en dB sur une plage dynamique fixe,
///  - un plafond adaptatif lent (AGC) : un son faible ou fort remplit la meme plage, mais les attaques ressortent et les passages calmes restent bas.
/// Utilise uniquement depuis le thread UI (pas thread-safe).
/// </summary>
public sealed class SpectrumAnalyzer
{
    public const int FftSize = 4096;

    private const double MinHz = 40.0;
    private const double MaxHz = 16000.0;
    private const double RangeDb = 42.0;          // plage dynamique affichee (de la barre vide a la barre pleine)
    private const double MinCeilingDb = -45.0;    // le plafond ne descend jamais sous cette valeur (evite d'amplifier le bruit)
    private const double CeilingDecayDbPerSec = 4.0;
    private const double ContrastExponent = 1.5;  // > 1 : creuse l'ecart entre les barres hautes et basses

    private readonly int _bands;
    private readonly double[] _re = new double[FftSize];
    private readonly double[] _im = new double[FftSize];
    private readonly double[] _win = new double[FftSize];
    private readonly double[] _cos = new double[FftSize / 2];
    private readonly double[] _sin = new double[FftSize / 2];
    private readonly double[] _db;
    private readonly int[] _lo;
    private readonly int[] _hi;
    private readonly double[] _tiltDb;

    private int _preparedRate;
    private double _ceilingDb = MinCeilingDb;
    private long _lastTicks;

    /// <summary>Tampon a remplir (echantillons mono, ordre chronologique, FftSize valeurs) avant d'appeler Analyze.</summary>
    public float[] Samples { get; } = new float[FftSize];

    public SpectrumAnalyzer(int bands)
    {
        _bands = Math.Max(1, bands);
        _db = new double[_bands];
        _lo = new int[_bands];
        _hi = new int[_bands];
        _tiltDb = new double[_bands];

        for (int i = 0; i < FftSize; i++)
            _win[i] = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1));
        for (int k = 0; k < FftSize / 2; k++)
        {
            double a = 2.0 * Math.PI * k / FftSize;
            _cos[k] = Math.Cos(a);
            _sin[k] = -Math.Sin(a);
        }
    }

    public void Reset()
    {
        _ceilingDb = MinCeilingDb;
        _lastTicks = 0;
    }

    private void PrepareBands(int sampleRate)
    {
        _preparedRate = sampleRate;
        double binHz = (double)sampleRate / FftSize;
        double maxHz = Math.Min(MaxHz, sampleRate * 0.45);
        double ratio = maxHz / MinHz;
        int maxBin = FftSize / 2 - 1;

        for (int b = 0; b < _bands; b++)
        {
            double f0 = MinHz * Math.Pow(ratio, (double)b / _bands);
            double f1 = MinHz * Math.Pow(ratio, (double)(b + 1) / _bands);
            int lo = Math.Clamp((int)Math.Round(f0 / binHz), 1, maxBin);
            int hi = Math.Clamp((int)Math.Round(f1 / binHz), lo + 1, maxBin + 1);   // borne haute exclue, au moins 1 bin
            _lo[b] = lo;
            _hi[b] = hi;
            _tiltDb[b] = 3.0 * Math.Log2(Math.Sqrt(f0 * f1) / 1000.0);
        }
    }

    /// <summary>Analyse Samples et ecrit un niveau 0..1 par bande dans levels (longueur >= nombre de bandes).</summary>
    public void Analyze(int sampleRate, float[] levels)
    {
        if (sampleRate <= 0) sampleRate = 44100;
        if (sampleRate != _preparedRate) PrepareBands(sampleRate);

        for (int i = 0; i < FftSize; i++)
        {
            float s = Samples[i];
            if (float.IsNaN(s) || float.IsInfinity(s)) s = 0f;
            _re[i] = s * _win[i];
            _im[i] = 0.0;
        }
        Fft();

        double maxDb = -200.0;
        for (int b = 0; b < _bands; b++)
        {
            double sum = 0.0;
            for (int k = _lo[b]; k < _hi[b]; k++)
                sum += _re[k] * _re[k] + _im[k] * _im[k];
            double meanPower = sum / (_hi[b] - _lo[b]);

            // Fenetre de Hann : une sinusoide d'amplitude A donne |X| ~ A * N / 4.
            double amp = 4.0 * Math.Sqrt(meanPower) / FftSize;
            double db = 20.0 * Math.Log10(amp + 1e-9) + _tiltDb[b];
            _db[b] = db;
            if (db > maxDb) maxDb = db;
        }

        long now = Stopwatch.GetTimestamp();
        double dt = _lastTicks == 0 ? 0.0 : Math.Clamp((now - _lastTicks) / (double)Stopwatch.Frequency, 0.0, 0.25);
        _lastTicks = now;
        _ceilingDb = Math.Max(Math.Max(maxDb, MinCeilingDb), _ceilingDb - CeilingDecayDbPerSec * dt);

        double floorDb = _ceilingDb - RangeDb;
        for (int b = 0; b < _bands && b < levels.Length; b++)
        {
            double v = Math.Clamp((_db[b] - floorDb) / RangeDb, 0.0, 1.0);
            levels[b] = (float)Math.Pow(v, ContrastExponent);
        }
    }

    // FFT radix-2 en place (decimation dans le temps), sur _re/_im.
    private void Fft()
    {
        int n = FftSize;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (_re[i], _re[j]) = (_re[j], _re[i]);
                (_im[i], _im[j]) = (_im[j], _im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            int half = len >> 1;
            int step = n / len;
            for (int i = 0; i < n; i += len)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = _cos[k * step];
                    double wi = _sin[k * step];
                    int a = i + k;
                    int c = a + half;
                    double tr = _re[c] * wr - _im[c] * wi;
                    double ti = _re[c] * wi + _im[c] * wr;
                    _re[c] = _re[a] - tr;
                    _im[c] = _im[a] - ti;
                    _re[a] += tr;
                    _im[a] += ti;
                }
            }
        }
    }
}
