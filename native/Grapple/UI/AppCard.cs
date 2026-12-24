using System.Drawing.Drawing2D;
using Grapple.Core;
using Grapple.Model;
using Grapple.Services;

namespace Grapple.UI;

public sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.SurfaceRaised;
    public override Color ImageMarginGradientBegin => Theme.SurfaceRaised;
    public override Color ImageMarginGradientMiddle => Theme.SurfaceRaised;
    public override Color ImageMarginGradientEnd => Theme.SurfaceRaised;
    public override Color MenuItemSelected => Theme.SurfaceHover;
    public override Color MenuItemSelectedGradientBegin => Theme.SurfaceHover;
    public override Color MenuItemSelectedGradientEnd => Theme.SurfaceHover;
    public override Color MenuItemBorder => Theme.Border;
    public override Color MenuBorder => Theme.Border;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
}

public static class DarkMenu
{
    public static ContextMenuStrip Create()
    {
        var menu = new ContextMenuStrip
        {
            BackColor = Theme.SurfaceRaised,
            ForeColor = Theme.Text,
            Renderer = new ToolStripProfessionalRenderer(new DarkColorTable()),
            ShowImageMargin = false,
            Padding = new Padding(2),
            Font = Theme.Ui(9.5f),
        };
        return menu;
    }

    public static ToolStripMenuItem Item(string text, Action action)
    {
        var item = new ToolStripMenuItem(text) { ForeColor = Theme.Text, BackColor = Theme.SurfaceRaised };
        item.Click += (_, _) => action();
        return item;
    }

    public static ToolStripMenuItem Item(string text, bool check, Action toggled)
    {
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = Theme.Text,
            BackColor = Theme.SurfaceRaised,
            Checked = check,
            CheckOnClick = true,
        };
        item.Click += (_, _) => toggled();
        return item;
    }
}

public sealed class AppCard : Panel
{
    private readonly Profile _profile;
    private readonly PictureBox _icon;
    private readonly Label _name;
    private readonly Label _path;
    private readonly Label _meta;
    private readonly Label _status;
    private readonly Button _primary;
    private readonly Button _devTools;
    private readonly Button _menuButton;
    private readonly FlowLayoutPanel _actions;

    public Profile Profile => _profile;

    public event Action<AppCard>? InstallRequested;
    public event Action<AppCard>? RestartRequested;
    public event Action<AppCard>? DevToolsRequested;
    public event Action<AppCard>? SettingsRequested;
    public event Action<AppCard>? RemoveRequested;
    public event Action<AppCard>? UninstallRequested;
    public event Action<AppCard>? ToggleRequested;
    public event Action<AppCard>? ChangeMethodRequested;
    public event Action<AppCard>? OpenScriptsRequested;
    public event Action<AppCard>? OpenLogRequested;
    public event Action<AppCard>? RuntimeRequested;
    public event Action<AppCard>? SafeModeRequested;
    public event Action<AppCard>? LocateRequested;

