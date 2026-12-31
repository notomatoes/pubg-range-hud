using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using PUBGRangeHUD.Core;

namespace PUBGRangeHUD.App;

internal static class ScreenCapture
{
    public static Screen GetScreen(int monitorIndex)
    {
        var screens = Screen.AllScreens;
        if (screens.Length == 0) return Screen.PrimaryScreen!;
        if (monitorIndex >= 0 && monitorIndex < screens.Length) return screens[monitorIndex];
        return Screen.PrimaryScreen ?? screens[0];
    }

    public static (byte[] Rgba, int Width, int Height) CaptureMonitorRgba(int monitorIndex, int maxDim = 1280)
    {
        var screen = GetScreen(monitorIndex);
        var bounds = screen.Bounds;
        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
        {
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        }

        double scale = Math.Min(1.0, (double)maxDim / Math.Max(bounds.Width, bounds.Height));
        if (scale >= 0.999)
            return MapAssets.BitmapToRgba(full);

        int dstW = Math.Max(64, (int)Math.Round(bounds.Width * scale));
        int dstH = Math.Max(64, (int)Math.Round(bounds.Height * scale));
        using var resized = new Bitmap(dstW, dstH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.DrawImage(full, 0, 0, dstW, dstH);
        }
        return MapAssets.BitmapToRgba(resized);
    }
}
