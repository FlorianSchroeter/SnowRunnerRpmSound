using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SnowRunnerRpmSound;

/// <summary>Pointer path "Module+Base: off1,off2,…"; without offsets the value lies directly in the module's static memory.</summary>
record GamePath(string Module, long Base, long[] Offsets)
{
    public static GamePath Load(string file) => LoadAll(file).First();

    public static IEnumerable<GamePath> LoadAll(string file) =>
        File.ReadAllLines(file).Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).Select(Parse);

    static GamePath Parse(string line)
    {
        var parts = line.Split('#')[0].Split(':');
        var head = parts[0].Trim();
        var offs = parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => long.Parse(s, NumberStyles.HexNumber)).ToArray();
        return new(head[..head.LastIndexOf('+')], long.Parse(head[(head.LastIndexOf('+') + 1)..], NumberStyles.HexNumber), offs);
    }
}

/// <summary>One reading of the game. Ok is false while there is no truck signal (menu, loading, garage).</summary>
/// <summary>Camera and truck in world coordinates (meters): camera position and right axis, truck position and forward direction.</summary>
readonly record struct Geometry(System.Numerics.Vector3 CamPos, System.Numerics.Vector3 CamRight, System.Numerics.Vector3 TruckPos, System.Numerics.Vector3 TruckFwd);

/// <summary>Geo: null if unreadable this frame (e.g. while loading or in the map view).</summary>
readonly record struct GameSample(bool Attached, bool Ok, float Value, float? Timer, float? Load, int? Camera, float? Zoom, Geometry? Geo, string? Truck, bool Focus, bool Silent,
    string? UnknownPart = null,   // set when the truck isn't in the game's own paks (mod): a part name of it, or empty
    IReadOnlyList<OtherTruck>? Others = null,
    long TruckId = 0,      // the driven truck's object; changes at once on a truck switch, the name only up to 0.5 s later
    long WinchedTo = 0);   // object of the truck the driven one is winched to, 0 if none

/// <summary>A known truck on the map other than the driven one. Id is its object address, stable while the map is loaded.
/// Timer: the engine timer (counts up while running, down while off), null if unreadable.
/// On: the game's engine flag, null if unreadable; also right for trucks started remotely or by a co-op partner. WinchedTo: as for the driven truck.</summary>
readonly record struct OtherTruck(long Id, string Truck, float Value, System.Numerics.Vector3 Pos, System.Numerics.Vector3 Fwd, float? Timer = null, float? Load = null, bool? On = null, long WinchedTo = 0)
{
    /// <summary>Without the flag: the value alone can't tell, when the game shuts a parked engine down it may jump up for a while.</summary>
    public bool Running => On ?? (Timer is { } t ? t > 0 : Value > 0.02f);
}

/// <summary>Read-only access to SnowRunner's memory; reattaches when the game restarts.</summary>
sealed class GameReader
{
    readonly GamePath rpm;
    readonly GamePath? timer, load, camera, zoom, truckFrame, cameraView, winch, trailer;
    readonly GamePath[] truckPaths;
    // Vehicle list (begin, end) and paths inside a truck object, taken from the driven truck's paths without their first step.
    readonly GamePath? listBegin, listEnd;
    readonly long[]? objValue, objFrame, objTimer, objLoad, objOn, objWinch;
    readonly long[][] objNames = [];
    readonly Dictionary<long, string?> listNames = [];   // object → truck name; null for trailers and unknown trucks
    long[] listIds = [];
    long nextList;
    Process? proc;
    nint h;
    long modBase, nextAttach, nextTruck, nextSilent, lastKnown, drivenId;
    string? truck, unknownPart;
    bool silent;
    (string Match, string Truck)[] names = [];
    readonly byte[] b8 = new byte[8], b4 = new byte[4], b128 = new byte[128];

