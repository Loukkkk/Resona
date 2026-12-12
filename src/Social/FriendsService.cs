using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Resona.Models;
using Resona.Services;

namespace Resona.Social;

/// <summary>Etat d'un ami tel qu'affiche dans la page.</summary>
public sealed class FriendView
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "?";
    public bool Confirmed { get; init; }
    public bool Online { get; init; }
    public bool Listening { get; init; }
}

/// <summary>Demande d'ami recue ou invitation a ecouter recue (en attente de reponse).</summary>
public sealed class IncomingView
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "?";
    public bool IsInvite { get; init; }
}

/// <summary>
/// Amis, presence et invitations en un clic : relie PresenceClient (relais MQTT publics, messages signes et chiffres de bout en bout)
/// a ListenService. Aucun serveur a configurer. Une seule methode de connexion : tu donnes ton code d'ami une fois, ton ami le colle,
/// tu acceptes sa demande, puis vous vous voyez en ligne et vous vous invitez en un clic. La signalisation WebRTC (offre / reponse)
/// ne circule qu'entre amis et ne contient aucune donnee audio.
/// </summary>
public sealed class FriendsService
{
    public static FriendsService Instance { get; } = new();

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromMinutes(5);
    private const int MaxPendingRequests = 30;

    private readonly object _gate = new();
    private readonly ListenService _listen = ListenService.Instance;
    private readonly Dictionary<string, (bool online, string status)> _presence = new();
    private readonly Dictionary<string, string> _incomingRequests = new();
    private readonly Dictionary<string, string> _incomingKeys = new();      // cle publique (base64) de qui m'a envoye une demande
    private readonly Dictionary<string, (string name, string code)> _incomingInvites = new();
    private PresenceClient? _client;
    private System.Threading.Timer? _retryTimer;
    private string? _pendingOutId;          // ami que j'ai invite (en attente de sa reponse)
    private string? _handshakePeer;
    private CancellationTokenSource? _handshakeCts;
    private bool _lastListening;

    public string Status { get; private set; } = "";

    /// <summary>Appele depuis des threads quelconques : l'abonne doit repasser sur le thread UI.</summary>
    public event Action? Changed;
    /// <summary>Une demande d'ami ou une invitation vient d'arriver (la fenetre principale affiche la bulle Accepter / Refuser).</summary>
    public event Action<IncomingView>? IncomingArrived;

    public bool IsRunning => _client != null;
    public bool IsReady => _client?.IsReady == true;

    private FriendsService()
    {
        _listen.StateChanged += OnListenStateChanged;
        // Fermeture normale de l'application : on dit "au revoir" aux amis tout de suite (sinon ils me voient en ligne ~75 s de plus).
        try { AppDomain.CurrentDomain.ProcessExit += (s, e) => { try { _client?.SayBye(); } catch { } }; } catch { }
    }

    private static string T(string fr, string en) => Strings.Current.IsFr ? fr : en;
    private ListenSettings S => _listen.Settings;
    private void RaiseChanged() { try { Changed?.Invoke(); } catch { } }
    private void SetStatus(string s) { Status = s; RaiseChanged(); }

    // ---- Demarrage / arret -------------------------------------------------------------------------------------------

    /// <summary>A appeler au lancement de l'application : se connecte si la fonction est activee.</summary>
    public void StartIfEnabled()
    {
        if (S.PresenceEnabled) Start();
    }

    public bool Start()
    {
        Stop(false);

        var c = new PresenceClient();
        c.ReadyChanged += OnReady;
        c.RelaysChanged += OnRelays;
        c.Presence += OnPresence;
        c.FriendMessage += OnFriendMessage;
        c.Signal += OnSignal;
        c.KeyLearned += OnKeyLearned;
        _client = c;
        S.PresenceEnabled = true;
        _listen.SaveSettings();
        SetStatus(T("Connexion…", "Connecting…"));
        c.Start(S.Name);
        return true;
    }

    public void Stop(bool disable = true)
    {
        PresenceClient? c;
        lock (_gate)
        {
            c = _client; _client = null;
            _presence.Clear();
            _incomingRequests.Clear();
            _incomingKeys.Clear();
            _incomingInvites.Clear();
            _pendingOutId = null;
        }
        try { _retryTimer?.Dispose(); } catch { }
        _retryTimer = null;
        CancelHandshake();
        if (c != null) { try { c.Dispose(); } catch { } }
        if (disable)
        {
            S.PresenceEnabled = false;
            _listen.SaveSettings();
            SetStatus(T("Fonction amis désactivée.", "Friends feature turned off."));
        }
        else RaiseChanged();
    }

