using System.Numerics;

namespace SnowRunnerRpmSound;

/// <summary>
/// Engine sound of the other trucks on the map (parked, winched or following on remote): start, loops by their own value, load and profile,
/// stop; quieter with distance. Their sounds are loaded while they are in range, also with the engine off, so a remote start is on time.
/// </summary>
sealed class ParkedTrucks(Mixer mixer, Store store, Func<string?> paksDir, Func<string?> originalPak)
{
    const double RefDistance = 8;   // m; as loud as the driven truck from the outside camera, 6 dB less per doubling

    sealed class Parked(string truck, Profile profile, EngineBus? bus = null)
    {
        public readonly string Truck = truck;
        public readonly Profile Profile = profile;
        public readonly EngineBus Bus = bus ?? new() { Tc = 0.3f };
        public volatile TruckLoops? Loops;
        public volatile bool Gone;
        public long LastNear, LastSeen;
        public double Gain, Load, Rpm, Speed;
        public Vector3? PrevPos;
        public long PrevPosAt;
        public bool Running, Cranking, Catching;   // Catching: between the second reset and the timer counting up
        public Voice? StartShot;
        public float? PrevTimer;
        public long LoopsAt = -1;              // after a start: the loops come in here, where the start sound reaches idle
        public long HoldUntil = -1;            // after a start: idle RPM until the game's start rev is over
        public readonly List<Voice> Shots = [];
    }

    readonly Dictionary<long, Parked> trucks = [];

    /// <summary>Gain of a truck whose loops play, else null (for the live details).</summary>
    public double? GainOf(long id) => trucks.TryGetValue(id, out var t) && t.Loops is not null && t.Bus.Target > 0 ? t.Gain : null;

    /// <summary>The truck just left with its engine running: its playing loops go on as a parked truck.</summary>
    public void Adopt(long id, TruckLoops loops, Profile profile, EngineBus bus, double rpm, long now)
    {
        if (trucks.TryGetValue(id, out var old)) Drop(id, old);
        bus.Tc = 0.3f;
        bus.Target = 1;
        trucks[id] = new(loops.Truck, profile, bus) { Loops = loops, LastNear = now, LastSeen = now, Running = true, LoopsAt = now, Rpm = rpm };
    }

    /// <summary>The truck just got into, if its loops play: loops and envelope, handed over without a break.</summary>
    public (TruckLoops loops, EngineBus bus)? TryTake(long id, string truck)
    {
        if (!trucks.TryGetValue(id, out var t) || t.Loops is not { } l || t.Truck != truck || !t.Running || t.Bus.Target <= 0) return null;
        trucks.Remove(id);
        t.Bus.Tc = 0.15f;
        return (l, t.Bus);
    }

