using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;

namespace Resona;

// Economie CPU / GPU : fenetre invisible, rythme du minuteur, mesure du temps d'ecoute.
public sealed partial class MainWindow
{
    private static readonly TimeSpan ActiveTickInterval = TimeSpan.FromMilliseconds(33);
    private static readonly TimeSpan IdleTickInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan CalmTickInterval = TimeSpan.FromMilliseconds(100);   // lecture simple, fenetre visible : le temps ne change qu'une fois par seconde
    private static readonly TimeSpan HiddenCrossfadeTickInterval = TimeSpan.FromMilliseconds(100);   // fenetre cachee avec fondu enchaine : precision suffisante pour le declenchement
    private CancellationTokenSource? _hiddenGcCts;

    private bool _isWindowHidden;        // reduite ou cachee dans la zone de notification
    private long _lastListenTimestamp;   // 0 = pas en lecture au tick precedent

    private void RefreshWindowHiddenState()
    {
        var appWindow = AppWindow;
        if (appWindow == null) return;   // fenetre en cours de fermeture : AppWindow n'existe deja plus mais le minuteur tourne encore un instant
        bool hidden;
        try
        {
            hidden = !appWindow.IsVisible
                || (appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized);
        }
        catch (Exception) { return; }   // objet deja detruit pendant la fermeture
        if (hidden == _isWindowHidden) return;

        _isWindowHidden = hidden;
        // Arrete les decors animes quand rien n'est visible, les relance au retour.
        UpdateHalloweenDecorations();
        UpdateChristmasDecorations();
        UpdateGrainForWindowState();   // grain anime : arrete en arriere-plan
        ScheduleHiddenMemoryTrim(hidden);
    }

    // Fenetre cachee depuis ~1 min : un seul ramassage de memoire (sans rien vider : au retour, tout est deja en place, aucun rechargement).
    private void ScheduleHiddenMemoryTrim(bool hidden)
    {
        try { _hiddenGcCts?.Cancel(); } catch { }
        _hiddenGcCts = null;
        if (!hidden) return;
        var cts = new CancellationTokenSource();
        _hiddenGcCts = cts;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(60000, cts.Token); } catch { return; }
            if (cts.IsCancellationRequested) return;
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        });
    }

    // Rythme lent uniquement en pause, hors ecoute a deux, une fois les animations retombees.
    private void UpdatePositionTimerInterval()
    {
        if (_positionTimer == null) return;

        var settings = App.Settings.Current;
        bool playing = App.AudioEngine.State == NAudio.Wave.PlaybackState.Playing;

        // 33 ms (30 Hz) seulement quand quelque chose de fluide est a l'ecran ou que la synchro l'exige.
        bool smooth = _togetherActive || _trackLoading || _isSliderDragging;
        if (!_isWindowHidden)
        {
            if (AreAudioVisualsSettling()) smooth = true;
            if (playing && (settings.AudioReactiveThemeEnabled || (_isNowPlayingModeActive && settings.NowPlayingEqualizerEnabled))) smooth = true;
        }

        TimeSpan wanted;
        if (smooth) wanted = ActiveTickInterval;
        else if (!playing) wanted = IdleTickInterval;
        else if (_isWindowHidden) wanted = (settings.EnableCrossfade || settings.PartyModeEnabled) ? HiddenCrossfadeTickInterval : IdleTickInterval;
        else wanted = CalmTickInterval;
        if (_positionTimer.Interval != wanted) _positionTimer.Interval = wanted;
    }

    private bool AreAudioVisualsSettling()
    {
        if (App.Settings.Current.AudioReactiveThemeEnabled && _reactiveEnergy > 0.005f) return true;
        if (_isNowPlayingModeActive && App.Settings.Current.NowPlayingEqualizerEnabled)
        {
            foreach (float level in _eqLevels)
                if (level > 0.06f) return true;
        }
        return false;
    }

    // Temps reellement ecoule depuis le tick precedent (le minuteur n'est pas precis).
    private double TakeListenedSeconds()
    {
        if (App.AudioEngine.State != NAudio.Wave.PlaybackState.Playing)
        {
            _lastListenTimestamp = 0;
            return 0.0;
        }

        long now = Stopwatch.GetTimestamp();
        double seconds = _lastListenTimestamp == 0 ? 0.0 : (now - _lastListenTimestamp) / (double)Stopwatch.Frequency;
        _lastListenTimestamp = now;
        // Un trou de plus de 2 s (mise en veille, blocage) n'est pas compte.
        return seconds > 0.0 && seconds < 2.0 ? seconds : 0.0;
    }
}
