using System;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Resona.Services;

namespace Resona.Social;

/// <summary>
/// Client WebSocket du serveur de presence (Cloudflare Worker, voir server/presence). Il s'authentifie en signant le defi du
/// serveur avec l'identite locale, puis relaie presence, demandes d'ami et signalisation. Reconnexion automatique avec delai croissant.
/// Aucun audio ni fichier ne passe par ici.
/// </summary>
public sealed class PresenceClient : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private ClientWebSocket? _ws;
    private volatile bool _ready;

    /// <summary>Vrai une fois authentifie aupres du serveur.</summary>
    public bool IsReady => _ready;

    /// <summary>Appele a chaque (re)connexion reussie (true) ou perte de connexion (false).</summary>
    public event Action<bool>? ReadyChanged;
    /// <summary>id, nom, mutuel (ami en ligne), statut ("online" / "listening").</summary>
    public event Action<string, string, bool, string>? Presence;
    /// <summary>Type ("req" / "ok"), identifiant et nom de l'expediteur.</summary>
    public event Action<string, string, string>? FriendMessage;
    /// <summary>Expediteur, nom, genre (offer / answer / decline / nudge / react), donnees.</summary>
    public event Action<string, string, string, string>? Signal;
    /// <summary>Erreur ou information lisible a afficher.</summary>
    public event Action<string>? Info;
    /// <summary>Une autre instance utilisant la meme identite a pris la place de celle-ci.</summary>
    public event Action? Replaced;

    public void Start(string url, string name)
    {
        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = Task.Run(() => RunAsync(url, name, cts.Token));
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch { }
        try { _ws?.Abort(); } catch { }
        SetReady(false);
    }

    private void SetReady(bool ready)
    {
        if (_ready == ready) return;
        _ready = ready;
        try { ReadyChanged?.Invoke(ready); } catch { }
    }

    /// <summary>Nom affiche a jour (envoye avec la liste d'amis).</summary>
    public string Name { get; set; } = "";

    private async Task RunAsync(string url, string name, CancellationToken ct)
    {
        Name = name;
        int attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            bool replaced = false;
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.Zero;   // on gere nous-memes le "ping" texte (reponse automatique du serveur)
                _ws = ws;
                await ws.ConnectAsync(new Uri(url), ct);
                await HandshakeAndReceiveAsync(ws, ct);
                attempt = 0;
                replaced = ws.CloseStatusDescription == "replaced";
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                try { Info?.Invoke(ex.Message); } catch { }
            }
            finally
            {
                _ws = null;
                SetReady(false);
            }

            if (replaced)
            {
                try { Replaced?.Invoke(); } catch { }
                break;     // inutile de se battre avec l'autre instance
            }

            attempt++;
            int delaySec = Math.Min(30, 2 << Math.Min(attempt, 4));
            try { await Task.Delay(TimeSpan.FromSeconds(delaySec), ct); } catch { break; }
        }
    }

    private async Task HandshakeAndReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        using var keepAlive = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? pinger = null;
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                string? text = await ReceiveTextAsync(ws, ct);
                if (text == null) return;
                if (text.Length == 0 || text[0] != '{') continue;      // "pong" du keepalive

                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                string t = Str(root, "t");
                switch (t)
                {
                    case "challenge":
                        await SendRawAsync(ws, JsonSerializer.Serialize(new
                        {
                            t = "auth",
                            pub = ListenIdentity.Instance.PublicKeyBase64,
                            sig = ListenIdentity.Instance.SignChallenge(Str(root, "nonce")),
                            name = Name
                        }), ct);
                        break;

                    case "ready":
                        SetReady(true);
                        pinger = Task.Run(() => PingLoopAsync(ws, keepAlive.Token));
                        break;

                    case "error":
                        try { Info?.Invoke("Serveur : " + Str(root, "reason")); } catch { }
                        return;

                    case "presence":
                        Presence?.Invoke(Str(root, "id"), Str(root, "name"),
                            root.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True, Str(root, "status"));
                        break;

                    case "req":
                    case "ok":
                        FriendMessage?.Invoke(t, Str(root, "from"), Str(root, "name"));
                        break;

                    case "signal":
                        Signal?.Invoke(Str(root, "from"), Str(root, "name"), Str(root, "kind"), Str(root, "data"));
                        break;
                }
            }
        }
        finally
        {
            try { keepAlive.Cancel(); } catch { }
            if (pinger != null) { try { await pinger; } catch { } }
        }
    }

    private async Task PingLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(25), ct); } catch { return; }
            try { await SendRawAsync(ws, "ping", ct); } catch { return; }
        }
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static async Task<string?> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new System.IO.MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None); } catch { }
                return null;
            }
            ms.Write(buffer, 0, res.Count);
            if (ms.Length > 256 * 1024) return null;
            if (res.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private async Task SendRawAsync(ClientWebSocket ws, string text, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            if (ws.State != WebSocketState.Open) return;
            byte[] data = Encoding.UTF8.GetBytes(text);
            await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, ct);
        }
        finally { _sendLock.Release(); }
    }

    private void Send(object message)
    {
        var ws = _ws;
        var cts = _cts;
        if (ws == null || cts == null || !_ready) return;
        string json = JsonSerializer.Serialize(message);
        _ = Task.Run(async () =>
        {
            try { await SendRawAsync(ws, json, cts.Token); } catch { }
        });
    }

    // ---- API de haut niveau --------------------------------------------------------------------------------------------

    /// <summary>Declare la liste d'amis (ids) et le statut ; le serveur en deduit la presence mutuelle.</summary>
    public void SendFriends(System.Collections.Generic.IEnumerable<string> ids, bool listening, string name)
    {
        Name = name;
        Send(new { t = "friends", ids = ids, status = listening ? "listening" : "online", name });
    }

    /// <summary>Demande d'ami ("req") ou acceptation ("ok").</summary>
    public void SendFriendMessage(string kind, string to) => Send(new { t = kind, to });

    /// <summary>Signalisation / signe, uniquement entre amis mutuels (verifie par le serveur).</summary>
    public void SendSignal(string to, string kind, string data = "") => Send(new { t = "signal", to, kind, data });

    public void Dispose()
    {
        Stop();
        _sendLock.Dispose();
    }
}
