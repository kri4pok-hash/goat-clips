using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Otkat;

/// <summary>Короткое уведомление. Не забирает фокус, игра не сворачивается.</summary>
public sealed class ToastWindow : Window
{
    readonly TextBlock _t = new() { FontSize = 15, FontWeight = FontWeights.SemiBold }, _s = new() { FontSize = 13, Margin = new Thickness(0, 2, 0, 0) }; readonly Border _dot; readonly DispatcherTimer _tm;
    public ToastWindow()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ShowInTaskbar = false; ShowActivated = false; Topmost = true; Focusable = false; IsHitTestVisible = false; SizeToContent = SizeToContent.WidthAndHeight; Title = "GOAT Clips: уведомление"; WindowStartupLocation = WindowStartupLocation.Manual;
        _s.Foreground = Look.B("Mute"); _dot = new Border { Width = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 14, 0) };
        var sp = new StackPanel(); sp.Children.Add(_t); sp.Children.Add(_s); var d = new DockPanel(); d.Children.Add(_dot); d.Children.Add(sp);
        Content = new Border { Background = Look.B("Panel"), BorderBrush = Look.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 12, 22, 12), MinWidth = 270, MaxWidth = 460, Child = d };
        _tm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) }; _tm.Tick += (_, _) => { _tm.Stop(); Hide(); };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Win.SetWindowLongW(h, -20, Win.GetWindowLongW(h, -20) | 0x08000000 | 0x20 | 0x80); // без фокуса, сквозь мышь, не в Alt+Tab
            Win.SetWindowDisplayAffinity(h, 0x11);
        };
    }
    public void Say(string t, string s, bool bad)
    {
        _t.Text = t; _s.Text = s; _s.Visibility = s == "" ? Visibility.Collapsed : Visibility.Visible; _dot.Background = Look.B(bad ? "Rec" : "Accent");
        if (!IsVisible) Show();
        UpdateLayout();
        var scr = System.Windows.Forms.Screen.PrimaryScreen.Bounds; var h = new WindowInteropHelper(this).Handle; double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Win.SetWindowPos(h, new IntPtr(-1), (int)(scr.Right - (ActualWidth + 24) * k), scr.Y + (int)(24 * k), 0, 0, 0x1 | 0x10 | 0x40);
        _tm.Stop(); _tm.Start();
    }
}
