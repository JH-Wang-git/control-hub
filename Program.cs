using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using ControlHub;
using Microsoft.Extensions.FileProviders;

// 只允许一个实例：再点一次快捷方式只弹个提示，而不是端口冲突后静默退出
// 开发时可以设 CONTROLHUB_ALLOW_MULTI=1 让第二个实例跑在别的端口上做调试
bool allowMulti = Environment.GetEnvironmentVariable("CONTROLHUB_ALLOW_MULTI") is "1" or "true";
Mutex? singleInstance = null;
if (!allowMulti)
{
    singleInstance = new Mutex(true, @"Local\ControlHub.SingleInstance", out bool firstInstance);
    if (!firstInstance)
    {
        MessageBox.Show("ControlHub 已经在运行了（看右下角托盘图标）。", "ControlHub",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
        return;
    }
}

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o =>
{
    o.SingleLine = true;
    o.TimestampFormat = "HH:mm:ss ";
    o.ColorBehavior = Microsoft.Extensions.Logging.Console.LoggerColorBehavior.Disabled;
});
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

var contentRoot = builder.Environment.ContentRootPath;

// 配置与上传的图片单独放在程序目录之外的 config 文件夹：
//   D:\DSH\Software\control-hub\config\config.json
//   D:\DSH\Software\control-hub\config\uploads\
// 这样重新编译 / 重新发布（只覆盖 dist）不会碰掉用户自己的配置。
static string ResolveDataDir(string contentRoot)
{
    var env = Environment.GetEnvironmentVariable("CONTROLHUB_HOME");
    if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env.Trim());

    var self = Path.Combine(contentRoot, "config");
    if (Directory.Exists(self) && CanWrite(self)) return self;

    var parent = Directory.GetParent(contentRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    if (parent is not null)
    {
        var sibling = Path.Combine(parent.FullName, "config");
        if (Directory.Exists(sibling) && CanWrite(sibling)) return sibling;
    }

    // 装在 Program Files / 别的只读目录里时，配置放到当前用户自己的目录下
    if (!CanWrite(self))
    {
        var local = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ControlHub");
        if (CanWrite(local)) return local;
    }
    return self;
}

static bool CanWrite(string dir)
{
    try
    {
        Directory.CreateDirectory(dir);
        var probe = Path.Combine(dir, ".probe-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllText(probe, "x");
        File.Delete(probe);
        return true;
    }
    catch
    {
        return false;
    }
}

var dataDir = ResolveDataDir(contentRoot);
Directory.CreateDirectory(dataDir);
var configPath = Path.Combine(dataDir, "config.json");

var store = new ConfigStore(configPath);
store.Load();

var port = store.Current.Port > 0 ? store.Current.Port : 8080;
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddSingleton(store);
builder.Services.AddSingleton<ActionRunner>();
builder.Services.AddSingleton<Hub>();
builder.Services.AddSingleton<ForegroundMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ForegroundMonitor>());
builder.Services.AddSingleton<StatsCollector>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StatsCollector>());

// 上传的图片也放在 config\uploads，用 /uploads 映射出去
var uploadDir = Path.Combine(dataDir, "uploads");
Directory.CreateDirectory(uploadDir);

// 歌词文件夹：把「歌手 - 歌名.lrc」放进来就能自动显示歌词
Lyrics.UseFolder(Path.Combine(dataDir, "lyrics"));

var app = builder.Build();

var hub = app.Services.GetRequiredService<Hub>();
var runner = app.Services.GetRequiredService<ActionRunner>();
var monitor = app.Services.GetRequiredService<ForegroundMonitor>();
var stats = app.Services.GetRequiredService<StatsCollector>();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ControlHub");

// ---------------- 令牌校验 ----------------
// 令牌留空 = 关闭验证（用户可在管理页自己改或清空）
app.Use(async (ctx, next) =>
{
    var path = ctx.Request.Path.Value ?? "/";
    var needAuth = path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                   || path.Equals("/ws", StringComparison.OrdinalIgnoreCase);
    var expected = store.Current.Token;
    if (needAuth && !string.IsNullOrEmpty(expected))
    {
        var token = ctx.Request.Query["t"].ToString();
        if (string.IsNullOrEmpty(token)) token = ctx.Request.Headers["X-Token"].ToString();
        if (!string.Equals(token, expected, StringComparison.Ordinal))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await ctx.Response.WriteAsJsonAsync(new { error = "bad token" });
            return;
        }
    }
    await next();
});

