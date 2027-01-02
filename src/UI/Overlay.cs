using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Otkat;

/// <summary>Узкая панель у левого края экрана. Обычное окно поверх всех: в игру ничего не внедряется.</summary>
public sealed class Overlay : Window
{
    const double PanelW = 372;
    readonly Core _c = Core.I; readonly TranslateTransform _tr = new(-PanelW, 0); readonly Border _box; readonly ContentControl _page = new() { Focusable = false }; readonly TextBlock _title; readonly Button _backBtn, _gear; readonly DispatcherTimer _tm;
    IntPtr _game; bool _open; GameInput _in; readonly KeyNav _nav; readonly Border _foot; long _openedAt; string _where = ""; SettingsPage _set; Action _live = () => { }; int _gen;
    public Action<string> OpenClip; /// <summary>Для проверок: панель видна на снимках экрана.</summary>
    public static bool Capturable; public bool IsOpen => _open;

    public Overlay()
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; Title = "Откат: оверлей"; WindowStartupLocation = WindowStartupLocation.Manual; Width = PanelW; Height = 600;
        _title = Look.Text("Откат", 17, true); _title.VerticalAlignment = VerticalAlignment.Center;
        _backBtn = Btn("\uE72B", "Назад", () => Go("")); _backBtn.Margin = new Thickness(-10, 0, 6, 0); _gear = Btn("\uE713", "Настройки", () => Go("set")); var x = Btn("\uE8BB", "Закрыть (Esc)", Hide2); x.FontSize = 12;
        var head = new DockPanel { Margin = new Thickness(20, 0, 10, 0), Height = 58 }; DockPanel.SetDock(x, Dock.Right); DockPanel.SetDock(_gear, Dock.Right); DockPanel.SetDock(_backBtn, Dock.Left); head.Children.Add(x); head.Children.Add(_gear); head.Children.Add(_backBtn); head.Children.Add(_title);
        var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition()); var hb = new Border { Background = Look.Solid(Colors.White, 0.05), Child = head }; g.Children.Add(hb); Grid.SetRow(_page, 1); g.Children.Add(_page);
        var ft = Look.Text("Стрелки: выбор   Enter: нажать   Esc: назад", 12.5, false, true); ft.HorizontalAlignment = HorizontalAlignment.Center; _foot = new Border { Background = Look.Solid(Colors.White, 0.05), Padding = new Thickness(0, 11, 0, 12), Child = ft, Visibility = Visibility.Collapsed };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.SetRow(_foot, 2); g.Children.Add(_foot); var ring = new Canvas(); Grid.SetRowSpan(ring, 3); g.Children.Add(ring); _nav = new KeyNav(g, _page, ring); g.LayoutUpdated += (_, _) => _nav.Follow();
        _box = new Border { Background = new SolidColorBrush(Color.FromArgb(240, 18, 18, 19)), BorderBrush = Look.Solid(Colors.White, 0.09), BorderThickness = new Thickness(0, 0, 1, 0), Child = g, RenderTransform = _tr }; Content = _box;
        _tm = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) }; _tm.Tick += (_, _) => { if (_in != null && Win.GetForegroundWindow() != _game) { Hide2(false); return; } _live(); };
        _c.Changed += () => { if (_open && _where != "set") Dispatcher.BeginInvoke(Refresh); }; _c.ClipSaved += _ => { if (_open && _where is "" or "clips") Refresh(); };
        SourceInitialized += (_, _) => { HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Hook); if (!Capturable && !Win.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, 0x11)) Log.Info("оверлей: скрыть от записи не удалось"); };
        Deactivated += (_, _) => { if (_open && _in == null && Clock.Now - _openedAt > 6_000_000) Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { Win.GetWindowThreadProcessId(Win.GetForegroundWindow(), out var p); if (_open && p != Environment.ProcessId) Hide2(false); }); };
        PreviewKeyDown += (_, e) => { if (e.Key != Key.Escape || SettingsPage.Capturing) return; e.Handled = true; if (_where != "") Go(""); else Hide2(); };
    }
    static Button Btn(string g, string tip, Action a) { var b = new Button { Style = Look.S("IconBtn"), Content = g, ToolTip = tip, Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center }; b.Click += (_, e) => { e.Handled = true; a(); }; return b; }

    /// <summary>Панель открыта поверх игры: игра при этом остаётся активной и не сворачивается.</summary>
    public bool OverGame => _in != null;
    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { if (msg == 0x21 && _in != null) { handled = true; return 3; } return IntPtr.Zero; } // щелчок не делает панель активным окном

    public void Toggle()
    {
        if (_open) { Hide2(); return; }
        _game = Win.GetForegroundWindow(); var b = (_game != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(_game) : System.Windows.Forms.Screen.PrimaryScreen).Bounds;
        Win.GetWindowThreadProcessId(_game, out var pid);
        var name = System.IO.Path.GetFileNameWithoutExtension(Win.ProcessPath(pid));
        bool known = name.Length != 0 && _c.S.GameApps.Split(',', StringSplitOptions.TrimEntries)
            .Any(n => string.Equals(System.IO.Path.GetFileNameWithoutExtension(n), name, StringComparison.OrdinalIgnoreCase));
        bool over = known || Win.IsFullscreen(_game, b.X, b.Y, b.Width, b.Height);
        const int passive = 0x08000000 | 0x20; // WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
        ShowActivated = !over;
        var h = new WindowInteropHelper(this).EnsureHandle();
        int ex = Win.GetWindowLongW(h, -20) & ~passive;
        Win.SetWindowLongW(h, -20, over ? ex | passive : ex);
        Win.SetWindowPos(h, new IntPtr(-1), b.X, b.Y, 10, 10, 0x10);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; int w = (int)Math.Round(PanelW * dpi);
        _open = true; _openedAt = Clock.Now; SettingsPage.InGame = over;
        if (over)
        {
            Log.Info("оверлей: открываю поверх игры, не забирая у неё фокус");
            if (!Win.SelfElevated && Win.IsElevated(pid)) Log.Info("оверлей: игра запущена от администратора, стрелки и Esc могут остаться у неё");
            _in = new GameInput(_game, k => { if (k != Key.Escape) _nav.Press(k); else if (_where != "") Go(""); else Hide2(); });
        }
        _foot.Visibility = over ? Visibility.Visible : Visibility.Collapsed; Go(""); Show(); Win.SetWindowPos(h, new IntPtr(-1), b.X, b.Y, w, b.Height, over ? 0x50u : 0x40u); if (!over) { Win.ForceForeground(h); Activate(); } _tm.Start();
        _tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-PanelW, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = new CubicEase() });
    }

    void Hide2() => Hide2(true);
    void Hide2(bool back)
    {
        if (!_open) return; _open = false; _tm.Stop(); bool over = _in != null; _in?.Dispose(); _in = null; _nav.Sync(false, false); SettingsPage.InGame = false;
        _gen++; _set?.Detach(); _set = null; _live = () => { };
        var a = new DoubleAnimation(-PanelW, TimeSpan.FromMilliseconds(130)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        a.Completed += (_, _) => { if (!_open) { Hide(); _page.Content = null; } }; _tr.BeginAnimation(TranslateTransform.XProperty, a);
        if (over || !back || _game == IntPtr.Zero || !Win.IsWindow(_game)) return;
        if (Win.IsIconic(_game)) Win.ShowWindow(_game, 9); // игра свернулась из полного экрана: возвращаем
        Win.ForceForeground(_game);
    }

    public void Go(string where)
    {
        _where = where; _set?.Detach(); _set = null; _live = () => { };
        _backBtn.Visibility = where == "" ? Visibility.Collapsed : Visibility.Visible; _gear.Visibility = where == "" ? Visibility.Visible : Visibility.Collapsed;
        _title.Text = where switch { "set" => "Настройки", "clips" => "Откаты", "replay" => "Мгновенный повтор", _ => "Откат" };
        Refresh(); _nav.Sync(_in != null, true); if (_in == null) Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _page.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)));
    }
    void Refresh() { _gen++; switch (_where) { case "set": _page.Content = _set = new SettingsPage(true); break; case "clips": Clips(); break; case "replay": Replay(); break; default: Main(); break; } }

    static Border Sep() => new() { Height = 1, Background = Look.Solid(Colors.White, 0.1), Margin = new Thickness(20, 8, 14, 8) };
    /// <summary>Строка как у NVIDIA: название, под ним клавиша и действие, справа значок.</summary>
    static Button Row(string name, string sub, FrameworkElement right, Action a, out TextBlock subText)
    {
        var d = new DockPanel(); if (right != null) { right.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        subText = Look.Text(sub, 12.5, false, true); subText.Margin = new Thickness(0, 2, 0, 0); var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; st.Children.Add(Look.Text(name, 15)); if (sub != null) st.Children.Add(subText); d.Children.Add(st);
        var b = new Button { Style = Look.S("Row"), Content = d }; b.Click += (_, _) => a(); return b;
    }
    static TextBlock Chev() { var t = Look.Glyph("\uE76C", 11); t.Margin = new Thickness(12, 0, 10, 0); return t; }
    CheckBox Sw(bool on, Action a) { var c = new CheckBox { Style = Look.S("Switch"), IsChecked = on, Margin = new Thickness(8, 0, 4, 0) }; c.Click += (_, e) => { e.Handled = true; a(); }; return c; }

    void Main()
    {
        var s = _c.S; var p = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        p.Children.Add(Row("Откаты", null, Chev(), () => Go("clips"), out _));
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 2, 14, 6), Height = 62 }; strip.Children.Add(Look.Text("Загружаю…", 12.5, false, true)); p.Children.Add(strip); Strip(strip, _gen); p.Children.Add(Sep());
        bool r = _c.Recording; var ri = Look.Glyph(r ? "\uE71A" : "\uE7C8", 17); ri.Foreground = Look.B("Rec"); ri.Margin = new Thickness(8, 0, 8, 0);
        p.Children.Add(Row("Запись", "", ri, () => _c.ToggleRecord(), out var rs));
        var right = new StackPanel { Orientation = Orientation.Horizontal }; var save = Btn("\uE74E", "Сохранить повтор сейчас", () => _c.SaveReplay()); save.IsEnabled = s.ReplayEnabled; right.Children.Add(save); right.Children.Add(Chev());
        p.Children.Add(Row("Мгновенный повтор", "", right, () => Go("replay"), out var ps)); p.Children.Add(Sep());
        p.Children.Add(Row("Микрофон", Hotkeys.Pretty(s.KeyMic) + (s.MicEnabled ? ", записывается" : ", не записывается"), Sw(s.MicEnabled, _c.ToggleMic), _c.ToggleMic, out _));
        _live = () =>
        {
            rs.Text = _c.Recording ? $"{Hotkeys.Pretty(s.KeyRecord)}, остановить · {Core.Time(_c.RecordTime.TotalSeconds)}" : Hotkeys.Pretty(s.KeyRecord) + ", начать";
            ps.Text = !s.ReplayEnabled ? "Выключен" : $"{Hotkeys.Pretty(s.KeyReplay)}, сохранить последние {Core.Time(s.ReplaySeconds)}";
        };
        _live(); _page.Content = p;
    }
    async void Strip(StackPanel strip, int gen)
    {
        var all = await ClipStore.Load(); if (gen != _gen) return; strip.Children.Clear();
        if (all.Count == 0) { var t = Look.Text("Пока пусто. Сохрани первый повтор", 12.5, false, true); t.VerticalAlignment = VerticalAlignment.Center; strip.Children.Add(t); return; }
        foreach (var c in all.Take(3)) { var pic = ClipStore.Picture(c, 106, 60, 6); pic.Margin = new Thickness(0, 0, 8, 0); pic.Cursor = Cursors.Hand; pic.ToolTip = $"{c.Game}, {c.When}. Открыть в приложении"; pic.MouseLeftButtonUp += (_, _) => OpenInApp(c.Path); strip.Children.Add(pic); }
    }
    void OpenInApp(string path) { Hide2(false); OpenClip?.Invoke(path); }

    async void Clips()
    {
        int gen = _gen; var all = await ClipStore.Load(); if (gen != _gen) return;
        var p = new StackPanel { Margin = new Thickness(0, 6, 0, 16) };
        var hint = Look.Text(all.Count == 0 ? "Пока пусто. Здесь будет только то, что снято в GOAT Clips." : _in != null ? "Enter откроет откат в приложении, игра при этом свернётся" : "Нажми на откат, чтобы открыть его в приложении", 12.5, false, true); hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(20, 8, 14, 8); p.Children.Add(hint);
        foreach (var c in all.Take(40))
        {
            var d = new DockPanel(); var pic = ClipStore.Picture(c, 106, 60, 6); DockPanel.SetDock(pic, Dock.Left); d.Children.Add(pic); var del = Look.Confirm("Удалить в корзину", () => { ClipStore.Delete(c); Refresh(); }); del.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(del, Dock.Right); d.Children.Add(del);
            var st = new StackPanel { Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }; st.Children.Add(Look.Text(c.Game, 14)); st.Children.Add(Look.Text($"{c.Kind} · {c.When}", 12.5, false, true)); d.Children.Add(st);
            var b = new Button { Style = Look.S("Row"), Content = d, Padding = new Thickness(20, 7, 10, 7) }; b.Click += (_, _) => OpenInApp(c.Path); p.Children.Add(b);
        }
        _page.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = p, Focusable = false };
    }

    void Replay()
    {
        var s = _c.S; var p = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        p.Children.Add(Row("Включён", "Всегда помнит последние минуты", Sw(s.ReplayEnabled, _c.ToggleReplay), _c.ToggleReplay, out _)); p.Children.Add(Sep());
        var len = new StackPanel { Margin = new Thickness(20, 8, 14, 12) }; len.Children.Add(Look.Text("Сколько сохранять", 15));
        var big = Look.Text(Core.Time(s.ReplaySeconds), 34, true); big.HorizontalAlignment = HorizontalAlignment.Center; var sl = new Slider { Minimum = Settings.MinReplay, Maximum = Settings.MaxReplay, Value = s.ReplaySeconds, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(sl, "Длина повтора"); sl.ValueChanged += (_, e) => { s.ReplaySeconds = (int)Math.Round(e.NewValue); big.Text = Core.Time(s.ReplaySeconds); _c.S.Save(); _c.Engine?.SetLength(s.ReplaySeconds); };
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 4) }; var m = Btn("\uE738", "На секунду меньше", () => sl.Value--); var pl = Btn("\uE710", "На секунду больше", () => sl.Value++); DockPanel.SetDock(m, Dock.Left); DockPanel.SetDock(pl, Dock.Right); row.Children.Add(m); row.Children.Add(pl); row.Children.Add(big); len.Children.Add(row); len.Children.Add(sl);
        var ends = new DockPanel(); var e6 = Look.Text("6:00", 12, false, true); DockPanel.SetDock(e6, Dock.Right); ends.Children.Add(e6); ends.Children.Add(Look.Text("1:30", 12, false, true)); len.Children.Add(ends); p.Children.Add(len);
        var save = new Button { Style = Look.S("Primary"), Content = "Сохранить повтор", Margin = new Thickness(20, 6, 14, 6), Padding = new Thickness(0, 11, 0, 11), IsEnabled = s.ReplayEnabled }; save.Click += (_, _) => _c.SaveReplay(); p.Children.Add(save);
        var st = Look.Text("", 12.5, false, true); st.Margin = new Thickness(20, 4, 14, 0); p.Children.Add(st);
        _live = () => st.Text = s.ReplayEnabled ? $"Накоплено {Core.Time(Math.Min(_c.Engine?.Hub.BufferedSeconds ?? 0, s.ReplaySeconds))}" : ""; _live(); _page.Content = p;
    }
    protected override void OnClosing(CancelEventArgs e) { if (!((App)Application.Current).Quitting) { e.Cancel = true; Hide2(); } }
}
