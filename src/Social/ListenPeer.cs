using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using SIPSorcery.Net;

namespace Resona.Social;

/// <summary>Une entree de la file partagee. Le proprietaire est celui qui streame le fichier (il ne quitte jamais son PC).</summary>
public sealed class QueueItem
{
    [JsonPropertyName("uid")] public string Uid { get; set; } = Guid.NewGuid().ToString("N");
    [JsonPropertyName("own")] public string OwnerId { get; set; } = "";
    [JsonPropertyName("ti")] public string Title { get; set; } = "";
    [JsonPropertyName("ar")] public string Artist { get; set; } = "";
    [JsonPropertyName("al")] public string Album { get; set; } = "";
    [JsonPropertyName("du")] public int DurMs { get; set; }
}

/// <summary>Un participant d'une session (moi compris) : identifiant public + pseudo. Annonce par l'hote dans le message "roster" (sessions a plus de 2).</summary>
public sealed class SessionMember
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "?";
    /// <summary>Latence (ms) entre ce participant et l'hote, mesuree par l'hote et rediffusee avec le roster. -1 = inconnue (ou hote lui-meme).</summary>
    [JsonPropertyName("rtt")] public int Rtt { get; set; } = -1;
}

/// <summary>Ce que ListenService attend d'une liaison : soit une seule (invite : vers l'hote), soit l'ensemble de celles de l'hote (GroupHub).</summary>
public interface ISessionPeer : IDisposable
{
    bool IsConnected { get; }
    bool IsFileReady { get; }
    ulong BufferedAmount { get; }
    ulong FileBufferedAmount { get; }
    void SendControl(CtlMsg msg);
    void SendAudio(byte[] packet);
    void SendFile(byte[] chunk);
}

/// <summary>Message de controle (canal "ctl", JSON). Champs generiques pour garder le protocole compact.</summary>
public sealed class CtlMsg
{
    [JsonPropertyName("t")] public string T { get; set; } = "";
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("a")] public double? A { get; set; }
    [JsonPropertyName("b")] public double? B { get; set; }
    [JsonPropertyName("sid")] public int? Sid { get; set; }
    /// <summary>Mix cale sur les temps : nombre de temps / duree d'un temps (ms) du mix annonce par un "play".</summary>
    [JsonPropertyName("k")] public int? K { get; set; }
    [JsonPropertyName("bm")] public double? Bm { get; set; }
    [JsonPropertyName("act")] public string? Act { get; set; }
    [JsonPropertyName("item")] public QueueItem? Item { get; set; }
    [JsonPropertyName("q")] public List<QueueItem>? Queue { get; set; }
    /// <summary>Version du protocole (annoncee dans "hello"). Absente = ancienne version (session a 2 personnes seulement).</summary>
    [JsonPropertyName("v")] public int? V { get; set; }
    /// <summary>Session a plusieurs : expediteur d'origine (ajoute par l'hote quand il relaie) et destinataire voulu (null = tout le monde).</summary>
    [JsonPropertyName("f")] public string? From { get; set; }
    [JsonPropertyName("to")] public string? To { get; set; }
    /// <summary>Liste des participants (message "roster").</summary>
    [JsonPropertyName("m")] public List<SessionMember>? Members { get; set; }
}

