using Grapple.Model;
using Grapple.Services;

namespace Grapple.UI;

/// <summary>Explains the two attachment methods in plain language and lets the user choose.</summary>
public sealed class MethodForm : Form
{
    private readonly Profile _profile;
    private readonly RadioButton _hook;
    private readonly RadioButton _shim;
    private readonly Panel _hookPanel;
    private readonly Panel _shimPanel;
    private readonly string? _shimReason;

    public string SelectedMethod { get; private set; } = HookInstaller.MethodName;
    public bool OverwriteForeignDebugger { get; private set; }

    public MethodForm(Profile profile)
    {
        _profile = profile;
        var plan = ShimInstaller.FindPlan(profile, out var reason);
        _shimReason = plan is null ? reason : $"Uses {plan.DllName} in {Short(plan.Folder)}";

        var isElectron = profile.IsElectron;
        var recommendShim = false;
        var recommendHook = true;

        Text = "How should Grapple attach?";
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Ui();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(680, 566);

        var title = Theme.Label($"Install injection for {profile.DisplayName}", 14f, Theme.Text, FontStyle.Bold);
        title.Location = new Point(24, 18);
        Controls.Add(title);

        var subtitle = Theme.Label(
            "Choose once. After this, the app is injected every time it starts normally.",
            9f, Theme.Muted);
        subtitle.Location = new Point(24, 48);
        Controls.Add(subtitle);

        _hookPanel = MakePanel(86);
        _shimPanel = MakePanel(254);

        _hook = MakeRadio(_hookPanel, "Windows launch hook" + (recommendHook ? "  (recommended)" : ""));
        _shim = MakeRadio(_shimPanel, "DLL shim" +
            (recommendShim ? "  (recommended)" : plan is null ? "  (unavailable)" : "  (no administrator permission)"));

        AddDescription(_hookPanel,
            "Works for every way the app starts: desktop, Start menu, taskbar and\n" +
            "automatic updates. Windows asks for administrator permission once.\n" +
            (isElectron
                ? "A tiny same-folder hardlink keeps Electron helpers out of the hook."
                : "Nothing is added to the app's own folder."));
        AddDescription(_shimPanel,
            plan is null
                ? reason
                : "No administrator permission needed. Adds one small compatibility\n" +
                  "file to the app folder. A large app update can remove it; open\n" +
                  "Grapple once afterwards and it repairs itself.");

        var hookDetail = Theme.Label(
            isElectron
                ? "Also works with Electron apps that start helper processes."
                : "Best choice for WebView2 / Tauri apps.",
            8f, Theme.Muted);
        hookDetail.Location = new Point(36, 118);
        hookDetail.AutoSize = false;
        hookDetail.Width = 580;
        hookDetail.Height = 16;
        hookDetail.AutoEllipsis = true;
        _hookPanel.Controls.Add(hookDetail);

        var shimDetail = Theme.Label(
            plan is null ? "Unavailable for this app" : plan.DllName,
            8.5f, plan is null ? Theme.Warning : Theme.Muted);
        shimDetail.Location = new Point(36, 118);
        _shimPanel.Controls.Add(shimDetail);

        if (plan is not null)
        {
            var detail = Theme.Label(
                _shimReason ?? "",
                8f, Theme.Muted);
            detail.Location = new Point(36, 136);
            detail.AutoSize = false;
            detail.Width = 580;
            detail.Height = 16;
            detail.AutoEllipsis = true;
            _shimPanel.Controls.Add(detail);
        }

        _shim.Enabled = plan is not null;
        var current = profile.Method;
        if (string.Equals(current, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase) && plan is not null)
        {
            _shim.Checked = true;
        }
        else if (string.Equals(current, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            _hook.Checked = true;
        }
        else
        {
            _shim.Checked = recommendShim;
            _hook.Checked = recommendHook;
        }
        SelectedMethod = _shim.Checked ? ShimInstaller.MethodName : HookInstaller.MethodName;

        var note = Theme.Label(
            "You can switch methods later from the app's menu. Your scripts are never touched.",
            8.5f, Theme.Muted);
        note.Location = new Point(24, 424);
        Controls.Add(note);

        if (HookInstaller.HasForeignDebugger(profile))
        {
            var warning = Theme.Label(
                "This app already has another debugger set. Installing replaces it and restores it on removal.",
                8.5f, Theme.Warning);
            warning.Location = new Point(24, 450);
            Controls.Add(warning);
        }

        var install = Theme.Button("Install", Color.White, Theme.Accent, 100, 34, bold: true);
        install.Location = new Point(446, 506);
        install.Click += (_, _) => Confirm();
        Controls.Add(install);

        var cancel = Theme.Button("Cancel", Theme.Text, Theme.SurfaceRaised, 100, 34);
        cancel.Location = new Point(556, 506);
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(cancel);

        _hook.CheckedChanged += (_, _) => StylePanels();
        _shim.CheckedChanged += (_, _) => StylePanels();
        StylePanels();

        AcceptButton = install;
        CancelButton = cancel;
    }

    private Panel MakePanel(int y)
    {
        var panel = new Panel
        {
            Location = new Point(24, y),
            Size = new Size(632, 158),
            BackColor = Theme.Surface,
            Cursor = Cursors.Hand,
        };
        panel.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
        panel.Click += (_, _) =>
        {
            if (panel == _hookPanel) _hook.Checked = true;
            else if (panel == _shimPanel && _shim.Enabled) _shim.Checked = true;
        };
        Controls.Add(panel);
        return panel;
    }

    private RadioButton MakeRadio(Panel panel, string text)
    {
        var radio = new RadioButton
        {
            Text = text,
            AutoSize = true,
            Location = new Point(16, 12),
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Font = Theme.Ui(10f, FontStyle.Bold),
            Cursor = Cursors.Hand,
        };
        panel.Controls.Add(radio);
        return radio;
    }

    private static void AddDescription(Panel panel, string text)
    {
        var label = new Label
        {
            Text = text,
            Location = new Point(36, 44),
            Size = new Size(576, 70),
            ForeColor = Theme.Muted,
            BackColor = Color.Transparent,
            Font = Theme.Ui(9f),
        };
        panel.Controls.Add(label);
    }

    private void StylePanels()
    {
        _hookPanel.BackColor = _hook.Checked ? Theme.SurfaceRaised : Theme.Surface;
        _shimPanel.BackColor = _shim.Checked ? Theme.SurfaceRaised : Theme.Surface;
    }

    private void Confirm()
    {
        if (_shim.Enabled && _shim.Checked)
        {
            SelectedMethod = ShimInstaller.MethodName;
        }
        else
        {
            SelectedMethod = HookInstaller.MethodName;
            if (HookInstaller.HasForeignDebugger(_profile))
            {
                var answer = MessageBox.Show(this,
                    "This app already has another debugger configured.\n\n" +
                    "Install the Grapple launch hook anyway? The old value is restored when you remove it.",
                    "Replace debugger?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer != DialogResult.Yes) return;
                OverwriteForeignDebugger = true;
            }
        }

        DialogResult = DialogResult.OK;
        Close();
    }

    private static string Short(string path) =>
        path.Length <= 62 ? path : "…" + path[^59..];

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.DarkTitleBar(this);
    }
}
