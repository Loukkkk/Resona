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
/// (SPKI), 32 premiers caracteres hexadecimaux : exactement ce que verifie le serveur de presence. La cle privee reste sur le PC,
/// chiffree avec DPAPI (liee au compte Windows), et ne quitte jamais l'application.
/// </summary>
public sealed class ListenIdentity
{
    public static ListenIdentity Instance { get; } = new();

    private readonly ECDsa _key;

    /// <summary>Identifiant public (32 caracteres hexadecimaux minuscules).</summary>
    public string Id { get; }

    /// <summary>Cle publique SPKI en base64 (envoyee au serveur a la connexion).</summary>
    public string PublicKeyBase64 { get; }

    private static string KeyPath => Path.Combine(AppPaths.AppDataDir, "listen.key");

    private ListenIdentity()
    {
        _key = LoadOrCreate();
        byte[] spki = _key.ExportSubjectPublicKeyInfo();
        PublicKeyBase64 = Convert.ToBase64String(spki);
        Id = Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant().Substring(0, 32);
    }

    private static ECDsa LoadOrCreate()
    {
        try
        {
            if (File.Exists(KeyPath))
            {
                byte[] sealedKey = File.ReadAllBytes(KeyPath);
                byte[] pkcs8 = ProtectedData.Unprotect(sealedKey, null, DataProtectionScope.CurrentUser);
                var loaded = ECDsa.Create();
                loaded.ImportPkcs8PrivateKey(pkcs8, out _);
                CryptographicOperations.ZeroMemory(pkcs8);
                return loaded;
            }
        }
        catch (Exception ex)
        {
            // Fichier illisible (autre compte Windows, corruption) : on repart sur une nouvelle identite.
            try { LogService.Write("Listen", ex, "Lecture de la cle d'identite"); } catch { }
        }

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        try
        {
            Directory.CreateDirectory(AppPaths.AppDataDir);
            byte[] pkcs8 = key.ExportPkcs8PrivateKey();
            byte[] sealedKey = ProtectedData.Protect(pkcs8, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(KeyPath, sealedKey);
            CryptographicOperations.ZeroMemory(pkcs8);
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Ecriture de la cle d'identite"); } catch { }
        }
        return key;
    }

    /// <summary>Signe le defi (nonce) du serveur. Format IEEE P1363 (r||s), celui attendu par WebCrypto.</summary>
    public string SignChallenge(string nonceBase64)
    {
        byte[] nonce = Convert.FromBase64String(nonceBase64);
        byte[] sig = _key.SignData(nonce, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return Convert.ToBase64String(sig);
    }

    // ---- Codes d'ami ------------------------------------------------------------------------------------------------
    // RSF3 (court) : "RSF3-" + base64 URL de [identifiant 16 octets][adresse du serveur, optionnelle].
    // Adresse : 0x01 + 4 octets = "resona-presence.resona-<8 hex>.workers.dev" (cas courant : 33 caracteres au total),
    //           0x02 + texte = "resona-presence.<texte>.workers.dev", 0x03 + texte = nom d'hote complet.
    // RSF1 / RSF2 (anciens, 37 / ~80 caracteres) restent acceptes en lecture.

    private const string F3Prefix = "RSF3-";
    private const string WorkerPrefix = "resona-presence.";
    private const string WorkerSuffix = ".workers.dev";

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

    /// <summary>Contenu binaire d'un code RSF3 (au moins l'identifiant de 16 octets), ou null.</summary>
    private static byte[]? DecodeF3(string cleaned)
    {
        if (!cleaned.StartsWith(F3Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var d = B64UrlDecode(cleaned.Substring(F3Prefix.Length));
        return d != null && d.Length >= 16 ? d : null;
    }

    /// <summary>Code d'ami a partager (contient seulement l'identifiant public).</summary>
    public string FriendCode => F3Prefix + B64Url(Convert.FromHexString(Id));

    /// <summary>Code d'ami qui contient aussi l'adresse du serveur de presence : l'ami n'a pas besoin de la saisir.</summary>
    public string FriendCodeWithServer(string host)
    {
        string h = (host ?? "").Trim().ToLowerInvariant();
        if (h.Length == 0) return FriendCode;
        var bytes = new List<byte>(Convert.FromHexString(Id));
        if (h.StartsWith(WorkerPrefix, StringComparison.Ordinal) && h.EndsWith(WorkerSuffix, StringComparison.Ordinal)
            && h.Length > WorkerPrefix.Length + WorkerSuffix.Length)
        {
            string sub = h.Substring(WorkerPrefix.Length, h.Length - WorkerPrefix.Length - WorkerSuffix.Length);
            if (sub.Length == 15 && sub.StartsWith("resona-", StringComparison.Ordinal) && sub.Skip(7).All(Uri.IsHexDigit))
            { bytes.Add(1); bytes.AddRange(Convert.FromHexString(sub.Substring(7))); }
            else if (sub.Length <= 63 && !sub.Contains('.'))
            { bytes.Add(2); bytes.AddRange(Encoding.ASCII.GetBytes(sub)); }
            else
            { bytes.Add(3); bytes.AddRange(Encoding.ASCII.GetBytes(h)); }
        }
        else { bytes.Add(3); bytes.AddRange(Encoding.ASCII.GetBytes(h)); }
        return F3Prefix + B64Url(bytes.ToArray());
    }

    /// <summary>Extrait l'identifiant d'un code d'ami RSF1 / RSF2 / RSF3 (ou d'un identifiant brut). Null si invalide.</summary>
    public static string? ParseFriendCode(string? text)
    {
        string s = Clean(text);
        var f3 = DecodeF3(s);
        if (f3 != null) return Convert.ToHexString(f3, 0, 16).ToLowerInvariant();

        int at = s.IndexOf('@');
        if (at >= 0) s = s.Substring(0, at);
        if (s.StartsWith("RSF1-", StringComparison.OrdinalIgnoreCase) || s.StartsWith("RSF2-", StringComparison.OrdinalIgnoreCase)) s = s.Substring(5);
        s = s.ToLowerInvariant();
        if (s.Length != 32) return null;
        foreach (char c in s)
            if (!Uri.IsHexDigit(c)) return null;
        return s;
    }

    /// <summary>Nom d'hote du serveur de presence contenu dans un code d'ami RSF2 / RSF3. Null si le code n'en contient pas (ou est invalide).</summary>
    public static string? ParseFriendCodeHost(string? text)
    {
        string s = Clean(text);

        var f3 = DecodeF3(s);
        if (f3 != null)
        {
            if (f3.Length == 16) return null;
            string? h = null;
            switch (f3[16])
            {
                case 1:
                    if (f3.Length == 21) h = WorkerPrefix + "resona-" + Convert.ToHexString(f3, 17, 4).ToLowerInvariant() + WorkerSuffix;
                    break;
                case 2:
                    h = WorkerPrefix + Encoding.ASCII.GetString(f3, 17, f3.Length - 17) + WorkerSuffix;
                    break;
                case 3:
                    h = Encoding.ASCII.GetString(f3, 17, f3.Length - 17);
                    break;
            }
            return h != null && Uri.CheckHostName(h) == UriHostNameType.Dns ? h : null;
        }

        if (!s.StartsWith("RSF2-", StringComparison.OrdinalIgnoreCase)) return null;
        int at = s.IndexOf('@');
        if (at < 0 || ParseFriendCode(s) == null) return null;
        string host = s.Substring(at + 1).Trim().ToLowerInvariant();
        return Uri.CheckHostName(host) == UriHostNameType.Dns ? host : null;
    }
}
