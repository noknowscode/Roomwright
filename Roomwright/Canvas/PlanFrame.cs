using Roomwright.Core.Analysis;
using Roomwright.Core.Geometry;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;
using Roomwright.Presentation;
using SkiaSharp;

namespace Roomwright.Canvas;

/// <summary>Plan view transform: world metres (plan Y down) ↔ screen pixels.</summary>
public readonly record struct PlanCamera(Vec2 Center, double Scale, double Width, double Height)
{
    public SKPoint ToScreen(Vec2 p) => new((float)((p.X - Center.X) * Scale + Width / 2), (float)((p.Y - Center.Y) * Scale + Height / 2));

    public Vec2 ToWorld(double x, double y) => new((x - Width / 2) / Scale + Center.X, (y - Height / 2) / Scale + Center.Y);

    public PlanCamera ZoomAbout(double x, double y, double factor)
    {
        var anchor = ToWorld(x, y);
        var scale = Math.Clamp(Scale * factor, 12, 900);
        var center = anchor - new Vec2((x - Width / 2) / scale, (y - Height / 2) / scale);
        return this with { Center = center, Scale = scale };
    }

    /// <summary>Fits a world rectangle with a margin in pixels: 72 px, or less on a narrow canvas so the drawing keeps the room.</summary>
    public static PlanCamera Fit((double MinX, double MinY, double MaxX, double MaxY) b, double width, double height, double? margin = null)
    {
        var m = margin ?? Math.Clamp(0.11 * Math.Min(width, height), 40, 72);
        var w = Math.Max(1, b.MaxX - b.MinX);
        var h = Math.Max(1, b.MaxY - b.MinY);
        var scale = Math.Min((width - 2 * m) / w, (height - 2 * m) / h);
        return new PlanCamera(new Vec2((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2), Math.Clamp(scale, 12, 400), width, height);
    }
}

public enum DimStyle { Quiet, Live, Selected, Clearance, Conflict, Warning }

/// <summary>A dimension string from A to B, drawn <see cref="Offset"/> metres to the left of A→B.</summary>
public sealed record Dim(Vec2 A, Vec2 B, double Offset, string Text, DimStyle Style);

public sealed record SnapMarker(Vec2 Point, SnapKind Kind, string? Label);

/// <summary>Transient drawing for the active gesture or hover: ghosts, guides, dimensions, snap marks.</summary>
public sealed record PlanOverlay
{
    public static PlanOverlay Empty { get; } = new();

    public ImmutableArray<Wall> GhostWalls { get; init; } = [];
    public (Vec2 A, Vec2 B)? GhostRect { get; init; }
    public Item? GhostItem { get; init; }
    public Column? GhostColumn { get; init; }
    public Stair? GhostStair { get; init; }
    public SectionLine? GhostSection { get; init; }
    public bool GhostConflict { get; init; }
    public string? GhostLabel { get; init; }
    public OpeningShape? GhostOpening { get; init; }
    public ImmutableArray<GuideLine> Guides { get; init; } = [];
    public ImmutableArray<Dim> Dims { get; init; } = [];
    public SnapMarker? Snap { get; init; }
    public string? TypedLength { get; init; }
    public Vec2? TypedAt { get; init; }
    public Selection? PaintTarget { get; init; }
    public string? HoverWallFace { get; init; }
}

/// <summary>
/// Study's analysis as drawn on the plan: the study of the document on screen (a drag's preview
/// included), the layers shown, and the issue being located with its pulse (1 at rest).
/// </summary>
public sealed record StudyMarkup(Study Analysis, IReadOnlyList<Issue> Issues, StudyLayers Layers, Issue? Focus, double Pulse);

/// <summary>Everything one plan frame draws, captured on the UI thread so drawing never reads live state.</summary>
public sealed record PlanFrame(
    Project Document,
    PlanModel Plan,
    Stage Stage,
    Tool Tool,
    Selection? Selection,
    Selection? Hover,
    PlanCamera Camera,
    PlanOverlay Overlay,
    CanvasTheme Theme,
    StudyMarkup? Study = null,
    WallFixMarkup? WallFix = null);

/// <summary>Fix walls' marks on the plan: the spots it will change or just changed, with their pulse (1 at rest) and opacity.</summary>
public sealed record WallFixMarkup(IReadOnlyList<WallFixMark> Marks, double Pulse, double Alpha);
