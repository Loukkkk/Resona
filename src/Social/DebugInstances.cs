#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Resona.Services;

namespace Resona.Social;

/// <summary>
/// DEBUG uniquement : aide pour tester "Ecoute a deux" avec 2 instances de Resona sur le meme PC (Resona-Dev, Resona-Dev-2...).
/// Chaque instance a deja sa propre identite (son dossier de donnees). Ici on s'occupe du reste :
///  - une instance toute neuve reprend l'adresse du serveur de presence d'une instance voisine (et l'active) : sans ca elle n'est
///    connectee a aucun serveur et ne recoit jamais les demandes d'ami ;
///  - les instances voisines sont ajoutees automatiquement comme amis (la demande part toute seule, l'autre l'accepte tout de suite).
/// Les identifiants des voisines se deduisent de leur fichier listen.key (meme compte Windows, donc DPAPI le permet).
/// </summary>
internal static class DebugInstances
{
    private static readonly Regex DirName = new(@"^Resona-Dev(-\d+)?$", RegexOptions.IgnoreCase);

    /// <summary>Les autres dossiers de donnees Resona-Dev* de ce PC : dossier, suffixe ("" / "-2"...) et identifiant public.</summary>
    public static List<(string Dir, string Suffix, string Id)> Siblings()
    {
        var list = new List<(string Dir, string Suffix, string Id)>();
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string mine = Path.GetFullPath(AppPaths.AppDataDir).TrimEnd(Path.DirectorySeparatorChar);
            foreach (string dir in Directory.GetDirectories(root, "Resona-Dev*"))
            {
                string name = Path.GetFileName(dir);
                if (!DirName.IsMatch(name)) continue;
                if (string.Equals(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar), mine, StringComparison.OrdinalIgnoreCase)) continue;
                string? id = ReadId(dir);
                if (id != null) list.Add((dir, name.Substring("Resona-Dev".Length), id));
            }
        }
        catch (Exception ex) { try { LogService.Write("Listen", ex, "Debug : instances voisines"); } catch { } }
        return list;
    }

    public static bool IsSibling(string id) => Siblings().Any(s => s.Id == id);

    private static string? ReadId(string dir)
    {
        try
        {
            string path = Path.Combine(dir, "listen.key");
            if (!File.Exists(path)) return null;
            byte[] pkcs8 = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            CryptographicOperations.ZeroMemory(pkcs8);
            return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant().Substring(0, 32);
        }
        catch { return null; }
    }

    /// <summary>Appele au chargement de listen.json : pseudo distinct par instance + serveur de presence repris d'une instance voisine s'il manque.</summary>
    public static void SeedSettings(ListenSettings s)
    {
        if (s.Name == Environment.UserName) s.Name = "Dev" + AppPaths.InstanceSuffix;
        if (!string.IsNullOrWhiteSpace(s.PresenceUrl)) return;
        foreach (var sib in Siblings())
        {
            try
            {
                string file = Path.Combine(sib.Dir, "listen.json");
                if (!File.Exists(file)) continue;
                var other = JsonSerializer.Deserialize<ListenSettings>(File.ReadAllText(file));
                if (other == null || string.IsNullOrWhiteSpace(other.PresenceUrl)) continue;
                s.PresenceUrl = other.PresenceUrl;
                s.PresenceEnabled = true;
                try { LogService.Write("Listen", "Debug : serveur de presence repris de l'instance voisine (" + sib.Dir + ")"); } catch { }
                return;
            }
            catch { }
        }
    }
}
#endif
