namespace SnowRunnerRpmSound;

/// <summary>One truck's engine loops (outside and cab voice per anchor) on an engine envelope, with the sounds they came from.</summary>
sealed class TruckLoops
{
    public static readonly string[] Anchors = ["idle", "low", "high", "heavy"];

    public readonly string Truck;
    public readonly TruckSoundSet Sounds;
    /// <summary>Loops that play repaired.</summary>
    public readonly IReadOnlySet<string> Repaired;
    public readonly Dictionary<string, (Voice? outside, Voice? cab)> Loops = [];

    TruckLoops(string truck, TruckSoundSet sounds, IReadOnlySet<string> repaired, EngineBus bus)
    {
        Truck = truck;
        Sounds = sounds;
        Repaired = repaired;
        foreach (var a in Anchors)
        {
            Voice? o = sounds.Loops.TryGetValue(a, out var co) ? new Voice(co, true, bus) : null;
            Voice? c = sounds.Loops.TryGetValue(a + "_2d", out var cc) ? new Voice(cc, true, bus) : null;
            if (o is not null || c is not null) Loops[a] = (o, c);
        }
    }

    public IEnumerable<Voice> Voices => Loops.Values.SelectMany(x => new[] { x.outside, x.cab }).OfType<Voice>();

    /// <summary>Loads the truck's sounds and applies the repairs made for exactly these files; slow, so not on the game thread.</summary>
    public static TruckLoops Load(string paks, string truck, string? originalPak, IReadOnlyDictionary<string, LoopRepair>? repairs, EngineBus bus)
    {
        var set = Paks.LoadSounds(paks, truck, originalPak);
        var repaired = new HashSet<string>();
        foreach (var (k, r) in repairs ?? new Dictionary<string, LoopRepair>())
            if (set.Loops.TryGetValue(k, out var clip) && set.LoopCrc.GetValueOrDefault(k) == r.Crc)
            {
                set.Loops[k] = LoopRepairs.Apply(clip, r);
                repaired.Add(k);
            }
        return new(truck, set, repaired, bus);
    }

    /// <summary>Idle → low by RPM, low → high by RPM or speed, heavy by load; pitched by RPM; cab/outside crossfaded, both panned. Adjust may change a loop's gain (test bench).</summary>
    public void SetTargets(Profile p, double rpm, double load, double cabMix, double outsideGain, double pan, double speedKmh, double unloadedDb = 0, Func<string, double, double>? adjust = null)
    {
        static double Clamp(double x) => Math.Clamp(x, 0, 1);
        double toLow = Clamp((rpm - p.IdleRpm) / Math.Max(1, p.LowFade)), toHigh = !p.UseHigh ? 0
            : p.HighBySpeed ? Clamp((speedKmh - p.HiFromKmh) / Math.Max(1, p.HiToKmh - p.HiFromKmh))
            : Clamp((rpm - p.HiFrom) / Math.Max(1, p.HiTo - p.HiFrom));
        double run = Math.Sin(toLow * Math.PI / 2);
        // Quieter without load, growing with RPM so idle and the idle → low change keep their level.
        double eased = Math.Pow(10, -unloadedDb * toLow * (1 - Clamp(load)) / 20);
        void Set(string k, double gain, double reference)
        {
            if (!Loops.TryGetValue(k, out var pair)) return;
            if (adjust is not null) gain = adjust(k, gain);
            double c = pair.cab is not null && pair.outside is not null ? cabMix : pair.cab is not null ? 1 : 0;
            float r = (float)Math.Pow(rpm / reference, p.PitchStr);
            if (pair.outside is { } o) { o.TargetGain = (float)(Clamp(gain) * Math.Cos(c * Math.PI / 2) * outsideGain); o.TargetRate = r; o.TargetPan = (float)pan; }
            if (pair.cab is { } cv) { cv.TargetGain = (float)(Clamp(gain) * Math.Sin(c * Math.PI / 2)); cv.TargetRate = r; cv.TargetPan = (float)pan; }
        }
        Set("idle", Math.Cos(toLow * Math.PI / 2), p.IdleRpm);
        Set("low", run * Math.Cos(toHigh * Math.PI / 2) * eased, p.BaseLow);
        Set("high", run * Math.Sin(toHigh * Math.PI / 2) * eased, p.BaseHigh);
        Set("heavy", run * p.HeavyVol * load, p.HeavyBase);
    }
}