    public GameReader(string pointerDir)
    {
        GamePath? Opt(string f) => File.Exists(Path.Combine(pointerDir, f)) ? GamePath.Load(Path.Combine(pointerDir, f)) : null;
        rpm = Opt("rpm_path.txt") ?? throw new FileNotFoundException($@"{pointerDir}\rpm_path.txt missing");
        timer = Opt("timer_path.txt");
        load = Opt("load_path.txt");
        camera = Opt("camera_path.txt");
        zoom = Opt("zoom_path.txt");
        truckFrame = Opt("truck_frame_path.txt");
        cameraView = Opt("camera_view_path.txt");
        winch = Opt("winch_path.txt");
        trailer = Opt("trailer_path.txt");
        var engineOn = Opt("engine_on_path.txt");
        var tf = Path.Combine(pointerDir, "truck_paths.txt");
        truckPaths = File.Exists(tf) ? [.. GamePath.LoadAll(tf).Take(4)] : [];
        var lf = Path.Combine(pointerDir, "vehicle_list_path.txt");
        if (File.Exists(lf) && GamePath.LoadAll(lf).ToArray() is [var lb, var le, ..])
        {
            long[]? Inside(GamePath? p) => p is not null && p.Module == rpm.Module && p.Base == rpm.Base && p.Offsets.Length > 1 && p.Offsets[0] == rpm.Offsets[0] ? p.Offsets[1..] : null;
            objValue = Inside(rpm);
            objFrame = Inside(truckFrame);
            objLoad = Inside(load);
            objOn = Inside(engineOn);
            objWinch = Inside(winch);
            if (timer is { Offsets.Length: > 1 } tp && tp.Module == rpm.Module) objTimer = tp.Offsets[1..];   // other base; checked against the driven truck when read
            objNames = [.. truckPaths.Select(Inside).OfType<long[]>()];
            if (objValue is not null && objNames.Length > 0) (listBegin, listEnd) = (lb, le);
        }
    }

    public bool Attached => proc is { HasExited: false } && h != 0;

    /// <summary>The game's preload\paks\client folder, known once the game was found.</summary>
    public string? PaksDir { get; private set; }

    /// <summary>Full path of the running SnowRunner.exe, known once the game was found.</summary>
    public string? ExePath { get; private set; }

    public static bool GameRunning => Process.GetProcessesByName("SnowRunner").Length > 0;

    public GameSample Sample()
    {
        float? v = ReadFloat(rpm);
        if (v is null) { truck = unknownPart = null; lastKnown = 0; return new(Attached, false, 0, null, null, null, null, null, null, Attached && HasFocus, Attached && Silent()); }
        long now = Environment.TickCount64;
        long id = DrivenId();
        if (id != drivenId) { drivenId = id; nextTruck = 0; }   // switched: read the new name now
        if (now >= nextTruck)
        {
            nextTruck = now + 500;
            var (name, part) = TruckName();
            if (name is not null || lastKnown == 0) lastKnown = now;
            if (name is not null) (truck, unknownPart) = (name, null);
            else if (names.Length > 0 && now - lastKnown >= 1500) (truck, unknownPart) = (null, part ?? "");   // until then keeps the last name, e.g. while loading
        }
        return new(true, true, v.Value, timer is null ? null : ReadFloat(timer), load is null ? null : ReadFloat(load),
                   camera is null ? null : ReadInt(camera), zoom is null ? null : ReadFloat(zoom), ReadGeometry(), truck, HasFocus, Silent(), unknownPart, Others(now), drivenId,
                   WinchedTo());
    }

    // The other known trucks on the map; the list itself is read twice a second, their values every time.
    List<OtherTruck>? Others(long now)
    {
        if (listBegin is null || listEnd is null || objValue is null) return null;
        if (now >= nextList)
        {
            nextList = now + 500;
            long b = Resolve(listBegin), e = Resolve(listEnd);
            int n = (int)Math.Clamp((e - b) / 8, 0, 1024);
            var buf = new byte[n * 8];
            if (b == 0 || n == 0 || !Native.ReadProcessMemory(h, b, buf, buf.Length, out _)) listIds = [];
            else listIds = [.. Enumerable.Range(0, n).Select(i => BitConverter.ToInt64(buf, i * 8))];
            foreach (var id in listNames.Keys.Except(listIds).ToList()) listNames.Remove(id);
            foreach (var id in listIds) if (!listNames.ContainsKey(id)) listNames[id] = NameOf(id);
        }
        long driven = drivenId;
        // The timer path starts elsewhere; its object has to be the driven truck for the offset to fit all trucks.
        bool timerFits = objTimer is not null && timer is not null && Ptr(modBase + timer.Base, out var troot) && Ptr(troot + timer.Offsets[0], out var tobj) && tobj == driven;
        var res = new List<OtherTruck>();
        foreach (var id in listIds)
        {
            if (id == driven || listNames.GetValueOrDefault(id) is not { } name) continue;
            long va = Inside(id, objValue);
            float value = va != 0 && Native.ReadProcessMemory(h, va, b4, 4, out _) && BitConverter.ToSingle(b4) is var f && float.IsFinite(f) ? f : 0;   // unreadable until the engine ran once
            long fa = objFrame is null ? 0 : Inside(id, objFrame);
            if (fa == 0 || !Native.ReadProcessMemory(h, fa, b128, 0x3C, out _)) continue;
            var fwd = Vec(0); var pos = Vec(0x30);
            if (!IsUnit(fwd) || !float.IsFinite(pos.LengthSquared())) continue;
            long ta = timerFits ? Inside(id, objTimer!) : 0;
            float? tm = ta != 0 && Native.ReadProcessMemory(h, ta, b4, 4, out _) && BitConverter.ToSingle(b4) is var tv && float.IsFinite(tv) ? tv : null;
            long la = objLoad is null ? 0 : Inside(id, objLoad);
            float? ld = la != 0 && Native.ReadProcessMemory(h, la, b4, 4, out _) && BitConverter.ToSingle(b4) is var lv && float.IsFinite(lv) ? lv : null;
            long oa = objOn is null ? 0 : Inside(id, objOn);
            bool? on = oa != 0 && Native.ReadProcessMemory(h, oa, b4, 1, out _) ? (b4[0] & 1) != 0 : null;
            long wa = objWinch is null ? 0 : Inside(id, objWinch);
            long wto = wa != 0 && Native.ReadProcessMemory(h, wa, b8, 8, out _) ? BitConverter.ToInt64(b8) : 0;
            res.Add(new(id, name, value, pos, fwd, tm, ld, on, wto));
        }
        return res;
    }

