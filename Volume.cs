using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ControlHub;

/// <summary>
/// 系统主音量：走 Core Audio 的 IAudioEndpointVolume，不需要任何第三方库，
/// 也不需要管理员权限（当前用户的默认播放设备）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class VolumeControl
{
    private static readonly object _lock = new();
    private static IAudioEndpointVolume? _epv;

    /// <summary>当前主音量，0-100；读不到返回 null。</summary>
    public static double? GetPercent()
    {
        lock (_lock)
        {
            var epv = Ensure();
            if (epv is null) return null;
            try
            {
                if (epv.GetMasterVolumeLevelScalar(out float v) != 0) { _epv = null; return null; }
                return Math.Round(Math.Clamp(v, 0f, 1f) * 100.0, 0);
            }
            catch
            {
                _epv = null;
                return null;
            }
        }
    }

    /// <summary>设置主音量（0-100）。成功返回 true。</summary>
    public static bool SetPercent(double percent)
    {
        lock (_lock)
        {
            var epv = Ensure();
            if (epv is null) return false;
            try
            {
                float v = (float)(Math.Clamp(percent, 0, 100) / 100.0);
                var ctx = Guid.Empty;
                return epv.SetMasterVolumeLevelScalar(v, ref ctx) == 0;
            }
            catch
            {
                _epv = null;
                return false;
            }
        }
    }

    public static bool? GetMuted()
    {
        lock (_lock)
        {
            var epv = Ensure();
            if (epv is null) return null;
            try
            {
                if (epv.GetMute(out bool m) != 0) { _epv = null; return null; }
                return m;
            }
            catch
            {
                _epv = null;
                return null;
            }
        }
    }

    private static IAudioEndpointVolume? Ensure()
    {
        if (_epv is not null) return _epv;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (enumeratorType is null) return null;

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumeratorType)!;
            // eRender = 0, eConsole = 0
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out var device) != 0 || device is null) return null;

            var iid = typeof(IAudioEndpointVolume).GUID;
            // CLSCTX_ALL
            if (device.Activate(ref iid, 23, IntPtr.Zero, out object obj) != 0 || obj is null) return null;

            _epv = (IAudioEndpointVolume)obj;
            return _epv;
        }
        catch
        {
            _epv = null;
            return null;
        }
    }

    // ---------------- COM 声明 ----------------

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
