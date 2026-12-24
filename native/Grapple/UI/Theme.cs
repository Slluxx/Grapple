using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Grapple.UI;

public static class Theme
{
    public static readonly Color Background = Color.FromArgb(15, 17, 23);
    public static readonly Color Surface = Color.FromArgb(25, 28, 37);
    public static readonly Color SurfaceHover = Color.FromArgb(33, 37, 48);
    public static readonly Color SurfaceRaised = Color.FromArgb(38, 42, 55);
    public static readonly Color Border = Color.FromArgb(44, 49, 63);
    public static readonly Color Text = Color.FromArgb(232, 234, 240);
    public static readonly Color Muted = Color.FromArgb(140, 146, 163);
    public static readonly Color Accent = Color.FromArgb(124, 92, 255);
    public static readonly Color AccentHover = Color.FromArgb(146, 120, 255);
    public static readonly Color AccentSoft = Color.FromArgb(48, 41, 79);
    public static readonly Color Success = Color.FromArgb(52, 211, 153);
    public static readonly Color Warning = Color.FromArgb(251, 191, 36);
    public static readonly Color Danger = Color.FromArgb(248, 113, 113);

    public static Font Ui(float size = 9.5f, FontStyle style = FontStyle.Regular) =>
        new("Segoe UI", size, style, GraphicsUnit.Point);

    public static Button Button(string text, Color fore, Color back, int width = 86, int height = 30,
        bool bold = false)
    {
        var button = new Button
        {
            Text = text,
            ForeColor = fore,
            BackColor = back,
            FlatStyle = FlatStyle.Flat,
            Font = Ui(9f, bold ? FontStyle.Bold : FontStyle.Regular),
            Size = new Size(width, height),
            Cursor = Cursors.Hand,
            TabStop = false,
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Lighten(back, 18);
        button.FlatAppearance.MouseDownBackColor = Lighten(back, 6);
        return button;
    }

    public static Color Lighten(Color color, int amount) =>
        Color.FromArgb(
            Math.Min(255, color.R + amount),
            Math.Min(255, color.G + amount),
            Math.Min(255, color.B + amount));

    public static Label Label(string text, float size, Color color, FontStyle style = FontStyle.Regular) =>
        new()
        {
            Text = text,
            Font = Ui(size, style),
            ForeColor = color,
            BackColor = Color.Transparent,
            AutoSize = true,
            UseMnemonic = false,
        };

    public static void Round(Control control, int radius)
    {
        var path = new GraphicsPath();
        var bounds = new Rectangle(0, 0, control.Width, control.Height);
        var d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        control.Region = new Region(path);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    private const int LvmGetHeader = 0x1000 + 31;

    /// <summary>Use the dark native scrollbars and column header when Windows supports them.</summary>
    public static void DarkListView(ListView view)
    {
        try
        {
            if (!view.IsHandleCreated) return;
            SetWindowTheme(view.Handle, "DarkMode_Explorer", null);
            var header = SendMessage(view.Handle, LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) SetWindowTheme(header, "DarkMode_ItemsView", null);
        }
        catch
        {
            // older Windows versions can keep the light header
        }
    }

    public static void DarkTitleBar(Form form)
    {
        try
        {
            var dark = 1;
            if (DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(form.Handle, 19, ref dark, sizeof(int));
        }
        catch
        {
            // older Windows keeps the light title bar
        }
    }
}
