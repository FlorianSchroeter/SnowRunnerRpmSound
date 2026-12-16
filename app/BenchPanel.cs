using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SnowRunnerRpmSound;

/// <summary>Test bench mode of the main window: plays any truck's sounds from sliders instead of the game, to tune and save its shipped defaults.</summary>
sealed class BenchPanel : UserControl
{
    const string Title = "Test bench";
    static readonly string[] LoopRows = ["idle", "low", "high", "heavy"];   // each shows the cab or outside variant, whichever is selected

    readonly EngineController engine;
    readonly EngineController.BenchState bench = new();
    readonly ListBox list = new() { Width = 300, Height = 560, IntegralHeight = false };
    readonly ComboBox versionFilter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, MaxDropDownItems = 20 };
    readonly List<(string truck, string? dlc)> trucks = [];
    List<(string truck, string? dlc)> shown = [];   // the list's entries: trucks of the selected version
    readonly List<string?> versions = [];   // versionFilter entries after "All versions"; null = base game
    readonly TrackBar rpmBar = new() { Minimum = 300, Maximum = 6000, TickFrequency = 250, Width = 300, Value = 650, AutoSize = false, Height = 36 };
    readonly TrackBar loadBar = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 300, AutoSize = false, Height = 36 };
    readonly TrackBar speedBar = new() { Minimum = 0, Maximum = 80, TickFrequency = 10, Width = 300, AutoSize = false, Height = 36 };
    readonly Label rpmText = new() { AutoSize = true }, loadText = new() { AutoSize = true, MinimumSize = new Size(105, 0) }, speedText = new() { AutoSize = true }, status = new() { AutoSize = true };
    readonly CheckBox sweep = new() { Text = "Sweep", AutoSize = true };
    readonly ComboBox matchPair = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    readonly RadioButton matchTurns = new() { Text = "In turns", AutoSize = true, Checked = true, Margin = new Padding(16, 6, 3, 3) };
    readonly RadioButton matchBoth = new() { Text = "Together", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    readonly NumericUpDown matchBase = new() { Minimum = 100, Maximum = 6000, Increment = 25, Width = 90 };
    readonly Label matchBaseLabel = new() { AutoSize = true, Text = "Base RPM", Padding = new Padding(0, 6, 8, 0) }, matchNow = new() { AutoSize = true };
    readonly Dictionary<string, (Label name, ProgressBar bar, Label text)> loopRows = [];
    readonly List<(NumericUpDown box, Func<Profile, double> get, Action<Profile, double> set)> fields = [];
    readonly CheckBox afterCranking = new() { Text = "Engine after cranking", AutoSize = true };
    readonly ComboBox highMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };   // off, by RPM, by speed
    readonly CheckBox repairBox = new() { Text = "Repaired loops (where a repair exists)", AutoSize = true };
    readonly CheckBox includeRpm = new() { Text = "Include idle/max RPM (only if read off the needle in the game)", AutoSize = true };
    readonly ToolTip tips = Tips.New();
    readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    readonly Action onTruckChanged;
    readonly List<GroupBox> groups = [];
    Label note = null!;
    NumericUpDown lowBase = null!, highBase = null!, heavyBase = null!, highFrom = null!, highTo = null!, heavyVolume = null!, loadGain = null!, startDelay = null!;
    FlowLayoutPanel rightColumn = null!, leftColumn = null!;
    bool fitted;
    string? preferred;
    long sweepStart;
    bool filling;

    public BenchPanel(EngineController engine)
    {
        this.engine = engine;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var root = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        var left = leftColumn = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var legend = new Label { AutoSize = true, Text = "✓ = shipped defaults exist" };
        left.Controls.Add(legend);
        versionFilter.Items.Add("All versions");
        versionFilter.SelectedIndex = 0;
        versionFilter.SelectedIndexChanged += (_, _) => RefreshList();
        left.Controls.Add(versionFilter);
        left.Controls.Add(list);
        list.SelectedIndexChanged += (_, _) => { if (list.SelectedIndex >= 0) bench.Truck = shown[list.SelectedIndex].truck; };
        root.Controls.Add(left);

        var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        rightColumn = right;
        right.Controls.Add(note = new Label { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText,
            Text = "In this mode the game is ignored and the sliders drive the sound. Volume and sound on/off from the basic mode apply." });
        right.Controls.Add(status);

        // Controls
        var ctl = Group("Controls");
        var cf = Flow();
        var start = new Button { Text = "Start engine", AutoSize = true };
        var stop = new Button { Text = "Stop engine", AutoSize = true };
        start.Click += (_, _) => bench.StartRequest = true;
        stop.Click += (_, _) => bench.StopRequest = true;
        var cab = new RadioButton { Text = "Cab", AutoSize = true, Margin = new Padding(24, 6, 3, 3) };
        var outside = new RadioButton { Text = "Outside", AutoSize = true, Checked = true, Margin = new Padding(3, 6, 3, 3) };
        cab.CheckedChanged += (_, _) => bench.Cab = cab.Checked;
        var solo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Margin = new Padding(24, 4, 3, 3) };
        solo.Items.AddRange(["All loops", "only idle", "only low", "only high", "only heavy", "only start"]);
        solo.SelectedIndex = 0;
        solo.SelectedIndexChanged += (_, _) => bench.Solo = solo.SelectedIndex == 0 ? null : ((string)solo.SelectedItem!)[5..];
        var full = new CheckBox { Text = "Whole RPM range", AutoSize = true, Checked = bench.SoloFullRange, Enabled = false, Margin = new Padding(8, 6, 3, 3) };
        full.CheckedChanged += (_, _) => bench.SoloFullRange = full.Checked;
        solo.SelectedIndexChanged += (_, _) => full.Enabled = solo.SelectedIndex is > 0 and < 5;
        cf.Controls.Add(Row(start, stop, cab, outside, solo, full));
        rpmBar.ValueChanged += (_, _) => { bench.Rpm = rpmBar.Value; rpmText.Text = $"RPM {rpmBar.Value}"; };
        loadBar.ValueChanged += (_, _) => { bench.Load = loadBar.Value / 100f; loadText.Text = $"Load {loadBar.Value} %"; };
        rpmText.Text = "RPM 650";
        loadText.Text = "Load 0 %";
        speedBar.ValueChanged += (_, _) => { bench.Speed = speedBar.Value; speedText.Text = $"Speed {speedBar.Value} km/h"; };
        speedText.Text = "Speed 0 km/h";
        sweep.CheckedChanged += (_, _) => { sweepStart = Environment.TickCount64; rpmBar.Enabled = !sweep.Checked; };
        var sliders = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        foreach (var c in new Control[] { rpmText, rpmBar, sweep, loadText, loadBar, speedText, speedBar }) c.Anchor = AnchorStyles.Left;
        sliders.Controls.Add(rpmText, 0, 0); sliders.Controls.Add(rpmBar, 1, 0); sliders.Controls.Add(sweep, 2, 0);
        sliders.Controls.Add(loadText, 0, 1); sliders.Controls.Add(loadBar, 1, 1);
        sliders.Controls.Add(speedText, 0, 2); sliders.Controls.Add(speedBar, 1, 2);
        cf.Controls.Add(sliders);
        ctl.Controls.Add(cf);
        right.Controls.Add(ctl);

        // Pitch match: two loops at the RPM where they crossfade; the base RPM is turned until both sound the same.
        var mg = Group("Pitch match");
        var mf = Flow();
        matchPair.Items.AddRange(["Off", "idle ↔ low (sets low base RPM)", "low ↔ high (sets high base RPM)", "low ↔ heavy (sets heavy base RPM)"]);
        matchPair.SelectedIndex = 0;
        matchPair.SelectedIndexChanged += (_, _) => UpdateMatch(pairChanged: true);
        matchTurns.CheckedChanged += (_, _) => bench.MatchTogether = matchBoth.Checked;
        matchBase.ValueChanged += (_, _) => { if (!filling && MatchField() is { } f) f.Value = Math.Clamp(matchBase.Value, f.Minimum, f.Maximum); };
        mf.Controls.Add(Row(matchPair, matchTurns, matchBoth));
        matchNow.Margin = new Padding(12, 6, 3, 3);
        mf.Controls.Add(Row(matchBaseLabel, matchBase, matchNow));
        mg.Controls.Add(mf);
        right.Controls.Add(mg);

        // Active loops
        var lg = Group("Active loops");
        var lf = Flow();
        repairBox.CheckedChanged += (_, _) =>
        {
            if (filling || engine.Truck is null || bench.Truck is null) return;
            engine.Profile.RepairLoops = repairBox.Checked;
            engine.SaveProfile();
            engine.ReloadLoops();   // swaps the loops while the engine keeps running, for A/B listening
        };
        lf.Controls.Add(repairBox);
        var lt = new TableLayoutPanel { ColumnCount = 3, AutoSize = true };
        foreach (var r in LoopRows)
        {
            var n = new Label { Text = r, AutoSize = true, Anchor = AnchorStyles.Left };
            var b = new ProgressBar { Width = 260, Height = 14, Maximum = 100, Anchor = AnchorStyles.Left };
            var t = new Label { AutoSize = true, Anchor = AnchorStyles.Left };
            lt.Controls.AddRange([n, b, t]);
            loopRows[r] = (n, b, t);
        }
        lf.Controls.Add(lt);
        lg.Controls.Add(lf);
        right.Controls.Add(lg);

        // Sound settings
        var sg = Group("Sound settings (saved in this truck's profile)");
        var sf = Flow();
        var pt = new TableLayoutPanel { ColumnCount = 4, AutoSize = true };
        // RPM values on the left, the settings that go with them on the right.
        var idle = Field(pt, "Idle RPM", 100, 3000, 10, 0, p => p.IdleRpm, (p, v) => p.IdleRpm = v, Tips.IdleRpm);
        var lowFade = Field(pt, "Idle → low fade (RPM)", 0, 5000, 50, 0, p => p.LowFade, (p, v) => p.LowFade = v, Tips.LowFade);
        lowBase = Field(pt, "Low base RPM", 100, 6000, 50, 0, p => p.BaseLow, (p, v) => p.BaseLow = v, Tips.LowBase);
        highFrom = Field(pt, "Low → high from RPM", 0, 9000, 50, 0, p => p.HighBySpeed ? p.HiFromKmh : p.HiFrom, (p, v) => { if (p.HighBySpeed) p.HiFromKmh = v; else p.HiFrom = v; }, Tips.HighFrom);
        highBase = Field(pt, "High base RPM", 100, 6000, 50, 0, p => p.BaseHigh, (p, v) => p.BaseHigh = v, Tips.HighBase);
        highTo = Field(pt, "Low → high to RPM", 0, 9000, 50, 0, p => p.HighBySpeed ? p.HiToKmh : p.HiTo, (p, v) => { if (p.HighBySpeed) p.HiToKmh = v; else p.HiTo = v; }, Tips.HighTo);
        heavyBase = Field(pt, "Heavy base RPM", 100, 6000, 50, 0, p => p.HeavyBase, (p, v) => p.BaseHeavy = v, Tips.HeavyBase);
        heavyVolume = Field(pt, "Heavy volume", 0, 1, 0.05m, 2, p => p.HeavyVol, (p, v) => p.HeavyVol = v, Tips.HeavyVolume);
        var max = Field(pt, "Max RPM", 500, 6000, 50, 0, p => p.MaxRpm, (p, v) => p.MaxRpm = v, Tips.MaxRpm);
        loadGain = Field(pt, "Load gain", 0, 5, 0.1m, 2, p => p.LoadGain, (p, v) => p.LoadGain = v, Tips.LoadGain);
        var pitch = Field(pt, "Pitch strength", 0, 1.5m, 0.05m, 2, p => p.PitchStr, (p, v) => p.PitchStr = v, Tips.PitchStrength);
        var smooth = Field(pt, "Crossfade ms", 5, 500, 5, 0, p => p.Smooth, (p, v) => p.Smooth = v, Tips.Crossfade);
        highMode.Items.AddRange(["Off", "By RPM", "By speed"]);
        highMode.SelectedIndexChanged += (_, _) =>
        {
            UpdateHigh();
            if (filling || engine.Truck is null || bench.Truck is null) return;
            (engine.Profile.UseHigh, engine.Profile.HighBySpeed) = (highMode.SelectedIndex > 0, highMode.SelectedIndex == 2);
            engine.SaveProfile(); engine.NotifyProfileChanged();
        };
        var highLabel = new Label { Text = "High loop", AutoSize = true, Padding = new Padding(0, 6, 8, 0) };
        Tip(Tips.HighMode, highLabel, highMode);
        pt.Controls.Add(highLabel);
        pt.Controls.Add(highMode);
        var spacer = new Label { AutoSize = true };
        pt.Controls.Add(spacer);
        pt.SetColumnSpan(spacer, 2);
        afterCranking.CheckedChanged += (_, _) =>
        {
            startDelay.Enabled = afterCranking.Checked;
            if (filling || engine.Truck is null || bench.Truck is null) return;
            engine.Profile.EngineAfterCranking = afterCranking.Checked; engine.SaveProfile(); engine.NotifyProfileChanged();
        };
        pt.Controls.Add(afterCranking);
        pt.SetColumnSpan(afterCranking, 2);
        startDelay = Field(pt, "Engine start delay (s)", 0.1m, 5, 0.1m, 2, p => engine.StartDelay(p), (p, v) => p.StartDelay = Math.Round(v, 2), Tips.StartDelay);
        int tab = 0;   // Tab goes down the left column, then down the right one
        foreach (var c in new Control[] { idle, lowBase, highBase, heavyBase, max, lowFade, highFrom, highTo, heavyVolume, loadGain, pitch, smooth, highMode, afterCranking, startDelay }) c.TabIndex = tab++;
        sf.Controls.Add(pt);
        if (Dev) sf.Controls.Add(includeRpm);
        var save = new Button { Text = "Save as shipped default", AutoSize = true };
        save.Click += (_, _) => SaveDefault();

        var clear = new Button { Text = "Clear shipped default", AutoSize = true };
        clear.Click += (_, _) => ClearDefault();
        if (Dev) sf.Controls.Add(Row(save, clear));   // shipped defaults are maintained in the project only
        sg.Controls.Add(sf);
        right.Controls.Add(sg);

        root.Controls.Add(right);
        Controls.Add(root);

        Tip("This truck's sound settings were tuned and come with the app. All others start with the general defaults.", legend);
        Tip("Shows only the trucks of one game version. The current truck keeps playing, even if it isn't in the list.", versionFilter);
        Tip("The truck whose sounds play here. The game's DLC folder is shown in brackets.", list);
        Tip("Starts the engine with the truck's start sound. While a single loop is selected, the loop starts right away.", start);
        Tip("Stops the engine with the truck's stop sound.", stop);
        Tip("Plays the loops the game uses inside the cab. A truck without them plays the outside loops.", cab);
        Tip("Plays the loops the game uses with the camera outside the cab.", outside);
        Tip("Plays only one loop, to judge it on its own. \"Only start\": \"Start engine\" plays the start sound and cuts it exactly at the engine start delay; press again to repeat.", solo);
        Tip("The single loop plays at full level at every RPM, ignoring blending and load. The pitch still follows the RPM.", full);
        Tip("Engine speed, instead of the game's.", rpmText, rpmBar);
        Tip("Moves the RPM up and down between idle and max RPM by itself.", sweep);
        Tip("Engine load, instead of the game's. Brings in the \"heavy\" loop.", loadText, loadBar);
        Tip("Pick two loops, then turn the base RPM until both have the same pitch. They play at the RPM where they blend, with the current pitch strength; the engine starts by itself.", matchPair);
        Tip("The base RPM of the second loop, the same value as in the sound settings below. Raising it lowers the loop's pitch.", matchBaseLabel, matchBase);
        Tip("Plays the two loops alternately, about one second each.", matchTurns);
        Tip("Both loops at once: when the pitch is close, a slow beating or wobble is audible; it disappears when they match.", matchBoth);
        Tip("The RPM both loops play at, and which one you hear right now.", matchNow);
        Tip("Plays the loops with their shipped repair (pitch drift flattened, drop cut out), or the game's originals. Saved per truck.", repairBox);
        foreach (var (n, bar, t) in loopRows.Values) Tip("How loud the loop plays right now, and its pitch compared to the original (×1 = unchanged).", n, bar, t);
        Tip("Driving speed, instead of the game's. Brings in the \"high\" loop if it plays by speed.", speedText, speedBar);
        Tip(Tips.AfterCranking, afterCranking);
        Tip("Also saves idle and max RPM with \"Save as shipped default\", if they differ from the known dial values.", includeRpm);
        Tip("Saves the values above as this truck's defaults in the project's truckdefaults folder. Only values that differ from the general defaults are written.", save);
        Tip("Deletes this truck's shipped sound settings and sets the values shown here back to the general defaults. Repair recipes and learned values (idle, max) stay.", clear);

        onTruckChanged = () => { if (IsHandleCreated) BeginInvoke(Fill); };
        engine.TruckChanged += onTruckChanged;
        timer.Tick += (_, _) => UpdateLive();
    }

    void Tip(string text, params Control[] controls) { foreach (var c in controls) Tips.Set(tips, c, text); }

    /// <summary>A result for the window's status line.</summary>
    public event Action<string>? Message;

    /// <summary>Hands the sound over to the sliders; the game is ignored until <see cref="StopBench"/>.</summary>
    public void StartBench()
    {
        FitLayout();
        preferred ??= engine.Truck;   // the truck driven in the game, read before the bench drops it
        engine.Bench = bench;
        timer.Start();
        if (trucks.Count == 0) LoadTrucks();
        else if (bench.Truck is not null) Fill();
        else SelectInitial();
    }

    // Once, with the window's font in place: all groups as wide as the widest, the note wrapping at that width, the truck list as tall as the right column.
    void FitLayout()
    {
        if (fitted) return;
        fitted = true;
        int w = groups.Max(g => g.GetPreferredSize(Size.Empty).Width);
        foreach (var g in groups) g.MinimumSize = new Size(w, 0);
        note.MaximumSize = new Size(w, 0);
        rpmBar.Width = loadBar.Width = speedBar.Width = w - 2 * 8 - 40 - loadText.MinimumSize.Width - sweep.PreferredSize.Width;   // sliders use the rest of their line: finer steps
        int h = rightColumn.GetPreferredSize(Size.Empty).Height;
        list.Height = Math.Max(300, h - (leftColumn.GetPreferredSize(Size.Empty).Height - list.Height));
    }

    /// <summary>Back to the game. Leaves a newer bench alone (the window can be rebuilt while in this mode).</summary>
    public void StopBench()
    {
        timer.Stop();
        if (engine.Bench == bench) engine.Bench = null;
    }

    // GrowAndShrink everywhere: a group's default GrowOnly keeps the largest size it ever measured, leaving empty space.
    GroupBox Group(string text)
    {
        var g = new GroupBox { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), Margin = new Padding(3, 6, 3, 3) };
        groups.Add(g);
        return g;
    }
    // A group's content: a plain top-down stack; rows of several controls go in Row(). Non-wrapping panels size exactly to their content.
    static FlowLayoutPanel Flow() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
    static FlowLayoutPanel Row(params Control[] items)
    {
        var r = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        foreach (var c in items) c.Anchor = AnchorStyles.Left;   // shared vertical center
        r.Controls.AddRange(items);
        return r;
    }

    void UpdateHigh()
    {
        bool use = highMode.SelectedIndex > 0, speed = highMode.SelectedIndex == 2;
        highBase.Enabled = highFrom.Enabled = highTo.Enabled = use;
        bool was = filling;
        filling = true;
        MainForm.SetHighUnits(highFrom, highTo, speed, engine.Profile);
        filling = was;
    }

    NumericUpDown Field(TableLayoutPanel t, string label, decimal min, decimal max, decimal step, int decimals, Func<Profile, double> get, Action<Profile, double> set, string tip)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 90 };
        box.ValueChanged += (_, _) =>
        {
            if (filling || engine.Truck is null || bench.Truck is null) return;   // before picking a truck, the profile isn't the bench truck's
            set(engine.Profile, (double)box.Value);
            engine.SaveProfile();
            if (engine.Profile.BaseHeavy is null) { filling = true; heavyBase.Value = Math.Clamp((decimal)engine.Profile.HeavyBase, 100, 6000); filling = false; }   // heavy base follows low until set
            engine.NotifyProfileChanged();   // keeps the main window's profile view in step
        };
        var l = new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 8, 0) };
        box.Tag = l;
        t.Controls.Add(l);
        t.Controls.Add(box);
        Tip(tip, l, box);
        fields.Add((box, get, set));
        return box;
    }

    // The sound-settings box the pitch match edits: low/heavy base RPM or high base RPM.
    NumericUpDown? MatchField() => matchPair.SelectedIndex switch { 1 => lowBase, 2 => highBase, 3 => heavyBase, _ => null };

    void UpdateMatch(bool pairChanged = false)
    {
        var p = engine.Profile;
        int i = matchPair.SelectedIndex;
        bool on = i > 0 && bench.Truck is not null;
        matchBase.Enabled = matchTurns.Enabled = matchBoth.Enabled = on;
        rpmBar.Enabled = !on && !sweep.Checked;   // the match sets the RPM
        sweep.Enabled = !on;
        if (!on) { bench.MatchA = bench.MatchB = null; matchNow.Text = ""; return; }
        (string a, string b, double at) = i switch
        {
            1 => ("idle", "low", p.IdleRpm + p.LowFade / 2),
            2 => ("low", "high", (p.HiFrom + p.HiTo) / 2),
            _ => ("low", "heavy", (p.IdleRpm + p.HiFrom) / 2),   // heavy plays on top of low across its range
        };
        bench.MatchRpm = (float)at;
        if (pairChanged)
        {
            filling = true;
            matchBase.Value = Math.Clamp(MatchField()!.Value, matchBase.Minimum, matchBase.Maximum);
            filling = false;
            bench.MatchA = a; bench.MatchB = b;
            if (i == 3) matchBoth.Checked = true;   // heavy plays together with low in the game, too
            bench.StartRequest = true;   // no-op when already running
        }
        bool has = engine.Loops.Contains(b);
        matchNow.Text = !has ? $"this truck has no {b} loop"
            : $"at {at:F0} RPM · {(engine.MatchPlaying is { } n ? "now: " + n : "both playing")}";
    }

    void Fill()
    {
        filling = true;
        foreach (var (box, get, _) in fields) box.Value = Math.Clamp((decimal)get(engine.Profile), box.Minimum, box.Maximum);
        repairBox.Checked = engine.Profile.RepairLoops;
        afterCranking.Checked = engine.AfterCranking(engine.Profile);
        startDelay.Enabled = afterCranking.Checked;
        highMode.SelectedIndex = !engine.Profile.UseHigh ? 0 : engine.Profile.HighBySpeed ? 2 : 1;
        UpdateHigh();
        if (MatchField() is { } mf) matchBase.Value = Math.Clamp(mf.Value, matchBase.Minimum, matchBase.Maximum);
        filling = false;
    }

    async void LoadTrucks()
    {
        status.Text = "Reading the truck list…";
        var paks = Steam.FindPaksDir();
        if (paks is null) { status.Text = "SnowRunner not found in any Steam library."; return; }
        var all = await Task.Run(() => Paks.TruckList(paks));
        trucks.AddRange(all.OrderBy(t => t.truck, StringComparer.Ordinal));
        FillVersions();
        RefreshList();
        status.Text = $"{trucks.Count} trucks ({trucks.Count(t => t.dlc is null)} base game).";
        SelectInitial();
    }

    // Base game first, then the DLC folders in number order (dlc_9 before dlc_10), each with its truck count.
    void FillVersions()
    {
        foreach (var g in trucks.GroupBy(t => t.dlc).OrderBy(g => g.Key is null ? "" : Regex.Replace(g.Key.ToLowerInvariant(), @"\d+", m => m.Value.PadLeft(4, '0')), StringComparer.Ordinal))
        {
            versions.Add(g.Key);
            versionFilter.Items.Add($"{g.Key ?? "Base game"} ({g.Count()})");
        }
    }

    // Starts on the truck last driven in the game, else the first one, so the controls always have a truck.
    void SelectInitial()
    {
        if (shown.Count == 0 || list.SelectedIndex >= 0) return;
        int i = shown.FindIndex(t => t.truck == preferred);
        list.SelectedIndex = Math.Max(0, i);
        list.TopIndex = Math.Max(0, list.SelectedIndex - 5);
    }

    void RefreshList()
    {
        int top = list.TopIndex, version = versionFilter.SelectedIndex - 1;
        var before = shown;
        shown = version < 0 ? [.. trucks] : [.. trucks.Where(t => t.dlc == versions[version])];
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var (truck, dlc) in shown)
            list.Items.Add($"{(HasDefault(truck) ? "✓" : "   ")} {truck}{(dlc is null ? "" : $"   [{dlc}]")}");
        list.SelectedIndex = shown.FindIndex(t => t.truck == bench.Truck);
        if (shown.Count > 0) list.TopIndex = shown.SequenceEqual(before) ? top : Math.Max(0, list.SelectedIndex - 5);
        list.EndUpdate();
    }

    // An empty file or one holding only repair recipes does not count as a shipped default.
    static bool HasDefault(string truck)
    {
        var file = Path.Combine(DefaultsDir(), truck + ".json");
        if (!File.Exists(file)) return false;
        try { return JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o || o.Any(kv => kv.Key != "repairs"); }
        catch (JsonException) { return true; }
    }

    void UpdateLive()
    {
        if (sweep.Checked)
        {
            var p = engine.Profile;
            double ph = (Environment.TickCount64 - sweepStart) / 8000.0 * 2 * Math.PI;   // one full sweep every 8 s
            int v = (int)(p.IdleRpm + (p.MaxRpm - p.IdleRpm) * (0.5 - 0.5 * Math.Cos(ph)));
            rpmBar.Value = Math.Clamp(v, rpmBar.Minimum, rpmBar.Maximum);
        }
        if (bench.Truck is not null) status.Text = engine.Status;
        bool heavy = engine.Loops.Contains("heavy");   // heavy base RPM, heavy volume, load gain: only for trucks with a heavy loop
        heavyBase.Enabled = heavyVolume.Enabled = loadGain.Enabled = heavy;
        UpdateMatch();
        var info = engine.LoopInfo().ToDictionary(x => x.name, x => (x.gain, x.rate));
        foreach (var loop in LoopRows)
        {
            var (l, b, t) = loopRows[loop];
            bool cab = info[loop + " (cab)"].gain >= 0 && (bench.Cab || info[loop].gain < 0);   // a truck with only one variant plays it in both views
            var (gain, rate) = info[cab ? loop + " (cab)" : loop];
            bool has = gain >= 0;
            l.Text = engine.RepairedLoops.Contains(cab ? loop + "_2d" : loop) ? loop + " ✓ repaired" : loop;
            l.Enabled = has;
            b.Value = has ? Math.Clamp((int)(gain * 100), 0, 100) : 0;
            t.Text = has ? $"{gain:P0} · pitch ×{rate:F2}" : "not in this truck";
        }
    }

    /// <summary>The project folder when run from its build output (dev), else null.</summary>
    internal static readonly string? ProjectDir = FindProject();

    /// <summary>Run from the project's build output, or started with --dev: shows the buttons that edit the shipped defaults.</summary>
    static bool Dev => ProjectDir is not null || Environment.GetCommandLineArgs().Contains("--dev");

    static string? FindProject()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SnowRunnerRpmSound.csproj"))) return d.FullName;
        return null;
    }

    /// <summary>The project's truckdefaults folder when run from the build output, else the one next to the exe.</summary>
    static string DefaultsDir() => Path.Combine(ProjectDir ?? AppContext.BaseDirectory, "truckdefaults");

    // Removes the shipped sound settings (repairs stay; an empty file stays too, so an update overwrites the old one) and resets the profile's sound settings to the general defaults.
    void ClearDefault()
    {
        if (engine.Truck is not { } truck || bench.Truck is null) return;
        if (MessageBox.Show(this, $"Delete the shipped default of {truck} and set its sound settings back to the general defaults?\nRepair recipes and learned values stay.",
                Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        foreach (var dir in new[] { DefaultsDir(), Path.Combine(AppContext.BaseDirectory, "truckdefaults") }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.Combine(dir, truck + ".json");
            if (!File.Exists(file)) continue;
            var json = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? [];
            foreach (var key in json.Select(e => e.Key).Where(k => k != "repairs").ToList()) json.Remove(key);
            File.WriteAllText(file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        var p = engine.Profile; var d = DialTable.Defaults(truck);
        (p.MaxRpm, p.IdleRpm, p.LowFade, p.HiFrom, p.HiTo, p.BaseLow, p.BaseHigh, p.BaseHeavy) = (d.MaxRpm, d.IdleRpm, d.LowFade, d.HiFrom, d.HiTo, d.BaseLow, d.BaseHigh, d.BaseHeavy);
        (p.PitchStr, p.HeavyVol, p.LoadGain, p.Smooth, p.UseHigh) = (d.PitchStr, d.HeavyVol, d.LoadGain, d.Smooth, d.UseHigh);
        (p.HighBySpeed, p.HiFromKmh, p.HiToKmh) = (d.HighBySpeed, d.HiFromKmh, d.HiToKmh);
        p.EngineAfterCranking = null; p.StartDelay = null;
        engine.SaveProfile();
        Message?.Invoke($"Shipped default of {truck} cleared.");
        RefreshList();
        engine.NotifyProfileChanged();   // refreshes both windows; "Reset truck profile" compares against the general defaults now
    }

    // Writes only values that differ from the general defaults; keeps other keys already in the file (e.g. vMax).
    void SaveDefault()
    {
        if (engine.Truck is not { } truck) return;
        var p = engine.Profile;
        var d = DialTable.Defaults(truck);
        var keys = new List<(string key, double value, double def)>
        {
            ("lowFade", p.LowFade, d.LowFade), ("hiFrom", p.HiFrom, d.HiFrom), ("hiTo", p.HiTo, d.HiTo), ("baseLow", p.BaseLow, d.BaseLow), ("baseHigh", p.BaseHigh, d.BaseHigh),
            ("hiFromKmh", p.HiFromKmh, d.HiFromKmh), ("hiToKmh", p.HiToKmh, d.HiToKmh),
            ("pitchStr", p.PitchStr, d.PitchStr), ("heavyVol", p.HeavyVol, d.HeavyVol), ("loadGain", p.LoadGain, d.LoadGain), ("smooth", p.Smooth, d.Smooth),
        };
        if (includeRpm.Checked) keys.AddRange([("idleRpm", p.IdleRpm, d.IdleRpm), ("maxRpm", p.MaxRpm, d.MaxRpm)]);
        var dir = DefaultsDir();
        var file = Path.Combine(dir, truck + ".json");
        var json = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? [] : [];
        foreach (var (key, value, def) in keys)
            if (Math.Abs(value - def) < 1e-9) json.Remove(key); else json[key] = value;
        if (p.HighBySpeed) json["highBySpeed"] = true; else json.Remove("highBySpeed");
        if (p.UseHigh) json.Remove("useHigh");
        else { json["useHigh"] = false; foreach (var k in new[] { "hiFrom", "hiTo", "baseHigh", "highBySpeed", "hiFromKmh", "hiToKmh" }) json.Remove(k); }   // no effect without "high"
        var delay = p.StartDelay ?? engine.DefaultStartDelay;
        if (engine.AfterCranking(p)) json["engineAfterCranking"] = true; else { json.Remove("engineAfterCranking"); delay = null; }
        if (delay is { } sd) json["startDelay"] = sd; else json.Remove("startDelay");   // unset = the game's own
        if (p.BaseHeavy is { } bh && Math.Abs(bh - p.BaseLow) > 1e-9) json["baseHeavy"] = bh; else json.Remove("baseHeavy");   // unset = follows low
        Directory.CreateDirectory(dir);
        var text = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(file, text);
        // The running app reads defaults next to the exe; keep that copy current too.
        var local = Path.Combine(AppContext.BaseDirectory, "truckdefaults");
        if (!string.Equals(Path.GetFullPath(local), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(local);
            File.WriteAllText(Path.Combine(local, truck + ".json"), text);
        }
        Message?.Invoke($"Saved: {file}");
        RefreshList();
        engine.NotifyProfileChanged();   // "Reset truck profile" compares against the new defaults
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopBench();
            engine.TruckChanged -= onTruckChanged;
            timer.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
