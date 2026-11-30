using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace ControlHub;

/// <summary>一帧系统状态，用于手机端“状态页”。</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed record StatsSnapshot
{
    public string Time { get; init; } = "";
    public double Cpu { get; init; }                 // 0..100
    public double MemUsedMb { get; init; }
    public double MemTotalMb { get; init; }
    public double MemPct { get; init; }
    public double? Gpu { get; init; }                // 0..100
    public double? GpuTemp { get; init; }
    public double? CpuTemp { get; init; }
    public double? CpuClockMhz { get; init; }        // CPU 当前主频（MHz），前端显示成 GHz
    public double? GpuMemUsedMb { get; init; }
    public double? GpuMemTotalMb { get; init; }
    public double? Fps { get; init; }
    public double? Hz { get; init; }
    public double? Volume { get; init; }             // 系统主音量 0-100
    public string? MediaTitle { get; init; }          // 正在播放的曲目/视频标题（SMTC）
    public string? MediaArtist { get; init; }
    public string? MediaApp { get; init; }            // 播放器（MSEdge / Spotify…）
    public bool MediaPlaying { get; init; }
    public long MediaPosMs { get; init; }             // 播放进度（毫秒）
    public long MediaDurMs { get; init; }             // 总时长（毫秒），0 = 未知
    public bool MediaHasLyrics { get; init; }         // 这个曲目找到 .lrc 了吗
    public string? MediaLyric { get; init; }          // 当前这一句歌词
    public string? MediaLyricTrans { get; init; }     // 译文（只有原文和译文都有时才有值）
    public string? MediaLyricNext { get; init; }      // 下一句（用来做轻微预告/动画）
    public string App { get; init; } = "";
    public string Title { get; init; } = "";
    public bool Admin { get; init; }                 // 进程是否管理员
    public bool PawnIo { get; init; }                // LHM 0.9.6 读 CPU 温度需要 PawnIO 驱动
}

/// <summary>每秒采一次 CPU / 内存 / GPU / 帧率，供状态页轮询。</summary>
public sealed class StatsCollector : BackgroundService
{
    private readonly ForegroundMonitor _monitor;
    private readonly ILogger<StatsCollector> _log;

    private Computer? _lhm;
    private IHardware? _gpuHw;
    private IHardware? _cpuHw;
    private bool _lhmBroken;
    private bool _admin;
    private bool _pawnio;

    private ulong _prevIdle, _prevKernel, _prevUser;
    private bool _haveCpuBase;

    public StatsSnapshot Current { get; private set; } = new() { Time = DateTime.Now.ToString("HH:mm:ss") };

    /// <summary>调试用：把 LibreHardwareMonitor 枚举到的 CPU/GPU 传感器原样列出来。</summary>
    public IEnumerable<object> DumpSensors()
    {
        foreach (var hw in new[] { _cpuHw, _gpuHw })
        {
            if (hw is null) continue;
            try { hw.Update(); } catch { /* ignore */ }
            foreach (var s in hw.Sensors)
                yield return new { hw = hw.HardwareType.ToString(), type = s.SensorType.ToString(), name = s.Name, value = s.Value };
        }
    }

    public StatsCollector(ForegroundMonitor monitor, ILogger<StatsCollector> log)
    {
        _monitor = monitor;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        InitSensors();
        while (!ct.IsCancellationRequested)
        {
            try { Current = Sample(); }
            catch (Exception ex) { _log.LogWarning(ex, "stats sample failed"); }

            try { await Task.Delay(1000, ct); } catch { break; }
        }
    }

    // ---------------- 传感器（LibreHardwareMonitor） ----------------

