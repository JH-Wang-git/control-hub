using System.Collections.Concurrent;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace ControlHub;

/// <summary>一个手机端连接。</summary>
public sealed class ClientConn
{
    public required WebSocket Socket { get; init; }
    public SemaphoreSlim SendLock { get; } = new(1, 1);

    /// <summary>连接 id（Hub 分配，用来区分多台手机）。</summary>
    public Guid Id { get; set; }

    /// <summary>这个手机是否跟随前台程序自动切页。</summary>
    public bool Auto { get; set; } = true;

    /// <summary>这个手机当前显示的页面。</summary>
    public string Page { get; set; } = "";

    /// <summary>手机最近一次上报的电量（-1 表示还没报过）。</summary>
    public int BatteryLevel { get; set; } = -1;

    /// <summary>上一次低电提醒的时间/电量档位：同一个档位不重复提醒。</summary>
    public DateTime BatteryNotifiedAt { get; set; }

    public int BatteryNotifiedLevel { get; set; }

    public string Remote { get; init; } = "";
}

public sealed class Hub
{
    private readonly ConcurrentDictionary<Guid, ClientConn> _clients = new();
    private readonly ILogger<Hub> _log;

    public Hub(ILogger<Hub> log) => _log = log;

    public int Count => _clients.Count;

    public Guid Add(ClientConn c)
    {
        var id = Guid.NewGuid();
        c.Id = id;
        _clients[id] = c;
        _log.LogInformation("client + {Remote} (total {N})", c.Remote, _clients.Count);
        return id;
    }

    public void Remove(Guid id)
    {
        if (_clients.TryRemove(id, out _)) _log.LogInformation("client - (total {N})", _clients.Count);
    }

    public IEnumerable<ClientConn> All => _clients.Values;

    // 给每帧发送一个上限：手机断网/挂起时 TCP 窗口会一直不收，
    // 原来的 CancellationToken.None 会永久挂住，而 BroadcastAsync 是串行 await，
    // 结果整个 HTTP 请求（比如保存配置）跟着一起挂住。
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(3);

    public async Task SendAsync(ClientConn c, object payload)
    {
        var json = JsonSerializer.Serialize(payload, ConfigStore.JsonOpts);
        var bytes = Encoding.UTF8.GetBytes(json);

        if (!await c.SendLock.WaitAsync(SendTimeout))
        {
            _log.LogDebug("send skipped (lock timeout) {Id}", c.Id);
            Drop(c);
            return;
        }

        try
        {
            if (c.Socket.State != WebSocketState.Open) { Drop(c); return; }
            using var cts = new CancellationTokenSource(SendTimeout);
            await c.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, cts.Token);
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "send failed");
            Drop(c);
        }
        finally { c.SendLock.Release(); }
    }

    /// <summary>把这条连接从列表里摘掉并强行断开，避免它一直拖住广播。</summary>
    private void Drop(ClientConn c)
    {
        _clients.TryRemove(c.Id, out _);
        try { c.Socket.Abort(); } catch { /* 已经断了 */ }
    }

    public async Task BroadcastAsync(object payload)
    {
        var clients = _clients.Values.ToArray();
        if (clients.Length == 0) return;
        await Task.WhenAll(clients.Select(c => SendAsync(c, payload)));
    }
}
