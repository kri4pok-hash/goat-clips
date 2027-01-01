using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Otkat;

/// <summary>Заставка поверх окна. Картинку рисует страница Splash\index.html, она же закрывает диафрагму; открывается диафрагма уже здесь, над приложением. После заставки браузер выгружается целиком.</summary>
public sealed class Splash : Grid
{
    WebView2 _v; readonly Iris _iris = new() { Visibility = Visibility.Hidden }; readonly Action _done; readonly DispatcherTimer _guard; bool _gone, _leaving;

    public Splash(Action done)
    {
        _done = done; Background = Brushes.Black; Children.Add(_iris);
        _guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) }; _guard.Tick += (_, _) => { Log.Info("заставка не ответила, пропускаю"); Finish(); };
        Loaded += Start;
    }

    async void Start(object s, RoutedEventArgs e)
    {
        Loaded -= Start; _guard.Start();
        try
        {
            _v = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black }; Children.Add(_v);
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Settings.Dir, "web")); if (_gone) return;
            await _v.EnsureCoreWebView2Async(env); if (_gone) return;
            var c = _v.CoreWebView2; var o = c.Settings; o.AreDevToolsEnabled = o.AreDefaultContextMenusEnabled = o.AreBrowserAcceleratorKeysEnabled = o.IsStatusBarEnabled = o.IsZoomControlEnabled = false;
            c.SetVirtualHostNameToFolderMapping("clips.goat.example", Path.Combine(AppContext.BaseDirectory, "Splash"), CoreWebView2HostResourceAccessKind.Allow);
            c.WebMessageReceived += (_, m) => Said(m.TryGetWebMessageAsString()); c.ProcessFailed += (_, x) => { Log.Info("заставка: " + x.ProcessFailedKind); Dispatcher.BeginInvoke(Finish); };
            c.Navigate("https://clips.goat.example/index.html?sec=" + Core.I.S.ReplaySeconds);
        }
        catch (Exception x) { if (!_gone) { Log.Error("splash", x); Finish(); } }
    }

    void Said(string m)
    {
        if (_gone) return;
        if (m == "ready") { _guard.Stop(); if (Window.GetWindow(this)?.IsActive == true) _v.Focus(); if (_leaving) Enter(); }
        else if (m == "shut") Open();
        else { Log.Info("заставка: " + m); Finish(); }
    }

    /// <summary>Клавиша нажата, пока фокус ещё не на странице.</summary>
    public void Enter() { _leaving = true; if (_v?.CoreWebView2 != null) _ = _v.CoreWebView2.ExecuteScriptAsync("window.enter&&window.enter()"); }

    async void Open()
    {
        _guard.Stop(); _iris.Visibility = Visibility.Visible; await Task.Delay(120); if (_gone) return;
        Background = null; Unload(); await Task.Delay(160); if (_gone) return;
        if (!SystemParameters.ClientAreaAnimation) { Finish(); return; }
        var a = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(620)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } }; a.Completed += (_, _) => Finish();
        _iris.BeginAnimation(Iris.OpenProperty, a);
    }

    void Unload() { var v = _v; _v = null; if (v == null) return; Children.Remove(v); try { v.Dispose(); } catch (Exception x) { Log.Error("splash drop", x); } }
    public void Finish() { if (_gone) return; _gone = true; _guard.Stop(); Unload(); _done(); }
}

/// <summary>Диафрагма: восемь лепестков. Числа те же, что в Splash\splash.js, иначе стык будет заметен.</summary>
public sealed class Iris : FrameworkElement
{
    public static readonly DependencyProperty OpenProperty = DependencyProperty.Register("Open", typeof(double), typeof(Iris), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Pen Edge = new(Look.Solid(Look.C("#34343A")), 1.5) { LineJoin = PenLineJoin.Round };
    public Iris() { ClipToBounds = true; IsHitTestVisible = false; }
    protected override void OnRender(DrawingContext g)
    {
        const int n = 8; double w = ActualWidth, h = ActualHeight, open = (double)GetValue(OpenProperty), full = Math.Sqrt(w * w + h * h) * .56, r = full * open, far = full * 3, turn = (1 - open) * 1.1, st = 2 * Math.PI / n;
        Point At(double a, double d, Point p) => new(p.X + d * Math.Cos(a), p.Y + d * Math.Sin(a));
        for (int i = 0; i < n; i++)
        {
            double a = turn + i * st, d = a + st / 2 + Math.PI / 2; var c = new Point(w / 2, h / 2); var p1 = At(a, r, c); var p2 = At(a + st, r, c); byte v = (byte)(14 + 5 * (i % 2));
            var f = new StreamGeometry(); using (var x = f.Open()) { x.BeginFigure(p1, true, true); x.PolyLineTo(new[] { p2, At(d, far, p2), At(d - st, far, p1) }, true, true); }
            g.DrawGeometry(Look.Solid(Color.FromRgb(v, v, (byte)(v + 1))), Edge, f);
        }
    }
}
