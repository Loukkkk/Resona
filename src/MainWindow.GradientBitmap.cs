// ============================================================
//  MainWindow.GradientBitmap.cs  —  Resona
//  Degrade du lecteur genere en BITMAP avec tramage : le bruit est ajoute AVANT l'arrondi sur 8 bits, ce qui transforme
//  les paliers visibles ("bandes") d'un degrade sombre en melange de deux nuances voisines, invisible a l'oeil.
//
//  Mode "barre seule"  : le fond de PlayerBar devient un ImageBrush (le code existant le restaure tel quel en sortie du mode grosse cover).
//  Mode "debordement"  : une image (degrade horizontal + fondu vertical, fusionnes) est posee dans PlayerGradientOverflow.
//  Changement de son   : interpolation de la couleur (barre seule) / fondu enchaine (debordement).
//  Redimensionnement   : pendant l'etirement de la fenetre, une version basse resolution (sans bruit, tres legere) suit en temps reel ;
//                        le bitmap complet n'est recalcule qu'une fois l'etirement termine (ResizeSettleDelayMs).
// ============================================================

using System;
using System.Runtime.InteropServices.WindowsRuntime;   // PixelBuffer.AsStream()
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Resona.Converters;
using Resona.Helpers;
using Resona.Models;
using Resona.Services;
using Resona.Views;
using Windows.UI;

namespace Resona;

public sealed partial class MainWindow
{
    // Delai sans nouvel evenement de redimensionnement avant de recalculer le bitmap complet.
    private const int ResizeSettleDelayMs = 250;
    // Taille maximale de l'apercu basse resolution affiche pendant le redimensionnement.
    private const int PreviewMaxWidth = 320;
    private const int PreviewMaxHeight = 160;

    private enum GradientBitmapMode { None, Bar, Overflow }

    private readonly record struct OverflowGeometry(double W, double HDip, double Y0, double Num, double Num2, double Num3, double Scale);

    private GradientBitmapMode _gbMode = GradientBitmapMode.None;
    private bool _gbInitDone;
    private Color _gbEnd;                 // couleur de fin du degrade (surface du theme)
    private Color _gbOverflowStart;       // couleur de debut (cover assombrie) en mode debordement
    private DispatcherQueueTimer? _gbResizeTimer;

    // ---- Barre seule ----
    private ImageBrush? _gbBarBrush;
    private WriteableBitmap? _gbBarBitmap;
    private byte[]? _gbBarBuffer;
    private bool _gbBarHasColor;
    private Color _gbBarCurrent;          // couleur de debut actuellement affichee (pendant l'interpolation)
    private Color _gbTweenFrom, _gbTweenTo;
    private long _gbTweenStartTicks;
    private DispatcherQueueTimer? _gbTweenTimer;

    // ---- Debordement ----
    private Image? _gbOvBack;             // image affichee (stable)
    private Image? _gbOvFront;            // nouvelle image, qui apparait en fondu par-dessus
    private Storyboard? _gbOvStoryboard;
    private int _gbOvSerial;              // invalide les generations en cours
    private WriteableBitmap? _gbPreviewBmp;
    private byte[]? _gbPreviewBuf;

    /// <summary>Appele a la fin de ApplyPlayerBarColor.</summary>
    private void UpdateDitheredGradient(Color themeSurface)
    {
        try
        {
            var s = App.Settings.Current;
            bool solid = s.Backdrop.IsSolidLike();
            bool inner = s.PlayerGradientEnabled;
            bool overflow = s.PlayerGradientOverflowEnabled && solid && inner;
            bool barGradient = solid && inner && !overflow;
            Color start = Darken(_lastComputedAvgColor, 0.4);
            EnsureGradientBitmapLayers();

            if (overflow)
            {
                LeaveBarGradientMode();
                _gbMode = GradientBitmapMode.Overflow;
                _gbOverflowStart = start;
                _gbEnd = themeSurface;
                if (_gbOvBack != null) _gbOvBack.Visibility = Visibility.Visible;
                if (_gbOvFront != null) _gbOvFront.Visibility = Visibility.Visible;
                BuildOverflowGradient(fade: true);
            }
            else if (barGradient)
            {
                LeaveOverflowGradientMode();
                _gbMode = GradientBitmapMode.Bar;
                bool endChanged = _gbEnd != themeSurface;
                _gbEnd = themeSurface;
                if (!_gbBarHasColor)
                {
                    _gbBarHasColor = true;
                    _gbBarCurrent = start;
                    _gbTweenTo = start;
                    RenderBarGradient();
                }
                else if (start != _gbTweenTo)
                {
                    _gbTweenFrom = _gbBarCurrent;
                    _gbTweenTo = start;
                    _gbTweenStartTicks = Environment.TickCount64;
                    StartGradientTween();
                }
                else if (endChanged)
                {
                    RenderBarGradient();
                }
                ApplyBarBrush();
            }
            else
            {
                LeaveBarGradientMode();
                LeaveOverflowGradientMode();
                _gbMode = GradientBitmapMode.None;
            }
        }
        catch
        {
            // Cosmetique : en cas de souci, la barre garde son fond uni.
        }
    }