    // The truck the driven one is winched to, or else the one its trailer is winched to (a towed truck either way).
    long WinchedTo()
    {
        if (winch is not null && Resolve(winch) is var wa and not 0 && Ptr(wa, out var w) && w != 0) return w;
        if (trailer is null || objWinch is null || Resolve(trailer) is not (var ta and not 0) || !Ptr(ta, out var tr) || tr == 0) return 0;
        long twa = Inside(tr, objWinch);
        return twa != 0 && Ptr(twa, out var tw) ? tw : 0;
    }

    long DrivenId() => Ptr(modBase + rpm.Base, out var root) && Ptr(root + rpm.Offsets[0], out var d) ? d : 0;

    // Follows offsets inside an object: pointers along the way, the last one added.
    long Inside(long obj, long[] offs)
    {
        long a = obj;
        for (int i = 0; i < offs.Length - 1; i++)
            if (!Ptr(a + offs[i], out a)) return 0;
        return a + offs[^1];
    }

    // A known truck's name from its part names; null for trailers (no part name there) and trucks not in the game's paks.
    string? NameOf(long obj)
    {
        foreach (var offs in objNames)
        {
            long a = Inside(obj, offs);
            if (a == 0 || !Native.ReadProcessMemory(h, a, b128, b128.Length, out _)) continue;
            int n = Array.IndexOf(b128, (byte)0);
            if (n < 4 || b128[..n].Any(c => c < 0x20 || c > 0x7E)) continue;
            var text = Encoding.ASCII.GetString(b128, 0, n);
            if (MatchName(text) is { } name) return name;
        }
        return null;
    }

    System.Numerics.Vector3 Vec(int offset) => new(BitConverter.ToSingle(b128, offset), BitConverter.ToSingle(b128, offset + 4), BitConverter.ToSingle(b128, offset + 8));

