namespace T6.Content.FerriteUi;

// ============================================================================
// The main view's stencil buffer as LUI uses it, reduced to the rectangles LUI writes. Retail state
// (RB_SetUIStencilState, t6mp 008aed10 / reference source_part113.cpp:2036):
//   * a stencil-writing UI command (DrawUIQuads +0xb bit 0) draws with colour writes off (loadBits0 & 0xe7ffffff) and
//     loadBits1 stencil 0xe92e92c0: func ALWAYS, pass/fail/zfail REPLACE, write mask 0xff, reference = the command's
//     stencil value: every covered pixel becomes that value;
//   * a testing command (stencil value != 0, no write bit) uses 0x600600c0: func LESSEQUAL, ops KEEP: a pixel passes
//     when value <= buffer;
//   * value 0 without the write bit leaves the material's own (stencil-off) state.
// ClearScreen with whichToClear & 2 clears the stencil to the command's stencil byte (LUI clears to 0).
// Rasterisation of an axis-aligned rectangle covers the pixels whose centres lie inside it (top-left rule), so a
// rectangle x0..x1 covers columns ceil(x0 - 0.5) .. ceil(x1 - 0.5) - 1. The region a test passes is therefore an exact
// union of integer rectangles, which the painter reproduces with disjoint canvas clips. A stencil write that is not an
// axis-aligned rectangle on screen cannot be represented; the caller reports it and records its screen bounds (the
// rectangle retail's own scissor path would use for that level inside a UI3D window).
// ============================================================================

/// <summary>An integer pixel rectangle [X0, X1) x [Y0, Y1).</summary>
internal readonly record struct PixelRect(int X0, int Y0, int X1, int Y1)
{
    public bool IsEmpty => X1 <= X0 || Y1 <= Y0;
    public int Width => X1 - X0;
    public int Height => Y1 - Y0;

    public PixelRect Intersect(PixelRect other) =>
        new(Math.Max(X0, other.X0), Math.Max(Y0, other.Y0), Math.Min(X1, other.X1), Math.Min(Y1, other.Y1));

    /// <summary>The pixels whose centres lie inside the float rectangle (D3D top-left rasterisation).</summary>
    public static PixelRect Covered(float x0, float y0, float x1, float y1) =>
        new(Ceil(x0 - 0.5f), Ceil(y0 - 0.5f), Ceil(x1 - 0.5f), Ceil(y1 - 0.5f));

    static int Ceil(float value) => (int)Math.Clamp(MathF.Ceiling(value), -1e9f, 1e9f);
}

internal sealed class LuiStencilRegion
{
    readonly List<(PixelRect Rect, byte Value)> writes_ = [];
    byte clearValue_;

    /// <summary>ClearScreen(whichToClear &amp; 2): every pixel becomes <paramref name="value"/>.</summary>
    public void Clear(byte value)
    {
        writes_.Clear();
        clearValue_ = value;
    }

    /// <summary>A stencil-writing quad that covers exactly <paramref name="rect"/>.</summary>
    public void Write(PixelRect rect, byte value)
    {
        if (!rect.IsEmpty)
            writes_.Add((rect, value));
    }

    /// <summary>
    /// The pixels of <paramref name="bounds"/> (the viewport) where a LESSEQUAL test against <paramref name="reference"/>
    /// passes, as disjoint rectangles (empty: the draw is fully masked).
    /// </summary>
    public List<PixelRect> Passing(byte reference, PixelRect bounds)
    {
        var result = new List<PixelRect>();
        if (bounds.IsEmpty)
            return result;
        if (writes_.Count == 0)
        {
            if (reference <= clearValue_)
                result.Add(bounds);
            return result;
        }
        // Compress the coordinates of every write edge inside the bounds; each cell has one stencil value.
        var xs = new SortedSet<int> { bounds.X0, bounds.X1 };
        var ys = new SortedSet<int> { bounds.Y0, bounds.Y1 };
        foreach (var (rect, _) in writes_)
        {
            var r = rect.Intersect(bounds);
            if (r.IsEmpty)
                continue;
            xs.Add(r.X0); xs.Add(r.X1); ys.Add(r.Y0); ys.Add(r.Y1);
        }
        int[] x = [.. xs], y = [.. ys];
        int columns = x.Length - 1, rows = y.Length - 1;
        var value = new byte[columns * rows];
        Array.Fill(value, clearValue_);
        foreach (var (rect, v) in writes_)
        {
            var r = rect.Intersect(bounds);
            if (r.IsEmpty)
                continue;
            int c0 = Array.BinarySearch(x, r.X0), c1 = Array.BinarySearch(x, r.X1);
            int r0 = Array.BinarySearch(y, r.Y0), r1 = Array.BinarySearch(y, r.Y1);
            for (int row = r0; row < r1; ++row)
                for (int column = c0; column < c1; ++column)
                    value[row * columns + column] = v;
        }
        // Row runs of passing cells, then merge vertically adjacent identical runs.
        var open = new Dictionary<(int, int), int>();   // (c0, c1) -> start row
        for (int row = 0; row <= rows; ++row)
        {
            var runs = new HashSet<(int, int)>();
            if (row < rows)
            {
                for (int column = 0; column < columns;)
                {
                    if (reference > value[row * columns + column]) { ++column; continue; }
                    int start = column;
                    while (column < columns && reference <= value[row * columns + column])
                        ++column;
                    runs.Add((start, column));
                }
            }
            foreach (var run in open.Keys.ToList())
            {
                if (runs.Contains(run))
                    continue;
                result.Add(new PixelRect(x[run.Item1], y[open[run]], x[run.Item2], y[row]));
                open.Remove(run);
            }
            foreach (var run in runs)
                open.TryAdd(run, row);
        }
        return result;
    }
}
