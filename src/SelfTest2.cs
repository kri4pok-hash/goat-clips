using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Otkat;

/// <summary>--exporttest клип папка: экспорт и перемотка без окна. --shots папка клип: снимки экранов приложения.</summary>
static class SelfTest2
{
    public static int Export(string[] a)
    {
        Settings.Dir = a[2]; Directory.CreateDirectory(a[2]);
        var c = ClipInfo.Read(a[1]);
        Log.Info($"клип {c.Duration:F2} c, опорных {c.Keys.Length}, шаг {(c.Keys.Length > 1 ? c.Keys[1] - c.Keys[0] : 0):F3}, дорожки: {string.Join(", ", c.Tracks.Select(t => t.Name))}");
        double from = c.SnapStart(2.3), to = Math.Min(c.Duration, 8);
        foreach (var sep in new[] { false, true })
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Exporter.Run(c, Path.Combine(a[2], sep ? "sep.mp4" : "game.mp4"), from, to, c.Tracks.Select(t => (t.Stream, t.Name, sep ? 1f : t.Kind is null or Track.Game ? 1f : 0f)).ToArray(), sep, null, default);
            Log.Info($"экспорт sep={sep} от {from:F3} до {to:F3} за {sw.ElapsedMilliseconds} мс");
        }
        using var p = new ClipPlayer(c, 1280, 720); int frames = 0; p.Frame += _ => frames++;
        for (int i = 0; i < p.Gains.Length; i++) p.Gains[i] = 0.3f;
        p.Seek(1); Thread.Sleep(700); int f0 = frames; p.Play(); double p0 = p.Position; var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime; Thread.Sleep(4000);
        Log.Info($"плеер: за 4 c кадров {frames - f0}, позиция {p0:F2} → {p.Position:F2}, CPU {(System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalSeconds / 4 * 100:F0}%");
        for (int i = 1; i <= 3; i++) { p.Pause(); Thread.Sleep(300); int f1 = frames; var ss = System.Diagnostics.Stopwatch.StartNew(); p.Seek(c.Duration * i / 4 + 0.4); while (frames == f1 && ss.ElapsedMilliseconds < 3000) Thread.Sleep(2); Log.Info($"перемотка: {ss.ElapsedMilliseconds} мс"); }
        p.Seek(c.Duration - 1); Thread.Sleep(300); p.Play(); Thread.Sleep(1700); Log.Info($"плеер: конец, играет={p.Playing}, позиция {p.Position:F2}");
        return 0;
    }

    public static void Shots(App app, MainWindow w, Overlay o, string dir, string clip)
    {
        Directory.CreateDirectory(dir);
        void Shot(FrameworkElement e, string n)
        {
            e.UpdateLayout(); var b = new RenderTargetBitmap((int)e.ActualWidth, (int)e.ActualHeight, 96, 96, PixelFormats.Pbgra32); b.Render(e);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(dir, n + ".png")); enc.Save(f);
        }
        async void Go()
        {
            try
            {
                FrameworkElement W() => (FrameworkElement)w.Content; FrameworkElement O() => (FrameworkElement)o.Content;
                await Task.Delay(3000); Shot(W(), "1-clips");
                w.Open(clip); await Task.Delay(1500); var ed = w.CurrentEditor; Shot(W(), "2-editor"); ed.HandleKey(System.Windows.Input.Key.Space); await Task.Delay(1500); ed.Solo(0); await Task.Delay(400); Shot(W(), "3-editor-game");
                var outp = await ed.Export(); await Task.Delay(300); Shot(W(), "4-done"); Log.Info("экспорт: " + outp);
                w.ShowSettings(); await Task.Delay(400); Shot(W(), "5-settings"); w.ShowClips(); w.Hide(); await Task.Delay(300);
                o.Toggle(); await Task.Delay(900); Log.Info($"оверлей {o.ActualWidth}x{o.ActualHeight} слева {o.Left}, открыт={o.IsOpen}"); Shot(O(), "6-overlay");
                o.Go("clips"); await Task.Delay(600); Shot(O(), "7-overlay-clips"); o.Go("replay"); await Task.Delay(300); Shot(O(), "8-overlay-replay"); o.Go("set"); await Task.Delay(400); Shot(O(), "9-overlay-settings");
                o.OpenClip(clip); await Task.Delay(1500); Log.Info($"из панели в редактор: {w.IsVisible && w.CurrentEditor != null}"); Shot(W(), "a-from-overlay"); o.Activate(); await Task.Delay(300); if (o.IsOpen) o.Toggle(); await Task.Delay(500); Log.Info($"оверлей закрыт: {!o.IsVisible}");
            }
            catch (Exception e) { Log.Error("shots", e); }
            app.Quit();
        }
        Go();
    }
}
