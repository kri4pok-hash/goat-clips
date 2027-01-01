using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using NAudio.CoreAudioApi;

namespace Otkat;

/// <summary>Дорожка: сюда складываются звуки всех программ одной категории, каждый на своё место во времени.</summary>
public sealed class TrackBuffer
{
    public const int Rate = 48000, Len = Rate * 4;
    readonly float[] _b = new float[Len * 2];
    readonly object _l = new();
    long _read;
    public float Peak;

    public void Reset(long pos) { lock (_l) { Array.Clear(_b); _read = pos; } }

    public unsafe void Write(long pos, float* src, int frames, float gain)
    {
        lock (_l)
        {
            int skip = pos < _read ? (int)Math.Min(frames, _read - pos) : 0;
            for (int i = skip; i < frames; i++)
            {
                long p = pos + i;
                if (p >= _read + Len) break;
                int k = (int)(p % Len) * 2;
                _b[k] += src[i * 2] * gain; _b[k + 1] += src[i * 2 + 1] * gain;
            }
        }
    }

    public void Read(float[] dst, int frames)
    {
        float pk = 0;
        lock (_l)
        {
            for (int i = 0; i < frames; i++)
            {
                int k = (int)((_read + i) % Len) * 2;
                float l = dst[i * 2] = _b[k], r = dst[i * 2 + 1] = _b[k + 1];
                _b[k] = _b[k + 1] = 0;
                pk = Math.Max(pk, Math.Max(Math.Abs(l), Math.Abs(r)));
            }
            _read += frames;
        }
        Peak = Math.Max(pk, Peak * 0.86f);
    }
}

