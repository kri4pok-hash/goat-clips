using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace Otkat;

/// <summary>
/// Клавиши панели, открытой поверх игры. Игра остаётся активным окном и поэтому не сворачивается, значит, обычного ввода панель не получает.
/// Стрелки, Enter и Esc забираем до игры, остальное она получает как всегда. В процесс игры ничего не внедряется.
/// Мышь так забрать нельзя: Windows отдаёт её движения и щелчки играм напрямую, щелчок по панели стал бы и выстрелом.
/// </summary>
public sealed class GameInput : IDisposable
{
    delegate IntPtr LowProc(int code, IntPtr w, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct KB { public uint Vk, Scan, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr H; public uint M; public IntPtr W, L; public uint T; public int X, Y; }
    [DllImport("user32", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, LowProc p, IntPtr mod, uint thread);
    [DllImport("user32")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
    [DllImport("user32")] static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string n);

    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher; readonly Action<Key> _press; readonly LowProc _proc; readonly HashSet<uint> _down = new(), _held = new();
    uint _tid; volatile bool _closing;
    /// <summary>Если задано, клавиши получает страница настроек: так назначаются бинды.</summary>
    public static volatile Action<Key, ModifierKeys> CaptureKey;

    readonly IntPtr _game;
    public GameInput(IntPtr game, Action<Key> press)
    {
        _game = game;
        _press = press; _proc = OnKey; for (uint v = 8; v < 255; v++) if (Win.GetAsyncKeyState((int)v) < 0) _held.Add(v); // нажатое ещё до панели игра уже видела, ей же и отпускание
        using var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            _tid = Win.GetCurrentThreadId(); var h = SetWindowsHookExW(13, _proc, GetModuleHandleW(null), 0);
            if (h == IntPtr.Zero) Log.Info("оверлей: клавиши перехватить не удалось, ошибка " + Marshal.GetLastWin32Error());
            ready.Set();
            while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0) { }
            if (h != IntPtr.Zero) UnhookWindowsHookEx(h);
        }) { IsBackground = true, Name = "overlay keys", Priority = ThreadPriority.Highest }.Start();
        ready.Wait(1000);
    }

    IntPtr OnKey(int code, IntPtr w, IntPtr l)
    {
        if (code < 0) return CallNextHookEx(IntPtr.Zero, code, w, l);
        var k = Marshal.PtrToStructure<KB>(l); var cap = CaptureKey;
        if (_held.Contains(k.Vk)) { if ((k.Flags & 0x80) != 0) _held.Remove(k.Vk); return CallNextHookEx(IntPtr.Zero, code, w, l); }
        if ((k.Flags & 0x80) != 0) return _down.Remove(k.Vk) ? 1 : CallNextHookEx(IntPtr.Zero, code, w, l); // отпускание отдаём игре, только если она видела нажатие
        bool again = _down.Contains(k.Vk), modifier = k.Vk is >= 0xA0 and <= 0xA5 or 0x5B or 0x5C;
        if (_closing || Win.GetForegroundWindow() != _game) return again ? 1 : CallNextHookEx(IntPtr.Zero, code, w, l);
        // Ctrl, Alt и Shift идут дальше, иначе Windows не узнает, что они зажаты, и Alt+Tab сломается
        if (modifier || cap == null && (k.Vk is not (0x0D or 0x1B or >= 0x25 and <= 0x28) || (k.Flags & 0x20) != 0)) return CallNextHookEx(IntPtr.Zero, code, w, l);
        _down.Add(k.Vk); var key = KeyInterop.KeyFromVirtualKey((int)k.Vk);
        if (cap == null) { if (!again || key is not (Key.Enter or Key.Escape)) _ui.BeginInvoke(DispatcherPriority.Input, () => { if (!_closing) _press(key); }); return 1; }
        if (again) return 1;
        static bool D(int vk) => Win.GetAsyncKeyState(vk) < 0;
        var m = (D(0x11) ? ModifierKeys.Control : 0) | (D(0x12) ? ModifierKeys.Alt : 0) | (D(0x10) ? ModifierKeys.Shift : 0);
        _ui.BeginInvoke(DispatcherPriority.Input, () => { if (!_closing && CaptureKey == cap && Win.GetForegroundWindow() == _game) cap(key, m); }); return 1;
    }

    public void Dispose()
    {
        if (_closing) return; _closing = true; CaptureKey = null;
        // дождаться отпускания забранных клавиш, иначе игра увидит половину нажатия
        ThreadPool.QueueUserWorkItem(_ => { for (int i = 0; i < 100 && _down.Count > 0; i++) Thread.Sleep(20); PostThreadMessageW(_tid, 0x12, 0, 0); });
    }
}
