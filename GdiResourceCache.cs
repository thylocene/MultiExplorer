using System.Drawing;

namespace MultiExplorer;

/// <summary>
/// Process-lifetime cache for the handful of theme brushes and pens the
/// owner-drawn views reuse. Painting happens on the UI thread, and entries are
/// keyed by the colour value itself, so a light/dark switch simply stops
/// producing hits for the old colours instead of serving stale brushes.
/// <see cref="Clear"/> releases the collected GDI objects when a theme pass
/// runs; without it the cache still stays correct and bounded to the small set
/// of colours the views actually draw with.
/// </summary>
internal static class GdiResourceCache
{
    private static readonly Dictionary<Color, SolidBrush> SolidBrushes = [];
    private static readonly Dictionary<Color, Pen> Pens = [];

    internal static SolidBrush GetSolid(Color color)
    {
        if (!SolidBrushes.TryGetValue(color, out SolidBrush? brush))
        {
            brush = new SolidBrush(color);
            SolidBrushes[color] = brush;
        }
        return brush;
    }

    internal static Pen GetPen(Color color)
    {
        if (!Pens.TryGetValue(color, out Pen? pen))
        {
            pen = new Pen(color);
            Pens[color] = pen;
        }
        return pen;
    }

    /// <summary>Disposes every cached GDI object. Call from the UI thread during a theme pass.</summary>
    internal static void Clear()
    {
        foreach (SolidBrush brush in SolidBrushes.Values) brush.Dispose();
        foreach (Pen pen in Pens.Values) pen.Dispose();
        SolidBrushes.Clear();
        Pens.Clear();
    }
}
