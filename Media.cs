using System.Runtime.Versioning;
using Windows.Media.Control;

namespace ControlHub;

/// <summary>
/// 系统媒体传输控件（SMTC / GSMTC）读取：标题、歌手、进度、时长，并能拖动进度、播放/暂停。
/// 只对“向系统登记了媒体会话”的播放器有效（Edge、Chrome、Spotify、Windows Media Player 等）；
/// foobar2000 默认不登记，需要装组件才行。
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
public static class MediaInfo
{
    public sealed record Snapshot(string? App, string? Title, string? Artist, bool Playing, long PosMs, long DurMs, bool CanSeek);

    private static GlobalSystemMediaTransportControlsSessionManager? _mgr;
    private static readonly object _lock = new();

    private static GlobalSystemMediaTransportControlsSessionManager? Manager()
    {
        if (_mgr is not null) return _mgr;
        lock (_lock)
        {
            if (_mgr is not null) return _mgr;
            try
            {
                // 注意：这里必须同步阻塞等待，不能 await——
                // await 之后续体会跑到线程池线程上，再用这个 WinRT 对象会抛 RPC_E_WRONG_THREAD(0x8001010E)
                _mgr = GlobalSystemMediaTransportControlsSessionManager
                    .RequestAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                _mgr = null;
            }
            return _mgr;
        }
    }

    private static GlobalSystemMediaTransportControlsSession? Session()
    {
        try { return Manager()?.GetCurrentSession(); } catch { return null; }
    }

    // ── 进度外推 ────────────────────────────────────────────────────────────
    // Windows/播放器上报的 Position 并不是每秒刷新：很多播放器只在暂停、拖动、
    // 或每隔几秒才把位置同步给系统，于是手机上的进度条会“卡住不动”。
    // 这里记住上次的真实位置与时刻，播放中按经过时间把位置往后推，
    // 一秒采样一次就能一秒一跳；一旦发现播放器报的位置跳变（拖动/换曲），
    // 立刻改用新位置重新起算。
    private static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private static long _lastPos;
    private static long _lastAt;
    private static long _lastRaw;
    private static string _lastKey = "";
    private static bool _lastPlaying;

    // 播放器报的位置与推算值相差在这个范围内，当成“正常的追赶”，取较大值
    private const long NearMs = 1500;

    private static long Project(long raw, long dur, bool playing, string key)
    {
        long now = _clock.ElapsedMilliseconds;
        long pos = raw;

        bool same = key.Length > 0 && key == _lastKey;
        if (playing && same)
        {
            long projected = _lastPos + (now - _lastAt);
            bool rawMoved = raw != _lastRaw;
            bool near = Math.Abs(raw - projected) <= NearMs;

            if (!rawMoved)                // 播放器没更新位置 → 继续按时间外推
                pos = Math.Max(raw, projected);
            else if (near)                // 正常的小幅前进 → 取较大值
                pos = Math.Max(raw, projected);
            else                          // 位置跳变 → 拖动 / 换曲，以播放器为准
                pos = raw;
        }

        if (dur > 0) pos = Math.Min(pos, dur);
        if (pos < 0) pos = 0;

        if (Environment.GetEnvironmentVariable("CONTROLHUB_MEDIA_LOG") == "1")
        {
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ch-media.log"),
                    $"{DateTime.Now:HH:mm:ss.fff} raw={raw} last={_lastPos} pos={pos} playing={playing} dur={dur} key={key}{Environment.NewLine}");
            }
            catch { }
        }

        _lastPos = pos;
        _lastAt = now;
        _lastRaw = raw;
        _lastKey = key;
        _lastPlaying = playing;
        return pos;
    }

    public static Snapshot? Get()
    {
        var s = Session();
        if (s is null)
        {
            _lastKey = "";
            _lastPlaying = false;
            return null;
        }
        try
        {
            var info = s.GetPlaybackInfo();
            var tl = s.GetTimelineProperties();
            string? title = null, artist = null;
            try
            {
                var props = s.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
                title = props?.Title;
                artist = props?.Artist;
            }
            catch { }

            long pos = tl.Position.Ticks / TimeSpan.TicksPerMillisecond;
            long dur = tl.EndTime.Ticks / TimeSpan.TicksPerMillisecond;
            bool canSeek = dur > 0;
            bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string? app = null;
            try { app = s.SourceAppUserModelId; } catch { }

            // 注意：key 里不要放标题——标题经常在曲目开始几秒后才上报，
            // 一变化就会把外推基准清掉，进度条会跳回 0
            string key = $"{app}|{dur}";
            long smooth = Project(Math.Max(0, pos), Math.Max(0, dur), playing, key);

            return new Snapshot(app, title, artist, playing, smooth, Math.Max(0, dur), canSeek);
        }
        catch
        {
            return null;
        }
    }

    public static bool Seek(long posMs)
    {
        var s = Session();
        if (s is null) return false;
        try
        {
            var ok = s.TryChangePlaybackPositionAsync(posMs * TimeSpan.TicksPerMillisecond)
                      .AsTask().GetAwaiter().GetResult();
            return ok;
        }
        catch { return false; }
    }

    public static bool TogglePlayPause()
    {
        var s = Session();
        if (s is null) return false;
        try { return s.TryTogglePlayPauseAsync().AsTask().GetAwaiter().GetResult(); }
        catch { return false; }
    }
}