    static bool IsUnit(System.Numerics.Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && Math.Abs(v.LengthSquared() - 1) < 0.1f;

    Geometry? ReadGeometry()
    {
        if (truckFrame is null || cameraView is null) return null;
        long t = Resolve(truckFrame), c = Resolve(cameraView);
        if (t == 0 || c == 0 || !Native.ReadProcessMemory(h, c, b128, 0x3C, out _)) return null;
        // View matrix: rows R0..R2 at 0, 0x10, 0x20, translation at 0x30; camera world position = −(R · t).
        var r0 = Vec(0); var r1 = Vec(0x10); var r2 = Vec(0x20); var tr = Vec(0x30);
        if (!IsUnit(r0) || !IsUnit(r1) || !IsUnit(r2) || !float.IsFinite(tr.LengthSquared())) return null;
        var camPos = -new System.Numerics.Vector3(System.Numerics.Vector3.Dot(r0, tr), System.Numerics.Vector3.Dot(r1, tr), System.Numerics.Vector3.Dot(r2, tr));
        if (!Native.ReadProcessMemory(h, t, b128, 0x3C, out _)) return null;
        var fwd = Vec(0); var pos = Vec(0x30);
        if (!IsUnit(fwd) || (fwd.X == 1 && fwd.Z == 0) || !float.IsFinite(pos.LengthSquared()) || pos == default) return null;
        if (System.Numerics.Vector3.DistanceSquared(camPos, pos) > 100 * 100) return null;   // camera not near this truck (e.g. map view)
        // The camera's axes are the matrix columns (consistent with the position formula above), so right = column 0.
        var right = new System.Numerics.Vector3(r0.X, r1.X, r2.X);
        return new(camPos, right, pos, fwd);
    }

    bool Silent()
    {
        long now = Environment.TickCount64;
        if (now >= nextSilent) { nextSilent = now + 250; silent = GameSilent(); }
        return silent;
    }

    float? ReadFloat(GamePath p)
    {
        long a = Resolve(p);
        if (a == 0 || !Native.ReadProcessMemory(h, a, b4, 4, out _)) return null;
        float f = BitConverter.ToSingle(b4);
        return float.IsFinite(f) ? f : null;
    }

    int? ReadInt(GamePath p)
    {
        long a = Resolve(p);
        return a != 0 && Native.ReadProcessMemory(h, a, b4, 4, out _) ? BitConverter.ToInt32(b4) : null;
    }

    string? MatchName(string part) => names.FirstOrDefault(x => part.Contains(x.Match, StringComparison.OrdinalIgnoreCase)).Truck;

    // The truck name most paths agree on, and the first part name read; the paths point to part names like "pacific_p12w_suspension_default".
    (string? name, string? part) TruckName()
    {
        if (names.Length == 0) return (null, null);
        var found = new List<string>();
        string? part = null;
        foreach (var p in truckPaths)
        {
            long a = Resolve(p);
            if (a == 0 || !Native.ReadProcessMemory(h, a, b128, b128.Length, out _)) continue;
            int n = Array.IndexOf(b128, (byte)0);
            if (n < 4 || b128[..n].Any(c => c < 0x20 || c > 0x7E)) continue;
            var text = Encoding.ASCII.GetString(b128, 0, n);
            part ??= text;
            if (MatchName(text) is { } name) found.Add(name);
        }
        return (found.GroupBy(x => x).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key, part);
    }

    bool HasFocus { get { Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int pid); return proc is not null && pid == proc.Id; } }

    // Mirrors when the game mutes itself: minimized, or covering its whole monitor (fullscreen/borderless) without focus.
    bool GameSilent()
    {
        if (proc is null) return false;
        proc.Refresh();
        nint w = proc.MainWindowHandle;
        if (w == 0) return false;
        if (Native.IsIconic(w)) return true;
        if (HasFocus) return false;
        var mi = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>() };
        if (!Native.GetWindowRect(w, out var r) || !Native.GetMonitorInfo(Native.MonitorFromWindow(w, 2), ref mi)) return false;
        var m = mi.Monitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    long Resolve(GamePath p)
    {
        if (!Attached)
        {
            if (Environment.TickCount64 < nextAttach) return 0;   // look for the game once per second
            nextAttach = Environment.TickCount64 + 1000;
            if (!Attach(p.Module)) return 0;
        }
        long a = modBase + p.Base;
        if (p.Offsets.Length == 0) return a;
        if (!Ptr(a, out a)) return 0;
        for (int i = 0; i < p.Offsets.Length - 1; i++)
            if (!Ptr(a + p.Offsets[i], out a)) return 0;
        return a + p.Offsets[^1];
    }

    bool Ptr(long at, out long v)
    {
        bool ok = Native.ReadProcessMemory(h, at, b8, 8, out _);
        v = ok ? BitConverter.ToInt64(b8) : 0;
        return ok && v != 0;
    }

    bool Attach(string module)
    {
        if (h != 0) { Native.CloseHandle(h); h = 0; }
        proc = Process.GetProcessesByName("SnowRunner").FirstOrDefault();
        if (proc is null) return false;
        try
        {
            var m = proc.Modules.Cast<ProcessModule>().First(m => m.ModuleName.Equals(module, StringComparison.OrdinalIgnoreCase));
            modBase = (long)m.BaseAddress;
            ExePath = m.FileName;
            if (PaksDir is null)
            {
                PaksDir = Paks.FindPaksDir(Path.GetDirectoryName(m.FileName)!);
                if (PaksDir is not null) names = Paks.TruckNames(PaksDir);
            }
            h = Native.OpenProcess(0x0010 | 0x0400, false, proc.Id);
        }
        catch { proc = null; return false; }   // game still starting up
        return h != 0;
    }
}

