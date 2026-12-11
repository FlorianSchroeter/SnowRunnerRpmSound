using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnowRunnerRpmSound;

/// <summary>Test bench mode of the main window: plays any truck's sounds from sliders instead of the game, to tune and save its shipped defaults.</summary>
sealed class BenchPanel : UserControl
{
    const string Title = "Test bench";
    static readonly string[] LoopRows = ["idle", "idle (cab)", "low", "low (cab)", "high", "high (cab)", "heavy", "heavy (cab)"];

    readonly EngineController engine;
    readonly EngineController.BenchState bench = new();
    readonly ListBox list = new() { Width = 300, Height = 560, IntegralHeight = false };
    readonly List<(string truck, string? dlc)> trucks = [];
    readonly TrackBar rpmBar = new() { Minimum = 300, Maximum = 5000, TickFrequency = 250, Width = 420, Value = 650 };
    readonly TrackBar loadBar = new() { Minimum = 0, Maximum = 100, TickFrequency = 10, Width = 420 };
    readonly Label rpmText = new() { AutoSize = true }, loadText = new() { AutoSize = true }, status = new() { AutoSize = true };
    readonly CheckBox sweep = new() { Text = "Sweep idle ↔ max RPM", AutoSize = true };
    readonly Dictionary<string, (Label name, ProgressBar bar, Label text)> loopRows = [];
    readonly List<(NumericUpDown box, Func<Profile, double> get, Action<Profile, double> set)> fields = [];
    readonly CheckBox useHigh = new() { Text = "Use the \"high\" loop", AutoSize = true };
    readonly CheckBox repairBox = new() { Text = "Repaired loops (where a repair exists)", AutoSize = true };
    readonly CheckBox includeRpm = new() { Text = "Include idle/max RPM (only if read off the needle in the game)", AutoSize = true };
    readonly Label saveStatus = new() { AutoSize = true, ForeColor = SystemColors.GrayText };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };
    readonly Action onTruckChanged;
    readonly List<GroupBox> groups = [];
    Label note = null!;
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
        left.Controls.Add(new Label { AutoSize = true, Text = "✓ = shipped defaults exist" });
        left.Controls.Add(list);
        list.SelectedIndexChanged += (_, _) => { if (list.SelectedIndex >= 0) bench.Truck = trucks[list.SelectedIndex].truck; };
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
        solo.Items.AddRange(["All loops", "only idle", "only low", "only high", "only heavy"]);
        solo.SelectedIndex = 0;
        solo.SelectedIndexChanged += (_, _) => bench.Solo = solo.SelectedIndex == 0 ? null : ((string)solo.SelectedItem!)[5..];
        var full = new CheckBox { Text = "Whole RPM range", AutoSize = true, Checked = bench.SoloFullRange, Enabled = false, Margin = new Padding(8, 6, 3, 3) };
        full.CheckedChanged += (_, _) => bench.SoloFullRange = full.Checked;
        solo.SelectedIndexChanged += (_, _) => full.Enabled = solo.SelectedIndex != 0;
        new ToolTip().SetToolTip(full, "The solo loop plays at full level at every RPM, ignoring the crossfade thresholds and the load. Pitch still follows the RPM.");
        cf.Controls.Add(Row(start, stop, cab, outside, solo, full));
        rpmBar.ValueChanged += (_, _) => { bench.Rpm = rpmBar.Value; rpmText.Text = $"RPM {rpmBar.Value}"; };
        loadBar.ValueChanged += (_, _) => { bench.Load = loadBar.Value / 100f; loadText.Text = $"Load {loadBar.Value} % (game's engine load)"; };
        rpmText.Text = "RPM 650";
        loadText.Text = "Load 0 % (game's engine load)";
        sweep.CheckedChanged += (_, _) => { sweepStart = Environment.TickCount64; rpmBar.Enabled = !sweep.Checked; };
        foreach (var c in new Control[] { rpmText, rpmBar, sweep, loadText, loadBar }) cf.Controls.Add(c);
        ctl.Controls.Add(cf);
        right.Controls.Add(ctl);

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
        new ToolTip().SetToolTip(repairBox, "Plays the loops with their shipped repair (pitch drift flattened, drop cut out), or the game's originals. Saved per truck.");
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
        Field(pt, "Idle RPM", 100, 3000, 10, 0, p => p.IdleRpm, (p, v) => p.IdleRpm = v);
        Field(pt, "Max RPM", 500, 6000, 50, 0, p => p.MaxRpm, (p, v) => p.MaxRpm = v);
        Field(pt, "Low → high from RPM", 0, 9000, 50, 0, p => p.HiFrom, (p, v) => p.HiFrom = v);
        Field(pt, "Low → high to RPM", 0, 9000, 50, 0, p => p.HiTo, (p, v) => p.HiTo = v);
        Field(pt, "Low/heavy base RPM", 100, 6000, 50, 0, p => p.BaseRpm, (p, v) => p.BaseRpm = v);
        Field(pt, "High base RPM", 100, 6000, 50, 0, p => p.BaseHigh, (p, v) => p.BaseHigh = v);
        Field(pt, "Pitch strength", 0, 1.5m, 0.05m, 2, p => p.PitchStr, (p, v) => p.PitchStr = v);
        Field(pt, "Heavy volume", 0, 1, 0.05m, 2, p => p.HeavyVol, (p, v) => p.HeavyVol = v);
        Field(pt, "Load gain", 0, 5, 0.1m, 2, p => p.LoadGain, (p, v) => p.LoadGain = v);
        Field(pt, "Crossfade ms", 5, 500, 5, 0, p => p.Smooth, (p, v) => p.Smooth = v);
        useHigh.CheckedChanged += (_, _) =>
        {
            foreach (var i in new[] { 2, 3, 5 }) fields[i].box.Enabled = useHigh.Checked;   // low → high from/to, high base RPM
            if (filling || engine.Truck is null || bench.Truck is null) return;
            engine.Profile.UseHigh = useHigh.Checked; engine.SaveProfile(); engine.NotifyProfileChanged();
        };
        new ToolTip().SetToolTip(useHigh, "Off: this truck's \"high\" loop never plays and \"low\" covers the whole RPM range.");
        pt.Controls.Add(useHigh);
        pt.SetColumnSpan(useHigh, 4);
        sf.Controls.Add(pt);
        if (Dev) sf.Controls.Add(includeRpm);
        var save = new Button { Text = "Save as shipped default", AutoSize = true };
        save.Click += (_, _) => SaveDefault();

        var clear = new Button { Text = "Clear shipped default", AutoSize = true };
        clear.Click += (_, _) => ClearDefault();
        new ToolTip().SetToolTip(clear, "Deletes this truck's shipped sound settings and sets the values shown here back to the general defaults. Repair recipes and learned values (idle, max, engine position) stay.");
        if (Dev) sf.Controls.Add(Row(save, clear, saveStatus));   // shipped defaults are maintained in the project only
        saveStatus.Margin = new Padding(8, 8, 3, 3);
        sg.Controls.Add(sf);
        right.Controls.Add(sg);

        root.Controls.Add(right);
        Controls.Add(root);

        onTruckChanged = () => { if (IsHandleCreated) BeginInvoke(Fill); };
        engine.TruckChanged += onTruckChanged;
        timer.Tick += (_, _) => UpdateLive();
    }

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
        rpmBar.Width = loadBar.Width = w - 2 * 8 - 16;   // sliders use the full group width: finer steps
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

    void Field(TableLayoutPanel t, string label, decimal min, decimal max, decimal step, int decimals, Func<Profile, double> get, Action<Profile, double> set)
    {
        var box = new NumericUpDown { Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals, Width = 90 };
        box.ValueChanged += (_, _) =>
        {
            if (filling || engine.Truck is null || bench.Truck is null) return;   // before picking a truck, the profile isn't the bench truck's
            set(engine.Profile, (double)box.Value);
            engine.SaveProfile();
            engine.NotifyProfileChanged();   // keeps the main window's profile view in step
        };
        t.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 8, 0) });
        t.Controls.Add(box);
        fields.Add((box, get, set));
    }

    void Fill()
    {
        filling = true;
        foreach (var (box, get, _) in fields) box.Value = Math.Clamp((decimal)get(engine.Profile), box.Minimum, box.Maximum);
        repairBox.Checked = engine.Profile.RepairLoops;
        useHigh.Checked = engine.Profile.UseHigh;
        foreach (var i in new[] { 2, 3, 5 }) fields[i].box.Enabled = useHigh.Checked;
        filling = false;
    }

    async void LoadTrucks()
    {
        status.Text = "Reading the truck list…";
        var paks = Steam.FindPaksDir();
        if (paks is null) { status.Text = "SnowRunner not found in any Steam library."; return; }
        var all = await Task.Run(() => Paks.TruckList(paks));
        trucks.AddRange(all.OrderBy(t => t.dlc is not null).ThenBy(t => t.dlc, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.truck));
        RefreshList();
        status.Text = $"{trucks.Count} trucks ({trucks.Count(t => t.dlc is null)} base game).";
        SelectInitial();
    }

    // Starts on the truck last driven in the game, else the first one, so the controls always have a truck.
    void SelectInitial()
    {
        if (trucks.Count == 0 || list.SelectedIndex >= 0) return;
        int i = trucks.FindIndex(t => t.truck == preferred);
        list.SelectedIndex = Math.Max(0, i);
        list.TopIndex = Math.Max(0, list.SelectedIndex - 5);
    }

    void RefreshList()
    {
        int sel = list.SelectedIndex;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (var (truck, dlc) in trucks)
            list.Items.Add($"{(HasDefault(truck) ? "✓" : "   ")} {truck}{(dlc is null ? "" : $"   [{dlc}]")}");
        list.SelectedIndex = sel;
        list.EndUpdate();
    }

    // A file holding only repair recipes (made by the offline recipe tool) doesn't count as a shipped default.
    static bool HasDefault(string truck)
    {
        var file = Path.Combine(DefaultsDir(), truck + ".json");
        if (!File.Exists(file)) return false;
        try { return JsonNode.Parse(File.ReadAllText(file)) is not JsonObject o || o.Any(kv => kv.Key != "repairs") || o.Count == 0; }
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
        foreach (var (name, gain, rate) in engine.LoopInfo())
        {
            var (l, b, t) = loopRows[name];
            bool has = gain >= 0;
            var key = name.Replace(" (cab)", "_2d");
            l.Text = engine.RepairedLoops.Contains(key) ? name + " ✓ repaired" : name;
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

    // Removes the shipped sound settings (repairs stay; a file left empty is deleted) and resets the profile's sound settings to the general defaults.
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
            var repairs = json["repairs"]?.DeepClone();
            if (repairs is null) { File.Delete(file); continue; }
            File.WriteAllText(file, new JsonObject { ["repairs"] = repairs }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        var p = engine.Profile; var d = new Profile();
        (p.MaxRpm, p.IdleRpm, p.HiFrom, p.HiTo, p.BaseRpm, p.BaseHigh) = (d.MaxRpm, d.IdleRpm, d.HiFrom, d.HiTo, d.BaseRpm, d.BaseHigh);
        (p.PitchOrig, p.PitchStr, p.HeavyVol, p.LoadGain, p.Smooth, p.UseHigh) = (d.PitchOrig, d.PitchStr, d.HeavyVol, d.LoadGain, d.Smooth, d.UseHigh);
        engine.SaveProfile();
        saveStatus.Text = $"Shipped default of {truck} cleared.";
        RefreshList();
        engine.NotifyProfileChanged();   // refreshes both windows; "Reset truck profile" compares against the general defaults now
    }

    // Writes only values that differ from the general defaults; keeps other keys already in the file (e.g. vMax).
    void SaveDefault()
    {
        if (engine.Truck is not { } truck) return;
        var p = engine.Profile;
        var d = new Profile();
        var keys = new List<(string key, double value, double def)>
        {
            ("hiFrom", p.HiFrom, d.HiFrom), ("hiTo", p.HiTo, d.HiTo), ("baseRpm", p.BaseRpm, d.BaseRpm), ("baseHigh", p.BaseHigh, d.BaseHigh),
            ("pitchStr", p.PitchStr, d.PitchStr), ("heavyVol", p.HeavyVol, d.HeavyVol), ("loadGain", p.LoadGain, d.LoadGain), ("smooth", p.Smooth, d.Smooth),
        };
        if (includeRpm.Checked) keys.AddRange([("idleRpm", p.IdleRpm, d.IdleRpm), ("maxRpm", p.MaxRpm, d.MaxRpm)]);
        var dir = DefaultsDir();
        var file = Path.Combine(dir, truck + ".json");
        var json = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? [] : [];
        foreach (var (key, value, def) in keys)
            if (Math.Abs(value - def) < 1e-9) json.Remove(key); else json[key] = value;
        if (p.UseHigh) json.Remove("useHigh"); else json["useHigh"] = false;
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
        saveStatus.Text = $"Saved: {file}";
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
        }
        base.Dispose(disposing);
    }
}
