using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Otkat;

/// <summary>Состояние приложения. Окна только показывают его и вызывают действия отсюда.</summary>
public sealed class Core
{
    public static Core I { get; private set; }
    public Settings S { get; }
    public Hotkeys Keys { get; }
    public CaptureEngine Engine { get; private set; }
    Recorder _rec; readonly Dispatcher _d; readonly DispatcherTimer _restart; readonly SemaphoreSlim _save = new(1, 1);
    readonly object _el = new();
    public event Action Changed;
    public event Action<string> ClipSaved;
    public event Action<string, string, bool> Toast;
    public Action ToggleOverlay = () => { };
    public readonly HashSet<string> Writing = new(StringComparer.OrdinalIgnoreCase);

    public bool Recording => _rec != null;
    public TimeSpan RecordTime => _rec == null ? TimeSpan.Zero : DateTime.Now - _rec.Started;
    public bool ReplayOn => S.ReplayEnabled;

    public Core(Settings s)
    {
        I = this; S = s; _d = Dispatcher.CurrentDispatcher;
        Keys = new Hotkeys();
        _restart = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _restart.Tick += (_, _) => { _restart.Stop(); if (_rec == null) { StopEngine(); Update(); } };
        BindKeys();
        Update();
        new Thread(Watch) { IsBackground = true, Name = "watchdog" }.Start();
    }

    public void BindKeys() => Keys.Set((S.KeyOverlay, () => ToggleOverlay()), (S.KeyReplay, SaveReplay), (S.KeyRecord, ToggleRecord), (S.KeyMic, ToggleMic));

    void Update()
    {
        lock (_el)
        {
            bool need = S.ReplayEnabled || _rec != null;
            if (need && Engine == null) { Engine = new CaptureEngine(S.Clone()); Engine.Discontinuity += () => _d.BeginInvoke(SplitRecord); Engine.Start(); }
            else if (!need && Engine != null) StopEngine();
        }
        Changed?.Invoke();
    }
    void StopEngine() { lock (_el) { var e = Engine; Engine = null; e?.Stop(); } }

    /// <summary>Настройка изменилась. restart — нужно пересоздать захват (качество, частота, размер).</summary>
    public void Apply(bool restart)
    {
        S.Save();
        Engine?.SetLength(S.ReplaySeconds);
        if (restart) { _restart.Stop(); _restart.Start(); }
        Changed?.Invoke();
    }

    public void ToggleReplay()
    {
        S.ReplayEnabled = !S.ReplayEnabled; S.Save(); Update();
        Say(S.ReplayEnabled ? "Мгновенный повтор включён" : "Мгновенный повтор выключен", S.ReplayEnabled ? "Сохранить: " + Hotkeys.Pretty(S.KeyReplay) : "", false);
    }

    public void ToggleMic()
    {
        S.MicEnabled = !S.MicEnabled; S.Save();
        PushMic();
        Say(S.MicEnabled ? "Микрофон записывается" : "Микрофон не записывается", "", false);
        Changed?.Invoke();
    }
    public void PushMic() => Engine?.SetMic(S.MicEnabled, S.MicGain);

    public static string Time(double sec) { var t = TimeSpan.FromSeconds(Math.Max(0, Math.Round(sec))); return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}"; }

