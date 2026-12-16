using SkiaSharp;
using Windows.UI;

namespace Roomwright.Canvas;

/// <summary>
/// The Material colour roles and the app's typefaces, captured for Skia drawing. Canvases draw from a
/// snapshot of this (immutable), so a theme change is one swap and a redraw.
/// </summary>
public sealed record CanvasTheme(
    SKColor Background,
    SKColor Surface,
    SKColor SurfaceVariant,
    SKColor OnSurface,
    SKColor OnSurfaceVariant,
    SKColor Primary,
    SKColor OnPrimary,
    SKColor PrimaryContainer,
    SKColor Tertiary,
    SKColor Error,
    SKColor Outline,
    SKColor OutlineVariant,
    bool IsDark)
{
    public static SKTypeface Ui { get; private set; } = SKTypeface.Default;
    public static SKTypeface UiMedium { get; private set; } = SKTypeface.Default;
    public static SKTypeface Mono { get; private set; } = SKTypeface.Default;
    public static SKTypeface MonoMedium { get; private set; } = SKTypeface.Default;
    public static SKTypeface Display { get; private set; } = SKTypeface.Default;

    public static event Action? FontsLoaded;

    /// <summary>The solid fill of cut structure: walls and columns on the plan, and whatever a section cuts.</summary>
    public SKColor Poche => IsDark ? Mix(OnSurface, Background, 0.18) : OnSurface;

    public static CanvasTheme Current(bool isDark)
    {
        SKColor C(string key, string fallback)
        {
            if (Application.Current.Resources.TryGetValue(key, out var value) && value is Color c)
            {
                return new SKColor(c.R, c.G, c.B, c.A);
            }
            return SKColor.Parse(fallback);
        }

        return new CanvasTheme(
            C("BackgroundColor", isDark ? "#161310" : "#F2F0EB"),
            C("SurfaceColor", isDark ? "#1F1C19" : "#FAF9F6"),
            C("SurfaceVariantColor", isDark ? "#2F2B25" : "#E8E5DE"),
            C("OnSurfaceColor", isDark ? "#E6E3DD" : "#211D19"),
            C("OnSurfaceVariantColor", isDark ? "#B3ADA4" : "#655F58"),
            C("PrimaryColor", isDark ? "#B9C58A" : "#596423"),
            C("OnPrimaryColor", isDark ? "#242A0A" : "#FFFFFF"),
            C("PrimaryContainerColor", isDark ? "#383F17" : "#E3EBC9"),
            C("TertiaryColor", isDark ? "#E1C17E" : "#8A6A2C"),
            C("ErrorColor", isDark ? "#FFB4A3" : "#B3361F"),
            C("OutlineColor", isDark ? "#68625B" : "#A39E93"),
            C("OutlineVariantColor", isDark ? "#39352F" : "#DAD6CD"),
            isDark);
    }

    /// <summary>Loads the bundled typefaces for canvas text. Until they arrive, canvases use the default face.</summary>
    public static async Task LoadFontsAsync()
    {
        static async Task<SKTypeface?> Load(string file)
        {
            try
            {
                var f = await Windows.Storage.StorageFile.GetFileFromApplicationUriAsync(new Uri($"ms-appx:///Assets/Fonts/{file}"));
                using var s = await f.OpenStreamForReadAsync();
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms);
                return SKTypeface.FromData(SKData.CreateCopy(ms.ToArray()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FileNotFoundException)
            {
                return null;
            }
        }

        Ui = await Load("SchibstedGrotesk_Regular.ttf") ?? Ui;
        UiMedium = await Load("SchibstedGrotesk_Medium.ttf") ?? Ui;
        Mono = await Load("AzeretMono_Regular.ttf") ?? Mono;
        MonoMedium = await Load("AzeretMono_Medium.ttf") ?? Mono;
        Display = await Load("InstrumentSerif_Regular.ttf") ?? Display;
        FontsLoaded?.Invoke();
    }

    public static SKColor WithAlpha(SKColor c, double alpha) => c.WithAlpha((byte)Math.Clamp(alpha * 255, 0, 255));

    public static SKColor Mix(SKColor a, SKColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new SKColor(
            (byte)(a.Red + (b.Red - a.Red) * t),
            (byte)(a.Green + (b.Green - a.Green) * t),
            (byte)(a.Blue + (b.Blue - a.Blue) * t),
            (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));
    }

    /// <summary>Display colour (sRGB) of a material's average linear albedo.</summary>
    public static SKColor MaterialColor(string materialId)
    {
        var avg = Roomwright.Core.Catalog.Textures.Average(Roomwright.Core.Catalog.Materials.Get(materialId));
        static byte B(double v) => (byte)Math.Clamp(Roomwright.Core.Geometry.Vec3.LinearToSrgb(Math.Clamp(v, 0, 1)) * 255, 0, 255);
        return new SKColor(B(avg.X), B(avg.Y), B(avg.Z));
    }
}
