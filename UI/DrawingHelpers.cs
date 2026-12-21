using System.Drawing.Drawing2D;

namespace UsageAI.UI;

/// <summary>Painting primitives shared by every custom-drawn control.</summary>
internal static class DrawingHelpers
{
    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var maximumRadius = Math.Min(bounds.Width, bounds.Height) / 2F;
        var effective = Math.Clamp(radius, 0F, Math.Max(0F, maximumRadius));
        if (effective <= 0.5F || bounds.Width <= 0 || bounds.Height <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var diameter = effective * 2F;
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static GraphicsPath RoundedRectangle(Rectangle bounds, float radius) =>
        RoundedRectangle(new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height), radius);

    public static void FillCard(Graphics graphics, Rectangle bounds, Color fill, Color border, float radius)
    {
        using var path = RoundedRectangle(bounds, radius);
        using var background = new SolidBrush(fill);
        using var pen = new Pen(border);
        graphics.FillPath(background, path);
        graphics.DrawPath(pen, path);
    }

    public static void DrawText(
        Graphics graphics,
        string text,
        Font font,
        Color color,
        Rectangle bounds,
        TextFormatFlags flags) =>
        TextRenderer.DrawText(
            graphics,
            text,
            font,
            bounds,
            color,
            flags | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);

    /// <summary>Draws a consumption meter whose fill length is the share already used.</summary>
    public static void DrawCapacityMeter(
        Graphics graphics,
        Rectangle bounds,
        float usedPercent,
        Color fill,
        Color track)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var radius = bounds.Height / 2F;
        using (var trackPath = RoundedRectangle(bounds, radius))
        using (var trackBrush = new SolidBrush(track))
        {
            graphics.FillPath(trackBrush, trackPath);
        }

        var used = Math.Clamp(usedPercent, 0F, 100F);
        var width = (int)Math.Round(bounds.Width * used / 100D);
        if (width <= 0)
        {
            return;
        }

        // Keep a rounded cap legible even when almost nothing has been used.
        width = Math.Max(width, bounds.Height);
        width = Math.Min(width, bounds.Width);
        using var fillPath = RoundedRectangle(new Rectangle(bounds.X, bounds.Y, width, bounds.Height), radius);
        using var fillBrush = new SolidBrush(fill);
        graphics.FillPath(fillBrush, fillPath);
    }

    /// <summary>
    /// Draws the even-pace marker over a meter: an upright line at <paramref name="percent"/> that
    /// stands past the bar on both sides, with a gap in the background's colour so it reads over
    /// the fill and the track alike.
    /// </summary>
    public static void DrawMeterMarker(
        Graphics graphics,
        Rectangle bar,
        float percent,
        int lineWidth,
        int overhang,
        Color line,
        Color background)
    {
        if (bar.Width <= lineWidth || bar.Height <= 0)
        {
            return;
        }

        var left = bar.Left + (int)Math.Round((bar.Width - lineWidth) * Math.Clamp(percent, 0F, 100F) / 100F);
        var gap = Math.Max(1, lineWidth / 2);
        // Whole pixels: antialiasing would blur a line this thin.
        var previousMode = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.None;
        using (var gapBrush = new SolidBrush(background))
        {
            graphics.FillRectangle(gapBrush, left - gap, bar.Top, lineWidth + 2 * gap, bar.Height);
        }

        using (var lineBrush = new SolidBrush(line))
        {
            graphics.FillRectangle(lineBrush, left, bar.Top - overhang, lineWidth, bar.Height + 2 * overhang);
        }

        graphics.SmoothingMode = previousMode;
    }

    /// <summary>The even-pace marker on a ring gauge: a line across the stroke at <paramref name="percent"/>.</summary>
    public static void DrawRingMarker(
        Graphics graphics,
        RectangleF circle,
        float strokeWidth,
        float percent,
        float lineWidth,
        float overhang,
        Color line,
        Color background)
    {
        if (circle.Width <= strokeWidth || circle.Height <= strokeWidth)
        {
            return;
        }

        var angle = (Math.Clamp(percent, 0F, 100F) / 100D * 2D - 0.5D) * Math.PI;
        var center = new PointF(circle.Left + circle.Width / 2F, circle.Top + circle.Height / 2F);
        PointF At(float radius) => new(
            center.X + (float)(Math.Cos(angle) * radius),
            center.Y + (float)(Math.Sin(angle) * radius));

        var outer = circle.Width / 2F;
        var inner = outer - strokeWidth;
        var previousMode = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var gapPen = new Pen(background, lineWidth * 2F))
        {
            graphics.DrawLine(gapPen, At(inner - 0.5F), At(outer + 0.5F));
        }

        using (var linePen = new Pen(line, lineWidth))
        {
            graphics.DrawLine(linePen, At(inner - overhang), At(outer + overhang));
        }

        graphics.SmoothingMode = previousMode;
    }

    /// <summary>
    /// Draws a ring gauge: a full track and an arc from twelve o'clock clockwise for
    /// <paramref name="percent"/>. A tiny value keeps a visible cap, and a zero draws no arc at
    /// all, so an unused limit never looks like it has started.
    /// </summary>
    public static void DrawRing(
        Graphics graphics,
        RectangleF circle,
        float strokeWidth,
        float percent,
        Color fill,
        Color track)
    {
        if (circle.Width <= strokeWidth || circle.Height <= strokeWidth)
        {
            return;
        }

        var previousMode = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var path = RectangleF.Inflate(circle, -strokeWidth / 2F, -strokeWidth / 2F);
        using (var trackPen = new Pen(track, strokeWidth))
        {
            graphics.DrawEllipse(trackPen, path);
        }

        var clamped = Math.Clamp(percent, 0F, 100F);
        if (clamped > 0F)
        {
            var sweep = clamped >= 100F ? 360F : Math.Max(6F, 360F * clamped / 100F);
            using var fillPen = new Pen(fill, strokeWidth)
            {
                StartCap = clamped >= 100F ? LineCap.Flat : LineCap.Round,
                EndCap = clamped >= 100F ? LineCap.Flat : LineCap.Round,
            };
            graphics.DrawArc(fillPen, path, -90F, sweep);
        }

        graphics.SmoothingMode = previousMode;
    }
}
