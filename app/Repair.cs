using System.Numerics;

namespace SnowRunnerRpmSound;

/// <summary>
/// Repair recipe for one engine loop, made offline by the (private) recipe tool: pitch correction curve (cents over input seconds),
/// drops to cut out, and how to crossfade the ends. Only applied to the exact sound file it was made for (CRC).
/// </summary>
sealed class LoopRepair
{
    public uint Crc { get; set; }
    public double[] KnotT { get; set; } = [];
    public double[] KnotC { get; set; } = [];
    public double Target { get; set; }
    public double[] Cuts { get; set; } = [];   // input seconds of each drop
    public double Fade { get; set; } = 1.0;    // crossfade seconds
    public double[] Gap { get; set; } = [];    // seconds kept clear on each side of a drop
    public int[] Shift { get; set; } = [];     // samples the part after a drop is shifted to line up
    public double LoopFrom { get; set; }       // input seconds where the loop starts; what comes before is dropped
    public double LoopFade { get; set; }       // seconds the end fades into the start; 0 = the ends just meet
    public bool SplitNoise { get; set; }       // only the engine tone is corrected, the background noise keeps its own pitch
    public double NoiseLevel { get; set; } = 1;   // with SplitNoise: how much of the noise goes back in, 1 = all
    public double[] GoodPart { get; set; } = [];  // with SplitNoise: from and to in seconds of the finished loop; the whole tone gets this part's color
}

/// <summary>Applies a repair: same steps as the offline prototype (resample to constant pitch, cut and crossfade each drop, even out the level).</summary>
static class LoopRepairs
{
    public static Clip Apply(Clip clip, LoopRepair r)
    {
        int n = clip.Frames, sr = clip.Rate;
        var src = clip.Data;
        // 1. Variable-speed read: every part plays at the target pitch; remember where each drop lands in the output.
        var outL = new List<float>(n); var outR = new List<float>(n);
        var hits = new List<int>();
        var readAt = new List<double>(n);   // input position of each output sample
        double pos = 0, period = (double)n / sr;
        while (pos < n - 1)
        {
            double c = Interp(pos / sr, r.KnotT, r.KnotC, period);
            int i = (int)pos; float f = (float)(pos - i);
            readAt.Add(pos);
            outL.Add(src[i * 2] * (1 - f) + src[(i + 1) * 2] * f);
            outR.Add(src[i * 2 + 1] * (1 - f) + src[(i + 1) * 2 + 1] * f);
            while (hits.Count < r.Cuts.Length && pos >= r.Cuts[hits.Count] * sr) hits.Add(outL.Count);
            pos += Math.Pow(2, (r.Target - c) / 1200);
        }
        float[] l = [.. outL], rt = [.. outR];
        float[] noiseL = [], noiseR = [];
        double power = Power(l, rt);
        if (r.SplitNoise)
        {
            (noiseL, noiseR) = ToneNoise.TakeNoise(l, rt, sr);   // l and rt keep the tone
            if (r.NoiseLevel < 1) ToneNoise.TakeNoise(l, rt, sr);   // one pass leaves about half of it
            noiseL = OwnSpeed(noiseL, readAt, n); noiseR = OwnSpeed(noiseR, readAt, n);
        }
        // 2. Cut out each drop (last first, so earlier positions stay valid) and crossfade the ends.
        for (int k = hits.Count - 1; k >= 0; k--)
        {
            if (k >= r.Gap.Length || k >= r.Shift.Length) continue;
            int gap = (int)(r.Gap[k] * sr), x = (int)(r.Fade * sr);
            if (r.SplitNoise && hits[k] - gap > 0 && hits[k] + gap + r.Shift[k] < readAt.Count)
            {
                // The same part of the recording, since rests of the drop end up in the noise.
                int from = (int)readAt[hits[k] - gap], to = (int)readAt[hits[k] + gap + r.Shift[k]];
                (noiseL, noiseR) = CutAndFade(noiseL, noiseR, from, 0, to - from, Math.Min(x, from));
            }
            (l, rt) = CutAndFade(l, rt, hits[k], gap, r.Shift[k], x);
        }
        if (r.LoopFade > 0)
        {
            int start = readAt.FindIndex(p => p >= r.LoopFrom * sr), x = (int)(r.LoopFade * sr);
            (l, rt) = (FadeLoop(l, start, x), FadeLoop(rt, start, x));
            if (r.SplitNoise) (noiseL, noiseR) = (FadeLoop(noiseL, (int)(r.LoopFrom * sr), x), FadeLoop(noiseR, (int)(r.LoopFrom * sr), x));
        }
        if (r.SplitNoise)
        {
            if (r.GoodPart is [var from, var to]) ToneNoise.MatchColor(l, rt, sr, from, to);
            LevelEven(l, rt, sr);   // the tone alone first, so weak parts don't sink into the noise
            noiseL = FitLength(noiseL, l.Length, sr); noiseR = FitLength(noiseR, l.Length, sr);
            for (int i = 0; i < l.Length; i++) { l[i] += (float)r.NoiseLevel * noiseL[i]; rt[i] += (float)r.NoiseLevel * noiseR[i]; }
            float gain = (float)Math.Sqrt(power / Math.Max(1e-12, Power(l, rt)));   // the split parts add up quieter than the original
            for (int i = 0; i < l.Length; i++) { l[i] *= gain; rt[i] *= gain; }
        }
        // 3. Even out slow level changes.
        LevelEven(l, rt, sr);
        var data = new float[l.Length * 2];
        for (int i = 0; i < l.Length; i++) { data[i * 2] = l[i]; data[i * 2 + 1] = rt[i]; }
        return new(data, sr);
    }

