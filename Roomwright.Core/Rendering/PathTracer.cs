using Roomwright.Core.Catalog;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Scene;

namespace Roomwright.Core.Rendering;

/// <summary>
/// Accumulated samples for one render: radiance, plus first-hit albedo, normal and depth that the
/// denoiser uses as edge guides. Sums, divided by <see cref="Passes"/> when read.
/// </summary>
public sealed class RenderBuffer(int width, int height)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public float[] Color { get; } = new float[width * height * 3];
    public float[] Albedo { get; } = new float[width * height * 3];
    public float[] Normal { get; } = new float[width * height * 3];
    public float[] Depth { get; } = new float[width * height];
    /// <summary>Sum of squared sample luminance, for the denoiser's per-pixel variance.</summary>
    public float[] LumSq { get; } = new float[width * height];
    public int Passes { get; set; }
}

/// <summary>
/// A unidirectional path tracer over <see cref="RenderScene"/>. Each path vertex gathers direct
/// light by next-event estimation: the sun (a small disk, for soft shadow edges), one lamp, and,
/// inside rooms, the sky seen through exterior windows and doors (portals). Materials are a
/// Lambert base under a Fresnel-weighted glossy coat, or a glossy metal; window glass is a thin
/// pane that reflects at grazing angles. Deterministic for a given pass index.
/// </summary>
public sealed class PathTracer
{
    private const double MaxIndirect = 6;
    private readonly RenderScene _scene;
    private readonly Camera _camera;
    private readonly int _width;
    private readonly int _height;
    private readonly int _maxBounces;
    private readonly double[] _portalCdf;
    private readonly double _portalArea;
    private readonly MaterialDef[] _materials;
    private readonly Vec3[] _averageAlbedo;

    public PathTracer(RenderScene scene, CameraPose pose, bool straightVerticals, int width, int height, int maxBounces)
    {
        _scene = scene;
        _width = width;
        _height = height;
        _maxBounces = maxBounces;
        _camera = new Camera(pose, (double)width / height, straightVerticals);
        _materials = [.. Materials.All];
        _averageAlbedo = [.. _materials.Select(Textures.Average)];
        _portalCdf = new double[scene.Portals.Count];
        for (var i = 0; i < scene.Portals.Count; i++)
        {
            _portalArea += scene.Portals[i].Area;
            _portalCdf[i] = _portalArea;
        }
    }

    /// <summary>Adds one sample to every pixel of row <paramref name="y"/>.</summary>
    public void TraceRow(RenderBuffer buffer, int y, int pass)
    {
        for (var x = 0; x < _width; x++)
        {
            var rng = new Rng(x, y, pass);
            var ndcX = (x + rng.Next()) / _width * 2 - 1;
            var ndcY = 1 - (y + rng.Next()) / _height * 2;
            var ray = _camera.RayAt(ndcX, ndcY);
            var sample = TracePath(ray, ref rng, out var albedo, out var normal, out var depth);

            var i = y * _width + x;
            var c = i * 3;
            buffer.Color[c] += (float)sample.X;
            buffer.Color[c + 1] += (float)sample.Y;
            buffer.Color[c + 2] += (float)sample.Z;
            buffer.Albedo[c] += (float)albedo.X;
            buffer.Albedo[c + 1] += (float)albedo.Y;
            buffer.Albedo[c + 2] += (float)albedo.Z;
            buffer.Normal[c] += (float)normal.X;
            buffer.Normal[c + 1] += (float)normal.Y;
            buffer.Normal[c + 2] += (float)normal.Z;
            buffer.Depth[i] += (float)depth;
            var lum = sample.Luminance / Math.Max(albedo.Luminance, 0.02);
            buffer.LumSq[i] += (float)(lum * lum);
        }
    }

