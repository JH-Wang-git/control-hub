namespace ControlHub;

/// <summary>
/// 手机（安卓壳）最近一次上报的电量信息，给 /api/info 用：
/// 用来确认「手机到底有没有把电量送过来、阈值是多少、是不是在充电」。
/// </summary>
public static class PhoneStatus
{
    private static readonly object Gate = new();

    private static int _level = -1;
    private static int _threshold = 30;
    private static bool _charging;
    private static DateTime _at;

    public static void Update(int level, int threshold, bool charging)
    {
        lock (Gate)
        {
            _level = level;
            _threshold = threshold;
            _charging = charging;
            _at = DateTime.Now;
        }
    }

    public static object? Snapshot()
    {
        lock (Gate)
        {
            if (_at == default) return null;      // 还没有手机报过
            return new
            {
                level = _level,
                threshold = _threshold,
                charging = _charging,
                at = _at.ToString("yyyy-MM-dd HH:mm:ss"),
                secondsAgo = (int)(DateTime.Now - _at).TotalSeconds,
                low = !_charging && _level <= _threshold
            };
        }
    }
}