    public AppCard(Profile profile)
    {
        _profile = profile;
        Height = 100;
        Width = 700;
        Margin = new Padding(0, 0, 0, 10);
        BackColor = Theme.Surface;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Cursor = Cursors.Default;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Color.Transparent,
            Padding = new Padding(16, 12, 16, 10),
            Margin = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 56));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 292));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _icon = new PictureBox
        {
            Size = new Size(44, 44),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 7, 10, 0),
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
        };
        LoadIcon();

        var info = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = new Padding(0) };
        _name = Theme.Label(profile.DisplayName, 11.5f, Theme.Text, FontStyle.Bold);
        _name.Location = new Point(0, 2);
        _name.AutoSize = false;
        _name.AutoEllipsis = true;
        _name.Height = 24;

        _path = Theme.Label(profile.Exe, 8.5f, Theme.Muted);
        _path.Location = new Point(0, 28);
        _path.AutoSize = false;
        _path.AutoEllipsis = true;
        _path.Height = 17;

        _meta = Theme.Label("", 8.5f, Theme.Muted);
        _meta.Location = new Point(0, 47);
        _meta.AutoSize = false;
        _meta.Height = 17;
        _meta.Cursor = Cursors.Hand;

        info.Controls.Add(_name);
        info.Controls.Add(_path);
        info.Controls.Add(_meta);
        info.Resize += (_, _) => LayoutInfo(info);

        var side = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = new Padding(0) };
        _status = new Label
        {
            Text = "● Not running",
            Font = Theme.Ui(9f),
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            AutoSize = false,
            Height = 22,
            TextAlign = ContentAlignment.MiddleRight,
            Dock = DockStyle.Top,
        };

        _primary = Theme.Button("Install", Color.White, Theme.Accent, 84, 30, bold: true);
        _primary.Click += (_, _) =>
        {
            if (!Injector.IsInstalled(_profile)) InstallRequested?.Invoke(this);
            else RestartRequested?.Invoke(this);
        };

        _devTools = Theme.Button("DevTools", Theme.Text, Theme.SurfaceRaised, 84, 30);
        _devTools.Click += (_, _) => DevToolsRequested?.Invoke(this);

        _menuButton = Theme.Button("⋯", Theme.Text, Theme.SurfaceRaised, 34, 30, bold: true);
        _menuButton.Font = Theme.Ui(12f, FontStyle.Bold);
        _menuButton.Click += (_, _) => ShowMenu();

        _actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 34,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
            Padding = new Padding(0, 2, 0, 0),
        };
        _actions.Controls.Add(_menuButton);
        _actions.Controls.Add(_devTools);
        _actions.Controls.Add(_primary);

        side.Controls.Add(_status);
        side.Controls.Add(_actions);

        var tip = new ToolTip { AutoPopDelay = 8000, InitialDelay = 400 };
        tip.SetToolTip(_path, profile.Exe);
        tip.SetToolTip(_meta, profile.ResolvedScriptsDir);
        tip.SetToolTip(_status, "Injection status");

        layout.Controls.Add(_icon, 0, 0);
        layout.Controls.Add(info, 1, 0);
        layout.Controls.Add(side, 2, 0);
        Controls.Add(layout);

        _meta.Click += (_, _) => OpenScriptsRequested?.Invoke(this);
        RefreshProfile();
        SetRunning(false);
    }

    private void LayoutInfo(Panel info)
    {
        var width = Math.Max(80, info.Width - 4);
        _name.Width = width;
        _path.Width = width;
        _meta.Width = width;
    }

    private void LoadIcon()
    {
        try
        {
            using var icon = Icon.ExtractAssociatedIcon(_profile.Exe);
            if (icon is not null) _icon.Image = icon.ToBitmap();
        }
        catch
        {
            // fall back to a letter
        }

        if (_icon.Image is null)
        {
            var bitmap = new Bitmap(44, 44);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Theme.AccentSoft);
            graphics.FillEllipse(brush, 0, 0, 43, 43);
            var letter = string.IsNullOrEmpty(_profile.DisplayName) ? "?" : _profile.DisplayName[..1].ToUpperInvariant();
            using var font = Theme.Ui(18f, FontStyle.Bold);
            TextRenderer.DrawText(graphics, letter, font, new Rectangle(0, 0, 44, 44), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            _icon.Image = bitmap;
        }
    }

    public void RefreshProfile()
    {
        _name.Text = _profile.DisplayName;
        _path.Text = _profile.Exe;
        var method = Injector.MethodLabel(_profile);
        if (_profile.Disabled && Injector.HasMethod(_profile)) method += " · paused";
        if (_profile.SafeMode) method += " · safe mode";
        var group = string.IsNullOrWhiteSpace(_profile.Group) ? "" : _profile.Group + "  ·  ";
        _meta.Text = $"{group}{method}  ·  {ScriptCount(_profile)}  ·  open scripts";
    }

    public void SetStatus(string text, Color color)
    {
        if (IsDisposed) return;
        _status.Text = "● " + text;
        _status.ForeColor = color;
    }

    public void SetRunning(bool running)
    {
        var hasMethod = Injector.HasMethod(_profile);
        var installed = hasMethod && Injector.IsInstalled(_profile);
        _primary.Text = !hasMethod ? "Install" : installed ? "Restart" : "Repair";
        var accent = !installed;
        _primary.BackColor = accent ? Theme.Accent : Theme.SurfaceRaised;
        _primary.ForeColor = accent ? Color.White : Theme.Text;
        _primary.FlatAppearance.MouseOverBackColor = accent ? Theme.AccentHover : Theme.SurfaceHover;
        _primary.Visible = !installed || running;
        _devTools.Enabled = running;
        _devTools.ForeColor = running ? Theme.Text : Theme.Muted;
        RefreshProfile();
    }

    public void SetBusy(string text) => SetStatus(text, Theme.Accent);

    public void ShowMenu()
    {
        var menu = DarkMenu.Create();

        if (!Injector.HasMethod(_profile))
        {
            menu.Items.Add(DarkMenu.Item("Install injection…", () => InstallRequested?.Invoke(this)));
        }
        else
        {
            if (!Injector.IsInstalled(_profile))
                menu.Items.Add(DarkMenu.Item("Repair injection…", () => InstallRequested?.Invoke(this)));
            menu.Items.Add(DarkMenu.Item("Change attachment method…", () => ChangeMethodRequested?.Invoke(this)));
            menu.Items.Add(DarkMenu.Item(_profile.Disabled ? "Enable injection" : "Pause injection",
                () => ToggleRequested?.Invoke(this)));
            menu.Items.Add(DarkMenu.Item("Uninstall injection", () => UninstallRequested?.Invoke(this)));
        }

        menu.Items.Add(new ToolStripSeparator());
        if (!File.Exists(_profile.Exe))
            menu.Items.Add(DarkMenu.Item("Locate app executable…", () => LocateRequested?.Invoke(this)));
        menu.Items.Add(DarkMenu.Item("Scripts & pages…", () => RuntimeRequested?.Invoke(this)));
        menu.Items.Add(DarkMenu.Item("Open scripts folder", () => OpenScriptsRequested?.Invoke(this)));
        menu.Items.Add(DarkMenu.Item(_profile.SafeMode ? "Disable safe mode" : "Safe mode (no scripts)",
            () => SafeModeRequested?.Invoke(this)));
        menu.Items.Add(DarkMenu.Item("View log in Grapple", () => OpenLogRequested?.Invoke(this)));
        menu.Items.Add(DarkMenu.Item("Open log file", () =>
        {
            try
            {
                var path = Paths.LogPath(_profile.Name);
                if (File.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                // ignore
            }
        }));
        menu.Items.Add(DarkMenu.Item("Open app folder", () =>
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_profile.Exe}\"");
            }
            catch
            {
                // ignore
            }
        }));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(DarkMenu.Item("App settings…", () => SettingsRequested?.Invoke(this)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(DarkMenu.Item("Remove app…", () => RemoveRequested?.Invoke(this)));
        menu.Show(_menuButton, new Point(0, _menuButton.Height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private static string ScriptCount(Profile profile)
    {
        try
        {
            var scripts = ScriptCatalog.Load(profile);
            var count = scripts.Count(script => script.Enabled);
            var errors = StateStore.Read(profile)?.ScriptErrors?.Count ?? 0;
            if (count == 0) return profile.SafeMode ? "safe mode" : "no scripts";
            var text = count == 1 ? "1 script" : $"{count} scripts";
            if (errors > 0) text += $" · {errors} error{(errors == 1 ? "" : "s")}";
            return text;
        }
        catch
        {
            return "scripts unavailable";
        }
    }
}
