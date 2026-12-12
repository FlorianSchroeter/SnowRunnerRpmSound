namespace SnowRunnerRpmSound;

/// <summary>
/// Reads the game ~60 times per second and drives the mixer: engine start/stop from the engine timer, RPM from the sound value,
/// heavy from the game's load, cab/outside crossfade from the camera, muting like the game, per-truck profiles and calibration.
/// </summary>
sealed class EngineController : IDisposable
{
    static readonly string[] Anchors = ["idle", "low", "high", "heavy"];

    readonly GameReader reader;
    readonly GameVolume volume = new();
    readonly Mixer mixer;
    readonly Store store;
    readonly Func<string?> originalPak;
    readonly Thread thread;
    volatile bool stop;

    // Loops per anchor: outside and cab variant (either may be missing). Swapped as a whole on truck switch.
    volatile Dictionary<string, (Voice? outside, Voice? cab)> loops = [];
    volatile TruckSoundSet? sounds;
    string? loadingTruck;

    bool running, cranking, loopsPending;
    float? prevTimer, lastTm;
    long lastSignal, lastTmChange, engineStartAt = -1;
    double rpm = 650, cabMix, loadLevel, zoomGain = 1, zoomFrac, pan, distGain = 1, camDist, engineAhead;
    string orbitStatus = "";
    Geometry? geo;
    readonly List<(long t, double v, float thr)> calHist = [];
    readonly List<System.Numerics.Vector3> orbit = [];   // camera positions while the truck stands still
    readonly List<Voice> shotVoices = [];                // start/stop one-shots still playing
    System.Numerics.Vector3 orbitTruck;
    const double DefaultOrbitOffset = -1.01;             // measured on the Pacific P12
    readonly GameVersion version;
    string? exeChecked;
    bool exeTested = true, signalSeen;
    string exeVersion = "", exeHash = "";
    long noSignalFocused;   // ms without a truck signal while the game window had focus (current game session)

    public EngineController(Store store, string pointerDir, Func<string?> originalPak)
    {
        this.store = store;
        this.originalPak = originalPak;
        reader = new GameReader(pointerDir);
        version = new GameVersion(pointerDir);
        mixer = new Mixer();
        Audio = new WaveOut(mixer.Render, store.Settings.AudioBufferMs);
        thread = new Thread(Loop) { IsBackground = true, Name = "game" };
        thread.Start();
    }

    public WaveOut Audio { get; }
    string AudioText => $"audio buffer {Audio.BufferMs} ms, dropouts: {Audio.Dropouts}";
    public AppSettings Settings => store.Settings;
    public string? Truck { get; private set; }
    public Profile Profile { get; private set; } = new();
    public string? PaksDir => reader.PaksDir;

    /// <summary>Whether the running game is the version the memory paths were made for.</summary>
    public enum Support { Unknown, Tested, Untested, Unsupported }
    public Support GameSupport { get; private set; }
    public string GameVersionText => exeVersion;

    /// <summary>SHA-256 of the running SnowRunner.exe (hex), empty until the game was seen. The update check compares it with a release's tested exe.</summary>
    public string GameExeHash => exeHash;

    /// <summary>Snapshots for the UI: one line for everyone, the details for expert mode.</summary>
    public string ShortStatus { get; private set; } = "Starting…";
    public string Status { get; private set; } = "Starting…";
    public event Action? TruckChanged;

    public void SaveProfile() { if (Truck is not null) store.SaveProfile(Truck, Profile); }

    void Loop()
    {
        while (!stop)
        {
            try { Tick(); }
            catch (Exception e) { Status = ShortStatus = "Error: " + e.Message; }
            Thread.Sleep(15);
        }
    }

