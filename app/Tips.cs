namespace SnowRunnerRpmSound;

/// <summary>Hover texts: the sound settings' texts, shared by expert mode and test bench, and the wrapping.</summary>
static class Tips
{
    public const string
        IdleRpm = "RPM the tachometer shows at idle. Known for most trucks; else read it off the needle in the cab.",
        MaxRpm = "RPM the tachometer shows at full throttle. Known for most trucks; else read it off the needle. Short spikes can go higher.",
        LowBase = "RPM at which the \"low\" loop plays at its original pitch. Above it the loop is pitched up, below it down. Raising this value lowers the pitch.",
        HighBase = "RPM at which the \"high\" loop plays at its original pitch. Raising this value lowers the pitch.",
        HeavyBase = "RPM at which the \"heavy\" loop plays at its original pitch. Same as low base RPM until changed.",
        LowFade = "How many RPM above idle the \"idle\" loop takes to blend into \"low\". Higher = softer change when revving up and when falling back to idle.",
        HighFrom = "Where the \"low\" loop starts blending into \"high\": RPM, or km/h with \"High loop: By speed\".",
        HighTo = "Where the blend is done and only \"high\" is left: RPM, or km/h with \"High loop: By speed\".",
        HeavyVolume = "Loudness of the straining \"heavy\" loop at full engine load (climbing, mud).",
        LoadGain = "How early \"heavy\" and full volume come in with engine load. Higher = sooner and louder.",
        PitchStrength = "How much the pitch follows the RPM. 0 = never, 1 = fully. Lower sounds more natural with the game's loops.",
        Crossfade = "How smoothly the loops follow RPM changes. Higher = softer, but slightly delayed.",
        HighMode = "Off: \"high\" never plays and \"low\" covers the whole RPM range, for trucks whose high loop doesn't fit. " +
                   "By RPM: \"high\" blends in as the engine revs up. By speed: it blends in with the driving speed, for high loops with driving noise; its pitch still follows the RPM.",
        AfterCranking = "On: the start sound ends when the engine catches, and the engine loops play the rev that follows. Off: the start sound plays to its end. For trucks with a dull start sound.",
        StartDelay = "Time from pressing start until the engine runs. Best when the engine catches in the start sound. Written into the game file: the game needs \"Apply changes\" (basic mode).";

    public static ToolTip New() => new() { AutoPopDelay = 30_000, InitialDelay = 400, ReshowDelay = 200 };

    /// <summary>Sets a hover text, wrapped to readable lines (WinForms tooltips don't wrap by themselves).</summary>
    public static void Set(ToolTip tips, Control c, string text)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + word.Length > 70) { lines.Add(line); line = ""; }
            line = line.Length == 0 ? word : line + " " + word;
        }
        lines.Add(line);
        tips.SetToolTip(c, string.Join('\n', lines));
    }
}
