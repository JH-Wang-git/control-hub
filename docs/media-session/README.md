# ControlHub「播放进度」数据来源与适配说明

> 读者：要给**别的软件**写「让 ControlHub 能读进度 / 拖进度」适配插件的人或 AI。
> 版本：ControlHub **v2.2**（2026-11）。本文所有字段名、消息名、单位都以这个版本的源码为准。
> 结论先行：**ControlHub 不接受任何插件。它只读 Windows 系统媒体会话（SMTC / GSMTC）。
> 所谓「给某软件写适配」，就是让那个软件（或一个替它代言的桥程序）向 Windows 登记一个媒体会话。**

---

## 0. 一分钟版

```
你的播放器  ──(登记)──►  Windows 媒体会话 (SMTC)
                              │  Windows.Media.Control (GSMTC)
                              ▼
                     ControlHub  Media.cs  ──每秒采样──►  Stats.cs
                              │
                              ├─ HTTP  GET  /api/stats        （轮询也能取）
                              └─ WS    {"type":"stats", ...}  （每秒广播）
                                             ▼
                                  手机 PWA  app.js  ──► 拖动条 (target = "progress")
                                             ▲
                              WS {"type":"setpos","value":0..100}
                                             │
                     Media.cs  TryChangePlaybackPositionAsync → 回到你的会话
```

要做的只有一件事：**让系统里出现一个代表你播放器的媒体会话，并且它的时间轴（Position / EndTime）是真实的**。

---

## 1. 源码位置（v2.2）

| 文件 | 作用 | 关键位置 |
|---|---|---|
| `Media.cs` | 唯一读 SMTC 的地方，98 行 | `Manager()` 第 19–38 行、`Get()` 第 45–76 行、`Seek()` 第 78–89 行、`TogglePlayPause()` 第 91–97 行 |
| `Stats.cs` | 每秒采样一次，把媒体字段放进 `StatsSnapshot` | `MediaTitle/MediaArtist/MediaApp/MediaPlaying/MediaPosMs/MediaDurMs` 第 23–28 行；赋值第 210–215 行 |
| `Program.cs` | HTTP/WS 暴露 | `GET /api/stats`；WS `setpos` 第 568–581 行、`mediatoggle` 第 583–585 行；每秒广播 `{"type":"stats"}` 第 397 行附近 |
| `wwwroot/app.js` | 手机端拖动条 | `target === 'progress'` 分支：第 672–704 行、`case 'media'` 第 1077 行附近 |
| `docs/media-session/example/SmtcBridge` | **可编译运行的桥接示例** | 见第 5 节「路线 C」 |

---

## 2. ControlHub 侧到底调用了什么

`Media.cs` 里的调用顺序（全部是**同步阻塞**，见第 7 节「坑 1」）：

```csharp
var mgr  = GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
              .AsTask().GetAwaiter().GetResult();   // 只建一次，静态缓存
var s    = mgr.GetCurrentSession();                 // 系统当前会话，只有一个
var info = s.GetPlaybackInfo();                     // PlaybackStatus
var tl   = s.GetTimelineProperties();               // Position / EndTime
var props= s.TryGetMediaPropertiesAsync()...;       // Title / Artist
string app = s.SourceAppUserModelId;                // 会话属于哪个程序
```

映射规则（照抄自源码）：

| JSON 字段 | 来源 | 单位 / 类型 | 备注 |
|---|---|---|---|
| `mediaApp` | `SourceAppUserModelId` | string | 例：`SmtcBridge.exe`、`MSEdge`、`SpotifyAB.SpotifyMusic_...` |
| `mediaTitle` | `TryGetMediaPropertiesAsync().Title` | string / null | 读不到就是 `null` |
| `mediaArtist` | `...MusicProperties.Artist` → `props.Artist` | string / null | |
| `mediaPlaying` | `info.PlaybackStatus == Playing` | bool | 暂停 / 停止都会是 `false` |
| `mediaPosMs` | `tl.Position.Ticks / TimeSpan.TicksPerMillisecond`，**播放中按经过时间外推**（见下） | long，毫秒 | 负值被钳成 0 |
| `mediaDurMs` | `tl.EndTime.Ticks / TimeSpan.TicksPerMillisecond` | long，毫秒 | **为 0 = 没有时间轴，拖动条会变灰** |