app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

// 手机端页面与脚本每次都要重新取：否则手机上会一直跑旧缓存，改了逻辑看不到效果
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "";
    if (p is "/" or "/index.html" or "/admin.html" or "/app.js" or "/style.css" or "/manifest.json")
    {
        ctx.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
        ctx.Response.Headers["Pragma"] = "no-cache";
        ctx.Response.Headers["Expires"] = "0";
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

// 用户上传的图片（背景、图标）在 config\uploads 里，挂在 /uploads 下
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploadDir),
    RequestPath = "/uploads"
});

// ---------------- REST ----------------

app.MapGet("/api/state", (HttpContext ctx) =>
{
    var cfg = store.Current;
    var page = ResolvePageForApp(cfg, monitor.ProcessName) ?? cfg.DefaultPage;
    return Results.Json(new
    {
        token = cfg.Token,
        port = cfg.Port,
        defaultPage = cfg.DefaultPage,
        pages = cfg.Pages,
        mappings = cfg.Mappings,
        activeApp = monitor.ProcessName,
        windowTitle = monitor.WindowTitle,
        currentPage = page,
        clients = hub.Count,
        machine = Environment.MachineName
    }, ConfigStore.JsonOpts);
});

app.MapGet("/api/config", () => Results.Json(store.Current, ConfigStore.JsonOpts));

app.MapPut("/api/config", async (HttpContext ctx) =>
{
    AppConfig? cfg;
    try { cfg = await ctx.Request.ReadFromJsonAsync<AppConfig>(ConfigStore.JsonOpts); }
    catch (Exception ex) { return Results.BadRequest(new { error = "JSON 解析失败: " + ex.Message }); }
    if (cfg is null) return Results.BadRequest(new { error = "空配置" });

    if (cfg.Pages.Count == 0) return Results.BadRequest(new { error = "至少要有一个页面" });
    if (cfg.Pages.Select(p => p.Id).Distinct().Count() != cfg.Pages.Count)
        return Results.BadRequest(new { error = "页面 id 有重复" });

    store.Save(cfg);
    try
    {
        await hub.BroadcastAsync(new
        {
            type = "config",
            pages = cfg.Pages,
            mappings = cfg.Mappings,
            defaultPage = cfg.DefaultPage,
            background = cfg.Background,
            glass = cfg.Glass,
            glassAlpha = cfg.GlassAlpha,
            glassBlur = cfg.GlassBlur,
            hidePressToast = cfg.HidePressToast
        });
    }
    catch (Exception ex)
    {
        // 广播失败（某个手机断网等）不影响保存结果
        log.LogWarning(ex, "config broadcast failed");
    }
    log.LogInformation("config saved ({Pages} pages, {Maps} mappings, token={Token})",
        cfg.Pages.Count, cfg.Mappings.Count, string.IsNullOrEmpty(cfg.Token) ? "(关闭)" : cfg.Token);
    return Results.Json(new { ok = true, configPath, token = cfg.Token }, ConfigStore.JsonOpts);
});

// 管理端“试一下这个动作”
app.MapPost("/api/action", async (HttpContext ctx) =>
{
    ActionDef? action;
    try { action = await ctx.Request.ReadFromJsonAsync<ActionDef>(ConfigStore.JsonOpts); }
    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
    if (action is null) return Results.BadRequest(new { error = "空动作" });
    try
    {
        var result = await runner.RunAsync(action);
        return Results.Json(new { ok = true, result }, ConfigStore.JsonOpts);
    }
    catch (Exception ex)
    {
        return Results.Json(new { ok = false, error = ex.Message }, ConfigStore.JsonOpts);
    }
});

