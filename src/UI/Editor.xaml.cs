using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Otkat;

public partial class Editor : UserControl, IDisposable
{
    readonly ClipInfo _clip; readonly ClipPlayer _pl; readonly Timeline _tl = new(); readonly WriteableBitmap _bmp; readonly Action _back; readonly DispatcherTimer _tm; readonly CancellationTokenSource _stop = new();
    readonly byte[] _copy; int _pending; float[][] _peaks; bool _busy; string _done; readonly Strip[] _st;

    /// <summary>Колонка одного звука: название, ползунок с живым уровнем и кнопка «вкл / выкл».</summary>
    sealed class Strip { public Border Box; public Slider Vol; public TextBlock Name, Pct, Ico, State; public Border Level; public Button Btn; public bool On = true, Silent; public float Gain => On ? (float)Vol.Value / 100 : 0; }

    public Editor(string path, Action back)
    {
        InitializeComponent();
        _back = back; _clip = ClipInfo.Read(path);
        if (_clip.VideoStream < 0) throw new InvalidOperationException("в файле нет видео");
        int n = _clip.Tracks.Count; var f = new FileInfo(path);
        Title.Text = f.Directory!.Name + ", " + f.LastWriteTime.ToString("d MMMM, HH:mm"); Title.ToolTip = f.Name;
        Meta.Text = $"{Core.Time(_clip.Duration)} · {_clip.Width}×{_clip.Height} · {_clip.Fps:F0} к/с · {f.Length / 1e6:F0} МБ";
        OnlyGame.Visibility = _clip.Tracks.Any(t => t.Kind == Track.Game) ? Visibility.Visible : Visibility.Collapsed;
        if (!_clip.Separated) { MixTitle.Text = n == 0 ? "В этом видео нет звука" : "Звук уже сведён в одну дорожку"; AllBtn.Visibility = Visibility.Collapsed; }
        _st = new Strip[n]; for (int i = 0; i < n; i++) Strips.Children.Add(Make(i)); if (n < 3) Strips.Columns = 6;
        _tl.Duration = _tl.To = Math.Max(0.1, _clip.Duration); _tl.Snap = _clip.SnapStart;
        _tl.Seek += t => { _pl.Seek(t); ShowTime(t); }; _tl.TrimChanged += () => { _pl.End = _tl.To; Edited(); };
        Line.Content = _tl;
        _pl = new ClipPlayer(_clip, 1280, 720); _bmp = new WriteableBitmap(_pl.W, _pl.H, 96, 96, PixelFormats.Bgr32, null); _copy = new byte[_pl.W * _pl.H * 4]; View.Source = _bmp;
        _pl.Frame += px =>
        {
            if (Interlocked.Exchange(ref _pending, 1) == 1 && _pl.Playing) return;
            lock (_copy) Buffer.BlockCopy(px, 0, _copy, 0, px.Length);
            Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { Interlocked.Exchange(ref _pending, 0); lock (_copy) _bmp.WritePixels(new Int32Rect(0, 0, _pl.W, _pl.H), _copy, _pl.W * 4, 0); });
        };
        _pl.Stopped += () => Dispatcher.BeginInvoke(Icon);
        _tm = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _tm.Tick += (_, _) =>
        {
            for (int i = 0; i < n; i++) { double h = _pl.Playing ? Look.Db(_pl.Levels[i]) * FaderH : 0; _st[i].Level.Height = Math.Max(h, _st[i].Level.Height * 0.82); }
            if (_pl.Playing) { _tl.Position = _pl.Position; _tl.Over(); ShowTime(_pl.Position); }
        };
        _tm.Start(); Icon(); ShowTime(0);
        new Thread(LoadPeaks) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        Loaded += (_, _) => PlayBtn.Focus();
    }

    const double FaderH = 104;
    FrameworkElement Make(int i)
    {
        var t = _clip.Tracks[i]; var col = Look.Solid(Look.TrackColor[(int)(t.Kind ?? Track.Game)]); var s = _st[i] = new Strip();
        s.Name = Look.Text(t.Name, 13.5, true); s.Name.HorizontalAlignment = HorizontalAlignment.Center;
        s.Pct = Look.Text("100%", 12.5, false, true); s.Pct.HorizontalAlignment = HorizontalAlignment.Center; s.Pct.Margin = new Thickness(0, 1, 0, 8);
        s.Vol = new Slider { Style = Look.S("Fader"), Minimum = 0, Maximum = 200, Value = 100, Height = FaderH, Foreground = col, SmallChange = 5, LargeChange = 10 };
        System.Windows.Automation.AutomationProperties.SetName(s.Vol, "Громкость: " + t.Name);
        s.Level = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = col, VerticalAlignment = VerticalAlignment.Bottom, Height = 0 };
        var track = new Grid { Width = 4, Margin = new Thickness(6, 0, 0, 0) }; track.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Look.B("Line") }); track.Children.Add(s.Level);
        var mid = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Height = FaderH }; mid.Children.Add(s.Vol); mid.Children.Add(track);
        s.Ico = Look.Glyph("\uE767", 14); s.State = Look.Text("Вкл", 13); s.State.Margin = new Thickness(7, 0, 0, 0);
        var bc = new StackPanel { Orientation = Orientation.Horizontal }; bc.Children.Add(s.Ico); bc.Children.Add(s.State);
        s.Btn = new Button { Content = bc, Padding = new Thickness(0, 7, 0, 7), Margin = new Thickness(0, 12, 0, 0), ToolTip = "Включить или выключить. Двойной щелчок по названию оставит только этот звук" };
        s.Btn.Click += (_, _) => { s.On = !s.On; if (s.On && s.Vol.Value < 1) s.Vol.Value = 100; Push(); };
        s.Vol.ValueChanged += (_, e) => { s.On = e.NewValue > 0; Push(); };
        s.Name.Cursor = Cursors.Hand; s.Name.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Solo(i); };
        var sp = new StackPanel(); sp.Children.Add(s.Name); sp.Children.Add(s.Pct); sp.Children.Add(mid); sp.Children.Add(s.Btn);
        s.Box = new Border { Background = Look.B("Panel"), BorderBrush = Look.B("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 12, 10, 10), Margin = new Thickness(5, 0, 5, 0), Child = sp };
        Paint(s); return s.Box;
    }

    void Paint(Strip s)
    {
        s.Pct.Text = s.Silent ? "здесь тихо" : s.On ? $"{s.Vol.Value:F0}%" : "не попадёт в видео";
        s.Ico.Text = s.On ? "\uE767" : "\uE74F"; s.State.Text = s.On ? "Вкл" : "Выкл";
        s.Btn.Background = s.On ? Look.B("CardHover") : Brushes.Transparent; s.Btn.BorderBrush = Look.B("Line"); s.Ico.Foreground = s.State.Foreground = Look.B(s.On ? "Text" : "Mute");
        s.Vol.Opacity = s.On ? 1 : 0.3; s.Name.Opacity = s.On ? 1 : 0.5; s.Box.Background = s.On ? Look.B("Panel") : Brushes.Transparent;
    }
    void Edited() { _done = null; DoneBar.Visibility = Visibility.Collapsed; SaveBar.Visibility = Visibility.Visible; }
    void Push() { if (_pl == null) return; for (int i = 0; i < _st.Length; i++) { _pl.Gains[i] = _st[i].Gain; Paint(_st[i]); } Edited(); Wave(); }
    void Wave()
    {
        if (_peaks == null || _peaks.Length == 0) return; var w = new float[_peaks[0].Length];
        for (int k = 0; k < _peaks.Length; k++) { float g = _st[k].Gain; if (g > 0) for (int i = 0; i < w.Length; i++) w[i] = Math.Max(w[i], _peaks[k][i] * g); }
        _tl.Wave = w; _tl.Base();
    }
    public void Solo(int k) { if (k < 0) return; for (int i = 0; i < _st.Length; i++) _st[i].On = i == k; if (_st[k].Vol.Value < 1) _st[k].Vol.Value = 100; Push(); }
    void OnOnlyGame(object s, RoutedEventArgs e) => Solo(_clip.Tracks.FindIndex(t => t.Kind == Track.Game));
    void OnAll(object s, RoutedEventArgs e) { foreach (var x in _st) { x.Vol.Value = 100; x.On = true; } Push(); }

    void ShowTime(double t) => TimeText.Text = _tl.From > 0.01 || _tl.To < _clip.Duration - 0.01 ? $"{Core.Time(t - _tl.From)} / {Core.Time(_tl.To - _tl.From)}" : $"{Core.Time(t)} / {Core.Time(_clip.Duration)}";
    void Icon() => PlayBtn.Content = _pl.Playing ? "\uE769" : "\uE768";
    void OnPlay(object s, RoutedEventArgs e) => Toggle();
    void Toggle()
    {
        if (_pl.Playing) _pl.Pause();
        else { if (_tl.Position >= _tl.To - 0.06 || _tl.Position < _tl.From - 0.01) { _tl.Position = _tl.From; _pl.Seek(_tl.From); } _pl.Play(); }
        Icon();
    }
    public void Pause() { if (_pl.Playing) Toggle(); }

    public bool HandleKey(Key k)
    {
        switch (k)
        {
            case Key.Space: Toggle(); return true;
            case Key.Left or Key.Right when Keyboard.FocusedElement is not Slider:
                _tl.Position = Math.Clamp(_tl.Position + (k == Key.Left ? -1 : 1), _tl.From, _tl.To); _pl.Seek(_tl.Position); _tl.Over(); ShowTime(_tl.Position); return true;
        }
        return false;
    }

    void LoadPeaks()
    {
        int n = _clip.Tracks.Count; if (n == 0) return;
        try
        {
            using var r = new AudioReader(_clip.Path, _clip.Tracks.Select(t => t.Stream)); r.Seek(0);
            int block = Math.Max(480, (int)(_clip.Duration * 48000 / 1600)), total = (int)(_clip.Duration * 48000 / block) + 1;
            var pk = Enumerable.Range(0, n).Select(_ => new float[total]).ToArray(); var buf = Enumerable.Range(0, n).Select(_ => new float[block * 2]).ToArray(); var last = Clock.Now;
            for (int b = 0; b < total && !_stop.IsCancellationRequested; b++)
            {
                if (!r.Read(buf, block)) break;
                for (int k = 0; k < n; k++) { float m = 0; foreach (var v in buf[k]) m = Math.Max(m, Math.Abs(v)); pk[k][b] = m; }
                if (Clock.Now - last > 3_000_000) { last = Clock.Now; Dispatcher.BeginInvoke(() => { _peaks = pk; Wave(); }); }
            }
            if (_stop.IsCancellationRequested) return;
            Dispatcher.BeginInvoke(() => { _peaks = pk; Wave(); for (int k = 0; k < n; k++) { _st[k].Silent = pk[k].Max() < 0.0008f; Paint(_st[k]); } });
        }
        catch (Exception e) { Log.Error("peaks", e); }
    }

    async void OnExport(object s, RoutedEventArgs e) => await Export();
    public async Task<string> Export()
    {
        if (_busy) return null; _busy = true; Pause();
        var dir = Path.GetDirectoryName(_clip.Path)!; var b = Path.GetFileNameWithoutExtension(_clip.Path); if (!b.Contains("монтаж")) b += " монтаж"; var dst = Path.Combine(dir, b + ".mp4");
        for (int i = 2; File.Exists(dst); i++) dst = Path.Combine(dir, $"{b} {i}.mp4");
        var tr = _clip.Tracks.Select((t, i) => (t.Stream, t.Name, _st[i].Gain)).ToArray(); bool sep = Sep.IsChecked == true; double from = _tl.From, to = _tl.To;
        lock (Core.I.Writing) Core.I.Writing.Add(dst);
        ExportBtn.IsEnabled = false; string ok = null;
        try
        {
            await Task.Run(() => Exporter.Run(_clip, dst, from, to, tr, sep, p => Dispatcher.BeginInvoke(() => ExportBtn.Content = $"Сохраняю {p * 100:F0}%"), _stop.Token));
            _done = ok = dst; DoneName.Text = Path.GetFileName(dst); SaveBar.Visibility = Visibility.Collapsed; DoneBar.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) { }
        catch (Exception x) { Log.Error("export", x); Note.Text = "Не сохранилось: " + x.Message; Note.Foreground = Look.B("Rec"); }
        finally { lock (Core.I.Writing) Core.I.Writing.Remove(dst); ExportBtn.Content = "Сохранить видео"; ExportBtn.IsEnabled = true; _busy = false; }
        if (ok != null) Core.I.NotifySaved(ok);
        return ok;
    }

    public static bool Dragging;
    void OnDrag(object s, MouseButtonEventArgs e) { if (_done == null) return; Dragging = true; try { DragDrop.DoDragDrop(Chip, new DataObject(DataFormats.FileDrop, new[] { _done }), DragDropEffects.Copy); } finally { Dragging = false; } }
    void OnReveal(object s, RoutedEventArgs e) { if (_done != null) ClipStore.Reveal(_done); }
    void OnMore(object s, RoutedEventArgs e) => Edited();
    void OnBack(object s, RoutedEventArgs e) => Back();
    public void Back() => _back();
    public void Dispose() { _stop.Cancel(); _tm.Stop(); _pl.Dispose(); }
}