    /// <summary>Test bench input; while set, the game is ignored and these values drive the sound.</summary>
    public sealed class BenchState
    {
        public volatile string? Truck, Solo;
        public volatile float Rpm = 650, Load;
        public volatile bool Cab, StartRequest, StopRequest, SoloFullRange = true;
        /// <summary>Pitch match: these two loops play in turn (or together) at <see cref="MatchRpm"/>, everything else is silent.</summary>
        public volatile string? MatchA, MatchB;
        public volatile float MatchRpm;
        public volatile bool MatchTogether;
    }
    /// <summary>Pitch match: the loop playing right now (alternating mode), else null.</summary>
    public string? MatchPlaying { get; private set; }
    string? matchA, matchB;
    bool matchTogether;
    public BenchState? Bench { get => bench; set => bench = value; }
    volatile BenchState? bench;
    bool inBench;
    string? solo;   // test bench: only this loop plays
    bool soloFull;  // test bench: the solo loop at full level over the whole RPM range (pitch still follows RPM)

    /// <summary>Current gain (engine envelope included) and pitch per loop; gain −1 = the truck has no such loop.</summary>
    public List<(string name, float gain, float rate)> LoopInfo()
    {
        var res = new List<(string, float, float)>();
        var ls = loops;
        float env = mixer.EngineTarget;
        foreach (var a in Anchors)
        {
            ls.TryGetValue(a, out var pr);
            res.Add((a, pr.outside is { } o ? o.Gain * env : -1, pr.outside?.Rate ?? 0));
            res.Add((a + " (cab)", pr.cab is { } c ? c.Gain * env : -1, pr.cab?.Rate ?? 0));
        }
        return res;
    }

    /// <summary>Tells the windows that the current profile changed outside the engine.</summary>
    public void NotifyProfileChanged() => TruckChanged?.Invoke();

