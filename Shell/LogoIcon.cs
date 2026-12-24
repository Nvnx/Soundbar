using System.Windows;
using System.Windows.Media;

namespace Soundbar.Shell;

/// <summary>
/// Soundbar's logo in one colour: four outlined bars, like a sound wave. The tray icon while the
/// Windows volume icon is left in place, where a second speaker beside it would be confusing.
/// </summary>
internal static class LogoIcon
{
    /// <summary>Bar heights as a share of the tallest, left to right.</summary>
    private static readonly double[] Heights = { 0.43, 1, 0.7, 0.35 };

    // Everything is in whole pixels, so the thin outlines stay sharp at tray size.
    public static void Draw(DrawingContext dc, int size, Brush brush)
    {
        int gap = Math.Max(1, size / 20);
        int stroke = Math.Max(1, (int)Math.Round(size / 18.0));
        int width = (size - gap * (Heights.Length - 1)) / Heights.Length;
        int left = (size - width * Heights.Length - gap * (Heights.Length - 1)) / 2;
        double tallest = size * 0.88;

        var pen = new Pen(brush, stroke);
        pen.Freeze();
        for (int i = 0; i < Heights.Length; i++)
        {
            // An even distance to both edges keeps every bar centred on the same line.
            int margin = (int)Math.Round((size - tallest * Heights[i]) / 2);
            var bar = new Rect(left + i * (width + gap), margin, width, size - 2 * margin);
            bar.Inflate(-stroke / 2.0, -stroke / 2.0);
            dc.DrawRoundedRectangle(null, pen, bar, bar.Width / 2, bar.Width / 2);
        }
    }
}
