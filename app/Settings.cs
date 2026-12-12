using System.Text.Json;

namespace SnowRunnerRpmSound;

/// <summary>Per-truck settings; same JSON keys as the RPM tester's profiles.</summary>
sealed class Profile
{
    public double VIdle { get; set; } = 0.150;
    public double VMax { get; set; } = 0.887;
    public double MaxRpm { get; set; } = 2600;
    public double IdleRpm { get; set; } = 650;
    public double HiFrom { get; set; } = 1400;
    public double HiTo { get; set; } = 1900;
    public double BaseRpm { get; set; } = 1200;
    public double BaseHigh { get; set; } = 1800;
    /// <summary>Base RPM of the heavy loop; null = same as <see cref="BaseRpm"/>.</summary>
    public double? BaseHeavy { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double HeavyBase => BaseHeavy ?? BaseRpm;
    public bool PitchOrig { get; set; } = true;
    /// <summary>Off: the "high" loop never plays, "low" covers the whole RPM range (for trucks whose high loop doesn't fit).</summary>
    public bool UseHigh { get; set; } = true;
    public double PitchStr { get; set; } = 0.5;
    public double HeavyVol { get; set; } = 0.4;
    public double LoadGain { get; set; } = 1.5;
    public double Smooth { get; set; } = 40;
    public bool CalIdle { get; set; }
    public bool CalMax { get; set; }
    /// <summary>Camera orbit center minus the truck position we read, along the truck's heading (m); learned by circling the parked truck.</summary>
    public double? OrbitOffset { get; set; }
    /// <summary>Applies the shipped repair recipes to this truck's loops (where one exists).</summary>
    public bool RepairLoops { get; set; } = true;
}

/// <summary>Global app settings.</summary>
sealed class AppSettings
{
    public bool SoundOn { get; set; } = true;
    public double Trim { get; set; } = 0.3;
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
    /// <summary>Outside view: volume drop from fully zoomed in to fully zoomed out, in dB (0 = off).</summary>
    public double ZoomAttenuationDb { get; set; } = 6;
    /// <summary>Outside view: how far the engine pans left/right (0 = off, 1 = full).</summary>
    public double PanStrength { get; set; } = 0.6;
    /// <summary>Outside view: front/back distance effect (0 = off, 1 = 6 dB per distance doubling).</summary>
    public double DistanceEffect { get; set; } = 1;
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
    }

    public void SaveSettings() => Write(SettingsFile, Settings);

    /// <summary>The user's profile; a truck without one starts from its shipped defaults.</summary>
    public Profile LoadProfile(string truck) => Read<Profile>(Path.Combine(ProfileDir, truck + ".json")) ?? DefaultProfile(truck);

    /// <summary>Tested values shipped with the app (truckdefaults\&lt;truck&gt;.json, only what differs), else the general defaults.</summary>
    public Profile DefaultProfile(string truck) => Read<Profile>(Path.Combine(AppContext.BaseDirectory, "truckdefaults", truck + ".json")) ?? new();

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