/// <summary>Один источник: либо звук конкретной программы (вместе с её дочерними процессами), либо микрофон.</summary>
public sealed unsafe class AudioSource
{
    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOp { [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object unk); }
    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompletion { void ActivateCompleted(IActivateOp op); }
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgile { }
    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long dur, long period, WAVEFORMATEX* fmt, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint n);
        [PreserveSig] int GetStreamLatency(out long l);
        [PreserveSig] int GetCurrentPadding(out uint n);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr fmt, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr fmt);
        [PreserveSig] int GetDevicePeriod(out long a, out long b);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }
    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICapture
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devPos, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint n);
    }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct WAVEFORMATEX { public ushort tag, ch; public uint rate, bytes; public ushort align, bits, cb; }
    [StructLayout(LayoutKind.Sequential)] struct PARAMS { public int type; public uint pid; public int mode; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public uint cb; [FieldOffset(16)] public IntPtr p; }

    [DllImport("Mmdevapi", ExactSpelling = true, PreserveSig = true)]
    static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid, IntPtr prm, ICompletion h, out IActivateOp op);

    sealed class Completion : ICompletion, IAgile
    {
        public readonly ManualResetEventSlim Done = new();
        public void ActivateCompleted(IActivateOp op) => Done.Set();
    }

    readonly uint _pid; readonly string _dev; readonly TrackBuffer _to; readonly long _t0; readonly Func<float> _gain;
    readonly CancellationTokenSource _stop = new();
    readonly Thread _t;
    public bool Dead { get; private set; }
    public string Name { get; }
    public Track Kind { get; }
    public long Jumps;

    public AudioSource(Track kind, string name, uint pid, string deviceId, TrackBuffer to, long t0, Func<float> gain)
    {
        Kind = kind; Name = name; _pid = pid; _dev = deviceId; _to = to; _t0 = t0; _gain = gain;
        _t = new Thread(Loop) { IsBackground = true, Name = "audio " + name, Priority = ThreadPriority.AboveNormal };
        _t.SetApartmentState(ApartmentState.MTA);
        _t.Start();
    }
    public void Stop() { _stop.Cancel(); }
    public void Join() => _t.Join(1500);

    void Loop()
    {
        try { Capture(); }
        catch (Exception e) { Log.Info($"звук: {Name} остановлен: {e.Message}"); }
        Dead = true;
    }

    static void Hr(int hr, string w) { if (hr < 0) throw new COMException($"{w} 0x{hr:X8}", hr); }

    void Capture()
    {
        var iid = typeof(IClient).GUID;
        var comp = new Completion();
        IActivateOp op;
        if (_dev == null)
        {
            var prm = new PARAMS { type = 1, pid = _pid, mode = 0 };
            var pv = new PROPVARIANT { vt = 65, cb = (uint)sizeof(PARAMS), p = (IntPtr)(&prm) };
            Hr(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, (IntPtr)(&pv), comp, out op), "activate");
            if (!comp.Done.Wait(5000)) throw new TimeoutException("activate");
        }
        else
        {
            Hr(ActivateAudioInterfaceAsync(@"\\?\SWD#MMDEVAPI#" + _dev + "#{2eef81be-33fa-4800-9670-1cd474972c3f}", ref iid, IntPtr.Zero, comp, out op), "activate mic");
            if (!comp.Done.Wait(5000)) throw new TimeoutException("activate mic");
        }
        Hr(op.GetActivateResult(out int ar, out var unk), "result"); Hr(ar, "activate result");
        var cl = (IClient)unk;
        var fmt = new WAVEFORMATEX { tag = 3, ch = 2, rate = 48000, bits = 32, align = 8, bytes = 384000 };
        uint flags = 0x00040000 | 0x80000000 | 0x08000000; // событие, автоконвертация, хорошее качество
        if (_dev == null) flags |= 0x00020000;             // loopback
        Hr(cl.Initialize(0, flags, 2_000_000, 0, &fmt, IntPtr.Zero), "initialize");
        using var ev = new AutoResetEvent(false);
        Hr(cl.SetEventHandle(ev.SafeWaitHandle.DangerousGetHandle()), "event");
        var capId = typeof(ICapture).GUID;
        Hr(cl.GetService(ref capId, out var co), "service");
        var cap = (ICapture)co;
        Hr(cl.Start(), "start");
        Log.Info($"звук: пишу {Name} → {Tracks.Names[(int)Kind]}");
        long next = long.MinValue;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                ev.WaitOne(200);
                while (true)
                {
                    Hr(cap.GetNextPacketSize(out uint n), "packet");
                    if (n == 0) break;
                    Hr(cap.GetBuffer(out var data, out uint fr, out uint fl, out _, out ulong qpc), "buffer");
                    long t = (fl & 4) != 0 || qpc == 0 ? Clock.Now - fr * 10_000_000L / 48000 : (long)qpc;
                    long pos = (long)Math.Round((t - _t0) * 0.0048);
                    // мелкое дрожание меток игнорируем, иначе будут щелчки; заметный уход исправляем
                    if (next == long.MinValue || Math.Abs(pos - next) > 1440) { if (next != long.MinValue) Jumps++; next = pos; }
                    if ((fl & 2) == 0 && next >= 0) _to.Write(next, (float*)data, (int)fr, _gain?.Invoke() ?? 1);
                    next += fr;
                    Hr(cap.ReleaseBuffer(fr), "release");
                }
            }
        }
        finally
        {
            try { cl.Stop(); } catch { }
            Marshal.ReleaseComObject(cap); Marshal.ReleaseComObject(cl);
        }
    }
}

