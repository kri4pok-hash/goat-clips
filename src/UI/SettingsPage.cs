using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NAudio.CoreAudioApi;

namespace Otkat;

public sealed class SettingsPage : UserControl
{
    public static bool Capturing;
    /// <summary>Страница открыта в панели поверх игры: окна и ввод с клавиатуры здесь свернули бы игру.</summary>
    public static bool InGame;
    readonly Core _c = Core.I; readonly StackPanel _p = new() { Margin = new Thickness(24, 4, 24, 28), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left }; readonly TextBlock _size;
    Style Sub => (Style)FindResource("Sub");

    readonly bool _n; double RowW => _n ? 316 : 720;
    public void Detach() => _c.Changed -= Sizes;
    public SettingsPage(bool narrow)
    {
        _n = narrow; if (narrow) _p.Margin = new Thickness(20, 4, 14, 28);
        var s = _c.S; _size = new TextBlock { Style = Sub, Margin = new Thickness(0, 6, 0, 0) };
        if (!_n)
        {
            Head("Мгновенный повтор"); var lt = new TextBlock { Text = Core.Time(s.ReplaySeconds), Width = 48, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; var ls = new Slider { Minimum = Settings.MinReplay, Maximum = Settings.MaxReplay, Value = s.ReplaySeconds, Width = 260, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true };
            ls.ValueChanged += (_, e) => { s.ReplaySeconds = (int)Math.Round(e.NewValue); lt.Text = Core.Time(s.ReplaySeconds); _c.Apply(false); }; var lp = new StackPanel { Orientation = Orientation.Horizontal }; lp.Children.Add(ls); lp.Children.Add(lt); Row("Сколько сохранять", "От 1:30 до 6:00. Стрелки меняют на секунду", lp);
        }
        Head("Картинка");
        Row("Качество", "", Seg(new[] { "Экономное", "Высокое", "Максимум" }, s.Quality, i => { s.Quality = i; Re(); }));
        Row("Кадров в секунду", "120 удобно для замедления в мувиках, 60 весит меньше", Seg(new[] { "30", "60", "120" }, s.Fps == 30 ? 0 : s.Fps == 60 ? 1 : 2, i => { s.Fps = new[] { 30, 60, 120 }[i]; Re(); }));
        Row("Размер", "1920×1080 растягивает 4:3 так же, как твой монитор", Combo(new[] { "1920×1080", "2560×1440 (чётче на YouTube)", "Как в игре, без растягивания" }, s.OutWidth == 0 ? 2 : s.OutHeight >= 1440 ? 1 : 0, i => { (s.OutWidth, s.OutHeight) = i switch { 0 => (1920, 1080), 1 => (2560, 1440), _ => (0, 0) }; Re(); }));
        Row("Формат", "H.264 открывается везде, HEVC весит меньше", Seg(new[] { "H.264", "HEVC" }, s.Codec == "hevc" ? 1 : 0, i => { s.Codec = i == 1 ? "hevc" : "h264"; Re(); }));
        var scr = System.Windows.Forms.Screen.AllScreens; var mons = new List<string> { "" }; mons.AddRange(scr.Select(x => x.DeviceName));
        Row("Монитор", "", Combo(new[] { "Основной" }.Concat(scr.Select((x, i) => $"Монитор {i + 1}: {x.Bounds.Width}×{x.Bounds.Height}" + (x.Primary ? ", основной" : ""))).ToArray(), Math.Max(0, mons.IndexOf(s.Monitor)), i => { s.Monitor = mons[i]; Re(); }));
        _p.Children.Add(_size);

        Head("Бинды");
        var busy = new TextBlock { Style = Sub, Foreground = Look.B("Rec") };
        void Bind(string name, Func<string> get, Action<string> set) => Row(name, "", KeyBtn(get, set, busy));
        Bind("Открыть оверлей", () => s.KeyOverlay, v => s.KeyOverlay = v); Bind("Сохранить повтор", () => s.KeyReplay, v => s.KeyReplay = v);
        Bind("Начать и остановить запись", () => s.KeyRecord, v => s.KeyRecord = v); Bind("Включить и выключить микрофон", () => s.KeyMic, v => s.KeyMic = v);
        _p.Children.Add(busy); ShowBusy(busy);

        Head("Микрофон");
        var ids = new List<string> { "" }; var names = new List<string> { "Как в Windows" };
        try { using var en = new MMDeviceEnumerator(); foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) { ids.Add(d.ID); names.Add(d.FriendlyName); d.Dispose(); } } catch (Exception e) { Log.Error("mics", e); }
        Row("Устройство", "", Combo(names.ToArray(), Math.Max(0, ids.IndexOf(s.MicId)), i => { s.MicId = ids[i]; Re(); }, 330));
        var pct = new TextBlock { Text = $"{s.MicGain * 100:F0}%", Width = 48, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) }; var sl = new Slider { Minimum = 0, Maximum = 300, Value = s.MicGain * 100, Width = 220 };
        sl.ValueChanged += (_, e) => { s.MicGain = e.NewValue / 100; pct.Text = $"{e.NewValue:F0}%"; _c.PushMic(); _c.Apply(false); };
        var gp = new StackPanel { Orientation = Orientation.Horizontal }; gp.Children.Add(sl); gp.Children.Add(pct); Row("Громкость", "", gp);

