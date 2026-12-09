using Roomwright.Core.Geometry;

namespace Roomwright.Core.Analysis;

public enum CellKind : byte
{
    Outside,
    Wall,
    /// <summary>Furniture, a column or a stair.</summary>
    Blocked,
    Free,
    /// <summary>The opening of a door or passage, through the wall.</summary>
    Door,
}

/// <summary>
/// The plan rasterised into square cells: what each cell is, which room it belongs to and how far it is
/// from the nearest obstruction. Cell centres sit at Origin + (i + ½)·Size.
/// </summary>
public sealed class FloorGrid
{
    public FloorGrid(double minX, double minY, double maxX, double maxY, double size = Standards.Cell)
    {
        Size = size;
        OriginX = minX;
        OriginY = minY;
        Width = Math.Max(1, (int)Math.Ceiling((maxX - minX) / size));
        Height = Math.Max(1, (int)Math.Ceiling((maxY - minY) / size));
        Kinds = new CellKind[Width * Height];
        Rooms = new short[Width * Height];
        Array.Fill(Rooms, (short)-1);
        Clear = new float[Width * Height];
    }

    public double Size { get; }
    public double OriginX { get; }
    public double OriginY { get; }
    public int Width { get; }
    public int Height { get; }
    public int Count => Width * Height;
    public CellKind[] Kinds { get; }

    /// <summary>Room index per cell (into the plan's room list), or −1.</summary>
    public short[] Rooms { get; }

    /// <summary>Clearance radius per passable cell: the distance from its centre to the nearest obstruction's edge.</summary>
    public float[] Clear { get; }

    public double CellArea => Size * Size;

    public Vec2 Center(int i) => new(OriginX + (i % Width + 0.5) * Size, OriginY + (i / Width + 0.5) * Size);

    public int IndexOf(Vec2 p)
    {
        var x = (int)Math.Floor((p.X - OriginX) / Size);
        var y = (int)Math.Floor((p.Y - OriginY) / Size);
        return x < 0 || y < 0 || x >= Width || y >= Height ? -1 : y * Width + x;
    }

    public bool Passable(int i) => Kinds[i] is CellKind.Free or CellKind.Door;

    /// <summary>Calls <paramref name="visit"/> for every cell whose centre lies inside the polygon.</summary>
    public void Fill(IReadOnlyList<Vec2> polygon, Action<int> visit)
    {
        var (minX, minY, maxX, maxY) = Polygon.Bounds(polygon);
        var x0 = Math.Max(0, (int)Math.Floor((minX - OriginX) / Size));
        var y0 = Math.Max(0, (int)Math.Floor((minY - OriginY) / Size));
        var x1 = Math.Min(Width - 1, (int)Math.Ceiling((maxX - OriginX) / Size));
        var y1 = Math.Min(Height - 1, (int)Math.Ceiling((maxY - OriginY) / Size));
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var i = y * Width + x;
                if (Polygon.Contains(polygon, Center(i)))
                {
                    visit(i);
                }
            }
        }
    }

    /// <summary>
    /// Exact Euclidean distance transform (Felzenszwalb and Huttenlocher): every passable cell gets the
    /// distance from its centre to the edge of the nearest impassable cell.
    /// </summary>
    public void ComputeClearance()
    {
        var f = new double[Width * Height];
        for (var i = 0; i < f.Length; i++)
        {
            f[i] = Passable(i) ? Inf : 0;
        }
        var n = Math.Max(Width, Height);
        var line = new double[n];
        var outLine = new double[n];
        var v = new int[n];
        var z = new double[n + 1];
        for (var x = 0; x < Width; x++)
        {
            for (var y = 0; y < Height; y++) line[y] = f[y * Width + x];
            Transform1D(line, Height, outLine, v, z);
            for (var y = 0; y < Height; y++) f[y * Width + x] = outLine[y];
        }
        for (var y = 0; y < Height; y++)
        {
            Array.Copy(f, y * Width, line, 0, Width);
            Transform1D(line, Width, outLine, v, z);
            Array.Copy(outLine, 0, f, y * Width, Width);
        }
        for (var i = 0; i < f.Length; i++)
        {
            // Distance between cell centres, less half a cell to reach the obstruction's edge.
            Clear[i] = Passable(i) && f[i] < Inf ? (float)Math.Max(0, Math.Sqrt(f[i]) * Size - Size / 2) : 0;
        }
    }

    private const double Inf = double.MaxValue;

    /// <summary>Squared distance to the nearest finite site along one line: the lower envelope of parabolas.</summary>
    private static void Transform1D(double[] f, int n, double[] d, int[] v, double[] z)
    {
        var k = -1;
        for (var q = 0; q < n; q++)
        {
            if (f[q] >= Inf)
            {
                continue;
            }
            if (k < 0)
            {
                k = 0;
                v[0] = q;
                z[0] = double.NegativeInfinity;
                z[1] = double.PositiveInfinity;
                continue;
            }
            var s = Intersect(f, q, v[k]);
            while (s <= z[k])
            {
                k--;
                s = Intersect(f, q, v[k]);
            }
            k++;
            v[k] = q;
            z[k] = s;
            z[k + 1] = double.PositiveInfinity;
        }
        if (k < 0)
        {
            Array.Fill(d, Inf, 0, n);
            return;
        }
        k = 0;
        for (var q = 0; q < n; q++)
        {
            while (z[k + 1] < q) k++;
            double dq = q - v[k];
            d[q] = dq * dq + f[v[k]];
        }

        static double Intersect(double[] f, int q, int p) => (f[q] + (double)q * q - (f[p] + (double)p * p)) / (2.0 * q - 2.0 * p);
    }

    private const double Diagonal = 1.4142135623730951;

    /// <summary>
    /// Writes the 8 neighbours of a cell that exist, with step lengths in cells, and returns how many.
    /// Spans instead of an iterator: the searches visit every cell, so this runs ~250,000 times a study.
    /// </summary>
    public int Neighbours(int i, Span<int> index, Span<double> step)
    {
        var x = i % Width;
        var y = i / Width;
        var n = 0;
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var nx = x + dx;
                var ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= Width || ny >= Height) continue;
                // No corner cutting between two impassable cells.
                if (dx != 0 && dy != 0 && (!Passable(y * Width + nx) || !Passable(ny * Width + x))) continue;
                index[n] = ny * Width + nx;
                step[n] = dx != 0 && dy != 0 ? Diagonal : 1;
                n++;
            }
        }
        return n;
    }
}