app.MapGet("/api/info", () => Results.Json(new
{
    port,
    token = store.Current.Token,
    urls = LocalUrls(port, store.Current.Token),
    configPath,
    version = "2.15",
    // 手机最近一次上报的电量（安卓壳才有；普通浏览器打开就是 null）
    phone = PhoneStatus.Snapshot()
}, ConfigStore.JsonOpts));

// 状态页数据
app.MapGet("/api/stats", () => Results.Json(stats.Current, ConfigStore.JsonOpts));

// 调试：列出硬件传感器（本机可读，用来确认主频/温度这些字段到底叫什么名字）
app.MapGet("/api/sensors", (HttpContext ctx) =>
    IsLocalCall(ctx) ? Results.Json(stats.DumpSensors(), ConfigStore.JsonOpts)
                     : Results.Json(new { ok = false, error = "只允许本机调用" }, ConfigStore.JsonOpts));

// 调试：手机端上报的诊断日志（拖动条为什么没动之类），只给本机看
app.MapGet("/api/debug", (HttpContext ctx) =>
    IsLocalCall(ctx) ? Results.Json(new { lines = DebugLog.Snapshot() }, ConfigStore.JsonOpts)
                     : Results.Json(new { ok = false, error = "只允许本机调用" }, ConfigStore.JsonOpts));
app.MapDelete("/api/debug", (HttpContext ctx) =>
{
    if (!IsLocalCall(ctx)) return Results.Json(new { ok = false, error = "只允许本机调用" });
    DebugLog.Clear();
    return Results.Json(new { ok = true });
});

// ---------------- 本机控制：重启 / 退出 ----------------
// 只允许回环地址调用（局域网里的手机即使有令牌也不能把电脑上的服务关掉）。
// 重启的做法：先用 --restarted 起一个新进程，再让本进程退出；新进程会等端口释放后重试绑定。
static bool IsLocalCall(HttpContext ctx)
    => ctx.Connection.RemoteIpAddress is not { } ip || IPAddress.IsLoopback(ip);

app.MapPost("/api/restart", (HttpContext ctx) =>
{
    if (!IsLocalCall(ctx)) return Results.Json(new { ok = false, error = "只允许本机调用" });

    _ = Task.Run(async () =>
    {
        await Task.Delay(300);
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                log.LogError("拿不到自身可执行文件路径，无法重启");
                Environment.Exit(1);
                return;
            }
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                ArgumentList = { "--restarted" }
            });
            log.LogInformation("已启动新实例 {Exe}（--restarted），本进程退出", exe);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "重启失败，保持当前进程运行");
            return;
        }
        Environment.Exit(0);
    });

    return Results.Json(new { ok = true, action = "restart" });
});

app.MapPost("/api/quit", (HttpContext ctx) =>
{
    if (!IsLocalCall(ctx)) return Results.Json(new { ok = false, error = "只允许本机调用" });
    _ = Task.Run(async () => { await Task.Delay(200); Environment.Exit(0); });
    return Results.Json(new { ok = true, action = "quit" });
});

// 图片上传（图标 / 背景）：multipart/form-data，字段名 file
app.MapPost("/api/upload", async (HttpContext ctx) =>
{
    if (!ctx.Request.HasFormContentType)
        return Results.BadRequest(new { error = "需要 multipart/form-data" });

    var form = await ctx.Request.ReadFormAsync();
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file is null || file.Length == 0)
        return Results.BadRequest(new { error = "没有收到文件" });

    const long maxBytes = 12L * 1024 * 1024;
    if (file.Length > maxBytes)
        return Results.BadRequest(new { error = "图片太大（上限 12 MB）" });

    var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
    var allowed = new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".ico" };
    if (!allowed.Contains(ext))
        return Results.BadRequest(new { error = $"不支持的格式 {ext}，用 png / jpg / webp / gif" });

    var name = DateTime.Now.ToString("yyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6] + ext;
    var full = Path.Combine(uploadDir, name);
    await using (var fs = File.Create(full))
        await file.CopyToAsync(fs);

    log.LogInformation("upload {Name} ({Kb} KB)", name, file.Length / 1024);
    return Results.Json(new { ok = true, url = "/uploads/" + name, size = file.Length }, ConfigStore.JsonOpts);
});

