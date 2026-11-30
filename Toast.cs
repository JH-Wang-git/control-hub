using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace ControlHub;

/// <summary>
/// Windows 通知中心（Toast）。托盘气泡在 Win11 上有时不弹、也不进通知中心，
/// 所以这里走系统 Toast：先把 AppUserModelId 注册到 HKCU，再发通知。
/// 失败（比如系统禁用了通知）返回 false，调用方可以退回托盘气泡。
/// </summary>
public static class Toast
{
    private const string Aumid = "ControlHub.Desktop";
    private const string DisplayName = "ControlHub 控制台";

    private static bool _registered;

    /// <summary>发一条系统通知。返回 false 表示没能发出去（调用方应退回气泡）。</summary>
    public static bool TryShow(string title, string body)
    {
        try
        {
            EnsureRegistered();

            var xml = new XmlDocument();
            xml.LoadXml(
                "<toast activationType=\"foreground\">" +
                "<visual><binding template=\"ToastGeneric\">" +
                "<text>" + Esc(title) + "</text>" +
                "<text>" + Esc(body) + "</text>" +
                "</binding></visual>" +
                "<audio silent=\"true\" />" +
                "</toast>");

            var toast = new ToastNotification(xml);
            ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Add("toast: 失败 " + ex.GetType().Name + ": " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// 让 Windows 认识这个 AppUserModelId：没有它，未打包的桌面程序发的 Toast 会被丢掉。
    /// 只需要注册一次（注册表里已经在就算了）。
    /// </summary>
    private static void EnsureRegistered()
    {
        if (_registered) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(
                @"Software\Classes\AppUserModelId\" + Aumid, writable: true);
            if (key != null)
            {
                var exe = Environment.ProcessPath ?? "";
                key.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
                if (!string.IsNullOrEmpty(exe))
                    key.SetValue("IconUri", exe, RegistryValueKind.String);
                key.SetValue("ShowInSettings", 1, RegistryValueKind.DWord);
            }
            _registered = true;
        }
        catch (Exception ex)
        {
            DebugLog.Add("toast: 注册 AppUserModelId 失败 " + ex.Message);
        }
    }

    private static string Esc(string s) => (s ?? "")
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;");
}
