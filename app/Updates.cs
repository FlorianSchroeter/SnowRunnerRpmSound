using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace SnowRunnerRpmSound;

/// <summary>A newer release on GitHub: version, notes and the asset URLs (zip, its SHA-256, the SnowRunner exe it was tested with).</summary>
sealed record UpdateInfo(Version Version, string Tag, string Notes, string PageUrl, string? ZipUrl, string? ShaUrl, string? GameVersionUrl);

/// <summary>Looks for a newer release on GitHub at start and once a day. Only notifies; installing is <see cref="UpdateInstaller"/>, started by the user.</summary>
sealed class UpdateChecker : IDisposable
{
    const string Repo = "FlorianSchroeter/SnowRunnerRpmSound";
    public const string ReleasesPage = $"https://github.com/{Repo}/releases";
    static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    public static Version Current { get; } = Version.Parse(Application.ProductVersion.Split('+')[0]);   // before Http: static initializers run in order
    internal static readonly HttpClient Http = CreateClient();
    readonly Store store;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 60_000 };
    DateTime nextCheck = DateTime.MinValue;
    string? supportedHash;   // SHA-256 of the SnowRunner.exe the latest release was tested with, read once per release
    Task? running;

    public UpdateInfo? Latest { get; private set; }
    public DateTime? LastCheck { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Raised on the UI thread after each check.</summary>
    public event Action? Changed;

    public UpdateChecker(Store store)
    {
        this.store = store;
        timer.Interval = 5_000;   // first check shortly after start, then the timer only watches the 24 h interval
        timer.Tick += async (_, _) => { timer.Interval = 60_000; if (store.Settings.CheckUpdates && DateTime.UtcNow >= nextCheck) await CheckAsync(); };
        timer.Start();
    }

    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SnowRunnerRpmSound", Current.ToString()));   // GitHub requires one; no personal data
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    /// <summary>Asks GitHub for the latest release; a check already running is joined. Errors (offline, repo not public) only end up in <see cref="LastError"/>.</summary>
    public Task CheckAsync() => running is { IsCompleted: false } ? running : running = Check();

    async Task Check()
    {
        nextCheck = DateTime.UtcNow + Interval;
        try
        {
            using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) throw new HttpRequestException("no published release found (or the repository isn't public yet)");
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            string tag = r.GetProperty("tag_name").GetString() ?? "";
            Latest = null;
            supportedHash = null;
            if (Version.TryParse(tag.TrimStart('v', 'V'), out var v) && v > Current)
            {
                string? Asset(string name) => r.GetProperty("assets").EnumerateArray()
                    .Where(a => a.GetProperty("name").GetString() == name).Select(a => a.GetProperty("browser_download_url").GetString()).FirstOrDefault();
                Latest = new UpdateInfo(v, tag, r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", r.GetProperty("html_url").GetString() ?? ReleasesPage,
                    Asset("SnowRunnerRpmSound.zip"), Asset("SnowRunnerRpmSound.zip.sha256"), Asset("game_version.txt"));
                // Only for the game-start notice; if it can't be read, the update is still offered.
                try { supportedHash = Latest.GameVersionUrl is { } gv ? ReadHash(await Http.GetStringAsync(gv)) : null; }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
            }
            LastError = null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            LastError = e.Message;
        }
        finally
        {
            LastCheck = DateTime.Now;
            Changed?.Invoke();
        }
    }

    static string? ReadHash(string gameVersionFile) => gameVersionFile.Split('\n').Select(l => l.Trim())
        .FirstOrDefault(l => l.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))?[7..];

    /// <summary>Whether the newer release was tested with exactly this SnowRunner.exe (SHA-256 hex).</summary>
    public bool LatestSupports(string exeHash) =>
        Latest is not null && supportedHash is not null && exeHash.Length > 0 && supportedHash.Equals(exeHash, StringComparison.OrdinalIgnoreCase);

    public void Dispose() => timer.Dispose();
}

/// <summary>"Update now": download, verify, unpack to a temp folder, then the new exe replaces this folder's files once the app has quit.</summary>
static class UpdateInstaller
{
    /// <summary>Why this copy can't update itself, or null if it can.</summary>
    public static string? Blocker(UpdateInfo u) =>
        BenchPanel.ProjectDir is not null ? "Running from the project build: update with the source instead." :
        u.ZipUrl is null || u.ShaUrl is null ? "This release has no download package (zip and checksum)." : null;

    /// <summary>Downloads and unpacks the release; returns the unpacked folder. Throws if the checksum doesn't match.</summary>
    public static async Task<string> Prepare(UpdateInfo u, IProgress<string> progress)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SnowRunnerRpmSound-update", u.Version.ToString());
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var zip = Path.Combine(dir, "SnowRunnerRpmSound.zip");
        progress.Report("Downloading…");
        await using (var src = await UpdateChecker.Http.GetStreamAsync(u.ZipUrl))
        await using (var dst = File.Create(zip))
            await src.CopyToAsync(dst);
        progress.Report("Checking the download…");
        var expected = (await UpdateChecker.Http.GetStringAsync(u.ShaUrl)).Trim().Split(' ', '\t')[0];
        string actual;
        await using (var f = File.OpenRead(zip)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f));
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The download is damaged (checksum mismatch). Nothing was changed.");
        progress.Report("Unpacking…");
        var files = Path.Combine(dir, "files");
        ZipFile.ExtractToDirectory(zip, files);
        if (!File.Exists(Path.Combine(files, "SnowRunnerRpmSound.exe"))) throw new InvalidDataException("The package contains no SnowRunnerRpmSound.exe. Nothing was changed.");
        return files;
    }

    /// <summary>Starts the unpacked exe as installer for this folder; the caller then quits. Asks for admin rights only if this folder isn't writable.</summary>
    public static void Launch(string files)
    {
        var target = AppContext.BaseDirectory.TrimEnd('\\');
        var psi = new ProcessStartInfo(Path.Combine(files, "SnowRunnerRpmSound.exe")) { UseShellExecute = true };
        psi.ArgumentList.Add("--apply-update");
        psi.ArgumentList.Add(target);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        if (!Writable(target)) psi.Verb = "runas";
        Process.Start(psi);
    }

    static bool Writable(string dir)
    {
        try { var f = Path.Combine(dir, $".write-test-{Guid.NewGuid():N}"); File.WriteAllText(f, ""); File.Delete(f); return true; }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return false; }
    }

    /// <summary>Installer mode (runs from the temp folder): waits for the old app to quit, copies the new files over it, starts it again.</summary>
    public static void Apply(string target, int pid)
    {
        try { using var old = Process.GetProcessById(pid); old.WaitForExit(15_000); }
        catch (ArgumentException) { }   // already gone
        var source = AppContext.BaseDirectory;
        try
        {
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var dst = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                for (int attempt = 0; ; attempt++)   // the old exe may stay locked for a moment after quitting
                {
                    try { File.Copy(file, dst, true); break; }
                    catch (IOException) when (attempt < 20) { Thread.Sleep(500); }
                }
            }
        }
        catch (Exception e)
        {
            MessageBox.Show($"The update couldn't be installed: {e.Message}\n\nThe old version may be incomplete; download the release manually from\n{UpdateChecker.ReleasesPage}",
                "SnowRunner RPM Sound", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        var exe = Path.Combine(target, "SnowRunnerRpmSound.exe");
        // Started through Explorer, the app runs with normal rights even if this installer had to ask for admin rights.
        if (Environment.IsPrivilegedProcess) Process.Start("explorer.exe", $"\"{exe}\"");
        else Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }
}
