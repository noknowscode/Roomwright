namespace Roomwright.Core.Rendering;

/// <summary>
/// Linear radiance to display pixels: auto exposure from the log-average luminance (as a camera's
/// meter would), the scheme's exposure bias in stops, an ACES-style filmic curve that rolls off
/// highlights such as sunlit floors and bulbs, then sRGB encoding with a little dither against banding.
/// </summary>
public static class ToneMap
{
    /// <summary>The exposure multiplier that maps the image's log-average luminance to mid grey.</summary>
    public static double AutoExposure(float[] rgb)
    {
        double sum = 0;
        var count = rgb.Length / 3;
        for (var i = 0; i < count; i++)
        {
            var c = i * 3;
            var lum = 0.2126 * rgb[c] + 0.7152 * rgb[c + 1] + 0.0722 * rgb[c + 2];
            sum += Math.Log(1e-4 + Math.Max(0, lum));
        }
        var key = Math.Exp(sum / Math.Max(1, count));
        // Interiors read best a little brighter than mid grey; clamp so a black frame does not explode.
        return Math.Clamp(0.24 / Math.Max(key, 1e-4), 0.05, 400);
    }

    /// <summary>Encodes linear RGB as premultiplied, opaque BGRA8 pixels.</summary>
    public static byte[] ToBgra(float[] rgb, int width, int height, double exposure)
    {
        var pixels = new byte[width * height * 4];
        var e = (float)exposure;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var c = i * 3;
                var o = i * 4;
                var dither = (Bayer(x, y) - 0.5f) / 255f;
                pixels[o] = Encode(rgb[c + 2] * e, dither);
                pixels[o + 1] = Encode(rgb[c + 1] * e, dither);
                pixels[o + 2] = Encode(rgb[c] * e, dither);
                pixels[o + 3] = 255;
            }
        }
        return pixels;
    }

    private static byte Encode(float v, float dither)
    {
        if (!float.IsFinite(v) || v < 0)
        {
            v = 0;
        }
        // ACES filmic approximation (Narkowicz 2015).
        var mapped = v * (2.51f * v + 0.03f) / (v * (2.43f * v + 0.59f) + 0.14f);
        var srgb = mapped <= 0.0031308f ? mapped * 12.92f : 1.055f * MathF.Pow(mapped, 1 / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round((srgb + dither) * 255f), 0, 255);
    }

    private static float Bayer(int x, int y)
    {
        ReadOnlySpan<byte> m = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];
        return (m[(y & 3) * 4 + (x & 3)] + 0.5f) / 16f;
    }
}
