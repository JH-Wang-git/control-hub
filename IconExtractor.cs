using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

/// <summary>读取 exe 关联图标的请求体。</summary>
public sealed record IconRequest(string? Path);

/// <summary>从 .exe 里取出程序图标，存成 png 放到 uploads 目录。</summary>
[SupportedOSPlatform("windows")]
public static class IconExtractor
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIcons(
        string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>取 exe 的图标，返回 /uploads/xxx.png；取不到返回 null。</summary>
    public static string? ExtractPng(string exe, string uploadDir)
    {
        if (!File.Exists(exe)) return null;

        Bitmap? best = null;
        foreach (var size in new[] { 256, 128, 64, 48, 32 })
        {
            var bmp = LoadIcon(exe, size);
            if (bmp is null) continue;
            best = bmp;
            if (size >= 256) break;      // 有 256 就不必再退化
        }
        if (best is null)
        {
            try
            {
                using var ico = Icon.ExtractAssociatedIcon(exe);
                if (ico is null) return null;
                best = ico.ToBitmap();
            }
            catch
            {
                return null;
            }
        }

        Directory.CreateDirectory(uploadDir);
        var name = DateTime.Now.ToString("yyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6] + ".png";
        var full = Path.Combine(uploadDir, name);

        // 写一个正方形画布，居中铺图标，手机上不会因为长宽比被拉扁
        var side = Math.Max(best.Width, best.Height);
        using (var canvas = new Bitmap(side, side, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Transparent);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(best, (side - best.Width) / 2, (side - best.Height) / 2, best.Width, best.Height);
            canvas.Save(full, ImageFormat.Png);
        }
        best.Dispose();

        return "/uploads/" + name;
    }

    private static Bitmap? LoadIcon(string exe, int size)
    {
        var handles = new IntPtr[1];
        var ids = new uint[1];
        uint got;
        try
        {
            got = PrivateExtractIcons(exe, 0, size, size, handles, ids, 1, 0);
        }
        catch
        {
            return null;
        }
        if (got == 0 || handles[0] == IntPtr.Zero) return null;

        try
        {
            using var ico = Icon.FromHandle(handles[0]);
            var src = ico.ToBitmap();
            if (src.Width == size && src.Height == size) return src;
            var scaled = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.Clear(Color.Transparent);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, size, size);
            }
            src.Dispose();
            return scaled;
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(handles[0]);
        }
    }

    /// <summary>只给了文件名（如 notepad.exe）时，到 PATH 里找一找。</summary>
    public static string? TryResolveOnPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name += ".exe";

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim().Trim('"'), name);
                if (File.Exists(full)) return full;
            }
            catch
            {
                // 非法目录名，跳过
            }
        }

        foreach (var special in new[]
                 {
                     Environment.SpecialFolder.System,
                     Environment.SpecialFolder.Windows,
                     Environment.SpecialFolder.SystemX86,
                 })
        {
            try
            {
                var dir = Environment.GetFolderPath(special);
                if (string.IsNullOrEmpty(dir)) continue;
                var full = Path.Combine(dir, name);
                if (File.Exists(full)) return full;
            }
            catch
            {
            }
        }

        return null;
    }
}
