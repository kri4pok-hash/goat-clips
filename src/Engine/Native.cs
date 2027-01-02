using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.AutoGen;

namespace Otkat;

public static class Clock
{
    static readonly double K = 1e7 / Stopwatch.Frequency;
    /// <summary>QPC в единицах 100 нс: та же шкала, что у меток времени WASAPI.</summary>
    public static long Now => Stopwatch.Frequency == 10_000_000 ? Stopwatch.GetTimestamp() : (long)(Stopwatch.GetTimestamp() * K);
}

public static unsafe class FF
{
    static bool _init;
    public static void Init()
    {
        if (_init) return;
        _init = true;
        ffmpeg.RootPath = System.IO.Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
    }
    public static int Check(int r, string what)
    {
        if (r >= 0) return r;
        throw new InvalidOperationException($"{what}: {Err(r)} ({r})");
    }
    public static string Err(int r)
    {
        var b = stackalloc byte[256];
        ffmpeg.av_strerror(r, b, 256);
        return Marshal.PtrToStringUTF8((IntPtr)b);
    }
}

/// <summary>Точный таймер: обычный Sleep промахивается на миллисекунды, для 120 к/с этого много.</summary>
public sealed class PreciseTimer : IDisposable
{
    [DllImport("kernel32")] static extern IntPtr CreateWaitableTimerExW(IntPtr a, IntPtr n, uint f, uint acc);
    [DllImport("kernel32")] static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr r, IntPtr a, bool resume);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    readonly IntPtr _h = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003);
    public void Wait(long ticks100ns)
    {
        if (ticks100ns <= 0) return;
        long due = -ticks100ns;
        if (_h != IntPtr.Zero && SetWaitableTimer(_h, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(_h, 1000);
        else Thread.Sleep((int)Math.Max(1, ticks100ns / 10000));
    }
    public void Dispose() { if (_h != IntPtr.Zero) CloseHandle(_h); }
}

public static class Win
{
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32")] public static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32")] public static extern int SetWindowLongW(IntPtr h, int i, int v);
    [DllImport("user32")] public static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32")] public static extern uint GetCurrentThreadId();
    [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    [DllImport("gdi32")] public static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int cls);

    [DllImport("kernel32")] static extern IntPtr OpenProcess(uint acc, bool inh, uint pid);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint f, StringBuilder s, ref uint n);
    [DllImport("kernel32")] static extern bool GetProcessTimes(IntPtr h, out long c, out long e, out long k, out long u);
    [DllImport("advapi32")] static extern bool OpenProcessToken(IntPtr h, uint acc, out IntPtr t);
    [DllImport("advapi32")] static extern bool GetTokenInformation(IntPtr t, int cls, out int v, int len, out int ret);
    [DllImport("kernel32")] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint pid);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PROCESSENTRY32 e);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PROCESSENTRY32 e);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, pid; public IntPtr heap; public uint mod, threads, parent; public int pri; public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string exe;
    }

    public static Dictionary<uint, (uint Parent, string Name)> Processes()
    {
        var d = new Dictionary<uint, (uint, string)>();
        var h = CreateToolhelp32Snapshot(2, 0);
        if (h == new IntPtr(-1)) return d;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32FirstW(h, ref e))
                do
                {
                    var n = e.exe ?? "";
                    if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
                    d[e.pid] = (e.parent, n);
                } while (Process32NextW(h, ref e));
        }
        finally { CloseHandle(h); }
        return d;
    }

    public static long StartTime(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return 0;
        try { return GetProcessTimes(h, out var c, out _, out _, out _) ? c : 0; } finally { CloseHandle(h); }
    }

    public static string ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try { var sb = new StringBuilder(1024); uint n = 1024; return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : ""; }
        finally { CloseHandle(h); }
    }

    /// <summary>Игра запущена от администратора? Тогда обычный перехват клавиш её не видит.</summary>
    public static bool IsElevated(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return true;
        try
        {
            if (!OpenProcessToken(h, 8, out var t)) return true;
            try { return GetTokenInformation(t, 20, out int v, 4, out _) && v != 0; } finally { CloseHandle(t); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Окно закрывает весь монитор: это игра или видео на полный экран, а не рабочий стол.</summary>
    public static bool IsFullscreen(IntPtr h, int x, int y, int w, int hh)
    {
        if (h == IntPtr.Zero || !GetWindowRect(h, out var r) || r.L > x || r.T > y || r.R < x + w || r.B < y + hh) return false;
        GetWindowThreadProcessId(h, out var pid); if (pid == Environment.ProcessId) return false;
        var c = new StringBuilder(64); GetClassNameW(h, c, 64); return c.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow");
    }

    public static bool SelfElevated { get; } = IsElevated((uint)Environment.ProcessId);

    public static void ForceForeground(IntPtr h)
    {
        var fg = GetForegroundWindow();
        uint me = GetCurrentThreadId(), other = GetWindowThreadProcessId(fg, out _);
        bool att = other != 0 && other != me && AttachThreadInput(me, other, true);
        SetForegroundWindow(h);
        if (att) AttachThreadInput(me, other, false);
    }
}
