namespace SnowRunnerRpmSound;

/// <summary>
/// Reads the game ~60 times per second and drives the mixer: engine start/stop from the engine timer, RPM from the sound value,
/// heavy from the game's load, cab/outside crossfade from the camera, muting like the game, per-truck profiles and calibration.
/// </summary>
sealed class EngineController : IDisposable
{
    readonly GameReader reader;
    readonly GameVolume volume = new();
    readonly Mixer mixer;
    readonly Store store;
    readonly Func<string?> originalPak;
    readonly Thread thread;
    volatile bool stop;

    // The driven truck's loops, swapped as a whole on truck switch; its engine envelope stays.
    volatile TruckLoops? truckLoops;
    EngineBus engineBus = new();                         // replaced when loops are handed over to or from a parked truck
    (TruckLoops loops, EngineBus bus)? handover;         // a parked truck's playing loops, for the truck just got into
    readonly ParkedTrucks parked;
    TruckSoundSet? sounds => truckLoops?.Sounds;
    string? loadingTruck;

    bool running, cranking;
    float? prevTimer, lastTm;
    long lastSignal, lastTmChange;
    double rpm = 650, cabMix, loadLevel, zoomGain = 1, zoomFrac, pan, distGain = 1, camDist;
    Geometry? geo;
    readonly List<(long t, double v, float thr)> calHist = [];
    Voice? startVoice;                                   // the start sound; plays to its end unless the throttle or afterCranking ends it
    bool afterCranking;                                  // this start: the start sound ends when the engine runs, the loops play the game's start rev
    long loopsAt = -1;                                   // when the loops come in; -1 = they are in (or the engine is off)
    bool holdIdle;                                       // after a start: idle RPM, ignoring the rev the game adds (the start sounds have their own)
    long runsAt = -1, glideFrom = -1;                    // the game's engine runs since; back from idle RPM to the game's since
    float revLow;                                        // lowest value after the peak of the game's start rev
    bool revving;                                        // afterCranking: the start rev is playing, with a natural fall
    double revTop, glideRpm;
    long revTopAt;
    long startedAt, cancelStopAt = -1;                   // start cancelled: cranking plays to its end, then the stop sound
    readonly List<Voice> shotVoices = [];                // start/stop one-shots still playing
    readonly GameVersion version;
    string? exeChecked;
    bool exeTested = true, signalSeen;
    string exeVersion = "", exeHash = "";
    long truckId;           // object of the driven truck, to notice a switch at once
    double speedKmh;        // driving speed, for a high loop that plays by speed
    System.Numerics.Vector3? lastPos;
    long lastPosAt;
    long noSignalFocused;   // ms without a truck signal while the game window had focus (current game session)

    public EngineController(Store store, string pointerDir, Func<string?> originalPak)
    {
        this.store = store;
        this.originalPak = originalPak;
        reader = new GameReader(pointerDir);
        version = new GameVersion(pointerDir);
        mixer = new Mixer();
        parked = new ParkedTrucks(mixer, store, () => reader.PaksDir, originalPak);
        Audio = new AudioOut(mixer.Render, store.Settings.AudioBufferMs);
        thread = new Thread(Loop) { IsBackground = true, Name = "game" };
        thread.Start();
    }

    public AudioOut Audio { get; }
    string AudioText => $"audio buffer {Audio.BufferMs} ms";
    public AppSettings Settings => store.Settings;
    public string? Truck { get; private set; }
    /// <summary>The game runs a truck that isn't in its own paks, e.g. from a mod.</summary>
    public bool UnknownTruck { get; private set; }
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
        public volatile float Rpm = 650, Load, Speed;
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
    float benchRpm, benchLoad;   // sliders when the engine was started
    bool benchRev;               // the bench plays the start rev the game would do
    string? solo;   // test bench: only this loop plays
    bool soloFull;  // test bench: the solo loop at full level over the whole RPM range (pitch still follows RPM)

