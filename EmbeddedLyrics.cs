using System.Buffers.Binary;
using System.Text;

namespace ControlHub;

/// <summary>
/// 从音频文件里读「内嵌歌词」：FLAC / Ogg 的 Vorbis comment（LYRICS / UNSYNCEDLYRICS），
/// MP3 的 ID3v2 USLT / SYLT，M4A 的 ©lyr 原子。
/// 只读标签，不解码音频；找不到就返回 null，交给 .lrc 兜底。
/// </summary>
public static class EmbeddedLyrics
{
    private static readonly string[] LyricKeys =
    {
        "LYRICS", "UNSYNCEDLYRICS", "UNSYNCED LYRICS", "SYNCEDLYRICS", "SYNCED LYRICS",
    };

    /// <summary>读某个音频文件的内嵌歌词文本；没有就返回 null。</summary>
    public static string? Read(string? file)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
        try
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            return ext switch
            {
                ".flac" => ReadFlac(file),
                ".mp3" => ReadId3(file),
                ".m4a" or ".mp4" or ".aac" => ReadMp4(file),
                ".ogg" or ".oga" or ".opus" => ReadOgg(file),
                _ => null,
            };
        }
        catch { return null; }
    }

    // ---------------- FLAC ----------------

    private static string? ReadFlac(string file)
    {
        using var fs = File.OpenRead(file);
        var head = new byte[4];
        if (fs.Read(head, 0, 4) != 4 || head[0] != 'f' || head[1] != 'L' || head[2] != 'a' || head[3] != 'C') return null;

        var hdr = new byte[4];
        for (int guard = 0; guard < 64; guard++)
        {
            if (fs.Read(hdr, 0, 4) != 4) return null;
            bool last = (hdr[0] & 0x80) != 0;
            int type = hdr[0] & 0x7F;
            int len = (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
            if (type == 4)
            {
                var block = new byte[len];
                if (fs.Read(block, 0, len) != len) return null;
                return FromVorbis(block);
            }
            if (fs.Seek(len, SeekOrigin.Current) is var _ && false) return null;
            if (last) return null;
        }
        return null;
    }

    // ---------------- Ogg (Vorbis / Opus) ----------------
    // 只在头几个页里找 comment packet，够用即可。

    private static string? ReadOgg(string file)
    {
        using var fs = File.OpenRead(file);
        var buf = new byte[64 * 1024];
        int n = fs.Read(buf, 0, buf.Length);
        var span = buf.AsSpan(0, n);

        // packet type 3 = vorbis comment；opus 是 "OpusTags"
        int idx = span.IndexOf("OpusTags"u8);
        if (idx >= 0)
        {
            int p = idx + 8;
            return ParseVorbisBody(span, ref p);
        }
        idx = span.IndexOf(new byte[] { 0x03, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s' });
        if (idx >= 0)
        {
            int p = idx + 7;
            var r = ParseVorbisBody(span, ref p);
            return r;
        }
        return null;
    }

    private static string? ParseVorbisBody(ReadOnlySpan<byte> data, ref int p)
    {
        if (p + 4 > data.Length) return null;
        int vlen = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p, 4));
        p += 4 + vlen;
        if (p + 4 > data.Length) return null;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p, 4));
        p += 4;
        for (int i = 0; i < count && p + 4 <= data.Length; i++)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p, 4));
            p += 4;
            if (len < 0 || p + len > data.Length) return null;
            var item = Encoding.UTF8.GetString(data.Slice(p, len));
            p += len;
            var eq = item.IndexOf('=');
            if (eq <= 0) continue;
            var key = item[..eq].Trim();
            if (LyricKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) return item[(eq + 1)..].Trim();
        }
        return null;
    }

    private static string? FromVorbis(byte[] block)
    {
        var span = block.AsSpan();
        int p = 0;
        return ParseVorbisBody(span, ref p);
    }

    // ---------------- MP3 / ID3v2 ----------------

    private static string? ReadId3(string file)
    {
        using var fs = File.OpenRead(file);
        var h = new byte[10];
        if (fs.Read(h, 0, 10) != 10) return null;
        if (h[0] != 'I' || h[1] != 'D' || h[2] != '3') return null;

        int major = h[3];
        int tagSize = Synch(h[6], h[7], h[8], h[9]);
        if (tagSize <= 0 || tagSize > 16 * 1024 * 1024) return null;

        var tag = new byte[tagSize];
        int read = 0;
        while (read < tagSize)
        {
            int n = fs.Read(tag, read, tagSize - read);
            if (n <= 0) break;
            read += n;
        }
        if (read < 8) return null;

        string? synced = null;
        int p = 0;
        while (p + 10 <= read)
        {
            var id = Encoding.ASCII.GetString(tag, p, 4);
            if (id[0] == '\0') break;
            int size = major >= 4
                ? Synch(tag[p + 4], tag[p + 5], tag[p + 6], tag[p + 7])
                : (tag[p + 4] << 24) | (tag[p + 5] << 16) | (tag[p + 6] << 8) | tag[p + 7];
            if (size <= 0 || p + 10 + size > read) break;
            var body = tag.AsSpan(p + 10, size);

            if (id == "USLT")
            {
                var text = DecodeUslt(body);
                if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
            }
            else if (id == "SYLT" && synced is null)
            {
                synced = DecodeSylt(body);
            }
            p += 10 + size;
        }
        return synced;
    }

    private static string? DecodeUslt(ReadOnlySpan<byte> body)
    {
        if (body.Length < 5) return null;
        byte enc = body[0];
        // body[1..4] = language
        var rest = body[5..];              // 描述符（以 0 结尾）+ 正文
        int skip = IndexOfTerminator(rest, enc);
        if (skip < 0) skip = 0; else skip += (enc is 1 or 2) ? 2 : 1;
        if (skip > rest.Length) return null;
        return Decode(rest[skip..], enc);
    }

    /// <summary>SYLT（同步歌词）转成 LRC 文本，让上层仍走同一套解析。</summary>
    private static string? DecodeSylt(ReadOnlySpan<byte> body)
    {
        if (body.Length < 7) return null;
        byte enc = body[0];
        var rest = body[6..];              // 跳过 enc + lang + timestamp format + content type + descriptor(1)
        int firstZero = IndexOfTerminator(rest, enc);
        if (firstZero < 0) return null;
        int p = firstZero + ((enc is 1 or 2) ? 2 : 1);

        var sb = new StringBuilder();
        while (p + 4 <= rest.Length)
        {
            var textStart = p;
            while (p < rest.Length && rest[p] != 0) p++;
            if (p >= rest.Length) break;
            var text = Decode(rest[textStart..p], enc);
            p += 1;
            // 2 字节内容类型 + 4 字节时间戳（毫秒）
            if (p + 6 > rest.Length) break;
            p += 2;
            int ms = BinaryPrimitives.ReadInt32BigEndian(rest.Slice(p, 4));
            p += 4;
            if (text.Length == 0) continue;
            int min = ms / 60000, sec = (ms % 60000) / 1000, frac = ms % 1000;
            sb.Append('[').Append(min.ToString("00")).Append(':').Append(sec.ToString("00"))
              .Append('.').Append(frac.ToString("000")).Append(']').Append(text).Append('\n');
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    private static int IndexOfTerminator(ReadOnlySpan<byte> data, byte enc)
    {
        if (enc is 1 or 2)
        {
            for (int i = 0; i + 1 < data.Length; i += 2)
                if (data[i] == 0 && data[i + 1] == 0) return i;
            return -1;
        }
        return data.IndexOf((byte)0);
    }

    private static string Decode(ReadOnlySpan<byte> data, byte enc)
    {
        try
        {
            switch (enc)
            {
                case 1: return Encoding.Unicode.GetString(data).TrimEnd('\0');
                case 2: return Encoding.BigEndianUnicode.GetString(data).TrimEnd('\0');
                case 3: return Encoding.UTF8.GetString(data).TrimEnd('\0');
                default: return Encoding.Latin1.GetString(data).TrimEnd('\0');
            }
        }
        catch { return ""; }
    }

    private static int Synch(byte a, byte b, byte c, byte d)
        => ((a & 0x7F) << 21) | ((b & 0x7F) << 14) | ((c & 0x7F) << 7) | (d & 0x7F);

    // ---------------- MP4 / M4A ----------------

    private static string? ReadMp4(string file)
    {
        using var fs = File.OpenRead(file);
        var lenBuf = new byte[8];
        long pos = 0;
        long size = fs.Length;
        while (pos + 8 <= size)
        {
            fs.Position = pos;
            if (fs.Read(lenBuf, 0, 8) != 8) return null;
            long boxSize = BinaryPrimitives.ReadInt32BigEndian(lenBuf.AsSpan(0, 4));
            var type = Encoding.ASCII.GetString(lenBuf, 4, 4);
            if (boxSize == 1)
            {
                var ext = new byte[8];
                if (fs.Read(ext, 0, 8) != 8) return null;
                boxSize = BinaryPrimitives.ReadInt64BigEndian(ext);
                pos += 8;
            }
            if (boxSize < 8) return null;
            if (type == "moov") return ScanAtoms(fs, pos + 8, boxSize - 8, "©lyr");
            pos += boxSize;
        }
        return null;
    }

    /// <summary>在 moov 里递归找 ©lyr，找到就取它 data 盒子里的 UTF-8 文本。</summary>
    private static string? ScanAtoms(FileStream fs, long start, long length, string want)
    {
        long pos = start;
        long end = start + length;
        var hdr = new byte[8];
        while (pos + 8 <= end)
        {
            fs.Position = pos;
            if (fs.Read(hdr, 0, 8) != 8) return null;
            long size = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(0, 4));
            var type = Encoding.ASCII.GetString(hdr, 4, 4);
            long hdrLen = 8;
            if (size == 1)
            {
                var ext = new byte[8];
                if (fs.Read(ext, 0, 8) != 8) return null;
                size = BinaryPrimitives.ReadInt64BigEndian(ext);
                hdrLen = 16;
            }
            if (size < hdrLen) return null;

            if (type == want)
            {
                // ©lyr 里只有一个 data 盒子：4 字节 type/0 + 4 字节 locale，然后 UTF-8
                long p = pos + hdrLen;
                var inner = new byte[8];
                if (p + 8 > end) return null;
                fs.Position = p;
                if (fs.Read(inner, 0, 8) != 8) return null;
                long innerSize = BinaryPrimitives.ReadInt32BigEndian(inner.AsSpan(0, 4));
                var innerType = Encoding.ASCII.GetString(inner, 4, 4);
                if (innerType != "data" || innerSize <= 16) return null;
                int payLen = (int)(innerSize - 16);
                var payload = new byte[payLen];
                fs.Position = p + 16;
                int got = fs.Read(payload, 0, payLen);
                return got > 0 ? Encoding.UTF8.GetString(payload, 0, got).Trim() : null;
            }

            if (type is "udta" or "meta" or "ilst" or "trak" or "mdia" or "minf" or "stbl")
            {
                long childStart = pos + hdrLen;
                // meta 多了 4 字节 version/flags
                if (type == "meta") childStart += 4;
                var r = ScanAtoms(fs, childStart, pos + size - childStart, want);
                if (r is not null) return r;
            }
            pos += size;
        }
        return null;
    }
}
