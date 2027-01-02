using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Otkat;

/// <summary>Кусок памяти, в котором сжатые пакеты лежат вплотную. Возвращается Windows целиком, когда освободится последний пакет.</summary>
sealed unsafe class Chunk
{
    [DllImport("kernel32")] static extern byte* VirtualAlloc(byte* a, nint size, uint type, uint prot);
    [DllImport("kernel32")] static extern bool VirtualFree(byte* a, nint size, uint type);
    public readonly byte* Data; public readonly int Size; public int Used;
    int _refs = 1; // одна ссылка у арены, пока кусок заполняется
    public Chunk(int size)
    {
        Size = size; Data = VirtualAlloc(null, size, 0x3000, 4);
        if (Data == null) throw new OutOfMemoryException("Не хватает памяти для повтора");
    }
    public void AddRef() => Interlocked.Increment(ref _refs);
    public void Release() { if (Interlocked.Decrement(ref _refs) == 0) VirtualFree(Data, 0, 0x8000); }
}

/// <summary>
/// Раскладывает пакеты подряд. Буфер повтора живёт как очередь, поэтому куски освобождаются по порядку и дыр не остаётся.
/// Отдельное выделение на каждый пакет тратило сотни байт на служебные данные и дробило память.
/// </summary>
sealed unsafe class Arena
{
    readonly int _size; Chunk _c;
    public Arena(int size) => _size = size;
    public Chunk Put(byte* src, int n, out int at)
    {
        if (_c == null || _c.Size - _c.Used < n) { var next = new Chunk(Math.Max(_size, n)); _c?.Release(); _c = next; }
        at = _c.Used; Buffer.MemoryCopy(src, _c.Data + at, n, n); _c.Used += n + 15 & ~15;
        _c.AddRef(); return _c;
    }
    public void Drop() { _c?.Release(); _c = null; }
}

/// <summary>Сжатый кадр или кусок звука. Живёт, пока на него ссылаются буфер, запись или сохранение.</summary>
public sealed unsafe class Pkt
{
    internal Chunk C; internal int At;
    public byte* Data => C.Data + At;
    public long Pts, Dts;   // в единицах дорожки
    public long T;          // время показа, 100 нс от начала работы движка
    public long D;          // время декодирования, в той же шкале
    public int Size, Duration, Stream;
    public bool Key;
    int _refs = 1;
    public void AddRef() => Interlocked.Increment(ref _refs);
    public void Release() { if (Interlocked.Decrement(ref _refs) == 0) C.Release(); }
}

sealed class Deque
{
    Pkt[] _a = new Pkt[256];
    int _head;
    public int Count { get; private set; }
    public Pkt this[int i] => _a[_head + i & _a.Length - 1];
    public void Add(Pkt p)
    {
        if (Count == _a.Length)
        {
            var b = new Pkt[_a.Length * 2];
            for (int i = 0; i < Count; i++) b[i] = this[i];
            _a = b; _head = 0;
        }
        _a[_head + Count++ & _a.Length - 1] = p;
    }
    public void Pop() { _a[_head].Release(); _a[_head] = null; _head = _head + 1 & _a.Length - 1; Count--; }
    public void Clear() { while (Count > 0) Pop(); _a = new Pkt[256]; _head = 0; }
}

public interface IPacketSink { void Push(Pkt p); }

/// <summary>Кольцевой буфер последних минут в оперативной памяти (SSD не изнашивается).</summary>
public sealed unsafe class PacketHub
{
    readonly object _l = new();
    readonly Deque[] _q = Enumerable.Range(0, 1 + Tracks.Count).Select(_ => new Deque()).ToArray();
    public readonly AVCodecParameters*[] Par = new AVCodecParameters*[1 + Tracks.Count];
    public readonly AVRational[] Tb = new AVRational[1 + Tracks.Count];
    // видео и звук отдельно: они уходят из буфера в разное время
    readonly Arena _video = new(4 << 20), _audio = new(1 << 20);
    IPacketSink _sink;
    long _bytes, _lastVideo;
    public long KeepTicks;
    public long Bytes => Interlocked.Read(ref _bytes);
    public long VideoPackets;