> **`mediaPosMs` 是外推值，不是播放器的原始读数**（v2.3 起）。
> 原因：SMTC 的 `Position` 并不是每秒刷新——很多播放器只在暂停、拖动或每隔几秒
> 才把位置同步给系统（实测某些播放器连续 3 秒都报同一个值，第 4 秒直接跳 +6 s）。
> 如果直接转发现场值，手机上的进度条就会“卡住不动”。
> 做法（`Media.cs` 的 `Project()`）：记住上次真实位置和时刻，播放中用
> `Stopwatch` 把位置按经过时间往后推；一旦播放器报的位置**跳变**超过 1.5 s
> （拖动、换曲、暂停后恢复），立刻以播放器为准重新起算。
> 因此：**每秒一跳、单调递增、漂移 ≤ 1 秒**；写适配插件时**不要**假设这个值
> 严格等于播放器内部时钟，也不要因为它偶尔跳 2–6 秒而报警——那是播放器自己在同步。
> 调试时可设环境变量 `CONTROLHUB_MEDIA_LOG=1`，ControlHub 会把 `raw / pos / playing`
> 每次采样追加到 `%TEMP%\ch-media.log`。

> 注意：ControlHub 取的是 `EndTime`（不是 `MaxSeekTime`），并且**没有减去 `StartTime`**。
> 如果你的播放器 `StartTime` 不是 0（少见），进度条位置会偏，请在桥接时把时间轴归一到 0 起点。

`GET /api/stats?t=<token>` 返回的真实样例（从本机抓的）：

```json
{
  "time": "22:41:07",
  "cpu": 9.6, "memPct": 47.0, "gpu": 31.0, "gpuTemp": 54.0, "cpuTemp": null,
  "volume": 54.0,
  "mediaTitle": "桥接示例曲目",
  "mediaArtist": "SmtcBridge",
  "mediaApp": "SmtcBridge.exe",
  "mediaPlaying": true,
  "mediaPosMs": 31103,
  "mediaDurMs": 60000,
  "hz": 160, "app": "dsh next", "title": "...", "admin": false, "pawnIo": true
}
```

WebSocket（`ws://<host>:8080/ws?t=<token>`）每秒推一条同一份对象：

```json
{"type":"stats","stats":{ ...同上... }}
```

---

## 3. 手机端怎么用这份数据

- 管理页放一个「拖动条」模块，**拖动条控制 = 播放进度**（配置里 `widgets[].kind = "slider"`、`widgets[].target = "progress"`）。
- `app.js` 的逻辑（第 672–704 行）：
  - 可用性：`mediaDurMs > 0` 才可拖；否则灰掉、副标题显示「无媒体（播放器要支持系统媒体控制）」。
  - 显示：百分比 = `mediaPosMs / mediaDurMs`；左侧大字是 `fmtTime(当前位置)`，副标题是 `总时长 · 标题`。
  - 拖动：手指移动 → **节流 90 ms** 发一条
    ```json
    {"type":"setpos","value":47.3}
    ```
    `value` 是 0–100 的百分比，不是毫秒。

---

## 4. ControlHub 下发到播放器的控制协议

### 4.1 拖动进度 `setpos`

手机 → 服务端：

```json
{"type":"setpos","value":50}
```

服务端（`Program.cs` 568–581 行）：

```csharp
v = clamp(value, 0, 100);
var snap = MediaInfo.Get();
if (snap is null || snap.DurMs <= 0) break;          // 没有会话 / 没有时间轴 → 什么也不做
long target = round(snap.DurMs * v / 100.0);         // 百分比 → 毫秒
MediaInfo.Seek(target);                              // TryChangePlaybackPositionAsync(...)
await hub.BroadcastAsync(new { type="media", posMs=target, durMs=snap.DurMs });
```

- `Seek` 内部：`s.TryChangePlaybackPositionAsync(target * TimeSpan.TicksPerMillisecond)`。
- 返回值被忽略（失败静默）；紧接着广播的 `{"type":"media","posMs":...}` 只是**让手机端立刻把手柄停在手指位置**，不代表播放器真的跳了。
- 真实位置要等下一帧 `stats` 才知道；如果播放器不接受 seek，手柄会在 1 秒内弹回去。

### 4.2 播放/暂停 `mediatoggle`

```json
{"type":"mediatoggle"}
```

→ `TryTogglePlayPauseAsync()`。手机端目前用一个按钮触发（默认模板里没有绑定 UI，可自行加到按钮动作里；
`ActionDef.Type` 没有专门的类型，需要走 `hotkey`（媒体键 `mediaplaypause`）或后续扩展）。

