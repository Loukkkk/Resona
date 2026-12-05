using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Resona.Services;

namespace Resona;

/// <summary>
/// Apparition de la barre du lecteur, animee directement sur le compositeur (et non par un Storyboard XAML) : a la fin du Storyboard,
/// XAML reprenait la main sur la barre, moment auquel la cover du lecteur disparaissait une image. Ici, rien ne se passe cote XAML
/// quand l'animation se termine.
/// </summary>
public sealed partial class MainWindow
{
    private void AnimatePlayerBarEntrance(bool slideGradient)
    {
        try
        {
            SlideUpOnCompositor(PlayerBar, 106f);   // hauteur de la barre : elle part entierement sous l'ecran

            Visual bar = ElementCompositionPreview.GetElementVisual(PlayerBar);
            Compositor compositor = bar.Compositor;
            ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f)));
            fade.Duration = TimeSpan.FromMilliseconds(420);
            bar.StartAnimation("Opacity", fade);

            // Le degrade qui deborde monte avec la barre, sans animation d'opacite (sa limite haute apparaitrait).
            if (slideGradient) SlideUpOnCompositor(PlayerGradientOverflow, 320f);
        }
        catch (Exception ex)
        {
            // Cosmetique : la barre est deja visible a sa place finale.
            LogService.Write("PlayerBar", ex, "animation d'apparition");
        }
    }

    private static void SlideUpOnCompositor(UIElement element, float fromY)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        Visual visual = ElementCompositionPreview.GetElementVisual(element);
        Compositor compositor = visual.Compositor;
        ScalarKeyFrameAnimation slide = compositor.CreateScalarKeyFrameAnimation();
        slide.InsertKeyFrame(0f, fromY);
        slide.InsertKeyFrame(1f, 0f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f)));
        slide.Duration = TimeSpan.FromMilliseconds(650);
        visual.Properties.InsertVector3("Translation", new Vector3(0f, fromY, 0f));
        visual.StartAnimation("Translation.Y", slide);
    }
}