    private void OnRelays(int connected, int total)
    {
        if (_client == null) return;
        SetStatus(connected > 0
            ? T("Connecté (" + connected + "/" + total + " relais).", "Connected (" + connected + "/" + total + " relays).")
            : T("Aucun relais joignable : nouvelle tentative…", "No relay reachable: retrying…"));
    }

    private void OnReady(bool ready)
    {
        if (ready)
        {
            _lastListening = _listen.IsConnected;
#if DEBUG
            DebugAddSiblingFriends();   // test a deux sur le meme PC : les autres instances Resona-Dev deviennent des amis toutes seules
#endif
            SendFriendsList();
            try { _retryTimer?.Dispose(); } catch { }
#if DEBUG
            // Debug : on cherche aussi les instances lancees apres celle-ci, toutes les 5 s (sinon 3 instances de test ne se voient pas).
            _retryTimer = new System.Threading.Timer(_ => RetryPendingRequests(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5));
#else
            _retryTimer = new System.Threading.Timer(_ => RetryPendingRequests(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(30));
#endif
        }
        else
        {
            try { _retryTimer?.Dispose(); } catch { }
            _retryTimer = null;
            lock (_gate) { _presence.Clear(); }
            RaiseChanged();
        }
    }

    private void SendFriendsList()
    {
        var c = _client;
        if (c == null) return;
        (string Id, string Key)[] friends;
        lock (_gate) friends = S.Friends.Select(f => (f.Id, f.Key ?? "")).ToArray();
        c.SendFriends(friends, _listen.IsConnected, S.Name);
    }

    /// <summary>A appeler quand le pseudo change.</summary>
    public void RefreshProfile() => SendFriendsList();

    /// <summary>Une demande d'ami n'arrive que si l'autre est connecte : tant qu'un ami n'a pas confirme et reste hors ligne, la demande est renvoyee.</summary>
    private void RetryPendingRequests()
    {
        var c = _client;
        if (c == null || !c.IsReady) return;
#if DEBUG
        DebugAddSiblingFriends();   // une instance de test lancee apres celle-ci devient amie sans attendre
#endif
        string[] ids;
        lock (_gate)
            ids = S.Friends.Where(f => !f.Confirmed && !(_presence.TryGetValue(f.Id, out var p) && p.online)).Select(f => f.Id).ToArray();
        foreach (var id in ids) c.SendFriendMessage("req", id);
    }

    private void OnListenStateChanged()
    {
        bool connected = _listen.IsConnected;
        if (connected && !_lastListening)
        {
            // Session etablie : plus d'invitation en cours (un hote qui invite quelqu'un d'autre pendant la session ne perd pas la sienne).
            lock (_gate) { _pendingOutId = null; _incomingInvites.Clear(); }
            CancelHandshake();
        }
        if (connected != _lastListening)
        {
            _lastListening = connected;
            SendFriendsList();
        }
    }

    private void OnKeyLearned(string id, string keyB64)
    {
        lock (_gate)
        {
            var f = S.Friends.FirstOrDefault(x => x.Id == id);
            if (f == null || !string.IsNullOrEmpty(f.Key)) return;
            f.Key = keyB64;
            _listen.SaveSettings();
        }
    }

    // ---- Amis ----------------------------------------------------------------------------------------------------------

#if DEBUG
    /// <summary>Debug : ajoute les autres instances Resona-Dev de ce PC comme amis (non confirmes : la demande part toute seule, l'autre l'accepte automatiquement).</summary>
    private void DebugAddSiblingFriends()
    {
        bool added = false;
        try
        {
            var sibs = DebugInstances.Siblings();
            lock (_gate)
            {
                foreach (var sib in sibs)
                {
                    if (sib.Id == ListenIdentity.Instance.Id || S.Friends.Any(f => f.Id == sib.Id)) continue;
                    S.Friends.Add(new FriendEntry { Id = sib.Id, Name = "Dev" + sib.Suffix, Confirmed = false });
                    added = true;
                }
                if (added) _listen.SaveSettings();
            }
        }
        catch (Exception ex) { try { LogService.Write("Listen", ex, "Debug : amis des instances voisines"); } catch { } }
        if (added) { SendFriendsList(); RaiseChanged(); }
    }
#endif

    public List<FriendView> GetFriends()
    {
        lock (_gate)
        {
            return S.Friends.Select(f =>
            {
                _presence.TryGetValue(f.Id, out var p);
                return new FriendView { Id = f.Id, Name = f.Name, Confirmed = f.Confirmed, Online = p.online, Listening = p.online && p.status == "listening" };
            })
            .OrderByDescending(v => v.Online).ThenBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    public List<IncomingView> GetIncoming()
    {
        lock (_gate)
        {
            var list = _incomingRequests.Select(kv => new IncomingView { Id = kv.Key, Name = kv.Value, IsInvite = false }).ToList();
            list.AddRange(_incomingInvites.Select(kv => new IncomingView { Id = kv.Key, Name = kv.Value.name, IsInvite = true }));
            return list;
        }
    }

    /// <summary>Mon code d'ami (contient ma cle publique) : mes amis n'ont qu'a le coller.</summary>
    public string MyFriendCode => ListenIdentity.Instance.FriendCode;

    /// <summary>Ajoute un ami par son code et lui envoie une demande. Renvoie un message d'erreur, ou null si tout va bien.</summary>
    public string? AddFriend(string? code)
    {
        string? id = ListenIdentity.ParseFriendCode(code);
        if (id == null) return T("Code d'ami invalide.", "Invalid friend code.");
        if (id == ListenIdentity.Instance.Id) return T("C'est ton propre code.", "That's your own code.");
        byte[]? codeKey = ListenIdentity.ParseFriendCodeKey(code);
        string key = codeKey == null ? "" : Convert.ToBase64String(codeKey);
        lock (_gate)
        {
            var existing = S.Friends.FirstOrDefault(f => f.Id == id);
            if (existing != null)
            {
                if (string.IsNullOrEmpty(existing.Key) && key.Length > 0) { existing.Key = key; _listen.SaveSettings(); }
                else return T("Cet ami est déjà dans ta liste.", "This friend is already in your list.");
            }
            else
            {
                bool theyAskedFirst = _incomingRequests.Remove(id, out var theirName);
                if (_incomingKeys.Remove(id, out var theirKey) && key.Length == 0) key = theirKey;
                S.Friends.Add(new FriendEntry { Id = id, Name = theirName ?? "?", Confirmed = theyAskedFirst, Key = key });
                _listen.SaveSettings();
            }
        }
        SendFriendsList();
        _client?.SendFriendMessage("req", id);
        RaiseChanged();
        return null;
    }

    public void AcceptRequest(string id)
    {
        string? name;
        lock (_gate)
        {
            if (!_incomingRequests.Remove(id, out name)) return;
            _incomingKeys.Remove(id, out var key);
            var existing = S.Friends.FirstOrDefault(f => f.Id == id);
            if (existing == null) S.Friends.Add(new FriendEntry { Id = id, Name = name, Confirmed = true, Key = key ?? "" });
            else
            {
                existing.Confirmed = true;
                if (string.IsNullOrEmpty(existing.Key) && !string.IsNullOrEmpty(key)) existing.Key = key;
            }
            _listen.SaveSettings();
        }
        SendFriendsList();
        _client?.SendFriendMessage("ok", id);
        RaiseChanged();
    }

    public void DeclineRequest(string id)
    {
        lock (_gate) { _incomingRequests.Remove(id); _incomingKeys.Remove(id); }
        RaiseChanged();
    }

    public void RemoveFriend(string id)
    {
        lock (_gate)
        {
            S.Friends.RemoveAll(f => f.Id == id);
            _presence.Remove(id);
            _incomingInvites.Remove(id);
            if (_pendingOutId == id) _pendingOutId = null;
            _listen.SaveSettings();
        }
        SendFriendsList();
        RaiseChanged();
    }

    private FriendEntry? Find(string id) { lock (_gate) return S.Friends.FirstOrDefault(f => f.Id == id); }

    private static bool ValidId(string id) => ListenIdentity.ParseFriendCode(id) != null;

    private void OnPresence(string id, string name, bool online, string status)
    {
        lock (_gate)
        {
            var f = S.Friends.FirstOrDefault(x => x.Id == id);
            if (f == null) return;
            bool dirty = false;
            if (!string.IsNullOrWhiteSpace(name) && name != "?" && f.Name != name) { f.Name = name; dirty = true; }
            // Presence mutuelle : l'autre m'a donc ajoute aussi, la demande est acceptee.
            if (online && !f.Confirmed) { f.Confirmed = true; dirty = true; }
            _presence[id] = (online, status);
            if (dirty) _listen.SaveSettings();
        }
        RaiseChanged();
    }

    private void OnFriendMessage(string kind, string from, string name, string keyB64)
    {
        if (!ValidId(from)) return;
        if (string.IsNullOrWhiteSpace(name)) name = "?";
        bool askedUser = false;
        bool answer = false;
        lock (_gate)
        {
            var f = S.Friends.FirstOrDefault(x => x.Id == from);
            if (f != null)
            {
                // Je l'avais deja ajoute : sa demande / son acceptation scelle l'amitie.
                f.Confirmed = true;
                if (name != "?") f.Name = name;
                if (string.IsNullOrEmpty(f.Key) && !string.IsNullOrEmpty(keyB64)) f.Key = keyB64;
                _listen.SaveSettings();
                answer = kind == "req";
            }
#if DEBUG
            else if (kind == "req" && DebugInstances.IsSibling(from))
            {
                // Autre instance de test sur ce PC : acceptee tout de suite (pas de clic a faire).
                S.Friends.Add(new FriendEntry { Id = from, Name = name, Confirmed = true, Key = keyB64 });
                _listen.SaveSettings();
                answer = true;
            }
#endif
            else if (kind == "req")
            {
                if (!_incomingRequests.ContainsKey(from))
                {
                    if (_incomingRequests.Count >= MaxPendingRequests) return;   // pas plus de demandes en attente (anti-spam)
                    _incomingRequests[from] = name;
                    askedUser = true;
                }
                _incomingKeys[from] = keyB64;
            }
        }
        if (answer)
        {
            SendFriendsList();
            _client?.SendFriendMessage("ok", from);
        }
        RaiseChanged();
        if (askedUser && !S.DoNotDisturb)
        {
            try { IncomingArrived?.Invoke(new IncomingView { Id = from, Name = name, IsInvite = false }); } catch { }
            _listen.FlashTaskbarExternal();
        }
    }

    // ---- Invitations en un clic ----------------------------------------------------------------------------------------

    private string DisplayName(string id, string fallback)
    {
        var f = Find(id);
        return f != null && f.Name != "?" ? f.Name : (string.IsNullOrWhiteSpace(fallback) ? "?" : fallback);
    }

    private static string NotConnected() => T("Pas de connexion aux relais : réessaie dans un instant.", "Not connected to the relays: try again in a moment.");

    /// <summary>Invite un ami en ligne : cree l'offre WebRTC et la lui envoie (chiffree). Renvoie un message d'erreur, ou null.</summary>
    public async Task<string?> InviteAsync(string id)
    {
        var c = _client;
        if (c == null || !c.IsReady) return NotConnected();
        if (_listen.IsConnected && _listen.IsHost && _listen.Members.Any(x => x.Id == id)) return T("Cet ami est déjà dans la session.", "This friend is already in the session.");
        if (_listen.IsConnected && _listen.IsHost && _listen.Members.Count >= ListenService.MaxMembers) return T("La session est pleine.", "The session is full.");
        if (_listen.IsConnected && !_listen.IsHost) return T("Tu es déjà en session : quitte-la d'abord.", "You are already in a session: leave it first.");
        lock (_gate)
        {
            if (_pendingOutId != null) return T("Une invitation est déjà en cours.", "An invitation is already pending.");
            if (!(_presence.TryGetValue(id, out var p) && p.online)) return T("Cet ami n'est pas en ligne.", "This friend is not online.");
            _pendingOutId = id;
        }
        try
        {
            string code = await _listen.CreateInviteAsync(id);
            c.SendSignal(id, "offer", code);
            StartHandshakeTimeout(id, true);
            SetStatus(T("Invitation envoyée, en attente de la réponse…", "Invitation sent, waiting for a reply…"));
            return null;
        }
        catch (Exception ex)
        {
            lock (_gate) _pendingOutId = null;
            try { _listen.CancelPending(); } catch { }
            try { LogService.Write("Listen", ex, "Invitation ami"); } catch { }
            return ex.Message;
        }
    }

    /// <summary>Accepte l'invitation recue : cree la reponse WebRTC et la renvoie ; la connexion demarre toute seule.</summary>
    public async Task<string?> AcceptInviteAsync(string id)
    {
        var c = _client;
        string code;
        lock (_gate)
        {
            if (!_incomingInvites.Remove(id, out var inv)) return T("Cette invitation n'est plus valable.", "This invitation is no longer valid.");
            code = inv.code;
        }
        RaiseChanged();
        if (c == null || !c.IsReady) return NotConnected();
        try
        {
            string reply = await _listen.AcceptInviteAsync(code);
            c.SendSignal(id, "answer", reply);
            StartHandshakeTimeout(id, false);
            SetStatus(T("Réponse envoyée, connexion en cours…", "Reply sent, connecting…"));
            return null;
        }
        catch (Exception ex)
        {
            try { c.SendSignal(id, "decline"); } catch { }
            try { LogService.Write("Listen", ex, "Acceptation invitation"); } catch { }
            return ex.Message;
        }
    }

    public void DeclineInvite(string id)
    {
        lock (_gate) _incomingInvites.Remove(id);
        _client?.SendSignal(id, "decline");
        RaiseChanged();
    }

    private void StartHandshakeTimeout(string peerId, bool outgoing)
    {
        CancelHandshake();
        var cts = new CancellationTokenSource();
        _handshakeCts = cts;
        _handshakePeer = peerId;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(HandshakeTimeout, cts.Token); } catch { return; }
            if (cts.IsCancellationRequested) return;
            bool stillPending;
            lock (_gate) stillPending = _pendingOutId == peerId;
            if (_listen.IsConnected && !(outgoing && stillPending)) return;   // session deja etablie (sauf invitation d'un hote restee sans reponse)
            lock (_gate) { if (_pendingOutId == peerId) _pendingOutId = null; }
            _handshakePeer = null;
            try { _listen.CancelPending(); } catch { }
            SetStatus(outgoing
                ? T("Pas de réponse de ton ami : invitation annulée.", "No reply from your friend: invitation cancelled.")
                : T("La connexion n'a pas abouti.", "The connection did not succeed."));
        });
    }

