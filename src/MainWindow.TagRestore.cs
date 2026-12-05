using System;
using System.Collections.Generic;
using System.Linq;
using Resona.Models;
using Resona.Services;

namespace Resona;

public sealed partial class MainWindow
{
    /// <summary>
    /// Apres "Supprimer les tags modifies visuellement" (Parametres) : les sons dont les tags ont ete remis a ceux de leur fichier prennent
    /// ces valeurs dans la bibliotheque deja chargee, pour que l'affichage soit juste tout de suite (sans relancer l'app).
    /// </summary>
    public void ApplyRestoredTags(IEnumerable<Track> restored)
    {
        var byId = restored.ToDictionary(t => t.Id);
        if (byId.Count == 0) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (Track t in _library)
            {
                if (!byId.TryGetValue(t.Id, out var f)) continue;
                t.Title = f.Title;
                t.Artist = f.Artist;
                t.Album = f.Album;
                t.AlbumArtist = f.AlbumArtist;
                t.Genre = f.Genre;
                t.Year = f.Year;
                t.TrackNumber = f.TrackNumber;
            }
        });
    }

    /// <summary>
    /// Apres "Vider le cache des covers" : les sons deja charges gardaient le chemin de fichiers supprimes. Ceux dont le fichier audio a une pochette integree
    /// prennent la cover restauree, les autres n'ont plus de cover (affichage immediat, sans relancer l'app).
    /// </summary>
    public void ApplyCoversAfterClear(IReadOnlyDictionary<string, string> restored)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (Track t in _library)
                t.CoverArtPath = restored.TryGetValue(t.Id, out var path) ? path : null;
        });
    }

    /// <summary>
    /// Apres un changement de l'option "Afficher toutes les covers" : les sons dont la pochette integree vient d'etre reappliquee prennent leur nouvelle cover ;
    /// les autres (cover trouvee en ligne, etc.) gardent la leur, contrairement a ApplyCoversAfterClear.
    /// </summary>
    public void ApplyCoversAfterRefresh(IReadOnlyDictionary<string, string> restored)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (Track t in _library)
                if (restored.TryGetValue(t.Id, out var path)) t.CoverArtPath = path;
        });
    }

    /// <summary>
    /// Apres "Vider le cache" (paroles / normalisation) : la base vient d'etre videe mais les sons deja charges gardaient leurs valeurs, qui auraient
    /// ete reecrites dans la base au prochain enregistrement d'un son. Les paroles personnalisees ne sont pas concernees (elles ont leur propre case).
    /// La normalisation est relancee tout de suite (si elle est activee).
    /// </summary>
    public void ResetCachedTrackDataInMemory(bool lyrics, bool normalization)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (Track t in _library)
            {
                if (lyrics && !LyricsOverrideService.TryGet(t.FilePath, out _)) { t.Lyrics = null; t.LyricsSynced = false; }
                if (normalization) { t.IsAnalyzed = false; t.NormalizationGainDb = 0.0; }
            }
            if (normalization) AutoAnalyzeLibraryIfNeeded();
        });
    }

    /// <summary>
    /// Apres un import de sauvegarde : les sons modifies par l'import (tags, pochette, paroles) ont ete ecrits dans la base ; on les recopie dans la
    /// bibliotheque deja chargee. Sinon la prochaine mise a jour d'un de ces sons (analyse, cover...) reecrirait l'ancienne version par-dessus.
    /// </summary>
    public void ApplyImportedTrackData(IEnumerable<Track> changed)
    {
        var byId = changed.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
        if (byId.Count == 0) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (Track t in _library)
            {
                if (!byId.TryGetValue(t.Id, out var f)) continue;
                t.Title = f.Title;
                t.Artist = f.Artist;
                t.Album = f.Album;
                t.AlbumArtist = f.AlbumArtist;
                t.Genre = f.Genre;
                t.Year = f.Year;
                t.TrackNumber = f.TrackNumber;
                t.CoverArtPath = f.CoverArtPath;
                t.Lyrics = f.Lyrics;
                t.LyricsSynced = f.LyricsSynced;
            }
        });
    }
}
