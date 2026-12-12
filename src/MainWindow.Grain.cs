// ============================================================
//  MainWindow.Grain.cs  —  Resona
//  Grain d'arriere-plan : texture de bruit generee une seule fois (WriteableBitmap), affichee par l'Image "AppGrainLayer"
//  (premier enfant de RootGrid : au-dessus du fond, sous toute l'interface). Le curseur de reglage ne change que l'opacite.
//  Option "grain anime" : on alterne entre plusieurs textures de bruit differentes (comme les images d'une pellicule),
//  sans jamais deplacer ni transformer la couche (pas de decalage, pas de marge negative : aucun bord ne peut apparaitre).
// ============================================================

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;   // PixelBuffer.AsStream()
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Resona.Models;

namespace Resona;

public sealed partial class MainWindow
{
    private const int GrainSize = 1024;

    private WriteableBitmap? _grainBitmap;

    // Opacite de la couche pour un reglage a 100 % : volontairement faible, le grain est deja tres present a ce niveau.
    private const double GrainMaxOpacity = 0.09;

    public void ApplyGrain()
    {
        try
        {
            if (AppGrainLayer == null) return;
            var settings = App.Settings.Current;
            int amount = Math.Clamp(settings.GrainAmount, 0, 100);
            // Le grain fait partie du theme de couleur (Couleur unie / Halloween) : pas de grain sur Mica / Acrylic.
            if (!settings.Backdrop.IsSolidLike() || !settings.GrainEnabled || amount <= 0)
            {
                AppGrainLayer.Visibility = Visibility.Collapsed;
                SetGrainAnimation(false);
                return;
            }

            if (_grainBitmap == null) _grainBitmap = BuildGrainBitmap(GrainSize, 1337);
            if (!ReferenceEquals(AppGrainLayer.Source, _grainBitmap) && !(_grainTimer?.IsRunning ?? false)) AppGrainLayer.Source = _grainBitmap;
            AppGrainLayer.Opacity = amount / 100.0 * GrainMaxOpacity;
            AppGrainLayer.Visibility = Visibility.Visible;
            SetGrainAnimation(settings.GrainAnimated);
        }
        catch
        {
            // Purement cosmetique : on n'echoue jamais pour du grain.
        }
    }

    // ---- Grain anime (option) ----
    // Frames de bruit supplementaires (en plus de l'image fixe) et cadence : ~12 images par seconde.
    private const int GrainExtraFrames = 3;
    private const int GrainFrameMs = 80;

    private WriteableBitmap[]? _grainFrames;   // [0] = _grainBitmap (image fixe), puis les frames supplementaires
    private bool _grainFramesBuilding;
    private int _grainFrameIndex;
    private DispatcherQueueTimer? _grainTimer;
    private readonly Random _grainRnd = new();

    private void SetGrainAnimation(bool animated)
    {
        if (!animated)
        {
            _grainTimer?.Stop();
            // Retour a l'image fixe.
            if (_grainBitmap != null && !ReferenceEquals(AppGrainLayer.Source, _grainBitmap)) AppGrainLayer.Source = _grainBitmap;
            return;
        }

        if (_grainFrames == null)
        {
            _ = BuildGrainFramesAsync();   // demarre l'animation une fois les frames pretes ; en attendant : image fixe
            return;
        }
        StartGrainTimer();
    }

