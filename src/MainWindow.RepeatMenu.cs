using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Resona;

/// <summary>
/// Appui long sur le bouton de mode de lecture (repetition / aleatoire), dans la barre du lecteur et dans le mini-lecteur :
/// ouvre un menu pour choisir directement le mode (lecture simple, repeter la liste, repeter ce morceau, aleatoire).
/// Un clic simple continue de faire defiler les modes comme avant (RepeatButton_Click).
/// </summary>
public sealed partial class MainWindow
{
    private const int RepeatLongPressMs = 450;

    private DispatcherQueueTimer? _repeatHoldTimer;
    private Button? _repeatHoldButton;
    private bool _repeatLongPressFired;

    // Appele une fois au demarrage (constructeur) : branche l'appui long sur les deux boutons de mode de lecture.
    // AddHandler(..., handledEventsToo: true) : un Button marque les evenements de pointeur comme traites, un simple "+=" ne les recevrait pas.
    private void AttachRepeatLongPress()
    {
        foreach (Button? button in new Button?[] { RepeatButton, MiniRepeatButton })
        {
            if (button == null) continue;
            button.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RepeatButton_HoldPressed), true);
            button.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(RepeatButton_HoldEnded), true);
            button.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(RepeatButton_HoldEnded), true);
            button.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(RepeatButton_HoldEnded), true);
            button.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler(RepeatButton_HoldEnded), true);
        }
    }

    private void RepeatButton_HoldPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Button button) return;
        // Seul le bouton principal (clic gauche / toucher / stylet) : le clic droit ne declenche rien.
        if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;

        _repeatLongPressFired = false;
        _repeatHoldButton = button;

        _repeatHoldTimer ??= ((Window)this).DispatcherQueue.CreateTimer();
        _repeatHoldTimer.Stop();
        _repeatHoldTimer.Interval = TimeSpan.FromMilliseconds(RepeatLongPressMs);
        _repeatHoldTimer.IsRepeating = false;
        _repeatHoldTimer.Tick -= RepeatHoldTimer_Tick;
        _repeatHoldTimer.Tick += RepeatHoldTimer_Tick;
        _repeatHoldTimer.Start();
    }

    private void RepeatButton_HoldEnded(object sender, PointerRoutedEventArgs e)
    {
        // Relache / sortie / annulation avant la fin du delai : c'est un clic normal, pas d'appui long.
        _repeatHoldTimer?.Stop();
    }

    private void RepeatHoldTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        Button? button = _repeatHoldButton;
        if (button == null) return;

        // Le Click qui suit le relachement doit etre ignore (il ferait avancer d'un mode, par-dessus le choix du menu).
        _repeatLongPressFired = true;
        ShowRepeatModeMenu(button);
    }

    // Vrai (une seule fois) si le clic en cours est la fin d'un appui long : RepeatButton_Click ne fait alors rien.
    private bool ConsumeRepeatLongPress()
    {
        if (!_repeatLongPressFired) return false;
        _repeatLongPressFired = false;
        return true;
    }

    private void ShowRepeatModeMenu(Button anchor)
    {
        bool fr = Models.Strings.Current.IsFr;
        var flyout = new MenuFlyout();

        void AddMode(PlaybackMode mode, string text)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = text,
                GroupName = "PlaybackModeGroup",
                IsChecked = _playbackMode == mode
            };
            item.Click += (s, e) => SetPlaybackMode(mode);
            flyout.Items.Add(item);
        }

        AddMode(PlaybackMode.Off, fr ? "Lecture simple" : "Normal playback");
        AddMode(PlaybackMode.RepeatAll, fr ? "R\u00e9p\u00e9ter la liste" : "Repeat all");
        AddMode(PlaybackMode.RepeatOne, fr ? "R\u00e9p\u00e9ter ce morceau" : "Repeat one");
        AddMode(PlaybackMode.Shuffle, fr ? "Lecture al\u00e9atoire" : "Shuffle");

        // La barre du lecteur est en bas de la fenetre : le menu s'ouvre au-dessus du bouton.
        flyout.ShowAt(anchor, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Top });
    }

    // Choix direct d'un mode (meme effet que le defilement par clic : memorisation, visuels, file "A suivre").
    private void SetPlaybackMode(PlaybackMode mode)
    {
        if (_playbackMode == mode) return;

        _playbackMode = mode;
        if (_playbackMode == PlaybackMode.Shuffle)
        {
            RegenerateShuffleUpcoming();
        }
        App.Settings.Current.SavedPlaybackMode = (int)_playbackMode;
        App.Settings.SaveAsync();
        UpdateRepeatButtonVisual();
        UpdatePlayerButtonsColor();
        TogetherBroadcastPlaybackMode();   // en session, l'ami prend le meme mode
        ((Window)this).DispatcherQueue.TryEnqueue(() => UpdateUpNextPanel());
    }
}