// 从 .exe 里取图标，存成 png 放进 uploads，返回 /uploads/xxx.png
app.MapPost("/api/icon", (IconRequest req) =>
{
    try
    {
        var raw = (req.Path ?? "").Trim().Trim('"');
        if (raw.Length == 0) return Results.BadRequest(new { error = "缺少 path" });

        raw = Environment.ExpandEnvironmentVariables(raw);
        string? exe = File.Exists(raw)
            ? raw
            : (raw.IndexOf(Path.DirectorySeparatorChar) < 0
                ? IconExtractor.TryResolveOnPath(raw)
                : null);

        if (exe is null || !File.Exists(exe))
            return Results.BadRequest(new { error = "找不到这个文件：" + raw });
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest(new { error = "只支持 .exe" });

        var png = IconExtractor.ExtractPng(exe, uploadDir);
        if (png is null) return Results.BadRequest(new { error = "这个程序里没取到图标" });

        log.LogInformation("icon {Exe} -> {Png}", Path.GetFileName(exe), png);
        return Results.Json(new { ok = true, url = png }, ConfigStore.JsonOpts);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

// ---------------- WebSocket ----------------// ---------------- WebSocket ----------------

app.Map("/ws", async (HttpContext ctx) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsync("websocket only");
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    var conn = new ClientConn
    {
        Socket = socket,
        Remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        Auto = store.Current.AutoSwitchDefault
    };
    // 新连接默认落在「排在第一位的页面」（没有页面时才退回 DefaultPage）
    conn.Page = store.Current.Pages.Count > 0
        ? store.Current.Pages[0].Id
        : store.Current.DefaultPage;
    var id = hub.Add(conn);

    try
    {
        await hub.SendAsync(conn, new
        {
            type = "hello",
            pages = store.Current.Pages,
            mappings = store.Current.Mappings,
            defaultPage = store.Current.DefaultPage,
            background = store.Current.Background,
            glass = store.Current.Glass,
            glassAlpha = store.Current.GlassAlpha,
            glassBlur = store.Current.GlassBlur,
            hidePressToast = store.Current.HidePressToast,
            currentPage = conn.Page,
            activeApp = monitor.ProcessName,
            windowTitle = monitor.WindowTitle,
            auto = conn.Auto,
            machine = Environment.MachineName,
            serverTime = DateTime.Now.ToString("HH:mm:ss")
        });

        await ReceiveLoop(conn, id, hub, runner, store, monitor, log, ctx.RequestAborted);
    }
    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
    {
        // 手机锁屏/切网常见，正常
    }
    finally
    {
        hub.Remove(id);
        if (socket.State == WebSocketState.Open)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
            catch { /* ignore */ }
        }
    }
});

// ---------------- 前台程序变化 → 自动切页 ----------------

monitor.Changed += (procName, title) =>
{
    _ = Task.Run(async () =>
    {
        await hub.BroadcastAsync(new { type = "app", app = procName, title });
        foreach (var c in hub.All)
        {
            if (!c.Auto) continue;
            var page = ResolvePageForApp(store.Current, procName);
            if (page is null || page == c.Page) continue;
            c.Page = page;
            await hub.SendAsync(c, new { type = "page", pageId = page, why = "auto", app = procName });
        }
    });
};

// ---------------- 启动 ----------------

// 重启时新进程会和旧进程抢端口：带 --restarted 就多等一会儿，并且绑定失败时重试
for (var attempt = 0; ; attempt++)
{
    try
    {
        await app.StartAsync();
        break;
    }
    catch (Exception ex) when (args.Contains("--restarted") && attempt < 20)
    {
        log.LogWarning("端口可能还被上一个实例占着（{Msg}），250ms 后重试（第 {Attempt} 次）",
            ex.Message, attempt + 1);
        await Task.Delay(250);
    }
}

// 每秒把状态数据推给正在看“状态页”的手机
_ = Task.Run(async () =>
{
    while (true)
    {
        await Task.Delay(1000);
        try
        {
            if (hub.Count == 0) continue;

            var snapshot = stats.Current;
            foreach (var c in hub.All)
                await hub.SendAsync(c, new { type = "stats", stats = snapshot });
        }
        catch { /* 下一轮再来 */ }
    }
});

Console.ForegroundColor = ConsoleColor.Cyan;
Console.WriteLine();
Console.WriteLine("  ┌──────────────────────────────────────────────┐");
Console.WriteLine("  │            ControlHub  局域网控制台           │");
Console.WriteLine("  └──────────────────────────────────────────────┘");
Console.ResetColor();
Console.WriteLine($"  配置文件 : {configPath}");
Console.WriteLine($"  令牌     : {store.Current.Token}");
Console.WriteLine();
foreach (var u in LocalUrls(port, store.Current.Token))
    Console.WriteLine($"  手机访问 : {u}");
Console.WriteLine();
Console.WriteLine("  电脑端管理页面：在上面的地址后面把 / 换成 /admin.html");
Console.WriteLine("  按 Ctrl+C 退出（也可以右键托盘图标退出）");
Console.WriteLine();

var urls = LocalUrls(port, store.Current.Token ?? "");
var appUrl = urls.Count > 0 ? urls[0] : $"http://127.0.0.1:{port}/";
var cut = appUrl.IndexOf("/?t=", StringComparison.Ordinal);
var baseUrl = cut > 0 ? appUrl[..cut] : appUrl.TrimEnd('/');
var adminUrl = $"{baseUrl}/admin.html?t={store.Current.Token}";
var tokenText = store.Current.Token ?? "";

try
{
    File.WriteAllText(Path.Combine(dataDir, "startup.log"),
        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} 启动\r\n配置文件: {configPath}\r\n令牌: {tokenText}\r\n手机: {appUrl}\r\n设置: {adminUrl}\r\n");
}
catch { /* 日志写不了就算了 */ }

// 托盘图标跑在单独的 STA 线程上（WinForms 要求），双击显示窗口、右键有菜单
var trayThread = new Thread(() =>
{
    try
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayApp(appUrl, adminUrl, tokenText, configPath, () =>
        {
            try { app.StopAsync().Wait(3000); } catch { /* ignore */ }
            Environment.Exit(0);
        }, args.Contains("--show")));
    }
    catch (Exception ex)
    {
        // 托盘起不来（例如 TEMP 目录只读导致 WinForms 建不了激活上下文）不该拖垮整个服务
        log.LogWarning(ex, "托盘图标启动失败，服务继续运行");
    }
})
{ IsBackground = true, Name = "controlhub-tray" };
trayThread.SetApartmentState(ApartmentState.STA);
trayThread.Start();

