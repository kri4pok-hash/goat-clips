using FFmpeg.AutoGen;

namespace Otkat;

/// <summary>Сжатый кадр или кусок звука. Живёт, пока на него ссылаются буфер, запись или сохранение.</summary>
public sealed unsafe class Pkt
{
    public AVPacket* P;
    public int Stream;
    public long T;          // время показа, 100 нс от начала работы движка
    public long D;          // время декодирования, в той же шкале
    public bool Key;
    public int Size;
    int _refs = 1;
    public void AddRef() => Interlocked.Increment(ref _refs);
    public void Release()
    {
        if (Interlocked.Decrement(ref _refs) != 0) return;
        var p = P; P = null;
        ffmpeg.av_packet_free(&p);
    }
}

sealed class Deque
{
    readonly List<Pkt> _l = new();
    int _head;
    public int Count => _l.Count - _head;
    public Pkt this[int i] => _l[_head + i];
    public void Add(Pkt p) => _l.Add(p);
    public void Pop()
    {
        _l[_head].Release(); _l[_head] = null; _head++;
        if (_head > 4096 && _head > _l.Count / 2) { _l.RemoveRange(0, _head); _head = 0; }
    }
    public void Clear() { while (Count > 0) Pop(); _l.Clear(); _head = 0; }
}

public interface IPacketSink { void Push(Pkt p); }

/// <summary>Кольцевой буфер последних минут в оперативной памяти (SSD не изнашивается).</summary>
public sealed unsafe class PacketHub
{
    readonly object _l = new();
    readonly Deque[] _q = Enumerable.Range(0, 1 + Tracks.Count).Select(_ => new Deque()).ToArray();
    public readonly AVCodecParameters*[] Par = new AVCodecParameters*[1 + Tracks.Count];
    public readonly AVRational[] Tb = new AVRational[1 + Tracks.Count];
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

    /// <summary>Забирает содержимое пакета себе.</summary>
    public void Push(int stream, AVPacket* src)
    {
        var tb = Tb[stream];
        var p = new Pkt { P = ffmpeg.av_packet_alloc(), Stream = stream, Key = (src->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0, Size = src->size };
        ffmpeg.av_packet_move_ref(p.P, src);
        p.T = ffmpeg.av_rescale_q(p.P->pts, tb, new AVRational { num = 1, den = 10_000_000 });
        p.D = ffmpeg.av_rescale_q(p.P->dts, tb, new AVRational { num = 1, den = 10_000_000 });
        lock (_l)
        {
            _q[stream].Add(p);
            _bytes += p.Size;
            if (stream == 0) { _lastVideo = Math.Max(_lastVideo, p.T); VideoPackets++; }
            _sink?.Push(p);
            Trim();
        }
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

    public void Clear() { lock (_l) { foreach (var q in _q) q.Clear(); _bytes = 0; } }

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