    public void SetStream(int i, AVCodecContext* c)
    {
        lock (_l)
        {
            var p = Par[i];
            if (p == null) p = ffmpeg.avcodec_parameters_alloc();
            FF.Check(ffmpeg.avcodec_parameters_from_context(p, c), "codecpar");
            p->codec_tag = 0;
            Par[i] = p; Tb[i] = c->time_base;
        }
    }

    public bool Ready { get { lock (_l) { foreach (var p in Par) if (p == null) return false; foreach (var q in _q) if (q.Count == 0) return false; return true; } } }
    public double BufferedSeconds { get { lock (_l) return _q[0].Count == 0 ? 0 : (_lastVideo - _q[0][0].T) / 1e7; } }

    /// <summary>Копирует содержимое пакета себе, сам пакет освобождает.</summary>
    public void Push(int stream, AVPacket* src)
    {
        var tb = Tb[stream]; var ticks = new AVRational { num = 1, den = 10_000_000 };
        var p = new Pkt { Stream = stream, Key = (src->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0, Size = src->size, Duration = (int)src->duration, Pts = src->pts, Dts = src->dts, T = ffmpeg.av_rescale_q(src->pts, tb, ticks), D = ffmpeg.av_rescale_q(src->dts, tb, ticks) };
        lock (_l)
        {
            p.C = (stream == 0 ? _video : _audio).Put(src->data, src->size, out p.At);
            _q[stream].Add(p);
            _bytes += p.Size;
            if (stream == 0) { _lastVideo = Math.Max(_lastVideo, p.T); VideoPackets++; }
            _sink?.Push(p);
            Trim();
        }
        ffmpeg.av_packet_unref(src);
    }

    void Trim()
    {
        long limit = _lastVideo - KeepTicks;
        var v = _q[0];
        // видео выбрасываем только целыми группами, чтобы буфер всегда начинался с опорного кадра
        while (v.Count > 1)
        {
            int next = 1;
            while (next < v.Count && !v[next].Key) next++;
            if (next >= v.Count || v[next].T > limit) break;
            for (int i = 0; i < next; i++) { _bytes -= v[0].Size; v.Pop(); }
        }
        if (v.Count == 0) return;
        long from = v[0].T - 1_000_000;
        for (int s = 1; s < _q.Length; s++)
            while (_q[s].Count > 0 && _q[s][0].T < from) { _bytes -= _q[s][0].Size; _q[s].Pop(); }
    }

    public void Clear() { lock (_l) { foreach (var q in _q) q.Clear(); _video.Drop(); _audio.Drop(); _bytes = 0; } }

    /// <summary>Снимок последних ticks: пакеты с уже увеличенным счётчиком ссылок.</summary>
    public List<Pkt>[] Snapshot(long ticks, out long start)
    {
        lock (_l)
        {
            start = 0;
            var v = _q[0];
            if (v.Count == 0) return null;
            int si = -1;
            for (int i = 0; i < v.Count; i++)
                if (v[i].Key && (si < 0 || v[i].T <= _lastVideo - ticks)) si = i;
                else if (v[i].T > _lastVideo - ticks && si >= 0) break;
            if (si < 0) return null;
            start = v[si].T;
            var r = new List<Pkt>[_q.Length];
            for (int s = 0; s < _q.Length; s++)
            {
                r[s] = new(_q[s].Count);
                for (int i = s == 0 ? si : 0; i < _q[s].Count; i++)
                {
                    var p = _q[s][i];
                    if (s > 0 && (p.T < start - 106_000 || p.T > _lastVideo)) continue;
                    p.AddRef(); r[s].Add(p);
                }
            }
            return r;
        }
    }

    /// <summary>Подключает запись, начиная с последнего опорного кадра.</summary>
    public long Attach(IPacketSink sink)
    {
        lock (_l)
        {
            var v = _q[0];
            int k = v.Count - 1;
            while (k >= 0 && !v[k].Key) k--;
            if (k < 0) throw new InvalidOperationException("Захват экрана ещё не начался");
            long start = v[k].T;
            for (int i = k; i < v.Count; i++) sink.Push(v[i]);
            for (int s = 1; s < _q.Length; s++)
                for (int i = 0; i < _q[s].Count; i++)
                    if (_q[s][i].T >= start - 106_000) sink.Push(_q[s][i]);
            _sink = sink;
            return start;
        }
    }
    public void Detach() { lock (_l) _sink = null; }
}
