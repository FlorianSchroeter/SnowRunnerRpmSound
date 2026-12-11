using System.Drawing.Drawing2D;

namespace SnowRunnerRpmSound;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Dev check: write a muted copy of a pak without touching the game ("--write-muted <src> <dst>").
        // Optional 4th argument: groups as a number (1 engine, 2 start/stop, 4 rev, 8 acc).
        if (args is ["--write-muted", var src, var dst, ..]) { MutePatcher.WritePatched(src, dst, args.Length > 3 ? (GameMute)int.Parse(args[3]) : GameMute.Engine | GameMute.Rev | GameMute.Acc); return; }
        // Dev check: write a truck's loops as the app plays them, repairs applied ("--write-repaired <truck> <original initial.pak> <out dir>").
        if (args is ["--write-repaired", var truck, var orig, var outDir])
        {
            var set = Paks.LoadSounds(Steam.FindPaksDir()!, truck, orig);
            Directory.CreateDirectory(outDir);
            foreach (var (k, r) in new Store().Repairs(truck))
                if (set.Loops.TryGetValue(k, out var clip))
                {
                    bool match = set.LoopCrc.GetValueOrDefault(k) == r.Crc;
                    var c = match ? LoopRepairs.Apply(clip, r) : clip;
                    using var w = new BinaryWriter(File.Create(Path.Combine(outDir, $"{truck}_{k}_app.wav")));
                    w.Write("RIFF"u8); w.Write(36 + c.Frames * 4); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)2);
                    w.Write(c.Rate); w.Write(c.Rate * 4); w.Write((short)4); w.Write((short)16); w.Write("data"u8); w.Write(c.Frames * 4);
                    foreach (var v in c.Data) w.Write((short)Math.Clamp(v * 32768, -32768, 32767));
                    Console.WriteLine($"{k}: crc {(match ? "ok" : "MISMATCH")}, {clip.Seconds:F2} s -> {c.Seconds:F2} s");
                }
            return;
        }
        // Dev check: render the window offscreen to a PNG ("--shot <basic|expert|bench> <out.png>"), for layout work without the game.
        if (args is ["--shot", var shotMode, var png])
        {
            ApplicationConfiguration.Initialize();
            var st = new Store();
            st.Settings.ShowExpert = shotMode == "expert";
            var pt = new MutePatcher(st.Dir);
            var eng = new EngineController(st, Path.Combine(AppContext.BaseDirectory, "pointers"), () => null);
            var f = new MainForm(eng, st, pt, new UpdateChecker(st), shotMode == "bench") { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, 0) };
            f.Shown += async (_, _) =>
            {
                await Task.Delay(1500);   // truck list loads in the background
                using var bmp = new Bitmap(f.Width, f.Height);
                f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
                bmp.Save(png);
                void Dump(Control c, int depth)
                {
                    if (depth > 0 && c.Visible) Console.WriteLine($"{new string(' ', depth * 2)}{c.GetType().Name} '{(c.Text.Length > 20 ? c.Text[..20] : c.Text)}' {c.Bounds} pref {c.GetPreferredSize(Size.Empty)}");
                    if (depth < 7 && c is not ListBox and not NumericUpDown) foreach (Control k in c.Controls) Dump(k, depth + 1);
                }
                if (Environment.GetEnvironmentVariable("SHOT_DUMP") == "1") Dump(f, 0);
                Environment.Exit(0);
            };
            Application.Run(f);
            return;
        }
        // Installer mode, started by "Update now" from the unpacked release in a temp folder ("--apply-update <app folder> <old pid>").
        if (args is ["--apply-update", var target, var pid]) { ApplicationConfiguration.Initialize(); UpdateInstaller.Apply(target, int.Parse(pid)); return; }
        using var single = new Mutex(true, "SnowRunnerRpmSound.single", out bool first);
        bool tray = args.Contains("--tray");   // started with Windows: no window, no "already running" message
        if (!first) { if (!tray) MessageBox.Show("SnowRunner RPM Sound is already running (see the tray).", "SnowRunner RPM Sound"); return; }
        ApplicationConfiguration.Initialize();
        var store = new Store();
        if (!Disclaimer.EnsureAccepted(store)) return;   // before anything touches the game
        Autostart.Refresh();
        Application.Run(new TrayContext(store, showWindow: !tray));
    }
}

/// <summary>Tray icon and lifetime: engine, settings window, and the game file status.</summary>
sealed class TrayContext : ApplicationContext
{
    readonly Store store;
    readonly MutePatcher patcher;
    readonly EngineController engine;
    readonly NotifyIcon tray;
    readonly Icon icon = MakeIcon(false), updateIcon = MakeIcon(true);
    readonly UpdateChecker updates;
    readonly System.Windows.Forms.Timer muteTimer = new() { Interval = 2_000 };
    MainForm form;

