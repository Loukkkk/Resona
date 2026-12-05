using System;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Resona.Helpers;

/// <summary>
/// Apparition / disparition animee des effets de survol des listes de sons. Les pages continuent de changer Opacity (fond,
/// barre d'accent, coeur) ou Visibility (icone lecture / pause sur la cover) comme avant : ce helper anime seulement ces changements.
/// Apparition tres courte (sinon un passage rapide de la souris n'a pas le temps de se voir), disparition plus longue (trainee douce).
/// Usage : helpers:HoverFade.Kind="Background | Bar | Overlay | Heart".
/// </summary>
public static class HoverFade
{
    private static readonly TimeSpan InDuration = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan OutDuration = TimeSpan.FromMilliseconds(350);

    // false = survol instantane (aucune animation d'apparition / disparition). Remettre a true pour retrouver les animations.
    private static readonly bool Animate = false;

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.RegisterAttached("Kind", typeof(string), typeof(HoverFade), new PropertyMetadata(null, OnKindChanged));

    public static string GetKind(DependencyObject o) => (string)o.GetValue(KindProperty);
    public static void SetKind(DependencyObject o, string value) => o.SetValue(KindProperty, value);

    private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.OldValue != null) return;
        switch (e.NewValue as string)
        {
            case "Background":
                SetupOpacity(element, null);
                break;
            case "Bar":
                element.SizeChanged += (s, a) => element.CenterPoint = new Vector3(2f, (float)(a.NewSize.Height / 2), 0f);
                SetupOpacity(element, new Vector3(1f, 0.5f, 1f));
                break;
            case "Heart":
                element.SizeChanged += (s, a) => element.CenterPoint = new Vector3((float)(a.NewSize.Width / 2), (float)(a.NewSize.Height / 2), 0f);
                SetupOpacity(element, new Vector3(0.6f, 0.6f, 1f));
                break;
            case "Overlay":
                SetupOverlay(element);
                break;
        }
    }

    // La transition doit etre en place AVANT le changement d'Opacity : apres chaque changement, on prepare celle du suivant
    // (visible -> la prochaine est une disparition ; cache -> la prochaine est une apparition).
    private static void SetupOpacity(FrameworkElement element, Vector3? hiddenScale)
    {
        bool recycling = false;

        void Prepare()
        {
            if (recycling) return;
            if (!Animate)
            {
                element.OpacityTransition = null;
                element.ScaleTransition = null;
                return;
            }
            TimeSpan next = element.Opacity > 0 ? OutDuration : InDuration;
            element.OpacityTransition = new ScalarTransition { Duration = next };
            if (hiddenScale != null) element.ScaleTransition = new Vector3Transition { Duration = next };
        }

        void ApplyScale()
        {
            if (hiddenScale != null) element.Scale = element.Opacity > 0 ? Vector3.One : hiddenScale.Value;
        }

        ApplyScale();
        Prepare();
        element.RegisterPropertyChangedCallback(UIElement.OpacityProperty, (s, p) => { ApplyScale(); Prepare(); });
        // La valeur posee par le XAML (coeur d'un favori) n'est connue qu'au chargement.
        element.Loaded += (s, a) => { ApplyScale(); Prepare(); };

        // Ligne recyclee pour un autre son (defilement) : l'etat du nouveau son est pose directement, sans fondu fantome.
        element.DataContextChanged += (s, a) =>
        {
            recycling = true;
            element.OpacityTransition = null;
            element.ScaleTransition = null;
            element.DispatcherQueue.TryEnqueue(() => { recycling = false; ApplyScale(); Prepare(); });
        };
    }

    // Visibility ne s'anime pas avec une transition : animations implicites d'affichage / masquage.
    private static void SetupOverlay(FrameworkElement overlay)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(overlay).Compositor;

        if (!Animate)
        {
            // Pas d'animation implicite : l'icone apparait / disparait instantanement avec Visibility.
            overlay.Loaded += OnOverlayLoaded;
            return;
        }

        var show = compositor.CreateScalarKeyFrameAnimation();
        show.Target = "Opacity";
        show.InsertKeyFrame(0f, 0.4f);
        show.InsertKeyFrame(1f, 1f);
        show.Duration = InDuration;

        var hide = compositor.CreateScalarKeyFrameAnimation();
        hide.Target = "Opacity";
        hide.InsertKeyFrame(1f, 0f);
        hide.Duration = OutDuration;

        ElementCompositionPreview.SetImplicitShowAnimation(overlay, show);
        ElementCompositionPreview.SetImplicitHideAnimation(overlay, hide);

        // L'enfant n'est pas encore pose quand la propriete est lue par le XAML : on attend le chargement.
        overlay.Loaded += OnOverlayLoaded;
    }

    // L'icone grandit legerement a l'apparition.
    private static void OnOverlayLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border { Child: FrameworkElement icon } overlay) return;
        overlay.Loaded -= OnOverlayLoaded;

        void Center() => icon.CenterPoint = new Vector3((float)(icon.ActualWidth / 2), (float)(icon.ActualHeight / 2), 0f);
        void Apply()
        {
            bool visible = overlay.Visibility == Visibility.Visible;
            icon.Scale = visible ? Vector3.One : new Vector3(0.6f, 0.6f, 1f);
        }

        icon.SizeChanged += (s, a) => Center();
        Center();
        Apply();
        if (Animate) icon.ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(150) };
        overlay.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (s, p) => Apply());
    }
}
