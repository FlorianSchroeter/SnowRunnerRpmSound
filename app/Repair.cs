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
        double pos = 0, period = (double)n / sr;
        while (pos < n - 1)
        {
            double c = Interp(pos / sr, r.KnotT, r.KnotC, period);
            int i = (int)pos; float f = (float)(pos - i);
            outL.Add(src[i * 2] * (1 - f) + src[(i + 1) * 2] * f);
            outR.Add(src[i * 2 + 1] * (1 - f) + src[(i + 1) * 2 + 1] * f);
            while (hits.Count < r.Cuts.Length && pos >= r.Cuts[hits.Count] * sr) hits.Add(outL.Count);
            pos += Math.Pow(2, (r.Target - c) / 1200);
        }
        float[] l = [.. outL], rt = [.. outR];
        // 2. Cut out each drop (last first, so earlier positions stay valid) and crossfade the ends.
        for (int k = hits.Count - 1; k >= 0; k--)
        {
            if (k >= r.Gap.Length || k >= r.Shift.Length) continue;
            (l, rt) = CutAndFade(l, rt, hits[k], (int)(r.Gap[k] * sr), r.Shift[k], (int)(r.Fade * sr));
        }
        // 3. Even out slow level changes.
        LevelEven(l, rt, sr);
        var data = new float[l.Length * 2];
        for (int i = 0; i < l.Length; i++) { data[i * 2] = l[i]; data[i * 2 + 1] = rt[i]; }
        return new(data, sr);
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
