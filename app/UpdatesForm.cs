using System.Diagnostics;

namespace SnowRunnerRpmSound;

/// <summary>Help → Updates…: installed and latest version, release notes, and "Update now". Opened by the user only.</summary>
sealed class UpdatesForm : Form
{
    static UpdatesForm? open;

    /// <summary>Opens the window, or brings the open one to the front.</summary>
    public static void ShowFor(IWin32Window? owner, UpdateChecker checker, Action exitApp)
    {
        if (open is null || open.IsDisposed) open = new UpdatesForm(checker, exitApp);   // disposed with its owner when the main window is rebuilt (dark mode)
        if (!open.Visible) open.Show(owner);
        open.Activate();
    }

    readonly UpdateChecker checker;
    readonly Action exitApp;
    const int W = 560;
    readonly Label state = new() { AutoSize = true, MaximumSize = new Size(W, 0), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 6) };
    readonly Label detail = new() { AutoSize = true, MaximumSize = new Size(W, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 12) };
    readonly TextBox notes = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.None, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
    readonly Panel notesBox = new() { Width = W, Padding = new Padding(10, 8, 4, 8), BorderStyle = BorderStyle.FixedSingle, BackColor = SystemColors.Window, Margin = new Padding(0) };   // gives the notes some room to breathe
    readonly Button update = new() { Text = "Update now", AutoSize = true };
    readonly Button page = new() { Text = "Release page", AutoSize = true };
    readonly Button check = new() { Text = "Check now", AutoSize = true };
    readonly Label progress = new() { AutoSize = true, Margin = new Padding(8, 8, 3, 3) };
    bool busy;

    UpdatesForm(UpdateChecker checker, Action exitApp)
    {
        this.checker = checker;
        this.exitApp = exitApp;
        Text = "Updates";
        Font = new Font("Segoe UI", 9.5f);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(16) };   // a Form's own Padding doesn't apply to undocked controls
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 14, 0, 0) };
        buttons.Controls.AddRange([update, page, check, progress]);
        notesBox.Controls.Add(notes);
        stack.Controls.AddRange([state, detail, notesBox, buttons]);
        Controls.Add(stack);
        update.Click += (_, _) => Install();
        page.Click += (_, _) => Process.Start(new ProcessStartInfo(checker.Latest?.PageUrl ?? UpdateChecker.ReleasesPage) { UseShellExecute = true });
        check.Click += async (_, _) => { check.Enabled = false; progress.Text = "Checking…"; await checker.CheckAsync(); progress.Text = ""; check.Enabled = true; };
        checker.Changed += Refresh;
        Refresh();
        Shown += (_, _) => { ActiveControl = update.Visible ? update : check; notes.SelectionLength = 0; };   // no preselected notes text
    }

    new void Refresh()
    {
        var u = checker.Latest;
        string installed = $"Installed: {UpdateChecker.Current}";
        string last = checker.LastCheck is { } t ? $"Last checked: {t:g}" : "Not checked yet.";
        if (u is not null)
        {
            state.Text = $"Version {u.Version} is available.";
            detail.Text = $"{installed} · {last}\nUpdating keeps your settings and truck profiles. The app restarts afterwards.";
            notes.Text = string.IsNullOrWhiteSpace(u.Notes) ? "(no release notes)" : u.Notes.ReplaceLineEndings("\r\n");
            int lines = notes.Text.Split("\r\n").Sum(l => Math.Max(1, (int)Math.Ceiling(TextRenderer.MeasureText(l, notes.Font).Width / (W - 40.0))));
            int textH = lines * notes.Font.Height;   // the text box's own line height; MeasureText with WordBreak came out too short
            notesBox.Height = Math.Clamp(textH + notesBox.Padding.Vertical + 4, 50, 240);   // short notes, short box
            notes.ScrollBars = textH + notesBox.Padding.Vertical + 4 > 240 ? ScrollBars.Vertical : ScrollBars.None;
        }
        else
        {
            state.Text = checker.LastError is not null ? "Couldn't check for updates." : checker.LastCheck is null ? "Checking for updates…" : "You're up to date.";
            detail.Text = checker.LastError is { } err ? $"{installed} · {last}\n{err}" : $"{installed} · {last}";
            notes.Text = "";
        }
        notesBox.Visible = u is not null;
        var blocker = u is null ? null : UpdateInstaller.Blocker(u);
        update.Visible = u is not null;
        update.Enabled = u is not null && blocker is null && !busy;
        if (blocker is not null && !busy) progress.Text = blocker;
    }

    async void Install()
    {
        if (checker.Latest is not { } u || busy) return;
        busy = true;
        update.Enabled = check.Enabled = false;
        try
        {
            var files = await UpdateInstaller.Prepare(u, new Progress<string>(t => progress.Text = t));
            progress.Text = "Installing; the app restarts…";
            UpdateInstaller.Launch(files);
            exitApp();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException
                                     or System.ComponentModel.Win32Exception)   // Win32Exception: admin prompt declined
        {
            progress.Text = "Not updated: " + e.Message;
            busy = false;
            check.Enabled = true;
            Refresh();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) checker.Changed -= Refresh;
        if (open == this) open = null;
        base.Dispose(disposing);
    }
}
