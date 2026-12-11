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
    readonly Label state = new() { AutoSize = true, MaximumSize = new Size(560, 0), Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
    readonly Label detail = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText };
    readonly TextBox notes = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Size = new Size(560, 220) };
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
        Padding = new Padding(12);
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.AddRange([update, page, check, progress]);
        stack.Controls.AddRange([state, detail, notes, buttons]);
        Controls.Add(stack);
        update.Click += (_, _) => Install();
        page.Click += (_, _) => Process.Start(new ProcessStartInfo(checker.Latest?.PageUrl ?? UpdateChecker.ReleasesPage) { UseShellExecute = true });
        check.Click += async (_, _) => { check.Enabled = false; progress.Text = "Checking…"; await checker.CheckAsync(); progress.Text = ""; check.Enabled = true; };
        checker.Changed += Refresh;
        Refresh();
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
        }
        else
        {
            state.Text = checker.LastError is not null ? "Couldn't check for updates." : checker.LastCheck is null ? "Checking for updates…" : "You're up to date.";
            detail.Text = checker.LastError is { } err ? $"{installed} · {last}\n{err}" : $"{installed} · {last}";
            notes.Text = "";
        }
        notes.Visible = u is not null;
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
