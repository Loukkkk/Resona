using NAudio.Wave;
using Resona.Social;

namespace Resona.Helpers;

/// <summary>
/// Etat de lecture "effectif" utilise par les listes de sons (barres animees sur la cover, icone lecture / pause au survol).
/// Hors session : celui du moteur audio principal. En ecoute a deux : celui du son partage (le moteur principal est alors en pause,
/// c'est ListenOutput qui joue), avec le niveau de sa sortie.
/// </summary>
internal static class PlaybackActivity
{
    private static bool Together => App.MainWindowInstance?.IsTogetherActive == true;

    public static bool IsPlaying => Together
        ? ListenService.Instance.IsSharedPlaying
        : App.AudioEngine.State == PlaybackState.Playing;

    public static bool IsPaused => Together
        ? ListenService.Instance.IsPaused
        : App.AudioEngine.State == PlaybackState.Paused;

    public static float RmsLevel => Together
        ? ListenService.Instance.SharedRmsLevel
        : App.AudioEngine.CurrentRmsLevel;
}