/// <summary>Следит, какие программы играют звук, и раскладывает их по дорожкам.</summary>
public sealed class AudioRouter
{
    readonly Settings _s; readonly TrackBuffer[] _tracks; readonly long _t0;
    readonly Dictionary<uint, AudioSource> _src = new();
    readonly Dictionary<uint, (long Start, string Path)> _info = new();
    AudioSource _mic; string _micId;
    readonly HashSet<string>[] _names = new HashSet<string>[Tracks.Count];
    List<MMDevice> _devs = new(); long _devsAt;
    readonly MMDeviceEnumerator _en = new();
    static readonly string[] Ignore = { "GOAT Clips", "Otkat", "SteelSeries", "voicemeeter", "NVIDIA Broadcast", "audiodg", "VBCABLE" };
    static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase) { "wallpaper32", "wallpaper64", "webwallpaper32", "steam", "steamwebhelper" };
    public (string Name, Track Kind)[] Active = Array.Empty<(string, Track)>();
    public uint GamePid;

    public AudioRouter(Settings s, TrackBuffer[] tracks, long t0)
    {
        _s = s; _tracks = tracks; _t0 = t0;
        void Set(Track t, string list) => _names[(int)t] = new(list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x[..^4] : x), StringComparer.OrdinalIgnoreCase);
        Set(Track.Game, s.GameApps); Set(Track.Discord, s.DiscordApps); Set(Track.Music, s.MusicApps); Set(Track.Browser, s.BrowserApps);
    }

    (long Start, string Path) Info(uint pid) { lock (_info) return _info.TryGetValue(pid, out var v) ? v : _info[pid] = (Win.StartTime(pid), Win.ProcessPath(pid)); }

    /// <summary>Процесс и его настоящие предки (номера процессов переиспользуются, поэтому сверяем время запуска).</summary>
    IEnumerable<uint> Chain(uint pid, Dictionary<uint, (uint Parent, string Name)> ps)
    {
        for (int i = 0; i < 16 && ps.TryGetValue(pid, out var p); i++)
        {
            yield return pid;
            long me = Info(pid).Start;
            if (p.Parent == 0 || p.Parent == pid || !ps.ContainsKey(p.Parent)) yield break;
            long par = Info(p.Parent).Start;
            if (par == 0 || me == 0 || par > me) yield break;
            pid = p.Parent;
        }
    }

    public Track? Classify(uint pid, Dictionary<uint, (uint Parent, string Name)> ps)
    {
        if (!ps.TryGetValue(pid, out var self)) return null;
        if (pid == Environment.ProcessId || Ignore.Any(x => self.Name.StartsWith(x, StringComparison.OrdinalIgnoreCase))) return null;
        foreach (var a in Chain(pid, ps))
        {
            if (a == Environment.ProcessId) return null;
            var n = ps[a].Name;
            for (int t = 1; t < Tracks.Count; t++) if (_names[t]?.Contains(n) == true) return (Track)t;
            if (!NotGames.Contains(n) && Info(a).Path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)) return Track.Game;
        }
        return Track.Other;
    }

    public void Poll()
    {
        if (_devs.Count == 0 || Clock.Now - _devsAt > 50_000_000)
        {
            foreach (var d in _devs) d.Dispose();
            _devs = _en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            _devsAt = Clock.Now;
        }
        var ps = Win.Processes();
        lock (_info) foreach (var dead in _info.Keys.Where(k => !ps.ContainsKey(k)).ToList()) _info.Remove(dead);
        var want = new Dictionary<uint, Track>();
        foreach (var d in _devs)
            try
            {
                var m = d.AudioSessionManager; m.RefreshSessions();
                var ss = m.Sessions;
                for (int i = 0; i < ss.Count; i++)
                    using (var c = ss[i])
                    {
                        uint pid = c.GetProcessID;
                        if (pid == 0 || c.IsSystemSoundsSession || want.ContainsKey(pid)) continue;
                        var k = Classify(pid, ps);
                        if (k == null) continue;
                        // случайные программы подключаем, только когда они реально зазвучали
                        if (k == Track.Other && !_src.ContainsKey(pid) && c.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive) continue;
                        want[pid] = k.Value;
                    }
            }
            catch (Exception e) { Log.Info("звук: устройство недоступно: " + e.Message); _devsAt = 0; }

        // захват идёт вместе с дочерними процессами: убираем пересечения, чтобы звук не удвоился
        foreach (var pid in want.Keys.ToList())
            foreach (var a in Chain(pid, ps).Skip(1).ToList())
                if (want.TryGetValue(a, out var ak) && want.TryGetValue(pid, out var pk)) { if (ak == pk) want.Remove(pid); else want.Remove(a); }

        foreach (var (pid, s) in _src.ToList())
            if (s.Dead || !want.TryGetValue(pid, out var k) || k != s.Kind) { s.Stop(); _src.Remove(pid); }
        foreach (var (pid, k) in want)
            if (!_src.ContainsKey(pid)) _src[pid] = new AudioSource(k, ps[pid].Name, pid, null, _tracks[(int)k], _t0, null);
        GamePid = want.FirstOrDefault(x => x.Value == Track.Game).Key;

        string mic = null;
        try { mic = string.IsNullOrEmpty(_s.MicId) ? _en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications).ID : _s.MicId; } catch { }
        if (_mic != null && (_mic.Dead || _micId != mic)) { _mic.Stop(); _mic = null; }
        if (_mic == null && mic != null) { _micId = mic; _mic = new AudioSource(Track.Mic, "микрофон", 0, mic, _tracks[(int)Track.Mic], _t0, () => _s.MicEnabled ? (float)_s.MicGain : 0f); }
        Active = _src.Values.Select(x => (x.Name, x.Kind)).ToArray();
    }

    public long Jumps => _src.Values.Sum(x => x.Jumps) + (_mic?.Jumps ?? 0);

    public void Stop()
    {
        var all = _src.Values.ToList(); if (_mic != null) all.Add(_mic);
        foreach (var s in all) s.Stop();
        foreach (var s in all) s.Join();
        _src.Clear(); _mic = null;
        foreach (var d in _devs) d.Dispose();
    }
}

