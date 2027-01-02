using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Otkat;

/// <summary>Управление панелью стрелками, когда у окна нет фокуса: рамка показывает выбранное, Enter нажимает, влево и вправо двигают ползунок. Списки листает только Enter: смена картинки начинает повтор заново, случайно её задеть нельзя.</summary>
public sealed class KeyNav
{
    readonly FrameworkElement _root, _page; readonly Canvas _layer; readonly Border _ring = new() { BorderBrush = Look.B("Text"), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(9), Visibility = Visibility.Collapsed };
    FrameworkElement _sel; Point _at; bool _on;

    public KeyNav(FrameworkElement root, FrameworkElement page, Canvas layer) { _root = root; _page = page; _layer = layer; layer.IsHitTestVisible = false; layer.ClipToBounds = true; layer.Children.Add(_ring); }

    /// <summary>Страница появилась или перерисовалась. first: начать сверху, иначе остаться на том же месте.</summary>
    public void Sync(bool on, bool first)
    {
        _on = on; if (!on) { _sel = null; _ring.Visibility = Visibility.Collapsed; return; }
        _root.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (!_on) return; var l = All(_page); if (l.Count == 0) l = All(_root); if (l.Count > 0) Pick(first ? l.OrderBy(e => Box(e).Top).First() : l.MinBy(e => (Mid(e) - _at).Length)); });
    }
    /// <summary>Рамка следует за элементом при прокрутке и перестройке.</summary>
    public void Follow()
    {
        if (!_on || _sel == null) return; if (!_sel.IsVisible || PresentationSource.FromVisual(_sel) == null) { Sync(true, false); return; }
        var b = Box(_sel); _ring.Visibility = Visibility.Visible; Canvas.SetLeft(_ring, b.X - 3); Canvas.SetTop(_ring, b.Y - 3); _ring.Width = b.Width + 6; _ring.Height = b.Height + 6;
    }

    Rect Box(FrameworkElement e) { var b = e.TransformToAncestor(_root).TransformBounds(new Rect(e.RenderSize)); b.Intersect(new Rect(5, 0, Math.Max(0, _root.ActualWidth - 10), 1e6)); return b.IsEmpty ? default : b; }
    Point Mid(FrameworkElement e) { var b = Box(e); return new Point(b.X + b.Width / 2, b.Y + b.Height / 2); }
    static List<FrameworkElement> All(DependencyObject o)
    {
        var l = new List<FrameworkElement>();
        void Walk(DependencyObject x)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(x); i++)
            {
                var c = VisualTreeHelper.GetChild(x, i); if (c is FrameworkElement { IsVisible: false }) continue;
                if (c is ScrollBar) continue;
                if (c is Button or CheckBox or RadioButton or Slider or ComboBox && c is FrameworkElement { IsEnabled: true } f && f.ActualWidth > 0) { l.Add(f); if (c is not Button) continue; }
                Walk(c);
            }
        }
        Walk(o); return l;
    }

    void Pick(FrameworkElement e)
    {
        if (e == null) return;
        if (_sel != null && _sel != e) _sel.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent }); // «Удалить?» возвращается в корзину
        _sel = e; e.BringIntoView(); _root.UpdateLayout(); _at = Mid(e); Follow();
    }

    public void Press(Key k)
    {
        if (_sel == null || !_sel.IsVisible) { Sync(true, false); return; }
        int dir = k switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
        if (k == Key.Enter) { Act(); return; }
        if (k is Key.Left or Key.Right && _sel is Slider s) { s.Value = Math.Clamp(s.Value + dir * (s.SmallChange < 1 ? 5 : s.SmallChange), s.Minimum, s.Maximum); return; }
        var all = All(_root); all.Remove(_sel); var a = Mid(_sel); bool row = k is Key.Left or Key.Right;
        var next = all.Select(e => (e, d: Mid(e) - a)).Where(x => row ? Math.Abs(x.d.Y) < 14 && x.d.X * dir > 3 : x.d.Y * dir > 14).ToList(); if (next.Count == 0) return;
        if (row) { Pick(next.MinBy(x => Math.Abs(x.d.X)).e); return; }
        double near = next.Min(x => Math.Abs(x.d.Y)); Pick(next.Where(x => Math.Abs(x.d.Y) < near + 14).MinBy(x => Math.Abs(x.d.X)).e);
    }

    void Act()
    {
        switch (_sel)
        {
            case RadioButton r: r.IsChecked = true; break;
            case CheckBox c: c.IsChecked = c.IsChecked != true; break;
            case Button: break;
            case ComboBox b: b.SelectedIndex = (b.SelectedIndex + 1) % Math.Max(1, b.Items.Count); return;
            default: return;
        }
        _sel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, _sel));
    }
}