    // Taille inconnue (barre pas encore affichee) : _gbBarBitmap est null, le fond uni pose par ApplyPlayerBarColor reste en place.
    private void ApplyBarBrush()
    {
        if (_gbBarBitmap == null || _gbBarBrush == null) return;
        _playerBarIdleBackground = _gbBarBrush;
        if (!_isNowPlayingModeActive) ((Panel)PlayerBar).Background = _gbBarBrush;
    }

    private void EnsureGradientBitmapLayers()
    {
        if (_gbInitDone) return;
        _gbInitDone = true;

        _gbBarBrush = new ImageBrush { Stretch = Stretch.Fill };

        _gbOvBack = MakeGradientImage();
        _gbOvBack.Opacity = 1.0;   // image de base : toujours visible (seule l'image "front" apparait en fondu)
        _gbOvFront = MakeGradientImage();
        PlayerGradientOverflow.Children.Add(_gbOvBack);
        PlayerGradientOverflow.Children.Add(_gbOvFront);

        _gbResizeTimer = ((Window)this).DispatcherQueue.CreateTimer();
        _gbResizeTimer.Interval = TimeSpan.FromMilliseconds(ResizeSettleDelayMs);
        _gbResizeTimer.IsRepeating = false;
        _gbResizeTimer.Tick += (s, e) =>
        {
            _gbResizeTimer?.Stop();
            RebuildGradientBitmaps();
        };
        RootGrid.SizeChanged += (s, e) =>
        {
            // Pendant l'etirement : apercu basse resolution (tres leger), le bitmap complet attend la fin.
            if (_gbMode == GradientBitmapMode.Overflow) RenderOverflowPreview();
            ScheduleGradientRebuild();
        };
        PlayerBar.SizeChanged += (s, e) => ScheduleGradientRebuild();
    }

    private static Image MakeGradientImage() => new Image
    {
        Stretch = Stretch.Fill,
        VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        IsHitTestVisible = false,
        Opacity = 0.0,
        Visibility = Visibility.Collapsed
    };

    private void ScheduleGradientRebuild()
    {
        if (_gbMode == GradientBitmapMode.None || _gbResizeTimer == null) return;
        _gbResizeTimer.Stop();
        _gbResizeTimer.Start();
    }

    private void RebuildGradientBitmaps()
    {
        try
        {
            if (_gbMode == GradientBitmapMode.Bar && _gbBarHasColor)
            {
                RenderBarGradient();
                ApplyBarBrush();
            }
            else if (_gbMode == GradientBitmapMode.Overflow)
            {
                BuildOverflowGradient(fade: false);
            }
        }
        catch
        {
        }
    }

    private void LeaveBarGradientMode()
    {
        _gbTweenTimer?.Stop();
        _gbBarHasColor = false;
    }

    private void LeaveOverflowGradientMode()
    {
        _gbOvSerial++;   // abandonne une generation en cours
        try { _gbOvStoryboard?.Stop(); } catch { }
        _gbOvStoryboard = null;
        if (_gbOvBack != null) { _gbOvBack.Source = null; _gbOvBack.Visibility = Visibility.Collapsed; }
        if (_gbOvFront != null) { _gbOvFront.Source = null; _gbOvFront.Opacity = 0.0; _gbOvFront.Visibility = Visibility.Collapsed; }
    }

    // ============================================================
    //  Barre seule
    // ============================================================