---

## 5. 三种「让软件被 ControlHub 看见」的路线

### 路线 A：你的程序本来就用 Windows 媒体栈（推荐）

用 `Windows.Media.Playback.MediaPlayer` 播放（或至少持有并播放一段音频），Windows 会**自动**把
它登记成媒体会话，`TimelineProperties` 也会自动上报——**不需要写任何 SMTC 代码**。

```csharp
var player = new MediaPlayer();
player.Source = MediaSource.CreateFromUri(new Uri(@"C:\music\a.flac"));
player.CommandManager.IsEnabled = true;
player.Play();
```

要点：
- `MediaPlayer` 必须真的在播（哪怕是静音轨），否则会话不会成为 current。
- 元数据用 `player.SystemMediaTransportControls.DisplayUpdater` 设置，
  **但要在 `MediaOpened` 之后再设一次**，否则会被媒体自带元数据覆盖（实测踩过，见坑 4）。
- 想要标题/歌手随曲目变化：每次换曲后重新设 `DisplayUpdater` 并 `Update()`。

### 路线 B：播放器自己已经支持 SMTC

这些程序会自己登记，控制台无需任何改动（实测）：

- Microsoft Edge / Google Chrome 播放网页音频视频（B 站、YouTube…）
- Spotify、Windows Media Player
- 部分 PotPlayer / VLC 版本（取决于版本与设置）

**实测不登记**：foobar2000（默认）、多数老式本地播放器、纯后台音频服务。
它们要么装官方/社区组件（foobar2000 有若干 SMTC/now-playing 组件），要么走路线 C。

### 路线 C：写一个「桥」替它登记（最通用）

思路：桥程序自己跑一个 `MediaPlayer`（播一段静音 WAV 当影子时间轴），
把真实播放器的状态**映射**进去；ControlHub 拖进度时桥收到位置变化，再转发给真实播放器。

本目录 `example/SmtcBridge` 就是这样一个**可编译、可运行、已实测**的最小实现：

```
docs/media-session/example/SmtcBridge/
├─ SmtcBridge.csproj        net10.0-windows10.0.19041.0，WinForms
└─ Program.cs               60 秒静音 WAV + MediaPlayer + 状态窗口
```

编译运行（需要 **.NET SDK 10 + Windows 10 1809 以上**；本仓库用的是 `net10.0-windows10.0.19041.0`）：

```powershell
cd docs\media-session\example\SmtcBridge
dotnet build -c Release
bin\Release\net10.0-windows10.0.19041.0\SmtcBridge.exe
```

启动后 `GET /api/stats` 立刻能看到：

```
mediaApp=SmtcBridge.exe  mediaTitle=桥接示例曲目  mediaPlaying=True
mediaPosMs=11965  mediaDurMs=60000
```

发 `{"type":"setpos","value":50}` → 3 秒后 `mediaPosMs ≈ 31103`（跳到 30 s 再走 1 s），
发 `{"type":"mediatoggle"}` → `mediaPlaying` 变 `False`，再发变回 `True`。三条都实测通过。

桥接时的实现要点：

1. **影子时长**：影子 `MediaPlayer` 的时长必须等于真实曲目时长。做法：切歌时换一个
   对应长度的静音源（或 `MediaSource.CreateFromStream` 造一个等长静音流），或在桥里
   维护 `durationMs` 并在收到 seek 时按比例换算。
2. **防回环**：ControlHub seek 会让影子 `Position` 跳变，桥要把它转发给真实播放器；
   真实播放器 seek 完成后位置也会变——用一个「最后一次下发时间 + 容差（比如 400 ms）」
   过滤掉自己造成的变化，否则两边会互相拉扯。
3. **状态同步**：真实播放器暂停时 `player.Pause()`，播放时 `player.Play()`，
   这样 `mediaPlaying` 才正确（暂停但会话仍在，`mediaDurMs` 保持有效，拖动条仍可用）。
4. **进程常驻**：会话只在进程存活且 `MediaPlayer` 处于活动状态时存在；桥退出 = 会话消失。
5. **单一会话**：系统同一时刻只有一个 current session（最近播放的那个）。桥在播，
   别的播放器一播，ControlHub 就会改读别人——这是 Windows 的行为，不是 bug。

---

## 6. 验收清单（照抄即可）