    /// <summary>Current gain (engine envelope included) and pitch per loop; gain −1 = the truck has no such loop.</summary>
    public List<(string name, float gain, float rate)> LoopInfo()
    {
        var res = new List<(string, float, float)>();
        var ls = truckLoops?.Loops;
        float env = engineBus.Target;
        foreach (var a in TruckLoops.Anchors)
        {
            (Voice? outside, Voice? cab) pr = default;
            ls?.TryGetValue(a, out pr);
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
            if ((running || cancelStopAt >= 0) && now - lastSignal > 150) Stop(cut: true);
            parked.Clear();
            foreach (var sv in shotVoices) if (sv.FadeFrom >= 0) sv.TargetGain = 0;
            ApplyMaster(s, m, paused: false);
            Status = ShortStatus = !m.Attached ? "Waiting for SnowRunner…" : "Game found, no truck signal (menu, loading, garage)";
            return;
        }
        lastSignal = now;

        if (UnknownTruck != (m.UnknownPart is not null))
        {
            UnknownTruck = m.UnknownPart is not null;
            if (UnknownTruck) DropTruck();   // the game plays its own sound for it, so the app stays silent
        }
        if (m.TruckId != truckId)
        {
            // Truck switch: the new truck's values arrive before its name, so end the old engine silently (no stop sound).
            if (truckId != 0)
            {
                // Left running: its loops play on as a parked truck.
                if (running && !cranking && truckLoops is { } left && loadingTruck is null && s.ReplaceEngine && s.ParkedVolume > 0)
                {
                    parked.Adopt(truckId, left, Profile, engineBus, rpm, now);
                    engineBus = new();
                    truckLoops = null;
                    Truck = null;   // loads (or takes over) the new truck's loops even if it's the same model
                }
                Stop(cut: true); prevTimer = null; cranking = false;
                // Got into a truck that plays as a parked truck: its loops carry on as the driven truck's.
                if (m.Truck is { } nt && parked.TryTake(m.TruckId, nt) is { } h) { handover = h; Truck = null; }
            }
            truckId = m.TruckId;
            (lastPos, speedKmh) = (null, 0);
        }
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
        if (m.Geo is { } gm)
        {
            geo = gm;   // keeps the last good reading over odd frames
            if (lastPos is not { } lp) (lastPos, lastPosAt) = (gm.TruckPos, now);
            else if (now - lastPosAt >= 100) { speedKmh = SmoothSpeed(speedKmh, lp, gm.TruckPos, now - lastPosAt); (lastPos, lastPosAt) = (gm.TruckPos, now); }
        }
        double panTarget = 0, distTarget = 1;
        if (geo is { } g && sounds is { } snd)
        {
            var fwd = System.Numerics.Vector3.Normalize(new(g.TruckFwd.X, 0, g.TruckFwd.Z));
            var side = new System.Numerics.Vector3(-fwd.Z, 0, fwd.X);
            var ahead = EngineTable.Ahead(Truck);
            var center = g.TruckPos + fwd * (float)ahead.Center;
            var engine = g.TruckPos + fwd * (float)ahead.Engine + side * (float)snd.EngineSide;
            // Full 3D: with the camera tilted above the truck, engine and orbit center end up almost equally far away.
            var toEngine = engine - g.CamPos;
            float de = Math.Max(0.5f, toEngine.Length());
            float across = Math.Clamp(System.Numerics.Vector3.Dot(toEngine / de, g.CamRight), -1, 1);
            if (!outside) { if (s.Effects3D) panTarget = across * s.CabPan; }   // cab: only panning, while looking around
            else
            {
                camDist = (center - g.CamPos).Length();
                if (s.Effects3D)
                {
                    panTarget = across * s.PanStrength;
                    distTarget = Math.Clamp(Math.Pow(camDist / de, s.DistanceEffect), 0.5, 2);
                }
            }
        }
        pan += (panTarget - pan) * 0.3;
        distGain += (distTarget - distGain) * 0.3;

        // Other trucks with their engine running, heard from the camera.
        if (!s.ReplaceEngine || s.ParkedVolume <= 0) parked.Clear();
        else if (m.Others is { } others && geo is { } lg)
            parked.Update(others, lg.CamPos, lg.CamRight, cabMix, s, now, m.WinchedTo, running ? Math.Clamp((rpm - p.IdleRpm) / Math.Max(1, p.MaxRpm - p.IdleRpm), 0, 1) : null, loadLevel);

        // Start/stop one-shots sit at the engine too: same panning and distance as the outside loops.
        shotVoices.RemoveAll(x => x.Done);
        foreach (var sv in shotVoices) { sv.TargetPan = (float)pan; sv.TargetGain = (float)((outside ? zoomGain * distGain : 1) * Fade(sv, now)); }

        // Pause: the engine timer advances every frame and freezes in the pause menu.
        if (m.Timer is { } tmv && tmv != lastTm) { lastTm = tmv; lastTmChange = now; }
        bool paused = m.Timer is not null && now - lastTmChange > 250;
        ApplyMaster(s, m, paused);

        // Engine on/off: the timer resets to 0 on start press, when running and on stop press; it counts up while running, down otherwise.
        bool quiet = !s.ReplaceStartStop;
        float v = m.Value;
        bool haveLoops = truckLoops is not null;
        if (m.Timer is { } tm)
        {
            if (prevTimer is { } prev && Math.Abs(tm) < 0.1 && Math.Abs(prev) > 0.12)
            {
                if (prev > 0) { cranking = false; if (running) Stop(quiet); }
                else if (cranking) cranking = false;   // running now, or the start was cancelled
                else { cranking = true; if (!running && haveLoops) Start(quiet, pressed: true); }
            }
            prevTimer = tm;
            // Cancelled while cranking: counts down again after the reset, or (reset missed) longer than this truck can crank (the game's longest: 3.2 s).
            if (running && tm < (cranking ? -Math.Max(3.2, sounds?.StartDelay ?? 0) - 0.3 : -0.1)) { cranking = false; CancelStart(quiet); }
            if (v > 0.05 && tm > 0.5 && !running && haveLoops) Start(true);   // missed reset, e.g. app started with the engine running
        }
        else
        {
            if (v > 0.05 && !running && haveLoops) Start(quiet, pressed: true);
            if (v < 0.02 && running) Stop(quiet);
        }
        if (cancelStopAt >= 0 && now >= cancelStopAt) { cancelStopAt = -1; EndStartSound(); PlayStop(); }
        if (running) FollowStart(m, p, now);
        if (!s.ReplaceEngine) engineBus.Target = 0;   // engine left to the game
        else if (running && loopsAt < 0) engineBus.Target = 1;   // e.g. switched back on while running
        else if (!running) engineBus.Target = 0;   // e.g. loops handed over from a parked truck that just went off

        if (!running && m.Timer is not null)
        {
            rpm = Math.Max(200, rpm * 0.95);   // ignore the game's shutdown spike, let RPM fall while the loops fade
        }
        else
        {
            if (running && !cranking && (m.Timer ?? 99) > 3 && m.Focus && !paused && s.AutoCalibrate) Calibrate(v, Input.Throttle(), now);
            rpm = FromStart(Math.Clamp(ValueToRpm(revving ? NaturalFall(v, p, now) : v, p), 200, 9000), p, now);
        }

        double target = Math.Min(1, (m.Load ?? 0) * p.LoadGain);
        loadLevel += (target - loadLevel) * Math.Min(1, 0.015 * 3);
        SetTargets(p);
        CheckStartSound(p, now);

        if (UnknownTruck)
        {
            ShortStatus = "Unknown truck (mod?) · sound left to the game";
            Status = $"{ShortStatus} · part name read: {(m.UnknownPart is "" ? "none" : m.UnknownPart)} · value {v:F3}";
            return;
        }
        ShortStatus = $"{Truck ?? "unknown truck"} · {(running ? $"engine on · {rpm:F0} RPM" : "engine off")}" +
                      (paused ? " · paused" : "") + (m.Silent ? " · game in background" : "");
        Status = $"{Truck ?? "unknown truck"} · {(running ? "engine on" : "engine off")} · {rpm:F0} RPM (value {v:F3}) · load {m.Load ?? 0:F2} · {speedKmh:F0} km/h" +
                 $" · camera {(m.Camera == s.CabValue ? $"cab, pan {pan:+0.00;-0.00}" : $"outside, zoom {zoomFrac:P0}, {camDist:F1} m, pan {pan:+0.00;-0.00}, front/back {20 * Math.Log10(distGain):+0.0;-0.0} dB, engine {EngineTable.Ahead(Truck).Engine - EngineTable.Ahead(Truck).Center:F1} m ahead{(EngineTable.Has(Truck) ? "" : " (average)")}{(m.Geo is null ? ", no truck position read" : "")}")}{(paused ? " · PAUSED" : "")}{(m.Silent ? " · game muted" : "")}" +
                 $" · game volume {volume.Master * volume.Truck:P0} · {AudioText}{OthersText(m)}";
    }

