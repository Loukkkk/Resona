using System;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Resona.Helpers;

/// <summary>
/// Recadrage d'une pochette importee depuis un fichier : si l'image n'est pas carree (cover large type miniature, image haute...), une fenetre
/// montre l'image entiere avec un cadre carre deplacable (et zoomable) pour choisir la zone conservee. Une image carree est utilisee telle quelle.
/// </summary>
public static class CoverCropper
{
    private const double StageW = 460.0;
    private const double StageH = 320.0;
    private const double SquareTolerance = 0.02;   // en dessous de 2 % d'ecart entre largeur et hauteur, l'image est consideree carree
    private const int MaxOutput = 1500;            // cote maximal de la pochette recadree (pixels)

    private static bool Fr => Resona.Models.Strings.Current.IsFr;

    /// <summary>
    /// Renvoie le chemin de l'image a utiliser : l'originale (image carree, "sans recadrer", ou impossible a lire), ou une copie recadree en JPEG
    /// dans le dossier temporaire. Renvoie null si l'utilisateur annule.
    /// Avec <paramref name="flyoutAnchor"/>, le recadrage s'ouvre dans une bulle ancree a cet element (necessaire quand une fenetre de dialogue est deja
    /// ouverte : WinUI n'en accepte qu'une a la fois) ; sinon dans une fenetre de dialogue.
    /// </summary>
    public static async Task<string?> PickAreaAsync(string path, XamlRoot xamlRoot, FrameworkElement? flyoutAnchor = null)
    {
        uint srcW, srcH;
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenReadAsync();
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            srcW = decoder.PixelWidth;
            srcH = decoder.PixelHeight;
        }
        catch (Exception ex)
        {
            try { Resona.Services.LogService.Write("Cover", ex, "lecture des dimensions de " + path); } catch { }
            return path;   // format non lisible ici (ex. webp sans codec) : on garde le comportement habituel
        }
        int w = (int)srcW, h = (int)srcH;
        if (w <= 0 || h <= 0 || Math.Abs(w - h) <= SquareTolerance * Math.Max(w, h)) return path;

        FrameworkElement editor = BuildEditor(path, w, h, out Func<Task<string>> crop);