/// <summary>
/// Liaison pair-a-pair WebRTC (SIPSorcery, 100 % C#). Deux data channels : "ctl" (JSON) et "aud" (paquets Opus).
/// La signalisation est pour l'instant un echange de codes d'invitation (offre / reponse compressees) :
/// la meme interface servira plus tard avec un serveur de presence.
/// </summary>
public sealed class ListenPeer : ISessionPeer
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private RTCPeerConnection? _pc;
    private RTCDataChannel? _ctl;
    private RTCDataChannel? _aud;
    private RTCDataChannel? _fil;   // transfert de fichier (telechargement d'un son de l'ami), binaire
    private bool _disposed;
    private bool _openRaised;

    static ListenPeer()
    {
        // SIPSorcery abandonne l'ICE au bout de 16 s (et passe en "disconnected" apres 8 s) : trop court quand deux personnes
        // s'echangent des codes a la main, ou quand l'ami met du temps a cliquer "Rejoindre". On laisse 15 minutes pour se connecter
        // (le code d'invitation reste valable tout ce temps ; il est abandonne si on relance une invitation).
        RtpIceChannel.FAILED_TIMEOUT_PERIOD = 900;
        RtpIceChannel.DISCONNECTED_TIMEOUT_PERIOD = 20;
    }

    private readonly object _openGate = new();
    private bool _openFallbackArmed;
    private const int OpenWaitForChannelsMs = 1500;

    private void RaiseOpen()
    {
        lock (_openGate) { if (_openRaised || _disposed) return; _openRaised = true; }
        ConnectionChanged?.Invoke(true);
    }

    /// <summary>
    /// La session demarre quand le canal de controle est ouvert ET que les canaux audio et fichiers sont branches. Cote invite, SIPSorcery livre "ctl" deja ouvert
    /// avant que "aud" / "fil" soient arrives : demarrer tout de suite (avec une reponse instantanee par le serveur de presence) pouvait lancer la session
    /// (hello, synchro d'horloge, 1er son...) alors que l'audio / les fichiers n'avaient pas de canal. Ancienne version de l'ami (pas de "fil") : on n'attend que 1,5 s.
    /// </summary>
    private void TryRaiseOpen()
    {
        var ctl = _ctl;
        if (ctl == null || ctl.readyState != RTCDataChannelState.open) return;
        if (_aud != null && _fil != null) { RaiseOpen(); return; }
        bool arm;
        lock (_openGate) { arm = !_openFallbackArmed && !_openRaised; _openFallbackArmed = true; }
        if (!arm) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(OpenWaitForChannelsMs);
            var c = _ctl;
            if (c != null && c.readyState == RTCDataChannelState.open) RaiseOpen();
        });
    }

    public event Action<CtlMsg>? Control;
    public event Action<byte[]>? Audio;
    public event Action<byte[]>? FileData;
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected => _ctl?.readyState == RTCDataChannelState.open;
    /// <summary>Le canal de transfert de fichiers est ouvert (absent si l'ami a une ancienne version de Resona).</summary>
    public bool IsFileReady => _fil?.readyState == RTCDataChannelState.open;
    public ulong FileBufferedAmount { get { try { return _fil?.bufferedAmount ?? 0; } catch { return 0; } } }
    public ulong BufferedAmount { get { try { return _aud?.bufferedAmount ?? 0; } catch { return 0; } } }

    private static RTCConfiguration Config() => new()
    {
        iceServers = new List<RTCIceServer>
        {
            new RTCIceServer { urls = "stun:stun.l.google.com:19302" },
            new RTCIceServer { urls = "stun:stun.cloudflare.com:3478" },
        }
    };

    private void Setup()
    {
        _pc = new RTCPeerConnection(Config());
        _pc.onconnectionstatechange += state =>
        {
            // "disconnected" est passager (WebRTC peut revenir a "connected") : on ne coupe pas, le silence prolonge est gere par PeerTimeoutMs.
            if (state == RTCPeerConnectionState.failed || state == RTCPeerConnectionState.closed)
                ConnectionChanged?.Invoke(false);
        };
    }

    private void Hook(RTCDataChannel dc)
    {
        if (dc.label == "ctl")
        {
            _ctl = dc;
            dc.onopen += () => TryRaiseOpen();
            dc.onclose += () => ConnectionChanged?.Invoke(false);
            dc.onmessage += (c, type, data) =>
            {
                if (type != DataChannelPayloadProtocols.WebRTC_String) return;
                try
                {
                    var msg = JsonSerializer.Deserialize<CtlMsg>(Encoding.UTF8.GetString(data), Json);
                    if (msg != null) Control?.Invoke(msg);
                }
                catch { }
            };
            // Cote invite, SIPSorcery livre le canal DEJA ouvert a ondatachannel : onopen ne se declenche donc jamais.
            // Sans cette ligne, l'invite ne demarrait ni la session, ni la synchro d'horloge, ni le lecteur.
            TryRaiseOpen();
        }
        else if (dc.label == "fil")
        {
            _fil = dc;
            dc.onmessage += (c, type, data) =>
            {
                if (type == DataChannelPayloadProtocols.WebRTC_Binary) FileData?.Invoke(data);
            };
        }
        else if (dc.label == "aud")
        {
            _aud = dc;
            dc.onmessage += (c, type, data) =>
            {
                if (type == DataChannelPayloadProtocols.WebRTC_Binary) Audio?.Invoke(data);
            };
        }
        TryRaiseOpen();   // un canal de plus est branche : la session peut demarrer si "ctl" est deja ouvert et que tout est la
    }

    // ---- Signalisation par codes ------------------------------------------------------------------------------------

    /// <summary>Cote invitant : cree l'offre (tous les candidats ICE inclus) et la renvoie sous forme de code a copier.</summary>
    public async Task<string> CreateInviteAsync()
    {
        Setup();
        var ctl = await _pc!.createDataChannel("ctl", null);
        var aud = await _pc.createDataChannel("aud", null);
        var fil = await _pc.createDataChannel("fil", null);
        Hook(ctl);
        Hook(aud);
        Hook(fil);
        var offer = await Task.Run(() => _pc.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true }));
        await _pc.setLocalDescription(offer);
        return Encode(offer);
    }

    /// <summary>Cote invite : lit le code de l'invitant et renvoie le code de reponse.</summary>
    public async Task<string> AcceptInviteAsync(string code)
    {
        var offer = Decode(code);
        Setup();
        _pc!.ondatachannel += dc => Hook(dc);
        var res = _pc.setRemoteDescription(offer);
        if (res != SetDescriptionResultEnum.OK) throw new InvalidOperationException("Code d'invitation refuse : " + res);
        // RTCAnswerOptions n'a pas d'option "attendre les candidats ICE" (seule l'offre en a une) : un premier createAnswer lance la
        // collecte, on attend qu'elle se termine, puis on construit la reponse definitive (avec tous les candidats).
        await Task.Run(() => _pc.createAnswer(new RTCAnswerOptions()));
        await WaitIceGatheringAsync(TimeSpan.FromSeconds(8));
        var answer = await Task.Run(() => _pc.createAnswer(new RTCAnswerOptions()));
        await _pc.setLocalDescription(answer);
        return Encode(answer);
    }

    private async Task WaitIceGatheringAsync(TimeSpan timeout)
    {
        var pc = _pc;
        if (pc == null) return;
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until && pc.iceGatheringState != RTCIceGatheringState.complete)
            await Task.Delay(50);
    }

    /// <summary>Cote invitant : applique le code de reponse. La connexion s'etablit ensuite toute seule.</summary>
    public void CompleteInvite(string code)
    {
        if (_pc == null) throw new InvalidOperationException("Aucune invitation en cours.");
        var answer = Decode(code);
        var res = _pc.setRemoteDescription(answer);
        if (res != SetDescriptionResultEnum.OK) throw new InvalidOperationException("Code de reponse refuse : " + res);
    }

    /// <summary>Allege le SDP : ne garde que les candidats reseau utiles (UDP IPv4, pas de lien-local / loopback, doublons retires, 3 "host" + 2 "srflx" au plus).</summary>
    private static string Slim(string sdp)
    {
        var lines = sdp.Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
        var others = new List<string>();
        var all = new List<(string Line, long Prio, string Type, string Key, bool Good)>();
        int insertAt = -1;
        foreach (string l in lines)
        {
            if (!l.StartsWith("a=candidate:", StringComparison.Ordinal)) { others.Add(l); continue; }
            if (insertAt < 0) insertAt = others.Count;
            // a=candidate:<foundation> <component> <transport> <priority> <ip> <port> typ <type> ...
            var p = l.Substring(12).Split(' ');
            if (p.Length < 8 || !long.TryParse(p[3], out long prio)) continue;
            string ip = p[4];
            string type = p[7];
            bool good = p[2].Equals("udp", StringComparison.OrdinalIgnoreCase)
                        && !ip.Contains(':') && !ip.StartsWith("169.254.", StringComparison.Ordinal) && !ip.StartsWith("127.", StringComparison.Ordinal)
                        && (type == "host" || type == "srflx");
            all.Add((l, prio, type, ip + ":" + p[5], good));
        }
        var pool = all.Where(c => c.Good).GroupBy(c => c.Key).Select(g => g.First()).ToList();
        if (pool.Count == 0) pool = all;   // reseau IPv6 seul / cas inhabituel : on ne filtre pas
        var keep = pool.Where(c => c.Type == "host").OrderByDescending(c => c.Prio).Take(3)
            .Concat(pool.Where(c => c.Type != "host").OrderByDescending(c => c.Prio).Take(2))
            .Select(c => c.Line).ToList();
        if (insertAt >= 0) others.InsertRange(insertAt, keep);
        return string.Join("\r\n", others) + "\r\n";
    }

    private static string B64UrlEncode(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static byte[] B64UrlDecode(string s)
    {
        string b64 = s.Replace('-', '+').Replace('_', '/');
        b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
        return Convert.FromBase64String(b64);
    }

    /// <summary>Code d'invitation : 1 lettre (o = offre, a = reponse) + SDP allege, compresse en Brotli, en base64 URL.</summary>
    private static string Encode(RTCSessionDescriptionInit init)
    {
        string slim = Slim(init.sdp ?? "");
        // Format compact (RSN2, ~110 caracteres) quand le SDP est exactement celui qu'on sait reconstruire ; sinon ancien format (RSN1, ~600 caracteres).
        try { string? compact = TryEncodeCompact(init.type == RTCSdpType.offer, slim); if (compact != null) return compact; }
        catch (Exception ex) { LogCompact("exception : " + ex.Message); }
        return EncodeFull(init.type, slim);
    }

    private static string EncodeFull(RTCSdpType type, string slim)
    {
        string text = (type == RTCSdpType.offer ? "o" : "a") + slim;
        byte[] raw = Encoding.UTF8.GetBytes(text);
        using var ms = new MemoryStream();
        using (var z = new BrotliStream(ms, CompressionLevel.SmallestSize, true)) z.Write(raw, 0, raw.Length);
        return "RSN1-" + B64UrlEncode(ms.ToArray());
    }

    // ---- Code compact (RSN2) ----------------------------------------------------------------------------------------
    // Un SDP de canal de donnees ne varie que par : identifiants ICE (ufrag 4 lettres, pwd 24 lettres A-Z), empreinte DTLS (32 octets),
    // role (setup), candidats reseau (IPv4 + port) et marqueur de fin de candidats. Tout le reste est identique a chaque fois :
    // on ne transmet donc que ces valeurs, en binaire (~80 octets), et le SDP est reconstruit de l'autre cote.
    // Garde-fou : le code compact n'est utilise que si le SDP reconstruit est equivalent a l'original (sinon : ancien format).

    private const string CompactPrefix = "RSN2-";
    private const string CompactMaxMessageSize = "262144";

    private static readonly string[] CompactFixedLines =
    {
        "v=0", "s=sipsorcery", "t=0 0", "a=group:BUNDLE 0",
        "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "c=IN IP4 0.0.0.0",
        "a=ice-options:ice2,trickle", "a=mid:0", "a=sctp-port:5000",
    };

    private static readonly string[] CompactSetupNames = { "actpass", "active", "passive" };

    private sealed record CompactCandidate(bool Srflx, byte[] Ip, ushort Port);

    private static void LogCompact(string why)
    {
        try { Resona.Services.LogService.Write("Listen", "Code compact non utilisable (" + why + ") : ancien format utilise."); } catch { }
    }

    private static byte[] PackLetters(string s, int size)
    {
        var n = System.Numerics.BigInteger.Zero;
        foreach (char c in s) n = n * 26 + (c - 'A');
        byte[] b = n.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (b.Length > size) throw new InvalidOperationException("valeur trop grande");
        var padded = new byte[size];
        Buffer.BlockCopy(b, 0, padded, size - b.Length, b.Length);
        return padded;
    }

    private static string UnpackLetters(byte[] data, int offset, int size, int chars)
    {
        var n = new System.Numerics.BigInteger(new ReadOnlySpan<byte>(data, offset, size), isUnsigned: true, isBigEndian: true);
        var r = new char[chars];
        for (int i = chars - 1; i >= 0; i--)
        {
            n = System.Numerics.BigInteger.DivRem(n, 26, out var rem);
            r[i] = (char)('A' + (int)rem);
        }
        return new string(r);
    }

    private static string? TryEncodeCompact(bool isOffer, string sdp)
    {
        var lines = sdp.Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
        string? ufrag = null, pwd = null;
        byte[]? fp = null;
        int setup = -1;
        bool eoc = false, origin = false, maxMsg = false;
        var cands = new List<CompactCandidate>();
        var seen = new HashSet<string>();

        foreach (string l in lines)
        {
            if (l.StartsWith("a=candidate:", StringComparison.Ordinal))
            {
                var p = l.Substring(12).Split(' ');
                if (p.Length < 8 || p[1] != "1" || !p[2].Equals("udp", StringComparison.OrdinalIgnoreCase) || p[6] != "typ" || (p[7] != "host" && p[7] != "srflx")
                    || !System.Net.IPAddress.TryParse(p[4], out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                    || !ushort.TryParse(p[5], out ushort port))
                { LogCompact("candidat : " + l); return null; }
                cands.Add(new CompactCandidate(p[7] == "srflx", ip.GetAddressBytes(), port));
            }
            else if (l.StartsWith("a=ice-ufrag:", StringComparison.Ordinal)) ufrag = l.Substring(12);
            else if (l.StartsWith("a=ice-pwd:", StringComparison.Ordinal)) pwd = l.Substring(10);
            else if (l.StartsWith("a=fingerprint:sha-256 ", StringComparison.Ordinal))
            {
                string hex = l.Substring(22);
                var parts = hex.Split(':');
                if (parts.Length != 32) { LogCompact("empreinte : " + l); return null; }
                var bytes = new byte[32];
                for (int i = 0; i < 32; i++)
                    if (parts[i].Length != 2 || !byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out bytes[i])) { LogCompact("empreinte : " + l); return null; }
                if (string.Join(":", bytes.Select(b => b.ToString("X2"))) != hex) { LogCompact("empreinte (format) : " + l); return null; }
                fp = bytes;
            }
            else if (l.StartsWith("a=setup:", StringComparison.Ordinal)) setup = Array.IndexOf(CompactSetupNames, l.Substring(8));
            else if (l == "a=end-of-candidates") eoc = true;
            else if (l.StartsWith("a=max-message-size:", StringComparison.Ordinal))
            {
                if (l.Substring(19) != CompactMaxMessageSize) { LogCompact("max-message-size : " + l); return null; }
                maxMsg = true;
            }
            else if (l.StartsWith("o=", StringComparison.Ordinal))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(l, @"^o=- \d+ 0 IN IP4 127\.0\.0\.1$")) { LogCompact("ligne o= : " + l); return null; }
                origin = true;
            }
            else if (Array.IndexOf(CompactFixedLines, l) >= 0) seen.Add(l);
            else { LogCompact("ligne inattendue : " + l); return null; }
        }

        if (!origin || !maxMsg || CompactFixedLines.Any(f => !seen.Contains(f))) { LogCompact("ligne attendue absente"); return null; }
        if (ufrag == null || !System.Text.RegularExpressions.Regex.IsMatch(ufrag, "^[A-Z]{4}$")) { LogCompact("ufrag"); return null; }
        if (pwd == null || !System.Text.RegularExpressions.Regex.IsMatch(pwd, "^[A-Z]{24}$")) { LogCompact("pwd"); return null; }
        if (fp == null || setup < 0 || cands.Count > 15) { LogCompact("empreinte / role / nombre de candidats"); return null; }

        var w = new List<byte> { (byte)(setup | (eoc ? 4 : 0) | (isOffer ? 0 : 8) | (cands.Count << 4)) };
        w.AddRange(PackLetters(ufrag, 3));
        w.AddRange(PackLetters(pwd, 15));
        w.AddRange(fp);
        ushort prevPort = 0;
        for (int i = 0; i < cands.Count; i++)
        {
            var c = cands[i];
            bool samePort = i > 0 && c.Port == prevPort;   // les candidats d'un meme PC partagent le plus souvent le meme port : on ne l'ecrit qu'une fois
            w.Add((byte)((c.Srflx ? 1 : 0) | (samePort ? 2 : 0)));
            w.AddRange(c.Ip);
            if (!samePort) { w.Add((byte)(c.Port >> 8)); w.Add((byte)(c.Port & 0xFF)); }
            prevPort = c.Port;
        }
        string code = CompactPrefix + B64UrlEncode(w.ToArray());

        // Verification aller-retour : le SDP reconstruit doit etre equivalent a l'original (sinon on ne prend aucun risque).
        var back = DecodeCompact(code);
        if (NormalizeSdp(back.sdp ?? "") != NormalizeSdp(sdp)) { LogCompact("verification aller-retour"); return null; }
        return code;
    }

    /// <summary>Forme comparable d'un SDP : lignes triees (sans o= ni candidats) + liste ordonnee (type, ip, port) des candidats.</summary>
    private static string NormalizeSdp(string sdp)
    {
        var lines = sdp.Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
        var others = lines.Where(l => !l.StartsWith("o=", StringComparison.Ordinal) && !l.StartsWith("a=candidate:", StringComparison.Ordinal))
            .OrderBy(l => l, StringComparer.Ordinal);
        var cands = lines.Where(l => l.StartsWith("a=candidate:", StringComparison.Ordinal))
            .Select(l => { var p = l.Substring(12).Split(' '); return p.Length > 7 ? p[7] + "/" + p[4] + "/" + p[5] : l; });
        return string.Join("\n", others) + "\n#" + string.Join(",", cands);
    }

    private static RTCSessionDescriptionInit DecodeCompact(string code)
    {
        byte[] d;
        try { d = B64UrlDecode(code.Substring(CompactPrefix.Length)); }
        catch { throw new FormatException("Code invalide."); }
        if (d.Length < 1 + 3 + 15 + 32) throw new FormatException("Code incomplet.");

        int hdr = d[0];
        int setup = hdr & 3;
        bool eoc = (hdr & 4) != 0, answer = (hdr & 8) != 0;
        int count = hdr >> 4;
        if (setup > 2) throw new FormatException("Code illisible.");

        int pos = 1;
        string ufrag = UnpackLetters(d, pos, 3, 4); pos += 3;
        string pwd = UnpackLetters(d, pos, 15, 24); pos += 15;
        string fp = string.Join(":", d.Skip(pos).Take(32).Select(b => b.ToString("X2"))); pos += 32;

        var sb = new StringBuilder();
        void L(string line) => sb.Append(line).Append("\r\n");
        L("v=0");
        L("o=- 1 0 IN IP4 127.0.0.1");
        L("s=sipsorcery");
        L("t=0 0");
        L("a=group:BUNDLE 0");
        L("m=application 9 UDP/DTLS/SCTP webrtc-datachannel");
        L("c=IN IP4 0.0.0.0");
        L("a=ice-ufrag:" + ufrag);
        L("a=ice-pwd:" + pwd);
        L("a=fingerprint:sha-256 " + fp);
        L("a=setup:" + CompactSetupNames[setup]);

        int port = 0;
        for (int i = 0; i < count; i++)
        {
            if (pos + 5 > d.Length) throw new FormatException("Code incomplet.");
            int flags = d[pos++];
            bool srflx = (flags & 1) != 0, samePort = (flags & 2) != 0;
            string ip = d[pos] + "." + d[pos + 1] + "." + d[pos + 2] + "." + d[pos + 3]; pos += 4;
            if (!samePort)
            {
                if (pos + 2 > d.Length) throw new FormatException("Code incomplet.");
                port = (d[pos] << 8) | d[pos + 1]; pos += 2;
            }
            // Fondation / priorite : valeurs plausibles (host avant srflx) ; elles ne servent qu'a ordonner les tests de connexion.
            long prio = srflx ? 1677729535L - i : 2113937151L - i;
            L("a=candidate:" + (i + 1) + " 1 udp " + prio + " " + ip + " " + port + " typ " + (srflx ? "srflx raddr 0.0.0.0 rport 0" : "host") + " generation 0");
        }

        L("a=ice-options:ice2,trickle");
        if (eoc) L("a=end-of-candidates");
        L("a=mid:0");
        L("a=sctp-port:5000");
        L("a=max-message-size:" + CompactMaxMessageSize);
        return new RTCSessionDescriptionInit { type = answer ? RTCSdpType.answer : RTCSdpType.offer, sdp = sb.ToString() };
    }

    private static RTCSessionDescriptionInit Decode(string code)
    {
        code = new string((code ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());   // espaces / retours a la ligne ajoutes en copiant-collant
        if (code.StartsWith(CompactPrefix, StringComparison.Ordinal)) return DecodeCompact(code);
        if (!code.StartsWith("RSN1-", StringComparison.Ordinal)) throw new FormatException("Code invalide.");
        code = code.Substring(5);
        string text;
        try
        {
            byte[] packed = B64UrlDecode(code);
            using var input = new MemoryStream(packed);
            using var z = new BrotliStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            z.CopyTo(output);
            text = Encoding.UTF8.GetString(output.ToArray());
        }
        catch { throw new FormatException("Code invalide."); }
        if (text.Length < 2 || (text[0] != 'o' && text[0] != 'a')) throw new FormatException("Code illisible.");
        return new RTCSessionDescriptionInit { type = text[0] == 'o' ? RTCSdpType.offer : RTCSdpType.answer, sdp = text.Substring(1) };
    }

    // ---- Envoi ------------------------------------------------------------------------------------------------------

    public void SendControl(CtlMsg msg)
    {
        try
        {
            var dc = _ctl;
            if (dc == null || dc.readyState != RTCDataChannelState.open) return;
            dc.send(JsonSerializer.Serialize(msg, Json));
        }
        catch { }
    }

    public void SendFile(byte[] chunk)
    {
        try
        {
            var dc = _fil;
            if (dc == null || dc.readyState != RTCDataChannelState.open) return;
            dc.send(chunk);
        }
        catch { }
    }

    public void SendAudio(byte[] packet)
    {
        try
        {
            var dc = _aud;
            if (dc == null || dc.readyState != RTCDataChannelState.open) return;
            dc.send(packet);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pc?.Close("bye"); } catch { }
        _pc = null; _ctl = null; _aud = null; _fil = null;
    }
}
