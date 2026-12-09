namespace Roomwright.Core.Rendering;

/// <summary>
/// An edge-aware à-trous wavelet filter (after Dammertz et al. 2010 and SVGF). The light reaching
/// each pixel is divided by its albedo first, so textures stay sharp while noise in the lighting is
/// smoothed; normals, depth and the per-pixel variance of the samples stop the filter at edges and
/// keep detail where the estimate is already clean. The albedo is multiplied back in at the end.
/// </summary>
public static class Denoiser
{
    private static readonly float[] Kernel = [1f / 16, 1f / 4, 3f / 8, 1f / 4, 1f / 16];

    /// <summary>Returns the denoised mean radiance (RGB, linear) of <paramref name="buffer"/>.</summary>
    public static float[] Run(RenderBuffer buffer, int iterations = 5, int parallelism = -1, CancellationToken cancel = default)
    {
        var w = buffer.Width;
        var h = buffer.Height;
        var n = w * h;
        var inv = 1f / Math.Max(1, buffer.Passes);

        var albedo = new float[n * 3];
        var normal = new float[n * 3];
        var depth = new float[n];
        var light = new float[n * 3];
        var variance = new float[n];
        for (var i = 0; i < n; i++)
        {
            var c = i * 3;
            var nx = buffer.Normal[c] * inv;
            var ny = buffer.Normal[c + 1] * inv;
            var nz = buffer.Normal[c + 2] * inv;
            var len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len > 1e-6f)
            {
                nx /= len;
                ny /= len;
                nz /= len;
            }
            normal[c] = nx;
            normal[c + 1] = ny;
            normal[c + 2] = nz;
            depth[i] = buffer.Depth[i] * inv;

            var lum = 0f;
            for (var k = 0; k < 3; k++)
            {
                var a = Math.Max(0.02f, buffer.Albedo[c + k] * inv);
                albedo[c + k] = a;
                light[c + k] = buffer.Color[c + k] * inv / a;
            }
            lum = Luminance(light, c);
            // Variance of the mean: (E[x²] − E[x]²) / N.
            variance[i] = Math.Max(0, buffer.LumSq[i] * inv - lum * lum) * inv;
        }

        variance = Blur3(variance, w, h);
        var gradient = DepthGradient(depth, w, h);
        var next = new float[n * 3];
        var nextVariance = new float[n];

        for (var it = 0; it < iterations; it++)
        {
            cancel.ThrowIfCancellationRequested();
            var step = 1 << it;
            var src = light;
            var dst = next;
            var srcVar = variance;
            var dstVar = nextVariance;
            Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, y =>
            {
                for (var x = 0; x < w; x++)
                {
                    var p = y * w + x;
                    var pc = p * 3;
                    var lumP = Luminance(src, pc);
                    var sigmaL = 4f * MathF.Sqrt(srcVar[p]) + 1e-3f;
                    float sr = 0, sg = 0, sb = 0, sw = 0, sv = 0;
                    for (var j = -2; j <= 2; j++)
                    {
                        var qy = y + j * step;
                        if (qy < 0 || qy >= h)
                        {
                            continue;
                        }
                        for (var i = -2; i <= 2; i++)
                        {
                            var qx = x + i * step;
                            if (qx < 0 || qx >= w)
                            {
                                continue;
                            }
                            var q = qy * w + qx;
                            var qc = q * 3;
                            var k = Kernel[i + 2] * Kernel[j + 2];

                            var dot = normal[pc] * normal[qc] + normal[pc + 1] * normal[qc + 1] + normal[pc + 2] * normal[qc + 2];
                            var wn = MathF.Pow(Math.Max(0, dot), 64);
                            var dist = MathF.Sqrt(i * i + j * j) * step;
                            var wz = MathF.Exp(-MathF.Abs(depth[p] - depth[q]) / (gradient[p] * dist * 1.5f + 1e-3f));
                            var wl = MathF.Exp(-MathF.Abs(lumP - Luminance(src, qc)) / sigmaL);
                            var weight = k * wn * wz * wl;

                            sr += src[qc] * weight;
                            sg += src[qc + 1] * weight;
                            sb += src[qc + 2] * weight;
                            sv += srcVar[q] * weight * weight;
                            sw += weight;
                        }
                    }
                    if (sw > 1e-8f)
                    {
                        dst[pc] = sr / sw;
                        dst[pc + 1] = sg / sw;
                        dst[pc + 2] = sb / sw;
                        dstVar[p] = sv / (sw * sw);
                    }
                    else
                    {
                        dst[pc] = src[pc];
                        dst[pc + 1] = src[pc + 1];
                        dst[pc + 2] = src[pc + 2];
                        dstVar[p] = srcVar[p];
                    }
                }
            });
            (light, next) = (next, light);
            (variance, nextVariance) = (nextVariance, variance);
        }

        for (var i = 0; i < n * 3; i++)
        {
            light[i] *= albedo[i];
        }
        return light;
    }

    /// <summary>The noisy mean radiance, for progressive previews.</summary>
    public static float[] Mean(RenderBuffer buffer)
    {
        var inv = 1f / Math.Max(1, buffer.Passes);
        var result = new float[buffer.Color.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = buffer.Color[i] * inv;
        }
        return result;
    }

    private static float Luminance(float[] rgb, int c) => 0.2126f * rgb[c] + 0.7152f * rgb[c + 1] + 0.0722f * rgb[c + 2];

    private static float[] Blur3(float[] v, int w, int h)
    {
        var result = new float[v.Length];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float sum = 0, weight = 0;
                for (var j = -1; j <= 1; j++)
                {
                    for (var i = -1; i <= 1; i++)
                    {
                        var qx = x + i;
                        var qy = y + j;
                        if (qx < 0 || qy < 0 || qx >= w || qy >= h)
                        {
                            continue;
                        }
                        var k = (i == 0 ? 2f : 1f) * (j == 0 ? 2f : 1f);
                        sum += v[qy * w + qx] * k;
                        weight += k;
                    }
                }
                result[y * w + x] = sum / weight;
            }
        }
        return result;
    }

    /// <summary>Per-pixel depth change to the neighbours, so sloped floors are not read as edges.</summary>
    private static float[] DepthGradient(float[] depth, int w, int h)
    {
        var g = new float[depth.Length];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var p = y * w + x;
                // The smaller of the forward and backward differences: at an object edge one side is the
                // surface itself, so the edge does not read as a steep slope.
                var dx = Math.Min(x + 1 < w ? MathF.Abs(depth[p + 1] - depth[p]) : float.MaxValue, x > 0 ? MathF.Abs(depth[p] - depth[p - 1]) : float.MaxValue);
                var dy = Math.Min(y + 1 < h ? MathF.Abs(depth[p + w] - depth[p]) : float.MaxValue, y > 0 ? MathF.Abs(depth[p] - depth[p - w]) : float.MaxValue);
                g[p] = Math.Min(Math.Max(dx, dy), depth[p] * 0.05f);
            }
        }
        return g;
    }
}
