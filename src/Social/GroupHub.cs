using System;
using System.Linq;
using System.Threading;

namespace Resona.Social;

/// <summary>
/// Cote HOTE d'une session a plusieurs : regroupe les liaisons de tous les invites derriere la meme interface qu'une liaison simple.
/// Envoyer un message de controle = l'envoyer a tous (ou, si To est renseigne, a cet invite seulement) ; envoyer de l'audio = l'envoyer a tous.
/// La liste des liaisons est remplacee d'un bloc (copie a chaque ajout / retrait) : la lecture ne prend aucun verrou, ce qui compte pour l'audio (50 paquets / s).
///
/// Contre-pression PAR LIEN : l'audio d'un invite dont la connexion est trop lente (tampon d'envoi qui gonfle) n'est plus envoye A LUI SEUL ; les autres ne sont
/// pas retenus (voir SendAudioTo et BufferedAmount).
/// </summary>
public sealed class GroupHub : ISessionPeer
{
    /// <summary>Volume en attente sur le canal audio d'UN invite au-dela duquel il est declare "lent" (~3 s d'audio a 128 kbit/s : plus vieux que ca, l'audio n'est de toute facon plus jouable chez lui).</summary>
    public const ulong SlowBufferBytes = 48 * 1024;
    /// <summary>Il redevient normal quand son tampon est redescendu sous ce volume (marge pour ne pas osciller).</summary>
    private const ulong RecoverBufferBytes = SlowBufferBytes / 4;

    private readonly object _lock = new();
    private PeerLink[] _links = Array.Empty<PeerLink>();

    /// <summary>Un invite devient lent (true) ou redevient normal (false). Appele depuis le thread d'envoi audio : ne rien bloquer.</summary>
    public event Action<PeerLink, bool>? SlowChanged;

    /// <summary>Invite qui doit recevoir les octets d'un fichier en cours d'envoi (un seul envoi a la fois).</summary>
    public string? FileTargetId { get; set; }

    public PeerLink[] Links => Volatile.Read(ref _links);

    public void Add(PeerLink link)
    {
        lock (_lock) _links = _links.Append(link).ToArray();
    }

    public bool Remove(PeerLink link)
    {
        lock (_lock)
        {
            if (Array.IndexOf(_links, link) < 0) return false;
            _links = _links.Where(l => !ReferenceEquals(l, link)).ToArray();
            return true;
        }
    }

    public PeerLink? Find(string id)
    {
        foreach (var l in Links) if (l.Identified && l.Id == id) return l;
        return null;
    }

    /// <summary>La liaison en attente (invitation creee, pas encore connectee) la plus recente, pour cet ami (null = n'importe laquelle).</summary>
    public PeerLink? FindPending(string? friendId)
    {
        PeerLink? found = null;
        foreach (var l in Links)
            if (!l.Identified && !l.Peer.IsConnected && (friendId == null || l.PendingFor == friendId)) found = l;
        return found;
    }

    public bool IsConnected
    {
        get { foreach (var l in Links) if (l.Peer.IsConnected) return true; return false; }
    }

    public bool IsFileReady
    {
        get { foreach (var l in Links) if (l.Peer.IsFileReady) return true; return false; }
    }

    /// <summary>
    /// Tampon audio du lien le MOINS charge (0 s'il n'y a personne). L'emetteur audio s'arrete quand ce volume est trop grand : avec le plus charge, un seul invite
    /// lent aurait suffi a couper le son de toute la session. Les liens lents sont geres un par un (SendAudioTo).
    /// </summary>
    public ulong BufferedAmount
    {
        get
        {
            ulong min = ulong.MaxValue;
            bool any = false;
            foreach (var l in Links)
            {
                if (!l.Identified || !l.Peer.IsConnected) continue;
                any = true;
                ulong b = l.Peer.BufferedAmount;
                if (b < min) min = b;
            }
            return any ? min : 0;
        }
    }

    public ulong FileBufferedAmount
    {
        get
        {
            string? target = FileTargetId;
            if (!string.IsNullOrEmpty(target)) return Find(target)?.Peer.FileBufferedAmount ?? 0;
            ulong max = 0;
            foreach (var l in Links) { ulong b = l.Peer.FileBufferedAmount; if (b > max) max = b; }
            return max;
        }
    }

    /// <summary>A tous les invites, ou seulement a celui designe par msg.To.</summary>
    public void SendControl(CtlMsg msg)
    {
        string? to = msg.To;
        foreach (var l in Links)
        {
            if (!string.IsNullOrEmpty(to) && !(l.Identified && l.Id == to)) continue;
            l.Peer.SendControl(msg);
        }
    }

    /// <summary>A tous les invites sauf celui d'ou vient le message (relais).</summary>
    public void Relay(CtlMsg msg, PeerLink except)
    {
        foreach (var l in Links)
        {
            if (ReferenceEquals(l, except) || !l.Identified) continue;
            l.Peer.SendControl(msg);
        }
    }

    public void RelayAudio(byte[] packet, PeerLink except)
    {
        foreach (var l in Links)
        {
            if (ReferenceEquals(l, except) || !l.Identified) continue;
            SendAudioTo(l, packet);
        }
    }

    public void SendAudio(byte[] packet)
    {
        foreach (var l in Links)
        {
            if (!l.Identified) continue;
            SendAudioTo(l, packet);
        }
    }

    /// <summary>
    /// Envoie un paquet audio a UN invite, sauf si son lien est trop lent : le paquet est alors abandonne pour lui seul (il saute, les autres non).
    /// Ses trames les plus anciennes sont de toute facon trop vieilles pour etre jouees ; des qu'il a rattrape son retard, l'audio lui est de nouveau envoye.
    /// </summary>
    private void SendAudioTo(PeerLink l, byte[] packet)
    {
        if (!l.Peer.IsConnected) return;
        ulong buffered = l.Peer.BufferedAmount;
        if (buffered > SlowBufferBytes)
        {
            Interlocked.Increment(ref l.AudioDropped);
            MarkSlow(l, true);
            return;
        }
        if (l.Slow && buffered < RecoverBufferBytes) MarkSlow(l, false);
        l.Peer.SendAudio(packet);
        Interlocked.Increment(ref l.AudioSent);
    }

    private void MarkSlow(PeerLink l, bool slow)
    {
        lock (l)
        {
            if (l.Slow == slow) return;
            l.Slow = slow;
        }
        try { SlowChanged?.Invoke(l, slow); } catch { }
    }

    public void SendFile(byte[] chunk)
    {
        string? target = FileTargetId;
        if (string.IsNullOrEmpty(target)) return;
        Find(target)?.Peer.SendFile(chunk);
    }

    public void Dispose()
    {
        foreach (var l in Links) { try { l.Peer.Dispose(); } catch { } }
    }
}