    void Tick()
    {
        long now = Environment.TickCount64;
        if (bench is { } b) { BenchTick(b, now); return; }
        if (inBench) LeaveBench();
        var m = reader.Sample();
        volume.Poll();
        var s = Settings;
        var p = Profile;
        mixer.SmoothTc = (float)Math.Max(0.005, p.Smooth / 1000 / 3);
        CheckVersion(m, now);

        if (!m.Ok)
        {
            prevTimer = null; cranking = false;
            // Signal gone (garage, loading, menu): the game cuts its engine sound at once, so do we after a short glitch guard.
            if (running && now - lastSignal > 150) Stop(cut: true);
            ApplyMaster(s, m, paused: false);
            Status = ShortStatus = !m.Attached ? "Waiting for SnowRunner…" : "Game found, no truck signal (menu, loading, garage)";
            return;
        }
        lastSignal = now;

        if (m.Truck is not null && m.Truck != Truck && m.Truck != loadingTruck) SwitchTruck(m.Truck);

        // Camera: cab loops in cab view, quick crossfade.
        double cabTarget = m.Camera == s.CabValue ? 1 : 0;
        cabMix += (cabTarget - cabMix) * 0.3;
        if (Math.Abs(cabTarget - cabMix) < 0.01) cabMix = cabTarget;

        // Outside view: quieter when zoomed out (game value 1.2868 fully in … 1.3581 fully out).
        bool outside = m.Camera != s.CabValue;
        zoomFrac = m.Zoom is { } zv && s.ZoomOut != s.ZoomIn ? Math.Clamp((zv - s.ZoomIn) / (s.ZoomOut - s.ZoomIn), 0, 1) : 0;
        bool fx = outside && s.Effects3D;
        double zoomTarget = fx ? Math.Pow(10, -s.ZoomAttenuationDb * zoomFrac / 20) : 1;
        zoomGain += (zoomTarget - zoomGain) * 0.3;

        // Outside view: engine position relative to the orbiting camera gives panning and a front/back distance change.
        if (m.Geo is { } gm) geo = gm;   // keeps the last good reading over odd frames
        double panTarget = 0, distTarget = 1;
        if (outside && geo is { } g && sounds is { } snd)
        {
            // Engine in world: the camera orbit center is Camera Center in the cab frame, the engine is Sounds Origin in the same frame,
            // and the orbit center sits OrbitOffset along the heading from the truck position we read.
            var fwd = System.Numerics.Vector3.Normalize(new(g.TruckFwd.X, 0, g.TruckFwd.Z));
            var side = new System.Numerics.Vector3(-fwd.Z, 0, fwd.X);
            if (m.Geo is not null && p.OrbitOffset is null) LearnOrbit(g, fwd);   // only until learned; "Relearn" in the profile resets it
            double ahead = snd.OriginX - snd.CameraX + (p.OrbitOffset ?? DefaultOrbitOffset);
            engineAhead = ahead;
            var engine = g.TruckPos + fwd * (float)ahead + side * (float)snd.OriginZ;
            // Full 3D: with the camera tilted above the truck, engine and truck center end up almost equally far away.
            var toEngine = engine - g.CamPos;
            var toTruck = g.TruckPos - g.CamPos;
            float de = Math.Max(0.5f, toEngine.Length());
            camDist = toTruck.Length();
            if (s.Effects3D)
            {
                panTarget = Math.Clamp(System.Numerics.Vector3.Dot(toEngine / de, g.CamRight), -1, 1) * s.PanStrength;
                distTarget = Math.Clamp(Math.Pow(camDist / de, s.DistanceEffect), 0.5, 2);
            }
        }
        pan += (panTarget - pan) * 0.3;
        distGain += (distTarget - distGain) * 0.3;

        // Start/stop one-shots sit at the engine too: same panning and distance as the outside loops.
        shotVoices.RemoveAll(x => x.Done);
        foreach (var sv in shotVoices) { sv.TargetPan = (float)pan; sv.TargetGain = (float)(outside ? zoomGain * distGain : 1); }

        // Pause: the engine timer advances every frame and freezes in the pause menu.
        if (m.Timer is { } tmv && tmv != lastTm) { lastTm = tmv; lastTmChange = now; }
        bool paused = m.Timer is not null && now - lastTmChange > 250;
        ApplyMaster(s, m, paused);

        // Engine on/off: the timer resets to 0 on start press (counts down while cranking), when running, and on stop press.
        bool quiet = !s.ReplaceStartStop;
        float v = m.Value;
        bool haveLoops = loops.Count > 0;
        if (m.Timer is { } tm)
        {
            if (prevTimer is { } prev && Math.Abs(tm) < 0.1 && Math.Abs(prev) > 0.3)
            {
                if (prev > 0.3) { cranking = false; if (running) Stop(quiet); }
                else if (cranking) cranking = false;
                else { cranking = true; if (!running && haveLoops) Start(quiet, waitForRpm: true); }
            }
            prevTimer = tm;
            if (loopsPending && v > 0.05) { loopsPending = false; mixer.EngineTc = 0.1f; mixer.EngineTarget = 1; }
            if (v > 0.05 && tm > 0.5 && !running && haveLoops) Start(true);   // missed reset, e.g. app started with the engine running
        }
        else
        {
            if (v > 0.05 && !running && haveLoops) Start(quiet);
            if (v < 0.02 && running) Stop(quiet);
        }
        if (engineStartAt >= 0 && now >= engineStartAt) { engineStartAt = -1; mixer.EngineTc = 0.15f; mixer.EngineTarget = 1; }
        if (!s.ReplaceEngine) mixer.EngineTarget = 0;   // engine left to the game
        else if (running && !loopsPending && engineStartAt < 0) mixer.EngineTarget = 1;   // e.g. switched back on while running

        if (!running && m.Timer is not null)
        {
            rpm = Math.Max(200, rpm * 0.95);   // ignore the game's shutdown spike, let RPM fall while the loops fade
        }
        else
        {
            if (running && !cranking && (m.Timer ?? 99) > 3 && m.Focus && !paused && s.AutoCalibrate) Calibrate(v, Input.Throttle(), now);
            rpm = Math.Clamp(ValueToRpm(v, p), 300, 3200);
        }

        double target = Math.Min(1, (m.Load ?? 0) * p.LoadGain);
        loadLevel += (target - loadLevel) * Math.Min(1, 0.015 * 3);
        SetTargets(p);

        ShortStatus = $"{Truck ?? "unknown truck"} · {(running ? $"engine on · {rpm:F0} RPM" : "engine off")}" +
                      (paused ? " · paused" : "") + (m.Silent ? " · game in background" : "");
        Status = $"{Truck ?? "unknown truck"} · {(running ? "engine on" : "engine off")} · {rpm:F0} RPM (value {v:F3}) · load {m.Load ?? 0:F2}" +
                 $" · camera {(m.Camera == s.CabValue ? "cab" : $"outside, zoom {zoomFrac:P0}, {camDist:F1} m, pan {pan:+0.00;-0.00}, front/back {20 * Math.Log10(distGain):+0.0;-0.0} dB, engine {engineAhead:F1} m ahead{(p.OrbitOffset is null ? " (default)" : "")}; orbit: {OrbitText(m, p)}")}{(paused ? " · PAUSED" : "")}{(m.Silent ? " · game muted" : "")}" +
                 $" · game volume {volume.Master * volume.Truck:P0} · {AudioText}";
    }