    // Live details: the other known trucks on the map, the count of running ones and the three nearest with their distance.
    string OthersText(GameSample m)
    {
        if (m.Others is not { } o) return "";
        var run = o.Where(x => parked.RunningOf(x.Id) ?? x.Running).Select(x => (x.Truck, d: geo is { } g ? System.Numerics.Vector3.Distance(g.CamPos, x.Pos) : float.NaN, gain: parked.GainOf(x.Id))).OrderBy(x => x.d).ToList();
        if (run.Count == 0) return $" · other trucks: {o.Count}, running: none";
        string list = string.Join(", ", run.Take(3).Select(x => $"{x.Truck} {x.d:F0} m" + (x.gain is { } gn ? $" ({20 * Math.Log10(Math.Max(gn, 1e-4)):F0} dB)" : "")));
        return $" · other trucks: {o.Count}, running: {run.Count} ({list}{(run.Count > 3 ? $", +{run.Count - 3} more" : "")})";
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
        if (!inBench) { inBench = true; prevTimer = null; cranking = false; DropTruck(); parked.Clear(); }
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
        foreach (var sv in shotVoices) sv.TargetGain = (float)Fade(sv, now);
        mixer.MasterTarget = s.SoundOn ? (float)(s.Trim * volume.Master * volume.Truck) : 0;
        matchA = b.MatchA; matchB = b.MatchB; matchTogether = b.MatchTogether;
        bool matching = matchA is not null && matchB is not null;
        bool onlyStart = b.Solo == "start";             // plays the start sound up to the start delay
        bool single = matching || b.Solo is not null && !onlyStart;   // comparing loops: no start sound to wait for
        if (b.StartRequest)
        {
            b.StartRequest = false;
            if (onlyStart) Stop();   // restarts right away
            if (!running) (benchRpm, benchLoad) = (b.Rpm, b.Load);
            Start(quiet: single, pressed: !single);
            if (onlyStart) afterCranking = true;
            benchRev = afterCranking;
        }
        if (b.StopRequest) { b.StopRequest = false; Stop(quiet: false); }
        // Moving a slider up is the throttle here; otherwise the RPM slider takes over once the start sound ends.
        bool throttle = single || b.Rpm > benchRpm + 50 || b.Load > benchLoad + 0.02;
        if (running && afterCranking && runsAt < 0 && now - startedAt >= StartDelay(p) * 1000)
        {
            runsAt = now;
            if (onlyStart) CutStart(); else LoopsIn(now);
        }
        if (running) FollowStart(throttle, startVoice is null or { Done: true }, now);
        double wanted = Math.Clamp(matching ? b.MatchRpm : b.Rpm, 200, 6000);
        if (running && benchRev && runsAt >= 0)
        {
            double t2 = (now - runsAt) / 1000.0;
            if (throttle || t2 >= 3.95) { benchRev = false; Glide(now); }
            else wanted = ValueToRpm(NaturalFall(p.VIdle + (0.75 - p.VIdle) * (t2 < 0.5 ? t2 / 0.5 : (3.95 - t2) / 3.45), p, now), p);   // value as measured in the game
        }
        rpm = running ? FromStart(wanted, p, now) : Math.Max(200, rpm * 0.95);
        MatchPlaying = matching && !matchTogether ? (now / 1200 % 2 == 0 ? matchA : matchB) : null;   // 1.2 s each
        speedKmh = b.Speed;
        double target = Math.Min(1, b.Load * p.LoadGain);
        loadLevel += (target - loadLevel) * 0.045;
        solo = b.Solo;
        soloFull = b.SoloFullRange;
        SetTargets(p);
        CheckStartSound(p, now);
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
        truckLoops = null;
        mixer.SetLoops(engineBus, []);
        TruckChanged?.Invoke();
    }

