using System.Diagnostics;
using Grapple.Core;
using Grapple.Injection;
using Grapple.Model;
using Grapple.Services;

namespace Grapple.UI;

public sealed class MainForm : Form
{
    private FlowLayoutPanel _list = null!;
    private Panel _empty = null!;
    private Label _footerStatus = null!;
    private Label _emptyTitle = null!;
    private Label _emptyText = null!;
    private Button _addButton = null!;
    private Button _dataButton = null!;
    private Button _importButton = null!;
    private Button _exportButton = null!;
    private TextBox _search = null!;
    private Button _groupFilter = null!;
    private string _group = "All groups";
    private readonly Icon _appIcon;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Dictionary<string, AppCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _lastInjected = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);

    private List<Profile> _profiles = new();
    private DateTime _noticeUntil = DateTime.MinValue;
    private System.Windows.Forms.Timer? _noticeTimer;

    public MainForm(SingleInstance? single = null)
    {
        Text = "Grapple";
        ClientSize = new Size(900, 660);
        MinimumSize = new Size(780, 560);
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui();
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        AllowDrop = true;

        _appIcon = IconFactory.Create();
        Icon = _appIcon;

        BuildUi();
        Shown += (_, _) => _addButton.Focus();

        if (single is not null)
        {
            single.OnShowRequested += () =>
            {
                if (IsHandleCreated) BeginInvoke(new Action(ShowWindow));
            };
        }

        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
            {
                var exe = files.FirstOrDefault(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                if (exe is not null) AddApp(exe);
            }
        };

        LoadProfiles();

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => UpdateStatuses();
        _timer.Start();
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Background,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        Controls.Add(root);

        // -- header -------------------------------------------------------
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var title = Theme.Label("Grapple", 18f, Theme.Text, FontStyle.Bold);
        title.Location = new Point(24, 14);
        var subtitle = Theme.Label($"Set up once. Every normal launch is injected.  ·  v{Bundle.Version}", 9f, Theme.Muted);
        subtitle.Location = new Point(24, 50);

        _addButton = Theme.Button("+  Add app", Color.White, Theme.Accent, 118, 36, bold: true);
        _addButton.Click += (_, _) => AddApp();
        _addButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;

        _search = new TextBox
        {
            PlaceholderText = "Search apps…",
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.Ui(9f),
            Location = new Point(24, 70),
            Width = 250,
        };
        _search.TextChanged += (_, _) => RebuildCards();

        _groupFilter = Theme.Button("All groups  ▾", Theme.Text, Theme.Surface, 150, 23);
        _groupFilter.Location = new Point(284, 70);
        _groupFilter.TextAlign = ContentAlignment.MiddleLeft;
        _groupFilter.Padding = new Padding(8, 0, 0, 0);
        _groupFilter.AutoEllipsis = true;
        _groupFilter.FlatAppearance.BorderSize = 1;
        _groupFilter.FlatAppearance.BorderColor = Theme.Border;
        _groupFilter.Click += (_, _) =>
            _groupFilter.ContextMenuStrip?.Show(_groupFilter, new Point(0, _groupFilter.Height));

        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(_addButton);
        header.Controls.Add(_search);
        header.Controls.Add(_groupFilter);
        header.Resize += (_, _) =>
            _addButton.Location = new Point(Math.Max(24, header.Width - _addButton.Width - 24), 26);

        // -- content ------------------------------------------------------
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };

        _list = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Theme.Background,
            Padding = new Padding(24, 12, 24, 18),
        };
        _list.Resize += (_, _) => ResizeCards();

        _empty = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background, Visible = false };
        var emptyCard = BuildEmptyState(_empty);

        content.Controls.Add(_list);
        content.Controls.Add(_empty);
        _empty.BringToFront();

        _empty.Resize += (_, _) =>
        {
            emptyCard.Location = new Point(
                Math.Max(12, (_empty.ClientSize.Width - emptyCard.Width) / 2),
                Math.Max(20, (_empty.ClientSize.Height - emptyCard.Height) / 2));
        };

        // -- footer -------------------------------------------------------
        var footer = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        _footerStatus = Theme.Label("", 8.5f, Theme.Muted);
        _footerStatus.AutoSize = false;
        _footerStatus.AutoEllipsis = true;
        _footerStatus.Height = 20;
        _footerStatus.Location = new Point(24, 16);

        _dataButton = Theme.Button("Open data folder", Theme.Muted, Theme.Background, 118, 26);
        _dataButton.Font = Theme.Ui(8.5f);
        _dataButton.Click += (_, _) => OpenFolder(Paths.DataDir);

        _exportButton = Theme.Button("Export", Theme.Muted, Theme.Background, 72, 26);
        _exportButton.Font = Theme.Ui(8.5f);
        _exportButton.Click += (_, _) => ExportApps();

        _importButton = Theme.Button("Import", Theme.Muted, Theme.Background, 72, 26);
        _importButton.Font = Theme.Ui(8.5f);
        _importButton.Click += (_, _) => ImportApps();

        footer.Controls.Add(_footerStatus);
        footer.Controls.Add(_dataButton);
        footer.Controls.Add(_exportButton);
        footer.Controls.Add(_importButton);
        footer.Resize += (_, _) =>
        {
            _dataButton.Location = new Point(Math.Max(80, footer.Width - _dataButton.Width - 24), 11);
            _exportButton.Location = new Point(Math.Max(4, _dataButton.Left - _exportButton.Width - 6), 11);
            _importButton.Location = new Point(Math.Max(4, _exportButton.Left - _importButton.Width - 6), 11);
            _footerStatus.Width = Math.Max(100, _importButton.Left - 40);
        };

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(content, 0, 1);
        root.Controls.Add(footer, 0, 2);
    }

    private Panel BuildEmptyState(Panel host)
    {
        var card = new Panel
        {
            Size = new Size(540, 208),
            BackColor = Theme.Surface,
            Anchor = AnchorStyles.None,
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        var title = Theme.Label("No apps yet", 14f, Theme.Text, FontStyle.Bold);
        title.Location = new Point(28, 26);
        _emptyTitle = title;

        var text = Theme.Label(
            "Add a compiled desktop app (Electron or Tauri/WebView2).\n" +
            "Choose a one-time attachment method, then launch the app\n" +
            "normally — your scripts load every time.",
            9f, Theme.Muted);
        text.Location = new Point(28, 58);
        _emptyText = text;

        var add = Theme.Button("+  Add your first app", Color.White, Theme.Accent, 170, 36, bold: true);
        add.Location = new Point(28, 138);
        add.Click += (_, _) => AddApp();

        var hint = Theme.Label("or drop an .exe onto this window", 8.5f, Theme.Muted);
        hint.Location = new Point(212, 149);

        card.Controls.Add(title);
        card.Controls.Add(text);
        card.Controls.Add(add);
        card.Controls.Add(hint);
        host.Controls.Add(card);
        return card;
    }

    private void LoadProfiles()
    {
        _profiles = ProfileStore.LoadAll();

        foreach (var profile in _profiles)
        {
            try { Injector.Refresh(profile); }
            catch (Exception ex) { AppLog.Warn($"refresh {profile.Name}: {ex.Message}"); }
        }

        RefreshGroupFilter();
        RebuildCards();
    }

    private void RefreshGroupFilter()
    {
        if (_groupFilter is null) return;
        var groups = _profiles
            .Select(profile => profile.Group?.Trim() ?? "")
            .Where(group => group.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(group => group, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (_group != "All groups" && !groups.Contains(_group, StringComparer.CurrentCultureIgnoreCase))
            _group = "All groups";

        var menu = DarkMenu.Create();
        foreach (var group in new[] { "All groups" }.Concat(groups))
        {
            var choice = new ToolStripMenuItem(group)
            {
                ForeColor = Theme.Text,
                BackColor = Theme.SurfaceRaised,
                Checked = string.Equals(_group, group, StringComparison.CurrentCultureIgnoreCase),
            };
            var value = group;
            choice.Click += (_, _) =>
            {
                _group = value;
                foreach (ToolStripItem item in menu.Items)
                {
                    if (item is ToolStripMenuItem option)
                        option.Checked = string.Equals(option.Text, value,
                            StringComparison.CurrentCultureIgnoreCase);
                }
                _groupFilter.Text = value + "  ▾";
                RebuildCards();
            };
            menu.Items.Add(choice);
        }
        var previous = _groupFilter.ContextMenuStrip;
        _groupFilter.ContextMenuStrip = menu;
        _groupFilter.Text = _group + "  ▾";
        previous?.Dispose();
    }

    private List<Profile> VisibleProfiles()
    {
        var query = _search?.Text?.Trim() ?? "";
        var group = _group;
        return _profiles.Where(profile =>
        {
            if (group != "All groups" && !string.Equals(profile.Group ?? "", group, StringComparison.CurrentCultureIgnoreCase))
                return false;
            if (query.Length == 0) return true;
            return profile.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                   profile.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                   profile.Exe.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                   (profile.Group ?? "").Contains(query, StringComparison.CurrentCultureIgnoreCase);
        }).ToList();
    }

    private void RebuildCards()
    {
        if (IsDisposed) return;
        var visible = VisibleProfiles();
        _list.SuspendLayout();
        foreach (Control control in _list.Controls) control.Dispose();
        _list.Controls.Clear();
        _cards.Clear();

        foreach (var profile in visible)
        {
            var card = new AppCard(profile);
            WireCard(card);
            _cards[profile.Name] = card;
            _list.Controls.Add(card);
        }

        _list.ResumeLayout();
        ResizeCards();
        _empty.Visible = visible.Count == 0;
        _list.Visible = visible.Count > 0;
        if (_emptyTitle is not null)
        {
            var searching = _profiles.Count > 0;
            _emptyTitle.Text = searching ? "No matching apps" : "No apps yet";
            _emptyText.Text = searching
                ? "Try a different search or choose another group."
                : "Add a compiled desktop app (Electron or Tauri/WebView2).\n" +
                  "Choose a one-time attachment method, then launch the app\n" +
                  "normally — your scripts load every time.";
        }
        UpdateStatuses();
    }

    private void WireCard(AppCard card)
    {
        card.InstallRequested += OnInstall;
        card.ChangeMethodRequested += OnInstall;
        card.RestartRequested += OnRestart;
        card.DevToolsRequested += OnDevTools;
        card.SettingsRequested += OnSettings;
        card.RemoveRequested += OnRemove;
        card.UninstallRequested += OnUninstall;
        card.ToggleRequested += OnToggle;
        card.OpenScriptsRequested += c => OpenFolder(c.Profile.ResolvedScriptsDir);
        card.OpenLogRequested += c => OnRuntime(c, "log");
        card.RuntimeRequested += c => OnRuntime(c, "scripts");
        card.SafeModeRequested += OnSafeMode;
        card.LocateRequested += OnLocate;
    }

    private void OnLocate(AppCard card)
    {
        var profile = card.Profile;
        using var dialog = new OpenFileDialog
        {
            Title = "Locate " + profile.DisplayName,
            Filter = "Applications (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        profile.Exe = dialog.FileName;
        profile.InstallDir = Path.GetDirectoryName(dialog.FileName);
        ProfileStore.Save(profile);
        card.RefreshProfile();
        Injector.Refresh(profile);
        UpdateStatuses();
        SetNotice($"{profile.DisplayName} now points to {dialog.FileName}.");
    }

    private void OnRuntime(AppCard card, string tab)
    {
        using var dialog = new RuntimeForm(card.Profile, tab);
        dialog.ShowDialog(this);
        card.RefreshProfile();
        UpdateStatuses();
    }

    private void OnSafeMode(AppCard card)
    {
        var profile = card.Profile;
        profile.SafeMode = !profile.SafeMode;
        ProfileStore.Save(profile);
        ControlStore.Send(profile, "reload-scripts");
        card.RefreshProfile();
        SetNotice(profile.SafeMode
            ? $"{profile.DisplayName}: safe mode on; scripts are disabled."
            : $"{profile.DisplayName}: safe mode off.");
        UpdateStatuses();
    }

    private void ResizeCards()
    {
        var width = Math.Max(500, _list.ClientSize.Width - _list.Padding.Horizontal - 4);
        foreach (Control control in _list.Controls) control.Width = width;
    }

    private void UpdateStatuses()
    {
        if (IsDisposed) return;

        if (_profiles.Count == 0)
        {
            if (_noticeUntil < DateTime.UtcNow)
                _footerStatus.Text = "No apps yet — add one to get started.";
            return;
        }

        foreach (var profile in _profiles)
        {
            if (!_cards.TryGetValue(profile.Name, out var card)) continue;
            if (_busy.Contains(profile.Name)) continue;

            SessionState? state = null;
            var portAlive = false;
            try
            {
                state = StateStore.Read(profile);
                portAlive = state is { Port: > 0 } && Ports.IsAlive(state.Port);
            }
            catch
            {
                // ignore a half-written state file
            }

            var running = false;
            try { running = ProcessUtil.IsRunning(profile.Exe); }
            catch { /* ignore */ }

            card.SetRunning(running);

            if (!File.Exists(profile.Exe))
            {
                card.SetStatus("App not found · use the menu to locate it", Theme.Warning);
                _lastInjected[profile.Name] = false;
                continue;
            }

            var installed = Injector.IsInstalled(profile);
            if (installed && profile.Disabled)
            {
                card.SetStatus("Paused · next launch", Theme.Muted);
                _lastInjected[profile.Name] = false;
            }
            else if (installed && portAlive && state is not null)
            {
                var pages = CountInjectedPages(profile, state);
                if (pages > 0)
                {
                    var errors = state.ScriptErrors.Count;
                    var suffix = profile.SafeMode
                        ? " · safe mode"
                        : errors > 0 ? $" · {errors} error{(errors == 1 ? "" : "s")}" : "";
                    card.SetStatus($"Injected · {pages} page{(pages == 1 ? "" : "s")}{suffix}",
                        profile.SafeMode ? Theme.Warning : errors > 0 ? Theme.Warning : Theme.Success);
                    _lastInjected[profile.Name] = !profile.SafeMode && errors == 0;
                }
                else if (!string.IsNullOrWhiteSpace(state.Error))
                {
                    card.SetStatus(state.Error!, Theme.Warning);
                    _lastInjected[profile.Name] = false;
                }
                else
                {
                    card.SetStatus("Connected · waiting for a page", Theme.Accent);
                    _lastInjected[profile.Name] = false;
                }
            }
            else if (running)
            {
                card.SetStatus(installed ? "Starting…" : "Running without injection",
                    installed ? Theme.Accent : Theme.Warning);
                _lastInjected[profile.Name] = false;
            }
            else if (Injector.NeedsRepair(profile))
            {
                card.SetStatus("Needs repair", Theme.Warning);
                _lastInjected[profile.Name] = false;
            }
            else if (Injector.HasMethod(profile))
            {
                card.SetStatus("Ready · next launch is injected", Theme.Muted);
                _lastInjected[profile.Name] = false;
            }
            else
            {
                card.SetStatus("Not installed", Theme.Warning);
                _lastInjected[profile.Name] = false;
            }
        }

        if (_noticeUntil < DateTime.UtcNow)
        {
            var injected = _profiles.Count(p => _lastInjected.TryGetValue(p.Name, out var flag) && flag);
            var running = _profiles.Count(p =>
            {
                try { return ProcessUtil.IsRunning(p.Exe); } catch { return false; }
            });
            _footerStatus.Text = injected > 0
                ? $"{injected} app{(injected == 1 ? "" : "s")} injected · {_profiles.Count} registered"
                : $"{_profiles.Count} app{(_profiles.Count == 1 ? "" : "s")} registered · {running} running";
        }
    }

    private void OnInstall(AppCard card)
    {
        var profile = card.Profile;
        var currentMethod = profile.Method;
        var currentInstalled = Injector.IsInstalled(profile);

        using var dialog = new MethodForm(profile);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        if (string.Equals(currentMethod, dialog.SelectedMethod, StringComparison.OrdinalIgnoreCase) &&
            currentInstalled)
        {
            SetNotice($"{profile.DisplayName} is already using {Injector.MethodLabel(profile)}.");
            return;
        }

        _busy.Add(profile.Name);
        card.SetBusy("Installing…");
        UseWaitCursor = true;
        try
        {
            Injector.Install(profile, dialog.SelectedMethod);
            Injector.Refresh(profile);
            card.RefreshProfile();
            card.SetRunning(ProcessUtil.IsRunning(profile.Exe));
            SetNotice($"{profile.DisplayName}: {Injector.MethodLabel(profile)} installed.");
            AppLog.Info($"UI installed {dialog.SelectedMethod} for {profile.Name}");
        }
        catch (OperationCanceledException)
        {
            SetNotice("Administrator permission cancelled.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not install injection",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
            _busy.Remove(profile.Name);
            UpdateStatuses();
        }

        if (ProcessUtil.IsRunning(profile.Exe))
        {
            var restart = MessageBox.Show(this,
                $"{profile.DisplayName} is running.\n\nRestart it now so the new settings take effect?",
                "Restart app", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (restart == DialogResult.Yes) RestartApp(profile);
        }
    }

    private void OnUninstall(AppCard card)
    {
        var profile = card.Profile;
        if (!Injector.HasMethod(profile)) return;

        var answer = MessageBox.Show(this,
            $"Remove Grapple's injection from {profile.DisplayName}?\n\n" +
            "The app keeps working normally. Your scripts folder is not deleted.",
            "Uninstall injection", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;

        _busy.Add(profile.Name);
        card.SetBusy("Removing…");
        UseWaitCursor = true;
        try
        {
            Injector.Uninstall(profile);
            card.RefreshProfile();
            SetNotice($"Injection removed from {profile.DisplayName}.");
        }
        catch (OperationCanceledException)
        {
            SetNotice("Administrator permission cancelled.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not remove injection",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
            _busy.Remove(profile.Name);
            UpdateStatuses();
        }
    }

    private void OnToggle(AppCard card)
    {
        var profile = card.Profile;
        var enable = profile.Disabled;
        try
        {
            Injector.SetEnabled(profile, enable);
            card.RefreshProfile();
            SetNotice(enable
                ? $"{profile.DisplayName}: injection enabled for the next launch."
                : $"{profile.DisplayName}: injection paused for the next launch.");
            UpdateStatuses();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not update injection",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnRestart(AppCard card)
    {
        RestartApp(card.Profile);
    }

    private void RestartApp(Profile profile)
    {
        _busy.Add(profile.Name);
        try
        {
            if (ProcessUtil.IsRunning(profile.Exe))
            {
                ProcessUtil.KillApp(profile.Exe);
                var deadline = DateTime.UtcNow.AddSeconds(6);
                while (DateTime.UtcNow < deadline && ProcessUtil.IsRunning(profile.Exe))
                    Thread.Sleep(100);
                Thread.Sleep(200);
            }
            StateStore.Clear(profile);

            var info = new ProcessStartInfo
            {
                FileName = profile.Exe,
                WorkingDirectory = Path.GetDirectoryName(profile.Exe) ?? Paths.DataDir,
                UseShellExecute = false,
            };
            Process.Start(info);
            SetNotice($"Starting {profile.DisplayName}…");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not start " + profile.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _busy.Remove(profile.Name);
            UpdateStatuses();
        }
    }

    private void OnDevTools(AppCard card)
    {
        var profile = card.Profile;
        var state = StateStore.Read(profile);
        if (state is null || state.Port <= 0 || !Ports.IsAlive(state.Port))
        {
            MessageBox.Show(this,
                $"{profile.DisplayName} is not running with Grapple.\n\n" +
                "Start it normally, then try DevTools again.",
                "DevTools", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        DevTools.Open(profile, state.Port);
    }

    private void OnSettings(AppCard card)
    {
        var profile = card.Profile;
        using var dialog = new SettingsForm(profile);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        ControlStore.Send(profile, "reload-scripts");
        card.RefreshProfile();
        RefreshGroupFilter();
        RebuildCards();
        UpdateStatuses();
        SetNotice("Settings saved; page filters apply after a reload or restart.");
    }

    private void OnRemove(AppCard card)
    {
        var profile = card.Profile;
        var answer = MessageBox.Show(this,
            $"Remove {profile.DisplayName} from Grapple?\n\n" +
            "Yes    remove the app and delete its scripts folder\n" +
            "No     remove the app but keep the scripts folder",
            "Remove app", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button3);

        if (answer == DialogResult.Cancel) return;
        var deleteScripts = answer == DialogResult.Yes;

        _busy.Add(profile.Name);
        try
        {
            if (ProcessUtil.IsRunning(profile.Exe))
            {
                ProcessUtil.KillApp(profile.Exe);
                Thread.Sleep(400);
            }

            var backup = ProfileStore.Backup(profile);
            if (Injector.HasMethod(profile)) Injector.Uninstall(profile);
            ProfileStore.Remove(profile, deleteScripts);
            _profiles = ProfileStore.LoadAll();
            RefreshGroupFilter();
            RebuildCards();
            SetNotice(backup is null
                ? $"{profile.DisplayName} removed."
                : $"{profile.DisplayName} removed · backup: {backup}");
        }
        catch (OperationCanceledException)
        {
            SetNotice("Administrator permission cancelled; the app was not removed.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not remove " + profile.DisplayName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _busy.Remove(profile.Name);
        }
    }

    private void ExportApps()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export Grapple apps and scripts",
            Filter = "Grapple bundle (*.grapple.zip)|*.grapple.zip|Zip archive (*.zip)|*.zip",
            FileName = "grapple-backup.grapple.zip",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            ProfileStore.ExportAll(dialog.FileName);
            SetNotice("Exported apps and scripts.");
            AppLog.Info("exported apps and scripts");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Export failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ImportApps()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Import Grapple apps and scripts",
            Filter = "Grapple bundle (*.grapple.zip;*.zip)|*.grapple.zip;*.zip|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var result = ProfileStore.ImportAll(dialog.FileName);
            _profiles = ProfileStore.LoadAll();
            RefreshGroupFilter();
            RebuildCards();
            SetNotice($"Imported {result.Profiles} app(s) and {result.Scripts} script file(s).");
            AppLog.Info($"imported {result.Profiles} app(s)");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Import failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void AddApp(string? path = null)
    {
        if (path is null)
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Add an app",
                Filter = "Applications (*.exe)|*.exe",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }

        DetectedApp detected;
        try
        {
            detected = Detector.Detect(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not add app", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!LooksSupported(detected))
        {
            var result = MessageBox.Show(this,
                $"\"{detected.DisplayName}\" doesn't look like an Electron, WebView2, CEF, or Qt WebEngine app.\n\n" +
                "Grapple may not be able to inject into it. Add it anyway?",
                "Add app", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (result != DialogResult.Yes) return;
        }

        try
        {
            var profile = ProfileStore.Create(detected, force: true, out var created);
            ProfileStore.SeedScripts(profile);

            _profiles = ProfileStore.LoadAll();
            RefreshGroupFilter();
            RebuildCards();

            SetNotice(created
                ? $"{profile.DisplayName} added. Choose how to attach it."
                : $"{profile.DisplayName} updated.");
            AppLog.Info(created ? $"added {profile.DisplayName} ({profile.Name})" : $"updated {profile.DisplayName} ({profile.Name})");

            if (_cards.TryGetValue(profile.Name, out var card) && !Injector.HasMethod(profile))
                OnInstall(card);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not add app", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static int CountInjectedPages(Profile profile, SessionState state)
    {
        var count = 0;
        foreach (var page in state.Pages)
        {
            if (!page.Injected) continue;
            if (IsPageExcluded(profile, page.Url)) continue;
            count++;
        }
        return count;
    }

    private static bool IsPageExcluded(Profile profile, string url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (profile.Match.Count > 0 && !profile.Match.Any(pattern => Glob(url, pattern))) return true;
        return profile.Exclude.Any(pattern => Glob(url, pattern));
    }

    private static bool Glob(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(text, regex,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool LooksSupported(DetectedApp detected) =>
        detected.Verified || !AppTypes.IsWebView2(detected.Type);

    private void SetNotice(string text, int seconds = 6)
    {
        _footerStatus.Text = text;
        _noticeUntil = DateTime.UtcNow.AddSeconds(seconds);
        _noticeTimer ??= new System.Windows.Forms.Timer { Interval = 1000 };
        _noticeTimer.Stop();
        _noticeTimer.Tick -= OnNoticeTick;
        _noticeTimer.Tick += OnNoticeTick;
        _noticeTimer.Start();
    }

    private void OnNoticeTick(object? sender, EventArgs e)
    {
        if (DateTime.UtcNow < _noticeUntil) return;
        _noticeTimer?.Stop();
        UpdateStatuses();
    }

    private void ShowWindow()
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action(ShowWindow));
            return;
        }

        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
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

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _timer.Stop();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer?.Dispose();
            _noticeTimer?.Dispose();
            _appIcon?.Dispose();
        }
        base.Dispose(disposing);
    }
}