    // A different SnowRunner.exe than the tested one is "untested"; if it also never gives a truck signal for 2 min of focused play,
    // the memory paths most likely broke with a game update ("unsupported"). 2 min, since menus and loading screens also give no signal.
    long lastTick;
    void CheckVersion(GameSample m, long now)
    {
        long dt = lastTick == 0 ? 0 : now - lastTick;
        lastTick = now;
        if (!m.Attached) { GameSupport = Support.Unknown; exeChecked = null; signalSeen = false; noSignalFocused = 0; return; }
        if (reader.ExePath is { } exe && exe != exeChecked)
        {
            exeChecked = exe;
            try { (exeTested, exeVersion, exeHash) = version.Check(exe); }
            catch (IOException) { exeTested = true; }   // can't read the exe: no warning rather than a false one
        }
        if (m.Ok) { signalSeen = true; noSignalFocused = 0; }
        else if (m.Focus) noSignalFocused += dt;
        GameSupport = exeTested ? Support.Tested : !signalSeen && noSignalFocused > 120_000 ? Support.Unsupported : Support.Untested;
    }

    void BenchTick(BenchState b, long now)
    {
        if (!inBench) { inBench = true; prevTimer = null; cranking = false; DropTruck(); }
        var s = Settings;
        var p = Profile;
        mixer.SmoothTc = (float)Math.Max(0.005, p.Smooth / 1000 / 3);
        volume.Poll();
        if (b.Truck is { } t && t != Truck && t != loadingTruck) SwitchTruck(t);
        double cabTarget = b.Cab ? 1 : 0;
        cabMix += (cabTarget - cabMix) * 0.3;
        if (Math.Abs(cabTarget - cabMix) < 0.01) cabMix = cabTarget;
        zoomGain = distGain = 1;
        pan = 0;
        shotVoices.RemoveAll(x => x.Done);
        mixer.MasterTarget = s.SoundOn ? (float)(s.Trim * volume.Master * volume.Truck) : 0;
        if (b.StartRequest) { b.StartRequest = false; Start(quiet: false); }
        if (b.StopRequest) { b.StopRequest = false; Stop(quiet: false); }
        if (engineStartAt >= 0 && now >= engineStartAt) { engineStartAt = -1; mixer.EngineTc = 0.15f; mixer.EngineTarget = 1; }
        matchA = b.MatchA; matchB = b.MatchB; matchTogether = b.MatchTogether;
        bool matching = matchA is not null && matchB is not null;
        rpm = running ? Math.Clamp(matching ? b.MatchRpm : b.Rpm, 200, 6000) : Math.Max(200, rpm * 0.95);
        MatchPlaying = matching && !matchTogether ? (now / 1200 % 2 == 0 ? matchA : matchB) : null;   // 1.2 s each
        double target = Math.Min(1, b.Load * p.LoadGain);
        loadLevel += (target - loadLevel) * 0.045;
        solo = b.Solo;
        soloFull = b.SoloFullRange;
        SetTargets(p);
        Status = ShortStatus = $"Test bench · {Truck ?? "no truck"} · {(running ? $"engine on · {rpm:F0} RPM" : "engine off")} · {AudioText}";
    }

    // Back to live: drop the bench truck, so the game's truck loads again on the next signal.
    void LeaveBench()
    {
        inBench = false;
        solo = matchA = matchB = null;
        MatchPlaying = null;
        DropTruck();
    }

    void DropTruck()
    {
        Stop(cut: true);
        Truck = loadingTruck = null;
        loops = [];
        mixer.SetLoops([]);
        TruckChanged?.Invoke();
    }