    private Vec3 TracePath(Ray ray, ref Rng rng, out Vec3 firstAlbedo, out Vec3 firstNormal, out double firstDepth)
    {
        var sky = _scene.Sky;
        var radiance = Vec3.Zero;
        var throughput = Vec3.One;
        var specular = true;    // the last bounce took the glossy lobe: bulbs and sky are not light-sampled for it
        var sharp = true;       // ...and it was mirror-like: the sun disk too
        var fromInside = false; // diffuse escapes from inside are already counted by the portal samples
        var haveAov = false;
        var aovTint = Vec3.One;
        firstAlbedo = Vec3.One;
        firstNormal = -ray.Dir;
        firstDepth = 1000;
        var distance = 0.0;

        for (var bounce = 0; bounce <= _maxBounces; bounce++)
        {
            if (!_scene.Trace(ray, 1e9, out var hit) || hit.Prim is null)
            {
                if (specular || !fromInside)
                {
                    var env = sky.Sky(ray.Dir) + (sharp ? sky.SunDisk(ray.Dir) : Vec3.Zero);
                    radiance += Clamp(throughput * env, bounce);
                }
                break;
            }

            distance += hit.T;
            var surface = hit.Prim.Surface;
            var n = hit.Normal;
            if (Vec3.Dot(n, ray.Dir) > 0)
            {
                n = -n;
            }
            var p = hit.Point;

            if (surface.Kind == SurfaceKind.Glass)
            {
                // A thin pane: Fresnel reflection, otherwise straight through with a faint tint.
                var cos = Math.Abs(Vec3.Dot(ray.Dir, n));
                var f = Schlick(0.04, cos);
                if (rng.Next() < f)
                {
                    ray = new Ray(p + n * 1e-3, Vec3.Reflect(ray.Dir, n));
                    specular = true;
                    sharp = true;
                }
                else
                {
                    throughput *= new Vec3(0.94, 0.96, 0.96);
                    ray = new Ray(p + ray.Dir * 1e-3, ray.Dir);
                }
                continue;
            }

            if (surface.Kind == SurfaceKind.Emitter)
            {
                if (specular)
                {
                    radiance += Clamp(throughput * surface.Emission, bounce);
                }
                if (!haveAov)
                {
                    firstAlbedo = Vec3.One;
                    firstNormal = n;
                    firstDepth = distance;
                }
                break;
            }
            if (surface.Kind == SurfaceKind.Shade && surface.Emission.MaxComponent > 0)
            {
                radiance += Clamp(throughput * surface.Emission, bounce);
            }

            var materialIndex = surface.Kind == SurfaceKind.Wall ? _scene.WallMaterialAt(p, n) : Math.Max(0, surface.Material);
            var material = _materials[materialIndex];
            // Procedural texture where the camera (or a mirror) sees it; the average beyond, where it only tints bounce light.
            var albedo = surface.HasTint ? surface.Tint
                : specular ? Textures.Albedo(material, U(surface, p, n), V(surface, p, n))
                : _averageAlbedo[materialIndex];
            var metal = material.Metallic > 0.5;
            var alpha = Math.Max(0.002, material.Roughness * material.Roughness);
            var exponent = Math.Clamp(2 / (alpha * alpha) - 2, 1, 40000);
            if (!haveAov && !(metal && exponent >= 3000))
            {
                // Mirrors hand the denoiser the surface they reflect, so reflections stay crisp.
                haveAov = true;
                firstAlbedo = albedo * aovTint;
                firstNormal = n;
                firstDepth = distance;
            }
            else if (!haveAov)
            {
                aovTint *= albedo;
            }

            var wo = -ray.Dir;
            var cosO = Math.Max(1e-4, Vec3.Dot(wo, n));
            var specWeight = metal ? 1.0 : material.Coat * Schlick(0.04, cosO);
            var specColor = metal ? Vec3.Lerp(albedo, Vec3.One, Math.Pow(1 - cosO, 5)) : Vec3.One;
            var glossySun = exponent < 3000;
            var inside = IsInside(p + n * 0.02);

            // Direct light.
            var direct = Vec3.Zero;
            var diffuse = metal ? Vec3.Zero : albedo * ((1 - specWeight) / Math.PI);
            if (sky.SunUp)
            {
                var l = SampleCone(sky.SunDirection, sky.CosSunRadius, ref rng);
                var cosL = Vec3.Dot(n, l);
                if (cosL > 0 && Visible(p, n, l, 1e9))
                {
                    var f = diffuse;
                    if (glossySun && specWeight > 0)
                    {
                        var r = Vec3.Reflect(-wo, n);
                        var lobe = Math.Pow(Math.Max(0, Vec3.Dot(r, l)), exponent) * (exponent + 2) / (2 * Math.PI);
                        f += specColor * (specWeight * lobe);
                    }
                    direct += f * sky.SunIrradiance * cosL;
                }
            }
            if (!metal && _scene.Lights.Count > 0)
            {
                var light = _scene.Lights[Math.Min(_scene.Lights.Count - 1, (int)(rng.Next() * _scene.Lights.Count))];
                var toC = light.Center - p;
                var d2 = toC.LengthSquared;
                if (d2 > light.Radius * light.Radius)
                {
                    var dist = Math.Sqrt(d2);
                    var cosMax = Math.Sqrt(Math.Max(0, 1 - light.Radius * light.Radius / d2));
                    var l = SampleCone(toC / dist, cosMax, ref rng);
                    var cosL = Vec3.Dot(n, l);
                    if (cosL > 0 && Visible(p, n, l, dist - light.Radius))
                    {
                        var solidAngle = 2 * Math.PI * (1 - cosMax);
                        direct += diffuse * light.Radiance * (cosL * solidAngle * _scene.Lights.Count);
                    }
                }
            }
            if (!metal && inside && _portalArea > 0)
            {
                var portal = _scene.Portals[PickPortal(rng.Next())];
                var q = portal.Center + portal.HalfU * (2 * rng.Next() - 1) + portal.HalfV * (2 * rng.Next() - 1);
                var to = q - p;
                var dist = to.Length;
                var l = to / dist;
                var cosL = Vec3.Dot(n, l);
                var cosP = Math.Abs(Vec3.Dot(l, portal.Normal));
                if (cosL > 0 && cosP > 1e-3 && Visible(p, n, l, 1e9))
                {
                    var pdf = dist * dist / (cosP * _portalArea);
                    direct += diffuse * sky.Sky(l) * (cosL / pdf);
                }
            }
            radiance += Clamp(throughput * direct, bounce);

            // Next direction: the glossy lobe with probability equal to its weight, otherwise diffuse.
            Vec3 next;
            if (metal || rng.Next() < specWeight)
            {
                var r = Vec3.Reflect(-wo, n);
                next = SamplePhong(r, exponent, ref rng);
                if (Vec3.Dot(next, n) <= 0)
                {
                    break;
                }
                if (metal)
                {
                    throughput *= specColor;
                }
                specular = true;
                sharp = !glossySun;
            }
            else
            {
                next = SampleCosine(n, ref rng);
                throughput *= albedo;
                specular = false;
                sharp = false;
            }
            fromInside = inside;
            ray = new Ray(p + n * 1e-4, next);

            if (bounce >= 2)
            {
                var survive = Math.Clamp(throughput.MaxComponent, 0.05, 0.95);
                if (rng.Next() > survive)
                {
                    break;
                }
                throughput /= survive;
            }
        }
        return radiance;
    }

