using System.Collections.Concurrent;

namespace ControlHub;

/// <summary>
/// 「按住不放」按钮的按键登记表：手指按下时 keydown，抬手时 keyup。
/// 断线时统一松开，避免键卡住。
/// </summary>
public static class Holds
{
    private sealed record Entry(Guid Conn, List<string> Keys);

    private static readonly ConcurrentDictionary<string, Entry> _held = new();

    private static string Key(Guid conn, string pageId, string buttonId) => $"{conn}|{pageId}|{buttonId}";

    /// <summary>登记并返回 true；已经按着则返回 false（避免重复 keydown）。</summary>
    public static bool TryBegin(Guid conn, string pageId, string buttonId, List<string> keys)
    {
        return _held.TryAdd(Key(conn, pageId, buttonId), new Entry(conn, keys));
    }

    /// <summary>取消登记并返回要松开的键；没按着返回 null。</summary>
    public static List<string>? End(Guid conn, string pageId, string buttonId)
    {
        return _held.TryRemove(Key(conn, pageId, buttonId), out var e) ? e.Keys : null;
    }

    /// <summary>连接断开时把手上的键全松开。</summary>
    public static List<List<string>> ReleaseConn(Guid conn)
    {
        var result = new List<List<string>>();
        foreach (var kv in _held)
        {
            if (kv.Value.Conn != conn) continue;
            if (_held.TryRemove(kv.Key, out var e)) result.Add(e.Keys);
        }
        return result;
    }
}