    void ApplyMaster(AppSettings s, GameSample m, bool paused)
    {
        bool mute = !s.SoundOn || m.Silent || paused;   // like the game: silent in background (fullscreen/minimized) and in the pause menu
        mixer.MasterTarget = mute ? 0 : (float)(s.Trim * volume.Master * volume.Truck);
    }

    static double ValueToRpm(double v, Profile p) =>
        v < p.VIdle ? p.IdleRpm * v / p.VIdle : p.IdleRpm + (v - p.VIdle) / (p.VMax - p.VIdle) * (p.MaxRpm - p.IdleRpm);

    // Original loops: idle → low by RPM, low → high by RPM, heavy by load; pitched by RPM; cab/outside variants crossfaded.
    void SetTargets(Profile p)
    {
        static double Clamp(double x) => Math.Clamp(x, 0, 1);
        double toLow = Clamp((rpm - p.IdleRpm) / 250), toHigh = p.UseHigh ? Clamp((rpm - p.HiFrom) / Math.Max(1, p.HiTo - p.HiFrom)) : 0;
        double run = Math.Sin(toLow * Math.PI / 2);
        double Rate(double reference) => p.PitchOrig ? Math.Pow(rpm / reference, p.PitchStr) : 1;
        var ls = loops;
        void Set(string k, double gain, double reference)
        {
            if (!ls.TryGetValue(k, out var pair)) return;
            if (solo is not null) gain = k != solo ? 0 : soloFull ? 1 : gain;
            if (matchA is not null && matchB is not null) gain = (k == matchA || k == matchB) && (matchTogether || k == MatchPlaying) ? 1 : 0;
            double c = pair.cab is not null && pair.outside is not null ? cabMix : pair.cab is not null ? 1 : 0;
            float r = (float)Rate(reference);
            if (pair.outside is { } o) { o.TargetGain = (float)(Clamp(gain) * Math.Cos(c * Math.PI / 2) * zoomGain * distGain); o.TargetRate = r; o.TargetPan = (float)pan; }
            if (pair.cab is { } cv) { cv.TargetGain = (float)(Clamp(gain) * Math.Sin(c * Math.PI / 2)); cv.TargetRate = r; }
        }
        Set("idle", Math.Cos(toLow * Math.PI / 2), p.IdleRpm);
        Set("low", run * Math.Cos(toHigh * Math.PI / 2), p.BaseRpm);
        Set("high", run * Math.Sin(toHigh * Math.PI / 2), p.BaseHigh);
        Set("heavy", run * p.HeavyVol * loadLevel, p.HeavyBase);
    }

    // While the truck stands still, collect camera positions; once they cover ≥ 120° of a clean circle, the circle's center
    // (the camera's orbit point) gives the truck's orbit offset along its heading, saved in the profile.
    // Why the orbit isn't learning, if it isn't.
    string OrbitText(GameSample m, Profile p) =>
        orbitStatus is { Length: > 0 } ? orbitStatus
        : p.OrbitOffset is { } o ? $"learned earlier ({o:+0.00;-0.00} m); \"Relearn engine position\" to redo"
        : m.Geo is null ? "no truck/camera position read"
        : "circle the parked truck with the camera";

