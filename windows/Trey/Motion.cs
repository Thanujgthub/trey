using System.Windows.Media.Animation;

namespace Trey;

/// <summary>A real damped spring, semi-implicit Euler with substeps. Response and damping as in DESIGN.md.</summary>
sealed class Spring
{
    public double Value, Target, Velocity;
    double k = 341, c = 32;

    public Spring(double value) { Value = Target = value; }

    public void Tune(double response, double damping)
    {
        double w = 2 * Math.PI / response;
        k = w * w;
        c = 2 * damping * w;
    }

    public bool AtRest => Math.Abs(Target - Value) < 0.05 && Math.Abs(Velocity) < 1;

    public void Jump() { Value = Target; Velocity = 0; }

    public void Step(double dt)
    {
        if (AtRest) { Jump(); return; }
        int n = (int)Math.Ceiling(dt / 0.001);
        double h = dt / n;
        for (int i = 0; i < n; i++)
        {
            Velocity += (k * (Target - Value) - c * Velocity) * h;
            Value += Velocity * h;
        }
    }
}

static class Notch
{
    /// <summary>The bar: concave shoulders at the top edge, round bottom corners. Open leaves out the top edge (the hairline).</summary>
    public static Geometry Build(double cx, double w, double h, double r, double s, bool closed, double inset = 0)
    {
        if (h < 0.5 || w < 1) return Geometry.Empty;
        if (r + s > h) { double f = h / (r + s); r *= f; s *= f; }
        double l = cx - w / 2 + inset, x = cx + w / 2 - inset, b = h - inset;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(l - s, 0), closed, closed);
            c.ArcTo(new Point(l, s), new Size(s, s), 0, false, SweepDirection.Clockwise, true, true);
            c.LineTo(new Point(l, b - r), true, true);
            c.ArcTo(new Point(l + r, b), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            c.LineTo(new Point(x - r, b), true, true);
            c.ArcTo(new Point(x, b - r), new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
            c.LineTo(new Point(x, s), true, true);
            c.ArcTo(new Point(x + s, 0), new Size(s, s), 0, false, SweepDirection.Clockwise, true, true);
        }
        g.Freeze();
        return g;
    }
}
