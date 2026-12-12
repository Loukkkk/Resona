using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Resona.Social;

/// <summary>
/// Client MQTT 3.1.1 minimal sur WebSocket (QoS 0, un seul abonnement). Il sert uniquement de "boite aux lettres" publique :
/// un relais MQTT gratuit transporte de petits messages deja signes et chiffres de bout en bout (voir FriendCrypto), il ne les lit pas.
/// Reconnexion automatique avec delai croissant. Aucune dependance externe.
/// </summary>
internal sealed class MqttLiteClient : IDisposable
{
    private const int MaxPacketBytes = 2 * 1024 * 1024;

    private readonly string _url;
    private readonly string _topic;
    private readonly string _clientId = "rsn-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private CancellationTokenSource? _cts;
    private ClientWebSocket? _ws;
    private volatile bool _connected;

    public MqttLiteClient(string url, string subscribeTopic)
    {
        _url = url;
        _topic = subscribeTopic;
    }

    public string Url => _url;

    /// <summary>Vrai quand la connexion est etablie ET l'abonnement confirme.</summary>
    public bool IsConnected => _connected;

    public event Action<bool>? ConnectedChanged;
    public event Action<string, byte[]>? MessageReceived;

    public void Start()
    {
        if (_cts != null) return;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = Task.Run(() => RunAsync(cts.Token));
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        try { cts?.Cancel(); } catch { }
        try { _ws?.Abort(); } catch { }
        SetConnected(false);
    }

    public void Dispose()
    {
        Stop();
    }