        if (flyoutAnchor != null)
        {
            var tcs = new TaskCompletionSource<string?>();
            bool decided = false;

            var flyout = new Flyout();
            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12.0)));
            flyout.FlyoutPresenterStyle = style;

            var ok = new Button { Content = Fr ? "Valider" : "Apply" };
            if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var accent) && accent is Style accentStyle) ok.Style = accentStyle;
            var asIs = new Button { Content = Fr ? "Sans recadrer" : "Use as is" };
            var cancel = new Button { Content = Fr ? "Annuler" : "Cancel" };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(cancel);
            buttons.Children.Add(asIs);
            buttons.Children.Add(ok);

            ok.Click += async (s, e) =>
            {
                if (decided) return;
                decided = true;
                string result;
                try { result = await crop(); }
                catch (Exception ex)
                {
                    try { Resona.Services.LogService.Write("Cover", ex, "recadrage de " + path); } catch { }
                    result = path;
                }
                tcs.TrySetResult(result);
                flyout.Hide();
            };
            asIs.Click += (s, e) => { if (decided) return; decided = true; tcs.TrySetResult(path); flyout.Hide(); };
            cancel.Click += (s, e) => { if (decided) return; decided = true; tcs.TrySetResult(null); flyout.Hide(); };
            flyout.Closed += (s, e) => { if (!decided) { decided = true; tcs.TrySetResult(null); } };

            var content = new StackPanel { Spacing = 12.0 };
            content.Children.Add(editor);
            content.Children.Add(buttons);
            flyout.Content = content;
            flyout.ShowAt(flyoutAnchor);
            return await tcs.Task;
        }

        var dialog = new ContentDialog
        {
            Title = Fr ? "Recadrer la pochette" : "Crop cover",
            Content = editor,
            PrimaryButtonText = Fr ? "Valider" : "Apply",
            SecondaryButtonText = Fr ? "Sans recadrer" : "Use as is",
            CloseButtonText = Fr ? "Annuler" : "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot
        };
        ContentDialogResult dr = await dialog.ShowAsync();
        if (dr == ContentDialogResult.Secondary) return path;
        if (dr != ContentDialogResult.Primary) return null;
        try { return await crop(); }
        catch (Exception ex)
        {
            try { Resona.Services.LogService.Write("Cover", ex, "recadrage de " + path); } catch { }
            return path;
        }
    }

    private static FrameworkElement BuildEditor(string path, int w, int h, out Func<Task<string>> crop)
    {
        double fit = Math.Min(StageW / w, StageH / h);                     // facteur image -> ecran (image entiere visible)
        double dispW = w * fit, dispH = h * fit;
        double imgLeft = (StageW - dispW) / 2.0, imgTop = (StageH - dispH) / 2.0;

        double zoom = 1.0;
        double side = Math.Min(w, h);                                      // cote du cadre, en pixels de l'image
        double sx = (w - side) / 2.0, sy = (h - side) / 2.0;               // coin haut gauche du cadre, en pixels de l'image

        var stage = new Canvas
        {
            Width = StageW,
            Height = StageH,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 20, 20, 24)),
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, StageW, StageH) },
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var bmp = new BitmapImage { DecodePixelWidth = (int)Math.Max(1.0, Math.Min(w, dispW * 2.0)) };
        bmp.UriSource = new Uri(path);
        var image = new Image { Source = bmp, Width = dispW, Height = dispH, Stretch = Stretch.Fill, IsHitTestVisible = false };
        Canvas.SetLeft(image, imgLeft);
        Canvas.SetTop(image, imgTop);
        stage.Children.Add(image);

        // Zone hors cadre assombrie : l'image entiere moins le cadre (remplissage pair/impair).
        var outer = new RectangleGeometry { Rect = new Rect(imgLeft, imgTop, dispW, dispH) };
        var inner = new RectangleGeometry();
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(outer);
        group.Children.Add(inner);
        stage.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = group,
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 0, 0, 0)),
            IsHitTestVisible = false
        });
        var frame = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(Colors.White),
            StrokeThickness = 2.0,
            IsHitTestVisible = false
        };
        stage.Children.Add(frame);

        void Layout()
        {
            side = Math.Min(w, h) / zoom;
            sx = Math.Clamp(sx, 0.0, w - side);
            sy = Math.Clamp(sy, 0.0, h - side);
            double fx = imgLeft + sx * fit, fy = imgTop + sy * fit, fs = side * fit;
            inner.Rect = new Rect(fx, fy, fs, fs);
            frame.Width = fs;
            frame.Height = fs;
            Canvas.SetLeft(frame, fx);
            Canvas.SetTop(frame, fy);
        }
        Layout();

        var zoomSlider = new Slider { Minimum = 1.0, Maximum = 4.0, StepFrequency = 0.05, Value = 1.0, Width = StageW - 90.0 };
        zoomSlider.ValueChanged += (s, e) =>
        {
            double cx = sx + side / 2.0, cy = sy + side / 2.0;   // le zoom garde le centre du cadre
            zoom = e.NewValue;
            double ns = Math.Min(w, h) / zoom;
            sx = cx - ns / 2.0;
            sy = cy - ns / 2.0;
            Layout();
        };

        // Deplacement du cadre : on le prend ou on veut ; cliquer en dehors le recentre sur le pointeur.
        bool dragging = false;
        double grabX = 0.0, grabY = 0.0;
        void MoveTo(Point p)
        {
            sx = (p.X - grabX - imgLeft) / fit;
            sy = (p.Y - grabY - imgTop) / fit;
            Layout();
        }
        stage.PointerPressed += (s, e) =>
        {
            Point p = e.GetCurrentPoint(stage).Position;
            double fx = imgLeft + sx * fit, fy = imgTop + sy * fit, fs = side * fit;
            bool inside = p.X >= fx && p.X <= fx + fs && p.Y >= fy && p.Y <= fy + fs;
            grabX = inside ? p.X - fx : fs / 2.0;
            grabY = inside ? p.Y - fy : fs / 2.0;
            dragging = true;
            stage.CapturePointer(e.Pointer);
            MoveTo(p);
            e.Handled = true;
        };
        stage.PointerMoved += (s, e) => { if (dragging) MoveTo(e.GetCurrentPoint(stage).Position); };
        stage.PointerReleased += (s, e) => { dragging = false; stage.ReleasePointerCapture(e.Pointer); };
        stage.PointerCaptureLost += (s, e) => { dragging = false; };
        stage.PointerWheelChanged += (s, e) =>
        {
            int delta = e.GetCurrentPoint(stage).Properties.MouseWheelDelta;
            zoomSlider.Value = Math.Clamp(zoomSlider.Value + (delta > 0 ? 0.15 : -0.15), 1.0, 4.0);
            e.Handled = true;
        };

        var hint = new TextBlock
        {
            Text = Fr
                ? "Glisse le cadre pour choisir la zone de la pochette qui sera affichée (molette ou curseur pour zoomer)."
                : "Drag the frame to choose which part of the cover is shown (wheel or slider to zoom).",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.8,
            FontSize = 12.0
        };
        var zoomRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8.0, HorizontalAlignment = HorizontalAlignment.Center };
        zoomRow.Children.Add(new TextBlock { Text = "Zoom", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.8 });
        zoomRow.Children.Add(zoomSlider);

        var panel = new StackPanel { Spacing = 10.0, Width = StageW };
        panel.Children.Add(hint);
        panel.Children.Add(stage);
        panel.Children.Add(zoomRow);

        crop = async () =>
        {
            int iside = (int)Math.Round(side);
            int ix = (int)Math.Round(sx), iy = (int)Math.Round(sy);
            iside = Math.Max(1, Math.Min(iside, Math.Min(w - ix, h - iy)));
            return await CropToFileAsync(path, ix, iy, iside);
        };
        return panel;
    }

    /// <summary>Decoupe le carre (ix, iy, cote) de l'image et l'enregistre en JPEG dans le dossier temporaire (reduit a 1500 pixels de cote au maximum).</summary>
    private static async Task<string> CropToFileAsync(string path, int ix, int iy, int iside)
    {
        StorageFile file = await StorageFile.GetFileFromPathAsync(path);
        using IRandomAccessStream src = await file.OpenReadAsync();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(src);

        int outSide = Math.Min(iside, MaxOutput);
        double k = (double)outSide / iside;
        var transform = new BitmapTransform();
        uint scaledW = decoder.PixelWidth, scaledH = decoder.PixelHeight;
        if (outSide < iside)
        {
            scaledW = (uint)Math.Max(1.0, Math.Round(decoder.PixelWidth * k));
            scaledH = (uint)Math.Max(1.0, Math.Round(decoder.PixelHeight * k));
            transform.ScaledWidth = scaledW;
            transform.ScaledHeight = scaledH;
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        // Le recadrage (Bounds) s'applique apres la mise a l'echelle : coordonnees en pixels de l'image reduite.
        outSide = (int)Math.Min((uint)outSide, Math.Min(scaledW, scaledH));
        int bx = Math.Clamp((int)Math.Round(ix * k), 0, (int)scaledW - outSide);
        int by = Math.Clamp((int)Math.Round(iy * k), 0, (int)scaledH - outSide);
        transform.Bounds = new BitmapBounds { X = (uint)bx, Y = (uint)by, Width = (uint)outSide, Height = (uint)outSide };

        PixelDataProvider pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] data = pixels.DetachPixelData();

        string tempDir = System.IO.Path.GetTempPath();
        string name = "resona_crop_" + Guid.NewGuid().ToString("N") + ".jpg";
        StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(tempDir);
        StorageFile outFile = await folder.CreateFileAsync(name, CreationCollisionOption.ReplaceExisting);
        using (IRandomAccessStream outStream = await outFile.OpenAsync(FileAccessMode.ReadWrite))
        {
            var options = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(0.93f, PropertyType.Single) } };
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, options);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)outSide, (uint)outSide, 96.0, 96.0, data);
            await encoder.FlushAsync();
        }
        return outFile.Path;
    }
}