    void ApplyMaster(AppSettings s, GameSample m, bool paused)
    {
        bool mute = !s.SoundOn || m.Silent || paused;   // like the game: silent in background (fullscreen/minimized) and in the pause menu
        mixer.MasterTarget = mute ? 0 : (float)(s.Trim * volume.Master * volume.Truck);
    }

    /// <summary>Speed in km/h from two positions ms apart, smoothed; a jump (recovery, teleport) is ignored.</summary>
    internal static double SmoothSpeed(double speed, System.Numerics.Vector3 from, System.Numerics.Vector3 to, long ms)
    {
        double kmh = System.Numerics.Vector3.Distance(from, to) / (ms / 1000.0) * 3.6;
        return kmh > 300 ? speed : speed + (kmh - speed) * 0.4;
    }

    internal static double ValueToRpm(double v, Profile p) =>
        v < p.VIdle ? p.IdleRpm * v / p.VIdle : p.IdleRpm + (v - p.VIdle) / (p.VMax - p.VIdle) * (p.MaxRpm - p.IdleRpm);

    // Original loops: idle → low by RPM, low → high by RPM, heavy by load; pitched by RPM; cab/outside variants crossfaded.
    void SetTargets(Profile p)
    {
        Func<string, double, double>? adjust = solo is null && (matchA is null || matchB is null) ? null : (k, gain) =>
        {
            if (solo is not null) gain = k != solo ? 0 : soloFull ? 1 : gain;
            if (matchA is not null && matchB is not null) gain = (k == matchA || k == matchB) && (matchTogether || k == MatchPlaying) ? 1 : 0;
            return gain;
        };
        truckLoops?.SetTargets(p, rpm, loadLevel, cabMix, zoomGain * distGain, pan, speedKmh, Settings.UnloadedDb, adjust);
    }

