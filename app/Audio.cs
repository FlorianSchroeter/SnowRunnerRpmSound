using System.Runtime.InteropServices;

namespace SnowRunnerRpmSound;

/// <summary>A playing sound. Targets are set by the engine model; the mixer glides gain and rate towards them per sample.</summary>
sealed class Voice(Clip clip, bool loop, bool engineBus)
{
    public readonly Clip Clip = clip;
    public readonly bool Loop = loop, EngineBus = engineBus;
    public readonly double Step = (double)clip.Rate / WaveOut.Rate;
    public volatile float TargetGain;
    public volatile float TargetRate = 1;
    /// <summary>Stereo position −1 (left) … 1 (right); equal-power, center leaves both channels unchanged.</summary>
    public volatile float TargetPan;
    public float Gain, Rate = 1, Pan;
    public double Pos = loop ? Random.Shared.NextDouble() * clip.Frames : 0;
    public bool Done;
}

/// <summary>Mixes voices into stereo: engine loops through an engine envelope, everything through the master gain.</summary>
sealed class Mixer
{
    readonly Lock gate = new();
    Voice[] voices = [];
    float master, engine;
    float[] envE = [], envM = [];

    public volatile float MasterTarget;
    public volatile float EngineTarget;
    public volatile float EngineTc = 0.15f;
    public volatile float SmoothTc = 0.013f;

    public void Add(Voice v) { lock (gate) voices = [.. voices, v]; }

    /// <summary>Replaces all looping voices (truck switch); one-shots keep playing.</summary>
    public void SetLoops(IEnumerable<Voice> loops) { lock (gate) voices = [.. voices.Where(v => !v.Loop), .. loops]; }

    public void Render(float[] buf, int frames)
    {
        Array.Clear(buf, 0, frames * 2);
        if (envE.Length < frames) { envE = new float[frames]; envM = new float[frames]; }
        float rate = WaveOut.Rate;
        float aE = 1 - MathF.Exp(-1 / (EngineTc * rate)), aM = 1 - MathF.Exp(-1 / (0.05f * rate)), aS = 1 - MathF.Exp(-1 / (SmoothTc * rate));
        float te = EngineTarget, tm = MasterTarget;
        for (int i = 0; i < frames; i++)
        {
            engine += (te - engine) * aE;
            master += (tm - master) * aM;
            envE[i] = engine * master;
            envM[i] = master;
        }
        var vs = voices;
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
            var env = v.EngineBus ? envE : envM;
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

/// <summary>Plays a render callback through the Windows wave mapper (default device), 16-bit stereo, in 10 ms buffers.</summary>
sealed unsafe class WaveOut : IDisposable
{
    public const int Rate = 44100;
    const int Frames = 441;   // 10 ms per buffer
    readonly int Count;
    const int WhdrDone = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormatEx { public ushort Tag, Channels; public uint SamplesPerSec, AvgBytesPerSec; public ushort BlockAlign, BitsPerSample, Size; }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr { public nint Data; public uint BufferLength, BytesRecorded; public nint User; public uint Flags, Loops; public nint Next, Reserved; }

    [DllImport("winmm.dll")] static extern int waveOutOpen(out nint h, int device, ref WaveFormatEx fmt, nint callback, nint inst, int flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(nint h, WaveHdr* hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(nint h, WaveHdr* hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(nint h, WaveHdr* hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(nint h);
    [DllImport("winmm.dll")] static extern int waveOutClose(nint h);
    [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);
    [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(nint h);

    readonly Action<float[], int> render;
    readonly AutoResetEvent ready = new(false);
    readonly Thread thread;
    readonly WaveHdr* hdrs;
    readonly float[] mix = new float[Frames * 2];
    nint h;
    volatile bool stop;
    volatile int dropouts;

    /// <summary>How often the whole queue had been played before new audio arrived (audible as a crackle).</summary>
    public int Dropouts => dropouts;
    public int BufferMs => Count * 10;

    public WaveOut(Action<float[], int> render, int bufferMs)
    {
        this.render = render;
        Count = Math.Clamp(bufferMs / 10, 3, 30);
        var fmt = new WaveFormatEx { Tag = 1, Channels = 2, SamplesPerSec = Rate, AvgBytesPerSec = Rate * 4, BlockAlign = 4, BitsPerSample = 16 };
        int err = waveOutOpen(out h, -1, ref fmt, ready.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000 /* CALLBACK_EVENT */);
        if (err != 0) throw new InvalidOperationException($"waveOutOpen failed ({err})");
        hdrs = (WaveHdr*)NativeMemory.AllocZeroed((nuint)(Count * sizeof(WaveHdr)));
        for (int i = 0; i < Count; i++)
        {
            hdrs[i].Data = (nint)NativeMemory.AllocZeroed(Frames * 4);
            hdrs[i].BufferLength = Frames * 4;
            waveOutPrepareHeader(h, &hdrs[i], sizeof(WaveHdr));
            hdrs[i].Flags |= WhdrDone;   // free to fill
        }
        thread = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "audio" };
        thread.Start();
    }

    void Loop()
    {
        uint index = 0;
        nint mmcss = AvSetMmThreadCharacteristicsW("Pro Audio", ref index);   // Windows multimedia scheduler: precedence over normal threads, also the game's
        try { Run(); }
        finally { if (mmcss != 0) AvRevertMmThreadCharacteristics(mmcss); }
    }

    bool QueueEmpty()
    {
        for (int i = 0; i < Count; i++) if ((Volatile.Read(ref hdrs[i].Flags) & WhdrDone) == 0) return false;
        return true;
    }

    void Run()
    {
        bool started = false;
        while (!stop)
        {
            for (int i = 0; i < Count; i++)
            {
                if ((hdrs[i].Flags & WhdrDone) == 0) continue;
                render(mix, Frames);
                var dst = (short*)hdrs[i].Data;
                for (int k = 0; k < Frames * 2; k++) dst[k] = (short)(Math.Clamp(mix[k], -1f, 1f) * 32767);
                if (started && QueueEmpty()) dropouts++;   // everything played already: this buffer comes too late
                started = true;
                hdrs[i].Flags &= ~(uint)WhdrDone;
                waveOutWrite(h, &hdrs[i], sizeof(WaveHdr));
            }
            ready.WaitOne(20);
        }
    }

    public void Dispose()
    {
        stop = true;
        ready.Set();
        thread.Join(500);
        waveOutReset(h);
        for (int i = 0; i < Count; i++)
        {
            waveOutUnprepareHeader(h, &hdrs[i], sizeof(WaveHdr));
            NativeMemory.Free((void*)hdrs[i].Data);
        }
        NativeMemory.Free(hdrs);
        waveOutClose(h);
        ready.Dispose();
    }
}
