namespace SnowRunnerRpmSound;

/// <summary>The "own responsibility" notice: accepted once at first start, readable again from Help and the tray.</summary>
static class Disclaimer
{
    public const string Text =
        "SnowRunner RPM Sound is an unofficial fan project. It is not affiliated with or endorsed by Saber Interactive or Focus Entertainment.\n\n" +
        "While SnowRunner runs, this tool reads the game's memory (read-only). If you choose so, it also changes the game file initial.pak " +
        "(a backup is kept).\n\n" +
        "SnowRunner's end user licence agreement (Focus Entertainment, Article 3) prohibits third-party software that interacts with the game, " +
        "and modifying the game, without Focus Entertainment's prior written consent. Using this tool may therefore breach the licence " +
        "agreement, and Focus Entertainment may terminate your licence.\n\n" +
        "You use this tool entirely at your own responsibility and risk. It is provided \"as is\", without warranty of any kind. " +
        "The authors are not liable for any damage or loss, including consequences for your game, saves or licence.";

    /// <summary>Asks once; false means the user declined and the app should quit.</summary>
    public static bool EnsureAccepted(Store store)
    {
        if (store.Settings.DisclaimerAccepted) return true;
        var answer = MessageBox.Show(Text + "\n\nDo you accept this and want to use the tool?", "SnowRunner RPM Sound: please read",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return false;
        store.Settings.DisclaimerAccepted = true;
        store.SaveSettings();
        return true;
    }

    public static void Show(IWin32Window? owner) =>
        MessageBox.Show(owner, Text, "SnowRunner RPM Sound: disclaimer", MessageBoxButtons.OK, MessageBoxIcon.Information);
}

/// <summary>Help → About: app version and the SnowRunner version it was tested with.</summary>
static class About
{
    public static void Show(IWin32Window? owner)
    {
        var version = Application.ProductVersion.Split('+')[0];   // drop the build metadata the SDK appends
        var tested = GameVersion.TestedVersion(Path.Combine(AppContext.BaseDirectory, "pointers")) ?? "unknown";
        MessageBox.Show(owner,
            $"SnowRunner RPM Sound {version}\n\n" +
            "Plays SnowRunner's own engine sounds by RPM, with optional 3D effects outside the cab.\n\n" +
            $"Tested with SnowRunner {tested} (Steam).\n\n" +
            "Unofficial fan project, not affiliated with or endorsed by Saber Interactive or Focus Entertainment. See Help → Disclaimer.",
            "About SnowRunner RPM Sound", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}
