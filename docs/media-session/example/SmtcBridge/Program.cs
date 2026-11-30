// SmtcBridge —— 「把任意程序伪装成一个 Windows 媒体会话」的最小可运行示例。
//
// 用途：ControlHub 的「播放进度」拖动条只认 Windows 系统媒体会话（SMTC / GSMTC）。
//       如果你的播放器不登记 SMTC，可以照这个例子写一个桥：程序自己持有一个
//       Windows.Media.Playback.MediaPlayer（播一段静音），把外部播放器的
//       「标题 / 时长 / 当前位置 / 是否在播」映射到这个 MediaPlayer 上。
//       Windows 会把 MediaPlayer 自动登记成媒体会话，ControlHub 就能读到、也能拖进度。
//
// 编译：dotnet build -c Release
// 运行：bin\Release\net10.0-windows10.0.19041.0\SmtcBridge.exe
// 验证：浏览器/手机打开 ControlHub，页面上放一个 target=progress 的拖动条，
//       它应该显示本程序的 60 秒时间轴；拖动它，本窗口里的时间会跟着跳。

using Windows.Media.Core;
using Windows.Media.Playback;

namespace SmtcBridge;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new BridgeForm());
    }
}

internal sealed class BridgeForm : Form
{
    private readonly MediaPlayer _player = new();
    private readonly Label _lbl = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private string _wav = "";

    public BridgeForm()
    {
        Text = "SmtcBridge —— 虚拟媒体会话";
        ClientSize = new Size(430, 200);
        BackColor = Color.FromArgb(16, 22, 30);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 9.5f);

        _lbl.Dock = DockStyle.Fill;
        _lbl.TextAlign = ContentAlignment.MiddleCenter;
        Controls.Add(_lbl);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(8) };
        var btnToggle = new Button { Text = "播放/暂停", Width = 100, Height = 30 };
        var btnBack = new Button { Text = "-10s", Width = 70, Height = 30 };
        var btnFwd = new Button { Text = "+10s", Width = 70, Height = 30 };
        btnToggle.Click += (_, _) => Toggle();
        btnBack.Click += (_, _) => SeekRelative(-10);
        btnFwd.Click += (_, _) => SeekRelative(+10);
        bar.Controls.AddRange(new Control[] { btnToggle, btnBack, btnFwd });
        Controls.Add(bar);

        Load += (_, _) => StartBridge();
        FormClosing += (_, _) => { try { _player.Dispose(); } catch { } try { File.Delete(_wav); } catch { } };
        _timer.Tick += (_, _) => Refresh0();
        _timer.Start();
    }

    private void StartBridge()
    {
        // 1) 造一段 60 秒静音 WAV 当作时间轴（真实项目里换成你自己的音频/视频源，
        //    或者根本不播声音——只要有 MediaPlayer 在跑，Windows 就认这个会话）。
        _wav = Path.Combine(Path.GetTempPath(), "smtc-bridge-60s.wav");
        WriteSilentWav(_wav, seconds: 60);

        _player.Source = MediaSource.CreateFromUri(new Uri(_wav));
        _player.AudioCategory = MediaPlayerAudioCategory.Media;

        // 2) 自定义标题/艺术家（显示在系统媒体浮层里，ControlHub 的 app.js 也会读到）
        //    注意：MediaPlayer 在媒体加载完成后会用自己的元数据覆盖 DisplayUpdater，
        //    所以这里设一次之外，还要在 MediaOpened 与播放几秒后再设一次（见 SetMeta）。
        SetMeta();
        _player.MediaOpened += (_, _) => SetMeta();

        _player.CommandManager.IsEnabled = true;   // 允许「上一首/下一首」等按钮

        _player.Play();
    }

    private void SetMeta()
    {
        try
        {
            var u = _player.SystemMediaTransportControls.DisplayUpdater;
            u.Type = Windows.Media.MediaPlaybackType.Music;
            u.MusicProperties.Title = "桥接示例曲目";
            u.MusicProperties.Artist = "SmtcBridge";
            u.Update();
        }
        catch { }
    }

    private void Toggle()
    {
        // 真实桥接里，这里应该把「暂停」转发给真正的播放器，而不是操纵假音轨。
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            _player.Pause();
        else
            _player.Play();
    }

    private void SeekRelative(double seconds)
    {
        var ps = _player.PlaybackSession;
        // 真实桥接里，这里要把外部播放器 seek 到 ps.Position。
        var t = ps.Position + TimeSpan.FromSeconds(seconds);
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t > ps.NaturalDuration) t = ps.NaturalDuration;
        ps.Position = t;
    }

    private int _ticks;
    private void Refresh0()
    {
        var ps = _player.PlaybackSession;
        if (++_ticks == 5) SetMeta();   // 播放稳定后再刷一次标题，避免被媒体自带元数据覆盖
        var state = ps.PlaybackState == MediaPlaybackState.Playing ? "播放中" : "已暂停";
        _lbl.Text =
            $"位置 {ps.Position:hh\\:mm\\:ss} / 时长 {ps.NaturalDuration:hh\\:mm\\:ss}\n" +
            $"状态 {state}\n\n" +
            "ControlHub 的「播放进度」拖动条应显示这条时间轴；\n" +
            "在上面拖动，本窗口位置会跟着变。";
    }

    /// <summary>写一个 8kHz / 16bit / 单声道的静音 WAV。</summary>
    private static void WriteSilentWav(string path, int seconds)
    {
        const int rate = 8000, channels = 1, bits = 16;
        int dataLen = rate * channels * (bits / 8) * seconds;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write("RIFF"u8.ToArray());
        bw.Write(36 + dataLen);
        bw.Write("WAVE"u8.ToArray());
        bw.Write("fmt "u8.ToArray());
        bw.Write(16);
        bw.Write((short)1);          // PCM
        bw.Write((short)channels);
        bw.Write(rate);
        bw.Write(rate * channels * (bits / 8));  // byte rate
        bw.Write((short)(channels * (bits / 8)));
        bw.Write((short)bits);
        bw.Write("data"u8.ToArray());
        bw.Write(dataLen);
        bw.Write(new byte[dataLen]);
    }
}