    // Drops everything before start; the last x samples fade out over the new beginning.
    static float[] FadeLoop(float[] a, int start, int x)
    {
        if (start < 0 || a.Length - start < 2 * x) return a;
        var res = a[start..^x];
        for (int i = 0; i < x; i++)
        {
            double w = Math.PI / 2 * i / x;
            res[i] = (float)(res[i] * Math.Sin(w) + a[a.Length - x + i] * Math.Cos(w));
        }
        return res;
    }

    static double Power(float[] l, float[] r)
    {
        double sum = 0;
        for (int i = 0; i < l.Length; i++) sum += l[i] * l[i] + r[i] * r[i];
        return sum / l.Length;
    }

    // Undoes the variable-speed read: back to the input's n samples.
    static float[] OwnSpeed(float[] x, List<double> readAt, int n)
    {
        var res = new float[n];
        for (int i = 0, k = 0; i < n; i++)
        {
            while (k < readAt.Count - 2 && readAt[k + 1] <= i) k++;
            double f = Math.Clamp((i - readAt[k]) / (readAt[k + 1] - readAt[k]), 0, 1);
            res[i] = (float)(x[k] * (1 - f) + x[k + 1] * f);
        }
        return res;
    }

    // Shortens or extends a noise loop to length with one crossfade in the middle.
    static float[] FitLength(float[] x, int length, int sr)
    {
        int cut = x.Length - length, fade = Math.Min((int)(sr * 0.8), length / 4), a = (length - fade) / 2;
        if (cut == 0 || a + cut < 0) return cut == 0 ? x : [.. x, .. new float[-cut]];
        var res = new float[length];
        for (int i = 0; i < length; i++)
        {
            double w = Math.Clamp((i - a) / (double)fade, 0, 1) * Math.PI / 2;
            res[i] = i < a ? x[i] : i >= a + fade ? x[i + cut] : (float)(x[i] * Math.Cos(w) + x[i + cut] * Math.Sin(w));
        }
        return res;
    }

    static (float[], float[]) CutAndFade(float[] l, float[] r, int at, int g, int shift, int x)
    {
        int aEnd = at - g, bStart = at + g + shift;
        if (aEnd - x < 0 || bStart < 0 || bStart + x >= l.Length) return (l, r);
        int len = aEnd - x + x + (l.Length - bStart - x);
        var nl = new float[len]; var nr = new float[len];
        Array.Copy(l, nl, aEnd - x); Array.Copy(r, nr, aEnd - x);
        for (int i = 0; i < x; i++)
        {
            double w = Math.Sin(Math.PI / 2 * i / (x - 1)), v = Math.Sin(Math.PI / 2 * (x - 1 - i) / (x - 1));   // fade in / fade out
            nl[aEnd - x + i] = (float)(l[aEnd - x + i] * v + l[bStart + i] * w);
            nr[aEnd - x + i] = (float)(r[aEnd - x + i] * v + r[bStart + i] * w);
        }
        Array.Copy(l, bStart + x, nl, aEnd, l.Length - bStart - x);
        Array.Copy(r, bStart + x, nr, aEnd, r.Length - bStart - x);
        return (nl, nr);
    }

