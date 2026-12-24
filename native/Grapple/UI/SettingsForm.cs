using Grapple.Core;
using Grapple.Model;
using Grapple.Services;

namespace Grapple.UI;

public sealed class SettingsForm : Form
{
    private readonly Profile _profile;
    private readonly TextBox _scripts;
    private readonly TextBox _group;
    private readonly TextBox _match;
    private readonly TextBox _skip;
    private readonly CheckBox _f12;
    private readonly CheckBox _console;
    private readonly CheckBox _autoReload;
    private readonly CheckBox _reloadOnAttach;

    public SettingsForm(Profile profile)
    {
        _profile = profile;
        Text = $"{profile.DisplayName} settings";
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(612, 584);

        var title = Theme.Label(profile.DisplayName, 14f, Theme.Text, FontStyle.Bold);
        title.Location = new Point(24, 16);
        Controls.Add(title);

        var subtitle = Theme.Label(
            $"{TypeName(profile)}  ·  {Paths.Shorten(profile.Exe, 72)}",
            8.5f, Theme.Muted);
        subtitle.Location = new Point(24, 44);
        subtitle.AutoSize = false;
        subtitle.AutoEllipsis = true;
        subtitle.Width = 564;
        subtitle.Height = 16;
        Controls.Add(subtitle);

        var scriptsLabel = Theme.Label("Scripts folder", 9f, Theme.Muted);
        scriptsLabel.Location = new Point(24, 78);
        Controls.Add(scriptsLabel);

        _scripts = Input();
        _scripts.Location = new Point(24, 98);
        _scripts.Width = 406;
        _scripts.Text = profile.ResolvedScriptsDir;
        Controls.Add(_scripts);

        var browse = Theme.Button("Browse", Theme.Text, Theme.SurfaceRaised, 76, 28);
        browse.Location = new Point(436, 97);
        browse.Click += (_, _) => BrowseScripts();
        Controls.Add(browse);

        var open = Theme.Button("Open", Theme.Text, Theme.SurfaceRaised, 70, 28);
        open.Location = new Point(518, 97);
        open.Click += (_, _) => OpenFolder(_scripts.Text);
        Controls.Add(open);

        var useDefault = Theme.Button("Use default (AppData)", Theme.Muted, Theme.Background, 150, 22);
        useDefault.Font = Theme.Ui(8.5f);
        useDefault.Location = new Point(438, 128);
        useDefault.Click += (_, _) => UseDefaultScripts();
        Controls.Add(useDefault);

        var groupLabel = Theme.Label("Group", 9f, Theme.Muted);
        groupLabel.Location = new Point(24, 138);
        Controls.Add(groupLabel);

        _group = Input();
        _group.Location = new Point(76, 134);
        _group.Width = 248;
        _group.Text = profile.Group ?? "";
        Controls.Add(_group);

        var matchLabel = Theme.Label("Run on these pages", 9f, Theme.Muted);
        matchLabel.Location = new Point(24, 176);
        Controls.Add(matchLabel);

        var matchHint = Theme.Label("One pattern per line.  * matches anything.", 8f, Theme.Muted);
        matchHint.Location = new Point(156, 178);
        Controls.Add(matchHint);

        _match = Input(multiline: true);
        _match.Location = new Point(24, 198);
        _match.Size = new Size(564, 58);
        _match.Text = string.Join(Environment.NewLine, profile.Match);
        Controls.Add(_match);

        var skipLabel = Theme.Label("Skip these pages", 9f, Theme.Muted);
        skipLabel.Location = new Point(24, 266);
        Controls.Add(skipLabel);

        _skip = Input(multiline: true);
        _skip.Location = new Point(24, 286);
        _skip.Size = new Size(564, 44);
        _skip.Text = string.Join(Environment.NewLine, profile.Exclude);
        Controls.Add(_skip);

        _f12 = Check("F12 opens DevTools", profile.F12, 24, 348);
        _console = Check("Log page console messages to the log file", profile.Console, 24, 376);
        _autoReload = Check("Reload the page when a script file changes", profile.AutoReload, 24, 404);
        _reloadOnAttach = Check("Reload the page once after attaching (guarantees document-start)", profile.ReloadOnAttach, 24, 432);

        var method = Theme.Label(
            "Attachment:  " + Injector.MethodLabel(profile) + (profile.Disabled ? "  ·  paused" : ""),
            9f, profile.Disabled ? Theme.Muted : Injector.IsInstalled(profile) ? Theme.Success : Theme.Warning);
        method.Location = new Point(24, 466);
        Controls.Add(method);

        var note = Theme.Label("Filters apply the next time you launch the app.", 8f, Theme.Muted);
        note.Location = new Point(24, 500);
        Controls.Add(note);

        var save = Theme.Button("Save", Color.White, Theme.Accent, 92, 32, bold: true);
        save.Location = new Point(396, 528);
        save.Click += (_, _) => SaveSettings();
        Controls.Add(save);

        var cancel = Theme.Button("Cancel", Theme.Text, Theme.SurfaceRaised, 92, 32);
        cancel.Location = new Point(496, 528);
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(cancel);

        var config = Theme.Button("Open config file", Theme.Muted, Theme.Background, 130, 24);
        config.Location = new Point(24, 532);
        config.Font = Theme.Ui(8.5f);
        config.Click += (_, _) => OpenFile(Paths.ConfigPath(profile.Name));
        Controls.Add(config);

        AcceptButton = save;
    }

    private static string TypeName(Profile profile) =>
        AppTypes.Label(profile.Type);

    private TextBox Input(bool multiline = false) => new()
    {
        BackColor = Theme.Surface,
        ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle,
        Font = Theme.Ui(9f),
        Multiline = multiline,
        AcceptsReturn = multiline,
        ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
        WordWrap = false,
        Height = multiline ? 56 : 26,
    };

    private CheckBox Check(string text, bool value, int x, int y)
    {
        var box = new CheckBox
        {
            Text = text,
            Checked = value,
            Location = new Point(x, y),
            AutoSize = true,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Font = Theme.Ui(9f),
        };
        Controls.Add(box);
        return box;
    }

    private void UseDefaultScripts()
    {
        var dir = Paths.DefaultScriptsDir(_profile.Name);
        try { Directory.CreateDirectory(dir); } catch { /* ignore */ }
        _scripts.Text = dir;
    }

    private void BrowseScripts()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a folder for this app's JavaScript files",
            SelectedPath = Directory.Exists(_scripts.Text) ? _scripts.Text : Paths.DataDir,
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) _scripts.Text = dialog.SelectedPath;
    }

    private void SaveSettings()
    {
        var scripts = _scripts.Text.Trim();
        if (scripts.Length == 0) scripts = Paths.DefaultScriptsDir(_profile.Name);

        try
        {
            Directory.CreateDirectory(scripts);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "That scripts folder cannot be used:\n" + ex.Message, "Grapple",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _profile.ScriptsDir = scripts;
        _profile.Group = _group.Text.Trim();
        _profile.Match = Split(_match.Text);
        _profile.Exclude = Split(_skip.Text);
        _profile.F12 = _f12.Checked;
        _profile.Console = _console.Checked;
        _profile.AutoReload = _autoReload.Checked;
        _profile.ReloadOnAttach = _reloadOnAttach.Checked;

        ProfileStore.SeedScripts(_profile);
        ProfileStore.Save(_profile);

        DialogResult = DialogResult.OK;
        Close();
    }

    private static List<string> Split(string text) =>
        text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{path}\"");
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
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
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
        _scripts.SelectionStart = _scripts.TextLength;
        _scripts.SelectionLength = 0;
    }
}