    private void InitSensors()
    {
        try
        {
            bool admin = IsAdmin();
            _admin = admin;
            _pawnio = HasPawnIo();
            _lhm = new Computer
            {
                IsCpuEnabled = admin,      // CPU 温度：要管理员 + PawnIO 驱动
                IsGpuEnabled = true,
                IsMemoryEnabled = false,
                IsMotherboardEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false
            };
            _lhm.Open();

            var found = new List<string>();
            foreach (var hw in _lhm.Hardware)
            {
                found.Add(hw.HardwareType + ":" + hw.Name);
                if (hw.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel)
                    _gpuHw = hw;
                else if (hw.HardwareType == HardwareType.Cpu)
                    _cpuHw = hw;
            }

            _log.LogInformation("sensors: admin={Admin} pawnio={PawnIo} count={N} [{List}] gpu={Gpu} cpu={Cpu}",
                admin, _pawnio, found.Count, string.Join(", ", found),
                _gpuHw?.Name ?? "none", _cpuHw?.Name ?? "none");
        }
        catch (Exception ex)
        {
            _lhmBroken = true;
            _log.LogWarning(ex, "sensors unavailable, 状态页只显示 CPU/内存");
        }
    }

    /// <summary>LibreHardwareMonitor 0.9.6 只认 PawnIO 内核驱动（WinRing0 已被移除）。
    /// 没装 PawnIO 时，即使管理员也读不到 CPU 温度。</summary>
    private static bool HasPawnIo()
    {
        try
        {
            var drv = Path.Combine(Environment.SystemDirectory, "drivers");
            if (Directory.Exists(drv))
            {
                foreach (var f in Directory.EnumerateFiles(drv, "Pawn*"))
                    return true;
            }
        }
        catch { }
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine
                .OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (k is not null) return true;
        }
        catch { }
        return false;
    }

    private static bool IsAdmin()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    // ---------------- 采样 ----------------

    private StatsSnapshot Sample()
    {
        var mem = Memory();
        double cpu = CpuPercent();

        double? gpu = null, gpuTemp = null, cpuTemp = null, gpuUsed = null, gpuTotal = null;
        double? cpuClock = null;

        if (!_lhmBroken && _lhm is not null)
        {
            try
            {
                if (_gpuHw is not null)
                {
                    _gpuHw.Update();
                    foreach (var s in _gpuHw.Sensors)
                    {
                        if (s.Value is not float v) continue;
                        switch (s.SensorType)
                        {
                            case SensorType.Load when s.Name == "GPU Core": gpu = v; break;
                            case SensorType.Temperature when s.Name == "GPU Core": gpuTemp = v; break;
                            case SensorType.SmallData when s.Name == "GPU Memory Used": gpuUsed = v; break;
                            case SensorType.SmallData when s.Name == "GPU Memory Total": gpuTotal = v; break;
                        }
                    }
                }

                if (_cpuHw is not null)
                {
                    _cpuHw.Update();
                    float? pkg = null, max = null;
                    // 主频：混合架构的 Intel 里 LHM 把核心叫 "P-Core #1" / "E-Core #1"，
                    // 老型号才叫 "CPU Core #1"；取 P 核优先（E 核频率低，混在一起平均没意义）
                    double pSum = 0, eSum = 0, cSum = 0;
                    int pN = 0, eN = 0, cN = 0;
                    foreach (var s in _cpuHw.Sensors)
                    {
                        if (s.Value is not float v) continue;
                        if (s.SensorType == SensorType.Temperature)
                        {
                            if (s.Name == "CPU Package") pkg = v;
                            else if (s.Name == "Core Max") max = v;
                            continue;
                        }
                        if (s.SensorType != SensorType.Clock) continue;
                        var nm = s.Name;
                        if (nm.StartsWith("P-Core", StringComparison.Ordinal)) { pSum += v; pN++; }
                        else if (nm.StartsWith("CPU Core", StringComparison.Ordinal)) { cSum += v; cN++; }
                        else if (nm.StartsWith("E-Core", StringComparison.Ordinal)) { eSum += v; eN++; }
                    }
                    cpuTemp = pkg ?? max;
                    if (pN > 0) cpuClock = pSum / pN;
                    else if (cN > 0) cpuClock = cSum / cN;
                    else if (eN > 0) cpuClock = eSum / eN;
                }
            }
            catch { /* 单次失败不影响其它指标 */ }
        }

        var (fps, hz) = DwmFrameRate();
        // 真帧率优先用 RTSS 共享内存（它钩住的是游戏自己，DWM 那个在 Win11 上根本拿不到数据）
        var rtss = RivaTuner.TryRead(_monitor.ProcessName);
        if (rtss is { } rt) fps = Math.Round(rt.Fps, 0);
        var media = MediaInfo.Get();
        // foobar2000 等播放器通过 foo_smtc 组件把「正在播放的文件路径」写到 state.txt；
        // SMTC 拿不到路径，所以内嵌歌词要靠这一步。
        var bridge = MediaBridge.Read();
        var mediaPath = string.IsNullOrWhiteSpace(bridge?.Path) ? null : bridge!.Path;
        var lyric = media is null
            ? (Has: false, Line: (string?)null, Next: (string?)null, Trans: (string?)null)
            : Lyrics.At(mediaPath, media.Title, media.Artist, media.PosMs);

        return new StatsSnapshot
        {
            Time = DateTime.Now.ToString("HH:mm:ss"),
            Cpu = Math.Round(cpu, 1),
            MemUsedMb = Math.Round(mem.used, 1),
            MemTotalMb = Math.Round(mem.total, 1),
            MemPct = mem.total > 0 ? Math.Round(mem.used / mem.total * 100, 1) : 0,
            Gpu = gpu is null ? null : Math.Round(gpu.Value, 1),
            GpuTemp = gpuTemp is null ? null : Math.Round(gpuTemp.Value, 1),
            CpuTemp = cpuTemp is null ? null : Math.Round(cpuTemp.Value, 1),
            CpuClockMhz = cpuClock is null ? null : Math.Round(cpuClock.Value, 0),
            GpuMemUsedMb = gpuUsed is null ? null : Math.Round(gpuUsed.Value, 0),
            GpuMemTotalMb = gpuTotal is null ? null : Math.Round(gpuTotal.Value, 0),
            Fps = fps,
            Volume = VolumeControl.GetPercent(),
            MediaTitle = media?.Title,
            MediaArtist = media?.Artist,
            MediaApp = media?.App,
            MediaPlaying = media?.Playing ?? false,
            MediaPosMs = media?.PosMs ?? 0,
            MediaDurMs = media?.DurMs ?? 0,
            MediaHasLyrics = lyric.Has,
            MediaLyric = lyric.Line,
            MediaLyricTrans = lyric.Trans,
            MediaLyricNext = lyric.Next,
            Hz = hz,
            App = _monitor.ProcessName,
            Title = _monitor.WindowTitle,
            Admin = _admin,
            PawnIo = _pawnio
        };
    }

    private double CpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;

        ulong i = FileTimeToU64(idle), k = FileTimeToU64(kernel), u = FileTimeToU64(user);
        if (!_haveCpuBase)
        {
            _prevIdle = i; _prevKernel = k; _prevUser = u;
            _haveCpuBase = true;
            return 0;
        }

        ulong di = i - _prevIdle, dk = k - _prevKernel, du = u - _prevUser;
        _prevIdle = i; _prevKernel = k; _prevUser = u;

        // kernel 时间包含 idle，所以总时间 = kernel + user
        ulong total = dk + du;
        if (total == 0) return 0;
        return Math.Clamp((total - di) / (double)total * 100.0, 0, 100);
    }

    private static (double used, double total) Memory()
    {
        var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref st)) return (0, 0);
        return ((st.ullTotalPhys - st.ullAvailPhys) / 1048576.0, st.ullTotalPhys / 1048576.0);
    }

    // ---------------- 帧率（DWM 合成） ----------------

    private ulong _prevFrames;
    private ulong _prevQpc;
    private double? _lastFps;

    private (double? fps, double? hz) DwmFrameRate()
    {
        try
        {
            var info = new DWM_TIMING_INFO { cbSize = (uint)Marshal.SizeOf<DWM_TIMING_INFO>() };
            int hr = DwmGetCompositionTimingInfo(IntPtr.Zero, ref info);
            if (hr != 0) return (_lastFps, RefreshHz());

            double hz = info.rateCompose.uiDenominator != 0
                ? (double)info.rateCompose.uiNumerator / info.rateCompose.uiDenominator
                : (info.rateRefresh.uiDenominator != 0
                    ? (double)info.rateRefresh.uiNumerator / info.rateRefresh.uiDenominator
                    : 0);

            double? fps = _lastFps;
            if (_prevQpc != 0 && info.qpcVBlank > _prevQpc)
            {
                ulong dq = info.qpcVBlank - _prevQpc;
                ulong df = info.cFramesDisplayed - _prevFrames;
                double sec = dq / (double)PerformanceFrequency;
                if (sec > 0.05) fps = _lastFps = Math.Round(df / sec, 1);
            }

            _prevQpc = info.qpcVBlank;
            _prevFrames = info.cFramesDisplayed;

            return (fps, hz > 0 ? Math.Round(hz, 1) : null);
        }
        catch { return (_lastFps, null); }
    }

    private static double? _hzCache;

    /// <summary>主显示器刷新率（DWM 合成信息拿不到时的兜底）。</summary>
    private static double? RefreshHz()
    {
        if (_hzCache is not null) return _hzCache;
        try
        {
            var dm = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettingsW(null, -1, ref dm) && dm.dmDisplayFrequency > 1)
                _hzCache = dm.dmDisplayFrequency;
        }
        catch { }
        return _hzCache;
    }

    private static readonly long PerformanceFrequency = QueryPerformanceFrequencyValue();    private static long QueryPerformanceFrequencyValue()
    {
        QueryPerformanceFrequency(out long f);
        return f > 0 ? f : 10_000_000;
    }

    // ---------------- P/Invoke ----------------

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

    private static ulong FileTimeToU64(FILETIME t) => ((ulong)t.dwHighDateTime << 32) | t.dwLowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UNSIGNED_RATIO { public uint uiNumerator; public uint uiDenominator; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_TIMING_INFO
    {
        public uint cbSize;
        public UNSIGNED_RATIO rateRefresh;
        public ulong qpcRefreshPeriod;
        public UNSIGNED_RATIO rateCompose;
        public ulong qpcVBlank;
        public ulong cRefresh;
        public uint cDXRefresh;
        public ulong qpcCompose;
        public ulong cFrame;
        public uint cDXPresent;
        public ulong cRefreshFrame;
        public ulong cFrameSubmitted;
        public uint cDXPresentSubmitted;
        public ulong cFrameConfirmed;
        public uint cDXPresentConfirmed;
        public ulong cRefreshConfirmed;
        public uint cDXRefreshConfirmed;
        public ulong cFramesLate;
        public uint cFramesOutstanding;
        public ulong cFrameDisplayed;
        public ulong qpcFrameDisplayed;
        public ulong cRefreshFrameDisplayed;
        public ulong cFrameComplete;
        public ulong qpcFrameComplete;
        public ulong cFramePending;
        public ulong qpcFramePending;
        public ulong cFramesDisplayed;
        public ulong cFramesComplete;
        public ulong cFramesPending;
        public ulong cFramesAvailable;
        public ulong cFramesDropped;
        public ulong cFramesMissed;
        public ulong cRefreshNextDisplayed;
        public ulong cRefreshNextPresented;
        public ulong cRefreshesDisplayed;
        public ulong cRefreshesPresented;
        public ulong cRefreshStarted;
        public ulong cPixelsReceived;
        public ulong cPixelsDrawn;
        public ulong cBuffersEmpty;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public short dmOrientation;
        public short dmPaperSize;
        public short dmPaperLength;
        public short dmPaperWidth;
        public short dmScale;
        public short dmCopies;
        public short dmDefaultSource;
        public short dmPrintQuality;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll")]
    private static extern bool QueryPerformanceFrequency(out long freq);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO info);
}
