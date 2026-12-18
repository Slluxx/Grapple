using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Grapple.UI;

public static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create()
    {
        using var bitmap = new Bitmap(64, 64);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var brush = new SolidBrush(Theme.Accent);
            graphics.FillEllipse(brush, 2, 2, 60, 60);
            using var font = new Font("Segoe UI", 32, FontStyle.Bold, GraphicsUnit.Pixel);
            TextRenderer.DrawText(graphics, "G", font, new Rectangle(0, 1, 64, 64), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}