    private void RenderBarGradient()
    {
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        double wDip = RootGrid.ActualWidth > 0.0 ? RootGrid.ActualWidth : PlayerBar.ActualWidth;
        double hDip = PlayerBar.ActualHeight > 0.0 ? PlayerBar.ActualHeight : 88.0;
        int w = (int)Math.Ceiling(wDip * scale);
        int h = (int)Math.Ceiling(hDip * scale);
        if (w <= 0 || h <= 0) return;

        Color a = _gbBarCurrent, b = _gbEnd;
        var colR = new double[w];
        var colG = new double[w];
        var colB = new double[w];
        for (int x = 0; x < w; x++)
        {
            double u = (x + 0.5) / w;   // degrade de 0 a 1 sur toute la largeur
            colR[x] = a.R + (b.R - a.R) * u;
            colG[x] = a.G + (b.G - a.G) * u;
            colB[x] = a.B + (b.B - a.B) * u;
        }
        var rowBg = new double[h];      // poids de la couleur de fond : 0 partout
        var rowAlpha = new double[h];
        Array.Fill(rowAlpha, 1.0);

        int len = w * h * 4;
        if (_gbBarBuffer == null || _gbBarBuffer.Length != len) _gbBarBuffer = new byte[len];
        FillDitheredPixels(_gbBarBuffer, w, h, colR, colG, colB, rowBg, rowAlpha, 0.0, 0.0, 0.0, 0x9E3779B9u, dither: true);
        WriteGradientBitmap(ref _gbBarBitmap, _gbBarBuffer, w, h);
        if (_gbBarBrush != null) _gbBarBrush.ImageSource = _gbBarBitmap;
    }

    private void StartGradientTween()
    {
        if (_gbTweenTimer == null)
        {
            _gbTweenTimer = ((Window)this).DispatcherQueue.CreateTimer();
            _gbTweenTimer.Interval = TimeSpan.FromMilliseconds(16);
            _gbTweenTimer.IsRepeating = true;
            _gbTweenTimer.Tick += (s, e) => GradientTweenTick();
        }
        if (!_gbTweenTimer.IsRunning) _gbTweenTimer.Start();
    }

    private void GradientTweenTick()
    {
        try
        {
            if (_gbMode != GradientBitmapMode.Bar) { _gbTweenTimer?.Stop(); return; }
            double t = Math.Clamp((Environment.TickCount64 - _gbTweenStartTicks) / 400.0, 0.0, 1.0);
            double e = 1.0 - Math.Pow(1.0 - t, 3.0);   // ease-out
            _gbBarCurrent = Color.FromArgb(byte.MaxValue,
                (byte)Math.Round(_gbTweenFrom.R + (_gbTweenTo.R - _gbTweenFrom.R) * e),
                (byte)Math.Round(_gbTweenFrom.G + (_gbTweenTo.G - _gbTweenFrom.G) * e),
                (byte)Math.Round(_gbTweenFrom.B + (_gbTweenTo.B - _gbTweenFrom.B) * e));
            RenderBarGradient();
            if (t >= 1.0) _gbTweenTimer?.Stop();
        }
        catch
        {
            _gbTweenTimer?.Stop();
        }
    }

    // ============================================================
    //  Debordement : degrade horizontal + fondu vertical (couleur de fond) fusionnes dans une seule image
    // ============================================================

    // Memes calculs que l'ancien fondu : le fond est opaque en Num (haut de la couche de couleur), la rampe
    // transparent -> fond commence en Num2, et le fond redevient transparent en Num3.
    private bool TryGetOverflowGeometry(out OverflowGeometry g)
    {
        g = default;
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        double W = RootGrid.ActualWidth;
        double H = RootGrid.ActualHeight > 0.0 ? RootGrid.ActualHeight : ((Window)this).Bounds.Height;
        if (W <= 0.0 || H <= 0.0) return false;

        double playerH = PlayerBar.ActualHeight > 0.0 ? PlayerBar.ActualHeight : 88.0;
        double fadeH = Math.Min(H * 0.6, 800.0);
        double num = H - playerH - fadeH;
        double num2 = Math.Max(0.0, num - 150.0);
        double num3 = num + fadeH * 0.4;
        g = new OverflowGeometry(W, H - num2, num2, num, num2, num3, scale);
        return true;
    }

    private static Color OverflowBackgroundColor() =>
        ((SolidColorBrush)Application.Current.Resources["AppDeepBackgroundBrush"]).Color;