    public TrayContext(Store store, bool showWindow)
    {
        this.store = store;
        patcher = new MutePatcher(store.Dir);
        engine = new EngineController(store, Path.Combine(AppContext.BaseDirectory, "pointers"), () =>
            (engine?.PaksDir ?? Steam.FindPaksDir()) is { } d ? patcher.OriginalPak(Path.Combine(d, "initial.pak")) : null);
        updates = new UpdateChecker(store);
        form = CreateForm();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Settings", null, (_, _) => ShowForm());
        var soundItem = new ToolStripMenuItem("Sound on");
        soundItem.Click += (_, _) => form.ToggleSound();
        menu.Items.Add(soundItem);
        menu.Opening += (_, _) => soundItem.Checked = store.Settings.SoundOn;   // checkmark shows the current state
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Updates…", null, (_, _) => { ShowForm(); form.ShowUpdates(); });
        menu.Items.Add("Disclaimer", null, (_, _) => Disclaimer.Show(form.Visible ? form : null));
        menu.Items.Add("About", null, (_, _) => About.Show(form.Visible ? form : null));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Exit());
        tray = new NotifyIcon { Icon = icon, Text = "SnowRunner RPM Sound", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (_, _) => ShowForm();
        tray.BalloonTipClicked += (_, _) => { if (updateToastShown) { ShowForm(); form.ShowUpdates(); } };
        updates.Changed += () =>
        {
            tray.Icon = updates.Latest is null ? icon : updateIcon;   // dot = update available
            tray.Text = updates.Latest is { } u ? $"SnowRunner RPM Sound · update {u.Version} available" : "SnowRunner RPM Sound";
        };

        // Keeps the "Apply changes" / "Restore" buttons and the status current (game closed, game update, box changes); never writes by itself.
        muteTimer.Tick += (_, _) => { form.UpdateGameFileState(); NotifyUpdateForGame(); NotifyUnsupported(); };
        muteTimer.Start();
        if (showWindow) ShowForm();
        form.UpdateGameFileState();
    }

    // The color mode has to be set before a window is created, so toggling dark mode builds a new window in the old one's place.
    MainForm CreateForm(bool inBench = false)
    {
#pragma warning disable WFO5001   // WinForms color mode is still marked experimental in .NET 10
        Application.SetColorMode(store.Settings.DarkMode switch { true => SystemColorMode.Dark, false => SystemColorMode.Classic, null => SystemColorMode.System });
#pragma warning restore WFO5001
        var f = new MainForm(engine, store, patcher, updates, inBench) { Icon = icon };   // same dial in the title bar and taskbar
        f.ThemeToggled += () => f.BeginInvoke(RebuildForm);
        f.ExitRequested += Exit;
        return f;
    }

    // One tray notification per game session when the game version is most likely unsupported (the window may be hidden).
    bool notified;
    void NotifyUnsupported()
    {
        if (engine.GameSupport == EngineController.Support.Unknown) notified = false;   // game closed: notify again next session
        if (notified || engine.GameSupport != EngineController.Support.Unsupported) return;
        notified = true;
        tray.ShowBalloonTip(10_000, "SnowRunner RPM Sound",
            $"SnowRunner was probably updated ({engine.GameVersionText}). This app version doesn't support it yet, so there's no engine sound from the app. " +
            "Open the settings for details.", ToolTipIcon.Warning);
    }

    // One toast per game session when the running SnowRunner is untested by this version but tested by the newer release: the update that matters.
    bool updateToastShown;
    void NotifyUpdateForGame()
    {
        if (engine.GameSupport == EngineController.Support.Unknown) updateToastShown = false;   // game closed: again next session
        if (updateToastShown || engine.GameSupport is EngineController.Support.Unknown or EngineController.Support.Tested) return;
        if (updates.Latest is not { } u || !updates.LatestSupports(engine.GameExeHash)) return;
        updateToastShown = notified = true;   // replaces the "unsupported" notice
        tray.ShowBalloonTip(10_000, "SnowRunner RPM Sound",
            $"SnowRunner was updated, and app version {u.Version} supports it. Click here or open Updates… in the tray menu to install it.", ToolTipIcon.Info);
    }

    void RebuildForm()
    {
        var old = form;
        form = CreateForm(old.InBench);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = old.Location;
        ShowForm();
        form.UpdateGameFileState();
        old.Dispose();
    }

    void ShowForm()
    {
        form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
    }

    void Exit()
    {
        muteTimer.Stop();
        updates.Dispose();
        tray.Visible = false;
        // Releasing the audio device can hang (process left behind without tray icon), so cleanup gets 1 s, then the process ends.
        Task.Run(engine.Dispose).Wait(1000);
        Environment.Exit(0);
    }

    // Simple tacho-style icon: dial with a needle.
    static Icon MakeIcon(bool updateDot)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var dial = new Pen(Color.FromArgb(194, 88, 29), 3);
            g.DrawArc(dial, 3, 3, 26, 26, 150, 240);
            using var needle = new Pen(Color.White, 3) { EndCap = LineCap.Round };
            g.DrawLine(needle, 16, 16, 25, 8);
            g.FillEllipse(Brushes.White, 13, 13, 6, 6);
            if (updateDot)
            {
                using var dot = new SolidBrush(Color.FromArgb(46, 204, 64));
                g.FillEllipse(Brushes.Black, 19, 19, 13, 13);   // outline, visible on light and dark taskbars
                g.FillEllipse(dot, 21, 21, 9, 9);
            }
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