await app.WaitForShutdownAsync();

// ---------------- 局部函数 ----------------

static string? ResolvePageForApp(AppConfig cfg, string procName)
{
    if (string.IsNullOrEmpty(procName)) return null;
    foreach (var m in cfg.Mappings)
    {
        var p = m.Process.Trim();
        if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = p[..^4];
        if (string.Equals(p, procName, StringComparison.OrdinalIgnoreCase)) return m.PageId;
    }
    return null;
}

static List<string> LocalUrls(int port, string token)
{
    var list = new List<string>();
    try
    {
        foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
        {
            if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
            if (IPAddress.IsLoopback(ip)) continue;
            list.Add($"http://{ip}:{port}/?t={token}");
        }
    }
    catch { /* ignore */ }
    list.Add($"http://127.0.0.1:{port}/?t={token}");
    return list;
}

static async Task ReceiveLoop(
    ClientConn conn, Guid id, Hub hub, ActionRunner runner,
    ConfigStore store, ForegroundMonitor monitor, ILogger log, CancellationToken ct)
{
    var buffer = new byte[16 * 1024];
    var sb = new StringBuilder();

    while (conn.Socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
    {
        WebSocketReceiveResult res;
        try { res = await conn.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct); }
        catch { break; }

        if (res.MessageType == WebSocketMessageType.Close) break;

        sb.Append(Encoding.UTF8.GetString(buffer, 0, res.Count));
        if (!res.EndOfMessage) continue;

        var text = sb.ToString();
        sb.Clear();

        try { await HandleMessage(text, conn, hub, runner, store, monitor, log); }
        catch (Exception ex)
        {
            log.LogWarning(ex, "ws message failed");
            await hub.SendAsync(conn, new { type = "toast", level = "err", text = ex.Message });
        }
    }

    // 断线时把「按住不放」的键全松开，避免按键卡住
    foreach (var keys in Holds.ReleaseConn(id))
    {
        try { runner.KeyUp(keys); } catch (Exception ex) { log.LogWarning(ex, "release held keys failed"); }
    }
}