    private void SetConnected(bool value)
    {
        if (_connected == value) return;
        _connected = value;
        try { ConnectedChanged?.Invoke(value); } catch { }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        int attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.AddSubProtocol("mqtt");
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(12));
                    await ws.ConnectAsync(new Uri(_url), connectCts.Token).ConfigureAwait(false);
                }
                _ws = ws;
                await SessionAsync(ws, ct, () => attempt = 0).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch { }
            finally
            {
                _ws = null;
                SetConnected(false);
            }

            attempt++;
            int delaySec = Math.Min(60, 3 << Math.Min(attempt, 4));   // 6, 12, 24, 48, 60...
            try { await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false); } catch { break; }
        }
    }

    private async Task SessionAsync(ClientWebSocket ws, CancellationToken ct, Action onReady)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = linked.Token;

        await SendAsync(ws, BuildConnect(), token).ConfigureAwait(false);

        Task pinger = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(25), token).ConfigureAwait(false); } catch { return; }
                if (!_connected) continue;
                try { await SendAsync(ws, new byte[] { 0xC0, 0x00 }, token).ConfigureAwait(false); } catch { return; }
            }
        });

        try
        {
            var buf = new byte[16384];
            var acc = new List<byte>();
            while (ws.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), token).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close) return;
                for (int i = 0; i < res.Count; i++) acc.Add(buf[i]);
                if (acc.Count > MaxPacketBytes) return;
                while (TryTakePacket(acc, out int header, out byte[] body))
                {
                    int type = header >> 4;
                    switch (type)
                    {
                        case 2:   // CONNACK : [flags][code]
                            if (body.Length < 2 || body[1] != 0) return;
                            await SendAsync(ws, BuildSubscribe(), token).ConfigureAwait(false);
                            break;
                        case 9:   // SUBACK : [id hi][id lo][code]
                            if (body.Length < 3 || body[2] == 0x80) return;
                            onReady();
                            SetConnected(true);
                            break;
                        case 3:   // PUBLISH
                            await HandlePublishAsync(ws, header, body, token).ConfigureAwait(false);
                            break;
                        // 13 = PINGRESP : rien a faire
                    }
                }
            }
        }
        finally
        {
            try { linked.Cancel(); } catch { }
            try { await pinger.ConfigureAwait(false); } catch { }
        }
    }

    private async Task HandlePublishAsync(ClientWebSocket ws, int header, byte[] body, CancellationToken ct)
    {
        if (body.Length < 2) return;
        int qos = (header >> 1) & 3;
        int tl = (body[0] << 8) | body[1];
        int idx = 2 + tl;
        if (idx > body.Length) return;
        string topic = Encoding.UTF8.GetString(body, 2, tl);
        int packetId = 0;
        if (qos > 0)
        {
            if (idx + 2 > body.Length) return;
            packetId = (body[idx] << 8) | body[idx + 1];
            idx += 2;
        }
        var payload = new byte[body.Length - idx];
        Buffer.BlockCopy(body, idx, payload, 0, payload.Length);
        if (qos == 1) { try { await SendAsync(ws, new byte[] { 0x40, 0x02, (byte)(packetId >> 8), (byte)packetId }, ct).ConfigureAwait(false); } catch { } }
        try { MessageReceived?.Invoke(topic, payload); } catch { }
    }

    /// <summary>Publie un message (QoS 0). Renvoie faux si la connexion n'est pas prete ou si l'envoi echoue.</summary>
    public async Task<bool> PublishAsync(string topic, byte[] payload)
    {
        var ws = _ws;
        var cts = _cts;
        if (ws == null || cts == null || !_connected || ws.State != WebSocketState.Open) return false;
        try
        {
            var body = new List<byte>(payload.Length + topic.Length + 4);
            WriteString(body, topic);
            body.AddRange(payload);
            await SendAsync(ws, Packet(0x30, body.ToArray()), cts.Token).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }

    // ---- Paquets MQTT 3.1.1 ------------------------------------------------------------------------------------------

    private byte[] BuildConnect()
    {
        var b = new List<byte>();
        WriteString(b, "MQTT");
        b.Add(4);                 // niveau de protocole 3.1.1
        b.Add(0x02);              // clean session
        b.Add(0x00); b.Add(60);   // keep alive : 60 s
        WriteString(b, _clientId);
        return Packet(0x10, b.ToArray());
    }

    private byte[] BuildSubscribe()
    {
        var b = new List<byte> { 0x00, 0x01 };   // identifiant de paquet
        WriteString(b, _topic);
        b.Add(0x00);                              // QoS 0
        return Packet(0x82, b.ToArray());
    }

    private static byte[] Packet(int header, byte[] body)
    {
        var o = new List<byte>(body.Length + 5) { (byte)header };
        int len = body.Length;
        do
        {
            int d = len % 128;
            len /= 128;
            if (len > 0) d |= 0x80;
            o.Add((byte)d);
        } while (len > 0);
        o.AddRange(body);
        return o.ToArray();
    }

    private static void WriteString(List<byte> o, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        o.Add((byte)(b.Length >> 8));
        o.Add((byte)b.Length);
        o.AddRange(b);
    }

    /// <summary>Extrait un paquet complet du tampon (les paquets peuvent etre coupes ou groupes par le WebSocket). Faux s'il en manque.</summary>
    private static bool TryTakePacket(List<byte> acc, out int header, out byte[] body)
    {
        header = 0;
        body = Array.Empty<byte>();
        if (acc.Count < 2) return false;
        int mult = 1, len = 0, i = 1;
        while (true)
        {
            if (i >= acc.Count) return false;
            byte b = acc[i++];
            len += (b & 0x7F) * mult;
            if ((b & 0x80) == 0) break;
            mult *= 128;
            if (mult > 128 * 128 * 128) throw new InvalidDataException("MQTT : longueur invalide");
        }
        if (acc.Count < i + len) return false;
        header = acc[0];
        body = acc.GetRange(i, len).ToArray();
        acc.RemoveRange(0, i + len);
        return true;
    }

    private async Task SendAsync(ClientWebSocket ws, byte[] data, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open) throw new InvalidOperationException("WebSocket ferme");
            await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
        }
        finally { _sendLock.Release(); }
    }
}
