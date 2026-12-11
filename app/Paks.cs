using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SnowRunnerRpmSound;

/// <summary>Decoded sound: interleaved stereo floats at the file's sample rate.</summary>
sealed record Clip(float[] Data, int Rate)
{
    public int Frames => Data.Length / 2;
    public double Seconds => (double)Frames / Rate;
}

/// <summary>
/// A truck's original engine sounds. Loops keyed "idle", "low", "high", "heavy" plus "_2d" (cab); one-shots "start", "stop".
/// OriginX/OriginZ: engine sound position (x forward, z sideways) and CameraX: the outside camera's orbit center (x forward), both in meters
/// relative to the cab frame, from the truck XML's Sounds Origin and Camera Center.
/// </summary>
sealed record TruckSoundSet(Dictionary<string, Clip> Loops, Dictionary<string, List<Clip>> Shots, double OriginX, double OriginZ, double CameraX)
{
    /// <summary>CRC32 of each loop's sound file in the pak, to match repair recipes.</summary>
    public Dictionary<string, uint> LoopCrc { get; init; } = [];
}

static class Paks
{
    static readonly Regex TruckXml = new(@"classes[\\/]trucks[\\/]([^\\/]+)\.xml$", RegexOptions.IgnoreCase);

    public static string? FindPaksDir(string exeDir)
    {
        var d = new DirectoryInfo(exeDir);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "preload", "paks", "client"))) d = d.Parent;
        return d is null ? null : Path.Combine(d.FullName, "preload", "paks", "client");
    }

    static IEnumerable<string> PakFiles(string dir) => Directory.GetFiles(dir, "*.pak").Where(f => !Path.GetFileName(f).StartsWith("level_"));

    static readonly Regex TruckXmlDlc = new(@"^\[media\][\\/](?:_dlc[\\/]([^\\/]+)[\\/])?classes[\\/]trucks[\\/]([^\\/]+)\.xml$", RegexOptions.IgnoreCase);

    /// <summary>All trucks with engine sounds and their DLC folder (null = base game).</summary>
    public static List<(string truck, string? dlc)> TruckList(string paksDir)
    {
        var res = new Dictionary<string, string?>();
        foreach (var pak in PakFiles(paksDir))
        {
            try
            {
                using var z = ZipFile.OpenRead(pak);
                foreach (var e in z.Entries)
                {
                    if (TruckXmlDlc.Match(e.FullName) is not { Success: true } m) continue;
                    var name = m.Groups[2].Value.ToLowerInvariant();
                    if (!res.ContainsKey(name) && ReadText(e).Contains("<EngineIdle")) res[name] = m.Groups[1].Success ? m.Groups[1].Value : null;
                }
            }
            catch (InvalidDataException) { }
        }
        return [.. res.Select(kv => (kv.Key, kv.Value))];
    }

    /// <summary>Truck names from the truck XMLs in the paks, longest first so "x_long" wins over "x".</summary>
    public static string[] TruckNames(string paksDir)
    {
        var set = new HashSet<string>();
        foreach (var pak in PakFiles(paksDir))
        {
            try
            {
                using var z = ZipFile.OpenRead(pak);
                foreach (var e in z.Entries)
                    if (TruckXml.Match(e.FullName) is { Success: true } m) set.Add(m.Groups[1].Value.ToLowerInvariant());
            }
            catch (InvalidDataException) { }   // not a zip
        }
        return [.. set.Where(n => n.Length >= 4).OrderByDescending(n => n.Length)];
    }

    // Reads the original truck XML from the backup if the game's pak is muted, since muted entries are empty.
    public static TruckSoundSet LoadSounds(string paksDir, string truck, string? originalInitialPak)
    {
        var pcm = new Dictionary<string, (string pak, string entry)>();
        string xml = "";
        foreach (var pak in PakFiles(paksDir))
        {
            try
            {
                using var z = ZipFile.OpenRead(pak);
                foreach (var e in z.Entries)
                {
                    var n = e.FullName.Replace('\\', '/');
                    if (n.StartsWith("[sound]/", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".pcm", StringComparison.OrdinalIgnoreCase))
                        pcm[n[8..^4].ToLowerInvariant()] = (pak, e.FullName);
                    else if (xml.Length == 0 && TruckXml.Match(n) is { Success: true } m && m.Groups[1].Value.Equals(truck, StringComparison.OrdinalIgnoreCase))
                        xml = ReadText(e);
                }
            }
            catch (InvalidDataException) { }
        }
        if (originalInitialPak is not null && File.Exists(originalInitialPak))
        {
            using var z = ZipFile.OpenRead(originalInitialPak);
            if (z.Entries.FirstOrDefault(e => TruckXml.Match(e.FullName) is { Success: true } m && m.Groups[1].Value.Equals(truck, StringComparison.OrdinalIgnoreCase)) is { } e)
                xml = ReadText(e);
        }

        var loops = new Dictionary<string, Clip>();
        var crcs = new Dictionary<string, uint>();
        var shots = new Dictionary<string, List<Clip>>();
        (string elem, string kind)[] kinds =
            [("Idle", "idle"), ("Low", "low"), ("High", "high"), ("Heavy", "heavy"), ("Idle_2d", "idle_2d"), ("Low_2d", "low_2d"),
             ("High_2d", "high_2d"), ("Heavy_2d", "heavy_2d"), ("Start", "start"), ("Stop", "stop")];
        foreach (var (elem, kind) in kinds)
        {
            var m = Regex.Match(xml, $@"<Engine{elem}\s+Sound=""([^""]*)""");
            string src = (m.Success && m.Groups[1].Value.Length > 0 ? m.Groups[1].Value : $"trucks/{truck}/{truck}_{kind}").ToLowerInvariant();
            var keys = new[] { src }.Concat(Enumerable.Range(1, 19).Select(n => $"{src}__{n}")).Where(pcm.ContainsKey);
            foreach (var key in keys)
            {
                var (clip, crc) = Decode(pcm[key].pak, pcm[key].entry);
                if (kind is "start" or "stop") (shots.TryGetValue(kind, out var l) ? l : shots[kind] = []).Add(clip);
                else if (loops.TryAdd(kind, clip)) crcs[kind] = crc;
            }
        }
        var o = Regex.Match(xml, @"<Sounds\b[^>]*?Origin=""\(\s*([-\d.]+)\s*;\s*[-\d.]+\s*;\s*([-\d.]+)\s*\)""", RegexOptions.Singleline);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var c = Regex.Match(xml, @"<Camera\b[^>]*?Center=""\(\s*([-\d.]+)\s*;", RegexOptions.Singleline);
        double camX = c.Success ? double.Parse(c.Groups[1].Value, inv) : -2.5;   // P12 value when missing
        return (o.Success ? new TruckSoundSet(loops, shots, double.Parse(o.Groups[1].Value, inv), double.Parse(o.Groups[2].Value, inv), camX)
                          : new TruckSoundSet(loops, shots, 2, 0, camX)) with { LoopCrc = crcs };
    }

    static string ReadText(ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    static (Clip clip, uint crc) Decode(string pak, string entry)
    {
        using var z = ZipFile.OpenRead(pak);
        var e = z.GetEntry(entry)!;
        using var ms = new MemoryStream();
        using (var s = e.Open()) s.CopyTo(ms);
        var (rate, ch, samples) = WavCodec.Read(ms.ToArray());
        int frames = samples.Length / ch;
        var data = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            float l = samples[i * ch] / 32768f, r = ch > 1 ? samples[i * ch + 1] / 32768f : l;
            data[i * 2] = l; data[i * 2 + 1] = r;
        }
        return (new(data, rate), e.Crc32);
    }
}

