using System.Globalization;

namespace ControlHub;

/// <summary>
/// 读取 foobar2000 的 foo_smtc 组件写出的桥接状态文件
/// （%LOCALAPPDATA%\foo_smtc\state.txt，每秒覆盖一次）。
///
/// SMTC 只能拿到歌名/歌手/进度，拿不到文件路径，所以「内嵌歌词」要靠这个文件：
/// 组件把正在播放的文件路径一起写进来，ControlHub 读路径后自己解标签。
/// </summary>
public sealed class BridgeSnapshot
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Path { get; init; } = "";
    public long PosMs { get; init; }
    public long DurMs { get; init; }
    public bool Playing { get; init; }
    public bool HasTrack { get; init; }
}

public static class MediaBridge
{
    private static readonly string Dir =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "foo_smtc");

    private static readonly string StatePath = System.IO.Path.Combine(Dir, "state.txt");

    /// <summary>状态文件超过这个时间没更新就当没有（foobar 退出后会停写）。</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(6);

    public static string FilePath => StatePath;

    /// <summary>读一次桥接状态；文件不存在、太旧或解析失败都返回 null。</summary>
    public static BridgeSnapshot? Read()
    {
        try
        {
            if (!File.Exists(StatePath)) return null;
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(StatePath);
            if (age > Fresh) return null;

            string text;
            using (var fs = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, System.Text.Encoding.UTF8))
                text = reader.ReadToEnd();

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                map[line[..eq].Trim()] = line[(eq + 1)..];
            }

            long Num(string key)
                => map.TryGetValue(key, out var v) && long.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

            var path = map.TryGetValue("path", out var p) ? NativePath(p) : "";

            return new BridgeSnapshot
            {
                Title = map.TryGetValue("title", out var t) ? t : "",
                Artist = map.TryGetValue("artist", out var a) ? a : "",
                Path = path,
                PosMs = Num("pos_ms"),
                DurMs = Num("dur_ms"),
                Playing = Num("playing") != 0,
                HasTrack = Num("has_track") != 0,
            };
        }
        catch { return null; }
    }

    /// <summary>组件写出来的是 foobar 的 URI（file://D:\…），转回本地路径。</summary>
    private static string NativePath(string raw)
    {
        var s = raw.Trim();
        if (s.Length == 0) return "";
        if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            s = s[7..];
            // file:///D:/x → /D:/x
            if (s.Length > 2 && s[0] == '/' && s[2] == ':') s = s[1..];
        }
        try { s = Uri.UnescapeDataString(s); } catch { }
        if (s.Contains('/') && !s.Contains('\\')) s = s.Replace('/', '\\');
        return s;
    }
}