    private void CancelHandshake()
    {
        var cts = _handshakeCts;
        _handshakeCts = null;
        _handshakePeer = null;
        try { cts?.Cancel(); } catch { }
    }

    private void OnSignal(string from, string name, string kind, string data)
    {
        if (!ValidId(from)) return;
        var friend = Find(from);
        if (friend == null) return;
        string who = DisplayName(from, name);
        var c = _client;

        switch (kind)
        {
            case "offer":
                if (string.IsNullOrEmpty(data) || S.DoNotDisturb || _listen.IsConnected || _pendingOutId != null)
                {
                    c?.SendSignal(from, "decline");
                    return;
                }
                lock (_gate) _incomingInvites[from] = (who, data);
                RaiseChanged();
                try { IncomingArrived?.Invoke(new IncomingView { Id = from, Name = who, IsInvite = true }); } catch { }
                _listen.FlashTaskbarExternal();
                break;

            case "answer":
                bool mine;
                lock (_gate) { mine = _pendingOutId == from; if (mine) _pendingOutId = null; }
                if (!mine || string.IsNullOrEmpty(data)) return;
                try
                {
                    _listen.CompleteInvite(data, from);
                    SetStatus(T("Connexion à ", "Connecting to ") + who + "…");
                }
                catch (Exception ex)
                {
                    try { LogService.Write("Listen", ex, "Reponse ami"); } catch { }
                    CancelHandshake();
                    try { _listen.CancelPending(); } catch { }
                    SetStatus(ex.Message);
                }
                break;

            case "decline":
                bool wasMine;
                lock (_gate) { wasMine = _pendingOutId == from; if (wasMine) _pendingOutId = null; _incomingInvites.Remove(from); }
                if (wasMine)
                {
                    CancelHandshake();
                    try { _listen.CancelPending(); } catch { }
                    SetStatus(who + T(" n'est pas disponible.", " is not available."));
                    _listen.NotifyExternal(who, T("n'est pas disponible pour le moment.", "is not available right now."));
                }
                else RaiseChanged();
                break;

            case "nudge":
                if (S.DoNotDisturb) return;
                _listen.NotifyExternal(who, string.IsNullOrWhiteSpace(data) ? T("t'envoie un signe 👋", "nudged you 👋") : Clip(data));
                break;

            case "react":
                if (S.DoNotDisturb) return;
                _listen.NotifyExternal(who, Clip(data));
                break;
        }
    }

    private static string Clip(string s) => s.Length <= 80 ? s : s.Substring(0, 80);

    // ---- Signes (hors session) -----------------------------------------------------------------------------------------

    public void SendNudge(string id) => _client?.SendSignal(id, "nudge");
    public void SendReaction(string id, string emoji) => _client?.SendSignal(id, "react", emoji);
}
