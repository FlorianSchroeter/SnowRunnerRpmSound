using System.Runtime.InteropServices;

namespace SnowRunnerRpmSound;

/// <summary>A truck's engine envelope: its loops fade in and out together (engine on/off), at the time constant Tc in seconds.</summary>
sealed class EngineBus
{
    public volatile float Target;
    public volatile float Tc = 0.15f;
    internal float Level;
    internal float[] Env = [];
}

/// <summary>A playing sound. Targets are set by the engine model; the mixer glides gain and rate towards them per sample.</summary>
sealed class Voice(Clip clip, bool loop, EngineBus? bus)
{
    public readonly Clip Clip = clip;
    public readonly bool Loop = loop;
    /// <summary>The engine envelope this voice plays through; null = only the master gain.</summary>
    public readonly EngineBus? Bus = bus;
    public readonly double Step = (double)clip.Rate / AudioOut.Rate;
    public volatile float TargetGain;
    public volatile float TargetRate = 1;
    /// <summary>Stereo position −1 (left) … 1 (right); equal-power, center leaves both channels unchanged.</summary>
    public volatile float TargetPan;
    public float Gain, Rate = 1, Pan;
    public double Pos = loop ? Random.Shared.NextDouble() * clip.Frames : 0;
    public bool Done;
    /// <summary>Tick time from which a one-shot fades out; −1 = plays to its end.</summary>
    public long FadeFrom = -1;
    public int FadeMs = 250;
}

/// <summary>Mixes voices into stereo: engine loops through their truck's engine envelope, everything through the master gain.</summary>
sealed class Mixer
{
    readonly Lock gate = new();
    Voice[] voices = [];
    float master;
    float[] envM = [];
    readonly List<EngineBus> buses = [];

    public volatile float MasterTarget;
    public volatile float SmoothTc = 0.013f;

    public void Add(Voice v) { lock (gate) voices = [.. voices, v]; }

    /// <summary>Replaces the looping voices of one truck's envelope (truck switch, reload); other voices keep playing.</summary>
    public void SetLoops(EngineBus bus, IEnumerable<Voice> loops) { lock (gate) voices = [.. voices.Where(v => !v.Loop || v.Bus != bus), .. loops]; }

    public void Render(float[] buf, int frames)
    {
        Array.Clear(buf, 0, frames * 2);
        if (envM.Length < frames) envM = new float[frames];
        float rate = AudioOut.Rate;
        float aM = 1 - MathF.Exp(-1 / (0.05f * rate)), aS = 1 - MathF.Exp(-1 / (SmoothTc * rate));
        float tm = MasterTarget;
        for (int i = 0; i < frames; i++) envM[i] = master += (tm - master) * aM;
        var vs = voices;
        buses.Clear();
        foreach (var v in vs)
            if (v.Bus is { } b && !buses.Contains(b))
            {
                buses.Add(b);
                if (b.Env.Length < frames) b.Env = new float[frames];
                float aE = 1 - MathF.Exp(-1 / (b.Tc * rate)), te = b.Target;
                for (int i = 0; i < frames; i++) b.Env[i] = (b.Level += (te - b.Level) * aE) * envM[i];
            }
        bool anyDone = false;
        foreach (var v in vs)
        {
            if (v.Done) continue;
            var d = v.Clip.Data;
            int n = v.Clip.Frames;
            float tg = v.TargetGain, tr = v.TargetRate;
            // Pan glides once per buffer (10 ms), which is smooth enough for camera moves.
            v.Pan += (v.TargetPan - v.Pan) * 0.3f;
            float ang = (Math.Clamp(v.Pan, -1, 1) + 1) * MathF.PI / 4;
            const float Sqrt2 = 1.41421356f;
            float gl = MathF.Cos(ang) * Sqrt2, gr = MathF.Sin(ang) * Sqrt2;
            var env = v.Bus?.Env ?? envM;
            for (int i = 0; i < frames; i++)
            {
                v.Gain += (tg - v.Gain) * aS;
                v.Rate += (tr - v.Rate) * aS;
                int p = (int)v.Pos;
                float f = (float)(v.Pos - p);
                int p2 = p + 1 >= n ? (v.Loop ? 0 : p) : p + 1;
                float g = v.Gain * env[i];
                buf[i * 2] += (d[p * 2] + (d[p2 * 2] - d[p * 2]) * f) * g * gl;
                buf[i * 2 + 1] += (d[p * 2 + 1] + (d[p2 * 2 + 1] - d[p * 2 + 1]) * f) * g * gr;
                v.Pos += v.Step * v.Rate;
                if (v.Pos >= n)
                {
                    if (v.Loop) v.Pos -= n;
                    else { v.Done = anyDone = true; break; }
                }
            }
        }
        if (anyDone) lock (gate) voices = [.. voices.Where(v => !v.Done)];
    }
}