    // Pressed: a real engine start with its start sound (played by the game if quiet); else the loops come in at once.
    void Start(bool quiet, bool pressed = false)
    {
        if (running || truckLoops is null) return;
        if (cancelStopAt >= 0) { cancelStopAt = -1; EndStartSound(); }   // restarted before the cancelled start was over
        startedAt = loopsAt = Environment.TickCount64;
        if (pressed && sounds is { } set)
        {
            afterCranking = !quiet && AfterCranking(Profile);
            if (set.Shots.GetValueOrDefault("start") is { Count: > 0 } st)
            {
                var clip = st[Random.Shared.Next(st.Count)];
                if (!quiet) startVoice = PlayShot(clip);
                loopsAt += (long)(set.IdleFrom(clip) * 1000);
                holdIdle = true;
            }
            else loopsAt += (long)(set.StartDelay * 1000);
            if (afterCranking) { loopsAt = long.MaxValue; holdIdle = false; }   // in as soon as the engine runs
        }
        revTop = 0;
        engineBus.Tc = 0.4f;   // loops fade in where the start sound reaches idle (95 % after 1.2 s)
        running = true;
    }

    void Stop(bool quiet = true, bool cut = false)
    {
        if (cancelStopAt >= 0) { cancelStopAt = -1; EndStartSound(); }
        if (!running) return;
        EndStartSound();
        if (!quiet) PlayStop();
        loopsAt = runsAt = glideFrom = -1;
        holdIdle = afterCranking = revving = false;
        engineBus.Tc = cut ? 0.02f : 0.15f;
        engineBus.Target = 0;
        running = false;
    }

