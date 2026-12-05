using System;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Resona.Models;

namespace Resona.Helpers;

/// <summary>
/// Apparition / disparition animee des reperes du son en cours dans les listes (fond de surbrillance, barre d'accent,
/// egaliseur sur la cover). L'animation ne joue que quand l'etat IsPlaying du MEME son change : quand une ligne est creee
/// ou recyclee pour un autre son (defilement, changement de page), l'etat est pose directement, sans fondu fantome.
/// Usage : helpers:PlayingFade.Kind="Background | Bar | Cover" helpers:PlayingFade.Track="{x:Bind}".
/// </summary>
public static class PlayingFade
{
    private static readonly TimeSpan InDuration = TimeSpan.FromMilliseconds(320);
    private static readonly TimeSpan OutDuration = TimeSpan.FromMilliseconds(260);

    public static readonly DependencyProperty TrackProperty =
        DependencyProperty.RegisterAttached("Track", typeof(object), typeof(PlayingFade), new PropertyMetadata(null, OnTrackChanged));

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.RegisterAttached("Kind", typeof(string), typeof(PlayingFade), new PropertyMetadata("Background"));

    public static object GetTrack(DependencyObject o) => o.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject o, object value) => o.SetValue(TrackProperty, value);
    public static string GetKind(DependencyObject o) => (string)o.GetValue(KindProperty);
    public static void SetKind(DependencyObject o, string value) => o.SetValue(KindProperty, value);

    // Un suivi par element. L'abonnement au son n'existe que tant que l'element est affiche (les Track vivent aussi longtemps
    // que la bibliotheque : sans desabonnement, toutes les lignes deja creees resteraient en memoire).
    private sealed class Watcher
    {
        private readonly FrameworkElement _element;
        private Track? _track;
        private Track? _subscribed;

        public Watcher(FrameworkElement element)
        {
            _element = element;
            element.Loaded += (s, e) => { Subscribe(); Apply(animate: false); };
            element.Unloaded += (s, e) => { if (!_element.IsLoaded) Unsubscribe(); };
        }

        public void SetTrack(Track? track)
        {
            if (ReferenceEquals(_track, track)) return;
            Unsubscribe();
            _track = track;
            Subscribe();   // meme avant Loaded : Unloaded / Loaded gerent ensuite les allers-retours
            Apply(animate: false);
        }

        private void Subscribe()
        {
            if (_track == null || ReferenceEquals(_subscribed, _track)) return;
            Unsubscribe();
            _subscribed = _track;
            _subscribed.PropertyChanged += OnPropertyChanged;
        }

        private void Unsubscribe()
        {
            if (_subscribed != null) _subscribed.PropertyChanged -= OnPropertyChanged;
            _subscribed = null;
        }

        private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Track.IsPlaying) && ReferenceEquals(sender, _track)) Apply(animate: _element.IsLoaded);
        }

        private void Apply(bool animate)
        {
            bool playing = _track?.IsPlaying == true;
            TimeSpan duration = playing ? InDuration : OutDuration;
            string kind = GetKind(_element);

            _element.OpacityTransition = animate ? new ScalarTransition { Duration = duration } : null;
            _element.Opacity = playing ? (kind == "Background" ? 0.25 : 1.0) : 0.0;

            if (kind == "Bar")
            {
                // La barre d'accent s'etire depuis son centre.
                double height = _element.ActualHeight > 0 ? _element.ActualHeight : 20;
                SetScale(_element, new Vector3(2f, (float)(height / 2), 0f), playing ? Vector3.One : new Vector3(1f, 0.2f, 1f), animate, duration);
            }
            else if (kind == "Cover" && _element is Border { Child: FrameworkElement bars })
            {
                // Les barres de l'egaliseur (13 x 16) grandissent depuis le centre de la cover.
                SetScale(bars, new Vector3(6.5f, 8f, 0f), playing ? Vector3.One : new Vector3(0.3f, 0.3f, 1f), animate, duration);
            }
        }

        private static void SetScale(UIElement target, Vector3 center, Vector3 scale, bool animate, TimeSpan duration)
        {
            target.CenterPoint = center;
            target.ScaleTransition = animate ? new Vector3Transition { Duration = duration } : null;
            target.Scale = scale;
        }
    }

    private static readonly ConditionalWeakTable<FrameworkElement, Watcher> Watchers = new();

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FrameworkElement element)
            Watchers.GetValue(element, el => new Watcher(el)).SetTrack(e.NewValue as Track);
    }
}