static class WavCodec
{
    /// <summary>Reads PCM16 or MS ADPCM WAV (SnowRunner .pcm files).</summary>
    public static (int rate, int ch, short[] samples) Read(byte[] b)
    {
        int pos = 12, rate = 0, ch = 0, align = 0, spb = 0, fmt = 0;
        var coefs = new List<(int, int)>();
        byte[] data = [];
        while (pos + 8 <= b.Length)
        {
            string id = Encoding.ASCII.GetString(b, pos, 4);
            int size = BitConverter.ToInt32(b, pos + 4), p = pos + 8;
            if (id == "fmt ")
            {
                fmt = BitConverter.ToInt16(b, p); ch = BitConverter.ToInt16(b, p + 2); rate = BitConverter.ToInt32(b, p + 4);
                align = BitConverter.ToInt16(b, p + 12);
                if (fmt == 2)
                {
                    spb = BitConverter.ToInt16(b, p + 18);
                    int nc = BitConverter.ToInt16(b, p + 20);
                    for (int i = 0; i < nc; i++) coefs.Add((BitConverter.ToInt16(b, p + 22 + i * 4), BitConverter.ToInt16(b, p + 24 + i * 4)));
                }
            }
            else if (id == "data") data = b[p..Math.Min(b.Length, p + size)];
            pos = p + size + (size & 1);
        }
        if (fmt == 1)
        {
            var pcm = new short[data.Length / 2];
            Buffer.BlockCopy(data, 0, pcm, 0, pcm.Length * 2);
            return (rate, ch, pcm);
        }
        if (fmt != 2) throw new NotSupportedException($"WAV format {fmt}");

        int[] adapt = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230];
        var outS = new List<short>();
        for (int blk = 0; blk + align <= data.Length; blk += align)
        {
            int q = blk;
            var pred = new int[ch]; var delta = new int[ch]; var s1 = new int[ch]; var s2 = new int[ch];
            for (int c = 0; c < ch; c++) pred[c] = data[q++];
            for (int c = 0; c < ch; c++) { delta[c] = BitConverter.ToInt16(data, q); q += 2; }
            for (int c = 0; c < ch; c++) { s1[c] = BitConverter.ToInt16(data, q); q += 2; }
            for (int c = 0; c < ch; c++) { s2[c] = BitConverter.ToInt16(data, q); q += 2; }
            for (int c = 0; c < ch; c++) outS.Add((short)s2[c]);
            for (int c = 0; c < ch; c++) outS.Add((short)s1[c]);
            for (int i = 0; i < (spb - 2) * ch; i++)
            {
                int c = i % ch, byt = data[q + i / 2];
                int nib = (i % 2 == 0) ? byt >> 4 : byt & 15;
                var (c1, c2) = coefs[pred[c]];
                int v = Math.Clamp((s1[c] * c1 + s2[c] * c2) / 256 + (nib >= 8 ? nib - 16 : nib) * delta[c], -32768, 32767);
                s2[c] = s1[c]; s1[c] = v;
                delta[c] = Math.Max(16, delta[c] * adapt[nib] / 256);
                outS.Add((short)v);
            }
        }
        return (rate, ch, outS.ToArray());
    }
}