    // Gain curve from the level per 20 ms, averaged over 0.4 s (circular), towards the median level.
    static void LevelEven(float[] l, float[] r, int sr)
    {
        int f = (int)(sr * 0.02), n = l.Length / f, k = 20;
        if (n < k * 2) return;
        var env = new double[n];
        for (int j = 0; j < n; j++)
        {
            double s = 0;
            for (int i = j * f; i < (j + 1) * f; i++) { double m = (l[i] + r[i]) * 0.5 * 32768; s += m * m; }
            env[j] = 20 * Math.Log10(Math.Sqrt(s / f) + 1);
        }
        var sm = new double[n];
        for (int j = 0; j < n; j++)
        {
            double s = 0;
            for (int q = j - 10; q < j + 10; q++) s += env[((q % n) + n) % n];
            sm[j] = s / k;
        }
        double med = sm.Order().ElementAt(n / 2);
        var gt = new double[n]; var gv = new double[n];
        for (int j = 0; j < n; j++) { gt[j] = (j + 0.5) * f; gv[j] = Math.Pow(10, (med - sm[j]) / 20); }
        for (int i = 0; i < l.Length; i++)
        {
            float g = (float)Interp(i, gt, gv, l.Length);
            l[i] *= g; r[i] *= g;
        }
    }

    // Linear interpolation with wrap-around (like numpy.interp with period); xs sorted within one period.
    static double Interp(double x, double[] xs, double[] ys, double period)
    {
        int n = xs.Length;
        if (n == 0) return 0;
        x = ((x % period) + period) % period;
        int hi = Array.BinarySearch(xs, x);
        if (hi >= 0) return ys[hi];
        hi = ~hi;
        double x0, y0, x1, y1;
        if (hi == 0) { x0 = xs[n - 1] - period; y0 = ys[n - 1]; x1 = xs[0]; y1 = ys[0]; }
        else if (hi == n) { x0 = xs[n - 1]; y0 = ys[n - 1]; x1 = xs[0] + period; y1 = ys[0]; }
        else { x0 = xs[hi - 1]; y0 = ys[hi - 1]; x1 = xs[hi]; y1 = ys[hi]; }
        return x1 == x0 ? y0 : y0 + (y1 - y0) * (x - x0) / (x1 - x0);
    }
}

