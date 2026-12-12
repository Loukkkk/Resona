using System;
using System.Threading.Tasks;

namespace Resona.Social;

/// <summary>
/// Cadence l'envoi d'un fichier sur une liaison qui porte aussi l'audio : un fichier ne doit jamais saturer la liaison montante de celui qui l'envoie
/// (l'audio, les pings et les messages passent par la MEME file d'envoi SCTP : tout ce qui s'y empile retarde le son et gonfle la latence affichee).
///  - la file d'envoi du canal fichier est gardee tres courte (MaxQueued) : le debit s'ajuste tout seul sur ce que la liaison peut vraiment ecouler ;
///  - le debit visé monte doucement tant que la latence (RTT) reste proche de sa valeur de repos, et chute des qu'elle gonfle.
/// </summary>
public sealed class FilePacer
{
    private const double StartRate = 150_000;     // octets / s au depart
    private const double MinRate = 40_000;        // jamais en dessous : le transfert avance toujours (l'audio ne prend que ~16 Ko/s)
    private const double MaxRate = 400_000;
    private const ulong MaxQueued = 8 * 1024;     // octets du fichier deja confies a la liaison mais pas encore partis

    private readonly Func<double> _rttMs;
    private double _rate = StartRate;
    private double _nextMs;
    private double _lastAdjustMs;
    private double _baseRtt = double.NaN;
    private double _lastRtt = double.NaN;

    /// <param name="rttMs">Latence actuelle vers celui qui recoit (NaN = inconnue).</param>
    public FilePacer(Func<double> rttMs) { _rttMs = rttMs; }

    /// <summary>Attend le bon moment pour envoyer <paramref name="bytes"/> octets. Faux si l'envoi doit s'arreter (session finie, liaison fermee).</summary>
    public async Task<bool> PaceAsync(int bytes, Func<ulong> queued, Func<bool> alive)
    {
        Adjust();
        while (true)
        {
            if (!alive()) return false;
            double wait = _nextMs - ListenClock.NowMs;
            if (wait <= 1) break;
            await Task.Delay((int)Math.Min(wait, 100));
        }
        while (queued() > MaxQueued)
        {
            if (!alive()) return false;
            await Task.Delay(10);
        }
        if (!alive()) return false;
        _nextMs = Math.Max(ListenClock.NowMs, _nextMs) + bytes * 1000.0 / _rate;
        return true;
    }

    private void Adjust()
    {
        double now = ListenClock.NowMs;
        if (now - _lastAdjustMs < 1000) return;
        _lastAdjustMs = now;
        double rtt = _rttMs();
        if (double.IsNaN(rtt) || rtt <= 0 || rtt == _lastRtt) return;   // pas de nouvelle mesure depuis la derniere fois
        _lastRtt = rtt;
        if (double.IsNaN(_baseRtt) || rtt < _baseRtt) _baseRtt = rtt;
        if (rtt > _baseRtt * 1.6 + 40) _rate = Math.Max(MinRate, _rate * 0.6);   // la liaison se remplit : on ralentit vite
        else _rate = Math.Min(MaxRate, _rate + 25_000);                          // sinon on remonte doucement
    }
}
