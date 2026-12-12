using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Resona.Models;
using Resona.Services;

namespace Resona.Social;

// =====================================================================================================================
// Sessions a plusieurs : topologie en ETOILE autour de l'hote (celui qui a cree la 1re invitation).
//  - Les invites ne se connectent qu'a l'hote (une seule liaison chacun : le code existant ne change pas).
//  - L'hote a une liaison par invite (GroupHub) : il relaie les messages de controle (en ajoutant l'expediteur d'origine "f") et l'audio
//    (sans le re-encoder : il reecrit seulement l'horodatage, converti dans SON horloge, qui est la reference de la session).
//  - Un message peut viser un participant precis (champ "to") : l'hote le transmet a lui seul.
//  - L'hote annonce la liste des participants ("roster") et envoie un instantane a chaque nouvel arrivant (son en cours, file, reglages).
// Cote invite, tout se passe comme dans une session a 2 : sa seule liaison est celle de l'hote.
// =====================================================================================================================
public sealed partial class ListenService
{
    /// <summary>Nombre maximal de participants (hote compris).</summary>
    public const int MaxMembers = 10;

    private GroupHub? _hub;                                            // cote hote seulement
    private List<SessionMember>? _roster;                              // cote invite : participants annonces par l'hote
    private int _curSid;                                               // flux du son en cours (pour l'instantane d'un nouvel arrivant)
    private readonly Dictionary<string, string> _fileRequester = new();   // uid d'un de mes sons demande -> qui le demande
    private readonly Dictionary<string, bool> _nzBy = new();               // qui veut la normalisation (cle = identifiant du participant)
    private readonly Dictionary<string, int> _xfBy = new();                // duree de fondu enchaine de chaque participant (ms)

    public bool IsHost => _hub != null;

    // ---- Pochettes : rattrapage a l'arrivee ----------------------------------------------------------------------------------
    // Les pochettes envoyees AVANT l'arrivee d'un invite ne lui seraient jamais renvoyees (chaque uid n'est envoye qu'une fois). L'hote les garde donc :
    // les siennes (miniatures deja envoyees) et celles recues des invites (fichiers du cache, relayees par lui), et les rejoue au nouvel arrivant.
    private readonly Dictionary<string, byte[]> _coverBytes = new();   // uid -> miniature JPEG de MES pochettes deja envoyees (a lire / ecrire sous _gate)

