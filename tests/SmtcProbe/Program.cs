using Windows.Media.Control;
using Windows.Storage.Streams;

// 探针 2：逐步 try/catch，定位哪一步会抛 COMException（0x8001010E = RPC_E_WRONG_THREAD）
Console.OutputEncoding = System.Text.Encoding.UTF8;

void Step(string name, Action a)
{
    try { a(); Console.WriteLine($"[ok]   {name}"); }
    catch (Exception ex) { Console.WriteLine($"[FAIL] {name}: {ex.GetType().Name} 0x{ex.HResult:X} {ex.Message}"); }
}

GlobalSystemMediaTransportControlsSessionManager? mgr = null;
Step("RequestAsync", () => mgr = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult());
if (mgr is null) return;

GlobalSystemMediaTransportControlsSession? cur = null;
Step("GetCurrentSession", () => cur = mgr.GetCurrentSession());
if (cur is null) { Console.WriteLine("no session"); return; }

Step("SourceAppUserModelId", () => Console.WriteLine($"      app = {cur!.SourceAppUserModelId}"));

Step("GetTimelineProperties", () =>
{
    var tl = cur!.GetTimelineProperties();
    Console.WriteLine($"      pos={tl.Position} end={tl.EndTime}");
});

Step("GetPlaybackInfo", () => Console.WriteLine($"      status={cur!.GetPlaybackInfo().PlaybackStatus}"));

Step("TryChangePlaybackPositionAsync(+10s)", () =>
{
    var tl = cur!.GetTimelineProperties();
    var target = tl.Position + TimeSpan.FromSeconds(10);
    var ok = cur.TryChangePlaybackPositionAsync(target.Ticks).AsTask().GetAwaiter().GetResult();
    Console.WriteLine($"      seek {target} => {ok}");
});

Console.WriteLine("--- 第二次操作（验证是否只有首次可用）---");
Step("GetTimelineProperties again", () =>
{
    var tl = cur!.GetTimelineProperties();
    Console.WriteLine($"      pos={tl.Position}");
});

Step("TryTogglePlayPauseAsync", () =>
{
    var ok = cur!.TryTogglePlayPauseAsync().AsTask().GetAwaiter().GetResult();
    Console.WriteLine($"      toggle => {ok}");
});
