using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Otkat;

public partial class MainWindow : Window
{
    readonly Core _c = Core.I; readonly DispatcherTimer _tm; readonly Dictionary<ClipItem, FrameworkElement> _cards = new(); SettingsPage _set; Editor _ed; int _gen; public bool Quit; Splash _splash;
    const double W = 340, H = 191;
    public Editor CurrentEditor => _ed;

    public MainWindow()
    {
        InitializeComponent();
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/icon.ico"));
        SourceInitialized += (_, _) => { int on = 1; var h = new WindowInteropHelper(this).Handle; Win.DwmSetWindowAttribute(h, 20, ref on, 4); int r = 2; Win.DwmSetWindowAttribute(h, 33, ref r, 4); };
        StateChanged += (_, _) => { Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : default; MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; if (WindowState == WindowState.Minimized) _ed?.Pause(); };
        _tm = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) }; _tm.Tick += (_, _) => Live();
        _c.Changed += Sync; _c.ClipSaved += _ => Reload();
        IsVisibleChanged += (_, _) => { if (IsVisible) { Sync(); _tm.Start(); Reload(); } else { _tm.Stop(); CloseEditor(); _splash?.Finish(); Unload(); } };
        PreviewKeyDown += OnKey; TabClips.IsChecked = true;
    }

    public void ShowSplash()
    {
        if (_splash != null) return;
        _splash = new Splash(() => { Root.Children.Remove(_splash); _splash = null; if (IsActive) { Activate(); Focus(); } });
        Grid.SetRowSpan(_splash, 2); Panel.SetZIndex(_splash, 10); Root.Children.Add(_splash);
    }

    void Sync()
    {
        var s = _c.S; ReplaySw.IsChecked = s.ReplayEnabled; SaveBtn.IsEnabled = s.ReplayEnabled; SaveBtn.ToolTip = Hotkeys.Pretty(s.KeyReplay);
        RecBtn.ToolTip = Hotkeys.Pretty(s.KeyRecord); MicBtn.Content = s.MicEnabled ? "\uE720" : "\uF781"; MicBtn.Foreground = Look.B(s.MicEnabled ? "Text" : "Mute"); MicBtn.ToolTip = (s.MicEnabled ? "Микрофон записывается" : "Микрофон не записывается") + ", " + Hotkeys.Pretty(s.KeyMic);
        EmptyHint.Text = $"{Hotkeys.Pretty(s.KeyReplay)} сохранит последние {Core.Time(s.ReplaySeconds)}, {Hotkeys.Pretty(s.KeyRecord)} начнёт запись.\nПоявится только то, что снято в этом приложении."; Live();
    }
    void Live()
    {
        var s = _c.S; var e = _c.Engine; bool r = _c.Recording;
        RecBtn.Content = r ? "Остановить  " + Core.Time(_c.RecordTime.TotalSeconds) : "Начать запись"; RecBtn.Background = Look.B(r ? "Rec" : "Card");
        ReplayTitle.Text = s.ReplayEnabled ? "Повтор включён, " + Core.Time(s.ReplaySeconds) : "Повтор выключен";
        double b = Math.Min(e?.Hub.BufferedSeconds ?? 0, s.ReplaySeconds);
        ReplayState.Text = e?.LastError is { } err ? "Захват восстанавливается: " + err : !s.ReplayEnabled ? "Включи, чтобы сохранять последние минуты игры" : b >= s.ReplaySeconds - 1 ? "Готов сохранить всё целиком" : $"Накоплено {Core.Time(b)}";
    }

    /// <summary>Окно спрятано: картинки ему не нужны. Сборка мусора фоновая, захват она не останавливает.</summary>
    void Unload()
    {
        _gen++; foreach (var p in _cards.Values) (p.Parent as Panel)?.Children.Remove(p);
        _cards.Clear(); List.Children.Clear(); Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => GC.Collect(2, GCCollectionMode.Forced, false));
    }

    public async void Reload()
    {
        int g = ++_gen; var all = await ClipStore.Load(); if (g != _gen) return;
        foreach (var p in _cards.Values) (p.Parent as Panel)?.Children.Remove(p);
        List.Children.Clear(); Empty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var day in all.GroupBy(c => c.Time.Date))
        {
            var t = Look.Text(day.Key == DateTime.Today ? "Сегодня" : day.Key == DateTime.Today.AddDays(-1) ? "Вчера" : day.Key.ToString("d MMMM"), 15, true); t.Margin = new Thickness(0, 0, 0, 12); List.Children.Add(t);
            var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) }; foreach (var c in day) { if (!_cards.TryGetValue(c, out var card)) _cards[c] = card = Card(c); w.Children.Add(card); } List.Children.Add(w);
        }
    }

    FrameworkElement Card(ClipItem c)
    {
        var pic = ClipStore.Picture(c, W, H, 10); var hover = new Border { Background = Look.Solid(Colors.White, 0.07), CornerRadius = new CornerRadius(10), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        var g = new Grid { Width = W, Height = H }; g.Children.Add(pic); g.Children.Add(hover);
        var open = new Button { Style = Look.S("IconBtn"), Content = "\uE838", ToolTip = "Показать в папке" }; open.Click += (_, e) => { e.Handled = true; ClipStore.Reveal(c.Path); };
        var acts = new StackPanel { Orientation = Orientation.Horizontal }; acts.Children.Add(open); acts.Children.Add(Look.Confirm("Удалить в корзину", () => { ClipStore.Delete(c); Reload(); }));
        var d = new DockPanel { Margin = new Thickness(2, 8, 0, 0) }; DockPanel.SetDock(acts, Dock.Right); d.Children.Add(acts);
        var st = new StackPanel(); st.Children.Add(Look.Text(c.Game, 14, true)); st.Children.Add(Look.Text($"{c.Kind} · {c.Time:HH:mm} · {c.Size / 1e6:F0} МБ", 12.5, false, true)); d.Children.Add(st);
        var all = new StackPanel { Width = W, Margin = new Thickness(0, 0, 18, 18), Cursor = Cursors.Hand, Background = Brushes.Transparent, Focusable = true, FocusVisualStyle = Look.S("Focus") }; all.Children.Add(g); all.Children.Add(d);
        all.MouseEnter += (_, _) => hover.Visibility = Visibility.Visible; all.MouseLeave += (_, _) => hover.Visibility = Visibility.Collapsed;
        all.MouseLeftButtonUp += (_, _) => Open(c.Path); all.KeyDown += (_, e) => { if (e.Key == Key.Enter && e.OriginalSource == all) Open(c.Path); };
        return all;
    }

    public void Open(string path)
    {
        _splash?.Finish(); CloseEditor();
        try { _ed = new Editor(path, () => { CloseEditor(); OnTab(null, null); }); }
        catch (Exception x) { Log.Error("editor", x); MessageBox.Show(this, "Не получилось открыть видео: " + x.Message, "GOAT Clips"); return; }
        Tabs.Visibility = Home.Visibility = Visibility.Collapsed; Grid.SetRow(Page, 0); Grid.SetRowSpan(Page, 2); Page.Content = _ed;
    }
    public void CloseEditor() { if (_ed == null) return; var e = _ed; _ed = null; e.Dispose(); Grid.SetRowSpan(Page, 1); Grid.SetRow(Page, 1); Page.Content = TabSet.IsChecked == true ? _set : null; Tabs.Visibility = Visibility.Visible; Home.Visibility = TabSet.IsChecked == true ? Visibility.Collapsed : Visibility.Visible; }
    public void ShowSettings() { CloseEditor(); TabSet.IsChecked = true; }
    public void ShowClips() { CloseEditor(); TabClips.IsChecked = true; }

    void OnTab(object s, RoutedEventArgs e)
    {
        bool set = TabSet.IsChecked == true; Page.Content = set ? _set = new SettingsPage(false) : null; if (!set) { _set?.Detach(); _set = null; }
        Home.Visibility = set ? Visibility.Collapsed : Visibility.Visible; if (!set && IsVisible) Reload();
    }
    void OnReplay(object s, RoutedEventArgs e) => _c.ToggleReplay(); void OnMic(object s, RoutedEventArgs e) => _c.ToggleMic(); void OnRecord(object s, RoutedEventArgs e) => _c.ToggleRecord(); void OnSave(object s, RoutedEventArgs e) => _c.SaveReplay();
    void OnMin(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized; void OnMax(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; void OnHide(object s, RoutedEventArgs e) => Close();
    void OnKey(object s, KeyEventArgs e)
    {
        if (_splash != null) { if (!e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None && e.Key is not (Key.System or Key.Tab)) { _splash.Enter(); e.Handled = true; } return; }
        if (e.OriginalSource is TextBox || SettingsPage.Capturing || _ed == null) return;
        if (e.Key == Key.Escape) { _ed.Back(); e.Handled = true; } else if (_ed.HandleKey(e.Key)) e.Handled = true;
    }
    protected override void OnClosing(CancelEventArgs e) { if (!Quit) { e.Cancel = true; Hide(); } }
}