    /// <summary>Clamps indirect contributions to tame fireflies from small bright paths.</summary>
    private static Vec3 Clamp(Vec3 c, int bounce)
    {
        if (bounce == 0)
        {
            return c;
        }
        var lum = c.Luminance;
        return lum > MaxIndirect ? c * (MaxIndirect / lum) : c;
    }

    /// <summary>Shadow test; lamp shades, glass and bulbs let light through.</summary>
    private bool Visible(Vec3 p, Vec3 n, Vec3 dir, double tMax) => !_scene.Occluded(new Ray(p + n * 1e-4, dir), tMax);

    private bool IsInside(Vec3 p) => p.Y < 4 && _scene.RoomIndexAt(p.X, p.Z) >= 0;

    private int PickPortal(double u)
    {
        var target = u * _portalArea;
        for (var i = 0; i < _portalCdf.Length; i++)
        {
            if (target <= _portalCdf[i])
            {
                return i;
            }
        }
        return _portalCdf.Length - 1;
    }

    private static double U(Surface s, Vec3 p, Vec3 n) => s.Uv switch
    {
        UvMode.Plan => p.X,
        UvMode.WallAlong => Vec2.Dot(p.ToPlan() - s.WallOrigin, s.WallDir),
        _ => Math.Abs(n.Y) > 0.7 ? p.X : Vec2.Dot(p.ToPlan(), new Vec2(-n.Z, n.X).Normalized()),
    };

