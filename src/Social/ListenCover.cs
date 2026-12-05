using System;
using System.IO;
using System.Threading.Tasks;
using Resona.Services;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Resona.Social;

/// <summary>
/// Pochettes d'Ecoute a deux : seul le son est diffuse, la pochette ne voyageait donc pas. Le proprietaire d'un son en envoie une
/// miniature JPEG (320 px max, ~30 Ko) en morceaux par le canal de controle ; l'ami la range dans un dossier temporaire, vide a la fin de la session.
/// </summary>
public static class ListenCover
{
    private const uint MaxSide = 320;

    /// <summary>Taille d'un morceau (caracteres base64). Petit a dessein : un message passe devant l'audio dans la file d'envoi SCTP, et au debut de la connexion la fenetre de congestion est minuscule.
    /// (Limite cote receveur : 64 morceaux, soit ~190 Ko de JPEG : une miniature de 320 px en fait 20 a 60.)</summary>
    public const int ChunkChars = 4 * 1024;

    public static string CacheDir => Path.Combine(AppPaths.AppDataDir, "together-covers");

    /// <summary>Miniature JPEG de la pochette, ou null si le fichier est absent ou illisible.</summary>
    public static async Task<byte[]?> EncodeThumbnailAsync(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream input = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            double scale = Math.Min(1.0, (double)MaxSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            uint w = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale));
            uint h = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
            var transform = new BitmapTransform { ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);

            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, pixels.DetachPixelData());
            await encoder.FlushAsync();

            var bytes = new byte[output.Size];
            using var reader = new DataReader(output.GetInputStreamAt(0));
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception ex)
        {
            try { LogService.Write("Listen", ex, "Miniature de pochette"); } catch { }
            return null;
        }
    }
}
