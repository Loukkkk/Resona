using System;
using System.Collections.Generic;
using System.IO;

namespace Resona.Services;

/// <summary>
/// TagLib (Ogg Opus) reecrit parfois l'en-tete OpusTags d'un fichier avec une pagination invalide quand ce paquet s'etale sur plusieurs pages (pochette integree) :
/// la page qui le termine n'a pas le drapeau "continuation" et partage sa page avec les premiers paquets audio. ffmpeg le tolere, mais TagLib et Concentus
/// (le decodeur de Resona) ne savent plus relire le fichier. Ici on detecte ce defaut et on repagine : paquet OpusTags sur ses propres pages, audio sur des pages
/// a part, numeros de page et CRC recalcules. Les paquets (OpusHead, OpusTags, audio) restent strictement identiques, le son decode aussi.
/// </summary>
public static class OggOpusRepair
{
    private const long MaxFileBytes = 1024L * 1024 * 1024;

    private sealed class Pg
    {
        public byte Flags;
        public long Granule;
        public uint Serial;
        public uint Seq;
        public byte[] Lacing = Array.Empty<byte>();
        public int BodyStart;
        public int BodyLen;
        public int RawStart;
        public int RawLen;
    }

    /// <summary>
    /// Verifie la pagination d'un fichier Ogg Opus et la repare si besoin. Renvoie true si le fichier est valide a la fin (ou n'est pas un Ogg Opus : rien a faire),
    /// false si le defaut n'a pas pu etre corrige (le fichier n'est alors pas modifie). <paramref name="repaired"/> vaut true si le fichier a ete reecrit.
    /// </summary>
    public static bool EnsureValid(string path, out bool repaired)
    {
        repaired = false;
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length > MaxFileBytes) return false;

        byte[] d = File.ReadAllBytes(path);
        var pages = Parse(d);
        if (pages == null) return false;
        if (!IsOpus(d, pages)) return true;
        if (IsValid(pages)) return true;

        byte[]? fixedBytes = Repair(d, pages);
        if (fixedBytes == null) return false;
        var pages2 = Parse(fixedBytes);
        if (pages2 == null || !IsValid(pages2)) return false;

