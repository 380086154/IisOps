using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace IisOps.Desktop;

internal static class ScrollChrome
{
    private static readonly SolidColorBrush ExpandedTrack = Freeze("#C8C8C8");

    public static void Attach(ScrollBar? bar)
    {
        if (bar is null || bar.Tag as string == "chrome")
        {
            return;
        }

        bar.Tag = "chrome";
        bar.ClipToBounds = true;
        Apply(bar, false);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Apply(bar, false);
        };
        bar.MouseEnter += (_, _) =>
        {
            timer.Stop();
            Apply(bar, true);
        };
        bar.MouseLeave += (_, _) =>
        {
            timer.Stop();
            timer.Start();
        };
    }

    private static void Apply(ScrollBar bar, bool expanded)
    {
        bar.ApplyTemplate();
        var size = expanded ? 16d : 6d;
        var thickness = bar.Orientation == Orientation.Vertical ? FrameworkElement.WidthProperty : FrameworkElement.HeightProperty;
        if (bar.Orientation == Orientation.Vertical)
        {
            bar.MinWidth = size;
            bar.MaxWidth = 16;
        }
        else
        {
            bar.MinHeight = size;
            bar.MaxHeight = 16;
        }

        bar.BeginAnimation(thickness, new DoubleAnimation(size, TimeSpan.FromMilliseconds(140)));
        if (bar.Template.FindName("TrackFill", bar) is Border track)
        {
            track.Background = expanded ? ExpandedTrack : Brushes.Transparent;
        }

        SetArrow(bar, "LineUp", expanded);
        SetArrow(bar, "LineDown", expanded);
    }

    private static void SetArrow(ScrollBar bar, string name, bool expanded)
    {
        if (bar.Template.FindName(name, bar) is not FrameworkElement arrow)
        {
            return;
        }

        arrow.Opacity = expanded ? 1 : 0;
        var size = bar.Orientation == Orientation.Vertical ? FrameworkElement.HeightProperty : FrameworkElement.WidthProperty;
        arrow.SetValue(size, expanded ? 14d : 0d);
    }

    private static SolidColorBrush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