static async Task HandleMessage(
    string text, ClientConn conn, Hub hub, ActionRunner runner,
    ConfigStore store, ForegroundMonitor monitor, ILogger log)
{
    using var doc = JsonDocument.Parse(text);
    var root = doc.RootElement;
    var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

    switch (type)
    {
        case "ping":
            await hub.SendAsync(conn, new { type = "pong" });
            break;

        case "goto":
        {
            var pageId = root.GetProperty("pageId").GetString() ?? "";
            if (store.Current.Pages.All(p => p.Id != pageId)) break;
            conn.Page = pageId;
            await hub.SendAsync(conn, new { type = "page", pageId, why = "manual" });
            break;
        }

        case "auto":
        {
            conn.Auto = root.TryGetProperty("enabled", out var e) && e.GetBoolean();
            if (conn.Auto)
            {
                var page = ResolvePageForApp(store.Current, monitor.ProcessName);
                if (page is not null && page != conn.Page)
                {
                    conn.Page = page;
                    await hub.SendAsync(conn, new { type = "page", pageId = page, why = "auto" });
                }
            }
            await hub.SendAsync(conn, new { type = "autoState", auto = conn.Auto });
            break;
        }

        case "setvol":
        {
            // 手机拖动条：0-100
            double v = root.TryGetProperty("value", out var vv) && vv.TryGetDouble(out var d) ? d : double.NaN;
            if (double.IsNaN(v)) break;
            v = Math.Clamp(v, 0, 100);
            VolumeControl.SetPercent(v);
            await hub.BroadcastAsync(new { type = "volume", value = VolumeControl.GetPercent() ?? v });
            break;
        }

        case "setpos":
        {
            // 手机拖动条：播放进度百分比 0-100
            double v = root.TryGetProperty("value", out var vv) && vv.TryGetDouble(out var d) ? d : double.NaN;
            if (double.IsNaN(v)) break;
            v = Math.Clamp(v, 0, 100);
            var snap = MediaInfo.Get();
            if (snap is null || snap.DurMs <= 0) break;
            long target = (long)Math.Round(snap.DurMs * v / 100.0);
            MediaInfo.Seek(target);
            // 回一个最新进度，让拖动条立刻停在手指位置
            await hub.BroadcastAsync(new { type = "media", posMs = target, durMs = snap.DurMs });
            break;
        }

        case "mediatoggle":
            MediaInfo.TogglePlayPause();
            break;

        case "phoneBattery":
        {
            // 手机（安卓壳）连上电脑时、以及电量变化时上报：低于阈值就让电脑弹通知
            var level = root.TryGetProperty("level", out var lv) && lv.TryGetInt32(out var l) ? l : -1;
            var th = root.TryGetProperty("threshold", out var tv) && tv.TryGetInt32(out var thv) ? thv : 30;
            var charging = root.TryGetProperty("charging", out var cv) && cv.ValueKind == JsonValueKind.True;
            if (level < 0) break;

            conn.BatteryLevel = level;

            // 记下最新一次上报，/api/info 可以查（用来确认手机到底有没有把电量送过来）
            PhoneStatus.Update(level, th, charging);

            if (charging || level > th)
            {
                DebugLog.Add($"battery: {level}% > {th}%（充电中={charging}），不提醒");
                break;
            }

            // 同一次连接：已经在这个电量档位提醒过就不再重复；
            // 但如果电量又掉了 5% 以上，再提醒一次（从 29% 掉到 11% 值得再叫一次）。
            var last = conn.BatteryNotifiedAt;
            var lastLevel = conn.BatteryNotifiedLevel;
            if (lastLevel > 0 && level > lastLevel - 5) break;

            conn.BatteryNotifiedAt = DateTime.Now;
            conn.BatteryNotifiedLevel = level;

            var title = $"手机电量仅剩 {level}%";
            var body = "ControlHub：把手机接上充电器，别让控制台在半路没电。";
            var shown = Toast.TryShow(title, body);
            if (!shown) TrayApp.Notify?.Invoke(title, body);
            DebugLog.Add($"battery: 提醒 {level}%（toast={(shown ? "ok" : "fallback-balloon")}, last={last:HH:mm:ss}）");
            break;
        }

        case "debug":
        {
            // 前端诊断：拖动条之类的问题，写进日志与内存环形缓冲（/api/debug 可读）
            var msg = root.TryGetProperty("msg", out var mv) ? (mv.GetString() ?? "") : "";
            if (msg.Length == 0) break;
            DebugLog.Add(msg);
            log.LogInformation("client: {Msg}", msg);
            break;
        }

        case "press":
        {
            var pageId = root.GetProperty("pageId").GetString() ?? conn.Page;
            var buttonId = root.GetProperty("buttonId").GetString() ?? "";
            var phase = root.TryGetProperty("phase", out var ph) ? (ph.GetString() ?? "tap") : "tap";
            var page = store.Current.Pages.FirstOrDefault(p => p.Id == pageId);
            var btn = page?.Buttons.FirstOrDefault(b => b.Id == buttonId);
            if (btn is null)
            {
                await hub.SendAsync(conn, new { type = "toast", level = "err", text = $"按钮 {buttonId} 不存在" });
                break;
            }

            conn.Page = pageId;

            // 「按住不放」的按钮：按下发 keydown，抬手发 keyup，不在这里跑一次性动作
            if (string.Equals(btn.Action.Type, "hotkey", StringComparison.OrdinalIgnoreCase) && btn.Action.Hold)
            {
                var keys = btn.Action.Keys ?? new List<string>();
                if (phase == "down")
                {
                    if (!Holds.TryBegin(conn.Id, pageId, buttonId, keys)) break;
                    await hub.SendAsync(conn, new { type = "flash", buttonId });
                    _ = Task.Run(async () =>
                    {
                        var err = runner.KeyDown(keys);
                        if (err is not null)
                            await hub.SendAsync(conn, new { type = "toast", level = "err", text = $"{btn.Label}：{err}", buttonId });
                    });
                }
                else if (phase == "up")
                {
                    var held = Holds.End(conn.Id, pageId, buttonId);
                    if (held is null) break;
                    _ = Task.Run(async () =>
                    {
                        var err = runner.KeyUp(held);
                        if (err is not null)
                            await hub.SendAsync(conn, new { type = "toast", level = "err", text = $"{btn.Label}：{err}", buttonId });
                    });
                }
                break;
            }

            await hub.SendAsync(conn, new { type = "flash", buttonId });

            var action = btn.Action;
            // prompt：手机端弹窗输入的文字随消息带上来，在这里替换成 text 动作
            if (string.Equals(action.Type, "prompt", StringComparison.OrdinalIgnoreCase))
            {
                var typed = root.TryGetProperty("text", out var tx) ? tx.GetString() : "";
                action = new ActionDef
                {
                    Type = "text",
                    Text = typed ?? "",
                    Method = string.IsNullOrEmpty(action.Method) ? "type" : action.Method,
                    DelayMs = action.DelayMs
                };
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await runner.RunAsync(action);
                    var shown = string.IsNullOrWhiteSpace(btn.Label) ? "按钮" : btn.Label;
                    log.LogInformation("press {Page}/{Button} → {Result}", pageId, btn.Label, result);
                    await hub.SendAsync(conn, new { type = "toast", level = "ok",
                        text = $"{shown}：{result}", buttonId });
                }
                catch (Exception ex)
                {
                    log.LogWarning(ex, "action failed for {Button}", btn.Label);
                    await hub.SendAsync(conn, new { type = "toast", level = "err",
                        text = $"{btn.Label} 失败：{ex.Message}", buttonId });
                }
            });
            break;
        }

        default:
            break;
    }
}
