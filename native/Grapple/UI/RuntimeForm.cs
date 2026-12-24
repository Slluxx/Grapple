using System.Diagnostics;
using Grapple.Core;
using Grapple.Model;
using Grapple.Services;

namespace Grapple.UI;

/// <summary>
/// Runtime manager for one app: script toggles and metadata, live pages, and
/// the app log. Everything here works while the app keeps running.
/// </summary>
public sealed class RuntimeForm : Form
{
    private readonly Profile _profile;
    private readonly Button[] _tabButtons;
    private readonly Panel[] _tabViews;
    private int _tabIndex;
    private readonly ListView _scripts;
    private readonly ListView _pages;
    private readonly TextBox _log;
    private readonly Label _scriptSummary;
    private readonly Label _pageSummary;
    private readonly CheckBox _safeMode;
    private readonly System.Windows.Forms.Timer _timer;
    private bool _loadingScripts;
    private bool _ready;

    public RuntimeForm(Profile profile, string initialTab = "scripts")
    {
        _profile = profile;
        Text = $"{profile.DisplayName} · Runtime";
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui();
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 640);
        MinimumSize = new Size(760, 500);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        var title = Theme.Label(profile.DisplayName, 13f, Theme.Text, FontStyle.Bold);
        title.AutoSize = false;
        title.AutoEllipsis = true;
        title.Location = new Point(20, 14);
        title.Width = 700;
        title.Height = 22;
        var subtitle = Theme.Label(profile.ResolvedScriptsDir, 8.5f, Theme.Muted);
        subtitle.Location = new Point(20, 34);
        subtitle.AutoSize = false;
        subtitle.AutoEllipsis = true;
        subtitle.Width = 600;
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        _safeMode = new CheckBox
        {
            Text = "Safe mode (no scripts)",
            ForeColor = Theme.Warning,
            BackColor = Theme.Background,
            AutoSize = false,
            Size = new Size(180, 24),
            Location = new Point(780, 17),
            Checked = profile.SafeMode,
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        _safeMode.CheckedChanged += (_, _) => ToggleSafeMode();
        header.Controls.Add(_safeMode);
        header.Resize += (_, _) =>
        {
            _safeMode.Left = Math.Max(20, header.ClientSize.Width - _safeMode.Width - 20);
            var width = Math.Max(80, _safeMode.Left - title.Left - 16);
            title.Width = width;
            subtitle.Width = width;
        };

        var nav = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        nav.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, nav.Height - 1, nav.Width, nav.Height - 1);
        };
        var tabNames = new[] { "Scripts", "Pages", "Log" };
        _tabButtons = new Button[tabNames.Length];
        for (var index = 0; index < tabNames.Length; index++)
        {
            var tabIndex = index;
            var button = new Button
            {
                Text = tabNames[index],
                Location = new Point(20 + index * 90, 7),
                Size = new Size(82, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Background,
                ForeColor = Theme.Muted,
                Font = Theme.Ui(9.5f),
                Cursor = Cursors.Hand,
                TabStop = false,
                UseVisualStyleBackColor = false,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Theme.Surface;
            button.FlatAppearance.MouseDownBackColor = Theme.SurfaceRaised;
            button.Click += (_, _) => ShowTab(tabIndex);
            nav.Controls.Add(button);
            _tabButtons[index] = button;
        }

        var body = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            Padding = new Padding(20, 14, 20, 12),
        };
        var scriptsView = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        var pagesView = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        var logView = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        _tabViews = new[] { scriptsView, pagesView, logView };

        _scripts = MakeList();
        _scripts.CheckBoxes = true;
        _scripts.Columns.Add("", 32);
        _scripts.Columns.Add("Script", 200);
        _scripts.Columns.Add("File", 250);
        _scripts.Columns.Add("Run at", 75);
        _scripts.Columns.Add("Match", 230);
        _scripts.Columns.Add("Last error", 160);
        _scripts.ItemChecked += ScriptChecked;
        _scripts.Resize += (_, _) => FitScriptColumns();

        _scriptSummary = Theme.Label("", 8.5f, Theme.Muted);
        _scriptSummary.Dock = DockStyle.Bottom;
        _scriptSummary.Height = 24;
        _scriptSummary.Padding = new Padding(0, 6, 0, 0);
        _scriptSummary.AutoEllipsis = true;

        var scriptButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Background,
            Padding = new Padding(0, 5, 0, 0),
        };
        scriptButtons.Controls.Add(Button("Rescan", RescanScripts));
        scriptButtons.Controls.Add(Button("Open folder", () => OpenFolder(_profile.ResolvedScriptsDir)));
        scriptButtons.Controls.Add(Button("New script", NewScript));
        scriptButtons.Controls.Add(Button("Enable all", () => SetAll(true)));
        scriptButtons.Controls.Add(Button("Disable all", () => SetAll(false)));
        scriptButtons.Controls.Add(Button("Reload scripts", () =>
        {
            ControlStore.Send(_profile, "reload-scripts");
            SetNotice("Reload requested.");
        }));

        scriptsView.Controls.Add(_scripts);
        scriptsView.Controls.Add(scriptButtons);
        scriptsView.Controls.Add(_scriptSummary);

        _pages = MakeList();
        _pages.Columns.Add("Title", 180);
        _pages.Columns.Add("URL", 520);
        _pages.Columns.Add("State", 140);
        _pages.DoubleClick += (_, _) => OpenSelectedPage();
        _pages.Resize += (_, _) => FitPageColumns();

        _pageSummary = Theme.Label("", 8.5f, Theme.Muted);
        _pageSummary.Dock = DockStyle.Bottom;
        _pageSummary.Height = 24;
        _pageSummary.Padding = new Padding(0, 6, 0, 0);
        _pageSummary.AutoEllipsis = true;

        var pageButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Background,
            Padding = new Padding(0, 5, 0, 0),
        };
        pageButtons.Controls.Add(Button("Refresh", RefreshPages));
        pageButtons.Controls.Add(Button("Open DevTools", OpenSelectedPage));
        pageButtons.Controls.Add(Button("Reload page", ReloadSelectedPage));
        pageButtons.Controls.Add(Button("Reload all pages", () =>
        {
            ControlStore.Send(_profile, "reload-all");
            SetNotice("All pages will reload.");
        }));

        pagesView.Controls.Add(_pages);
        pagesView.Controls.Add(pageButtons);
        pagesView.Controls.Add(_pageSummary);

        _log = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Font = new Font("Cascadia Mono", 9f, FontStyle.Regular, GraphicsUnit.Point),
            BorderStyle = BorderStyle.None,
        };
        var logButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 42,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Background,
            Padding = new Padding(0, 5, 0, 0),
        };
        logButtons.Controls.Add(Button("Refresh", LoadLog));
        logButtons.Controls.Add(Button("Open log file", () => OpenFile(Paths.LogPath(_profile.Name))));
        logButtons.Controls.Add(Button("Open app folder", () => OpenFolder(Path.GetDirectoryName(_profile.Exe) ?? Paths.DataDir)));
        logView.Controls.Add(_log);
        logView.Controls.Add(logButtons);

        body.Controls.Add(scriptsView);
        body.Controls.Add(pagesView);
        body.Controls.Add(logView);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            ColumnCount = 1,
            RowCount = 3,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(nav, 0, 1);
        root.Controls.Add(body, 0, 2);
        Controls.Add(root);

        _tabIndex = initialTab.Equals("pages", StringComparison.OrdinalIgnoreCase)
            ? 1
            : initialTab.Equals("log", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
        ShowTab(_tabIndex);

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    private static ListView MakeList()
    {
        var list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false,
            MultiSelect = false,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.None,
            Font = Theme.Ui(8.7f),
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            OwnerDraw = true,
        };
        list.HandleCreated += (_, _) => Theme.DarkListView(list);
        list.DrawColumnHeader += (_, e) =>
        {
            using var background = new SolidBrush(Theme.SurfaceRaised);
            e.Graphics.FillRectangle(background, e.Bounds);
            using var border = new Pen(Theme.Border);
            e.Graphics.DrawLine(border, e.Bounds.Left, e.Bounds.Bottom - 1,
                e.Bounds.Right, e.Bounds.Bottom - 1);
            var textBounds = new Rectangle(e.Bounds.Left + 7, e.Bounds.Top,
                Math.Max(0, e.Bounds.Width - 14), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", list.Font, textBounds,
                Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        list.DrawItem += (_, e) => e.DrawDefault = true;
        list.DrawSubItem += (_, e) => e.DrawDefault = true;
        return list;
    }

    private static Button Button(string text, Action action)
    {
        var button = Theme.Button(text, Theme.Text, Theme.SurfaceRaised, 108, 28);
        button.Margin = new Padding(0, 0, 8, 0);
        button.Click += (_, _) => action();
        return button;
    }

    private void FitScriptColumns()
    {
        if (_scripts.Columns.Count != 6 || _scripts.ClientSize.Width < 240) return;
        var available = _scripts.ClientSize.Width - 20;
        var rest = available - 32 - 70;
        var script = Math.Max(140, (int)(rest * 0.22));
        var file = Math.Max(160, (int)(rest * 0.24));
        var match = Math.Max(150, (int)(rest * 0.28));
        var error = Math.Max(80, rest - script - file - match);
        _scripts.Columns[1].Width = script;
        _scripts.Columns[2].Width = file;
        _scripts.Columns[3].Width = 70;
        _scripts.Columns[4].Width = match;
        _scripts.Columns[5].Width = error;
    }

    private void FitPageColumns()
    {
        if (_pages.Columns.Count != 3 || _pages.ClientSize.Width < 240) return;
        var available = _pages.ClientSize.Width - 20;
        _pages.Columns[0].Width = 200;
        _pages.Columns[1].Width = Math.Max(220, available - 200 - 140);
        _pages.Columns[2].Width = 140;
    }

    private void ShowTab(int index)
    {
        if (index < 0 || index >= _tabViews.Length) return;
        _tabIndex = index;
        for (var i = 0; i < _tabViews.Length; i++)
        {
            var selected = i == index;
            _tabViews[i].Visible = selected;
            _tabButtons[i].BackColor = selected ? Theme.SurfaceRaised : Theme.Background;
            _tabButtons[i].ForeColor = selected ? Theme.Text : Theme.Muted;
        }
        if (index == 0) RescanScripts();
        else if (index == 1) RefreshPages();
        else LoadLog();
    }

    private void OnTick()
    {
        if (_tabIndex == 1) RefreshPages();
        else if (_tabIndex == 2) LoadLog();
    }

    private void RescanScripts()
    {
        if (_loadingScripts) return;
        _loadingScripts = true;
        try
        {
            var state = StateStore.Read(_profile);
            var errors = state?.ScriptErrors ?? new List<ScriptErrorState>();
            var scripts = ScriptCatalog.Load(_profile);
            _scripts.BeginUpdate();
            _scripts.Items.Clear();
            foreach (var script in scripts)
            {
                var error = errors.FirstOrDefault(item =>
                    string.Equals(item.Script, script.Key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Script, script.Name, StringComparison.OrdinalIgnoreCase));
                var item = new ListViewItem("") { Tag = script, Checked = script.Enabled };
                item.SubItems.Add(script.Name);
                item.SubItems.Add(script.Key);
                item.SubItems.Add(script.RunAt);
                item.SubItems.Add(script.Match.Count == 0 ? "every page" : string.Join(", ", script.Match));
                item.SubItems.Add(error?.Message ?? "");
                if (error is not null) item.ForeColor = Theme.Warning;
                _scripts.Items.Add(item);
            }
            _scripts.EndUpdate();

            var enabled = scripts.Count(script => script.Enabled);
            _scriptSummary.Text = scripts.Count == 0
                ? "No scripts yet. Add one or drop a .js / .css file into the folder."
                : $"{enabled} of {scripts.Count} enabled";
            if (_safeMode.Checked != _profile.SafeMode) _safeMode.Checked = _profile.SafeMode;
        }
        finally
        {
            _loadingScripts = false;
        }
    }

    private void ScriptChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (!_ready || _loadingScripts || e.Item.Tag is not ScriptDefinition script) return;
        if (script.Enabled == e.Item.Checked) return;
        script.Enabled = e.Item.Checked;
        _profile.ScriptOverrides ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        _profile.ScriptOverrides[script.Key] = e.Item.Checked;
        ProfileStore.Save(_profile);
        ControlStore.Send(_profile, "reload-scripts");
        var enabled = ScriptCatalog.Load(_profile).Count(item => item.Enabled);
        _scriptSummary.Text = $"{enabled} script(s) enabled · reload requested";
    }

    private void SetAll(bool enabled)
    {
        _profile.ScriptOverrides ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        _loadingScripts = true;
        try
        {
            foreach (ListViewItem item in _scripts.Items)
            {
                if (item.Tag is not ScriptDefinition script) continue;
                item.Checked = enabled;
                script.Enabled = enabled;
                _profile.ScriptOverrides[script.Key] = enabled;
            }
        }
        finally
        {
            _loadingScripts = false;
        }
        ProfileStore.Save(_profile);
        ControlStore.Send(_profile, "reload-scripts");
        _scriptSummary.Text = $"{_scripts.Items.Count} script(s) {(enabled ? "enabled" : "disabled")}";
    }

    private void NewScript()
    {
        var dir = _profile.ResolvedScriptsDir;
        Directory.CreateDirectory(dir);
        var index = 1;
        string path;
        do
        {
            path = Path.Combine(dir, index == 1 ? "script.js" : $"script-{index}.js");
            index++;
        } while (File.Exists(path));

        File.WriteAllText(path, $$"""
            // ==Grapple==
            // @name New script
            // @match *
            // @run-at document-start
            // @order 100
            // ==/Grapple==

            grapple.early(() => {
              // document-start: document.body may not exist yet
            });

            grapple.domReady(() => {
              grapple.log("new script loaded");
            });
            """);
        var template = Path.Combine(Paths.TemplatesDir, "new-script.js");
        if (File.Exists(template))
        {
            try { File.WriteAllText(path, File.ReadAllText(template)); } catch { /* keep default */ }
        }
        ProfileStore.Save(_profile);
        RescanScripts();
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { /* ignore */ }
    }

    private void ToggleSafeMode()
    {
        if (_loadingScripts) return;
        _profile.SafeMode = _safeMode.Checked;
        ProfileStore.Save(_profile);
        ControlStore.Send(_profile, "reload-scripts");
        SetNotice(_profile.SafeMode ? "Safe mode enabled; scripts are disabled." : "Safe mode disabled.");
    }

    private void RefreshPages()
    {
        var state = StateStore.Read(_profile);
        _pages.BeginUpdate();
        _pages.Items.Clear();
        if (state is not null)
        {
            foreach (var page in state.Pages)
            {
                var item = new ListViewItem(string.IsNullOrWhiteSpace(page.Title) ? "(untitled)" : page.Title)
                {
                    Tag = page,
                };
                item.SubItems.Add(page.Url);
                item.SubItems.Add(page.Injected
                    ? page.DocumentStart ? "injected · document-start" : "injected"
                    : "waiting");
                if (page.Injected) item.ForeColor = Theme.Success;
                _pages.Items.Add(item);
            }
        }
        _pages.EndUpdate();
        _pageSummary.Text = state is null
            ? "The app is not running with Grapple. Start it normally to see pages."
            : $"{state.Pages.Count} page(s) · port {state.Port}" +
              (state.ScriptErrors.Count > 0 ? $" · {state.ScriptErrors.Count} script error(s)" : "");
        if (_safeMode.Checked != _profile.SafeMode) _safeMode.Checked = _profile.SafeMode;
    }

    private void OpenSelectedPage()
    {
        var state = StateStore.Read(_profile);
        if (state is null || state.Port <= 0 || !Ports.IsAlive(state.Port))
        {
            SetNotice("The app is not running with Grapple.");
            return;
        }
        var page = _pages.SelectedItems.Count > 0 ? _pages.SelectedItems[0].Tag as PageState : null;
        DevTools.Open(_profile, state.Port, page?.Id);
    }

    private void ReloadSelectedPage()
    {
        var page = _pages.SelectedItems.Count > 0 ? _pages.SelectedItems[0].Tag as PageState : null;
        ControlStore.Send(_profile, "reload-page", page?.Id);
        SetNotice(page is null ? "Reload requested for the first page." : "Reload requested.");
    }

    private void LoadLog()
    {
        var file = Paths.LogPath(_profile.Name);
        try
        {
            if (!File.Exists(file))
            {
                _log.Text = "No log entries yet.";
                return;
            }
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = (int)Math.Min(stream.Length, 512 * 1024);
            stream.Seek(-length, SeekOrigin.End);
            using var reader = new StreamReader(stream);
            _log.Text = reader.ReadToEnd();
            if (_log.TextLength > 0) _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }
        catch (Exception ex)
        {
            _log.Text = "Could not read log: " + ex.Message;
        }
    }

    private void SetNotice(string text)
    {
        _scriptSummary.Text = text;
        _pageSummary.Text = text;
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start("explorer.exe", $"\"{path}\"");
        }
        catch
        {
            // ignore
        }
    }

    private static void OpenFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // ignore
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        FitScriptColumns();
        FitPageColumns();
        Theme.DarkListView(_scripts);
        Theme.DarkListView(_pages);
        _ready = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
