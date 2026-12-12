using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Resona.Social;

/// <summary>Contenu d'un message entre amis (dans l'enveloppe chiffree). Champs courts pour rester compact.</summary>
internal sealed class FriendMsg
{
    /// <summary>Genre : "pres" (presence), "bye", "req" (demande d'ami), "ok" (acceptation), "sig" (signalisation / signes).</summary>
    [JsonPropertyName("k")] public string K { get; set; } = "";
    /// <summary>Sous-genre ("sig" : offer / answer / decline / nudge / react) ou statut ("pres" : online / listening).</summary>
    [JsonPropertyName("s")] public string S { get; set; } = "";
    [JsonPropertyName("n")] public string N { get; set; } = "";
    [JsonPropertyName("d")] public string D { get; set; } = "";
    /// <summary>Instant d'envoi (ms Unix) : rejette les vieux messages rejoues.</summary>
    [JsonPropertyName("t")] public long T { get; set; }
    /// <summary>Identifiant unique : les doublons (meme message recu par plusieurs relais, renvois) sont ignores.</summary>
    [JsonPropertyName("i")] public string I { get; set; } = "";
    /// <summary>"pres" : reponse a la presence d'un ami (ne pas y repondre).</summary>
    [JsonPropertyName("r")] public bool R { get; set; }
    /// <summary>"pres" : je viens d'arriver en ligne, reponds-moi tout de suite.</summary>
    [JsonPropertyName("h")] public bool H { get; set; }
}

/// <summary>
/// Enveloppe d'un message : signee avec l'identite de l'expediteur (sa cle publique est dedans, l'identifiant s'en deduit) et chiffree
/// de bout en bout pour le destinataire (ECDH ephemere + HKDF + AES-256-GCM). Le relais MQTT ne voit que des octets.
/// Sans cle du destinataire (ancien ami dont on ne connait pas encore la cle), seuls "req" / "ok" / "pres" partent en clair (signes) :
/// ils ne contiennent que le pseudo et la cle publique, et servent justement a echanger les cles.
/// </summary>
internal static class FriendCrypto
{
    public const string TopicRoot = "resona-app/v1/";
    private const string HkdfInfo = "resona-friends-v1|";

    public static string InboxTopic(string id) => TopicRoot + id;

    private static string B64(byte[] b) => Convert.ToBase64String(b);

    private static byte[] SigInput(string to, string e, string iv, string ct, string tg)
        => Encoding.UTF8.GetBytes("RSN1|" + to + "|" + e + "|" + iv + "|" + ct + "|" + tg);

    /// <summary>Signe et (si la cle du destinataire est connue) chiffre un message. Renvoie les octets de l'enveloppe (JSON).</summary>
    public static byte[] Seal(string toId, byte[]? toSpki, string payloadJson)
    {
        byte[] plain = Encoding.UTF8.GetBytes(payloadJson);
        string e = "", iv = "", tg = "", ct;

        if (toSpki != null)
        {
            using var eph = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            using var theirs = ECDiffieHellman.Create();
            theirs.ImportSubjectPublicKeyInfo(toSpki, out _);
            byte[] secret = eph.DeriveRawSecretAgreement(theirs.PublicKey);
            byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, Encoding.UTF8.GetBytes(HkdfInfo + toId));
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] cipher = new byte[plain.Length];
            byte[] tag = new byte[16];
            using (var gcm = new AesGcm(key, 16))
                gcm.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(toId));
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(key);
            e = B64(eph.ExportSubjectPublicKeyInfo());
            iv = B64(nonce);
            tg = B64(tag);
            ct = B64(cipher);
        }
        else ct = B64(plain);

        string sg = B64(ListenIdentity.Instance.SignBytes(SigInput(toId, e, iv, ct, tg)));
        var env = new Envelope { V = 1, Pk = ListenIdentity.Instance.PublicKeyBase64, To = toId, E = e, Iv = iv, Ct = ct, Tg = tg, Sg = sg };
        return JsonSerializer.SerializeToUtf8Bytes(env);
    }

    /// <summary>
    /// Verifie la signature, dechiffre et lit le message. Faux si l'enveloppe n'est pas pour moi, si la signature est fausse ou si le dechiffrement echoue.
    /// </summary>
    public static bool TryOpen(string myId, byte[] data, out string fromId, out byte[] fromSpki, out FriendMsg msg, out bool encrypted)
    {
        fromId = "";
        fromSpki = Array.Empty<byte>();
        msg = new FriendMsg();
        encrypted = false;
        try
        {
            var env = JsonSerializer.Deserialize<Envelope>(data);
            if (env == null || env.V != 1 || env.To != myId) return false;

            byte[] spki = Convert.FromBase64String(env.Pk);
            string id = ListenIdentity.IdOfKey(spki);
            if (id == myId) return false;

            using (var verifier = ECDsa.Create())
            {
                verifier.ImportSubjectPublicKeyInfo(spki, out _);
                if (!verifier.VerifyData(SigInput(env.To, env.E, env.Iv, env.Ct, env.Tg), Convert.FromBase64String(env.Sg),
                        HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return false;
            }

            byte[] plain;
            if (env.E.Length > 0)
            {
                using var ephKey = ECDiffieHellman.Create();
                ephKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(env.E), out _);
                byte[] secret = ListenIdentity.Instance.DeriveSecret(ephKey.PublicKey);
                byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, null, Encoding.UTF8.GetBytes(HkdfInfo + myId));
                byte[] cipher = Convert.FromBase64String(env.Ct);
                plain = new byte[cipher.Length];
                using (var gcm = new AesGcm(key, 16))
                    gcm.Decrypt(Convert.FromBase64String(env.Iv), cipher, Convert.FromBase64String(env.Tg), plain, Encoding.UTF8.GetBytes(myId));
                CryptographicOperations.ZeroMemory(secret);
                CryptographicOperations.ZeroMemory(key);
                encrypted = true;
            }
            else plain = Convert.FromBase64String(env.Ct);

            var m = JsonSerializer.Deserialize<FriendMsg>(plain);
            if (m == null) return false;
            fromId = id;
            fromSpki = spki;
            msg = m;
            return true;
        }
        catch { return false; }
    }

    private sealed class Envelope
    {
        [JsonPropertyName("v")] public int V { get; set; }
        [JsonPropertyName("pk")] public string Pk { get; set; } = "";
        [JsonPropertyName("to")] public string To { get; set; } = "";
        [JsonPropertyName("e")] public string E { get; set; } = "";
        [JsonPropertyName("iv")] public string Iv { get; set; } = "";
        [JsonPropertyName("ct")] public string Ct { get; set; } = "";
        [JsonPropertyName("tg")] public string Tg { get; set; } = "";
        [JsonPropertyName("sg")] public string Sg { get; set; } = "";
    }
}
