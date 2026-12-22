using System.Text.Json;
using System.Text.Json.Nodes;

namespace SnowRunnerRpmSound;

/// <summary>Per-truck settings.</summary>
sealed class Profile
{
    public double VIdle { get; set; } = 0.150;
    public double VMax { get; set; } = 0.887;
    /// <summary>A full-throttle value below this isn't the maximum: some trucks (Chevrolet CK1500: 0.36) rev low while parked; driving gives 0.8 and more.</summary>
    public const double MinVMax = 0.7;
    public double MaxRpm { get; set; } = 2600;
    public double IdleRpm { get; set; } = 650;
    /// <summary>RPM above idle over which the idle loop blends into low.</summary>
    public double LowFade { get; set; } = 250;
    public double HiFrom { get; set; } = 1400;
    public double HiTo { get; set; } = 1900;
    public double BaseLow { get; set; } = 1200;
    public double BaseHigh { get; set; } = 1800;
    /// <summary>Base RPM of the heavy loop; null = same as <see cref="BaseLow"/>.</summary>
    public double? BaseHeavy { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double HeavyBase => BaseHeavy ?? BaseLow;
    /// <summary>The start sound ends at the start delay and the loops play the game's start rev; null = shipped default, else off.</summary>
    public bool? EngineAfterCranking { get; set; }
    /// <summary>Seconds of cranking with <see cref="EngineAfterCranking"/>, written into the game file; null = shipped default, else the game's own.</summary>
    public double? StartDelay { get; set; }
    /// <summary>Off: the "high" loop never plays, "low" covers the whole RPM range (for trucks whose high loop doesn't fit).</summary>
    public bool UseHigh { get; set; } = true;
    /// <summary>"High" blends in by driving speed (km/h) instead of RPM, e.g. when it holds driving noise that doesn't fit a slow truck.</summary>
    public bool HighBySpeed { get; set; }
    public double HiFromKmh { get; set; } = 20;
    public double HiToKmh { get; set; } = 40;
    public double PitchStr { get; set; } = 0.5;
    public double HeavyVol { get; set; } = 0.4;
    public double LoadGain { get; set; } = 1.5;
    public double Smooth { get; set; } = 40;
    public bool CalIdle { get; set; }
    public bool CalMax { get; set; }
    /// <summary>Applies the shipped repair recipes to this truck's loops (where one exists).</summary>
    public bool RepairLoops { get; set; } = true;
}

/// <summary>Global app settings.</summary>
sealed class AppSettings
{
    public bool SoundOn { get; set; } = true;
    public double Trim { get; set; } = 0.25;
    public int CabValue { get; set; } = 6;
    public bool AutoCalibrate { get; set; } = true;
    public bool ShowExpert { get; set; }
    /// <summary>The own-responsibility notice was accepted (asked once at first start).</summary>
    public bool DisclaimerAccepted { get; set; }
    public bool CheckUpdates { get; set; } = true;
    /// <summary>Audio queued ahead of playback, in ms; more survives CPU hiccups (crackle), less reacts faster. Read at start.</summary>
    public int AudioBufferMs { get; set; } = 50;
    /// <summary>Dark window; null follows the Windows setting.</summary>
    public bool? DarkMode { get; set; }

    /// <summary>Replace: the game's sound is muted and this app plays its own. Mute: the game's sound is muted, nothing replaces it.</summary>
    public bool ReplaceEngine { get; set; } = true;
    public bool ReplaceStartStop { get; set; } = true;
    public bool MuteRev { get; set; } = true;
    public bool MuteAcc { get; set; } = true;
    /// <summary>Panning, front/back distance and zoom attenuation for the replaced sounds (the game's remaining truck sounds have none).</summary>
    public bool Effects3D { get; set; } = true;

    public GameMute WantedMute =>
        (ReplaceEngine ? GameMute.Engine : 0) | (ReplaceStartStop ? GameMute.StartStop : 0) | (MuteRev ? GameMute.Rev : 0) | (MuteAcc ? GameMute.Acc : 0);
    /// <summary>Low and high loops get this much quieter (dB) above idle without load; 0 = off.</summary>
    public double UnloadedDb { get; set; } = 4;
    /// <summary>Outside view: volume drop from fully zoomed in to fully zoomed out, in dB (0 = off).</summary>
    public double ZoomAttenuationDb { get; set; } = 6;
    /// <summary>Outside view: how far the engine pans left/right (0 = off, 1 = full).</summary>
    public double PanStrength { get; set; } = 0.6;
    /// <summary>Cab view: how far the own engine pans while looking around (0 = off, 1 = full).</summary>
    public double CabPan { get; set; } = 0.2;
    /// <summary>Cab view: how far other trucks pan.</summary>
    public double ParkedCabPan { get; set; } = 0.4;
    /// <summary>Outside view: front/back distance effect (0 = off, 1 = 6 dB per distance doubling).</summary>
    public double DistanceEffect { get; set; } = 1;
    /// <summary>Engine sound of the other trucks with their engine running, quieter with distance.</summary>
    public double ParkedVolume { get; set; } = 1;
    /// <summary>Other trucks are heard up to this distance in m, fading out over the last 30 %.</summary>
    public double ParkedMaxDistance { get; set; } = 150;
    /// <summary>Other trucks in cab view: volume change in dB.</summary>
    public double ParkedCabDb { get; set; } = -8;
    public double ZoomIn { get; set; } = 1.2868;
    public double ZoomOut { get; set; } = 1.3581;
}

/// <summary>Settings and profiles in %LOCALAPPDATA%\SnowRunnerRpmSound.</summary>
sealed class Store
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    public string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnowRunnerRpmSound");
    string ProfileDir => Path.Combine(Dir, "profiles");
    string SettingsFile => Path.Combine(Dir, "settings.json");
    public AppSettings Settings { get; }