    string GameName()
    {
        Win.GetWindowThreadProcessId(Win.GetForegroundWindow(), out var fg);
        var ps = Win.Processes();
        uint pid = Engine?.GamePid(fg, ps) ?? 0;
        string n = pid != 0 && ps.TryGetValue(pid, out var p) ? p.Name : null;
        if (n == null) return "Рабочий стол";
        if (n.StartsWith("GTA5", StringComparison.OrdinalIgnoreCase) || n.StartsWith("ragemp", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Majestic", StringComparison.OrdinalIgnoreCase)) return "GTA V";
        return string.Concat(n.Split(Path.GetInvalidFileNameChars()));
    }

    string NewPath(string suffix)
    {
        var g = GameName(); var dir = Path.Combine(S.Folder, g); Directory.CreateDirectory(dir);
        var b = Path.Combine(dir, $"{g} {DateTime.Now:yyyy.MM.dd - HH.mm.ss}{suffix}"); var f = b + ".mp4";
        for (int i = 2; File.Exists(f); i++) f = $"{b} ({i}).mp4";
        return f;
    }

    public void SaveReplay()
    {
        var e = Engine;
        if (!S.ReplayEnabled || e == null) { Say("Мгновенный повтор выключен", "Включи его в оверлее: " + Hotkeys.Pretty(S.KeyOverlay), true); return; }
        int sec = S.ReplaySeconds;
        Task.Run(async () =>
        {
            await _save.WaitAsync();
            string path = null;
            try
            {
                path = NewPath(" повтор");
                lock (Writing) Writing.Add(path);
                double len = e.SaveReplay(path, sec);
                lock (Writing) Writing.Remove(path);
                Log.Info($"повтор сохранён: {path} ({len:F1} c)");
                Say("Повтор сохранён", $"{Time(len)} · {Path.GetFileName(Path.GetDirectoryName(path))}", false);
                _ = _d.BeginInvoke(() => ClipSaved?.Invoke(path));
            }
            catch (Exception x) { Log.Error("save", x); Say("Повтор не сохранился", x.Message, true); }
            finally { if (path != null) lock (Writing) Writing.Remove(path); _save.Release(); }
        });
    }

    bool _busy;
    public void ToggleRecord()
    {
        if (_busy) return;
        if (_rec != null) { StopRecord(true); return; }
        _busy = true;
        _rec = new Recorder(NewPath(" запись"));
        var r = _rec;
        r.Failed += x => _d.BeginInvoke(() => { if (_rec == r) { _rec = null; Engine?.Hub.Detach(); Update(); } lock (Writing) Writing.Remove(r.Path); Say("Запись остановлена", x.Message, true); ClipSaved?.Invoke(r.Path); });
        Update();
        var e = Engine;
        Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 80 && !e.Hub.Ready; i++) Thread.Sleep(100);
                lock (Writing) Writing.Add(r.Path);
                r.Start(e.Hub);
                Say("Запись идёт", "Остановить: " + Hotkeys.Pretty(S.KeyRecord), false);
            }
            catch (Exception x)
            {
                Log.Error("record start", x);
                lock (Writing) Writing.Remove(r.Path);
                _d.BeginInvoke(() => { _rec = null; Update(); }); Say("Запись не началась", x.Message, true);
            }
            finally { _busy = false; }
        });
    }

    void StopRecord(bool update)
    {
        var r = _rec; if (r == null) return;
        var len = RecordTime.TotalSeconds; var e = Engine;
        _busy = true;
        e?.Hub.Detach();
        var done = Task.Run(() =>
        {
            r.Stop(e?.Hub);
            lock (Writing) Writing.Remove(r.Path);
            _busy = false;
            if (r.Error == null) { Log.Info("запись сохранена: " + r.Path); Say("Запись сохранена", $"{Time(len)} · {Path.GetFileName(Path.GetDirectoryName(r.Path))}", false); }
            _d.BeginInvoke(() => ClipSaved?.Invoke(r.Path));
        });
        _rec = null;
        if (update) { done.ContinueWith(_ => _d.BeginInvoke(Update)); Changed?.Invoke(); } else done.Wait(20000);
    }

    /// <summary>Ноутбук спал: продолжаем в новом файле, чтобы звук и картинка не разошлись.</summary>
    void SplitRecord() { if (_rec == null) return; StopRecord(false); ToggleRecord(); }

    void Say(string title, string sub, bool bad) => _d.BeginInvoke(() => Toast?.Invoke(title, sub, bad));

    /// <summary>Если захват завис намертво, приложение само перезапускается.</summary>
    void Watch()
    {
        long last = 0; int stuck = 0; CaptureEngine prev = null;
        while (true)
        {
            Thread.Sleep(1000);
            var e = Engine;
            if (e == null || e != prev) { prev = e; stuck = 0; continue; }
            if (e.Heartbeat != last || e.LastError != null) { last = e.Heartbeat; stuck = 0; continue; }
            if (++stuck < 20) continue;
            Log.Info("захват завис, перезапускаю приложение");
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--tray --restarted") { UseShellExecute = false }); } catch (Exception x) { Log.Error("restart", x); }
            Environment.Exit(1);
        }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("GOAT Clips") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("GOAT Clips", $"\"{Environment.ProcessPath}\" --tray"); else k.DeleteValue("GOAT Clips", false);
        }
    }

    public void NotifySaved(string path) => ClipSaved?.Invoke(path);
    public void Shutdown() { if (_rec != null) StopRecord(false); Keys.Dispose(); StopEngine(); }
}
