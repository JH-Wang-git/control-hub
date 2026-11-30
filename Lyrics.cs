using System.Globalization;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace ControlHub;

/// <summary>
/// 歌词：优先读音频文件里的内嵌歌词（FLAC/Ogg 的 LYRICS 标签、MP3 的 USLT/SYLT、M4A 的 ©lyr），
/// 没有内嵌歌词时退回「歌词文件夹」里的 .lrc。
/// 两条来源都解析成同一套「时间戳 → 一句词」，按当前播放进度取正在唱的那一行。
/// .lrc 的文件名规则（不分大小写）：`歌手 - 歌名.lrc`、`歌名 - 歌手.lrc`、`歌名.lrc`，
/// 都没有时退回「文件名里含歌名」的那个（多个时优先含歌手的）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class Lyrics
{
    private sealed class Entry
    {
        public long Stamp;
        public int OffsetMs;
        public List<(int Ms, string Text, string? Trans)> Lines = new();
    }

    private static string _folder = "";
    private static List<string> _files = new();
    private static readonly Dictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex TagRx = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex OffsetRx = new(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string Folder => _folder;

    /// <summary>最近的歌词来源，便于在日志/调试里看清楚是内嵌还是 .lrc。</summary>
    public static string LastSource { get; private set; } = "";

    public static void UseFolder(string folder)
    {
        _folder = folder;
        try { Directory.CreateDirectory(folder); } catch { /* 只读目录也不影响其它功能 */ }
        _files = Snapshot();
    }

    /// <summary>重新扫一遍目录（管理页点「重新扫描」时用）。</summary>
    public static int Rescan()
    {
        _files = Snapshot();
        return _files.Count;
    }

    public static int Count => _files.Count;

    private static List<string> Snapshot()
    {
        try
        {
            return Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "*.lrc").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new List<string>();
        }
        catch { return new List<string>(); }
    }

    /// <summary>取某个曲目的当前歌词行；没有歌词返回 has=false。</summary>
    public static (bool Has, string? Line, string? Next, string? Trans) At(string? title, string? artist, long posMs)
        => At(null, title, artist, posMs);

    /// <summary>
    /// 取某个曲目的当前歌词行。path 是正在播放的文件（可为 null）：
    /// 有路径先看内嵌歌词，没有再按歌名/歌手去 .lrc 目录里找。
    /// 返回值里的 Trans 是「译文」——只有原文和译文同时存在时才有值。
    /// </summary>
    public static (bool Has, string? Line, string? Next, string? Trans) At(string? path, string? title, string? artist, long posMs)
    {
        Entry? embedded = null;
        Entry? lrcEntry = null;

        if (!string.IsNullOrWhiteSpace(path)) embedded = LoadEmbedded(path);

        if (!string.IsNullOrWhiteSpace(title))
        {
            var lrc = FindFile(title.Trim(), (artist ?? "").Trim());
            if (lrc is not null) lrcEntry = Load(lrc);
        }

        // 有内嵌歌词时优先内嵌；但如果 .lrc 里是「原文 + 译文」的双语文件，
        // 就用 .lrc——否则用户放的双语歌词永远没机会显示译文。
        Entry? entry;
        string source;
        bool embOk = embedded is not null && embedded.Lines.Count > 0;
        bool lrcOk = lrcEntry is not null && lrcEntry.Lines.Count > 0;
        bool lrcBilingual = lrcOk && HasTrans(lrcEntry!);

        if (lrcBilingual) { entry = lrcEntry; source = "lrc"; }
        else if (embOk) { entry = embedded; source = "embedded"; }
        else if (lrcOk) { entry = lrcEntry; source = "lrc"; }
        else return (false, null, null, null);

        LastSource = source;

        if (entry is null || entry.Lines.Count == 0) return (false, null, null, null);

        long ms = posMs + entry.OffsetMs;
        int idx = -1;
        int lo = 0, hi = entry.Lines.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (entry.Lines[mid].Ms <= ms) { idx = mid; lo = mid + 1; }
            else hi = mid - 1;
        }

        if (idx < 0) return (true, null, entry.Lines[0].Text, null);      // 前奏：还没到第一句
        var line = entry.Lines[idx];
        var next = idx + 1 < entry.Lines.Count ? entry.Lines[idx + 1].Text : null;
        return (true, line.Text, next, line.Trans);
    }

    private static bool HasTrans(Entry e)
    {
        foreach (var l in e.Lines)
            if (!string.IsNullOrWhiteSpace(l.Trans)) return true;
        return false;
    }

    private static string? FindFile(string title, string artist)
    {
        if (_files.Count == 0) _files = Snapshot();
        if (_files.Count == 0) return null;

        var candidates = new List<string>();
        if (artist.Length > 0)
        {
            candidates.Add($"{artist} - {title}.lrc");
            candidates.Add($"{title} - {artist}.lrc");
        }
        candidates.Add($"{title}.lrc");

        foreach (var want in candidates)
        {
            foreach (var f in _files)
            {
                if (string.Equals(Path.GetFileName(f), want, StringComparison.OrdinalIgnoreCase)) return f;
            }
        }

        // 退化：文件名里含歌名（先挑同时含歌手的）
        string? loose = null;
        foreach (var f in _files)
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (name.IndexOf(title, StringComparison.OrdinalIgnoreCase) < 0) continue;
            if (artist.Length > 0 && name.IndexOf(artist, StringComparison.OrdinalIgnoreCase) >= 0) return f;
            loose ??= f;
        }
        return loose;
    }

    /// <summary>内嵌歌词：按文件 mtime 缓存解析结果。</summary>
    private static Entry? LoadEmbedded(string audioPath)
    {
        try
        {
            if (!File.Exists(audioPath)) return null;
            var key = audioPath + "::embedded";
            var stamp = File.GetLastWriteTimeUtc(audioPath).Ticks;
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp) return cached;

            var text = EmbeddedLyrics.Read(audioPath);
            if (string.IsNullOrWhiteSpace(text)) return null;

            var entry = Parse(text);
            entry.Stamp = stamp;
            Cache[key] = entry;
            return entry;
        }
        catch { return null; }
    }

    private static Entry? Load(string path)
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path).Ticks;
            if (Cache.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached;

            var entry = Parse(File.ReadAllText(path, DetectEncoding(path)));
            entry.Stamp = stamp;
            Cache[path] = entry;
            return entry;
        }
        catch { return null; }
    }

    /// <summary>把 LRC 文本解析成「时间戳 → 一句词」。没有时间戳的行会被忽略。</summary>
    private static Entry Parse(string text)
    {
        var entry = new Entry();

        var off = OffsetRx.Match(text);
        if (off.Success && int.TryParse(off.Groups[1].Value, out var ov)) entry.OffsetMs = ov;

        var raw = new List<(int Ms, string Text)>();

        foreach (var line0 in text.Split('\n'))
        {
            var line = line0.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;

            var tags = TagRx.Matches(line);
            if (tags.Count == 0) continue;

            var content = TagRx.Replace(line, "").Trim();
            if (content.Length == 0) continue;                       // [ti:] [ar:] 这类元信息

            foreach (Match t in tags)
            {
                int min = int.Parse(t.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture);
                int frac = 0;
                if (t.Groups[3].Success)
                {
                    var fs = t.Groups[3].Value;
                    frac = int.Parse(fs, CultureInfo.InvariantCulture);
                    frac = fs.Length switch { 1 => frac * 100, 2 => frac * 10, _ => frac };
                }
                raw.Add((min * 60000 + sec * 1000 + frac, content));
            }
        }

        // 稳定排序：同一时间戳的「原文 / 译文」两行要保持文件里的先后顺序
        raw = raw.OrderBy(x => x.Ms).ToList();

        for (int i = 0; i < raw.Count; i++)
        {
            var (ms, txt) = raw[i];
            string? trans = null;

            // 1) 行内分隔符：一句里同时有原文和译文
            var inline = SplitInline(txt);
            if (inline is not null)
            {
                txt = inline.Value.Text;
                trans = inline.Value.Trans;
            }

            // 2) 同一时间戳（±500ms）的下一句，若文字系统不同，当作译文
            if (trans is null && i + 1 < raw.Count)
            {
                var nx = raw[i + 1];
                if (Math.Abs(nx.Ms - ms) <= 500
                    && !string.Equals(nx.Text, txt, StringComparison.Ordinal)
                    && ScriptDiffers(txt, nx.Text))
                {
                    trans = nx.Text;
                    i++;                                             // 译文这一行已被合并，跳过
                }
            }

            entry.Lines.Add((ms, txt, trans));
        }

        return entry;
    }

    /// <summary>把「原文 / 译文」这类行内分隔拆成两段；两段文字系统相同则不分。</summary>
    private static (string Text, string? Trans)? SplitInline(string s)
    {
        foreach (var sep in new[] { " // ", " / ", " — ", " – " })
        {
            int at = s.IndexOf(sep, StringComparison.Ordinal);
            if (at <= 0) continue;
            var a = s[..at].Trim();
            var b = s[(at + sep.Length)..].Trim();
            if (a.Length == 0 || b.Length == 0) continue;
            if (!ScriptDiffers(a, b)) continue;
            return (a, b);
        }
        return null;
    }

    private static bool IsCjk(char c) =>
        c is >= '\u4E00' and <= '\u9FFF' || c is >= '\u3400' and <= '\u4DBF'
        || c is >= '\u3040' and <= '\u30FF' || c is >= '\uAC00' and <= '\uD7AF';

    private static (int Cjk, int Latin) ScriptCount(string s)
    {
        int cjk = 0, latin = 0;
        foreach (var c in s)
        {
            if (IsCjk(c)) cjk++;
            else if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') latin++;
        }
        return (cjk, latin);
    }

    private static bool ScriptDiffers(string a, string b)
    {
        var (ca, la) = ScriptCount(a);
        var (cb, lb) = ScriptCount(b);
        if (ca + la == 0 || cb + lb == 0) return false;
        bool aCjk = ca > 0 && ca >= la;
        bool bCjk = cb > 0 && cb >= lb;
        return aCjk != bCjk;
    }

    private static Encoding DetectEncoding(string path)
    {
        try
        {
            var head = new byte[3];
            using var fs = File.OpenRead(path);
            int n = fs.Read(head, 0, 3);
            if (n == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) return new UTF8Encoding(false);
            if (n == 2 && head[0] == 0xFF && head[1] == 0xFE) return Encoding.Unicode;
            if (n == 2 && head[0] == 0xFE && head[1] == 0xFF) return Encoding.BigEndianUnicode;
        }
        catch { }
        return Encoding.UTF8;
    }
}
