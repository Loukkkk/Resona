using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Resona.Services;

namespace Resona.Social;

/// <summary>
/// Identite locale de l'installation : une paire de cles ECDSA P-256. L'identifiant public est le SHA-256 de la cle publique
/// (SPKI), 32 premiers caracteres hexadecimaux : il se deduit donc de la cle, personne ne peut se faire passer pour un autre.
/// La cle privee reste sur le PC, chiffree avec DPAPI (liee au compte Windows), et ne quitte jamais l'application.
/// La meme cle sert a signer les messages (ECDSA) et a deriver le secret des messages chiffres de bout en bout (ECDH, voir FriendCrypto).
/// </summary>
public sealed class ListenIdentity
{
    public static ListenIdentity Instance { get; } = new();

    private readonly ECDsa _key;
    private readonly ECDiffieHellman _dh;

    /// <summary>Identifiant public (32 caracteres hexadecimaux minuscules).</summary>
    public string Id { get; }

    /// <summary>Cle publique SPKI en base64.</summary>
    public string PublicKeyBase64 { get; }

    /// <summary>Cle publique SPKI (octets).</summary>
    public byte[] PublicKeySpki { get; }

    private static string KeyPath => Path.Combine(AppPaths.AppDataDir, "listen.key");

    private ListenIdentity()
    {
        (_key, _dh) = LoadOrCreate();
        PublicKeySpki = _key.ExportSubjectPublicKeyInfo();
        PublicKeyBase64 = Convert.ToBase64String(PublicKeySpki);
        Id = IdOfKey(PublicKeySpki);
    }

    /// <summary>Identifiant public (32 hexa) d'une cle publique SPKI.</summary>
    public static string IdOfKey(byte[] spki) => Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant().Substring(0, 32);

    private static (ECDsa Key, ECDiffieHellman Dh) LoadOrCreate()
    {
        try
        {
            if (File.Exists(KeyPath))
            {
                byte[] sealedKey = File.ReadAllBytes(KeyPath);
                byte[] pkcs8 = ProtectedData.Unprotect(sealedKey, null, DataProtectionScope.CurrentUser);
                var loaded = ECDsa.Create();
                loaded.ImportPkcs8PrivateKey(pkcs8, out _);
                var loadedDh = ECDiffieHellman.Create();
                loadedDh.ImportPkcs8PrivateKey(pkcs8, out _);
                CryptographicOperations.ZeroMemory(pkcs8);
                return (loaded, loadedDh);
            }
        }
        catch (Exception ex)
        {
            // Fichier illisible (autre compte Windows, corruption) : on repart sur une nouvelle identite.
            try { LogService.Write("Listen", ex, "Lecture de la cle d'identite"); } catch { }
        }

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECDiffieHellman? dh = null;
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataDir);
            byte[] pkcs8 = key.ExportPkcs8PrivateKey();
            dh = ECDiffieHellman.Create();
            dh.ImportPkcs8PrivateKey(pkcs8, out _);
            byte[] sealedKey = ProtectedData.Protect(pkcs8, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(KeyPath, sealedKey);
            CryptographicOperations.ZeroMemory(pkcs8);
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Ecriture de la cle d'identite"); } catch { }
        }
        dh ??= ECDiffieHellman.Create(key.ExportParameters(true));
        return (key, dh);
    }

    /// <summary>Signature ECDSA SHA-256 (format IEEE P1363, r||s).</summary>
    public byte[] SignBytes(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>Secret partage brut (ECDH) entre ma cle d'identite et une cle publique ephemere ou d'ami.</summary>
    public byte[] DeriveSecret(ECDiffieHellmanPublicKey other) => _dh.DeriveRawSecretAgreement(other);

    // ---- Codes d'ami ------------------------------------------------------------------------------------------------
    // RSF4 : "RSF4-" + base64 URL de la cle publique brute (X || Y, 64 octets). Il contient la cle : l'ami peut tout de suite
    //        chiffrer ses messages pour moi, sans aucun serveur ni echange supplementaire.
    // RSF3 / RSF2 / RSF1 / identifiant brut (anciens codes) : acceptes en lecture, ils ne contiennent que l'identifiant ;
    //        la cle est alors apprise au premier message signe recu.

    private const string F4Prefix = "RSF4-";
    private const string F3Prefix = "RSF3-";

    private static string B64Url(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static byte[]? B64UrlDecode(string s)
    {
        try
        {
            string b64 = s.Replace('-', '+').Replace('_', '/');
            b64 = b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=');
            return Convert.FromBase64String(b64);
        }
        catch { return null; }
    }

    private static string Clean(string? text) => new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>Mon code d'ami a partager (contient ma cle publique).</summary>
    public string FriendCode
    {
        get
        {
            var q = _key.ExportParameters(false).Q;
            var xy = new byte[64];
            if (q.X != null) Buffer.BlockCopy(q.X, 0, xy, 32 - q.X.Length, q.X.Length);
            if (q.Y != null) Buffer.BlockCopy(q.Y, 0, xy, 64 - q.Y.Length, q.Y.Length);
            return F4Prefix + B64Url(xy);
        }
    }

    /// <summary>Cle publique SPKI contenue dans un code RSF4, ou null (ancien code sans cle, ou code invalide).</summary>
    public static byte[]? ParseFriendCodeKey(string? text)
    {
        string s = Clean(text);
        if (!s.StartsWith(F4Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var d = B64UrlDecode(s.Substring(F4Prefix.Length));
        if (d == null || d.Length != 64) return null;
        try
        {
            var ps = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = d[..32], Y = d[32..] }
            };
            using var k = ECDsa.Create(ps);
            return k.ExportSubjectPublicKeyInfo();
        }
        catch { return null; }
    }

    /// <summary>Extrait l'identifiant d'un code d'ami RSF4 / RSF3 / RSF2 / RSF1 (ou d'un identifiant brut). Null si invalide.</summary>
    public static string? ParseFriendCode(string? text)
    {
        string s = Clean(text);

        byte[]? spki = ParseFriendCodeKey(s);
        if (spki != null) return IdOfKey(spki);
        if (s.StartsWith(F4Prefix, StringComparison.OrdinalIgnoreCase)) return null;

        if (s.StartsWith(F3Prefix, StringComparison.OrdinalIgnoreCase))
        {
            var d = B64UrlDecode(s.Substring(F3Prefix.Length));
            return d != null && d.Length >= 16 ? Convert.ToHexString(d, 0, 16).ToLowerInvariant() : null;
        }

        int at = s.IndexOf('@');
        if (at >= 0) s = s.Substring(0, at);
        if (s.StartsWith("RSF1-", StringComparison.OrdinalIgnoreCase) || s.StartsWith("RSF2-", StringComparison.OrdinalIgnoreCase)) s = s.Substring(5);
        s = s.ToLowerInvariant();
        if (s.Length != 32) return null;
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return null;
        return s;
    }
}
