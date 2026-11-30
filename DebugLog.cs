namespace ControlHub;

/// <summary>
/// 前端诊断信息（拖动条起没起来、连接状态之类）的环形缓冲。
/// 手机端不方便看控制台，把它丢到这里，用 GET /api/debug 就能读回来。
/// </summary>
public static class DebugLog
{
    private const int Max = 200;
    private static readonly object Gate = new();
    private static readonly Queue<string> Lines = new();

    public static void Add(string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {msg}";
        lock (Gate)
        {
            Lines.Enqueue(line);
            while (Lines.Count > Max) Lines.Dequeue();
        }
    }

    public static string[] Snapshot()
    {
        lock (Gate) return Lines.ToArray();
    }

    public static void Clear()
    {
        lock (Gate) Lines.Clear();
    }
}