/// <summary>Splits a loop of constant pitch into engine tone (steady lines in the spectrum) and background noise (the rest).</summary>
static class ToneNoise
{
    const int Size = 16384, Hop = 2048;
    static readonly double[] window = [.. Enumerable.Range(0, Size).Select(i => 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size))];

    // Sample position of a frame's value, circular like the loop.
    static int At(int frame, int i, int n) => (((frame * Hop + i - Size / 2) % n) + n) % n;

    // Both channels in one transform: left = real part, right = imaginary part.
    static Complex[] Spectrum(float[] l, float[] r, int frame)
    {
        var z = new Complex[Size];
        for (int i = 0; i < Size; i++) { int p = At(frame, i, l.Length); z[i] = new(l[p] * window[i], r[p] * window[i]); }
        Transform(z, inverse: false);
        return z;
    }

    // Adds the frames (already transformed back) up to two channels of n samples.
    static (float[], float[]) Join(Complex[][] frames, int n)
    {
        double[] l = new double[n], r = new double[n], weight = new double[n];
        for (int t = 0; t < frames.Length; t++)
            for (int i = 0; i < Size; i++)
            {
                int p = At(t, i, n);
                l[p] += frames[t][i].Real * window[i]; r[p] += frames[t][i].Imaginary * window[i]; weight[p] += window[i] * window[i];
            }
        return ([.. l.Select((v, i) => (float)(v / weight[i]))], [.. r.Select((v, i) => (float)(v / weight[i]))]);
    }

    /// <summary>Removes the noise from both channels and returns it.</summary>
    public static (float[], float[]) TakeNoise(float[] l, float[] r, int sr)
    {
        int n = l.Length, frames = (n + Hop - 1) / Hop, bins = Size / 2 + 1;
        var spectra = new Complex[frames][];
        var level = new float[frames][];
        Parallel.For(0, frames, t =>
        {
            var z = spectra[t] = Spectrum(l, r, t);
            var m = level[t] = new float[bins];
            for (int k = 0; k < bins; k++)
            {
                Complex a = z[k], b = Complex.Conjugate(z[(Size - k) % Size]);
                m[k] = (float)(((a + b) / 2).Magnitude + ((a - b) / 2).Magnitude);
            }
        });

        // Steady over 1.2 s = tone, similar to its neighbors within 60 Hz = noise.
        var steady = new float[bins][];
        Parallel.For(0, bins, k =>
        {
            var row = new float[frames];
            for (int t = 0; t < frames; t++) row[t] = level[t][k];
            steady[k] = Median(row, (int)(1.2 * sr / Hop) | 1, circular: true);
        });
        Parallel.For(0, frames, t =>
        {
            var around = Median(level[t], (int)(60.0 * Size / sr) | 1, circular: false);
            var z = spectra[t];
            for (int k = 0; k < bins; k++)
            {
                double tone = steady[k][t] * (double)steady[k][t], noise = 1.5 * around[k];
                double keep = tone / (tone + noise * noise + 1e-18);
                z[k] *= keep;
                if (k > 0 && k < Size / 2) z[Size - k] *= keep;
            }
            Transform(z, inverse: true);
        });

        var (tl, tr) = Join(spectra, n);
        float[] nl = new float[n], nr = new float[n];
        for (int i = 0; i < n; i++)
        {
            nl[i] = l[i] - tl[i]; nr[i] = r[i] - tr[i];
            l[i] = tl[i]; r[i] = tr[i];
        }
        return (nl, nr);
    }

    /// <summary>Gives the whole loop the tone color of one good part: every frequency gets the level it has there, changed by 12 dB at most.</summary>
    public static void MatchColor(float[] l, float[] r, int sr, double from, double to)
    {
        int n = l.Length, frames = (n + Hop - 1) / Hop, bins = Size / 2 + 1;
        int near = (int)(0.25 * sr / Hop), first = (int)(from * sr / Hop), last = Math.Min(frames - 1, (int)(to * sr / Hop));
        if (first > last) return;
        var spectra = new Complex[frames][];
        var level = new double[frames][];   // power around each frequency: +-14 Hz, wider higher up
        Parallel.For(0, frames, t =>
        {
            var z = spectra[t] = Spectrum(l, r, t);
            var sum = new double[bins + 1];
            for (int k = 0; k < bins; k++)
            {
                var b = z[(Size - k) % Size];
                sum[k + 1] = sum[k] + z[k].Real * z[k].Real + z[k].Imaginary * z[k].Imaginary + b.Real * b.Real + b.Imaginary * b.Imaginary;
            }
            var m = level[t] = new double[bins];
            for (int k = 0; k < bins; k++)
            {
                int w = (int)Math.Max(14.0 * Size / sr, k * 0.08), a = Math.Max(0, k - w), b = Math.Min(bins, k + w + 1);
                m[k] = (sum[b] - sum[a]) / (b - a) + 1e-12;
            }
        });
        Parallel.For(0, frames, t =>
        {
            var z = spectra[t];
            for (int k = 0; k < bins; k++)
            {
                double here = 0, good = 0;
                for (int q = t - near; q <= t + near; q++) here += level[((q % frames) + frames) % frames][k];
                for (int q = first; q <= last; q++) good += level[q][k];
                double gain = Math.Clamp(Math.Sqrt(good / (last - first + 1) / (here / (2 * near + 1))), 0.25, 4);
                z[k] *= gain;
                if (k > 0 && k < Size / 2) z[Size - k] *= gain;
            }
            Transform(z, inverse: true);
        });
        var (tl, tr) = Join(spectra, n);
        tl.CopyTo(l, 0); tr.CopyTo(r, 0);
    }

    // Running median over size values (odd); outside the ends: wraps around or repeats the end value.
    static float[] Median(float[] x, int size, bool circular)
    {
        int n = x.Length, half = size / 2;
        float At(int i) => x[circular ? ((i % n) + n) % n : Math.Clamp(i, 0, n - 1)];
        var sorted = new float[size];
        for (int i = 0; i < size; i++) sorted[i] = At(i - half);
        Array.Sort(sorted);
        var res = new float[n];
        for (int i = 0; i < n; i++)
        {
            res[i] = sorted[half];
            float add = At(i + half + 1);
            int p = Array.BinarySearch(sorted, At(i - half));
            while (p < size - 1 && sorted[p + 1] < add) { sorted[p] = sorted[p + 1]; p++; }
            while (p > 0 && sorted[p - 1] > add) { sorted[p] = sorted[p - 1]; p--; }
            sorted[p] = add;
        }
        return res;
    }

    // FFT in place; the length is a power of two.
    static void Transform(Complex[] z, bool inverse)
    {
        int n = z.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (z[i], z[j]) = (z[j], z[i]);
        }
        var turn = new Complex[n / 2];
        for (int i = 0; i < turn.Length; i++) turn[i] = Complex.FromPolarCoordinates(1, (inverse ? 2 : -2) * Math.PI * i / n);
        for (int len = 2; len <= n; len <<= 1)
            for (int i = 0, step = n / len; i < n; i += len)
                for (int k = 0; k < len / 2; k++)
                {
                    Complex a = z[i + k], b = z[i + k + len / 2] * turn[k * step];
                    z[i + k] = a + b; z[i + k + len / 2] = a - b;
                }
        if (inverse) for (int i = 0; i < n; i++) z[i] /= n;
    }
}
