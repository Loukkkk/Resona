using System;
using System.IO;

namespace Resona.Services;

/// <summary>
/// Accelere l'ouverture des fichiers .opus (Ogg) dont l'en-tete de metadonnees (OpusTags) est enorme, typiquement une pochette de plusieurs Mo
/// integree par yt-dlp / ffmpeg (METADATA_BLOCK_PICTURE). Le decodeur Concentus relit cet en-tete OCTET PAR OCTET a chaque ouverture du fichier,
/// ce qui prend plusieurs secondes (et le fichier est rouvert plusieurs fois : lecture, retour au debut, analyses...).
///
/// Principe : on presente au decodeur une vue virtuelle du fichier ou ce gros paquet de tags est remplace par un paquet OpusTags minimal (vide).
/// Les pages audio ne sont ni modifiees ni recopiees (leur CRC reste valide), le son decode est strictement identique.
/// Le fichier sur disque n'est JAMAIS modifie. En cas de doute (structure inattendue, petit en-tete...), le flux d'origine est renvoye tel quel.
/// </summary>
public sealed class OggHeaderSlimStream : Stream
{
    // En dessous de cette taille d'en-tete, l'ouverture est deja rapide : on ne touche a rien.
    private const int MinTagBytesToSlim = 256 * 1024;
    // Garde-fou : un en-tete aberrant n'est pas traite.
    private const long MaxTagBytes = 256L * 1024 * 1024;

    private readonly Stream _inner;
    private readonly byte[] _head;       // page 0 d'origine (OpusHead) + page OpusTags minimale
    private readonly long _audioStart;   // offset, dans le fichier, de la premiere page audio
    private readonly long _length;
    private long _position;

    private OggHeaderSlimStream(Stream inner, byte[] head, long audioStart)
    {
        _inner = inner;
        _head = head;
        _audioStart = audioStart;
        _length = head.Length + (inner.Length - audioStart);
    }

    /// <summary>Renvoie une vue allegee du flux si son en-tete est volumineux, sinon le flux d'origine (rembobine).</summary>
    public static Stream Wrap(Stream inner)
    {
        try
        {
            Stream? slim = TryCreate(inner);
            if (slim != null) return slim;
        }
        catch { }

        try { inner.Position = 0; } catch { }
        return inner;
    }