/// <summary>Режет дорожки на блоки по 1024 отсчёта и сжимает в AAC.</summary>
public sealed unsafe class AudioEncoders
{
    readonly AVCodecContext*[] _c = new AVCodecContext*[Tracks.Count];
    readonly PacketHub _hub; AVFrame* _f; AVPacket* _p;
    public AudioEncoders(PacketHub hub)
    {
        _hub = hub;
        var codec = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_AAC);
        for (int i = 0; i < Tracks.Count; i++) { _c[i] = Open(codec, 224_000); hub.SetStream(i + 1, _c[i]); }
        _f = ffmpeg.av_frame_alloc(); _p = ffmpeg.av_packet_alloc();
        _f->nb_samples = 1024; _f->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLTP; _f->sample_rate = 48000;
        ffmpeg.av_channel_layout_default(&_f->ch_layout, 2);
        FF.Check(ffmpeg.av_frame_get_buffer(_f, 0), "audio frame");
    }
    public static AVCodecContext* Open(AVCodec* codec, int rate)
    {
        var c = ffmpeg.avcodec_alloc_context3(codec);
        c->sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_FLTP; c->sample_rate = 48000; c->bit_rate = rate;
        ffmpeg.av_channel_layout_default(&c->ch_layout, 2);
        c->time_base = new AVRational { num = 1, den = 48000 };
        c->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        FF.Check(ffmpeg.avcodec_open2(c, codec, null), "aac");
        return c;
    }
    public void Encode(int track, float[] s, long pts)
    {
        FF.Check(ffmpeg.av_frame_make_writable(_f), "writable");
        float* l = (float*)_f->data[0], r = (float*)_f->data[1];
        for (int i = 0; i < 1024; i++) { l[i] = s[i * 2]; r[i] = s[i * 2 + 1]; }
        _f->pts = pts;
        FF.Check(ffmpeg.avcodec_send_frame(_c[track], _f), "aac send");
        while (ffmpeg.avcodec_receive_packet(_c[track], _p) >= 0) _hub.Push(track + 1, _p);
    }
    public void Dispose()
    {
        for (int i = 0; i < _c.Length; i++) { var c = _c[i]; if (c != null) ffmpeg.avcodec_free_context(&c); _c[i] = null; }
        var f = _f; ffmpeg.av_frame_free(&f); var p = _p; ffmpeg.av_packet_free(&p); _f = null; _p = null;
    }
    /// <summary>Мягкий ограничитель: сумма громких дорожек не хрипит.</summary>
    public static float Soft(float x)
    {
        float a = Math.Abs(x);
        if (a <= 0.8f) return x;
        return Math.Sign(x) * (0.8f + 0.2f * MathF.Tanh((a - 0.8f) / 0.2f));
    }
}