/// <summary>Groups of the game's truck sounds that can be muted in initial.pak.</summary>
[Flags]
enum GameMute { None = 0, Engine = 1, StartStop = 2, Rev = 4, Acc = 8 }

/// <summary>
/// Mutes selected sound groups of all trucks in initial.pak (sets their Sound="" in the truck XMLs).
/// Keeps a backup of the original and re-patches after game updates (any pak that isn't our patched one counts as original).
/// </summary>
sealed class MutePatcher(string dataDir)
{
    static readonly Regex TruckXml = new(@"classes/trucks/[^/]+\.xml$", RegexOptions.IgnoreCase);

    // Applied: which groups the patched pak mutes. Missing in old state files, which always muted engine, rev and acc.
    sealed record State(string? OrigHash, string? PatchedHash, long PatchedSize, DateTime PatchedTime, GameMute? Applied = null);

    string StateFile => Path.Combine(dataDir, "mute_state.json");
    public string BackupFile => Path.Combine(dataDir, "initial.pak.orig");

    State Load() => File.Exists(StateFile) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StateFile)) ?? new(null, null, 0, default) : new(null, null, 0, default);
    void Save(State s) => File.WriteAllText(StateFile, JsonSerializer.Serialize(s));

    static string Hash(string file)
    {
        using var f = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    (long size, DateTime time, string? patchedHash, GameMute result) cache;

    /// <summary>The groups the game's pak currently mutes; None if it's an original (also after a game update or Steam file check).</summary>
    public GameMute Applied(string pak)
    {
        var s = Load();
        if (s.PatchedHash is null || !File.Exists(pak)) return GameMute.None;
        var fi = new FileInfo(pak);
        // Hashing 30 MB takes a moment, so the result is kept until the file or our state changes.
        if (cache.size == fi.Length && cache.time == fi.LastWriteTimeUtc && cache.patchedHash == s.PatchedHash) return cache.result;
        bool ours = (fi.Length == s.PatchedSize && fi.LastWriteTimeUtc == s.PatchedTime) || Hash(pak) == s.PatchedHash;
        var result = ours ? s.Applied ?? (GameMute.Engine | GameMute.Rev | GameMute.Acc) : GameMute.None;
        cache = (fi.Length, fi.LastWriteTimeUtc, s.PatchedHash, result);
        return result;
    }

    /// <summary>True if this app had patched the pak, but the game's file is an original again (game update or Steam file check).</summary>
    public bool Overwritten(string pak) => Load().PatchedHash is not null && Applied(pak) == GameMute.None;

    /// <summary>The original pak: the backup while patched, else the game's own file.</summary>
    public string? OriginalPak(string pak) => Applied(pak) != GameMute.None ? (File.Exists(BackupFile) ? BackupFile : null) : pak;

    /// <summary>Makes the game's pak mute exactly the given groups (None restores the original). Only while the game is closed.</summary>
    public void Apply(string pak, GameMute want)
    {
        var current = Applied(pak);
        if (current == want) return;
        if (GameReader.GameRunning) throw new InvalidOperationException("Close SnowRunner first.");
        Directory.CreateDirectory(dataDir);
        var s = Load();
        if (current == GameMute.None)
        {
            File.Copy(pak, BackupFile, true);   // the game's file is an original (first time, or after a game update)
            s = s with { OrigHash = Hash(BackupFile) };
        }
        else if (!File.Exists(BackupFile) || Hash(BackupFile) != s.OrigHash)
            throw new InvalidOperationException("Backup missing or changed. Let Steam verify the game files, then try again.");

        if (want == GameMute.None)
        {
            File.Copy(BackupFile, pak, true);
            Save(s with { PatchedHash = null, Applied = GameMute.None });
            return;
        }
        string tmp = pak + ".rpmsound.tmp";
        WritePatched(BackupFile, tmp, want);
        File.Copy(tmp, pak, true);
        File.Delete(tmp);
        var fi = new FileInfo(pak);
        Save(s with { PatchedHash = Hash(pak), PatchedSize = fi.Length, PatchedTime = fi.LastWriteTimeUtc, Applied = want });
    }

    static Regex SoundsOf(GameMute what)
    {
        var names = new List<string>();
        if (what.HasFlag(GameMute.Engine)) names.Add(@"Engine(?:Idle|Low|High|Heavy)(?:_2d)?");
        if (what.HasFlag(GameMute.StartStop)) names.Add("EngineStart|EngineStop");
        if (what.HasFlag(GameMute.Rev)) names.Add("EngineRev");
        if (what.HasFlag(GameMute.Acc)) names.Add("EngineAccel");
        return new($@"(<(?:{string.Join('|', names)}))(\s+Sound=)""[^""]*""");
    }

    internal static void WritePatched(string src, string dst, GameMute what)
    {
        var sounds = SoundsOf(what);
        using var inZ = ZipFile.OpenRead(src);
        using var outS = File.Create(dst);
        using var outZ = new ZipArchive(outS, ZipArchiveMode.Create);
        foreach (var e in inZ.Entries)
        {
            bool stored = e.CompressedLength == e.Length;   // keep stored entries stored
            var ne = outZ.CreateEntry(e.FullName, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            ne.LastWriteTime = e.LastWriteTime;
            using var w = ne.Open();
            using var r = e.Open();
            if (!TruckXml.IsMatch(e.FullName.Replace('\\', '/'))) { r.CopyTo(w); continue; }
            using var ms = new MemoryStream();
            r.CopyTo(ms);
            var bytes = ms.ToArray();
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var text = Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            var muted = Encoding.UTF8.GetBytes(sounds.Replace(text, "$1$2\"\""));
            if (bom) w.Write([0xEF, 0xBB, 0xBF]);
            w.Write(muted);
        }
    }
}
