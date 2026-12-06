using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GamerUtilityTool.Views.Controls;

/// <summary>
/// Shows the shell's current page and KEEPS every visited page's view alive (collapsed)
/// instead of rebuilding it. A plain ContentControl re-instantiated the whole page — XAML
/// parse, template expansion, first layout — on every sidebar click, which is the hitch you
/// felt when switching pages. Cached views also keep their scroll position.
///
/// Each switch plays a short entrance (fade + 8 px rise, ~180 ms). Only Opacity and a
/// RenderTransform are animated, so it never triggers a re-layout.
///
/// Views resolve through the window's implicit DataTemplates (DataType → page), exactly
/// like the ContentControl did. <see cref="TrimCache"/> drops every view but the current
/// one (called when the dashboard goes back to the tray, so hidden pages don't hold RAM).
/// </summary>
public sealed class PageHost : Grid
{
    public static readonly DependencyProperty PageProperty =
        DependencyProperty.Register(nameof(Page), typeof(object), typeof(PageHost),
            new PropertyMetadata(null, (d, e) => ((PageHost)d).ShowPage(e.NewValue)));

    public object? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private static readonly Duration EnterDuration = new(TimeSpan.FromMilliseconds(180));

    private readonly Dictionary<object, ContentPresenter> _views = new(ReferenceEqualityComparer.Instance);
    private ContentPresenter? _current;

    public PageHost()
    {
        ClipToBounds = true; // the rise animation must not draw over the title bar
    }

    private void ShowPage(object? page)
    {
        if (_current is not null) _current.Visibility = Visibility.Collapsed;
        _current = null;
        if (page is null) return;

        if (!_views.TryGetValue(page, out ContentPresenter? view))
        {
            view = new ContentPresenter
            {
                Content = page,
                RenderTransform = new TranslateTransform(),
            };
            _views[page] = view;
            Children.Add(view);
        }

        view.Visibility = Visibility.Visible;
        _current = view;
        PlayEnter(view);
    }

    private static void PlayEnter(UIElement view)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, EnterDuration) { EasingFunction = ease });
        if (view.RenderTransform is TranslateTransform t)
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, EnterDuration) { EasingFunction = ease });
    }

    /// <summary>Releases every cached page view except the one on screen.</summary>
    public void TrimCache()
    {
        foreach (var kv in _views.ToArray())
        {
            if (ReferenceEquals(kv.Value, _current)) continue;
            Children.Remove(kv.Value);
            kv.Value.Content = null;
            _views.Remove(kv.Key);
        }
    }
}
