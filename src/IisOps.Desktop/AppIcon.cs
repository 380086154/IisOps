using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace IisOps.Desktop;

internal static class AppIcon
{
    public static ImageSource Create()
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(12, 12, 12)),
                new Pen(new SolidColorBrush(Color.FromRgb(22, 198, 12)), 4),
                new Rect(2, 2, 60, 60),
                14,
                14);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(22, 198, 12)), 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var chevron = new StreamGeometry();
            using (var geometry = chevron.Open())
            {
                geometry.BeginFigure(new Point(22, 18), false, false);
                geometry.LineTo(new Point(36, 32), true, true);
                geometry.LineTo(new Point(22, 46), true, true);
            }

            chevron.Freeze();
            context.DrawGeometry(null, pen, chevron);
        }

        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
