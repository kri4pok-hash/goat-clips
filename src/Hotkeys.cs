using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Otkat;

/// <summary>
/// Сочетания (Alt+X) и F-клавиши регистрируются в Windows. Одиночные клавиши вроде Home слушаются без перехвата,
/// чтобы они продолжали работать в тексте; если игра запущена от администратора, на это время регистрируются и они.
/// </summary>
public sealed class Hotkeys : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct RID { public ushort page, usage; public uint flags; public IntPtr target; }
    [StructLayout(LayoutKind.Sequential)] struct RAWKEY { public uint type, size; public IntPtr dev, wp; public ushort make, flags, res, vk; public uint msg, extra; }
    [DllImport("user32")] static extern bool RegisterRawInputDevices(RID[] d, uint n, uint size);
    [DllImport("user32")] static extern uint GetRawInputData(IntPtr h, uint cmd, out RAWKEY d, ref uint size, uint header);

    sealed class Key1 { public int Id; public string Text; public uint Mod, Vk; public bool Plain, Registered, ElevReg, Down; public Action Do; public long Last; }
    readonly List<Key1> _keys = new(); readonly HwndSource _src; readonly DispatcherTimer _tm;
    public bool Suspended;
    /// <summary>Сочетания, которые уже заняла другая программа.</summary>
    public List<string> Busy { get; } = new();

    public Hotkeys()
    {
        _src = new HwndSource(new HwndSourceParameters("OtkatHotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _src.AddHook(Hook);
        RegisterRawInputDevices(new[] { new RID { page = 1, usage = 6, flags = 0x100, target = _src.Handle } }, 1, (uint)Marshal.SizeOf<RID>());
        _tm = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (_, _) => Elevation(), Dispatcher.CurrentDispatcher);
    }

    public static bool Parse(string s, out uint mod, out uint vk)
    {
        mod = 0; vk = 0;
        foreach (var p in (s ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            switch (p)
            {
                case "Alt": mod |= 1; break;
                case "Ctrl": mod |= 2; break;
                case "Shift": mod |= 4; break;
                default: if (Enum.TryParse<Key>(p, out var k)) vk = (uint)KeyInterop.VirtualKeyFromKey(k); break;
            }
        return vk != 0;
    }

    public static string Pretty(string s) => (s ?? "").Replace("PageDown", "Page Down").Replace("Next", "Page Down").Replace("PageUp", "Page Up").Replace("Prior", "Page Up")
        .Replace("OemTilde", "~").Replace("Oem3", "~").Replace("Snapshot", "Print Screen").Replace("+", " + ");

    public void Set(params (string Text, Action Do)[] keys)
    {
        foreach (var k in _keys) Unreg(k);
        _keys.Clear(); Busy.Clear();
        int id = 1;
        foreach (var (text, act) in keys)
        {
            if (!Parse(text, out var mod, out var vk)) { id += 10; continue; }
            var k = new Key1 { Id = id, Text = text, Mod = mod, Vk = vk, Do = act, Plain = mod == 0 && !(vk >= 0x70 && vk <= 0x87) };
            id += 10;
            if (!k.Plain) { k.Registered = Win.RegisterHotKey(_src.Handle, k.Id, mod | 0x4000, vk); if (!k.Registered) Busy.Add(text); }
            _keys.Add(k);
        }
        if (Busy.Count > 0) Log.Info("бинды заняты: " + string.Join(", ", Busy));
    }

    static readonly uint[] Mods = { 0, 1, 2, 4 };
    void Unreg(Key1 k)
    {
        if (k.Registered) { Win.UnregisterHotKey(_src.Handle, k.Id); k.Registered = false; }
        if (k.ElevReg) { for (int i = 0; i < Mods.Length; i++) Win.UnregisterHotKey(_src.Handle, k.Id + 1 + i); k.ElevReg = false; }
    }

    void Elevation()
    {
        bool need = false;
        if (!Win.SelfElevated && _keys.Any(k => k.Plain)) { Win.GetWindowThreadProcessId(Win.GetForegroundWindow(), out var pid); need = pid != 0 && Win.IsElevated(pid); }
        foreach (var k in _keys.Where(k => k.Plain && k.ElevReg != need))
            if (need) { for (int i = 0; i < Mods.Length; i++) Win.RegisterHotKey(_src.Handle, k.Id + 1 + i, Mods[i] | 0x4000, k.Vk); k.ElevReg = true; }
            else Unreg(k);
    }

    void Fire(Key1 k)
    {
        if (Suspended || Clock.Now - k.Last < 3_000_000) return;
        k.Last = Clock.Now;
        k.Do();
    }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312) { int id = (int)w; var k = _keys.FirstOrDefault(x => id >= x.Id && id < x.Id + 10); if (k != null) Fire(k); handled = true; }
        else if (msg == 0x00FF)
        {
            uint size = (uint)Marshal.SizeOf<RAWKEY>();
            if (GetRawInputData(l, 0x10000003, out var d, ref size, (uint)(8 + IntPtr.Size * 2)) != uint.MaxValue && d.type == 1)
            {
                bool up = (d.flags & 1) != 0, e0 = (d.flags & 2) != 0;
                foreach (var k in _keys)
                    if (k.Plain && k.Vk == d.vk)
                    {
                        // Home и Page Down с цифрового блока приходят без признака E0 — это другие клавиши
                        if (k.Vk is >= 0x21 and <= 0x2E && !e0) continue;
                        if (up) k.Down = false; else if (!k.Down) { k.Down = true; Fire(k); }
                    }
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose() { _tm.Stop(); foreach (var k in _keys) Unreg(k); _src.Dispose(); }
}