/// <summary>
/// Plays a render callback on the default Windows output device through WASAPI shared mode, float stereo at 44.1 kHz
/// (Windows converts to the device's own rate). Event driven: Windows wakes the thread whenever the device has taken sound,
/// and the thread tops the buffer up again. Follows the default device when it changes and reopens it after unplugging.
/// </summary>
sealed unsafe class AudioOut : IDisposable
{
    public const int Rate = 44100;
    const int Chunk = 441;   // render in 10 ms pieces, the mixer's pan glide counts on that

    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormatEx { public ushort Tag, Channels; public uint SamplesPerSec, AvgBytesPerSec; public ushort BlockAlign, BitsPerSample, Size; }

    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint coInit);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, nint outer, uint ctx, in Guid iid, out nint obj);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(nint p);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(nint h);

    static readonly Guid ClsidEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    static readonly Guid IidEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    static readonly Guid IidRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    const uint ClsctxAll = 23;
    const uint StreamEventCallback = 0x00040000, StreamAutoConvertPcm = 0x80000000, StreamSrcDefaultQuality = 0x08000000;

    // COM calls through the vtable; slot numbers follow the interface declarations in mmdeviceapi.h / audioclient.h.
    static void* Slot(nint obj, int i) => (*(void***)obj)[i];
    static void Release(ref nint obj) { if (obj != 0) { ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj); obj = 0; } }

    readonly Action<float[], int> render;
    readonly int requestedMs;
    readonly AutoResetEvent ready = new(false);
    readonly Thread thread;
    readonly float[] mix = new float[Chunk * 2];
    volatile bool stop;
    volatile int bufferMs;

    nint enumerator, device, client, renderClient;
    string? deviceId;
    uint bufferFrames;

    /// <summary>Buffer the device actually granted (the requested one until a device is open).</summary>
    public int BufferMs => bufferMs;

    public AudioOut(Action<float[], int> render, int bufferMs)
    {
        this.render = render;
        requestedMs = this.bufferMs = Math.Clamp(bufferMs, 20, 500);
        thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "audio" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    void Loop()
    {
        CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);
        uint index = 0;
        nint mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref index);   // Windows multimedia scheduler: precedence over normal threads, also the game's
        try
        {
            while (!stop)
            {
                if (enumerator == 0 && CoCreateInstance(ClsidEnumerator, 0, ClsctxAll, IidEnumerator, out enumerator) != 0) enumerator = 0;
                if (enumerator != 0 && Open()) Pump();
                Close();
                if (!stop) ready.WaitOne(1000);   // no device (all unplugged) or it just went away: try again shortly
            }
        }
        finally
        {
            Close();
            Release(ref enumerator);
            if (mmcss != 0) AvRevertMmThreadCharacteristics(mmcss);
            CoUninitialize();
        }
    }

    /// <summary>Id of the current default output device, null if there is none.</summary>
    string? DefaultId(out nint dev)
    {
        nint d = 0;
        // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, eConsole)
        if (((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Slot(enumerator, 4))(enumerator, 0, 0, &d) != 0) { dev = 0; return null; }
        char* id = null;
        string? s = ((delegate* unmanaged[Stdcall]<nint, char**, int>)Slot(d, 5))(d, &id) == 0 ? new string(id) : null;   // IMMDevice::GetId
        CoTaskMemFree((nint)id);
        dev = d;
        return s;
    }

    bool Open()
    {
        deviceId = DefaultId(out device);
        if (device == 0) return false;
        nint c = 0;
        Guid iid = IidAudioClient;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Slot(device, 3))(device, &iid, ClsctxAll, 0, &c) != 0) return false;   // IMMDevice::Activate
        client = c;

        var fmt = new WaveFormatEx { Tag = 3 /* IEEE float */, Channels = 2, SamplesPerSec = Rate, AvgBytesPerSec = Rate * 8, BlockAlign = 8, BitsPerSample = 32 };
        long duration = requestedMs * 10_000L;   // 100 ns units
        // IAudioClient::Initialize(shared, flags, buffer duration, periodicity 0, format, session)
        int hr = ((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormatEx*, Guid*, int>)Slot(client, 3))(
            client, 0, StreamEventCallback | StreamAutoConvertPcm | StreamSrcDefaultQuality, duration, 0, &fmt, null);
        if (hr != 0) return false;
        if (((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(client, 13))(client, ready.SafeWaitHandle.DangerousGetHandle()) != 0) return false;   // SetEventHandle
        uint frames;
        if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(client, 4))(client, &frames) != 0) return false;   // GetBufferSize
        bufferFrames = frames;
        bufferMs = (int)(frames * 1000L / Rate);
        nint rc = 0;
        iid = IidRenderClient;
        if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(client, 14))(client, &iid, &rc) != 0) return false;   // GetService
        renderClient = rc;
        if (!Fill(bufferFrames)) return false;   // start with a full buffer, not silence
        return ((delegate* unmanaged[Stdcall]<nint, int>)Slot(client, 10))(client) == 0;   // Start
    }

    /// <summary>Renders <paramref name="frames"/> into the device buffer; false if the device is gone.</summary>
    bool Fill(uint frames)
    {
        if (frames == 0) return true;
        float* dst;
        if (((delegate* unmanaged[Stdcall]<nint, uint, float**, int>)Slot(renderClient, 3))(renderClient, frames, &dst) != 0) return false;   // GetBuffer
        for (uint done = 0; done < frames;)
        {
            int n = (int)Math.Min(Chunk, frames - done);
            render(mix, n);
            for (int k = 0; k < n * 2; k++) dst[done * 2 + k] = Math.Clamp(mix[k], -1f, 1f);
            done += (uint)n;
        }
        return ((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Slot(renderClient, 4))(renderClient, frames, 0) == 0;   // ReleaseBuffer
    }

    /// <summary>Keeps the buffer topped up until the device goes away, another one becomes the default, or the app closes.</summary>
    void Pump()
    {
        long nextCheck = Environment.TickCount64 + 500;
        while (!stop)
        {
            ready.WaitOne(200);
            if (stop) return;
            uint padding;
            if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(client, 6))(client, &padding) != 0) return;   // GetCurrentPadding; fails once the device is unplugged
            if (!Fill(bufferFrames - padding)) return;
            if (Environment.TickCount64 >= nextCheck)
            {
                nextCheck = Environment.TickCount64 + 500;
                string? id = DefaultId(out nint d);
                Release(ref d);
                if (id != deviceId) return;   // user picked another output in Windows: move there
            }
        }
    }

    void Close()
    {
        if (client != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Slot(client, 11))(client);   // Stop
        Release(ref renderClient);
        Release(ref client);
        Release(ref device);
        deviceId = null;
    }

    public void Dispose()
    {
        stop = true;
        ready.Set();
        thread.Join(1000);
        ready.Dispose();
    }
}