    // Genere le bitmap complet (avec bruit) hors du thread interface, puis l'affiche (fondu enchaine si fade).
    private void BuildOverflowGradient(bool fade)
    {
        if (_gbOvBack == null || _gbOvFront == null) return;
        if (!TryGetOverflowGeometry(out OverflowGeometry g)) return;

        int w = (int)Math.Ceiling(g.W * g.Scale);
        int h = (int)Math.Ceiling(g.HDip * g.Scale);
        if (w <= 0 || h <= 0) return;

        Color bg = OverflowBackgroundColor();
        Color start = _gbOverflowStart, end = _gbEnd;
        double hDip = g.HDip;
        int serial = ++_gbOvSerial;

        Task.Run(() =>
        {
            byte[] px;
            try
            {
                px = new byte[w * h * 4];
                BuildOverflowPixels(px, w, h, g, start, end, bg, dither: true);
            }
            catch
            {
                return;
            }

            ((Window)this).DispatcherQueue.TryEnqueue((DispatcherQueueHandler)(() =>
            {
                try
                {
                    if (serial != _gbOvSerial || _gbMode != GradientBitmapMode.Overflow) return;
                    ApplyOverflowBitmap(px, w, h, hDip, fade);
                }
                catch
                {
                }
            }));
        });
    }

    // Apercu pendant le redimensionnement : petit bitmap sans bruit, etire par le systeme (bilineaire = lisse). Quelques dizaines de milliers de pixels.
    private void RenderOverflowPreview()
    {
        try
        {
            if (_gbOvBack == null || _gbOvFront == null) return;
            if (!TryGetOverflowGeometry(out OverflowGeometry g)) return;

            int wHi = (int)Math.Ceiling(g.W * g.Scale);
            int hHi = (int)Math.Ceiling(g.HDip * g.Scale);
            int w = Math.Min(wHi, PreviewMaxWidth);
            int h = Math.Min(hHi, PreviewMaxHeight);
            if (w <= 0 || h <= 0) return;

            _gbOvSerial++;   // un bitmap complet encore en calcul serait deja perime
            try { _gbOvStoryboard?.Stop(); } catch { }
            _gbOvStoryboard = null;

            int len = w * h * 4;
            if (_gbPreviewBuf == null || _gbPreviewBuf.Length != len) _gbPreviewBuf = new byte[len];
            BuildOverflowPixels(_gbPreviewBuf, w, h, g, _gbOverflowStart, _gbEnd, OverflowBackgroundColor(), dither: false);
            WriteGradientBitmap(ref _gbPreviewBmp, _gbPreviewBuf, w, h);

            _gbOvBack.Height = g.HDip;
            _gbOvFront.Height = g.HDip;
            _gbOvFront.Source = null;
            _gbOvFront.Opacity = 0.0;
            _gbOvBack.Source = _gbPreviewBmp;
        }
        catch
        {
        }
    }

    private void ApplyOverflowBitmap(byte[] px, int w, int h, double hDip, bool fade)
    {
        if (_gbOvBack == null || _gbOvFront == null) return;
        WriteableBitmap? bmp = null;
        WriteGradientBitmap(ref bmp, px, w, h);

        _gbOvBack.Height = hDip;
        _gbOvFront.Height = hDip;

        bool wasFading = _gbOvStoryboard != null;
        if (wasFading)
        {
            // Nouveau changement pendant un fondu : l'image qui apparaissait devient l'image de base.
            _gbOvBack.Source = _gbOvFront.Source;
            try { _gbOvStoryboard!.Stop(); } catch { }
            _gbOvStoryboard = null;
        }

        if (!fade || _gbOvBack.Source == null)
        {
            // Premiere image, ou fin d'un redimensionnement : remplacement immediat.
            _gbOvBack.Source = bmp;
            _gbOvFront.Source = null;
            _gbOvFront.Opacity = 0.0;
        }
        else
        {
            _gbOvFront.Source = bmp;
            _gbOvFront.Opacity = 0.0;
            var anim = new DoubleAnimation { From = 0.0, To = 1.0, Duration = TimeSpan.FromMilliseconds(450) };
            Storyboard.SetTarget(anim, _gbOvFront);
            Storyboard.SetTargetProperty(anim, "Opacity");
            var sb = new Storyboard();
            sb.Children.Add(anim);
            sb.Completed += (s, e) =>
            {
                if (!ReferenceEquals(sb, _gbOvStoryboard) || _gbOvBack == null || _gbOvFront == null) return;
                _gbOvBack.Source = _gbOvFront.Source;   // meme contenu : aucun saut visible
                try { sb.Stop(); } catch { }
                _gbOvFront.Opacity = 0.0;
                _gbOvStoryboard = null;
            };
            _gbOvStoryboard = sb;
            sb.Begin();
        }
    }