    private static OggHeaderSlimStream? TryCreate(Stream inner)
    {
        if (!inner.CanSeek || !inner.CanRead) return null;

        // ---- Page 0 : doit etre la page OpusHead ----
        inner.Position = 0;
        byte[] hdr = new byte[27];
        if (!ReadExact(inner, hdr, 27) || !IsOggS(hdr) || hdr[4] != 0) return null;
        if ((hdr[5] & 0x02) == 0) return null;                       // page de debut de flux

        int nseg0 = hdr[26];
        byte[] segs0 = new byte[nseg0];
        if (!ReadExact(inner, segs0, nseg0)) return null;
        int body0Len = 0;
        for (int i = 0; i < nseg0; i++) body0Len += segs0[i];
        byte[] body0 = new byte[body0Len];
        if (!ReadExact(inner, body0, body0Len)) return null;
        if (body0Len < 8 || !StartsWith(body0, "OpusHead")) return null;

        long page0Len = 27 + nseg0 + body0Len;
        byte[] page0 = new byte[page0Len];
        Buffer.BlockCopy(hdr, 0, page0, 0, 27);
        Buffer.BlockCopy(segs0, 0, page0, 27, nseg0);
        Buffer.BlockCopy(body0, 0, page0, 27 + nseg0, body0Len);

        // ---- Pages du paquet OpusTags : jusqu'a la page qui le termine ----
        long pos = page0Len;
        long tagBytes = 0;
        bool first = true;
        byte[] h2 = new byte[27];
        byte[] segBuf = new byte[255];
        while (true)
        {
            inner.Position = pos;
            if (!ReadExact(inner, h2, 27) || !IsOggS(h2) || h2[4] != 0) return null;
            if (h2[14] != hdr[14] || h2[15] != hdr[15] || h2[16] != hdr[16] || h2[17] != hdr[17]) return null;   // meme flux logique

            int ns = h2[26];
            if (!ReadExact(inner, segBuf, ns)) return null;

            int pageBody = 0;
            int endIdx = -1;
            for (int j = 0; j < ns; j++)
            {
                pageBody += segBuf[j];
                if (segBuf[j] < 255 && endIdx < 0) endIdx = j;
            }

            if (first)
            {
                // le premier paquet apres OpusHead doit etre OpusTags
                byte[] sig = new byte[8];
                if (!ReadExact(inner, sig, 8) || !StartsWith(sig, "OpusTags")) return null;
                first = false;
            }

            tagBytes += pageBody;
            if (tagBytes > MaxTagBytes) return null;

            long end = pos + 27 + ns + pageBody;
            if (endIdx >= 0)
            {
                // le paquet doit se terminer a la fin de la page (aucun autre paquet derriere) : c'est la structure normale d'un fichier Opus
                if (endIdx != ns - 1) return null;
                pos = end;
                break;
            }
            pos = end;
        }

        if (tagBytes < MinTagBytesToSlim) return null;

        // ---- La page suivante doit etre une page Ogg (premiere page audio) ----
        long audioStart = pos;
        if (audioStart + 27 > inner.Length) return null;
        inner.Position = audioStart;
        byte[] chk = new byte[4];
        if (!ReadExact(inner, chk, 4) || !IsOggS(chk)) return null;

        // ---- Page OpusTags minimale (16 octets : signature, fabricant vide, 0 commentaire), CRC calcule ----
        byte[] tagsPage = new byte[27 + 1 + 16];
        tagsPage[0] = (byte)'O'; tagsPage[1] = (byte)'g'; tagsPage[2] = (byte)'g'; tagsPage[3] = (byte)'S';
        // version 0, flags 0, granule 0 : deja a zero
        tagsPage[14] = hdr[14]; tagsPage[15] = hdr[15]; tagsPage[16] = hdr[16]; tagsPage[17] = hdr[17];   // numero de flux
        tagsPage[18] = 1;                                                                                  // numero de page 1
        tagsPage[26] = 1;                                                                                  // 1 segment
        tagsPage[27] = 16;                                                                                 // de 16 octets
        byte[] sigTags = System.Text.Encoding.ASCII.GetBytes("OpusTags");
        Buffer.BlockCopy(sigTags, 0, tagsPage, 28, 8);                                                     // puis 8 octets a zero
        uint crc = OggCrc(tagsPage);
        tagsPage[22] = (byte)crc; tagsPage[23] = (byte)(crc >> 8); tagsPage[24] = (byte)(crc >> 16); tagsPage[25] = (byte)(crc >> 24);

        byte[] head = new byte[page0.Length + tagsPage.Length];
        Buffer.BlockCopy(page0, 0, head, 0, page0.Length);
        Buffer.BlockCopy(tagsPage, 0, head, page0.Length, tagsPage.Length);

        inner.Position = audioStart;
        return new OggHeaderSlimStream(inner, head, audioStart);
    }

    // ---------- Utilitaires ----------

    private static bool ReadExact(Stream s, byte[] buf, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = s.Read(buf, got, count - got);
            if (n <= 0) return false;
            got += n;
        }
        return true;
    }

    private static bool IsOggS(byte[] b) => b[0] == (byte)'O' && b[1] == (byte)'g' && b[2] == (byte)'g' && b[3] == (byte)'S';

    private static bool StartsWith(byte[] b, string ascii)
    {
        if (b.Length < ascii.Length) return false;
        for (int i = 0; i < ascii.Length; i++)
            if (b[i] != (byte)ascii[i]) return false;
        return true;
    }

    // CRC Ogg : polynome 0x04C11DB7, valeur initiale 0, pas d'inversion, bits poids fort en premier.
    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint r = i << 24;
            for (int j = 0; j < 8; j++)
                r = (r & 0x80000000u) != 0 ? (r << 1) ^ 0x04C11DB7u : r << 1;
            table[i] = r;
        }
        return table;
    }

    private static uint OggCrc(byte[] data)
    {
        uint crc = 0;
        foreach (byte b in data)
            crc = (crc << 8) ^ CrcTable[((crc >> 24) & 0xFF) ^ b];
        return crc;
    }

    // ---------- Stream (lecture seule, avec positionnement) ----------

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            _position = value;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentException("origin")
        };
        if (target < 0) throw new IOException("Seek avant le debut du flux.");
        _position = target;
        return _position;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (count > 0 && _position < _length)
        {
            int n;
            if (_position < _head.Length)
            {
                n = (int)Math.Min(count, _head.Length - _position);
                Buffer.BlockCopy(_head, (int)_position, buffer, offset, n);
            }
            else
            {
                long fileOfs = _audioStart + (_position - _head.Length);
                if (_inner.Position != fileOfs) _inner.Position = fileOfs;
                n = _inner.Read(buffer, offset, count);
                if (n <= 0) break;
            }
            _position += n;
            offset += n;
            count -= n;
            total += n;
        }
        return total;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