/// <summary>Compares the running SnowRunner.exe with the one the pointer paths were found on (pointers\game_version.txt).</summary>
sealed class GameVersion(string pointerDir)
{
    /// <summary>The product version the pointer paths were tested on (for About), or null without a fingerprint file.</summary>
    public static string? TestedVersion(string pointerDir)
    {
        var file = Path.Combine(pointerDir, "game_version.txt");
        return File.Exists(file)
            ? File.ReadAllLines(file).Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("productVersion=", StringComparison.OrdinalIgnoreCase))?[15..]
            : null;
    }

    (string path, long size, DateTime time, bool tested, string version, string hash)? last;

    /// <summary>Whether the exe is the tested one, its product version (e.g. "1.907887.SNOW_DLC_19") and SHA-256 (hex). Hashes once per exe file.</summary>
    public (bool tested, string version, string hash) Check(string exePath)
    {
        var fi = new FileInfo(exePath);
        if (last is { } l && l.path == exePath && l.size == fi.Length && l.time == fi.LastWriteTimeUtc) return (l.tested, l.version, l.hash);
        string version = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath).ProductVersion ?? "unknown";
        var file = Path.Combine(pointerDir, "game_version.txt");
        string? expected = File.Exists(file)
            ? File.ReadAllLines(file).Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))?[7..]
            : null;
        string hash;
        using (var f = File.OpenRead(exePath)) hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
        bool tested = expected is null || hash.Equals(expected, StringComparison.OrdinalIgnoreCase);   // no fingerprint shipped: don't warn
        last = (exePath, fi.Length, fi.LastWriteTimeUtc, tested, version, hash);
        return (tested, version, hash);
    }
}

/// <summary>In-game volume sliders from user_settings.cfg in the Steam cloud folder. Sliders left at default aren't stored; those count as 1.</summary>
sealed class GameVolume
{
    string? file;
    DateTime stamp;
    long nextCheck;
    public double Master { get; private set; } = 1;
    public double Truck { get; private set; } = 1;

    public void Poll()
    {
        if (Environment.TickCount64 < nextCheck) return;
        nextCheck = Environment.TickCount64 + 2000;
        file ??= Steam.UserFile("user_settings.cfg");
        if (file is null || !File.Exists(file)) return;
        var t = File.GetLastWriteTimeUtc(file);
        if (t == stamp) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file).TrimEnd('\0', ' ', '\r', '\n'));   // the game ends the file with a 0 byte
            var s = doc.RootElement.GetProperty("UserSettings");
            double Get(string key) => s.TryGetProperty(key, out var v) && v.TryGetDouble(out var d) ? d : 1;
            (Master, Truck) = (Get("volumemaster"), Get("volumetruck"));
            stamp = t;
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException) { }   // being written; retry next poll
    }
}

static class Steam
{
    public static string Root =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string
        ?? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
        ?? @"C:\Program Files (x86)\Steam";

    /// <summary>Newest file of SnowRunner (app 1465360) in any Steam user's cloud folder.</summary>
    public static string? UserFile(string name)
    {
        var users = Path.Combine(Root, "userdata");
        if (!Directory.Exists(users)) return null;
        return Directory.GetDirectories(users).Select(u => Path.Combine(u, "1465360", "remote", name))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    /// <summary>SnowRunner's preload\paks\client folder in any Steam library, found without the game running.</summary>
    public static string? FindPaksDir()
    {
        var libs = new List<string> { Root };
        var vdf = Path.Combine(Root, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libs.AddRange(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        return libs.Select(l => Path.Combine(l, "steamapps", "common", "SnowRunner", "preload", "paks", "client"))
            .FirstOrDefault(d => File.Exists(Path.Combine(d, "initial.pak")));
    }
}

/// <summary>Throttle input (controller right trigger or W): recognizes the calibration phases and throttle right after an engine start.</summary>
static class Input
{
    [StructLayout(LayoutKind.Sequential)]
    struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int index, out XState state);

    public static float Throttle()
    {
        bool w = (Native.GetAsyncKeyState(0x57) & 0x8000) != 0;
        for (int i = 0; i < 4; i++)
            if (XInputGetState(i, out var s) == 0) return Math.Max(s.RT / 255f, w ? 1f : 0f);
        return w ? 1f : 0f;
    }
}

static class Native
{
    [DllImport("kernel32", SetLastError = true)] public static extern nint OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32", SetLastError = true)] public static extern bool ReadProcessMemory(nint h, long addr, byte[] buf, int size, out nint read);
    [DllImport("kernel32")] public static extern bool CloseHandle(nint h);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] public static extern nint GetForegroundWindow();
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32")] public static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] public static extern bool GetWindowRect(nint hwnd, out Rect r);
    [DllImport("user32")] public static extern nint MonitorFromWindow(nint hwnd, int flags);
    [DllImport("user32")] public static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
}
