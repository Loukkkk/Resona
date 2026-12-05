using System;
using System.IO;
using System.Linq;

namespace Resona;

/// <summary>
/// Centralise les chemins d'accès aux données de l'application.
/// En mode DEBUG : utilise %LOCALAPPDATA%\Resona-Dev pour isoler complètement l'environnement de dev.
/// En mode RELEASE : utilise %LOCALAPPDATA%\Resona (données de production de l'utilisateur final).
/// </summary>
public static class AppPaths
{
#if DEBUG
    public const string AppDataFolderName = "Resona-Dev";
#else
    public const string AppDataFolderName = "Resona";
#endif

#if DEBUG
    /// <summary>Debug : numero d'instance ("" = 1re, "-2", "-3"...), fixe par Program au demarrage (1re cle libre). Chaque instance a son dossier de donnees, donc sa propre identite.</summary>
    public static string InstanceSuffix { get; set; } = "";
#else
    public static string InstanceSuffix => "";
#endif

    private static string? _appDataDir;

    /// <summary>Dossier de donnees, calcule au premier acces (en Debug, Program fixe d'abord le numero d'instance).</summary>
    public static string AppDataDir => _appDataDir ??= ResolveAppDataDir();

    /// <summary>
    /// Variable d'environnement RESONA_DATA_DIR (captures d'ecran / video promo) : redirige TOUTES les donnees
    /// (reglages, cache de bibliotheque, pochettes, logs) vers un dossier isole. Absente = comportement inchange.
    /// </summary>
    private static string ResolveAppDataDir()
    {
        string? custom = Environment.GetEnvironmentVariable("RESONA_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppDataFolderName + InstanceSuffix);
    }

    public static string CoversDir => Path.Combine(AppDataDir, "Covers");
    public static string PlaylistCoversDir => Path.Combine(AppDataDir, "PlaylistCovers");
    public static string LogsDir => Path.Combine(AppDataDir, "logs");
    public static string FpcalcDir => Path.Combine(AppDataDir, "fpcalc");
}
