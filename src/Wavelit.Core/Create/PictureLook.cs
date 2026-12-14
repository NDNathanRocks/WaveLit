namespace Wavelit.Core.Create;

/// <summary>What a picture looks like, measured from its pixels (0..1 each).</summary>
public sealed record PictureTraits(
    double Brightness,
    double Saturation,
    /// <summary>Share of colourful pixels in each hue family (they add up to at most 1).</summary>
    double Pink, double Warm, double Yellow, double Green, double Blue, double Purple)
{
    public bool IsNight => Brightness < 0.32;
    public bool IsMuted => Saturation < 0.18;
}

/// <summary>
/// "Bring a picture to life" (round 15): reads a picture's mood from its pixels, suggests the overlays that suit it,
/// and gives it a gentle auto-tone before Real-ESRGAN sharpens it to the screens. No AI service and no network: the
/// overlays are Wavelit's own, chosen by colour and light.
/// </summary>
public static class PictureLook
{
    /// <summary>Measures a picture from raw RGB24 pixels; samples at most about 40,000 of them.</summary>
    public static PictureTraits Analyze(ReadOnlySpan<byte> rgb, int width, int height)
    {
        if (width <= 0 || height <= 0 || rgb.Length < width * height * 3) throw new ArgumentException("Pixel buffer too small.", nameof(rgb));
        int step = Math.Max(1, (int)Math.Sqrt(width * (double)height / 40_000));
        double light = 0, sat = 0, n = 0, colourful = 0;
        double pink = 0, warm = 0, yellow = 0, green = 0, blue = 0, purple = 0;
        for (int y = 0; y < height; y += step)
        {
            for (int x = 0; x < width; x += step)
            {
                int i = (y * width + x) * 3;
                double r = rgb[i] / 255.0, g = rgb[i + 1] / 255.0, b = rgb[i + 2] / 255.0;
                double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                double s = max <= 0 ? 0 : (max - min) / max;
                light += 0.2126 * r + 0.7152 * g + 0.0722 * b;
                sat += s * max; // dark pixels barely count as colourful
                n++;
                double weight = s * max;
                if (weight < 0.12) continue;
                colourful += weight;
                double h = Hue(r, g, b, max, min);
                switch (h)
                {
                    case >= 290 and < 345: pink += weight; break;
                    case >= 345 or < 45: warm += weight; break;
                    case < 70: yellow += weight; break;
                    case < 170: green += weight; break;
                    case < 260: blue += weight; break;
                    default: purple += weight; break;
                }
            }
        }
        double total = Math.Max(n, 1);
        return new PictureTraits(light / total, sat / total,
            pink / total, warm / total, yellow / total, green / total, blue / total, purple / total);
    }

    /// <summary>The three overlays that suit the picture best, best first (ids from <c>InteractiveSettings.Styles</c>).</summary>
    public static IReadOnlyList<string> SuggestOverlays(PictureTraits t)
    {
        bool night = t.IsNight, day = t.Brightness > 0.55;
        var score = new Dictionary<string, double>
        {
            ["petals"] = t.Pink * 6 + (t.Pink > 0.08 ? 1 : 0),
            ["fireflies"] = (night ? 0.8 : 0) + t.Green * 3 + t.Yellow * 2,
            ["stardust"] = (night ? 0.9 : 0.2) + t.Blue * 1.5 + t.Purple * 1.5,
            ["constellation"] = (t.Brightness < 0.2 ? 0.9 : 0) + t.Blue * 1.2,
            ["snowfall"] = (t.Blue + (t.IsMuted ? 0.15 : 0)) * 2.2 + (t.Warm < 0.03 ? 0.3 : 0) - t.Warm * 3,
            ["embers"] = t.Warm * 5 + (night ? 0.3 : 0) - t.Blue * 2,
            ["lightrays"] = (day ? 0.7 : 0) + t.Yellow * 3 + t.Warm * 1.5,
            ["bokeh"] = t.Saturation * 1.6 + (night ? 0.4 : 0) + t.Purple * 2,
            ["droplets"] = (t.IsMuted && !t.IsNight ? 0.6 : 0) + t.Blue * 1.2,
            ["aurora"] = (night ? 0.5 : 0) + t.Green * 2 + t.Purple * 2,
            ["cinematic"] = 0.35 + (t.IsMuted ? 0.3 : 0),
        };
        return score.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(3).Select(kv => kv.Key).ToList();
    }

    /// <summary>
    /// A gentle auto-tone in place: stretches the light range when the picture is flat or hazy (never more than 1.5x),
    /// then adds a little vibrance that spares skin-like, already-saturated colours. Full-range pictures barely change.
    /// </summary>
    public static void AutoTone(Span<byte> rgb, int width, int height)
    {
        int count = width * height;
        if (count <= 0 || rgb.Length < count * 3) throw new ArgumentException("Pixel buffer too small.", nameof(rgb));
        Span<int> histogram = stackalloc int[256];
        for (int i = 0; i < count; i++)
        {
            int p = i * 3;
            histogram[(rgb[p] * 54 + rgb[p + 1] * 183 + rgb[p + 2] * 19) >> 8]++;
        }
        int lo = Percentile(histogram, count, 0.005), hi = Percentile(histogram, count, 0.995);
        // Stretch around the middle of the used range so the picture keeps its overall brightness, then slide the range
        // back inside 0..255 if the stretch pushed one end out.
        double gain = hi - lo < 8 ? 1 : Math.Clamp(255.0 / (hi - lo), 1, 1.5);
        double centre = (lo + hi) / 2.0;
        double newLo = centre - (centre - lo) * gain, newHi = centre + (hi - centre) * gain;
        double shift = newLo < 0 ? -newLo : newHi > 255 ? 255 - newHi : 0;
        for (int i = 0; i < count; i++)
        {
            int p = i * 3;
            double r = centre + (rgb[p] - centre) * gain + shift, g = centre + (rgb[p + 1] - centre) * gain + shift, b = centre + (rgb[p + 2] - centre) * gain + shift;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double mean = (r + g + b) / 3;
            double boost = 0.14 * (1 - Math.Clamp((max - min) / 255.0, 0, 1));
            rgb[p] = Clamp(mean + (r - mean) * (1 + boost));
            rgb[p + 1] = Clamp(mean + (g - mean) * (1 + boost));
            rgb[p + 2] = Clamp(mean + (b - mean) * (1 + boost));
        }
    }

    private static int Percentile(ReadOnlySpan<int> histogram, int count, double fraction)
    {
        long target = (long)(count * fraction), seen = 0;
        for (int v = 0; v < 256; v++)
        {
            seen += histogram[v];
            if (seen > target) return v;
        }
        return 255;
    }

    private static byte Clamp(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    private static double Hue(double r, double g, double b, double max, double min)
    {
        double d = max - min;
        if (d <= 0) return 0;
        double h = max == r ? (g - b) / d % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }
}
