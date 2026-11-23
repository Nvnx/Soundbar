using System.Windows;
using System.Windows.Media;

namespace Soundbar.Shell;

/// <summary>
/// Soundbar's own mark: an outlined horn, three sound waves and a vertical volume slider whose
/// knob shows the level (top = 100%). When muted the knob turns into a cross. Drawn as vectors so
/// it stays crisp at tray size.
/// </summary>
internal static class SpeakerIcon
{
    /// <summary>
    /// How many distinct knob positions the icon has at this pixel size; callers can skip
    /// re-rendering while the volume stays within one step.
    /// </summary>
    public static int KnobSteps(double size) => size < 24 ? (int)Math.Round(9 * size / 16) : 100;

    private static readonly Typeface FluentIcons = new(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>The glyph Windows itself shows for this state: more waves as the volume rises.</summary>
    public static string WindowsGlyph(int volume, bool muted) => muted ? "" : volume switch
    {
        <= 0 => "",
        < 33 => "",
        < 66 => "",
        _ => "",
    };

    /// <param name="volume">0-100, drawn as the knob position on the slider.</param>
    /// <param name="windowsStyle">Draw the stock Windows volume glyph instead of Soundbar's mark.</param>
    public static void Draw(DrawingContext dc, double size, Brush brush, int volume, bool muted,
        bool windowsStyle = false, double pixelsPerDip = 1.0)
    {
        if (windowsStyle)
        {
            var glyph = new FormattedText(WindowsGlyph(volume, muted), System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, FluentIcons, size, brush, pixelsPerDip);
            dc.DrawText(glyph, new Point((size - glyph.Width) / 2, (size - glyph.Height) / 2));
            return;
        }

        double level = Math.Clamp(volume, 0, 100) / 100.0;
        if (size < 24) DrawCompact(dc, size, brush, level, muted);
        else DrawFull(dc, size, brush, level, muted);
    }

    // The artwork as designed (1254 x 1254 design space), for large icon sizes.
    private static void DrawFull(DrawingContext dc, double size, Brush brush, double level, bool muted)
    {
        var artwork = new Rect(274, 368, 730, 492);
        double scale = Math.Min(size / artwork.Width, size / artwork.Height);
        var pen = RoundPen(brush, Math.Max(26, 1.25 / scale));

        var transform = new TransformGroup();
        transform.Children.Add(new TranslateTransform(-artwork.X - artwork.Width / 2, -artwork.Y - artwork.Height / 2));
        transform.Children.Add(new ScaleTransform(scale, scale));
        transform.Children.Add(new TranslateTransform(size / 2, size / 2));
        dc.PushTransform(transform);

        var horn = new StreamGeometry();
        using (StreamGeometryContext g = horn.Open())
        {
            g.BeginFigure(new Point(345, 497), isFilled: false, isClosed: true);
            g.LineTo(new Point(425, 497), true, true);
            g.LineTo(new Point(606, 386), true, true);
            g.ArcTo(new Point(632, 404), new Size(18, 18), 0, false, SweepDirection.Clockwise, true, true);
            g.LineTo(new Point(632, 824), true, true);
            g.ArcTo(new Point(606, 842), new Size(18, 18), 0, false, SweepDirection.Clockwise, true, true);
            g.LineTo(new Point(425, 730), true, true);
            g.LineTo(new Point(345, 730), true, true);
            g.ArcTo(new Point(290, 675), new Size(55, 55), 0, false, SweepDirection.Clockwise, true, true);
            g.LineTo(new Point(290, 552), true, true);
            g.ArcTo(new Point(345, 497), new Size(55, 55), 0, false, SweepDirection.Clockwise, true, true);
        }
        horn.Freeze();
        dc.DrawGeometry(null, pen, horn);

        var center = new Point(625, 614);
        foreach ((double radius, double halfChord) in new[] { (99.0, 83.0), (180.0, 150.0), (270.0, 210.0) })
            DrawWave(dc, pen, center, radius, Math.Sqrt(radius * radius - halfChord * halfChord), halfChord);

        // Slider: a track with a ring-and-dot knob; the track pauses around the knob.
        const double trackX = 948, trackTop = 458, trackBottom = 772, knobRadius = 36, gap = 14;
        double knobY = trackBottom - 30 - level * (trackBottom - trackTop - 60);
        if (knobY - knobRadius - gap > trackTop)
            dc.DrawLine(pen, new Point(trackX, trackTop), new Point(trackX, knobY - knobRadius - gap));
        if (knobY + knobRadius + gap < trackBottom)
            dc.DrawLine(pen, new Point(trackX, knobY + knobRadius + gap), new Point(trackX, trackBottom));
        if (muted)
        {
            // The knob becomes a cross.
            const double arm = 30;
            dc.DrawLine(pen, new Point(trackX - arm, knobY - arm), new Point(trackX + arm, knobY + arm));
            dc.DrawLine(pen, new Point(trackX + arm, knobY - arm), new Point(trackX - arm, knobY + arm));
        }
        else
        {
            dc.DrawEllipse(null, pen, new Point(trackX, knobY), knobRadius, knobRadius);
            dc.DrawEllipse(brush, null, new Point(trackX, knobY), 12, 12);
        }

        dc.Pop();
    }

    // The same mark redrawn on a 16 x 16 pixel grid for the tray, where the full artwork would
    // blur: every line sits on a pixel centre and the knob moves in whole-pixel steps.
    private static void DrawCompact(DrawingContext dc, double size, Brush brush, double level, bool muted)
    {
        var pen = RoundPen(brush, 1.1);
        var wavePen = RoundPen(brush, 1.3);
        var trackPen = RoundPen(brush, 1.0);
        dc.PushTransform(new ScaleTransform(size / 16, size / 16));

        // Horn with the proportions of the Windows volume glyph's: 7 px wide, 12 px tall.
        var horn = new StreamGeometry();
        using (StreamGeometryContext g = horn.Open())
        {
            g.BeginFigure(new Point(0.6, 5.5), isFilled: false, isClosed: true);
            g.LineTo(new Point(3.5, 5.5), true, true);
            g.LineTo(new Point(7.5, 2), true, true);
            g.LineTo(new Point(7.5, 14), true, true);
            g.LineTo(new Point(3.5, 10.5), true, true);
            g.LineTo(new Point(0.6, 10.5), true, true);
        }
        horn.Freeze();
        dc.DrawGeometry(null, pen, horn);

        // One bold wave stands in for the artwork's three: with a full-width horn and the slider
        // there is room for exactly one that keeps clear pixels on both sides (crest on x = 10.5).
        DrawWave(dc, wavePen, new Point(5.17, 8), 5.33, 3.93, 3.6);

        // The slider sits two clear pixels right of the waves. Its track is dimmed so the eye
        // separates it from them; the knob (or the mute cross) stays at full strength.
        const double trackX = 14.5, top = 3.5, bottom = 12.5, trackOpacity = 0.5;
        double knobY = bottom - Math.Round(level * (bottom - top));
        if (muted)
        {
            // The knob becomes a cross; the track pauses around it so it reads as an X.
            const double arm = 1.5, gap = 2.8;
            dc.PushOpacity(trackOpacity);
            if (knobY - gap > 2) dc.DrawLine(trackPen, new Point(trackX, 2), new Point(trackX, knobY - gap));
            if (knobY + gap < 14) dc.DrawLine(trackPen, new Point(trackX, knobY + gap), new Point(trackX, 14));
            dc.Pop();
            dc.DrawLine(pen, new Point(trackX - arm, knobY - arm), new Point(trackX + arm, knobY + arm));
            dc.DrawLine(pen, new Point(trackX + arm, knobY - arm), new Point(trackX - arm, knobY + arm));
        }
        else
        {
            dc.PushOpacity(trackOpacity);
            dc.DrawLine(trackPen, new Point(trackX, 2), new Point(trackX, 14));
            dc.Pop();
            dc.DrawEllipse(brush, null, new Point(trackX, knobY), 1.5, 1.5);
        }

        dc.Pop();
    }

    private static void DrawWave(DrawingContext dc, Pen pen, Point center, double radius, double dx, double dy)
    {
        var wave = new StreamGeometry();
        using (StreamGeometryContext g = wave.Open())
        {
            g.BeginFigure(new Point(center.X + dx, center.Y - dy), isFilled: false, isClosed: false);
            g.ArcTo(new Point(center.X + dx, center.Y + dy), new Size(radius, radius), 0, false,
                SweepDirection.Clockwise, true, true);
        }
        wave.Freeze();
        dc.DrawGeometry(null, pen, wave);
    }

    private static Pen RoundPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }
}