    /// <summary>Whether the truck's loops take over right after the cranking: profile, else shipped default, else off.</summary>
    public bool AfterCranking(Profile p) => p.EngineAfterCranking ?? (Truck is { } t ? store.DefaultProfile(t).EngineAfterCranking : null) ?? false;

    /// <summary>The truck's shipped start delay, if any.</summary>
    public double? DefaultStartDelay => Truck is { } t ? store.DefaultProfile(t).StartDelay : null;

    /// <summary>The truck's start delay in seconds: profile, else shipped default, else the game's own.</summary>
    public double StartDelay(Profile p) =>
        p.StartDelay ?? DefaultStartDelay ?? sounds?.OriginalStartDelay ?? 1;

    void PlayStop()
    {
        if (sounds?.Shots.GetValueOrDefault("stop") is { Count: > 0 } sp) PlayShot(sp[Random.Shared.Next(sp.Count)]);
    }

    // The game plays its stop sound at once; waiting for the end of the cranking sounds more natural.
    void CancelStart(bool quiet)
    {
        var start = startVoice;
        startVoice = null;   // keeps Stop from ending it
        Stop(quiet: true);
        if (quiet || start is null) return;
        startVoice = start;
        cancelStopAt = startedAt + (long)((sounds?.StartDelay ?? 1) * 1000);
    }

    void EndStartSound(int fadeMs = 250)
    {
        if (startVoice is { } v) { v.FadeMs = fadeMs; v.FadeFrom = Environment.TickCount64; }
        startVoice = null;
    }

    // Bench "only start": a hard cut at the start delay, and the engine is off again.
    void CutStart()
    {
        EndStartSound(1);
        Stop();
    }

    void LoopsIn(long now) { loopsAt = now; engineBus.Tc = 0.1f; }

    // Engine after cranking: the start sound ends once low has taken over, or the loops have been playing for a moment.
    void CheckStartSound(Profile p, long now)
    {
        if (afterCranking && runsAt >= 0 && startVoice is not null && (rpm >= p.IdleRpm + p.LowFade || now - runsAt > 500)) EndStartSound(100);
    }

    // The game revs every engine to a value of ~0.75 within 0.5 s after the start and lets it fall back to idle until ~4 s.
    // Throttle shows as input, as load (missing while parked) or, with other key bindings, as a rise after the rev's peak.
    void FollowStart(GameSample m, Profile p, long now)
    {
        float v = m.Value;
        if (runsAt < 0)
        {
            if (v > 0.05 && m.Timer is null or > 0) { runsAt = now; revLow = float.MaxValue; if (afterCranking) { LoopsIn(now); revving = true; } }
            else { FollowStart(false, false, now); return; }
        }
        long ran = now - runsAt;
        if (ran > 1000) revLow = Math.Min(revLow, v);
        bool throttle = m.Focus && Input.Throttle() > 0.1 || m.Load > 0.02 || v > revLow + 0.05;
        bool revOver = ran > 1000 && v < p.VIdle + 0.02 || ran > 6000;
        if (revving && (throttle || revOver))
        {
            revving = false;
            if (ran > 300) Glide(now);   // earlier, rpm may still be left over from the last stop
        }
        FollowStart(throttle, revOver, now);
    }

    // The game's rev falls in a straight line. A real engine drops fast, then settles: idle about 2 s after the peak.
    double NaturalFall(double v, Profile p, long now)
    {
        if (v >= revTop) { revTop = v; revTopAt = now; return v; }
        return Math.Min(v, p.VIdle + (revTop - p.VIdle) * Math.Exp(-4 * (now - revTopAt) / 2000.0));
    }

    void Glide(long now) { glideFrom = now; glideRpm = rpm; }

