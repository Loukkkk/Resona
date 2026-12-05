// ============================================================
//  MainWindow.ThemeIntroTitle.cs  —  Resona
//  Titre anime joue a l'activation des themes Halloween et Noel :
//  halo, lettres animees une par une (relief et lueur), ornement qui se deploie,
//  eclats autour du titre, puis sortie en cascade.
// ============================================================

using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Resona;

public sealed partial class MainWindow
{
    private const double IntroTitleStart = 0.85;   // apparition de la premiere lettre (s)
    private const double IntroTitleExit = 3.75;    // debut de la sortie (s)

    private static void EaseAnim(Storyboard sb, DependencyObject target, string property,
                                 params (double Seconds, double Value, EasingFunctionBase? Ease)[] keys)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        foreach (var (seconds, value, ease) in keys)
        {
            anim.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)),
                Value = value,
                EasingFunction = ease
            });
        }
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, property);
        sb.Children.Add(anim);
    }

    private static LinearGradientBrush IntroGradient(Point start, Point end, params (double Offset, Color Color)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop { Offset = offset, Color = color });
        return brush;
    }

    private void AddThemeIntroTitle(Panel layer, Storyboard sb, string message, bool christmas, double windowWidth)
    {
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        var rnd = new Random(christmas ? 24 : 13);

        // Couleurs : or et rouge profond pour Noel, citrouille et violet nuit pour Halloween.
        Color top = ParseHexColor(christmas ? "#FFF8E1" : "#FFF1A8");
        Color middle = ParseHexColor(christmas ? "#FFD36B" : "#FF8A1F");
        Color bottom = ParseHexColor(christmas ? "#C98A1B" : "#B8320A");
        Color outline = ParseHexColor(christmas ? "#6E0B16" : "#1B0728");
        Color glow = ParseHexColor(christmas ? "#FF3B4E" : "#A855FF");

        var root = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        layer.Children.Add(root);

        // 1) Halo sombre derriere le titre : il reste lisible quel que soit le contenu de la page
        var haloBrush = new RadialGradientBrush();
        haloBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(215, 8, 3, 16) });
        haloBrush.GradientStops.Add(new GradientStop { Offset = 0.55, Color = Color.FromArgb(130, 8, 3, 16) });
        haloBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(0, 8, 3, 16) });
        var halo = new Ellipse
        {
            Width = Math.Min(windowWidth * 0.95, 1100), Height = 380, Fill = haloBrush, Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        root.Children.Add(halo);
        EaseAnim(sb, halo, "Opacity", (0.0, 0.0, null), (0.6, 0.0, null), (1.4, 1.0, easeOut), (IntroTitleExit + 0.2, 1.0, null), (4.5, 0.0, easeIn));

        // 2) Titre : zoom lent sur toute la duree, lettres animees une par une
        var zoom = new CompositeTransform();
        var block = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = zoom, RenderTransformOrigin = new Point(0.5, 0.5)
        };
        root.Children.Add(block);
        EaseAnim(sb, zoom, "ScaleX", (0.0, 1.07, null), (IntroTitleStart, 1.07, null), (4.4, 1.0, null));
        EaseAnim(sb, zoom, "ScaleY", (0.0, 1.07, null), (IntroTitleStart, 1.07, null), (4.4, 1.0, null));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Padding = new Thickness(16, 0, 16, 0) };
        block.Children.Add(new Viewbox
        {
            Child = row, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
            MaxWidth = Math.Min(windowWidth * 0.8, 920), HorizontalAlignment = HorizontalAlignment.Center
        });

        var font = new FontFamily(christmas ? "Gabriola" : "Ink Free");
        double fontSize = christmas ? 116 : 90;
        var fill = IntroGradient(new Point(0, 0.2), new Point(0, 0.85), (0.0, top), (0.5, middle), (1.0, bottom));

        int index = 0;
        foreach (char c in message)
        {
            if (c == ' ')
            {
                row.Children.Add(new Border { Width = fontSize * 0.3 });
                continue;
            }

            var move = new CompositeTransform();
            var letter = new Grid
            {
                Opacity = 0, RenderTransform = move, RenderTransformOrigin = new Point(0.5, 0.6),
                Margin = new Thickness(1.5, 0, 1.5, 0)
            };

            TextBlock Glyph(Brush brush, double dx = 0, double dy = 0, double opacity = 1) => new TextBlock
            {
                Text = c.ToString(), FontFamily = font, FontSize = fontSize, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = brush, Opacity = opacity, IsTextScaleFactorEnabled = false,
                RenderTransform = new TranslateTransform { X = dx, Y = dy }
            };

            // Lueur diffuse, puis contour, puis lettre en degrade, puis reflet.
            var glowBrush = new SolidColorBrush(glow);
            var outlineBrush = new SolidColorBrush(outline);
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                letter.Children.Add(Glyph(glowBrush, Math.Cos(a) * 7, Math.Sin(a) * 7, 0.11));
            }
            letter.Children.Add(Glyph(outlineBrush, 0, 6, 0.9));   // ombre portee
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                letter.Children.Add(Glyph(outlineBrush, Math.Cos(a) * 2.6, Math.Sin(a) * 2.6));
            }
            letter.Children.Add(Glyph(fill));
            var shine = Glyph(new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)), 0, 0, 0);
            letter.Children.Add(shine);
            row.Children.Add(letter);

            double begin = IntroTitleStart + index * 0.06;
            double leave = IntroTitleExit + index * 0.022;

            EaseAnim(sb, letter, "Opacity", (0.0, 0.0, null), (begin, 0.0, null), (begin + 0.22, 1.0, null),
                     (leave, 1.0, null), (leave + 0.38, 0.0, easeIn));

            if (christmas)
            {
                // Chaque lettre descend en se resserrant et se pose avec un leger rebond.
                // Toujours partir PLUS GRAND que la taille finale : le texte est dessine a sa taille de depart, l'agrandir le pixelise.
                var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.9 };
                EaseAnim(sb, move, "TranslateY", (0.0, -70, null), (begin, -70, null), (begin + 0.75, 0, pop),
                         (leave, 0, null), (leave + 0.4, -45, easeIn));
                EaseAnim(sb, move, "ScaleX", (0.0, 1.5, null), (begin, 1.5, null), (begin + 0.65, 1.0, easeOut));
                EaseAnim(sb, move, "ScaleY", (0.0, 1.5, null), (begin, 1.5, null), (begin + 0.65, 1.0, easeOut));
                EaseAnim(sb, move, "Rotation", (0.0, -25, null), (begin, -25, null), (begin + 0.75, 0, easeOut));
            }
            else
            {
                // Chaque lettre tombe, rebondit et reste legerement de travers.
                double tilt = (index % 2 == 0 ? -1 : 1) * (2 + rnd.NextDouble() * 4);
                double spin = (rnd.NextDouble() - 0.5) * 90;
                var bounce = new BounceEase { EasingMode = EasingMode.EaseOut, Bounces = 2, Bounciness = 3 };
                var wobble = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 4 };
                EaseAnim(sb, move, "TranslateY", (0.0, -190, null), (begin, -190, null), (begin + 0.7, 0, bounce),
                         (leave, 0, null), (leave + 0.4, 70, easeIn));
                EaseAnim(sb, move, "ScaleX", (0.0, 1.5, null), (begin, 1.5, null), (begin + 0.35, 1.0, easeOut));
                EaseAnim(sb, move, "ScaleY", (0.0, 1.5, null), (begin, 1.5, null), (begin + 0.35, 1.0, easeOut));
                EaseAnim(sb, move, "Rotation", (0.0, spin, null), (begin, spin, null), (begin + 0.95, tilt, wobble),
                         (leave, tilt, null), (leave + 0.4, tilt * 5, easeIn));
            }

            // Reflet qui parcourt le titre de gauche a droite.
            double flash = 2.45 + index * 0.05;
            EaseAnim(sb, shine, "Opacity", (0.0, 0.0, null), (flash, 0.0, null), (flash + 0.13, 0.85, null), (flash + 0.38, 0.0, null));
            index++;
        }

        // Halloween : tout le titre vacille comme une bougie.
        if (!christmas)
        {
            EaseAnim(sb, block, "Opacity", (0.0, 1.0, null), (2.05, 1.0, null), (2.1, 0.35, null), (2.16, 1.0, null),
                     (2.24, 0.55, null), (2.3, 1.0, null), (3.3, 1.0, null), (3.35, 0.6, null), (3.42, 1.0, null));
        }

        // 3) Ornement : deux traits qui se deploient depuis un losange central
        var ornament = new Grid
        {
            Width = Math.Min(windowWidth * 0.55, 520), Height = 18, Opacity = 0,
            Margin = new Thickness(0, christmas ? -8 : 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center
        };
        var lineScale = new CompositeTransform { ScaleX = 0 };
        Color clear = Color.FromArgb(0, middle.R, middle.G, middle.B);
        ornament.Children.Add(new Rectangle
        {
            Height = 2, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = lineScale, RenderTransformOrigin = new Point(0.5, 0.5),
            Fill = IntroGradient(new Point(0, 0), new Point(1, 0), (0.0, clear), (0.35, middle), (0.46, clear), (0.54, clear), (0.65, middle), (1.0, clear))
        });
        var gemMove = new CompositeTransform { ScaleX = 0, ScaleY = 0, Rotation = 45 };
        ornament.Children.Add(new Rectangle
        {
            Width = 9, Height = 9, Fill = new SolidColorBrush(middle), Stroke = new SolidColorBrush(top), StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = gemMove, RenderTransformOrigin = new Point(0.5, 0.5)
        });
        block.Children.Add(ornament);

        var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.6 };
        EaseAnim(sb, ornament, "Opacity", (0.0, 0.0, null), (1.55, 0.0, null), (1.8, 1.0, null), (IntroTitleExit, 1.0, null), (IntroTitleExit + 0.45, 0.0, easeIn));
        EaseAnim(sb, lineScale, "ScaleX", (0.0, 0.0, null), (1.65, 0.0, null), (2.45, 1.0, easeOut), (IntroTitleExit, 1.0, null), (IntroTitleExit + 0.45, 0.0, easeIn));
        EaseAnim(sb, gemMove, "ScaleX", (0.0, 0.0, null), (1.55, 0.0, null), (2.05, 1.0, spring));
        EaseAnim(sb, gemMove, "ScaleY", (0.0, 0.0, null), (1.55, 0.0, null), (2.05, 1.0, spring));
        EaseAnim(sb, gemMove, "Rotation", (0.0, 45, null), (1.55, 45, null), (4.3, 405, new SineEase { EasingMode = EasingMode.EaseOut }));

        // 4) Eclats autour du titre : etoiles scintillantes (Noel) ou braises qui montent (Halloween)
        double spreadX = Math.Min(windowWidth * 0.42, 470);
        for (int i = 0; i < 18; i++)
        {
            var move = new CompositeTransform
            {
                TranslateX = (rnd.NextDouble() * 2 - 1) * spreadX,
                TranslateY = christmas ? (rnd.NextDouble() * 2 - 1) * 120 : 30 + rnd.NextDouble() * 80
            };
            FrameworkElement spark;
            if (christmas)
            {
                spark = MakeSparkle(10 + rnd.NextDouble() * 18, i % 3 == 0 ? "#FFFFFF" : "#FFE08A");
            }
            else
            {
                double d = 3 + rnd.NextDouble() * 5;
                spark = new Ellipse { Width = d, Height = d, Fill = new SolidColorBrush(i % 3 == 0 ? top : middle) };
            }
            spark.HorizontalAlignment = HorizontalAlignment.Center;
            spark.VerticalAlignment = VerticalAlignment.Center;
            spark.Margin = new Thickness(0);
            spark.Opacity = 0;
            spark.RenderTransform = move;
            spark.RenderTransformOrigin = new Point(0.5, 0.5);
            root.Children.Add(spark);

            double begin = 1.3 + rnd.NextDouble() * 2.1;
            double life = 0.7 + rnd.NextDouble() * 0.5;
            EaseAnim(sb, spark, "Opacity", (0.0, 0.0, null), (begin, 0.0, null), (begin + life * 0.35, 1.0, easeOut), (begin + life, 0.0, easeIn));
            if (christmas)
            {
                EaseAnim(sb, move, "ScaleX", (0.0, 1.0, null), (begin + life * 0.4, 1.0, null), (begin + life, 0.3, easeIn));
                EaseAnim(sb, move, "ScaleY", (0.0, 1.0, null), (begin + life * 0.4, 1.0, null), (begin + life, 0.3, easeIn));
                EaseAnim(sb, move, "Rotation", (0.0, 0, null), (begin, 0, null), (begin + life, 90, null));
            }
            else
            {
                double fromY = move.TranslateY;
                EaseAnim(sb, move, "TranslateY", (0.0, fromY, null), (begin, fromY, null), (begin + life, fromY - 120 - rnd.NextDouble() * 80, easeOut));
            }
        }
    }
}
