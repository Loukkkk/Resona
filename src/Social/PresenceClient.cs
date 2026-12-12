using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Resona.Social;

/// <summary>
/// Presence et messages entre amis SANS serveur a toi : des relais MQTT publics et gratuits servent de boite aux lettres (on les contacte tous
/// en meme temps : il suffit qu'un seul reponde). Chaque message est signe avec ton identite et chiffre de bout en bout pour son destinataire
/// (voir FriendCrypto) : les relais ne voient que des octets. Aucun audio ni fichier ne passe par ici (ils restent en direct entre les PC).
///  - presence : un signal toutes les 30 s, un "au revoir" a la fermeture, "hors ligne" apres environ 75 s sans nouvelle ;
///  - demandes, acceptations, invitations : envoyees par tous les relais ; les invitations sont renvoyees quelques secondes, et gardees
///    une minute si aucun relais n'est joignable. Les doublons sont ignores.
/// </summary>
public sealed class PresenceClient : IDisposable
{
    /// <summary>Relais MQTT publics (WebSocket chiffre). Plusieurs : un relais en panne ne coupe rien.</summary>
    public static readonly string[] Relays =
    {
        "wss://broker.emqx.io:8084/mqtt",
        "wss://broker.hivemq.com:8884/mqtt",
        "wss://test.mosquitto.org:8081",
    };

    private const int PresenceEverySec = 30;
    private const int OfflineAfterSec = 75;
    private static readonly TimeSpan MaxSkew = TimeSpan.FromMinutes(20);

    private sealed class FriendInfo
    {
        public byte[]? Key;
        public bool Online;
        public string Status = "";
        public string Name = "";
        public long LastSeenTick;
    }

    private readonly object _gate = new();
    private readonly List<MqttLiteClient> _relays = new();
    private readonly Dictionary<string, FriendInfo> _friends = new();
    private readonly List<(string Topic, byte[] Env, long Expire)> _outbox = new();
    private readonly HashSet<string> _seen = new();
    private readonly Queue<string> _seenOrder = new();
    private CancellationTokenSource? _cts;
    private volatile bool _ready;
    private bool _listening;

    /// <summary>Vrai des qu'au moins un relais est connecte.</summary>
    public bool IsReady => _ready;

    /// <summary>Appele quand on passe de "aucun relais" a "au moins un" (true) ou l'inverse (false).</summary>
    public event Action<bool>? ReadyChanged;
    /// <summary>Nombre de relais connectes, nombre total.</summary>
    public event Action<int, int>? RelaysChanged;
    /// <summary>id, nom, en ligne, statut ("online" / "listening").</summary>
    public event Action<string, string, bool, string>? Presence;
    /// <summary>Type ("req" / "ok"), identifiant, nom et cle publique (base64) de l'expediteur.</summary>
    public event Action<string, string, string, string>? FriendMessage;
    /// <summary>Expediteur, nom, genre (offer / answer / decline / nudge / react), donnees. Uniquement de la part d'un ami de ma liste.</summary>
    public event Action<string, string, string, string>? Signal;
    /// <summary>Un ami de ma liste vient de me donner sa cle publique (identifiant, cle en base64) : a enregistrer.</summary>
    public event Action<string, string>? KeyLearned;

    /// <summary>Nom affiche a jour (envoye avec la presence).</summary>
    public string Name { get; set; } = "";

    public int ConnectedRelays { get { lock (_gate) return _relays.Count(r => r.IsConnected); } }
    public int TotalRelays { get { lock (_gate) return _relays.Count; } }

    public void Start(string name)
    {
        Stop();
        Name = name;
        var cts = new CancellationTokenSource();
        _cts = cts;
        string topic = FriendCrypto.InboxTopic(ListenIdentity.Instance.Id);
        lock (_gate)
        {
            foreach (string url in Relays)
            {
                var relay = new MqttLiteClient(url, topic);
                relay.ConnectedChanged += _ => OnRelayChanged();
                relay.MessageReceived += (_, payload) => OnRaw(payload);
                _relays.Add(relay);
            }
        }
        foreach (var r in _relays.ToArray()) r.Start();
        _ = Task.Run(() => LoopAsync(cts.Token));
    }

    /// <summary>Previent les amis ("hors ligne"), puis coupe tout.</summary>
    public void Stop()
    {
        var cts = _cts;
        if (cts == null && _relays.Count == 0) return;
        try { SayBye(); } catch { }
        _cts = null;
        try { cts?.Cancel(); } catch { }
        MqttLiteClient[] relays;
        lock (_gate) { relays = _relays.ToArray(); _relays.Clear(); _outbox.Clear(); }
        foreach (var r in relays) { try { r.Dispose(); } catch { } }
        SetReady(false);
    }

    private void SetReady(bool ready)
    {
        if (_ready == ready) return;
        _ready = ready;
        try { ReadyChanged?.Invoke(ready); } catch { }
    }