```powershell
# 1) 会话是否被系统识别
Invoke-RestMethod "http://127.0.0.1:8080/api/stats?t=p5n594" |
  Select-Object mediaApp, mediaTitle, mediaPlaying, mediaPosMs, mediaDurMs

# 期望：mediaApp 是你的程序；mediaDurMs > 0；mediaPlaying 随播放状态变化
```

```javascript
// 2) 拖进度（Node 18+ 自带 WebSocket）
const ws = new WebSocket("ws://127.0.0.1:8080/ws?t=p5n594");
ws.onopen = () => ws.send(JSON.stringify({ type: "setpos", value: 50 }));
ws.onmessage = e => { const m = JSON.parse(e.data);
  if (m.type === "media") console.log("server echoed", m.posMs, m.durMs); };
```

3) 手机端：拖动条显示 `当前时间 / 总时长`，拖到中间松手，1 秒内手柄不回弹 = 播放器接受了 seek。

---

## 7. 已知的坑（都是实测踩出来的）

1. **`RPC_E_WRONG_THREAD` (0x8001010E)**：`GlobalSystemMediaTransportControlsSessionManager.RequestAsync()`
   与 `TryGetMediaPropertiesAsync()` **不能 await**。`await` 之后续体跑在线程池线程上，
   再用这个 WinRT 对象就抛这个错。必须 `x.AsTask().GetAwaiter().GetResult()` 同步等
   （`Media.cs` 第 27–30 行有注释）。同理，任何 WinRT 对象都要在同一个线程上用。
2. **`mediaDurMs = 0` 时拖动条不可拖**：`Get()` 里 `canSeek = dur > 0`，`Program.cs` 的
   `setpos` 也直接 `break`。没有真实时间轴的会话等于没有进度功能。
3. **只有 current session**：不是「所有会话列表」。想被读到，必须是最近一次播放的那个。
4. **标题被覆盖**：`DisplayUpdater` 设完标题后，`MediaPlayer` 加载媒体完成会再覆盖一次。
   在 `MediaOpened` 事件与播放 1 秒后各补设一次即可（示例代码里 `SetMeta()` 出现三次的原因）。
5. **`TryChangePlaybackPositionAsync` 返回 false 很常见**：直播流、无 seek 能力的源、
   某些 DRM 内容都会拒绝。`Media.cs` 有意忽略返回值，避免刷错误提示。
6. **`EndTime` 不是 `MaxSeekTime`**：ControlHub 用 `EndTime` 算百分比；`StartTime != 0` 的源会偏移。
7. **暂停时仍是有效会话**：`mediaPlaying=false` 但 `mediaPosMs/mediaDurMs` 依旧可读，
   拖动条仍能拖（大多数播放器暂停时也接受 seek）。
8. **防火墙/权限无关**：SMTC 是纯用户态 API，不需要管理员，也不会和反作弊冲突；
   但读到的是「系统认为正在播的东西」，与游戏内声音无关。
9. **`Position` 不是实时值**（v2.3 的改进点）：播放器上报位置的节奏由它自己决定，
   常见是「几秒才同步一次」。ControlHub 已在 `Media.cs` 的 `Project()` 里做外推，
   所以手机上是一秒一跳；如果你的桥接程序有更精确的位置，反而**更推荐**让它每
   250 ms 主动喂一次 — 外推值会被真实值纠正，不会变坏。

---

## 8. 想扩展 ControlHub 侧？（可选）

如果将来要支持多种媒体源（而不只是系统会话），最小改动点是：

1. `Media.cs` 增加一个「提供者」接口，`Get()/Seek()/TogglePlayPause()` 三个方法；
2. 现有实现改名 `SmtcMediaProvider`；再加 `PluginMediaProvider`（读你自己的插件配置）；
3. `Stats.cs` 第 210–215 行保持字段不变即可——手机端和配置格式都不用动。

也就是说：**只要最终产出一个 `{Title, Artist, App, Playing, PosMs, DurMs}` 的快照，
手机端就完全兼容**。

---

## 9. 变更记录

| 版本 | 变更 |
|---|---|
| 2.0 | 新增「播放进度」拖动条（读 SMTC 时间轴、seek） |
| 2.1 | 组合动作里补 `letters` 步骤；`hotkey` 支持 `holdMs`/`hold` |
| 2.2 | 本说明文档与 `SmtcBridge` 示例；拖动条支持整块按钮式外观、双色渐变、填充透明度 |
