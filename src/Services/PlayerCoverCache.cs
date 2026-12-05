using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Resona.Services;

/// <summary>
/// Pochette de la barre du lecteur : ses pixels sont decodes a petite taille et gardes en memoire AVANT l'echange des covers, pour que
/// "prete" veuille dire affichable (et non "deja decodee une fois"). Les grosses pochettes (ex. 3000 x 3000 integrees par yt-dlp) ne sont
/// decodees en entier qu'une seule fois : une miniature est ensuite enregistree dans Covers\player et relue les fois suivantes.
/// Les fichiers de pochette d'origine ne sont jamais modifies, et la cle reste le chemin de la pochette (reglage "covers par album / par
/// son" inchange). TryGet et LoadAsync s'appellent depuis le thread UI uniquement.
/// </summary>
public static class PlayerCoverCache
{
    private const int ShortSide = 144;                          // petit cote en pixels : net pour une cover de 48 px jusqu'a 300 % d'echelle
    private const long ThumbnailThresholdBytes = 200 * 1024;    // au-dessus : miniature enregistree sur disque
    private const int MaxEntries = 64;                          // ~64 x 150 Ko au maximum

    private sealed record Pixels(byte[] Data, int Width, int Height);

    private static readonly Dictionary<string, WriteableBitmap> _ready = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> _order = new();
    private static readonly Dictionary<string, Task> _loading = new(StringComparer.OrdinalIgnoreCase);

    public static string ThumbnailsDir => Path.Combine(AppPaths.CoversDir, "player");

    /// <summary>Image deja en memoire pour cette pochette, sinon null.</summary>
    public static WriteableBitmap? TryGet(string? path)
    {
        string? key = BuildKey(path);
        return key != null && _ready.TryGetValue(key, out WriteableBitmap? bitmap) ? bitmap : null;
    }

    /// <summary>Terminee quand la pochette est en memoire, ou quand son chargement a echoue (TryGet renvoie alors null).</summary>
    public static Task LoadAsync(string? path)
    {
        string? key = BuildKey(path);
        if (key == null || _ready.ContainsKey(key)) return Task.CompletedTask;
        if (_loading.TryGetValue(key, out Task? running)) return running;
        Task task = LoadCoreAsync(path!, key);
        if (!task.IsCompleted) _loading[key] = task;
        return task;
    }

    private static async Task LoadCoreAsync(string path, string key)
    {
        try
        {
            // Lecture et decodage en arriere-plan ; la suite (creation de l'image) revient sur le thread UI.
            Pixels pixels = await Task.Run(() => ReadPixelsAsync(path, key));
            var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
            pixels.Data.CopyTo(bitmap.PixelBuffer);
            bitmap.Invalidate();

            while (_ready.Count >= MaxEntries && _order.Count > 0) _ready.Remove(_order.Dequeue());
            _ready[key] = bitmap;
            _order.Enqueue(key);
        }
        catch (Exception ex)
        {
            LogService.Write("PlayerCover", ex, "chargement de la pochette du lecteur");
        }
        finally
        {
            _loading.Remove(key);
        }
    }

    // La taille et la date font partie de la cle : une pochette remplacee sur disque est rechargee.
    private static string? BuildKey(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0 ? $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Miniature deja enregistree pour cette pochette, sinon null. Utilisable depuis n'importe quel thread.</summary>
    public static string? FindThumbnail(string? path)
    {
        string? key = BuildKey(path);
        if (key == null) return null;
        string thumbnail = ThumbnailPath(key);
        return File.Exists(thumbnail) ? thumbnail : null;
    }

    private static string ThumbnailPath(string key)
    {
        string name = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant()))).ToLowerInvariant();
        return Path.Combine(ThumbnailsDir, name + ".png");
    }

    private static async Task<Pixels> ReadPixelsAsync(string path, string key)
    {
        if (new FileInfo(path).Length <= ThumbnailThresholdBytes) return await DecodeAsync(path);

        string thumbnail = ThumbnailPath(key);
        if (File.Exists(thumbnail))
        {
            try
            {
                Pixels saved = await DecodeAsync(thumbnail);
                return saved;
            }
            catch { try { File.Delete(thumbnail); } catch { } }   // miniature abimee : on la refait
        }

        Pixels pixels = await DecodeAsync(path);
        try { await SaveThumbnailAsync(thumbnail, pixels); }
        catch (Exception ex) { LogService.Write("PlayerCover", ex, "enregistrement de la miniature"); }
        return pixels;
    }

    private static async Task<Pixels> DecodeAsync(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using IRandomAccessStream stream = file.AsRandomAccessStream();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);

        double scale = Math.Min(1.0, (double)ShortSide / Math.Min(decoder.PixelWidth, decoder.PixelHeight));
        uint scaledWidth = (uint)Math.Max(1.0, Math.Round(decoder.PixelWidth * scale));
        uint scaledHeight = (uint)Math.Max(1.0, Math.Round(decoder.PixelHeight * scale));
        var transform = new BitmapTransform
        {
            ScaledWidth = scaledWidth,
            ScaledHeight = scaledHeight,
            InterpolationMode = BitmapInterpolationMode.Fant
        };
        PixelDataProvider provider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
        byte[] data = provider.DetachPixelData();

        // Image pivotee par ses metadonnees : largeur et hauteur sont echangees apres la mise a l'echelle.
        bool rotated = decoder.OrientedPixelWidth != decoder.PixelWidth;
        int width = (int)(rotated ? scaledHeight : scaledWidth);
        int height = (int)(rotated ? scaledWidth : scaledHeight);
        if (data.Length != width * height * 4) throw new InvalidDataException("Taille de pochette inattendue.");
        return new Pixels(data, width, height);
    }

    private static async Task SaveThumbnailAsync(string thumbnailPath, Pixels pixels)
    {
        Directory.CreateDirectory(ThumbnailsDir);
        using var memory = new InMemoryRandomAccessStream();
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, memory);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)pixels.Width, (uint)pixels.Height, 96, 96, pixels.Data);
        await encoder.FlushAsync();
        memory.Seek(0);

        // Fichier temporaire puis renommage : jamais de miniature a moitie ecrite.
        string temp = thumbnailPath + ".tmp";
        using (FileStream output = File.Create(temp))
        {
            await memory.AsStreamForRead().CopyToAsync(output);
        }
        File.Move(temp, thumbnailPath, overwrite: true);
    }
}
