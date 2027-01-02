using System.IO;
using System.Media;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Otkat;

public partial class App : Application
{
    public string[] Shots; public bool Quitting; Core _c; MainWindow _w; Overlay _o; ToastWindow _t; Forms.NotifyIcon _tray; readonly EventWaitHandle _show; SoundPlayer _ok, _bad;
    readonly bool _hidden;
    public App(EventWaitHandle show, bool hidden) { _show = show; _hidden = hidden; InitializeComponent(); }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, x) => { Log.Error("ui", x.Exception); x.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log.Error("fatal", x.ExceptionObject as Exception ?? new Exception("?"));
        SessionEnding += (_, _) => _c?.Shutdown();
        _c = new Core(Settings.Load());
        _t = new ToastWindow(); _o = new Overlay(); _w = new MainWindow();
        _ok = Beep(880, 1320); _bad = Beep(440, 330);
        _c.Toast += (t, s, bad) => { _t.Say(t, s, bad); if (_c.S.Sounds) (bad ? _bad : _ok).Play(); };
        _c.ToggleOverlay = _o.Toggle;
        _o.OpenClip = p => { Open(false); Win.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_w).Handle); _w.Open(p); };
        var m = new Forms.ContextMenuStrip();
        m.Items.Add("Открыть", null, (_, _) => Open()); m.Items.Add("Сохранить повтор", null, (_, _) => _c.SaveReplay()); m.Items.Add("Начать или остановить запись", null, (_, _) => _c.ToggleRecord());
        m.Items.Add("-"); m.Items.Add("Выйти", null, (_, _) => Quit());
        _tray = new Forms.NotifyIcon { Icon = new System.Drawing.Icon(GetResourceStream(new Uri("pack://application:,,,/icon.ico"))!.Stream, Forms.SystemInformation.SmallIconSize), Text = "GOAT Clips", Visible = true, ContextMenuStrip = m };
        _tray.MouseClick += (_, x) => { if (x.Button == Forms.MouseButtons.Left) Open(); };
        new Thread(() => { while (_show.WaitOne()) Dispatcher.BeginInvoke(() => Open()); }) { IsBackground = true }.Start();
        if (!_hidden) Open(Shots == null);
        Log.Info("приложение запущено");
        if (Shots != null) SelfTest2.Shots(this, _w, _o, Shots[0], Shots[1]);
    }

    /// <summary>Заставка только при открытии с ярлыка или от часов. Когда запущена игра, её нет: видеокарта нужна игре.</summary>
    void Open(bool splash = true)
    {
        bool intro = splash && _c.S.Splash && !_w.IsVisible && !(_c.Engine?.GamePid(0, Win.Processes()) > 0); if (intro) _w.ShowSplash();
        _w.Show(); if (_w.WindowState == WindowState.Minimized) _w.WindowState = WindowState.Normal; _w.Activate();
    }
    public void Quit() { Quitting = true; _tray.Visible = false; _w.Quit = true; _c.Shutdown(); Shutdown(); }

    static SoundPlayer Beep(double a, double b)
    {
        const int r = 44100; int n = r * 16 / 100; var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(r); w.Write(r * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
        for (int i = 0; i < n; i++) { double t = (double)i / r, f = i < n / 2 ? a : b, env = Math.Min(1, Math.Min(i % (n / 2), n / 2 - i % (n / 2)) / 400.0); w.Write((short)(Math.Sin(2 * Math.PI * f * t) * 2600 * env)); }
        ms.Position = 0; var p = new SoundPlayer(ms); p.Load(); return p;
    }
}
