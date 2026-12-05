using System;
using System.IO;
using System.Text;

namespace Resona.Services;

/// <summary>
/// Lit les paroles (champ LYRICS) d'un fichier .opus sans charger le reste de ses metadonnees. TagLib charge tout l'en-tete en memoire,
/// pochette integree comprise (plusieurs Mo avec yt-dlp / ffmpeg) : des centaines de Mo alloues et des gels de l'interface au lancement
/// d'un son. Ici les autres champs sont simplement sautes. Le fichier n'est JAMAIS modifie.
/// </summary>
public static class OpusLyricsReader
{
    private const int MaxLyricsBytes = 4 * 1024 * 1024;
    private const string LyricsPrefix = "LYRICS=";

    /// <summary>
    /// Vrai si le fichier est un Opus lu correctement (`lyrics` vaut null s'il n'a pas de paroles integrees).
    /// Faux pour un autre format ou une structure inattendue : l'appelant utilise alors TagLib.
    /// </summary>
    public static bool TryRead(string path, out string? lyrics)
    {
        lyrics = null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            var packet = new TagsPacket(file);
            if (!packet.Open()) return false;

            byte[] signature = new byte[8];
            if (!packet.Read(signature, 8) || Encoding.ASCII.GetString(signature) != "OpusTags") return false;
            if (!packet.ReadLength(out long vendorLength) || !packet.Skip(vendorLength)) return false;
            if (!packet.ReadLength(out long count)) return false;

            byte[] prefix = new byte[LyricsPrefix.Length];
            for (long i = 0; i < count; i++)
            {
                if (!packet.ReadLength(out long length)) return false;
                if (length < prefix.Length)
                {
                    if (!packet.Skip(length)) return false;
                    continue;
                }

                if (!packet.Read(prefix, prefix.Length)) return false;
                long valueLength = length - prefix.Length;
                if (!Encoding.ASCII.GetString(prefix).Equals(LyricsPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (!packet.Skip(valueLength)) return false;
                    continue;
                }

                if (valueLength > MaxLyricsBytes) return false;
                byte[] value = new byte[valueLength];
                if (!packet.Read(value, value.Length)) return false;
                lyrics = Encoding.UTF8.GetString(value);
                return true;
            }
            return true;
        }
        catch
        {
            lyrics = null;
            return false;
        }
    }

    // Deuxieme paquet du flux Ogg (OpusTags), lu page par page : ce qui est saute n'est ni lu ni alloue.
    private sealed class TagsPacket
    {
        private readonly Stream _file;
        private readonly byte[] _header = new byte[27];
        private readonly byte[] _segments = new byte[255];
        private readonly byte[] _serial = new byte[4];
        private long _nextPage;      // position de la page suivante
        private int _left;           // octets du paquet restant dans la page courante
        private bool _lastPage;      // la page courante termine le paquet

        public TagsPacket(Stream file) => _file = file;

        // Verifie la premiere page (OpusHead) et se place avant la page des tags.
        public bool Open()
        {
            if (!ReadPageHeader(0, out int segmentCount, out int bodyLength)) return false;
            if ((_header[5] & 0x02) == 0 || bodyLength < 8) return false;
            Buffer.BlockCopy(_header, 14, _serial, 0, 4);

            long bodyStart = 27 + segmentCount;
            byte[] signature = new byte[8];
            if (!ReadExact(signature, 8) || Encoding.ASCII.GetString(signature) != "OpusHead") return false;
            _nextPage = bodyStart + bodyLength;
            return true;
        }

        public bool Read(byte[] buffer, int count)
        {
            int done = 0;
            while (done < count)
            {
                if (_left == 0 && !NextPage()) return false;
                int read = _file.Read(buffer, done, Math.Min(count - done, _left));
                if (read <= 0) return false;
                done += read;
                _left -= read;
            }
            return true;
        }

        public bool ReadLength(out long value)
        {
            byte[] bytes = new byte[4];
            bool ok = Read(bytes, 4);
            value = ok ? bytes[0] | ((long)bytes[1] << 8) | ((long)bytes[2] << 16) | ((long)bytes[3] << 24) : 0;
            return ok;
        }

        public bool Skip(long count)
        {
            while (count > 0)
            {
                if (_left == 0 && !NextPage()) return false;
                int step = (int)Math.Min(count, _left);
                _file.Seek(step, SeekOrigin.Current);
                _left -= step;
                count -= step;
            }
            return true;
        }

        private bool NextPage()
        {
            if (_lastPage) return false;
            long start = _nextPage;
            if (!ReadPageHeader(start, out int segmentCount, out int bodyLength)) return false;
            for (int i = 0; i < 4; i++)
                if (_header[14 + i] != _serial[i]) return false;   // autre flux logique : cas non gere

            _left = 0;
            for (int i = 0; i < segmentCount; i++)
            {
                _left += _segments[i];
                if (_segments[i] < 255) { _lastPage = true; break; }
            }
            _nextPage = start + 27 + segmentCount + bodyLength;
            return true;
        }

        private bool ReadPageHeader(long position, out int segmentCount, out int bodyLength)
        {
            segmentCount = 0;
            bodyLength = 0;
            _file.Position = position;
            if (!ReadExact(_header, 27)) return false;
            if (_header[0] != 'O' || _header[1] != 'g' || _header[2] != 'g' || _header[3] != 'S' || _header[4] != 0) return false;
            segmentCount = _header[26];
            if (!ReadExact(_segments, segmentCount)) return false;
            for (int i = 0; i < segmentCount; i++) bodyLength += _segments[i];
            return true;
        }

        private bool ReadExact(byte[] buffer, int count)
        {
            int done = 0;
            while (done < count)
            {
                int read = _file.Read(buffer, done, count - done);
                if (read <= 0) return false;
                done += read;
            }
            return true;
        }
    }
}