    /// <summary>Per tick: listener and its right axis in world coordinates; cabMix 1 = cab view. Towed: the truck the driven one is winched to,
    /// lead: the driven engine's position between idle and max RPM (0 … 1), null while it's off.</summary>
    public void Update(IReadOnlyList<OtherTruck> others, Vector3 listener, Vector3 right, double cabMix, AppSettings s, long now, long towed = 0, double? lead = null)
    {
        double max = Math.Max(10, s.ParkedMaxDistance);
        foreach (var o in others)
        {
            var flat = new Vector3(o.Fwd.X, 0, o.Fwd.Z);
            var engine = o.Pos + (flat.LengthSquared() > 0.01f ? Vector3.Normalize(flat) : Vector3.Zero) * (float)EngineTable.Ahead(o.Truck).Engine;
            var to = engine - listener;
            double d = Math.Max(1, to.Length());
            bool known = trucks.TryGetValue(o.Id, out var t);
            bool near = d < max + (known ? 10 : 0);   // a little hysteresis at the edge
            if (!known)
            {
                if (!near) continue;
                var prof = store.LoadProfile(o.Truck);
                trucks[o.Id] = t = new(o.Truck, prof) { Running = o.Running, LoopsAt = o.Running ? now : -1, Rpm = prof.IdleRpm };
                Load(t);
            }
            t!.LastSeen = now;
            if (t.PrevPos is not { } lp) (t.PrevPos, t.PrevPosAt) = (o.Pos, now);
            else if (now - t.PrevPosAt >= 100) { t.Speed = EngineController.SmoothSpeed(t.Speed, lp, o.Pos, now - t.PrevPosAt); (t.PrevPos, t.PrevPosAt) = (o.Pos, now); }
            if (near) t.LastNear = now;
            // Fades out over the last 30 % before the max distance, so trucks don't drop out suddenly.
            double edge = Math.Clamp((max - d) / (0.3 * max), 0, 1);
            double cab = 1 + (Math.Pow(10, s.ParkedCabDb / 20) - 1) * cabMix;
            t.Gain = Math.Min(1, RefDistance / d) * Math.Sin(edge * Math.PI / 2) * cab * s.ParkedVolume;
            double pan = s.Effects3D ? Math.Clamp(Vector3.Dot(to / (float)d, right), -1, 1) * (s.PanStrength + (s.ParkedCabPan - s.PanStrength) * cabMix) : 0;   // less in the cab

            // Start and stop, as for the driven truck: the timer resets to 0 on start press (then counts down while cranking),
            // when the engine runs (then counts up) and on stop press.
            if (o.Timer is { } tm)
            {
                if (t.PrevTimer is { } prev && Math.Abs(tm) < 0.1 && prev < -0.12 && !t.Running)
                {
                    if (t.Cranking) { t.Cranking = false; t.Catching = true; }   // the second reset: it runs now, or stalls
                    else { t.Cranking = true; Started(t, pan, now); }
                }
                // Start cancelled: cranking longer than any truck does (the game's longest: 3.2 s), as for the driven truck.
                if (t.Cranking && tm < -Math.Max(3.2, t.Loops?.Sounds.StartDelay ?? 0) - 0.3) { t.Cranking = false; Stalled(t, false, pan, now); }
                // Stalled, e.g. no fuel: after the second reset the timer counts down again and the value jumps as on a stop press.
                if (t.Catching && !o.Running && tm < -0.1) { t.Catching = false; Stalled(t, d < max, pan, now); }
                if (o.Running) t.Catching = false;
            }
            t.PrevTimer = o.Timer;
            if (!t.Running && o.Running && t.LoopsAt < 0) t.LoopsAt = now;   // start missed (e.g. still loading)
            if (t.Running && !o.Running)
            {
                if (d < max) PlayShot(t, "stop", pan);
                t.LoopsAt = t.HoldUntil = -1;
            }
            t.Running = o.Running;

            t.Bus.Target = t.Running && t.LoopsAt >= 0 && now >= t.LoopsAt && near ? 1 : 0;
            double v = o.Value;
            if (t.HoldUntil >= 0 && (now > t.HoldUntil || now > t.LoopsAt + 1000 && v < t.Profile.VIdle + 0.02)) t.HoldUntil = -1;
            // Off: the game jumps the value to ~1 at the stop press and lets it fall over 2 s; the RPM falls on its own while the loops fade.
            // Towed with its engine on: the game keeps it at idle, so it follows the driven engine within its own RPM range.
            // Only while its own value is at idle, so a truck someone else drives (co-op) keeps its own revs.
            bool follows = o.Id == towed && lead is not null && v <= t.Profile.VIdle + 0.02;
            t.Rpm = !t.Running ? Math.Max(200, t.Rpm * 0.95)
                  : t.HoldUntil >= 0 ? t.Profile.IdleRpm
                  : follows ? t.Profile.IdleRpm + lead!.Value * (t.Profile.MaxRpm - t.Profile.IdleRpm)
                  : Math.Clamp(EngineController.ValueToRpm(v, t.Profile), 200, 9000);
            double rpm = t.Rpm;
            t.Load += (Math.Min(1, (o.Load ?? 0) * t.Profile.LoadGain) - t.Load) * 0.045;
            t.Loops?.SetTargets(t.Profile, rpm, t.Load, 0, t.Gain, pan, t.Speed);
            t.Shots.RemoveAll(x => x.Done);
            foreach (var sv in t.Shots)
            {
                double fade = sv.FadeFrom < 0 ? 1 : Math.Cos(Math.Clamp((now - sv.FadeFrom) / (double)sv.FadeMs, 0, 1) * Math.PI / 2);
                sv.TargetGain = (float)(t.Gain * fade); sv.TargetPan = (float)pan;
            }
        }
        // Gone from the list (or now driven): fade out and drop after a second; out of range: drop after 10 s.
        foreach (var (id, t) in trucks.ToList())
        {
            if (now - t.LastSeen > 0) t.Bus.Target = 0;
            if (now - t.LastSeen > 1000 || now - t.LastNear > 10_000) Drop(id, t);
        }
    }

    /// <summary>Silences and frees all of them (menu, test bench, setting off).</summary>
    public void Clear()
    {
        foreach (var (id, t) in trucks.ToList()) Drop(id, t);
    }

    // Start press: the start sound, the loops from where it reaches idle, idle RPM over the game's start rev (the start sound has its own).
    void Started(Parked t, double pan, long now)
    {
        if (t.Loops is not { } l) return;
        var clip = PlayShot(t, "start", pan);
        t.StartShot = clip is null ? null : t.Shots[^1];
        t.LoopsAt = now + (long)((clip is null ? l.Sounds.StartDelay : l.Sounds.IdleFrom(clip)) * 1000);
        t.HoldUntil = t.LoopsAt + 6000;
    }

    // A start that didn't catch: the start sound ends where the cranking does, with the stop sound for a stall, and no loops.
    void Stalled(Parked t, bool stopSound, double pan, long now)
    {
        if (t.StartShot is { } v) { v.FadeMs = 150; v.FadeFrom = now; }
        t.StartShot = null;
        t.LoopsAt = t.HoldUntil = -1;
        if (stopSound) PlayShot(t, "stop", pan);
    }

    Clip? PlayShot(Parked t, string kind, double pan)
    {
        if (t.Loops?.Sounds.Shots.GetValueOrDefault(kind) is not { Count: > 0 } sp) return null;
        var clip = sp[Random.Shared.Next(sp.Count)];
        float g = (float)t.Gain, p = (float)pan;
        var v = new Voice(clip, false, null) { TargetGain = g, Gain = g, TargetPan = p, Pan = p };
        t.Shots.Add(v);
        mixer.Add(v);
        return clip;
    }

    void Drop(long id, Parked t)
    {
        t.Gone = true;
        t.Bus.Target = 0;
        mixer.SetLoops(t.Bus, []);
        trucks.Remove(id);
    }

    void Load(Parked t)
    {
        if (paksDir() is not { } paks) return;
        var repairs = t.Profile.RepairLoops ? store.Repairs(t.Truck) : null;
        Task.Run(() =>
        {
            var tl = TruckLoops.Load(paks, t.Truck, originalPak(), repairs, t.Bus);
            if (t.Gone) return;
            mixer.SetLoops(t.Bus, tl.Voices);
            t.Loops = tl;
            if (t.Gone) mixer.SetLoops(t.Bus, []);   // dropped while adding
        });
    }
}