    // Les frames sont generees hors du thread de l'interface (generation d'un bruit de 1024x1024 : plusieurs dizaines de ms
    // chacune), puis transformees en bitmaps sur le thread de l'interface.
    private async Task BuildGrainFramesAsync()
    {
        if (_grainFramesBuilding) return;
        _grainFramesBuilding = true;
        try
        {
            byte[][] pixels = await Task.Run(() =>
            {
                var list = new byte[GrainExtraFrames][];
                for (int i = 0; i < list.Length; i++) list[i] = BuildGrainPixels(GrainSize, 7001 + i * 97);
                return list;
            });

            var frames = new List<WriteableBitmap> { _grainBitmap ?? BuildGrainBitmap(GrainSize, 1337) };
            foreach (byte[] p in pixels) frames.Add(CreateGrainBitmap(GrainSize, p));
            _grainFrames = frames.ToArray();
        }
        catch
        {
            // Cosmetique : sans frames supplementaires, le grain reste fixe.
        }
        finally
        {
            _grainFramesBuilding = false;
        }

        // L'option a pu etre coupee (ou le grain cache) pendant la generation.
        var s = App.Settings.Current;
        if (_grainFrames != null && s.GrainAnimated && s.GrainEnabled && AppGrainLayer.Visibility == Visibility.Visible)
            StartGrainTimer();
    }

    /// <summary>Fenetre reduite / cachee : le grain anime s'arrete ; il repart au retour (meme cadence).</summary>
    private void UpdateGrainForWindowState()
    {
        try
        {
            if (_isWindowHidden) { _grainTimer?.Stop(); return; }
            var s = App.Settings.Current;
            if (_grainFrames != null && s.GrainAnimated && s.GrainEnabled && AppGrainLayer?.Visibility == Visibility.Visible) StartGrainTimer();
        }
        catch { }
    }

    private void StartGrainTimer()
    {
        if (_isWindowHidden) return;
        if (_grainTimer == null)
        {
            _grainTimer = ((Window)this).DispatcherQueue.CreateTimer();
            _grainTimer.Interval = TimeSpan.FromMilliseconds(GrainFrameMs);
            _grainTimer.IsRepeating = true;
            _grainTimer.Tick += (s, e) => StepGrainFrame();
        }
        if (!_grainTimer.IsRunning) _grainTimer.Start();
    }

    // Passe a une AUTRE frame (jamais deux fois la meme de suite), au hasard.
    private void StepGrainFrame()
    {
        var frames = _grainFrames;
        if (frames == null || frames.Length < 2) return;
        int next;
        do { next = _grainRnd.Next(frames.Length); } while (next == _grainFrameIndex);
        _grainFrameIndex = next;
        try
        {
            AppGrainLayer.Source = frames[next];
        }
        catch
        {
            // Pendant la fermeture de la fenetre, l'interface n'est plus accessible (COMException 0x8001010E) : on arrete l'animation.
            _grainTimer?.Stop();
        }
    }

    /// <summary>A appeler avant Application.Exit() : les minuteurs de l'interface ne doivent plus se declencher pendant la fermeture.</summary>
    public void StopUiTimersForExit()
    {
        try { _grainTimer?.Stop(); } catch { }
        try { _positionTimer?.Stop(); } catch { }
    }

    // Bruit gris approximativement gaussien (somme de 3 tirages), centre sur un gris plutot sombre : la couche eclaircit
    // peu un fond sombre tout en laissant des points clairs ET sombres (rendu "pellicule"). Graine fixe -> rendu stable.
    private static byte[] BuildGrainPixels(int size, int seed)
    {
        var pixels = new byte[size * size * 4];
        var rnd = new Random(seed);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            double gauss = (rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 1.5) / 0.5;   // ~N(0,1)
            byte v = (byte)Math.Clamp((int)Math.Round(96 + gauss * 64), 0, 255);
            pixels[i] = v;       // B
            pixels[i + 1] = v;   // G
            pixels[i + 2] = v;   // R
            pixels[i + 3] = 255; // A
        }
        return pixels;
    }

    private static WriteableBitmap CreateGrainBitmap(int size, byte[] pixels)
    {
        var bitmap = new WriteableBitmap(size, size);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(pixels, 0, pixels.Length);
        }
        bitmap.Invalidate();
        return bitmap;
    }

    private static WriteableBitmap BuildGrainBitmap(int size, int seed) => CreateGrainBitmap(size, BuildGrainPixels(size, seed));
}