    void LearnOrbit(Geometry g, System.Numerics.Vector3 fwd)
    {
        if (orbit.Count > 0 && System.Numerics.Vector3.Distance(g.TruckPos, orbitTruck) > 0.3f) { orbit.Clear(); orbitStatus = "truck moved, restarted"; }
        if (orbit.Count == 0) orbitTruck = g.TruckPos;
        if (orbit.Count > 0 && System.Numerics.Vector3.Distance(orbit[^1], g.CamPos) < 0.05f) return;            // camera didn't move
        orbit.Add(g.CamPos);
        if (orbit.Count > 2000) orbit.RemoveAt(0);
        if (orbit.Count < 30) { orbitStatus = $"{orbit.Count} points"; return; }

        // Least-squares circle in x/z relative to the truck: x² + z² + D x + E z + F = 0.
        double sxx = 0, sxz = 0, szz = 0, sx = 0, sz = 0, n = orbit.Count, sxb = 0, szb = 0, sb = 0;
        foreach (var c in orbit)
        {
            double x = c.X - orbitTruck.X, z = c.Z - orbitTruck.Z, b = -(x * x + z * z);
            sxx += x * x; sxz += x * z; szz += z * z; sx += x; sz += z; sxb += x * b; szb += z * b; sb += b;
        }
        double[,] a = { { sxx, sxz, sx }, { sxz, szz, sz }, { sx, sz, n } };
        double[] r = [sxb, szb, sb];
        if (Solve3(a, r) is not { } sol) return;
        double cx = -sol[0] / 2, cz = -sol[1] / 2, rad = Math.Sqrt(Math.Max(0, cx * cx + cz * cz - sol[2]));
        double maxRes = 0;
        var angles = new List<double>(orbit.Count);
        foreach (var c in orbit)
        {
            double x = c.X - orbitTruck.X - cx, z = c.Z - orbitTruck.Z - cz;
            maxRes = Math.Max(maxRes, Math.Abs(Math.Sqrt(x * x + z * z) - rad));
            angles.Add(Math.Atan2(z, x) * 180 / Math.PI);
        }
        // Covered arc = 360° minus the largest gap between neighboring angles (works across ±180°).
        angles.Sort();
        double gap = 360 + angles[0] - angles[^1];
        for (int i = 1; i < angles.Count; i++) gap = Math.Max(gap, angles[i] - angles[i - 1]);
        orbitStatus = $"{orbit.Count} points, arc {360 - gap:F0}°, radius {rad:F1} m, deviation {maxRes:F2} m";
        if (maxRes > 0.3 && orbit.Count > 200) orbit.RemoveRange(0, orbit.Count / 2);   // drop older points after a zoom/tilt change
        if (rad < 3 || rad > 40 || maxRes > 0.3 || 360 - gap < 120) return;   // not a clean orbit yet
        double offset = Math.Round(cx * fwd.X + cz * fwd.Z, 2);
        var p = Profile;
        orbitStatus = $"learned {offset:+0.00;-0.00} m";
        orbit.Clear();
        if (p.OrbitOffset is { } old && Math.Abs(old - offset) < 0.1) return;
        p.OrbitOffset = offset;
        SaveProfile();
        TruckChanged?.Invoke();   // refreshes the profile view
    }

    static double[]? Solve3(double[,] a, double[] r)
    {
        double det(double[,] m) => m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
        double d = det(a);
        if (Math.Abs(d) < 1e-9) return null;
        var res = new double[3];
        for (int k = 0; k < 3; k++)
        {
            var m = (double[,])a.Clone();
            for (int i = 0; i < 3; i++) m[i, k] = r[i];
            res[k] = det(m) / d;
        }
        return res;
    }

    void Start(bool quiet, bool waitForRpm = false)
    {
        if (running || loops.Count == 0) return;
        double fadeIn = 0;
        if (!quiet && sounds?.Shots.GetValueOrDefault("start") is { Count: > 0 } st)
        {
            var clip = st[Random.Shared.Next(st.Count)];
            PlayShot(clip);
            fadeIn = clip.Seconds * 0.6;
        }
        loopsPending = waitForRpm;
        engineStartAt = waitForRpm ? -1 : Environment.TickCount64 + (long)(fadeIn * 1000);
        running = true;
    }

    void Stop(bool quiet = true, bool cut = false)
    {
        if (!running) return;
        if (!quiet && sounds?.Shots.GetValueOrDefault("stop") is { Count: > 0 } sp)
            PlayShot(sp[Random.Shared.Next(sp.Count)]);
        loopsPending = false;
        engineStartAt = -1;
        mixer.EngineTc = cut ? 0.02f : 0.15f;
        mixer.EngineTarget = 0;
        running = false;
    }

    // Starts at the current pan/distance; Tick keeps it updated while it plays.
    void PlayShot(Clip clip)
    {
        float g = (float)(cabMix < 0.5 ? zoomGain * distGain : 1);
        var v = new Voice(clip, false, false) { TargetGain = g, Gain = g, TargetPan = (float)pan, Pan = (float)pan };
        shotVoices.Add(v);
        mixer.Add(v);
    }