    void FollowStart(bool throttle, bool revOver, long now)
    {
        if (throttle && !afterCranking)
        {
            EndStartSound();
            if (loopsAt > now) LoopsIn(now);
        }
        if (holdIdle && (throttle || revOver)) { holdIdle = false; Glide(now); }
        if (loopsAt >= 0 && now >= loopsAt) { loopsAt = -1; engineBus.Target = 1; }
    }

    // Idle RPM while held, then a short glide to the real RPM.
    double FromStart(double real, Profile p, long now)
    {
        if (!running || !holdIdle && glideFrom < 0) return real;
        if (holdIdle) return p.IdleRpm;
        double f = (now - glideFrom) / 300.0;
        if (f < 1) return glideRpm + (real - glideRpm) * f;
        glideFrom = -1;
        return real;
    }

    static double Fade(Voice v, long now) => v.FadeFrom < 0 ? 1 : Math.Cos(Math.Clamp((now - v.FadeFrom) / (double)v.FadeMs, 0, 1) * Math.PI / 2);

    // Starts at the current pan/distance; Tick keeps it updated while it plays.
    Voice PlayShot(Clip clip)
    {
        float g = (float)(cabMix < 0.5 ? zoomGain * distGain : 1);
        var v = new Voice(clip, false, null) { TargetGain = g, Gain = g, TargetPan = (float)pan, Pan = (float)pan };
        shotVoices.Add(v);
        mixer.Add(v);
        return v;
    }

    void SwitchTruck(string truck)
    {
        Stop(cut: true);
        loadingTruck = truck;
        Truck = truck;
        Profile = store.LoadProfile(truck);
        calHist.Clear();
        geo = null;   // not the previous truck's position
        truckLoops = null;
        mixer.SetLoops(engineBus, []);
        if (handover is { } h && h.loops.Truck == truck)
        {
            engineBus = h.bus;
            truckLoops = h.loops;
            loadingTruck = null;
        }
        handover = null;
        TruckChanged?.Invoke();
        if (truckLoops is null) LoadLoops(truck);
    }

    /// <summary>Loads the truck's loops again (e.g. after toggling repairs) without stopping the engine.</summary>
    public void ReloadLoops() { if (Truck is { } t && loadingTruck is null) { loadingTruck = t; LoadLoops(t); } }

    /// <summary>Loops of the current truck that play repaired.</summary>
    public IReadOnlySet<string> RepairedLoops => truckLoops?.Repaired ?? new HashSet<string>();
    /// <summary>Loop anchors the current truck has (idle, low, high, heavy).</summary>
    public IReadOnlyCollection<string> Loops => (IReadOnlyCollection<string>?)truckLoops?.Loops.Keys ?? [];

    void LoadLoops(string truck)
    {
        var paks = reader.PaksDir ?? Steam.FindPaksDir();   // the test bench also works without the game
        if (paks is null) return;
        bool repair = Profile.RepairLoops;
        var bus = engineBus;
        Task.Run(() =>
        {
            var tl = TruckLoops.Load(paks, truck, originalPak(), repair ? store.Repairs(truck) : null, bus);
            if (loadingTruck != truck || bus != engineBus) return;   // switched again meanwhile
            mixer.SetLoops(bus, tl.Voices);
            truckLoops = tl;
            loadingTruck = null;
            TruckChanged?.Invoke();   // shows the game's start delay, known only now
        });
    }

    // 3 s of steady idle set the value at idle, 1.5 s of full throttle the value at max (not for trucks in the dial table).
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
        else if (phase == "full" && !DialTable.Has(Truck) && top >= Profile.MinVMax && (!p.CalMax || top > p.VMax + 0.005)) { p.VMax = Math.Round(top, 3); p.CalMax = true; changed = true; }
        if (changed) { SaveProfile(); TruckChanged?.Invoke(); }
    }

    public void Dispose()
    {
        stop = true;
        thread.Join(500);
        Audio.Dispose();
    }
}
