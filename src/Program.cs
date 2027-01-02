namespace Otkat;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest") return SelfTest.Run(args);
        if (args.Length > 0 && args[0] == "--exporttest") return SelfTest2.Export(args);
        int dir = Array.IndexOf(args, "--data"); if (dir >= 0) Settings.Dir = args[dir + 1]; // отдельные настройки для проверок
        Overlay.Capturable = args.Contains("--capturable");
        var tag = dir >= 0 ? "Otkat.Test" : "Otkat";
        if (args.Contains("--restarted")) Thread.Sleep(2500);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, tag + ".Show");
        using var one = new Mutex(true, tag + ".One", out bool first);
        if (!first) { show.Set(); return 0; }
        int ex = Array.IndexOf(args, "--exit-after"); if (ex >= 0) { int ms = int.Parse(args[ex + 1]) * 1000; new Thread(() => { Thread.Sleep(ms); System.Windows.Application.Current.Dispatcher.Invoke(() => ((App)System.Windows.Application.Current).Quit()); }) { IsBackground = true }.Start(); }
        new App(show, args.Contains("--tray")) { Shots = Array.IndexOf(args, "--shots") is var i and >= 0 ? args[(i + 1)..(i + 3)] : null }.Run();
        return 0;
    }
}
