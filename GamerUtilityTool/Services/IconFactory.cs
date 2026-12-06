using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace GamerUtilityTool.Services;

/// <summary>
/// Draws the app's "G" gauge logo at runtime (the same mark shown in the dashboard
/// sidebar) on a fully TRANSPARENT background, so the taskbar/tray icon is the logo
/// itself — never a white square. One source of truth for every icon surface.
/// (WPF media types are fully qualified to avoid clashing with the GDI+ ones.)
/// </summary>
public static class IconFactory
{
    private static readonly Color Blue = Color.FromArgb(0x3B, 0x82, 0xF6);
    private static readonly Color Violet = Color.FromArgb(0x8B, 0x5C, 0xF6);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Transparent 32bpp bitmap of the logo at the given square size.</summary>
    public static Bitmap CreateLogoBitmap(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float stroke = size * 0.12f;
        float margin = stroke * 0.55f + size * 0.07f;
        var rect = new RectangleF(margin, margin, size - 2 * margin, size - 2 * margin);
        float cx = size / 2f, cy = size / 2f;
        float r = (size - 2 * margin) / 2f;

        using var grad = new LinearGradientBrush(new RectangleF(0, 0, size, size), Blue, Violet, 45f);
        using var pen = new Pen(grad, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };

        // "G": ring open on the right (gap centred at 3 o'clock) + a short inward tongue.
        g.DrawArc(pen, rect, 28f, 304f);
        g.DrawLine(pen, cx, cy, cx + r, cy);
        return bmp;
    }

    /// <summary>Tray icon (owns its handle — safe to dispose).</summary>
    public static Icon CreateLogoIcon(int size = 32)
    {
        using Bitmap bmp = CreateLogoBitmap(size);
        IntPtr h = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(h);
            return (Icon)tmp.Clone();
        }
        finally { DestroyIcon(h); }
    }

    /// <summary>WPF image source for <c>Window.Icon</c> (transparent PNG).</summary>
    public static System.Windows.Media.ImageSource CreateLogoImageSource(int size = 256)
    {
        using Bitmap bmp = CreateLogoBitmap(size);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        ms.Position = 0;

        var img = new System.Windows.Media.Imaging.BitmapImage();
        img.BeginInit();
        img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }
}