    private static double V(Surface s, Vec3 p, Vec3 n) => s.Uv switch
    {
        UvMode.Plan => p.Z,
        UvMode.WallAlong => p.Y,
        _ => Math.Abs(n.Y) > 0.7 ? p.Z : p.Y,
    };

    private static double Schlick(double f0, double cos) => f0 + (1 - f0) * Math.Pow(1 - Math.Clamp(cos, 0, 1), 5);

    private static (Vec3 T, Vec3 B) Basis(Vec3 n)
    {
        var a = Math.Abs(n.X) > 0.9 ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0);
        var t = Vec3.Cross(a, n).Normalized();
        return (t, Vec3.Cross(n, t));
    }

    private static Vec3 SampleCosine(Vec3 n, ref Rng rng)
    {
        var r = Math.Sqrt(rng.Next());
        var phi = 2 * Math.PI * rng.Next();
        var (t, b) = Basis(n);
        var z = Math.Sqrt(Math.Max(0, 1 - r * r));
        return (t * (r * Math.Cos(phi)) + b * (r * Math.Sin(phi)) + n * z).Normalized();
    }

    private static Vec3 SamplePhong(Vec3 axis, double exponent, ref Rng rng)
    {
        var cos = Math.Pow(rng.Next(), 1 / (exponent + 1));
        var sin = Math.Sqrt(Math.Max(0, 1 - cos * cos));
        var phi = 2 * Math.PI * rng.Next();
        var (t, b) = Basis(axis);
        return (t * (sin * Math.Cos(phi)) + b * (sin * Math.Sin(phi)) + axis * cos).Normalized();
    }

    private static Vec3 SampleCone(Vec3 axis, double cosMax, ref Rng rng)
    {
        var cos = 1 - rng.Next() * (1 - cosMax);
        var sin = Math.Sqrt(Math.Max(0, 1 - cos * cos));
        var phi = 2 * Math.PI * rng.Next();
        var (t, b) = Basis(axis);
        return (t * (sin * Math.Cos(phi)) + b * (sin * Math.Sin(phi)) + axis * cos).Normalized();
    }

    /// <summary>A small xorshift generator seeded per pixel and pass, so passes are reproducible.</summary>
    private struct Rng
    {
        private ulong _state;

        public Rng(int x, int y, int pass)
        {
            _state = (ulong)(x * 73856093) ^ ((ulong)(y * 19349663) << 21) ^ ((ulong)(pass + 1) * 0x9E3779B97F4A7C15UL);
            if (_state == 0)
            {
                _state = 0x2545F4914F6CDD1DUL;
            }
            for (var i = 0; i < 4; i++)
            {
                Next();
            }
        }

        public double Next()
        {
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            return ((_state * 0x2545F4914F6CDD1DUL) >> 11) * (1.0 / (1UL << 53));
        }
    }
}
