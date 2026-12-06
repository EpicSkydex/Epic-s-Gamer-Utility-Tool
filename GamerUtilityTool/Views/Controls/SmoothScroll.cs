using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GamerUtilityTool.Views.Controls;

/// <summary>
/// Animated mouse-wheel scrolling for ScrollViewers (enabled app-wide by the implicit
/// ScrollViewer style in Styles.xaml). Instead of jumping 48 px per notch, the offset eases
/// toward the target with an exponential glide (~150 ms) — repeated notches accumulate
/// into one continuous motion, like a browser.
///
/// Rules that keep it out of the way:
///   • only pixel-scrolling viewers (CanContentScroll = false); item-scrolling lists keep
///     the default behaviour;
///   • the INNERMOST scrollable viewer under the mouse wins — an outer page never steals
///     the wheel from a nested list or text box that can still scroll;
///   • a viewer that can't scroll lets the wheel bubble to its parent;
///   • dragging the scrollbar / keyboard scrolling during a glide cancels the glide;
///   • the per-frame callback is attached only while gliding (zero cost when idle).
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly DependencyProperty GlideProperty =
        DependencyProperty.RegisterAttached("Glide", typeof(Glide), typeof(SmoothScroll));

    /// <summary>Pixels per wheel notch (120 delta units). WPF's default is 48 (3 lines).</summary>
    private const double PixelsPerNotch = 64;

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv) return;
        sv.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue) sv.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv) return;
        if (sv.CanContentScroll || sv.ScrollableHeight <= 0) return; // default handling / bubble up
        if (HasScrollableInner(e.OriginalSource as DependencyObject, sv)) return;

        e.Handled = true;

        var glide = (Glide?)sv.GetValue(GlideProperty);
        if (glide is null)
        {
            glide = new Glide(sv);
            sv.SetValue(GlideProperty, glide);
        }
        glide.Add(-e.Delta / 120.0 * PixelsPerNotch);
    }

    /// <summary>True if a scrollable ScrollViewer sits between the mouse target and <paramref name="outer"/>.</summary>
    private static bool HasScrollableInner(DependencyObject? d, ScrollViewer outer)
    {
        while (d is not null && !ReferenceEquals(d, outer))
        {
            if (d is ScrollViewer inner && inner.ScrollableHeight > 0) return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    /// <summary>Per-viewer glide state.</summary>
    private sealed class Glide
    {
        private const double Speed = 18.0;  // 1/s — higher = snappier
        private readonly ScrollViewer _sv;
        private double _target;
        private double _lastSet;
        private TimeSpan _lastFrame;
        private bool _running;

        public Glide(ScrollViewer sv) => _sv = sv;

        public void Add(double delta)
        {
            double from = _running ? _target : _sv.VerticalOffset;
            _target = Math.Clamp(from + delta, 0, _sv.ScrollableHeight);
            if (_running) return;

            _running = true;
            _lastSet = _sv.VerticalOffset;
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            TimeSpan now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.Zero;

            // Someone else moved the viewer (scrollbar drag, keyboard, BringIntoView) → stop.
            if (Math.Abs(_sv.VerticalOffset - _lastSet) > 1.0 || !_sv.IsVisible)
            {
                Stop();
                return;
            }

            // RenderingTime repeats when WPF renders the same frame twice — skip those.
            if (now == _lastFrame) return;
            double dt = _lastFrame == TimeSpan.Zero ? 1.0 / 60 : Math.Min((now - _lastFrame).TotalSeconds, 0.05);
            _lastFrame = now;

            _target = Math.Min(_target, _sv.ScrollableHeight); // content may have shrunk
            double current = _sv.VerticalOffset;
            double diff = _target - current;
            double next = Math.Abs(diff) < 0.5
                ? _target
                : current + diff * (1 - Math.Exp(-Speed * dt));

            _sv.ScrollToVerticalOffset(next);
            _lastSet = next;
            if (next == _target) Stop();
        }

        private void Stop()
        {
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
        }
    }
}
