using System.Diagnostics;
using System.IO;

namespace Otkat;

/// <summary>"GOAT Clips.exe" --selftest папка секунды [h264|hevc] [fps]: снимает откат и запись без окна, пишет отчёт в папку.</summary>
static class SelfTest
{
    public static int Run(string[] a)
    {
        var dir = a[1]; int sec = int.Parse(a[2]);
        Settings.Dir = dir; Directory.CreateDirectory(dir);
        var s = new Settings { Codec = a.Length > 3 ? a[3] : "h264", Fps = a.Length > 4 ? int.Parse(a[4]) : 120, ReplaySeconds = a.Length > 5 ? int.Parse(a[5]) : 90 };
        var e = new CaptureEngine(s);
        e.Start();
        var up = Stopwatch.StartNew();
        for (int i = 0; i < 100 && !e.Hub.Ready; i++) Thread.Sleep(100);
        var rec = new Recorder(Path.Combine(dir, "record.mp4"));
        rec.Start(e.Hub);
        Log.Info($"готов за {up.ElapsedMilliseconds} мс");
        var cpu0 = Process.GetCurrentProcess().TotalProcessorTime; var sw = Stopwatch.StartNew();
        for (int i = 0; i < sec; i++)
        {
            Thread.Sleep(1000);
            if (i % 3 == 0) Log.Info("уровни " + string.Join(" ", Enumerable.Range(1, 6).Select(t => $"{Tracks.Names[t]}={e.Level((Track)t):F3}")) + " | " + string.Join(",", e.ActiveApps));
        }
        double cpu = (Process.GetCurrentProcess().TotalProcessorTime - cpu0).TotalSeconds / sw.Elapsed.TotalSeconds * 100;
        rec.Stop(e.Hub);
        double len = e.SaveReplay(Path.Combine(dir, "replay.mp4"), a.Length > 5 ? s.ReplaySeconds : sec);
        Log.Info($"память процесса {Process.GetCurrentProcess().PrivateMemorySize64 / 1e6:F0} МБ, в буфере {e.Hub.BufferedSeconds:F1} c");
        Log.Info($"ИТОГ откат {len:F2} c, кадров {e.Encoded}, повторов-дублей {e.Duplicated}, сбоев {e.Restarts}, скачков звука {e.Jumps}, CPU {cpu:F0}% одного ядра, буфер {e.Hub.Bytes / 1e6:F0} МБ, запись: {rec.Error?.Message ?? "ок"}");
        e.Stop();
        return 0;
    }
}
