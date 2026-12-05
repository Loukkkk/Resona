using System.Collections.Concurrent;
using Resona.Models;

namespace Resona.Helpers;

/// <summary>
/// Disponibilite du fichier d'un son affiche dans une playlist.
/// La base (et playlist.TrackIds) garde la trace d'un son meme quand son fichier a disparu : on le MASQUE de l'affichage tant que le fichier est
/// introuvable, sans jamais le retirer de la playlist. Si le fichier revient (meme chemin), le son reapparait tout seul.
/// </summary>
internal static class TrackAvailability
{
    public static bool Exists(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try { return File.Exists(path); }
        catch { return false; }
    }

    /// <summary>Verifie l'existence des fichiers en parallele (a appeler hors du thread UI : un disque reseau absent peut etre lent)
    /// et ecrit le resultat dans cache (chemin -> existe). Les entrees deja presentes sont remises a jour.</summary>
    public static void Prefetch(IEnumerable<Track> tracks, ConcurrentDictionary<string, bool> cache)
    {
        var paths = tracks
            .Select(t => t.FilePath)
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (paths.Count == 0) return;
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = 8 }, p => cache[p] = Exists(p));
    }
}