    private void OnRelayChanged()
    {
        int connected = ConnectedRelays;
        int total = TotalRelays;
        try { RelaysChanged?.Invoke(connected, total); } catch { }
        if (connected > 0)
        {
            bool first = !_ready;
            SetReady(true);
            FlushOutbox();
            if (first) SendPresenceToAll(hello: true);
        }
        else SetReady(false);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        int tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); } catch { break; }
            tick++;
            try
            {
                if (_ready && tick % (PresenceEverySec / 5) == 0) SendPresenceToAll(hello: false);
                Sweep();
                ExpireOutbox();
            }
            catch { }
        }
    }

    // ---- API de haut niveau --------------------------------------------------------------------------------------------

    /// <summary>Declare la liste d'amis (identifiant + cle publique base64 si connue) et le statut ; la presence part tout de suite.</summary>
    public void SendFriends(IEnumerable<(string Id, string Key)> friends, bool listening, string name)
    {
        Name = name;
        _listening = listening;
        lock (_gate)
        {
            var wanted = new HashSet<string>();
            foreach (var (id, key) in friends)
            {
                wanted.Add(id);
                if (!_friends.TryGetValue(id, out var fi)) _friends[id] = fi = new FriendInfo();
                if (fi.Key == null && !string.IsNullOrEmpty(key))
                {
                    try { fi.Key = Convert.FromBase64String(key); } catch { }
                }
            }
            foreach (string gone in _friends.Keys.Where(k => !wanted.Contains(k)).ToList()) _friends.Remove(gone);
        }
        if (_ready) SendPresenceToAll(hello: false);
    }

    /// <summary>Demande d'ami ("req") ou acceptation ("ok").</summary>
    public void SendFriendMessage(string kind, string to)
    {
        bool repeat = kind == "ok";
        Send(to, new FriendMsg { K = kind, N = Name }, queueIfOffline: true, repeat);
    }

    /// <summary>Signalisation / signe, uniquement entre amis (le destinataire verifie que je suis dans sa liste).</summary>
    public void SendSignal(string to, string kind, string data = "")
    {
        bool repeat = kind is "offer" or "answer";
        Send(to, new FriendMsg { K = "sig", S = kind, N = Name, D = data }, queueIfOffline: true, repeat);
    }

    /// <summary>"Au revoir" a tous les amis (fermeture de l'application) : attend un instant que les messages partent.</summary>
    public void SayBye()
    {
        if (!_ready) return;
        string[] ids;
        lock (_gate) ids = _friends.Keys.ToArray();
        var tasks = new List<Task>();
        foreach (string id in ids)
        {
            var env = BuildEnvelope(id, new FriendMsg { K = "bye", N = Name });
            if (env == null) continue;
            tasks.Add(Task.Run(() => PublishAll(FriendCrypto.InboxTopic(id), env)));
        }
        if (tasks.Count > 0) { try { Task.WaitAll(tasks.ToArray(), 800); } catch { } }
    }

    private void SendPresenceToAll(bool hello)
    {
        string[] ids;
        lock (_gate) ids = _friends.Keys.ToArray();
        foreach (string id in ids) SendPresence(id, reply: false, hello);
    }

    private void SendPresence(string id, bool reply, bool hello)
    {
        bool hasKey;
        lock (_gate) hasKey = _friends.TryGetValue(id, out var fi) && fi.Key != null;
        // Sans la cle de l'ami, la presence part en clair (signee) : pseudo seulement, statut generique. Elle sert a echanger les cles.
        string status = hasKey && _listening ? "listening" : "online";
        Send(id, new FriendMsg { K = "pres", S = status, N = Name, R = reply, H = hello }, queueIfOffline: false, repeat: false);
    }

    // ---- Envoi -----------------------------------------------------------------------------------------------------------

    private byte[]? BuildEnvelope(string toId, FriendMsg msg)
    {
        try
        {
            msg.T = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            msg.I = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            byte[]? key;
            lock (_gate) key = _friends.TryGetValue(toId, out var fi) ? fi.Key : null;
            bool clearAllowed = msg.K is "req" or "ok" or "pres" or "bye";
            if (key == null && !clearAllowed) return null;   // signalisation : jamais en clair
            return FriendCrypto.Seal(toId, key, JsonSerializer.Serialize(msg));
        }
        catch { return null; }
    }

    private void Send(string toId, FriendMsg msg, bool queueIfOffline, bool repeat)
    {
        var env = BuildEnvelope(toId, msg);
        if (env == null) return;
        string topic = FriendCrypto.InboxTopic(toId);
        _ = Task.Run(async () =>
        {
            bool sent = await PublishAll(topic, env).ConfigureAwait(false);
            if (!sent && queueIfOffline)
            {
                lock (_gate) _outbox.Add((topic, env, Environment.TickCount64 + 60_000));
                return;
            }
            if (!repeat) return;
            // Memes octets (meme identifiant de message) : le destinataire ignore les doublons.
            foreach (int delayMs in new[] { 2000, 3000 })
            {
                try { await Task.Delay(delayMs, _cts?.Token ?? CancellationToken.None).ConfigureAwait(false); } catch { return; }
                await PublishAll(topic, env).ConfigureAwait(false);
            }
        });
    }

    private async Task<bool> PublishAll(string topic, byte[] env)
    {
        MqttLiteClient[] relays;
        lock (_gate) relays = _relays.Where(r => r.IsConnected).ToArray();
        if (relays.Length == 0) return false;
        bool any = false;
        var results = await Task.WhenAll(relays.Select(r => r.PublishAsync(topic, env))).ConfigureAwait(false);
        foreach (bool ok in results) any |= ok;
        return any;
    }

    private void FlushOutbox()
    {
        List<(string Topic, byte[] Env, long Expire)> todo;
        lock (_gate) { todo = _outbox.ToList(); _outbox.Clear(); }
        long now = Environment.TickCount64;
        foreach (var item in todo)
        {
            if (item.Expire < now) continue;
            var (topic, env, _) = item;
            _ = Task.Run(() => PublishAll(topic, env));
        }
    }

    private void ExpireOutbox()
    {
        long now = Environment.TickCount64;
        lock (_gate) _outbox.RemoveAll(o => o.Expire < now);
    }

    // ---- Reception -------------------------------------------------------------------------------------------------------

    /// <summary>Passe les amis dont on n'a plus de nouvelles depuis OfflineAfterSec en "hors ligne".</summary>
    private void Sweep()
    {
        var gone = new List<(string Id, string Name)>();
        long now = Environment.TickCount64;
        lock (_gate)
        {
            foreach (var kv in _friends)
            {
                var fi = kv.Value;
                if (fi.Online && now - fi.LastSeenTick > OfflineAfterSec * 1000L)
                {
                    fi.Online = false;
                    fi.Status = "";
                    gone.Add((kv.Key, fi.Name));
                }
            }
        }
        foreach (var (id, name) in gone) { try { Presence?.Invoke(id, name, false, ""); } catch { } }
    }

    private bool FirstTimeSeen(string id)
    {
        lock (_gate)
        {
            if (!_seen.Add(id)) return false;
            _seenOrder.Enqueue(id);
            while (_seenOrder.Count > 2048) _seen.Remove(_seenOrder.Dequeue());
            return true;
        }
    }

    private void OnRaw(byte[] data)
    {
        try
        {
            if (!FriendCrypto.TryOpen(ListenIdentity.Instance.Id, data, out string from, out byte[] fromKey, out FriendMsg msg, out bool encrypted)) return;

            // Doublon (meme message recu par plusieurs relais, ou renvoye) ou message trop vieux / rejoue.
            if (string.IsNullOrEmpty(msg.I) || !FirstTimeSeen(from + ":" + msg.I)) return;
            long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - msg.T;
            if (Math.Abs(age) > MaxSkew.TotalMilliseconds) return;

            // En clair : seulement ce qui sert a echanger les cles. Tout le reste doit etre chiffre.
            if (!encrypted && msg.K is not ("req" or "ok" or "pres" or "bye")) return;

            string name = string.IsNullOrWhiteSpace(msg.N) ? "?" : (msg.N.Length > 40 ? msg.N.Substring(0, 40) : msg.N);
            string keyB64 = Convert.ToBase64String(fromKey);

            FriendInfo? fi;
            lock (_gate) _friends.TryGetValue(from, out fi);

            // Un ami de ma liste m'ecrit : j'apprends (ou je confirme) sa cle.
            if (fi != null && fi.Key == null)
            {
                lock (_gate) fi.Key = fromKey;
                try { KeyLearned?.Invoke(from, keyB64); } catch { }
            }

            switch (msg.K)
            {
                case "req":
                case "ok":
                    FriendMessage?.Invoke(msg.K, from, name, keyB64);
                    break;

                case "pres":
                {
                    if (fi == null) return;   // inconnu : ignore (une demande d'ami passe par "req")
                    string status = msg.S == "listening" ? "listening" : "online";
                    bool wasOnline, changed;
                    lock (_gate)
                    {
                        wasOnline = fi.Online;
                        changed = !fi.Online || fi.Status != status || (name != "?" && fi.Name != name);
                        fi.Online = true;
                        fi.Status = status;
                        if (name != "?") fi.Name = name;
                        fi.LastSeenTick = Environment.TickCount64;
                    }
                    if (changed) Presence?.Invoke(from, name, true, status);
                    // Il vient d'arriver (ou me le demande) : je reponds tout de suite pour qu'il me voie en ligne sans attendre 30 s.
                    if (!msg.R && (!wasOnline || msg.H)) SendPresence(from, reply: true, hello: false);
                    break;
                }

                case "bye":
                {
                    if (fi == null) return;
                    bool wasOnline;
                    lock (_gate) { wasOnline = fi.Online; fi.Online = false; fi.Status = ""; }
                    if (wasOnline) Presence?.Invoke(from, fi.Name, false, "");
                    break;
                }

                case "sig":
                    if (fi == null) return;   // signalisation : uniquement de la part d'un ami de ma liste
                    lock (_gate) fi.LastSeenTick = Environment.TickCount64;
                    Signal?.Invoke(from, name, msg.S, msg.D);
                    break;
            }
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
    }
}
