using System.IO.MemoryMappedFiles;

namespace ControlHub;

/// <summary>
/// 从 RivaTuner Statistics Server 的共享内存 RTSSSharedMemoryV2 读真实帧率。
///
/// RTSS 会在每个被它钩住的 3D 程序（D3D9/11/12、Vulkan、OpenGL）里累计帧数，
/// MSI Afterburner 的 OSD 和一堆监控软件读的就是这块命名共享内存。
/// 这里只做「只读」访问：
///   · 必须用 Read 权限打开——用默认的读写权限会被拒绝（映射是按 RTSS 的 ACL 建的）；
///   · 不写任何字段，不改配置，不动 RTSS 的安装。
/// 拿到的是「前台那个进程」的帧率；RTSS 没在跑或没有 3D 程序时为 null。
/// </summary>
public static class RivaTuner
{
    private const string MapName = "RTSSSharedMemoryV2";
    private const uint Signature = 0x52545353;   // 'RTSS'（小端）
    private const int NameMax = 260;

    // 只读视图；打开失败后 5 秒内不再重试，免得每秒抛异常
    private static MemoryMappedFile? _map;
    private static MemoryMappedViewAccessor? _view;
    private static DateTime _retryAfter = DateTime.MinValue;

    // 上一次采样的差值基准（按进程算瞬时帧率，而不是整段平均值）
    private static int _prevPid;
    private static uint _prevFrames;
    private static uint _prevTime1;

    /// <summary>最近一次读到的帧率与来源进程；读不到返回 null。</summary>
    public static (double Fps, string Process)? TryRead(string? foregroundProcess)
    {
        var v = View();
        if (v is null) return null;

        try
        {
            if (v.ReadUInt32(0) != Signature) return null;

            int entrySize = (int)v.ReadUInt32(8);
            int arrOffset = (int)v.ReadUInt32(12);
            int arrSize = (int)v.ReadUInt32(16);
            // 一条记录至少要有 pid + 260 字节名字 + flags + time0 + time1 + frames
            if (entrySize < 288 || arrOffset <= 0 || arrSize <= 0) return null;

            int now = Environment.TickCount;
            var name = new byte[NameMax];

            (double Fps, string Process, uint Frames, uint Time1, uint Pid)? best = null;
            (double Fps, string Process, uint Frames, uint Time1, uint Pid)? any = null;

            for (int i = 0; i < arrSize; i++)
            {
                int o = arrOffset + i * entrySize;
                uint pid = v.ReadUInt32(o);
                if (pid == 0) continue;                                // dwProcessID == 0 → 空槽

                uint frames = v.ReadUInt32(o + 276);                   // dwFrames
                if (frames < 2) continue;

                uint t0 = v.ReadUInt32(o + 268);                        // dwTime0
                uint t1 = v.ReadUInt32(o + 272);                        // dwTime1
                if (t1 <= t0) continue;
                if (unchecked(now - (int)t1) > 3000) continue;          // 3 秒内没有新帧，说明已经停了

                v.ReadArray(o + 4, name, 0, NameMax);                   // szName（完整路径）
                string path = System.Text.Encoding.ASCII.GetString(name);
                int z = path.IndexOf('\0');
                if (z >= 0) path = path[..z];
                if (path.Length == 0) continue;

                double fps = frames * 1000.0 / (t1 - t0);
                var item = (fps, System.IO.Path.GetFileName(path), frames, t1, pid);

                // 前台进程匹配是最准的（就是用户眼前那个程序）；
                // 匹配不到时才退一步：只接受「1.5 秒内还在出帧」的条目，
                // 免得在桌面上显示某个后台程序的历史帧率。
                if (unchecked(now - (int)t1) <= 1500)
                {
                    if (any is null) any = item;
                    else if (item.Item4 > any.Value.Item4) any = item;
                }
                if (string.IsNullOrEmpty(foregroundProcess)) continue;
                if (string.Equals(item.Item2, foregroundProcess + ".exe", StringComparison.OrdinalIgnoreCase))
                    best = item;
            }

            // 只认前台那个进程：桌面/资源管理器在前台时就不该显示某个后台程序的帧率
            var hit = string.IsNullOrEmpty(foregroundProcess) ? any : best;
            if (hit is null) return null;

            double value = hit.Value.Fps;

            // 用两次采样之间的增量算瞬时值，比整段平均更跟手（同一进程才比较）
            if (_prevPid == (int)hit.Value.Pid && _prevFrames > 0 && hit.Value.Frames >= _prevFrames
                && hit.Value.Time1 > _prevTime1)
            {
                double sec = (hit.Value.Time1 - _prevTime1) / 1000.0;
                if (sec >= 0.2)
                {
                    double delta = (hit.Value.Frames - _prevFrames) / sec;
                    // 只在前台程序还在稳定出帧时用瞬时值：偏离平均值太远（切后台、加载、暂停）
                    // 就退回整段平均，避免数字乱跳
                    if (delta > 0.5 && delta > value * 0.5 && delta < value * 2.0) value = delta;
                }
            }
            _prevPid = (int)hit.Value.Pid;
            _prevFrames = hit.Value.Frames;
            _prevTime1 = hit.Value.Time1;

            if (value is < 0.5 or > 1000) return null;
            return (Math.Round(value, 1), hit.Value.Process);
        }
        catch
        {
            Release();     // 映射失效（RTSS 退出）→ 关掉，下次重新打开
            return null;
        }
    }

    private static MemoryMappedViewAccessor? View()
    {
        if (_view is not null) return _view;
        if (DateTime.UtcNow < _retryAfter) return null;

        try
        {
            _map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            return _view;
        }
        catch
        {
            _retryAfter = DateTime.UtcNow.AddSeconds(5);
            Release();
            return null;
        }
    }

    private static void Release()
    {
        try { _view?.Dispose(); } catch { }
        try { _map?.Dispose(); } catch { }
        _view = null;
        _map = null;
        _prevPid = 0;
        _prevFrames = 0;
        _prevTime1 = 0;
    }
}