        Head("Файлы");
        var fb = new Button { Content = s.Folder, HorizontalContentAlignment = HorizontalAlignment.Left, MaxWidth = 380 };
        fb.Click += (_, _) => { var d = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = s.Folder, Title = "Куда сохранять откаты" }; if (d.ShowDialog(Window.GetWindow(this)) == true) { s.Folder = d.FolderName; fb.Content = s.Folder; _c.Apply(false); } };
        fb.IsEnabled = !InGame; Row("Папка", InGame ? "Меняется вне игры: выбор папки свернул бы её" : "Внутри создаются папки по играм", fb);

        if (!_n) {
        Head("Какая программа в какую дорожку");
        _p.Children.Add(new TextBlock { Style = Sub, Text = "Имена программ через запятую, как в диспетчере задач. Игры из Steam попадают в «Игру» сами, всё остальное в «Остальное».", Margin = new Thickness(0, 0, 0, 8) });
        Apps("Игра", s.GameApps, v => s.GameApps = v); Apps("Музыка", s.MusicApps, v => s.MusicApps = v); Apps("Браузер", s.BrowserApps, v => s.BrowserApps = v); Apps("Discord", s.DiscordApps, v => s.DiscordApps = v);
        }

        Head("Приложение");
        Row("Запускать вместе с Windows", "Появится возле часов, повтор включится сам", Sw(Core.Autostart, v => Core.Autostart = v));
        Row("Звук уведомлений", "В записи он не попадает", Sw(s.Sounds, v => { s.Sounds = v; _c.Apply(false); }));
        Row("Заставка при запуске", "Во время игры не показывается", Sw(s.Splash, v => { s.Splash = v; _c.Apply(false); }));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _p, Focusable = false };
        Sizes(); _c.Changed += Sizes;
    }

    void Re() { _c.Apply(true); }
    void Sizes()
    {
        var s = _c.S; double mb = s.MaxRate / 8e6;
        _size.Text = $"Битрейт до {s.MaxRate / 1e6:F0} Мбит/с. Повтор {Core.Time(s.ReplaySeconds)} занимает до {mb * s.ReplaySeconds / 1000:F1} ГБ памяти и столько же на диске, в спокойных сценах намного меньше." + (_c.Recording ? " Изменения вступят в силу после остановки записи." : " После изменения повтор начинает копиться заново.");
    }

    void Head(string t) => _p.Children.Add(new TextBlock { Text = t, Style = (Style)FindResource("H"), Margin = new Thickness(0, _p.Children.Count == 0 ? 6 : 30, 0, 6) });
    void Row(string t, string sub, FrameworkElement c)
    {
        if (_n && c is not CheckBox)
        {
            var v = new StackPanel { Margin = new Thickness(0, 7, 0, 7), Width = RowW }; if (t != "") v.Children.Add(new TextBlock { Text = t, Margin = new Thickness(0, 0, 0, sub == "" ? 6 : 1) }); if (sub != "") v.Children.Add(new TextBlock { Text = sub, Style = Sub, Margin = new Thickness(0, 0, 0, 6) });
            c.HorizontalAlignment = HorizontalAlignment.Stretch; if (c is ComboBox or TextBox) c.Width = RowW; v.Children.Add(c); _p.Children.Add(v); return;
        }
        var d = new DockPanel { Margin = new Thickness(0, 7, 0, 7), Width = RowW, LastChildFill = true }; DockPanel.SetDock(c, Dock.Right); c.VerticalAlignment = VerticalAlignment.Center; d.Children.Add(c);
        var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) }; st.Children.Add(new TextBlock { Text = t }); if (sub != "") st.Children.Add(new TextBlock { Text = sub, Style = Sub }); d.Children.Add(st); _p.Children.Add(d);
    }
    FrameworkElement Seg(string[] o, int sel, Action<int> set)
    {
        Panel sp = _n ? new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 } : new StackPanel { Orientation = Orientation.Horizontal }; var g = Guid.NewGuid().ToString();
        for (int i = 0; i < o.Length; i++) { int k = i; var r = new RadioButton { Content = o[i], GroupName = g, Style = (Style)FindResource("Seg"), IsChecked = i == sel }; r.Click += (_, _) => set(k); sp.Children.Add(r); }
        return new Border { Background = _n ? Look.Solid(System.Windows.Media.Colors.White, 0.07) : Look.B("Card"), CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = sp };
    }
    FrameworkElement Combo(string[] o, int sel, Action<int> set, double w = 290) { var c = new ComboBox { ItemsSource = o, SelectedIndex = sel, Width = w }; c.SelectionChanged += (_, _) => { if (c.SelectedIndex >= 0) set(c.SelectedIndex); }; return c; }
    FrameworkElement Sw(bool v, Action<bool> set) { var c = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = v }; c.Click += (_, _) => set(c.IsChecked == true); return c; }
    void Apps(string t, string v, Action<string> set)
    {
        var b = new TextBox { Text = v, Width = 520, TextWrapping = TextWrapping.Wrap };
        b.LostKeyboardFocus += (_, _) => { if (b.Text == v) return; v = b.Text; set(v); Re(); };
        Row(t, "", b);
    }
    void ShowBusy(TextBlock t) => t.Text = _c.Keys.Busy.Count == 0 ? "" : "Уже занято другой программой: " + string.Join(", ", _c.Keys.Busy.Select(Hotkeys.Pretty)) + ". Выбери другое сочетание.";

    FrameworkElement KeyBtn(Func<string> get, Action<string> set, TextBlock busy)
    {
        var b = new Button { Content = Hotkeys.Pretty(get()), MinWidth = 170 }; if (_n) b.Background = Look.Solid(System.Windows.Media.Colors.White, 0.07); bool on = false;
        void End() { if (!on) return; on = false; Capturing = false; GameInput.CaptureKey = null; _c.Keys.Suspended = false; b.Content = Hotkeys.Pretty(get()); b.BorderBrush = System.Windows.Media.Brushes.Transparent; }
        b.Click += (_, _) => { if (on) return; on = true; Capturing = true; _c.Keys.Suspended = true; b.Content = "Нажми клавиши…"; b.BorderBrush = Look.B("Accent"); if (InGame) GameInput.CaptureKey = Take; else b.Focus(); };
        b.LostKeyboardFocus += (_, _) => End(); b.Unloaded += (_, _) => End();
        b.PreviewKeyDown += (_, e) =>
        {
            if (!on) return; e.Handled = true;
            var k = e.Key == Key.System ? e.SystemKey : e.Key; if (k == Key.ImeProcessed) k = e.ImeProcessedKey;
            Take(k, Keyboard.Modifiers);
        };
        void Take(Key k, ModifierKeys m)
        {
            if (!on) return;
            if (k is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
            if (k == Key.Escape) { End(); return; }
            var t = (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + k;
            set(t); _c.BindKeys(); _c.Apply(false); ShowBusy(busy); End();
        }
        return b;
    }
}