    public Store()
    {
        Directory.CreateDirectory(ProfileDir);
        Settings = Read<AppSettings>(SettingsFile) ?? new();
        CleanProfiles();
    }

    // null if an entry can't be read
    static Profile? Overlay(Profile below, JsonObject own)
    {
        var all = JsonSerializer.SerializeToNode(below, Json)!.AsObject();
        foreach (var (key, value) in own) all[key] = value?.DeepClone();
        try { return all.Deserialize<Profile>(Json); }
        catch (JsonException) { return null; }
    }

    // Removes entries this version doesn't know, e.g. settings an update dropped or renamed.
    void CleanProfiles()
    {
        var known = JsonSerializer.SerializeToNode(new Profile(), Json)!.AsObject();
        foreach (var file in Directory.GetFiles(ProfileDir, "*.json"))
        {
            if (Read<JsonObject>(file) is not { } json) continue;
            var obsolete = json.Select(e => e.Key).Where(k => !known.ContainsKey(k)).ToList();
            foreach (var k in obsolete) json.Remove(k);
            if (obsolete.Count > 0) Write(file, json);
        }
    }

    public void SaveSettings() => Write(SettingsFile, Settings);

    /// <summary>The user's profile; entries it doesn't have come from the truck's shipped defaults.</summary>
    public Profile LoadProfile(string truck)
    {
        var d = DefaultProfile(truck);
        return Read<JsonObject>(Path.Combine(ProfileDir, truck + ".json")) is { } own ? Overlay(d, own) ?? d : d;
    }

    /// <summary>Tested values shipped with the app (truckdefaults\&lt;truck&gt;.json, only what differs), on top of <see cref="DialTable.Defaults"/>.</summary>
    public Profile DefaultProfile(string truck)
    {
        var d = DialTable.Defaults(truck);
        return Read<JsonObject>(Path.Combine(AppContext.BaseDirectory, "truckdefaults", truck + ".json")) is { } shipped ? Overlay(d, shipped) ?? d : d;
    }

    SortedDictionary<string, double> lastDelays = [];

    /// <summary>The start delays "Apply changes" should write: trucks with EngineAfterCranking and a delay of their own (profile, else shipped default).</summary>
    public SortedDictionary<string, double> WantedStartDelays()
    {
        var res = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (!Settings.ReplaceStartStop) return res;
        try
        {
            var trucks = new[] { Path.Combine(AppContext.BaseDirectory, "truckdefaults"), ProfileDir }.Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*.json")).Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).Distinct();
            foreach (var truck in trucks)
            {
                var d = DefaultProfile(truck);
                var p = Read<Profile>(Path.Combine(ProfileDir, truck + ".json")) ?? d;
                if ((p.EngineAfterCranking ?? d.EngineAfterCranking) == true && (p.StartDelay ?? d.StartDelay) is { } s) res[truck] = Math.Clamp(s, 0.1, 5);
            }
        }
        catch (IOException) { return lastDelays; }   // a profile is just being saved
        return lastDelays = res;
    }

    /// <summary>Shipped repair recipes per loop ("low", "heavy_2d", …) from truckdefaults\&lt;truck&gt;.json.</summary>
    public Dictionary<string, LoopRepair> Repairs(string truck)
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "truckdefaults", truck + ".json");
            if (!File.Exists(file)) return [];
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))?["repairs"];
            return node?.Deserialize<Dictionary<string, LoopRepair>>(Json) ?? [];
        }
        catch (JsonException) { return []; }
    }

    public void SaveProfile(string truck, Profile p) => Write(Path.Combine(ProfileDir, truck + ".json"), p);

    static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : null; }
        catch (JsonException) { return null; }
    }

    static void Write<T>(string file, T value)
    {
        try { File.WriteAllText(file, JsonSerializer.Serialize(value, Json)); }
        catch (IOException) { }   // e.g. file briefly locked; next change saves again
    }
}