    // Remplit px (BGRA premultiplie, w x h) pour le mode debordement ; les lignes sont placees d'apres la geometrie en DIP,
    // donc la meme fonction sert pour le bitmap complet et pour l'apercu basse resolution.
    private static void BuildOverflowPixels(byte[] px, int w, int h, OverflowGeometry g, Color start, Color end, Color bg, bool dither)
    {
        var colR = new double[w];
        var colG = new double[w];
        var colB = new double[w];
        for (int x = 0; x < w; x++)
        {
            double u = (x + 0.5) / w;
            double t = Math.Min(1.0, u / 0.5);   // degrade de 0 a 0.5, puis couleur de surface
            colR[x] = start.R + (end.R - start.R) * t;
            colG[x] = start.G + (end.G - start.G) * t;
            colB[x] = start.B + (end.B - start.B) * t;
        }
        var rowBg = new double[h];
        var rowAlpha = new double[h];
        for (int py = 0; py < h; py++)
        {
            double yDip = g.Y0 + (py + 0.5) / h * g.HDip;
            if (yDip < g.Num)
            {
                // Rampe : couleur de fond de plus en plus opaque au-dessus de la couche de couleur.
                rowBg[py] = 1.0;
                rowAlpha[py] = (g.Num - g.Num2) > 0.5 ? Math.Clamp((yDip - g.Num2) / (g.Num - g.Num2), 0.0, 1.0) : 1.0;
            }
            else
            {
                // Couche de couleur, recouverte par le fondu de la couleur de fond (opaque en haut, transparent plus bas).
                double f = yDip < g.Num3 ? 1.0 - (yDip - g.Num) / (g.Num3 - g.Num) : 0.0;
                rowBg[py] = Math.Clamp(f, 0.0, 1.0);
                rowAlpha[py] = 1.0;
            }
        }
        FillDitheredPixels(px, w, h, colR, colG, colB, rowBg, rowAlpha, bg.R, bg.G, bg.B, 0x6D2B79F5u, dither);
    }

    // ============================================================
    //  Generation des pixels (tramage)
    // ============================================================

    private static void WriteGradientBitmap(ref WriteableBitmap? bmp, byte[] px, int w, int h)
    {
        if (bmp == null || bmp.PixelWidth != w || bmp.PixelHeight != h) bmp = new WriteableBitmap(w, h);
        using (var stream = bmp.PixelBuffer.AsStream())
        {
            stream.Position = 0;
            stream.Write(px, 0, w * h * 4);
        }
        bmp.Invalidate();
    }

    // Pixel (x, y) = couleur de colonne (col*) melangee a la couleur de fond (bg*) selon rowBg[y], avec l'opacite rowAlpha[y].
    // Avec dither : bruit triangulaire (+-1 niveau, identique sur R, G et B pour rester neutre) ajoute AVANT l'arrondi, ce qui casse les bandes.
    // Sortie BGRA premultipliee. Graine fixe : meme grain a chaque generation (pas de scintillement).
    private static void FillDitheredPixels(byte[] px, int w, int h,
        double[] colR, double[] colG, double[] colB, double[] rowBg, double[] rowAlpha,
        double bgR, double bgG, double bgB, uint seed, bool dither)
    {
        uint s = seed == 0 ? 1u : seed;
        int i = 0;
        for (int y = 0; y < h; y++)
        {
            double fb = rowBg[y];
            double inv = 1.0 - fb;
            double a = rowAlpha[y];
            double a255 = a * 255.0;
            double bgRw = bgR * fb, bgGw = bgG * fb, bgBw = bgB * fb;
            for (int x = 0; x < w; x++)
            {
                double n = 0.0;
                if (dither)
                {
                    s ^= s << 13; s ^= s >> 17; s ^= s << 5;   // xorshift32
                    n = ((s & 0xFFFFu) + (s >> 16)) / 65536.0 - 1.0;   // somme de deux uniformes : triangulaire dans ]-1 ; 1[
                }

                int a8 = (int)Math.Clamp(a255 + n + 0.5, 0.0, 255.0);
                double max = a8;
                int r = (int)Math.Clamp((colR[x] * inv + bgRw) * a + n + 0.5, 0.0, max);
                int g = (int)Math.Clamp((colG[x] * inv + bgGw) * a + n + 0.5, 0.0, max);
                int b = (int)Math.Clamp((colB[x] * inv + bgBw) * a + n + 0.5, 0.0, max);
                px[i] = (byte)b;
                px[i + 1] = (byte)g;
                px[i + 2] = (byte)r;
                px[i + 3] = (byte)a8;
                i += 4;
            }
        }
    }
}