    void SwitchTruck(string truck)
    {
        Stop(cut: true);
        loadingTruck = truck;
        Truck = truck;
        Profile = store.LoadProfile(truck);
        calHist.Clear();
        orbit.Clear();
        orbitStatus = "";   // no stale status from the previous truck
        loops = [];
        mixer.SetLoops([]);
        TruckChanged?.Invoke();
        LoadLoops(truck);
    }

    /// <summary>Loads the truck's loops again (e.g. after toggling repairs) without stopping the engine.</summary>
    public void ReloadLoops() { if (Truck is { } t && loadingTruck is null) { loadingTruck = t; LoadLoops(t); } }

    /// <summary>Loops of the current truck that play repaired.</summary>
    public IReadOnlySet<string> RepairedLoops { get; private set; } = new HashSet<string>();
    /// <summary>Loop anchors the current truck has (idle, low, high, heavy).</summary>
    public IReadOnlyCollection<string> Loops => loops.Keys;

    void LoadLoops(string truck)
    {
        var paks = reader.PaksDir ?? Steam.FindPaksDir();   // the test bench also works without the game
        if (paks is null) return;
        bool repair = Profile.RepairLoops;
        Task.Run(() =>
        {
            var set = Paks.LoadSounds(paks, truck, originalPak());
            var repaired = new HashSet<string>();
            if (repair)
                foreach (var (k, r) in store.Repairs(truck))
                    if (set.Loops.TryGetValue(k, out var clip) && set.LoopCrc.GetValueOrDefault(k) == r.Crc)   // only the exact file it was made for
                    {
                        set.Loops[k] = LoopRepairs.Apply(clip, r);
                        repaired.Add(k);
                    }
            if (loadingTruck != truck) return;   // switched again meanwhile
            RepairedLoops = repaired;
            var dict = new Dictionary<string, (Voice?, Voice?)>();
            foreach (var a in Anchors)
            {
                Voice? o = set.Loops.TryGetValue(a, out var co) ? new Voice(co, true, true) : null;
                Voice? c = set.Loops.TryGetValue(a + "_2d", out var cc) ? new Voice(cc, true, true) : null;
                if (o is not null || c is not null) dict[a] = (o, c);
            }
            sounds = set;
            mixer.SetLoops(dict.Values.SelectMany(x => new[] { x.Item1, x.Item2 }).OfType<Voice>());
            loops = dict;
            loadingTruck = null;
        });
    }

    // Value range from steady phases: 3 s idle (no throttle, no load) sets value at idle; 1.5 s full throttle sets value at max (only upward once set).
    void Calibrate(double v, float thr, long now)
    {
        calHist.Add((now, v, thr));
        calHist.RemoveAll(h => now - h.t > 3000);
        var recent = (int ms) => calHist.Where(h => now - h.t <= ms).ToList();
        string? phase = recent(3000).All(h => h.thr < 0.02) ? "idle" : recent(1500).All(h => h.thr > 0.9) ? "full" : null;
        if (phase is null) return;
        var win = recent(phase == "idle" ? 3000 : 1500);
        if (now - win[0].t < (phase == "idle" ? 2900 : 1400)) return;
        var vs = win.Select(h => h.v).Order().ToArray();
        double Q(double f) => vs[(int)(f * (vs.Length - 1))];
        double med = Q(0.5), spread = Q(0.9) - Q(0.1);
        // Idle must be steady; full throttle may bounce at the limiter, and max only ever moves up, so it takes the upper range.
        if (spread > (phase == "idle" ? 0.015 : 0.05) || med < 0.05) return;
        double top = Q(0.9);
        var p = Profile;
        bool changed = false;
        if (phase == "idle" && loadLevel < 0.02 && (!p.CalIdle || Math.Abs(med - p.VIdle) > 0.005)) { p.VIdle = Math.Round(med, 3); p.CalIdle = true; changed = true; }
        else if (phase == "full" && (!p.CalMax || top > p.VMax + 0.005)) { p.VMax = Math.Round(top, 3); p.CalMax = true; changed = true; }
        if (changed) { SaveProfile(); TruckChanged?.Invoke(); }
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(500);
        Audio.Dispose();
    }
}
