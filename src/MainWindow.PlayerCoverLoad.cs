using System;
using System.Threading.Tasks;
using Resona.Services;

namespace Resona;

/// <summary>
/// Pochette du lecteur : elle n'est echangee qu'une fois ses pixels en memoire (Services\PlayerCoverCache.cs). En attendant, l'ancienne
/// cover reste affichee ; le changement le plus recent gagne.
/// </summary>
public sealed partial class MainWindow
{
    // Au-dela, on affiche quand meme la cover par l'ancien chemin (fichier). Reste sous la fenetre d'apparition de la barre (800 ms).
    private const int PlayerCoverLoadTimeoutMs = 700;
    private int _playerCoverRequest;

    private async Task ApplyPlayerCoverWhenLoadedAsync(string path, Task load, int request)
    {
        await Task.WhenAny(load, Task.Delay(PlayerCoverLoadTimeoutMs));
        if (request != _playerCoverRequest) return;   // un son plus recent a pris la place
        ApplyPlayerCover(path);
    }

    private void ApplyPlayerCover(string path)
    {
        if (TrySwapPlayerCoverWithGhost(path)) return;   // la nouvelle cover apparait par-dessus l'ancienne (MainWindow.TrackTransition.cs)
        CancelPlayerCoverOverlay();
        FadeSwap(NowPlayingCoverBorder, path, () => { _coverReadyTask = Task.CompletedTask; SetPlayerCoverCore(path); }, 0, false, null, () => CoverFullyReadyAsync());
    }
}
