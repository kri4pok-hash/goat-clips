using System.Collections.Concurrent;
using System.IO;
using FFmpeg.AutoGen;

namespace Otkat;

public sealed unsafe class Mp4Writer : IDisposable
{
    AVFormatContext* _f;
    readonly AVRational[] _tb;
    readonly long[] _shift, _lastDts;
    readonly long _start;
    bool _header;
    static readonly AVRational Ticks = new() { num = 1, den = 10_000_000 };

    public Mp4Writer(string path, PacketHub hub, long start)
    {
        _start = start;
        _tb = hub.Tb.ToArray();
        _shift = new long[_tb.Length];
        _lastDts = new long[_tb.Length];
        Array.Fill(_shift, long.MinValue); Array.Fill(_lastDts, long.MinValue);
        AVFormatContext* f = null;
        FF.Check(ffmpeg.avformat_alloc_output_context2(&f, null, "mp4", path), "mp4");
        _f = f;
        for (int i = 0; i < _tb.Length; i++)
        {
            var st = ffmpeg.avformat_new_stream(f, null);
            FF.Check(ffmpeg.avcodec_parameters_copy(st->codecpar, hub.Par[i]), "par");
            st->time_base = _tb[i];
            if (i == 0) { st->avg_frame_rate = new AVRational { num = _tb[0].den, den = _tb[0].num }; if (st->codecpar->codec_id == AVCodecID.AV_CODEC_ID_HEVC) st->codecpar->codec_tag = 0x31637668; }
            else
            {
                ffmpeg.av_dict_set(&st->metadata, "handler_name", Tracks.Names[i - 1], 0);
                ffmpeg.av_dict_set(&st->metadata, "title", Tracks.Names[i - 1], 0);
                // обычные плееры играют первую дорожку — там всё вместе
                st->disposition = i == 1 ? ffmpeg.AV_DISPOSITION_DEFAULT : 0;
            }
        }
        ffmpeg.av_dict_set(&f->metadata, "comment", "Otkat", 0);
        FF.Check(ffmpeg.avio_open(&f->pb, path, ffmpeg.AVIO_FLAG_WRITE), "Не удалось создать файл");
        AVDictionary* o = null;
        // файл остаётся рабочим, даже если компьютер выключится посреди записи
        ffmpeg.av_dict_set(&o, "movflags", "+hybrid_fragmented+delay_moov", 0);
        ffmpeg.av_dict_set(&o, "frag_duration", "2000000", 0);
        int r = ffmpeg.avformat_write_header(f, &o);
        ffmpeg.av_dict_free(&o);
        FF.Check(r, "write_header");
        _header = true;
    }

    public void Write(Pkt p)
    {
        int s = p.Stream;
        if (_shift[s] == long.MinValue)
        {
            // первый звуковой пакет ставим ровно в ноль (сдвиг до 10 мс не слышен), видео — точно по опорному кадру
            _shift[s] = s == 0 ? p.Pts : Math.Abs(p.T - _start) < 120_000 ? p.Pts : ffmpeg.av_rescale_q(_start, Ticks, _tb[s]);
        }
        long dts = p.Dts - _shift[s];
        if (dts <= _lastDts[s]) return;
        // память остаётся у буфера: пакет без своего владельца FFmpeg копирует сам
        var c = ffmpeg.av_packet_alloc();
        c->data = p.Data; c->size = p.Size; c->flags = p.Key ? ffmpeg.AV_PKT_FLAG_KEY : 0; c->duration = p.Duration;
        c->stream_index = s; c->pts = p.Pts - _shift[s]; c->dts = dts;
        _lastDts[s] = c->dts;
        if (c->duration <= 0) c->duration = s == 0 ? 1 : 1024;
        ffmpeg.av_packet_rescale_ts(c, _tb[s], _f->streams[s]->time_base);
        int r = ffmpeg.av_interleaved_write_frame(_f, c);
        ffmpeg.av_packet_free(&c);
        FF.Check(r, "Ошибка записи на диск");
    }

    public void Dispose()
    {
        if (_f == null) return;
        int r = 0;
        if (_header) r = ffmpeg.av_write_trailer(_f);
        if (_f->pb != null) ffmpeg.avio_closep(&_f->pb);
        ffmpeg.avformat_free_context(_f);
        _f = null;
        if (r < 0) throw new IOException("Не удалось закончить файл: " + FF.Err(r));
    }

    /// <summary>Пишет снимок буфера, сливая дорожки по времени.</summary>
    public static void WriteSnapshot(string path, PacketHub hub, List<Pkt>[] snap, long start)
    {
        try
        {
            using var w = new Mp4Writer(path, hub, start);
            var idx = new int[snap.Length];
            while (true)
            {
                int best = -1;
                for (int s = 0; s < snap.Length; s++)
                    if (idx[s] < snap[s].Count && (best < 0 || snap[s][idx[s]].D < snap[best][idx[best]].D)) best = s;
                if (best < 0) break;
                w.Write(snap[best][idx[best]++]);
            }
        }
        finally { foreach (var l in snap) foreach (var p in l) p.Release(); }
    }
}

/// <summary>Непрерывная запись: пакеты идут на диск отдельным потоком, чтобы не тормозить захват.</summary>
public sealed class Recorder : IPacketSink
{
    readonly BlockingCollection<Pkt> _q = new();
    Thread _t;
    public string Path { get; }
    public Exception Error { get; private set; }
    public DateTime Started { get; } = DateTime.Now;
    public event Action<Exception> Failed;

    public Recorder(string path) => Path = path;
    public void Push(Pkt p)
    {
        if (_q.IsAddingCompleted) return;
        p.AddRef();
        try { _q.Add(p); } catch (InvalidOperationException) { p.Release(); }
    }

    public void Start(PacketHub hub)
    {
        long start = hub.Attach(this);
        _t = new Thread(() =>
        {
            try
            {
                using var w = new Mp4Writer(Path, hub, start);
                int n = 0;
                var root = System.IO.Path.GetPathRoot(Path);
                foreach (var p in _q.GetConsumingEnumerable())
                {
                    try { w.Write(p); } finally { p.Release(); }
                    if (++n % 5000 == 0 && new DriveInfo(root).AvailableFreeSpace < 2_000_000_000)
                        throw new IOException("На диске осталось меньше 2 ГБ");
                }
            }
            catch (Exception e) { Error = e; Log.Error("recorder", e); }
            finally
            {
                _q.CompleteAdding();
                while (_q.TryTake(out var p)) p.Release();
            }
            if (Error != null) Failed?.Invoke(Error);
        }) { IsBackground = true, Name = "recorder" };
        _t.Start();
    }

    public void Stop(PacketHub hub)
    {
        hub?.Detach();
        _q.CompleteAdding();
        _t?.Join();
    }
}