        File.WriteAllBytes(path, fixedBytes);
        repaired = true;
        return true;
    }

    private static bool IsOpus(byte[] d, List<Pg> pages)
    {
        if (pages.Count == 0) return false;
        var p = pages[0];
        if ((p.Flags & 0x02) == 0 || p.BodyLen < 8) return false;
        string sig = System.Text.Encoding.ASCII.GetString(d, p.BodyStart, 8);
        return sig == "OpusHead";
    }

    // Une page "continuation" doit suivre une page dont le dernier segment vaut 255 (paquet inacheve), et inversement ; numeros de page consecutifs.
    private static bool IsValid(List<Pg> pages)
    {
        bool prevContinues = false;
        bool havePrev = false;
        uint prevSeq = 0;
        foreach (var p in pages)
        {
            bool bos = (p.Flags & 0x02) != 0;
            if (bos) { prevContinues = false; havePrev = false; }
            bool cont = (p.Flags & 0x01) != 0;
            if (cont != prevContinues) return false;
            if (havePrev && p.Seq != prevSeq + 1) return false;
            prevContinues = p.Lacing.Length > 0 && p.Lacing[p.Lacing.Length - 1] == 255;
            prevSeq = p.Seq;
            havePrev = true;
        }
        return !prevContinues;
    }

    private static List<Pg>? Parse(byte[] d)
    {
        var list = new List<Pg>();
        int pos = 0;
        while (pos < d.Length)
        {
            if (pos + 27 > d.Length || d[pos] != 'O' || d[pos + 1] != 'g' || d[pos + 2] != 'g' || d[pos + 3] != 'S' || d[pos + 4] != 0) return null;
            int nseg = d[pos + 26];
            if (pos + 27 + nseg > d.Length) return null;
            var lac = new byte[nseg];
            Buffer.BlockCopy(d, pos + 27, lac, 0, nseg);
            int body = 0;
            foreach (byte b in lac) body += b;
            if (pos + 27 + nseg + body > d.Length) return null;
            list.Add(new Pg
            {
                Flags = d[pos + 5],
                Granule = ReadI64(d, pos + 6),
                Serial = ReadU32(d, pos + 14),
                Seq = ReadU32(d, pos + 18),
                Lacing = lac,
                BodyStart = pos + 27 + nseg,
                BodyLen = body,
                RawStart = pos,
                RawLen = 27 + nseg + body
            });
            pos += 27 + nseg + body;
        }
        return list;
    }

    private static byte[]? Repair(byte[] d, List<Pg> pages)
    {
        if (pages.Count < 3) return null;

        // Paquet OpusTags : de la page 1 jusqu'a la page ou un segment < 255 le termine.
        var tags = new MemoryStream();
        int endPage = -1, endSeg = -1, endOffset = 0;
        for (int i = 1; i < pages.Count && endPage < 0; i++)
        {
            var p = pages[i];
            int o = 0;
            for (int k = 0; k < p.Lacing.Length; k++)
            {
                o += p.Lacing[k];
                if (p.Lacing[k] < 255) { endPage = i; endSeg = k; endOffset = o; break; }
            }
            if (endPage < 0) tags.Write(d, p.BodyStart, p.BodyLen);
            else tags.Write(d, p.BodyStart, endOffset);
        }
        if (endPage < 0) return null;
        byte[] tagBytes = tags.ToArray();
        if (tagBytes.Length < 8 || System.Text.Encoding.ASCII.GetString(tagBytes, 0, 8) != "OpusTags") return null;

        uint serial = pages[0].Serial;
        var outStream = new MemoryStream(d.Length + 4096);
        outStream.Write(d, pages[0].RawStart, pages[0].RawLen);   // OpusHead, tel quel
        uint seq = 1;

        // OpusTags : lacing = n x 255 puis le reste (eventuellement 0), decoupe en pages de 255 segments maximum.
        var lacing = new List<byte>();
        for (int n = tagBytes.Length / 255; n > 0; n--) lacing.Add(255);
        lacing.Add((byte)(tagBytes.Length % 255));
        int segPos = 0, bytePos = 0;
        while (segPos < lacing.Count)
        {
            int count = Math.Min(255, lacing.Count - segPos);
            var segs = lacing.GetRange(segPos, count).ToArray();
            int bodyLen = 0;
            foreach (byte b in segs) bodyLen += b;
            bool last = segPos + count >= lacing.Count;
            byte flags = (byte)(segPos == 0 ? 0 : 1);
            long granule = last ? 0 : -1;
            WritePage(outStream, flags, granule, serial, seq++, segs, tagBytes, bytePos, bodyLen);
            segPos += count;
            bytePos += bodyLen;
        }

        // Paquets audio restants de la page mixte : page a part (granule et fin de flux d'origine conserves).
        var shared = pages[endPage];
        int restCount = shared.Lacing.Length - (endSeg + 1);
        if (restCount > 0)
        {
            var restSegs = new byte[restCount];
            Array.Copy(shared.Lacing, endSeg + 1, restSegs, 0, restCount);
            int restLen = shared.BodyLen - endOffset;
            WritePage(outStream, (byte)(shared.Flags & 0x04), shared.Granule, serial, seq++, restSegs, d, shared.BodyStart + endOffset, restLen);
        }

        // Pages suivantes : meme contenu, numeros de page decales, CRC recalcule.
        for (int i = endPage + 1; i < pages.Count; i++)
        {
            var p = pages[i];
            WritePage(outStream, p.Flags, p.Granule, p.Serial, seq++, p.Lacing, d, p.BodyStart, p.BodyLen);
        }
        return outStream.ToArray();
    }

    private static void WritePage(MemoryStream s, byte flags, long granule, uint serial, uint seq, byte[] lacing, byte[] src, int srcOffset, int bodyLen)
    {
        int len = 27 + lacing.Length + bodyLen;
        var page = new byte[len];
        page[0] = (byte)'O'; page[1] = (byte)'g'; page[2] = (byte)'g'; page[3] = (byte)'S';
        page[4] = 0;
        page[5] = flags;
        WriteI64(page, 6, granule);
        WriteU32(page, 14, serial);
        WriteU32(page, 18, seq);
        // CRC (octets 22..25) a zero pour le calcul
        page[26] = (byte)lacing.Length;
        Buffer.BlockCopy(lacing, 0, page, 27, lacing.Length);
        Buffer.BlockCopy(src, srcOffset, page, 27 + lacing.Length, bodyLen);
        WriteU32(page, 22, OggCrc(page));
        s.Write(page, 0, page.Length);
    }

    private static uint ReadU32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

    private static long ReadI64(byte[] b, int o)
    {
        ulong v = 0;
        for (int i = 7; i >= 0; i--) v = (v << 8) | b[o + i];
        return unchecked((long)v);
    }

    private static void WriteU32(byte[] b, int o, uint v)
    {
        b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
    }

    private static void WriteI64(byte[] b, int o, long v)
    {
        ulong u = unchecked((ulong)v);
        for (int i = 0; i < 8; i++) b[o + i] = (byte)(u >> (8 * i));
    }

    // CRC Ogg : polynome 0x04C11DB7, valeur initiale 0, pas d'inversion, bits de poids fort en premier.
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
}
