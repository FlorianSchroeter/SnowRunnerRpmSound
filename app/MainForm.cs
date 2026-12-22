namespace SnowRunnerRpmSound;

/// <summary>Settings window with three modes: basic (sound, volume, which game sounds to replace), expert (plus live details and tuning) and test bench.</summary>
sealed class MainForm : Form
{
    const int W = 680;   // starting width before the columns are fitted to their content (FitColumns)
    readonly EngineController engine;
    readonly Store store;
    readonly MutePatcher patcher;
    readonly UpdateChecker updates;
    readonly ToolStripButton updateButton = new("Update available") { Alignment = ToolStripItemAlignment.Right, Visible = false,
        ForeColor = Color.FromArgb(214, 96, 0), Font = new Font("Segoe UI", 9f, FontStyle.Bold), ToolTipText = "A newer version is available. Click for details; nothing is installed until you choose to." };
    readonly FlowLayoutPanel root, left, right;
    readonly GroupBox live;
    readonly Label shortStatus = new() { AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Padding = new Padding(0, 0, 0, 6), MaximumSize = new Size(W, 0) };
    readonly Label details = new() { AutoSize = false, Dock = DockStyle.Fill };
    readonly Label versionWarning = new() { AutoSize = true, MaximumSize = new Size(W, 0), Visible = false, ForeColor = Color.FromArgb(214, 96, 0),
                                            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(3, 4, 3, 8) };
    readonly Label muteStatus = new() { AutoSize = true, MaximumSize = new Size(W - 30, 0), Padding = new Padding(0, 4, 0, 0) };
    readonly GroupBox profileBox = Group("Truck profile");
    readonly ComboBox highMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };   // off, by RPM, by speed
    readonly CheckBox afterCranking = new() { Text = "Engine after cranking", AutoSize = true };
    NumericUpDown? delayBox;   // grayed out while "Engine after cranking" is off
    NumericUpDown heavyBase = null!;
    readonly List<NumericUpDown> highBoxes = [];   // grayed out while "high" is off
    NumericUpDown highFrom = null!, highTo = null!;   // RPM or km/h, by the high loop mode
    readonly Label calStatus = new() { AutoSize = true, MaximumSize = new Size(W - 30, 0) };
    readonly List<(NumericUpDown box, Func<Profile, double> get, Action<Profile, double> set)> profileFields = [];
    readonly CheckBox soundOn, replaceEngine, replaceStartStop, muteRev, muteAcc;
    readonly Button applyBtn = new() { Text = "Apply changes", AutoSize = true, Margin = new Padding(3, 6, 3, 3), Enabled = false };
    readonly Button restoreBtn = new() { Text = "Restore original game sounds", AutoSize = true, Margin = new Padding(3, 6, 3, 3), Enabled = false };
    readonly Button defaultsBtn = new() { Text = "Restore defaults", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly Button outsideDefaults = new() { Text = "Restore defaults", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly Button othersDefaults = new() { Text = "Restore defaults", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly GroupBox effectsBox = Group("3D effects");
    readonly Label unloadedLabel = new() { AutoSize = true, Text = "Without load", Anchor = AnchorStyles.Left };
    readonly FlowLayoutPanel unloadedBox = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
    readonly Button resetProfileBtn = new() { Text = "Reset truck profile", AutoSize = true };
    readonly ToolTip tips = Tips.New();
    readonly List<Action> refresh = [];          // puts app settings back into the controls (after a reset)
    readonly List<Label> settingLabels = [];     // labels of the 3D effects and other trucks settings, sized to the longest text
    readonly List<Control> leftRigid = [], rightRigid = [];   // elements that don't wrap and set each column's width
    readonly System.Windows.Forms.Timer timer = new() { Interval = 250 };
    readonly Action onTruckChanged;
    readonly MenuStrip menu = new() { ShowItemToolTips = true, Padding = new Padding(6, 2, 10, 2) };   // right padding: "Test bench" clear of the edge
    readonly StatusStrip statusLine = new() { SizingGrip = false, ShowItemToolTips = true };
    readonly ToolStripStatusLabel message = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    long messageUntil;
    readonly FlowLayoutPanel columns;
    readonly BenchPanel benchPanel;
    readonly Dictionary<Mode, ToolStripButton> modeButtons = [];
    enum Mode { Basic, Expert, Bench }
    Mode mode;
    Profile? truckDefaults;   // the current truck's shipped defaults, read once per truck
    FlowLayoutPanel? profilePanel;
    CheckBox? autoCalBox;
    bool filling, applying;

    /// <summary>Raised when "Dark mode" is toggled; the tray rebuilds the window, since the color mode only applies to new windows.</summary>
    public event Action? ThemeToggled;

    /// <summary>Raised by App → Exit; the tray ends the app.</summary>
    public event Action? ExitRequested;

    /// <summary>Whether the test bench mode is on (kept when the window is rebuilt for dark mode).</summary>
    public bool InBench => mode == Mode.Bench;

    public MainForm(EngineController engine, Store store, MutePatcher patcher, UpdateChecker updates, bool startInBench = false)
    {
        this.engine = engine;
        this.updates = updates;
        this.store = store;
        this.patcher = patcher;
        Text = "SnowRunner RPM Sound";
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(W + 30, 400);
        var s = store.Settings;

        // Left column: short status (basic) or live details (expert), then the basic settings. Right column: expert sections.
        root = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        Controls.Add(root);
        columns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(12, 0, 0, 0) };
        columns.Controls.Add(left);
        columns.Controls.Add(right);
        root.Controls.Add(columns);
        benchPanel = new BenchPanel(engine) { Visible = false };
        root.Controls.Add(benchPanel);
        benchPanel.Message += ShowMessage;
        statusLine.Items.Add(message);
        Controls.Add(statusLine);
        Controls.Add(menu);   // added after the filling panel, so it docks on top
        MainMenuStrip = menu;

        // ---- Basic (left column) ----
        left.Controls.Add(shortStatus);
        live = new GroupBox { Text = "Live details", Size = new Size(W, 110), Padding = new Padding(8) };   // fixed height: a label inside an auto-sized group collapses
        live.Controls.Add(details);
        Tip(details, "Values read from the game right now. Mainly useful for troubleshooting.");
        left.Controls.Add(live);
        left.Controls.Add(versionWarning);

        // One table row, every cell anchored left only, so checkbox, label and slider share the same vertical center.
        var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, AutoSize = true };
        soundOn = Check("Sound on", s.SoundOn, v => s.SoundOn = v);
        soundOn.Anchor = AnchorStyles.Left;
        var trimLabel = new Label { AutoSize = true, Text = TrimText(s.Trim), Anchor = AnchorStyles.Left, Margin = new Padding(24, 0, 3, 0), MinimumSize = new Size(90, 0) };
        var trim = new TrackBar { Minimum = 0, Maximum = 100, Value = (int)Math.Round(Math.Clamp(s.Trim, 0, 1) * 100), TickFrequency = 10, Width = 240, Anchor = AnchorStyles.Left };
        trim.ValueChanged += (_, _) => { s.Trim = trim.Value / 100.0; trimLabel.Text = TrimText(s.Trim); store.SaveSettings(); };
        refresh.Add(() => trim.Value = (int)Math.Round(Math.Clamp(s.Trim, 0, 1) * 100));
        row.Controls.Add(soundOn, 0, 0);
        row.Controls.Add(trimLabel, 1, 0);
        row.Controls.Add(trim, 2, 0);
        // Expert only: under the slider, label under "Volume", box under the slider's start.
        unloadedLabel.Margin = new Padding(24, 0, 3, 0);
        var unloaded = new NumericUpDown { Minimum = 0, Maximum = 12, Increment = 1, Width = 50, Value = Math.Clamp((decimal)s.UnloadedDb, 0, 12) };
        unloaded.ValueChanged += (_, _) => { if (filling) return; s.UnloadedDb = (double)unloaded.Value; store.SaveSettings(); };
        refresh.Add(() => unloaded.Value = Math.Clamp((decimal)s.UnloadedDb, 0, 12));
        unloadedBox.Controls.AddRange([unloaded, new Label { AutoSize = true, Text = "dB quieter above idle (0 = off)", Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 0) }]);
        row.Controls.Add(unloadedLabel, 1, 1);
        row.Controls.Add(unloadedBox, 2, 1);
        const string unloadedTip = "How much quieter the engine is above idle while barely working (rolling, revving in neutral). Full load plays at full volume; idle stays as it is.";
        Tip(unloadedLabel, unloadedTip);
        Tip(unloaded, unloadedTip);
        left.Controls.Add(row);
        leftRigid.Add(row);
        Tip(soundOn, "Turns this app's sounds on or off. The game's own sounds are not affected.");
        Tip(trimLabel, "Loudness of the replaced sounds, on top of the game's master and truck volume. Default 25 %.");
        Tip(trim, "Loudness of the replaced sounds, on top of the game's master and truck volume. Default 25 %.");

        var replace = Group("Replace the game's sounds");
        var rp = Flow();
        AddNote(rp, "Choose which truck sounds this app takes over from the game.");
        replaceEngine = GameCheck("Replace engine sound (RPM-driven)", s.ReplaceEngine, v => s.ReplaceEngine = v);
        replaceStartStop = GameCheck("Replace start/stop sound", s.ReplaceStartStop, v => s.ReplaceStartStop = v);
        muteRev = GameCheck("Mute rev", s.MuteRev, v => s.MuteRev = v);
        muteAcc = GameCheck("Mute acc", s.MuteAcc, v => s.MuteAcc = v);
        Tip(replaceEngine, "The game's engine sound is muted; this app plays an engine sound that follows the engine speed.");
        Tip(replaceStartStop, "The game's start and stop sounds are muted; this app plays them, with the same 3D effects as the engine.");
        Tip(muteAcc, "Mutes the game's short acceleration sounds. Nothing replaces them.");
        Tip(muteRev, "Mutes the game's short revving sounds. Nothing replaces them.");
        // Replace boxes in the left column, mute boxes in the right one; the 3D box spans both, so it lines up with the replace boxes.
        var boxes = new TableLayoutPanel { ColumnCount = 2, RowCount = 3, AutoSize = true };
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        foreach (var c in new[] { replaceEngine, replaceStartStop, muteRev, muteAcc }) c.AutoSize = true;
        muteAcc.Margin = muteRev.Margin = new Padding(24, 3, 3, 3);
        var fx = Check("3D effects for replaced sounds (panning, distance, zoom)", s.Effects3D, v => s.Effects3D = v);
        refresh.Add(() => fx.Checked = s.Effects3D);
        fx.Margin = new Padding(3, 9, 3, 3);
        Tip(fx, "Outside the cab, the replaced sounds come from the engine's position: left/right, front/back and quieter when zoomed out. " +
                "The game's other truck sounds (brakes, horn, …) have no such effects.");
        boxes.Controls.Add(replaceEngine, 0, 0);
        boxes.Controls.Add(replaceStartStop, 0, 1);
        boxes.Controls.Add(muteAcc, 1, 0);
        boxes.Controls.Add(muteRev, 1, 1);
        boxes.Controls.Add(fx, 0, 2);
        boxes.SetColumnSpan(fx, 2);
        rp.Controls.Add(boxes);
        rp.SetFlowBreak(boxes, true);
        rp.Controls.Add(muteStatus);
        rp.SetFlowBreak(muteStatus, true);
        applyBtn.Click += (_, _) => ApplyClicked();
        restoreBtn.Click += (_, _) => RestoreClicked();
        defaultsBtn.Click += (_, _) => RestoreBasicDefaults();
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        buttons.Controls.AddRange([applyBtn, restoreBtn, defaultsBtn]);
        rp.Controls.Add(buttons);
        Tip(applyBtn, "Writes the ticked boxes into the game file (initial.pak). Only possible while SnowRunner is closed.");
        Tip(restoreBtn, "Puts SnowRunner's original sounds back and unticks all boxes.");
        Tip(defaultsBtn, "Sets the volume and the boxes above back to defaults. Changed boxes still need \"Apply changes\".");
        replace.Controls.Add(rp);
        left.Controls.Add(replace);
        leftRigid.AddRange([boxes, buttons]);


        // ---- Expert: 3D effects (left column, under the boxes they belong to) ----
        var op = Flow();
        AddNote(op, "How the replaced sounds of your truck follow the camera. Only with \"3D effects\" ticked.");
        Setting(op, "Quieter when zoomed out by (dB, 0 = off)", 0, 24, 1, 0, () => s.ZoomAttenuationDb, v => s.ZoomAttenuationDb = v,
            "How much quieter the replaced sounds get from fully zoomed in to fully zoomed out. 6 dB sounds about half as loud.");
        Setting(op, "Front/back distance effect (0 = off, 1 = natural)", 0, 2, 0.1m, 1, () => s.DistanceEffect, v => s.DistanceEffect = v,
            "How much louder the engine is with the camera in front of the truck, and quieter behind it. 1 follows the real distances.");
        Setting(op, "Panning strength (0 = off, 1 = full)", 0, 1, 0.1m, 1, () => s.PanStrength, v => s.PanStrength = v,
            "How far the engine moves to the left or right when the camera is beside the truck. 0 keeps it centered.");
        Setting(op, "Panning strength in the cab (0 = off, 1 = full)", 0, 1, 0.1m, 1, () => s.CabPan, v => s.CabPan = v,
            "How far your engine moves to the left or right when you look around in the cab. The sound fills the cab, so less than outside.");
        outsideDefaults.Click += (_, _) => RestoreOutsideDefaults();
        op.Controls.Add(outsideDefaults);
        Tip(outsideDefaults, "Sets the four values above back to defaults.");
        effectsBox.Controls.Add(op);
        left.Controls.Add(effectsBox);
        leftRigid.Add(outsideDefaults);

        // ---- Expert (right column) ----
        var others = Group("Other trucks");
        var ot = Flow();
        AddNote(ot, "Engine sound of your other trucks while their engine runs, e.g. parked or winched.");
        Setting(ot, "Volume (0 = off, 1 = like your truck)", 0, 2, 0.1m, 1, () => s.ParkedVolume, v => s.ParkedVolume = v,
            "Loudness of the other trucks compared with your own at the same distance. 0 switches their sound off.");
        Setting(ot, "Audible up to (m)", 20, 500, 10, 0, () => s.ParkedMaxDistance, v => s.ParkedMaxDistance = v,
            "Distance from the camera at which they fade out completely. They get quieter with distance before that.");
        Setting(ot, "Quieter in the cab by (dB)", 0, 24, 1, 0, () => -s.ParkedCabDb, v => s.ParkedCabDb = -v,
            "How much quieter other trucks are while you're in a cab. 6 dB sounds about half as loud.");
        Setting(ot, "Panning strength in the cab (0 = off, 1 = full)", 0, 1, 0.1m, 1, () => s.ParkedCabPan, v => s.ParkedCabPan = v,
            "How far other trucks move to the left or right when you look around in the cab. Outside, they use the 3D effects' panning strength.");
        othersDefaults.Click += (_, _) => RestoreOthersDefaults();
        ot.Controls.Add(othersDefaults);
        Tip(othersDefaults, "Sets the four values above back to defaults.");
        others.Controls.Add(ot);
        right.Controls.Add(others);

        var pp = new TableLayoutPanel { ColumnCount = 4, AutoSize = true };
        // Same order as on the test bench: RPM values on the left, the settings that go with them on the right.
        var idle = AddField(pp, "Idle RPM", 100, 3000, 10, 0, p => p.IdleRpm, (p, v) => p.IdleRpm = v, Tips.IdleRpm);
        var lowFade = AddField(pp, "Idle → low fade (RPM)", 0, 5000, 50, 0, p => p.LowFade, (p, v) => p.LowFade = v, Tips.LowFade);
        var lowBase = AddField(pp, "Low base RPM", 100, 6000, 50, 0, p => p.BaseLow, (p, v) => p.BaseLow = v, Tips.LowBase);
        highFrom = AddField(pp, "Low → high from RPM", 0, 9000, 50, 0, p => p.HighBySpeed ? p.HiFromKmh : p.HiFrom, (p, v) => { if (p.HighBySpeed) p.HiFromKmh = v; else p.HiFrom = v; }, Tips.HighFrom);
        var highBase = AddField(pp, "High base RPM", 100, 6000, 50, 0, p => p.BaseHigh, (p, v) => p.BaseHigh = v, Tips.HighBase);
        highTo = AddField(pp, "Low → high to RPM", 0, 9000, 50, 0, p => p.HighBySpeed ? p.HiToKmh : p.HiTo, (p, v) => { if (p.HighBySpeed) p.HiToKmh = v; else p.HiTo = v; }, Tips.HighTo);
        heavyBase = AddField(pp, "Heavy base RPM", 100, 6000, 50, 0, p => p.HeavyBase, (p, v) => p.BaseHeavy = v, Tips.HeavyBase);
        var heavyVolume = AddField(pp, "Heavy volume", 0, 1, 0.05m, 2, p => p.HeavyVol, (p, v) => p.HeavyVol = v, Tips.HeavyVolume);
        var max = AddField(pp, "Max RPM", 500, 6000, 50, 0, p => p.MaxRpm, (p, v) => p.MaxRpm = v, Tips.MaxRpm);
        var loadGain = AddField(pp, "Load gain", 0, 5, 0.1m, 2, p => p.LoadGain, (p, v) => p.LoadGain = v, Tips.LoadGain);
        var pitch = AddField(pp, "Pitch strength", 0, 1.5m, 0.05m, 2, p => p.PitchStr, (p, v) => p.PitchStr = v, Tips.PitchStrength);
        var smooth = AddField(pp, "Crossfade ms", 5, 500, 5, 0, p => p.Smooth, (p, v) => p.Smooth = v, Tips.Crossfade);
        highBoxes.Add(highBase);
        highBoxes.AddRange([highFrom, highTo]);
        highMode.Items.AddRange(["Off", "By RPM", "By speed"]);
        highMode.SelectedIndexChanged += (_, _) =>
        {
            UpdateHighBoxes(highMode.SelectedIndex > 0, highMode.SelectedIndex == 2);
            if (filling) return;
            (engine.Profile.UseHigh, engine.Profile.HighBySpeed) = (highMode.SelectedIndex > 0, highMode.SelectedIndex == 2);
            engine.SaveProfile();
        };
        var highLabel = new Label { Text = "High loop", AutoSize = true, Padding = new Padding(0, 6, 8, 0) };
        Tip(highLabel, Tips.HighMode);
        Tip(highMode, Tips.HighMode);
        pp.Controls.Add(highLabel);
        pp.Controls.Add(highMode);
        var spacer = new Label { AutoSize = true };
        pp.Controls.Add(spacer);
        pp.SetColumnSpan(spacer, 2);
        afterCranking.CheckedChanged += (_, _) =>
        {
            UpdateCranking();
            if (filling) return;
            engine.Profile.EngineAfterCranking = afterCranking.Checked; engine.SaveProfile();
            UpdateGameFileState();
        };
        Tip(afterCranking, Tips.AfterCranking);
        pp.Controls.Add(afterCranking);
        pp.SetColumnSpan(afterCranking, 2);
        delayBox = AddField(pp, "Engine start delay (s)", 0.1m, 5, 0.1m, 2, p => engine.StartDelay(p), (p, v) => p.StartDelay = Math.Round(v, 2), Tips.StartDelay);
        // Last, right above the calibration status and buttons they belong to.
        var valueIdle = AddField(pp, "Value at idle", 0, 2, 0.001m, 3, p => p.VIdle, (p, v) => p.VIdle = v,
            "The game's internal RPM value at idle. Set by calibration.");
        var valueMax = AddField(pp, "Value at max", 0, 2, 0.001m, 3, p => p.VMax, (p, v) => p.VMax = v,
            "The game's internal RPM value at max RPM. Fixed at 1 for trucks with known dial values, else set by calibration.");
        int tab = 0;   // Tab goes down the left column, then down the right one
        foreach (var c in new Control[] { idle, lowBase, highBase, heavyBase, max, lowFade, highFrom, highTo, heavyVolume, loadGain, pitch, smooth, highMode, afterCranking, delayBox, valueIdle, valueMax }) c.TabIndex = tab++;
        var pf = Flow();
        AddNote(pf, "Values of the truck you're driving; saved per truck.");
        pf.Controls.Add(pp);
        pf.SetFlowBreak(pp, true);
        pf.Controls.Add(calStatus);
        pf.SetFlowBreak(calStatus, true);
        var recal = new Button { Text = "Recalibrate", AutoSize = true };
        recal.Click += (_, _) => { engine.Profile.CalIdle = engine.Profile.CalMax = false; engine.SaveProfile(); FillProfile(); };
        resetProfileBtn.Click += (_, _) => ResetProfile();
        Tip(recal, "Forgets this truck's value at idle and at max; they're learned again while you drive.");
        Tip(resetProfileBtn, "Sets this truck's sound values back to defaults. Learned values (idle, max) stay.");
        var autoCal = Check("Auto-calibrate value range", s.AutoCalibrate, v => s.AutoCalibrate = v);
        autoCalBox = autoCal;   // a global setting: stays active without a truck
        refresh.Add(() => autoCal.Checked = s.AutoCalibrate);
        Tip(autoCal, "Learns the values at idle and at max while you drive: idle for 3 s, then full throttle for 2 s, parked or (if max isn't learned) while driving.");
        // One table row with left-anchored cells, so the checkbox sits on the buttons' vertical center.
        var actions = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true };
        foreach (var c in new Control[] { recal, resetProfileBtn, autoCal }) { c.Anchor = AnchorStyles.Left; actions.Controls.Add(c); }
        autoCal.Margin = new Padding(12, 3, 3, 3);
        pf.Controls.Add(actions);
        pf.SetFlowBreak(actions, true);
        pf.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(W - 30, 0),
            Text = "How to: idle 3 s (game window focused). Unless max is \"from the dial\": full throttle standing still 2 s, or while driving if max isn't learned, and read idle and max RPM off the needle." });
        profileBox.Controls.Add(pf);
        profilePanel = pf;
        right.Controls.Add(profileBox);
        rightRigid.AddRange([pp, actions, othersDefaults]);

        onTruckChanged = () => { if (IsHandleCreated) BeginInvoke(FillProfile); };
        engine.TruckChanged += onTruckChanged;
        FillProfile();
        timer.Tick += (_, _) =>
        {
            shortStatus.Text = engine.ShortStatus; details.Text = engine.Status; UpdateDefaultButtons(); UpdateVersionWarning();
            if (message.Text != "" && Environment.TickCount64 > messageUntil) message.Text = message.ToolTipText = "";
            bool heavy = engine.Loops.Contains("heavy");   // heavy base RPM, heavy volume, load gain: only for trucks with a heavy loop
            heavyBase.Enabled = heavyVolume.Enabled = loadGain.Enabled = heavy;
        };
        timer.Start();
        BuildMenu();
        mode = startInBench ? Mode.Bench : s.ShowExpert ? Mode.Expert : Mode.Basic;
        if (mode == Mode.Bench) benchPanel.StartBench();
    }

    // App and Help on the left; the mode switch always visible on the right.
    void BuildMenu()
    {
        var s = store.Settings;
        var autostart = new ToolStripMenuItem("Start with Windows") { Checked = Autostart.Enabled,
            ToolTipText = "Starts this app in the tray when you sign in to Windows, so it's ready whenever you play." };
        autostart.Click += (_, _) =>
        {
            try { Autostart.Enabled = !autostart.Checked; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                MessageBox.Show(this, $"Couldn't change the Windows autostart: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            autostart.Checked = Autostart.Enabled;
        };
#pragma warning disable WFO5001   // WinForms color mode is still marked experimental in .NET 10
        var dark = new ToolStripMenuItem("Dark mode") { Checked = s.DarkMode ?? Application.IsDarkModeEnabled,
            ToolTipText = "Dark or light window. Follows the Windows setting until you change it here." };
#pragma warning restore WFO5001
        dark.Click += (_, _) => { s.DarkMode = !dark.Checked; store.SaveSettings(); ThemeToggled?.Invoke(); };
        var checkUpdates = new ToolStripMenuItem("Check for updates") { Checked = s.CheckUpdates,
            ToolTipText = "Looks for a newer version on GitHub at start and once a day. Only notifies; nothing is installed without you. GitHub sees your IP address." };
        checkUpdates.Click += (_, _) => { s.CheckUpdates = checkUpdates.Checked = !checkUpdates.Checked; store.SaveSettings(); if (s.CheckUpdates) _ = updates.CheckAsync(); };
        var exit = new ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke()) { ToolTipText = "Quits the app. Closing the window only hides it in the tray." };
        var buffer = new ToolStripMenuItem("Audio buffer (applies after restart)") { ToolTipText = "More buffer helps against crackling on busy PCs; less reacts faster. Takes effect after restarting the app." };
        foreach (int ms in (int[])[50, 100, 150, 200])
        {
            var it = new ToolStripMenuItem(ms == 50 ? "50 ms (default)" : $"{ms} ms") { Checked = s.AudioBufferMs == ms };
            it.Click += (_, _) =>
            {
                s.AudioBufferMs = ms; store.SaveSettings();
                foreach (ToolStripMenuItem o in buffer.DropDownItems) o.Checked = o == it;
            };
            buffer.DropDownItems.Add(it);
        }
        var app = new ToolStripMenuItem("App");
        app.DropDownItems.AddRange([autostart, dark, checkUpdates, buffer, new ToolStripSeparator(), exit]);

        var help = new ToolStripMenuItem("Help");
        help.DropDownItems.AddRange([
            new ToolStripMenuItem("Updates…", null, (_, _) => ShowUpdates()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Disclaimer", null, (_, _) => Disclaimer.Show(this)),
            new ToolStripMenuItem("About", null, (_, _) => About.Show(this)),
        ]);
        menu.Items.AddRange([app, help]);

        // Right-aligned items line up from the right edge, so they're added right to left.
        (Mode m, string text, string tip)[] modes =
        [
            (Mode.Bench, "Test bench", "Plays any truck's engine sounds from sliders instead of the game, to judge the loops and tune the sound settings. The game is ignored in this mode."),
            (Mode.Expert, "Expert", "Adds live details, the 3D effects, other trucks and the values of the truck you're driving."),
            (Mode.Basic, "Basic", "Sound, volume and which game sounds to replace."),
        ];
        foreach (var (m, text, tip) in modes)
        {
            var b = new ToolStripButton(text) { Alignment = ToolStripItemAlignment.Right, ToolTipText = tip };
            b.Click += (_, _) => SetMode(m);
            modeButtons[m] = b;
            menu.Items.Add(b);
        }
        menu.Items.Add(new ToolStripLabel("Mode:") { Alignment = ToolStripItemAlignment.Right });
        updateButton.Click += (_, _) => ShowUpdates();
        menu.Items.Add(updateButton);   // left of the mode switch, only while an update is available
        updates.Changed += OnUpdatesChanged;
        muteStatus.SizeChanged += (_, _) => { if (IsHandleCreated) ApplyMode(); };   // its text can change from one to two lines after start
        OnUpdatesChanged();
    }

    /// <summary>Opens Help → Updates… (also used by the tray).</summary>
    public void ShowUpdates() => UpdatesForm.ShowFor(Visible ? this : null, updates, () => ExitRequested?.Invoke());

    void OnUpdatesChanged()
    {
        updateButton.Visible = updates.Latest is not null;
        if (updates.Latest is { } u) updateButton.Text = $"Update {u.Version} available";
        if (IsHandleCreated) ApplyMode();   // the menu may need more width
    }

    void SetMode(Mode m)
    {
        var old = mode;
        mode = m;
        if (m != Mode.Bench) { store.Settings.ShowExpert = m == Mode.Expert; store.SaveSettings(); }   // the bench isn't remembered: the app always starts on the game
        if (m == Mode.Bench && old != Mode.Bench) benchPanel.StartBench();
        if (m != Mode.Bench && old == Mode.Bench) benchPanel.StopBench();
        ApplyMode();
    }

    // Shown only for a game version other than the tested one; the window height follows when it appears or disappears.
    void UpdateVersionWarning()
    {
        string? text = engine.GameSupport switch
        {
            EngineController.Support.Unsupported =>
                $"SnowRunner was probably updated (version {engine.GameVersionText}), and this app version doesn't support it yet: no engine sound from the app. " +
                "Until there's an app update, \"Restore original game sounds\" brings the game's own sounds back.",
            EngineController.Support.Untested =>
                $"Untested SnowRunner version ({engine.GameVersionText}). If the engine sound stays silent or behaves oddly, this app needs an update.",
            _ => null,
        };
        if (versionWarning.Text != (text ?? "")) versionWarning.Text = text ?? "";
        if (versionWarning.Visible != (text is not null)) { versionWarning.Visible = text is not null; ApplyMode(); }
    }

    // Shows a result in the status line for 10 s; the tooltip has the full text if it's cut off.
    void ShowMessage(string text)
    {
        message.Text = message.ToolTipText = text;
        messageUntil = Environment.TickCount64 + 10_000;
    }

    public void ToggleSound() => soundOn.Checked = !soundOn.Checked;

    static string TrimText(double t) => $"Volume {t:P0}";

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitColumns();
        ApplyMode();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
#pragma warning disable WFO5001
        if (Application.IsDarkModeEnabled) Native.UseDarkTitleBar(Handle);   // the color mode alone may leave the title bar light
#pragma warning restore WFO5001
    }

    // Sizes each column to its widest non-wrapping element; groups take that width, wrapping texts wrap inside it.
    void FitColumns()
    {
        int labelW = settingLabels.Max(l => TextRenderer.MeasureText(l.Text, Font).Width) + 12;
        foreach (var l in settingLabels) l.Width = labelW;
        const int GroupChrome = 2 * 8 + 10;   // group padding plus border and inner margins
        static int Need(Control c) => c.GetPreferredSize(Size.Empty).Width + c.Margin.Horizontal;
        const int LiveMinWidth = 560;   // keeps the long live line at about three rows
        int leftW = Math.Max(Math.Max(Math.Max(leftRigid.Skip(1).Max(Need), labelW + 70 + 12) + GroupChrome, Need(leftRigid[0])), LiveMinWidth);   // [0] = volume row, outside any group
        int rightW = Math.Max(rightRigid.Max(Need), labelW + 70 + 12) + GroupChrome;
        Fit(left, leftW);
        Fit(right, rightW);
        shortStatus.MaximumSize = new Size(leftW, 0);
        versionWarning.MaximumSize = new Size(leftW, 0);
        // Live details: tall enough for the longest realistic status line at this width, plus the group title.
        const string Longest = "international_scout_800 · engine on · 2600 RPM (value 0.887) · load 0.85 · 25 km/h · camera outside, zoom 100%, 14.7 m, " +
                               "pan -0.60, front/back +6.0 dB, engine 4.0 m ahead (average), no truck position read" +
                               " · PAUSED · game muted · game volume 100% · audio buffer 200 ms";
        int textH = TextRenderer.MeasureText(Longest, Font, new Size(leftW - 2 * 8 - 10, 0), TextFormatFlags.WordBreak).Height;
        live.Size = new Size(leftW, textH + 2 * 8 + 22);
    }

    // Groups get exactly the column width; flow panels and wrapping labels (those with a maximum width) adapt inside them.
    static void Fit(Control parent, int width)
    {
        foreach (Control c in parent.Controls)
        {
            switch (c)
            {
                case GroupBox g:
                    g.MinimumSize = g.MaximumSize = new Size(width, 0);
                    Fit(g, width - 16);
                    break;
                case FlowLayoutPanel f when f.MaximumSize.Width > 0:
                    f.MaximumSize = new Size(width - 6, 0);
                    Fit(f, width - 6);
                    break;
                case Label l when l.MaximumSize.Width > 0:
                    l.MaximumSize = new Size(width - 10, 0);
                    break;
            }
        }
    }

    // Expert: live details replace the short status (top of the left column), and the expert column appears on the right.
    // Test bench: the bench replaces both columns. The window then fits its content (up to the screen size; beyond that it scrolls).
    void ApplyMode()
    {
        foreach (var (m, b) in modeButtons) b.Checked = m == mode;
        bool bench = mode == Mode.Bench, on = mode == Mode.Expert;
        columns.Visible = !bench;
        benchPanel.Visible = bench;
        right.Visible = live.Visible = effectsBox.Visible = unloadedLabel.Visible = unloadedBox.Visible = on;
        shortStatus.Visible = !on;
        if (!IsHandleCreated) return;   // sizes are only valid once the window exists; OnLoad calls this again
        static int ColumnHeight(FlowLayoutPanel p) => p.Controls.Cast<Control>().Where(c => c.Visible)
            .Sum(c => (c.AutoSize ? c.GetPreferredSize(Size.Empty).Height : c.Height) + c.Margin.Vertical);
        static int ColumnWidth(FlowLayoutPanel p) => p.Controls.Cast<Control>().Where(c => c.Visible)
            .Max(c => (c.AutoSize ? c.GetPreferredSize(Size.Empty).Width : c.Width) + c.Margin.Horizontal);
        var benchSize = benchPanel.GetPreferredSize(Size.Empty);
        int h = (bench ? benchSize.Height + benchPanel.Margin.Vertical : Math.Max(ColumnHeight(left), on ? ColumnHeight(right) : 0))
                + root.Padding.Vertical + 8 + menu.Height + statusLine.Height;
        int w = (bench ? benchSize.Width + benchPanel.Margin.Horizontal : ColumnWidth(left) + (on ? ColumnWidth(right) + right.Margin.Horizontal : 0))
                + root.Padding.Horizontal + 8;
        w = Math.Max(w, menu.GetPreferredSize(Size.Empty).Width);   // the mode switch must not get pushed into the overflow
        var area = Screen.FromControl(this).WorkingArea;
        ClientSize = new Size(Math.Min(w, area.Width - 40), Math.Min(h, area.Height - 60));
        if (Right > area.Right) Left = Math.Max(area.Left, area.Right - Width);   // keep the wider window on screen
    }

    string? Pak() => (engine.PaksDir ?? Steam.FindPaksDir()) is { } d ? Path.Combine(d, "initial.pak") : null;

    /// <summary>Shows whether the game file matches the boxes and enables "Apply changes" / "Restore" accordingly. Changes nothing.</summary>
    public void UpdateGameFileState()
    {
        UpdateCranking();
        if (applying) return;
        var pak = Pak();
        if (pak is null)
        {
            muteStatus.Text = "SnowRunner install not found yet (start the game once).";
            applyBtn.Enabled = restoreBtn.Enabled = false;
            return;
        }
        var want = store.Settings.WantedMute;
        var current = patcher.Applied(pak);
        bool same = patcher.Matches(pak, want, store.WantedStartDelays());
        bool running = GameReader.GameRunning;
        applyBtn.Enabled = !same && !running;
        restoreBtn.Enabled = current != GameMute.None && !running;
        string close = running ? " Close SnowRunner to apply." : "";
        muteStatus.Text = same ? (want == GameMute.None ? "The game's sounds are untouched." : "✓ Applied to the game.")
            : patcher.Overwritten(pak) ? "SnowRunner was updated or its files were checked: the game plays its own sounds again. Please press \"Apply changes\"." + close
            : "Settings not applied yet. Please press \"Apply changes\"." + close;
    }

    async void ApplyClicked()
    {
        var pak = Pak();
        if (pak is null) return;
        var want = store.Settings.WantedMute;
        var delays = store.WantedStartDelays();
        var answer = MessageBox.Show(this,
            "This changes SnowRunner's game file initial.pak.\n\n" + ChangeList(patcher.Applied(pak), want) + DelayList(delays) + "\n" +
            "A backup of the original is kept. \"Restore original game sounds\" or a Steam file check brings it back.\n\n" +
            "Modifying the game is not permitted by SnowRunner's licence agreement; you do this at your own responsibility and risk.\n\nApply now?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes) await Patch(pak, want, delays);
    }

    // What "Apply changes" does, per sound group: newly muted (and whether this app takes over) and given back to the game.
    static string ChangeList(GameMute current, GameMute want)
    {
        (GameMute flag, string name, string by)[] groups =
        [
            (GameMute.Engine, "engine sound", "this app plays it instead"),
            (GameMute.StartStop, "start/stop sound", "this app plays it instead"),
            (GameMute.Acc, "acceleration sound", "muted"),
            (GameMute.Rev, "revving sound", "muted"),
        ];
        var muted = groups.Where(g => want.HasFlag(g.flag)).Select(g => $"  • {g.name} ({g.by})").ToList();
        var back = groups.Where(g => current.HasFlag(g.flag) && !want.HasFlag(g.flag)).Select(g => g.name).ToList();
        var text = muted.Count > 0 ? "The game will no longer play:\n" + string.Join('\n', muted) + "\n" : "The game will play all its sounds again.\n";
        if (back.Count > 0 && muted.Count > 0) text += "The game plays again: " + string.Join(", ", back) + "\n";
        return text;
    }

    static string DelayList(SortedDictionary<string, double> delays) => delays.Count == 0 ? "" :
        $"Engine start delay set for {delays.Count} truck{(delays.Count == 1 ? "" : "s")}:\n" +
        string.Join('\n', delays.Take(8).Select(d => $"  • {d.Key}: {d.Value:0.0##} s")) + (delays.Count > 8 ? $"\n  • and {delays.Count - 8} more" : "") + "\n";

    async void RestoreClicked()
    {
        var pak = Pak();
        if (pak is null) return;
        var answer = MessageBox.Show(this, "Put SnowRunner's original sounds back? All boxes above get unticked.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        filling = true;
        foreach (var c in new[] { replaceEngine, replaceStartStop, muteRev, muteAcc }) c.Checked = false;
        filling = false;
        var s = store.Settings;
        s.ReplaceEngine = s.ReplaceStartStop = s.MuteRev = s.MuteAcc = false;
        store.SaveSettings();
        await Patch(pak, GameMute.None, []);
    }

    async Task Patch(string pak, GameMute want, SortedDictionary<string, double> delays)
    {
        if (GameReader.GameRunning) { MessageBox.Show(this, "Close SnowRunner first.", Text); UpdateGameFileState(); return; }
        applying = true;
        applyBtn.Enabled = restoreBtn.Enabled = false;
        muteStatus.Text = "Applying…";
        try { await Task.Run(() => patcher.Apply(pak, want, delays)); applying = false; UpdateGameFileState(); engine.ReloadLoops(); }
        catch (Exception e) { applying = false; UpdateGameFileState(); muteStatus.Text = "Not applied: " + e.Message; }
    }

    void ResetProfile()
    {
        if (engine.Truck is not { } truck) return;
        if (MessageBox.Show(this, $"Set the sound values of {truck} back to defaults? Learned values (idle, max) stay.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var p = engine.Profile;
        var d = store.DefaultProfile(truck);   // tested values shipped with the app for this truck, else the general defaults
        (p.MaxRpm, p.IdleRpm, p.LowFade, p.HiFrom, p.HiTo, p.BaseLow, p.BaseHigh, p.BaseHeavy) = (d.MaxRpm, d.IdleRpm, d.LowFade, d.HiFrom, d.HiTo, d.BaseLow, d.BaseHigh, d.BaseHeavy);
        (p.PitchStr, p.HeavyVol, p.LoadGain, p.Smooth, p.UseHigh) = (d.PitchStr, d.HeavyVol, d.LoadGain, d.Smooth, d.UseHigh);
        (p.HighBySpeed, p.HiFromKmh, p.HiToKmh) = (d.HighBySpeed, d.HiFromKmh, d.HiToKmh);
        p.EngineAfterCranking = null; p.StartDelay = null;   // follow the shipped defaults
        if (DialTable.Has(truck)) p.VMax = d.VMax;
        engine.SaveProfile();
        FillProfile();
        ShowMessage($"Profile of {truck} reset to defaults.");
    }

    // Each "Restore defaults" / "Reset truck profile" is only active while something in its area differs from the defaults.
    void UpdateDefaultButtons()
    {
        var s = store.Settings;
        var d = new AppSettings();
        static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;
        defaultsBtn.Enabled = !Same(s.Trim, d.Trim) || s.Effects3D != d.Effects3D || s.ReplaceEngine != d.ReplaceEngine ||
                              s.ReplaceStartStop != d.ReplaceStartStop || s.MuteRev != d.MuteRev || s.MuteAcc != d.MuteAcc;
        outsideDefaults.Enabled = !Same(s.ZoomAttenuationDb, d.ZoomAttenuationDb) || !Same(s.PanStrength, d.PanStrength) || !Same(s.DistanceEffect, d.DistanceEffect) || !Same(s.CabPan, d.CabPan);
        othersDefaults.Enabled = !Same(s.ParkedVolume, d.ParkedVolume) || !Same(s.ParkedMaxDistance, d.ParkedMaxDistance) || !Same(s.ParkedCabDb, d.ParkedCabDb) || !Same(s.ParkedCabPan, d.ParkedCabPan);
        var p = engine.Profile;
        resetProfileBtn.Enabled = engine.Truck is not null && truckDefaults is { } t &&
            (DialTable.Has(engine.Truck) && !Same(p.VMax, t.VMax) || !Same(p.MaxRpm, t.MaxRpm) || !Same(p.IdleRpm, t.IdleRpm) || !Same(p.LowFade, t.LowFade) || !Same(p.HiFrom, t.HiFrom) || !Same(p.HiTo, t.HiTo) ||
             !Same(p.BaseLow, t.BaseLow) || !Same(p.BaseHigh, t.BaseHigh) || !Same(p.HeavyBase, t.HeavyBase) || !Same(p.PitchStr, t.PitchStr) ||
             !Same(p.HeavyVol, t.HeavyVol) || !Same(p.LoadGain, t.LoadGain) || !Same(p.Smooth, t.Smooth) || p.UseHigh != t.UseHigh ||
             p.HighBySpeed != t.HighBySpeed || !Same(p.HiFromKmh, t.HiFromKmh) || !Same(p.HiToKmh, t.HiToKmh) ||
             (p.EngineAfterCranking is { } ac && ac != (t.EngineAfterCranking ?? false)) || (p.StartDelay is { } sd && !Same(sd, t.StartDelay ?? -1)));
    }

    // Basic view: volume, the replace/mute boxes and 3D effects. "Sound on" stays; the game file only changes with "Apply changes".
    void RestoreBasicDefaults()
    {
        if (MessageBox.Show(this, "Set the volume and the boxes back to defaults?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var s = store.Settings;
        var d = new AppSettings();
        (s.Trim, s.Effects3D, s.ReplaceEngine, s.ReplaceStartStop, s.MuteRev, s.MuteAcc) =
            (d.Trim, d.Effects3D, d.ReplaceEngine, d.ReplaceStartStop, d.MuteRev, d.MuteAcc);
        RefreshControls(s);
        UpdateGameFileState();
        ShowMessage("Volume and boxes restored to defaults.");
    }

    void RestoreOutsideDefaults()
    {
        var s = store.Settings;
        var d = new AppSettings();
        (s.ZoomAttenuationDb, s.PanStrength, s.DistanceEffect, s.CabPan) = (d.ZoomAttenuationDb, d.PanStrength, d.DistanceEffect, d.CabPan);
        RefreshControls(s);
        ShowMessage("3D effects restored to defaults.");
    }

    void RestoreOthersDefaults()
    {
        var s = store.Settings;
        var d = new AppSettings();
        (s.ParkedVolume, s.ParkedMaxDistance, s.ParkedCabDb, s.ParkedCabPan) = (d.ParkedVolume, d.ParkedMaxDistance, d.ParkedCabDb, d.ParkedCabPan);
        RefreshControls(s);
        ShowMessage("Other trucks restored to defaults.");
    }

    void RefreshControls(AppSettings s)
    {
        store.SaveSettings();
        filling = true;
        foreach (var r in refresh) r();
        replaceEngine.Checked = s.ReplaceEngine; replaceStartStop.Checked = s.ReplaceStartStop; muteRev.Checked = s.MuteRev; muteAcc.Checked = s.MuteAcc;
        filling = false;
    }

    void FillProfile()
    {
        filling = true;
        var p = engine.Profile;
        truckDefaults = engine.Truck is { } truck ? store.DefaultProfile(truck) : null;
        profileBox.Text = $"Truck profile: {engine.Truck ?? (engine.UnknownTruck ? "unknown truck" : "no truck yet")}";
        if (profilePanel is not null) SetEnabled(profilePanel, engine.Truck is not null);   // without a truck nothing would be saved
        foreach (var (box, get, _) in profileFields) box.Value = Math.Clamp((decimal)get(p), box.Minimum, box.Maximum);
        highMode.SelectedIndex = !p.UseHigh ? 0 : p.HighBySpeed ? 2 : 1;
        UpdateHighBoxes(p.UseHigh, p.HighBySpeed);
        afterCranking.Checked = engine.AfterCranking(p);
        UpdateCranking();
        calStatus.Text = $"Learned: idle {(p.CalIdle ? "✓" : "–")}, max {(DialTable.Has(engine.Truck) ? "from the dial" : p.CalMax ? "✓" : "–")}";
        filling = false;
    }

    // Both only matter while this app plays the start sound.
    void UpdateCranking()
    {
        afterCranking.Enabled = store.Settings.ReplaceStartStop;
        if (delayBox is not null) delayBox.Enabled = afterCranking.Enabled && afterCranking.Checked;
    }

    // Enables or disables everything in the profile section except the global auto-calibrate box.
    void SetEnabled(Control parent, bool enabled)
    {
        foreach (Control c in parent.Controls)
        {
            if (c == autoCalBox) continue;
            if (autoCalBox is not null && c.Contains(autoCalBox)) SetEnabled(c, enabled);   // dig into the container holding it
            else c.Enabled = enabled;
        }
    }

    void UpdateHighBoxes(bool use, bool speed)
    {
        foreach (var b in highBoxes) b.Enabled = use;
        bool was = filling;
        filling = true;
        SetHighUnits(highFrom, highTo, speed, engine.Profile);
        filling = was;
    }

    // The from/to pair shows RPM or km/h, depending on the high loop mode.
    internal static void SetHighUnits(NumericUpDown from, NumericUpDown to, bool speed, Profile p)
    {
        foreach (var (b, rpmV, kmhV) in new[] { (from, p.HiFrom, p.HiFromKmh), (to, p.HiTo, p.HiToKmh) })
        {
            if (b.Tag is Label l) l.Text = speed ? l.Text.Replace(" RPM", " km/h") : l.Text.Replace(" km/h", " RPM");
            (b.Maximum, b.Increment) = speed ? (200m, 1m) : (9000m, 50m);
            b.Value = Math.Clamp((decimal)(speed ? kmhV : rpmV), b.Minimum, b.Maximum);
        }
    }

    NumericUpDown AddField(TableLayoutPanel t, string label, decimal min, decimal max, decimal step, int decimals, Func<Profile, double> get, Action<Profile, double> set, string tip)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 90 };
        box.ValueChanged += (_, _) =>
        {
            if (filling) return;
            set(engine.Profile, (double)box.Value);
            engine.SaveProfile();
            if (engine.Profile.BaseHeavy is null) SyncField(heavyBase, engine.Profile.HeavyBase);   // heavy base follows low until set
        };
        var l = new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 8, 0) };
        box.Tag = l;
        t.Controls.Add(l);
        t.Controls.Add(box);
        Tip(l, tip);
        Tip(box, tip);
        profileFields.Add((box, get, set));
        return box;
    }

    void SyncField(NumericUpDown box, double v) { filling = true; box.Value = Math.Clamp((decimal)v, box.Minimum, box.Maximum); filling = false; }

    void Setting(FlowLayoutPanel p, string label, decimal min, decimal max, decimal step, int decimals, Func<double> get, Action<double> set, string tip)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 70, Value = Math.Clamp((decimal)get(), min, max) };
        box.ValueChanged += (_, _) => { if (filling) return; set((double)box.Value); store.SaveSettings(); };
        refresh.Add(() => box.Value = Math.Clamp((decimal)get(), min, max));
        // Same label width for all of them (set in FitColumns), so the input boxes line up in one column.
        var l = new Label { AutoSize = false, Text = label, Size = new Size(360, box.PreferredHeight), TextAlign = ContentAlignment.MiddleLeft };
        settingLabels.Add(l);
        p.Controls.Add(l);
        p.Controls.Add(box);
        p.SetFlowBreak(box, true);
        Tip(l, tip);
        Tip(box, tip);
    }

    void Tip(Control c, string text) => Tips.Set(tips, c, text);

    // Gray one-line explanation at the top of a section, on its own line.
    static void AddNote(FlowLayoutPanel p, string text)
    {
        var l = new Label { Text = text, AutoSize = true, MaximumSize = new Size(W - 30, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 0, 3, 6) };
        p.Controls.Add(l);
        p.SetFlowBreak(l, true);
    }

    CheckBox Check(string text, bool value, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = value, AutoSize = true };
        c.CheckedChanged += (_, _) => { if (filling) return; set(c.Checked); store.SaveSettings(); };
        return c;
    }

    // A box for the game file groups: only saves the choice; "Apply changes" writes it.
    CheckBox GameCheck(string text, bool value, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = value };
        c.CheckedChanged += (_, _) => { if (filling) return; set(c.Checked); store.SaveSettings(); UpdateGameFileState(); };
        return c;
    }

    static GroupBox Group(string text) => new() { Text = text, AutoSize = true, Padding = new Padding(8) };

    static FlowLayoutPanel Flow() => new() { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(W - 20, 0) };

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (mode == Mode.Bench) SetMode(store.Settings.ShowExpert ? Mode.Expert : Mode.Basic);   // a hidden bench would keep the game silent
            Hide();   // keeps running in the tray
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            engine.TruckChanged -= onTruckChanged;   // the window can be rebuilt (dark mode), the engine lives on
            updates.Changed -= OnUpdatesChanged;
            timer.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    static class Native
    {
        [System.Runtime.InteropServices.DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

        public static void UseDarkTitleBar(nint hwnd)
        {
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
        }
    }
}