    private void HostSendCovers(PeerLink link)
    {
        var items = new List<(string Uid, byte[] Jpg)>();
        lock (_gate)
        {
            var uids = new List<string>();
            if (Current != null) uids.Add(Current.Uid);
            uids.AddRange(Queue.Select(q => q.Uid));
            foreach (var l in _upcomingBy.Values) uids.AddRange(l.Select(q => q.Uid));   // les suites annoncees par chacun (Up next)
            foreach (string uid in uids.Distinct().Take(40))
            {
                if (_coverBytes.TryGetValue(uid, out var own)) { items.Add((uid, own)); continue; }
                if (_coverFiles.TryGetValue(uid, out var path))
                {
                    try { if (File.Exists(path)) items.Add((uid, File.ReadAllBytes(path))); } catch { }
                }
            }
        }
        if (items.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var (uid, jpg) in items)
            {
                try
                {
                    string b64 = Convert.ToBase64String(jpg);
                    int total = (b64.Length + ListenCover.ChunkChars - 1) / ListenCover.ChunkChars;
                    for (int i = 0; i < total && link.Peer.IsConnected; i++)
                    {
                        int start = i * ListenCover.ChunkChars;
                        string part = b64.Substring(start, Math.Min(ListenCover.ChunkChars, b64.Length - start));
                        await WaitSendIdleAsync(link.Peer);   // ne passe jamais devant l'audio
                        link.Peer.SendControl(new CtlMsg { T = "cov", Id = uid, A = i, B = total, Text = part });
                        if ((i & 3) == 3) await Task.Delay(5);
                    }
                }
                catch (Exception ex) { try { LogService.Write("Listen", ex, "Pochettes pour un nouvel arrivant"); } catch { } }
                await Task.Delay(60);
            }
        });
    }

    // ---- Telechargement d'un son entre deux invites : tout passe par l'hote ---------------------------------------------------
    // getfile (receveur -> hote -> proprietaire), fileinfo / filefail (proprietaire -> hote -> receveur) puis les octets du canal "fil" (proprietaire -> hote -> receveur).
    // Le proprietaire et le receveur ne savent rien de ce relais : ils se comportent comme dans une session a 2.
    private sealed class FileReq { public string RequesterId = ""; public string OwnerId = ""; }
    private sealed class FileRoute
    {
        public string Uid = ""; public string TargetId = ""; public long Left;
        /// <summary>Octets recus du proprietaire, en attente d'etre transmis au receveur au rythme de SA liaison (sinon ils s'empilent dans la file d'envoi de l'hote et retardent l'audio de tous).</summary>
        public readonly System.Threading.Channels.Channel<byte[]> Q = System.Threading.Channels.Channel.CreateUnbounded<byte[]>(new System.Threading.Channels.UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    }
    private readonly object _routeGate = new();
    private readonly Dictionary<string, FileReq> _fileReqs = new();        // uid -> qui demande ce son, et a qui
    private readonly Dictionary<string, FileRoute> _fileRoutes = new();    // id du proprietaire -> a qui vont les octets qu'il envoie

    private void HostNoteFileRequest(string uid, string requesterId, string ownerId)
    {
        lock (_routeGate) _fileReqs[uid] = new FileReq { RequesterId = requesterId, OwnerId = ownerId };
    }

    /// <summary>Reponse d'un proprietaire (fileinfo / filefail sans destinataire) : elle va au seul receveur. Faux si ce n'est pas un telechargement que l'hote fait passer.</summary>
    private bool HostRouteFileMessage(PeerLink link, CtlMsg m)
    {
        var hub = _hub;
        if (hub == null || string.IsNullOrEmpty(m.Id)) return false;
        if (m.T != "fileinfo" && m.T != "filefail") return false;
        string uid = m.Id!;
        FileReq? req;
        FileRoute? newRoute = null;
        lock (_routeGate)
        {
            if (!_fileReqs.TryGetValue(uid, out req) || req.OwnerId != link.Id) return false;
            if (m.T == "fileinfo")
            {
                if (req.RequesterId != Settings.SelfId)
                {
                    if (_fileRoutes.TryGetValue(link.Id, out var old)) old.Q.Writer.TryComplete();
                    newRoute = new FileRoute { Uid = uid, TargetId = req.RequesterId, Left = (long)(m.A ?? 0) + (long)(m.B ?? 0) };
                    _fileRoutes[link.Id] = newRoute;
                }
            }
            else
            {
                _fileReqs.Remove(uid);
                if (_fileRoutes.Remove(link.Id, out var failed)) failed.Q.Writer.TryComplete();
            }
        }
        if (newRoute != null) StartRouteDrain(newRoute);
        if (req.RequesterId == Settings.SelfId) OnControl(m);   // c'est moi (l'hote) qui telecharge : je le traite, sans le montrer aux autres
        else hub.Find(req.RequesterId)?.Peer.SendControl(m);
        return true;
    }

    /// <summary>Octets d'un fichier venant d'un invite : si l'hote les fait passer vers un autre invite, ils lui sont transmis (vrai) ; sinon ils sont pour l'hote (faux).</summary>
    private bool HostRelayFile(PeerLink from, byte[] data)
    {
        FileRoute? route;
        bool finished;
        lock (_routeGate)
        {
            if (!_fileRoutes.TryGetValue(from.Id, out route)) return false;
            route.Left -= data.Length;
            finished = route.Left <= 0;
            if (finished) { _fileRoutes.Remove(from.Id); _fileReqs.Remove(route.Uid); }
        }
        route.Q.Writer.TryWrite(data);   // la transmission se fait dans StartRouteDrain : ce thread (partage avec l'audio) n'attend jamais
        if (finished) route.Q.Writer.TryComplete();
        return true;
    }

    /// <summary>Transmet au receveur les octets d'un fichier relaye, au rythme de sa liaison (meme cadence adaptative que l'envoi direct). Receveur parti : les octets sont jetes.</summary>
    private void StartRouteDrain(FileRoute route)
    {
        var hub = _hub;
        if (hub == null) return;
        _ = Task.Run(async () =>
        {
            var pacer = new FilePacer(() => hub.Find(route.TargetId)?.Clock.RttMs ?? double.NaN);
            try
            {
                await foreach (var chunk in route.Q.Reader.ReadAllAsync())
                {
                    var target = hub.Find(route.TargetId);
                    if (target == null) continue;
                    if (!await pacer.PaceAsync(chunk.Length, () => target.Peer.FileBufferedAmount, () => ReferenceEquals(_hub, hub) && target.Peer.IsConnected)) continue;
                    target.Peer.SendFile(chunk);
                }
            }
            catch (Exception ex) { try { LogService.Write("Listen", ex, "Relais de fichier"); } catch { } }
        });
    }

    /// <summary>Un participant part : ses transferts en cours s'arretent ; si c'etait le proprietaire, le receveur est prevenu (sinon il attendrait pour rien).</summary>
    private void HostDropFileRoutes(string id)
    {
        var notify = new List<(string Target, string Uid)>();
        lock (_routeGate)
        {
            foreach (var kv in _fileRoutes.Where(kv => kv.Key == id || kv.Value.TargetId == id).ToList())
            {
                _fileRoutes.Remove(kv.Key);
                kv.Value.Q.Writer.TryComplete();
                _fileReqs.Remove(kv.Value.Uid);
                if (kv.Key == id) notify.Add((kv.Value.TargetId, kv.Value.Uid));
            }
            foreach (var kv in _fileReqs.Where(kv => kv.Value.OwnerId == id || kv.Value.RequesterId == id).ToList())
            {
                _fileReqs.Remove(kv.Key);
                if (kv.Value.OwnerId == id && kv.Value.RequesterId != id) notify.Add((kv.Value.RequesterId, kv.Key));
            }
        }
        bool fr = Strings.Current.IsFr;
        foreach (var (target, uid) in notify.Distinct())
        {
            var msg = new CtlMsg { T = "filefail", Id = uid, Text = fr ? "Le propriétaire de ce son a quitté la session." : "The owner of this track left the session." };
            if (target == Settings.SelfId) OnControl(msg);
            else _hub?.Find(target)?.Peer.SendControl(msg);
        }
    }

    /// <summary>Fin de session : on oublie les pochettes gardees et les transferts en cours. (A appeler sous _gate.)</summary>
    private void ClearGroupCaches()
    {
        _coverBytes.Clear();
        lock (_routeGate) { foreach (var r in _fileRoutes.Values) r.Q.Writer.TryComplete(); _fileReqs.Clear(); _fileRoutes.Clear(); }
    }

    private long _lastRosterTick;   // derniere diffusion du roster par l'hote (il le rediffuse regulierement : c'est ce qui porte les pings de chacun)
    private const int RosterRefreshMs = 3000;

    /// <summary>Identifiant de l'hote de la session (moi si je le suis ; sinon le premier du roster annonce par l'hote).</summary>
    public string HostId
    {
        get
        {
            if (_hub != null) return Settings.SelfId;
            lock (_gate)
            {
                var roster = _roster;
                if (roster != null && roster.Count > 0) return roster[0].Id;
                return PeerId;
            }
        }
    }

    private static int RoundRtt(double ms) => double.IsNaN(ms) || ms < 0 ? -1 : (int)Math.Round(ms);

    /// <summary>Latence (ms) entre ce participant et l'hote : mesuree directement par l'hote, annoncee dans le roster pour les invites. NaN = inconnue (ou participant = hote).</summary>
    public double RttOf(string id)
    {
        if (string.IsNullOrEmpty(id) || id == HostId) return double.NaN;
        var hub = _hub;
        if (hub != null) return hub.Find(id)?.Clock.RttMs ?? double.NaN;
        if (id == Settings.SelfId) return _clock.RttMs;   // invite : ma propre liaison vers l'hote
        lock (_gate)
        {
            var r = _roster?.FirstOrDefault(x => x.Id == id);
            return r != null && r.Rtt >= 0 ? r.Rtt : double.NaN;
        }
    }

    /// <summary>Hote seulement : exclut un participant. Il est prevenu (message "full" / "kick"), puis sa liaison est fermee et la session continue pour les autres.</summary>
    public void KickMember(string id)
    {
        var hub = _hub;
        if (hub == null || string.IsNullOrEmpty(id) || id == Settings.SelfId) return;
        var link = hub.Find(id);
        if (link == null) return;
        link.Kicked = true;
        try { LogService.Write("Listen", "Exclusion de " + link.Name + " (" + id + ")"); } catch { }
        try { link.Peer.SendControl(new CtlMsg { T = "full", Text = "kick" }); } catch { }
        _ = Task.Run(async () =>
        {
            await Task.Delay(400);   // laisse partir le message avant de fermer la liaison
            HostRemoveMember(link, false);
        });
    }

    /// <summary>Latence reseau affichee : celle de l'hote pour un invite ; la pire des liaisons pour l'hote.</summary>
    public double PeerRttMs
    {
        get
        {
            var hub = _hub;
            if (hub == null) return _clock.RttMs;
            double max = double.NaN;
            foreach (var l in hub.Links)
            {
                double r = l.Clock.RttMs;
                if (double.IsNaN(r)) continue;
                if (double.IsNaN(max) || r > max) max = r;
            }
            return max;
        }
    }

    private static string? Tgt(string? id) => string.IsNullOrEmpty(id) ? null : id;

    /// <summary>Pseudo d'un participant (celui de l'autre personne si inconnu : session a 2).</summary>
    public string NameOf(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            // Message sans expediteur : il vient de l'hote (c'est lui qui relaie et qui signe les messages des autres), ou de l'unique autre personne.
            var lk = _link;
            if (_hub == null && lk != null && !string.IsNullOrWhiteSpace(lk.Name)) return lk.Name;
            return string.IsNullOrEmpty(PeerName) ? "?" : PeerName;
        }
        if (id == Settings.SelfId) return Settings.Name;
        foreach (var m in Members) if (m.Id == id) return m.Name;
        return string.IsNullOrEmpty(PeerName) ? "?" : PeerName;
    }

    private string? OwnerOfUid(string uid)
    {
        lock (_gate)
        {
            if (Current != null && Current.Uid == uid) return Current.OwnerId;
            var q = Queue.FirstOrDefault(x => x.Uid == uid);
            if (q != null) return q.OwnerId;
            return _history.FindLast(x => x.Uid == uid)?.OwnerId;
        }
    }

    /// <summary>Le participant qui suit le mien dans la liste (ordre de la session, identique chez tous) : c'est a lui de prendre le relais.</summary>
    private string? NextMemberAfterMe() => NextMemberAfter(Settings.SelfId);

    /// <summary>Le participant qui suit celui-ci dans la liste de la session (meme ordre chez tous : l'hote, puis les invites dans l'ordre d'arrivee). Null s'il est inconnu ou seul.</summary>
    private string? NextMemberAfter(string id)
    {
        var ms = Members;
        if (ms.Count < 2) return null;
        int i = ms.FindIndex(x => x.Id == id);
        if (i < 0) return null;
        return ms[(i + 1) % ms.Count].Id;
    }

    /// <summary>Participants dans l'ordre de l'alternance, en commencant par celui qui lancera le prochain son (sert au Up next).</summary>
    public List<string> AlternationOrder()
    {
        var ids = Members.Select(m => m.Id).ToList();
        int i = ids.IndexOf(NextChainerId);
        if (i > 0) ids = ids.Skip(i).Concat(ids.Take(i)).ToList();
        return ids;
    }

    /// <summary>Un participant part : ses annonces (suite, normalisation, fondu) ne comptent plus. (A appeler sous _gate.)</summary>
    private void RemoveMemberAggregatesLocked(string id)
    {
        _upcomingBy.Remove(id);
        _nzBy.Remove(id);
        _xfBy.Remove(id);
        _peerWantsNormalization = _nzBy.Values.Any(v => v);
        Volatile.Write(ref _peerFadeMs, _xfBy.Values.DefaultIfEmpty(0).Max());
    }

    /// <summary>Annule les invitations en attente (sans toucher a une session deja etablie). Sans session ni invite connectee, remet tout a zero.</summary>
    public void CancelPending()
    {
        var hub = _hub;
        if (hub == null)
        {
            if (!_sessionActive) Disconnect(false);
            return;
        }
        foreach (var l in hub.Links)
        {
            if (l.Identified || l.Peer.IsConnected) continue;
            hub.Remove(l);
            try { l.Peer.Dispose(); } catch { }
        }
        if (!_sessionActive && hub.Links.Length == 0) Disconnect(false);
    }

    private void RefreshPeerNamesLocked()
    {
        var hub = _hub;
        if (hub == null) return;
        var ids = hub.Links.Where(l => l.Identified).ToList();
        PeerName = string.Join(", ", ids.Select(l => l.Name));
        PeerId = ids.Count > 0 ? ids[0].Id : "";
    }

    // ---- Cote hote : une liaison d'invite ------------------------------------------------------------------------------

    private void OnHostLinkConnection(PeerLink link, bool connected)
    {
        var hub = _hub;
        if (hub == null) return;
        if (connected)
        {
            Volatile.Write(ref link.LastRxTick, Environment.TickCount64);
            link.Peer.SendControl(new CtlMsg { T = "hello", Id = Settings.SelfId, Name = Settings.Name, V = ProtocolVersion });
            OnConnectionChanged(true);   // 1re liaison : demarre la session ; ensuite sans effet (deja active)
        }
        else HostRemoveMember(link, true);
    }

    private void OnHostLinkControl(PeerLink link, CtlMsg m)
    {
        var hub = _hub;
        if (hub == null) return;
        Volatile.Write(ref link.LastRxTick, Environment.TickCount64);
        switch (m.T)
        {
            case "ping":
                link.Peer.SendControl(new CtlMsg { T = "pong", A = m.A, B = ListenClock.NowMs });
                return;
            case "pong":
                if (m.A.HasValue && m.B.HasValue) { link.Clock.AddSample(m.A.Value, m.B.Value, ListenClock.NowMs); Changed(); }
                return;
            case "hello":
                HostOnHello(link, m);
                return;
            case "bye":
                HostRemoveMember(link, false);
                return;
        }
        if (!link.Identified) return;   // rien n'est pris en compte avant son "hello"

        // Reglages communs : a la connexion, ceux de l'hote s'imposent (l'annonce de l'invite est ignoree). Ensuite chacun peut les changer (B = 0).
        if ((m.T == "alt" || m.T == "rep") && (m.B ?? 0) > 0.5) return;

        m.From = link.Id;
        string? to = m.To;
        if (string.IsNullOrEmpty(to) && HostRouteFileMessage(link, m)) return;   // reponse d'un proprietaire a un telechargement : elle ne va qu'au receveur
        if (!string.IsNullOrEmpty(to) && to != Settings.SelfId)
        {
            if (m.T == "getfile" && !string.IsNullOrEmpty(m.Id)) HostNoteFileRequest(m.Id!, link.Id, to);   // se souvenir de qui demande quoi, pour router la reponse
            hub.Find(to)?.Peer.SendControl(m);   // message pour un autre invite : l'hote ne fait que le transmettre
            return;
        }
        if (string.IsNullOrEmpty(to)) hub.Relay(m, link);   // pour tout le monde : les autres invites le recoivent aussi
        OnControl(m);                                        // et l'hote le prend en compte comme un invite
    }

    private void OnHostLinkAudio(PeerLink link, byte[] pkt)
    {
        var hub = _hub;
        if (hub == null || !link.Identified) return;
        if (pkt.Length <= ListenPacket.HeaderSize || pkt[0] != ListenPacket.Magic) return;
        if (link.Clock.Samples == 0) return;   // horloge de cet invite pas encore connue : l'horodatage serait faux
        // L'invite horodate dans SON horloge : on le convertit dans celle de l'hote (reference de la session) avant de relayer et de jouer.
        double playAtHost = BitConverter.ToDouble(pkt, 9) - link.Clock.OffsetMs;
        BitConverter.TryWriteBytes(pkt.AsSpan(9, 8), playAtHost);
        hub.RelayAudio(pkt, link);
        _receiver?.OnPacket(pkt);   // l'horloge de l'hote est l'identite (voir ClockSync.SetIdentity)
    }

    private void HostOnHello(PeerLink link, CtlMsg m)
    {
        var hub = _hub;
        if (hub == null) return;
        string id = m.Id ?? "";
        string name = string.IsNullOrWhiteSpace(m.Name) ? "?" : m.Name!.Trim();
        int proto = m.V ?? 2;
        var others = hub.Links.Where(l => !ReferenceEquals(l, link) && l.Identified).ToArray();

        string? refuse = null;
        if (id.Length == 0 || id == Settings.SelfId || others.Any(o => o.Id == id)) refuse = "dup";
        else if (others.Length + 2 > MaxMembers) refuse = "full";
        else if (others.Length > 0 && (proto < 3 || others.Any(o => o.Protocol < 3))) refuse = "legacy";
        if (refuse != null)
        {
            try { LogService.Write("Listen", "Arrivee refusee (" + refuse + ") : " + name + " (" + id + ")"); } catch { }
            link.Peer.SendControl(new CtlMsg { T = "full", Text = refuse });
            hub.Remove(link);
            var refused = link;
            _ = Task.Run(async () =>
            {
                await Task.Delay(400);
                try { refused.Peer.Dispose(); } catch { }
                if (!hub.Links.Any(l => l.Identified || l.Peer.IsConnected) && _hub == hub && !hub.Links.Any(l => l.Identified))
                {
                    try { Disconnect(false); } catch { }
                }
            });
            return;
        }

        string baseName = name;
        int n = 2;
        while (name == Settings.Name || others.Any(o => o.Name == name)) name = baseName + " (" + n++ + ")";

        link.Name = name;
        link.Protocol = proto;
        link.Id = id;   // en dernier : c'est ce qui rend la liaison "identifiee"
        lock (_gate) { RefreshPeerNamesLocked(); _lastUpSig = ""; }
        try { LogService.Write("Listen", "Arrivee : " + name + " (" + id + ", protocole " + proto + "), participants : " + (others.Length + 2)); } catch { }

        HostBroadcastRoster();
        HostSendSnapshot(link);
        HostSendCovers(link);   // pochettes deja envoyees avant son arrivee
        hub.SendControl(new CtlMsg { T = "upreq" });   // chacun reannonce sa suite (Up next) pour le nouvel arrivant
        // Deuxieme demande un peu plus tard : a la 1re, le nouvel arrivant n'a pas toujours fini d'entrer en session (alternance recue apres, interface pas prete) et sa propre suite ne partait pas.
        _ = Task.Run(async () =>
        {
            await Task.Delay(2500);
            if (!ReferenceEquals(_hub, hub) || !hub.Links.Contains(link)) return;
            lock (_gate) _lastUpSig = "";
            hub.SendControl(new CtlMsg { T = "upreq" });
            Changed();
        });
        HostFastPing(link);
        if (others.Length > 0) NotifyUser(name, Strings.Current.IsFr ? "a rejoint la session." : "joined the session.");
        SetStatus(Strings.Current.IsFr ? "Connecté." : "Connected.");   // sinon le statut resterait sur "Connexion en cours…" (posé par CompleteInvite) : OnConnectionChanged ne le remet qu'à la 1re connexion
    }

    private void HostBroadcastRoster()
    {
        var hub = _hub;
        if (hub == null) return;
        var msg = new CtlMsg { T = "roster", Members = Members };
        foreach (var l in hub.Links)
            if (l.Identified) l.Peer.SendControl(msg);   // seulement ceux qui ont dit bonjour : une invitation en attente n'a pas encore de canal ouvert
        _lastRosterTick = Environment.TickCount64;
    }

    /// <summary>Tout ce qu'un nouvel arrivant doit savoir pour etre dans l'etat de la session : reglages communs, file, son en cours (et sa pause).</summary>
    private void HostSendSnapshot(PeerLink link)
    {
        var p = link.Peer;
        p.SendControl(new CtlMsg { T = "alt", A = AlternateMix ? 1 : 0, B = 0 });
        try { var rp = RepeatModeProvider; if (rp != null) p.SendControl(new CtlMsg { T = "rep", A = rp(), B = 1 }); } catch { }
        if (_fxActive) p.SendControl(new CtlMsg { T = "fx", A = _fxParty ? 1 : 0, B = _fxSkip ? 1 : 0 });
        if (_lastSentFade >= 0) p.SendControl(new CtlMsg { T = "xf", A = _lastSentFade });
        if (_sentNormalization >= 0) p.SendControl(new CtlMsg { T = "nz", A = _sentNormalization });
        // Ce que les AUTRES participants ont annonce (normalisation, fondu) : le nouvel arrivant en a besoin s'il diffuse un son.
        List<KeyValuePair<string, bool>> nzs;
        List<KeyValuePair<string, int>> xfs;
        lock (_gate) { nzs = _nzBy.Where(kv => kv.Key != link.Id).ToList(); xfs = _xfBy.Where(kv => kv.Key != link.Id).ToList(); }
        foreach (var kv in nzs) p.SendControl(new CtlMsg { T = "nz", A = kv.Value ? 1 : 0, From = kv.Key });
        foreach (var kv in xfs) p.SendControl(new CtlMsg { T = "xf", A = kv.Value, From = kv.Key });
        // Up next : la suite deja annoncee par chacun des autres participants, rejouee tout de suite au nouvel arrivant (sans attendre qu'ils la reannoncent : alternance des sons des l'arrivee).
        List<KeyValuePair<string, List<QueueItem>>> ups;
        lock (_gate) ups = _upcomingBy.Where(kv => kv.Key != link.Id).Select(kv => new KeyValuePair<string, List<QueueItem>>(kv.Key, kv.Value.ToList())).ToList();
        foreach (var kv in ups) p.SendControl(new CtlMsg { T = "up", Queue = kv.Value, From = kv.Key });

        string drv;
        List<QueueItem> q;
        QueueItem? cur;
        bool paused;
        int sid;
        lock (_gate) { drv = Driver; q = Queue.ToList(); cur = Current; paused = IsPaused; sid = _curSid; }
        if (!string.IsNullOrEmpty(drv)) p.SendControl(new CtlMsg { T = "drv", Id = drv });
        if (q.Count > 0) p.SendControl(new CtlMsg { T = "qset", Queue = q });
        if (cur != null && sid != 0)
        {
            p.SendControl(new CtlMsg { T = "play", Item = cur, Sid = sid });
            if (paused) p.SendControl(new CtlMsg { T = "state", Act = "pause" });
        }
    }

    /// <summary>Synchro d'horloge rapide avec un nouvel arrivant (les pings normaux sont espaces de 2 s).</summary>
    private void HostFastPing(PeerLink link)
    {
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 16 && link.Peer.IsConnected; i++)
            {
                link.Peer.SendControl(new CtlMsg { T = "ping", A = ListenClock.NowMs });
                await Task.Delay(100);
            }
        });
    }

    /// <summary>Un invite part (message d'au revoir, liaison perdue ou silence trop long). Le dernier qui part met fin a la session ; sinon elle continue pour les autres.</summary>
    private void HostRemoveMember(PeerLink link, bool lost)
    {
        var hub = _hub;
        if (hub == null || !hub.Remove(link)) return;   // deja retire (la fermeture de la liaison rappelle cette methode)
        bool kicked = link.Kicked;
        if (kicked) lost = false;   // sa liaison se ferme parce qu'on l'a exclu, pas parce qu'elle est tombee
        bool identified = link.Identified;
        string id = link.Id;
        string name = string.IsNullOrWhiteSpace(link.Name) ? "?" : link.Name;
        if (identified) HostLogStats(link, true);   // bilan de sa presence dans la session
        try { link.Peer.Dispose(); } catch { }

        if (!identified)
        {
            // Invitation jamais aboutie : si c'etait la seule et qu'aucune session n'a demarre, on remet tout a zero.
            if (!_sessionActive && hub.Links.Length == 0)
            {
                Disconnect(false);
                SetStatus(Strings.Current.IsFr ? "Connexion perdue." : "Connection lost.");
            }
            return;
        }

        if (!hub.Links.Any(l => l.Identified))
        {
            EndByPeer(name, lost);   // plus personne : la session est terminee (comme a 2)
            return;
        }

        bool fr = Strings.Current.IsFr;
        List<QueueItem> queueCopy;
        string? deadUid = null;
        lock (_gate)
        {
            Queue.RemoveAll(q => q.OwnerId == id);   // ses sons ne peuvent plus etre diffuses
            queueCopy = Queue.ToList();
            _history.RemoveAll(h => h.OwnerId == id);
            if (Current != null && Current.OwnerId == id) { deadUid = Current.Uid; Current = null; IsPaused = false; }
            if (Driver == id) Driver = "";
            RemoveMemberAggregatesLocked(id);
            RefreshPeerNamesLocked();
            _lastUpSig = "";
        }
        if (deadUid != null)
        {
            try { _output?.Player.Flush(); _receiver?.Reset(); } catch { }
            hub.SendControl(new CtlMsg { T = "end", Id = deadUid, Act = "fail" });   // son interrompu : personne n'enchaine a sa place
        }
        hub.SendControl(new CtlMsg { T = "qset", Queue = queueCopy });
        HostDropFileRoutes(id);
        HostBroadcastRoster();
        try { LogService.Write("Listen", "Depart : " + name + " (" + id + ", " + (lost ? "connexion perdue" : "volontaire") + ")"); } catch { }
        NotifyUser(name, kicked ? (fr ? "a été exclu de la session." : "was removed from the session.")
            : lost ? (fr ? "a quitté la session (connexion perdue)." : "left the session (connection lost).")
            : (fr ? "a quitté la session." : "left the session."));
        Changed();
        if (deadUid != null) StartNextIfMine();
    }

    /// <summary>Surveillance des invites (boucle rapide) : un invite muet depuis PeerTimeoutMs est parti sans prevenir.</summary>
    private void HostWatchAlive()
    {
        var hub = _hub;
        if (hub == null) return;
        long now = Environment.TickCount64;
        if (now - _lastRosterTick >= RosterRefreshMs) HostBroadcastRoster();   // rafraichit les pings affiches chez les invites
        foreach (var l in hub.Links)
        {
            if (!l.Identified) continue;
            if (l.StatTick == 0) l.StatTick = now;
            else if (now - l.StatTick >= StatsLogEveryMs) HostLogStats(l, false);
            if (now - Volatile.Read(ref l.LastRxTick) < PeerTimeoutMs) continue;
            try { LogService.Write("Listen", "Plus de nouvelles de " + l.Name + " depuis " + PeerTimeoutMs / 1000 + " s."); } catch { }
            HostRemoveMember(l, true);
        }
    }

    // ---- Robustesse : lien lent, stats par participant ---------------------------------------------------------------------
    // Un invite dont la connexion est trop lente ne ralentit plus personne : GroupHub abandonne l'audio pour lui seul (voir GroupHub.SendAudioTo).
    // Ici : l'hote est prevenu (journal + bulle), l'invite aussi, et chaque participant a ses stats (audio envoye / abandonne) dans le journal et dans la carte Participants.

    private const int StatsLogEveryMs = 30000;
    private const int SlowToastEveryMs = 30000;

    /// <summary>Statistiques d'envoi audio de l'hote vers un participant.</summary>
    public readonly record struct MemberLinkStats(long AudioSent, long AudioDropped, bool Slow);

    /// <summary>Hote seulement : stats d'envoi vers ce participant (null si inconnu ou si je ne suis pas l'hote).</summary>
    public MemberLinkStats? StatsOf(string id)
    {
        var l = _hub?.Find(id);
        if (l == null) return null;
        return new MemberLinkStats(Interlocked.Read(ref l.AudioSent), Interlocked.Read(ref l.AudioDropped), l.Slow);
    }

    /// <summary>Le lien d'un invite devient trop lent (ou redevient normal). Appele depuis le thread d'envoi audio : tout le travail part sur une tache, rien n'est bloque.</summary>
    private void HostOnLinkSlow(PeerLink link, bool slow)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (!link.Identified) return;
                ulong buffered = 0;
                try { buffered = link.Peer.BufferedAmount; } catch { }
                try
                {
                    LogService.Write("Listen", (slow ? "Lien lent : " : "Lien redevenu normal : ") + link.Name + " (" + link.Id + "), tampon " + buffered / 1024 + " Ko, audio envoye "
                        + Interlocked.Read(ref link.AudioSent) + ", abandonne " + Interlocked.Read(ref link.AudioDropped) + (slow ? " : l'audio lui est abandonne a lui seul" : ""));
                }
                catch { }
                Changed();   // la carte Participants affiche l'avertissement
                if (!slow) return;
                long now = Environment.TickCount64;
                if (link.LastSlowToastTick != 0 && now - link.LastSlowToastTick < SlowToastEveryMs) return;
                link.LastSlowToastTick = now;
                bool fr = Strings.Current.IsFr;
                Toast(link.Name, fr ? "a une connexion trop lente : le son saute chez lui, pas chez les autres." : "has a connection that is too slow: audio skips for them, not for the others.");
                link.Peer.SendControl(new CtlMsg { T = "slow" });   // l'invite sait pourquoi ca saute (le message arrive avec un peu de retard : meme file d'envoi que l'audio)
            }
            catch { }
        });
    }

    /// <summary>Ecrit dans le journal les stats d'un invite : l'evolution depuis le dernier point (final = faux), ou le total de sa presence (final = vrai, a son depart).</summary>
    private void HostLogStats(PeerLink l, bool final)
    {
        long now = Environment.TickCount64;
        long sent = Interlocked.Read(ref l.AudioSent), drop = Interlocked.Read(ref l.AudioDropped);
        long ds = final ? sent : sent - l.StatSentMark;
        long dd = final ? drop : drop - l.StatDroppedMark;
        l.StatSentMark = sent; l.StatDroppedMark = drop; l.StatTick = now;
        if (!final && ds + dd == 0) return;   // rien n'a ete diffuse depuis le dernier point (pas de son en cours)
        double pct = ds + dd > 0 ? dd * 100.0 / (ds + dd) : 0;
        double rtt = l.Clock.RttMs;
        ulong buffered = 0;
        try { buffered = l.Peer.BufferedAmount; } catch { }
        try
        {
            LogService.Write("Listen", (final ? "Bilan de " : "Stats de ") + l.Name + " : latence " + (double.IsNaN(rtt) ? "?" : ((int)rtt).ToString()) + " ms, audio envoye " + ds
                + ", abandonne " + dd + " (" + pct.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " %), tampon " + buffered / 1024 + " Ko, lien lent : " + (l.Slow ? "oui" : "non"));
        }
        catch { }
    }

    // ---- Cote invite : annonces de l'hote -----------------------------------------------------------------------------

    private void HandleRoster(List<SessionMember>? list)
    {
        if (list == null) return;
        List<SessionMember>? old;
        lock (_gate)
        {
            old = _roster;
            _roster = list.ToList();
            PeerName = string.Join(", ", list.Where(x => x.Id != Settings.SelfId).Select(x => x.Name));
        }
        if (old != null)
        {
            bool fr = Strings.Current.IsFr;
            foreach (var n in list)
                if (n.Id != Settings.SelfId && !old.Any(o => o.Id == n.Id)) NotifyUser(n.Name, fr ? "a rejoint la session." : "joined the session.");
            foreach (var o in old)
                if (o.Id != Settings.SelfId && !list.Any(n => n.Id == o.Id)) NotifyUser(o.Name, fr ? "a quitté la session." : "left the session.");
        }
        Changed();
    }

    private void HandleRefused(string? why)
    {
        bool fr = Strings.Current.IsFr;
        string text = why switch
        {
            "full" => fr ? "La session est pleine." : "The session is full.",
            "kick" => fr ? "L'hôte t'a exclu de la session." : "The host removed you from the session.",
            "legacy" => fr ? "Tous les participants d'une session à plusieurs doivent avoir la dernière version de Resona." : "Everyone in a group session must have the latest version of Resona.",
            _ => fr ? "Connexion refusée par l'hôte." : "Connection refused by the host."
        };
        _ = Task.Run(() =>
        {
            try { Disconnect(false); } catch { }
            SetStatus(text);
            NotifyUser("Resona", text);
        });
    }
}
