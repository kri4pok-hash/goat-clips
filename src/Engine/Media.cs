using System.IO;
using FFmpeg.AutoGen;

namespace Otkat;

public sealed record ClipTrack(int Stream, string Name, Track? Kind);

/// <summary>Что лежит внутри файла: дорожки, длительность, опорные кадры.</summary>
public sealed unsafe class ClipInfo
{
    public string Path; public double Duration; public double Fps; public int Width, Height;
    public int VideoStream = -1; public List<ClipTrack> Tracks = new(); public double[] Keys = Array.Empty<double>();
    public bool Separated => Tracks.Count > 1;

    public static AVFormatContext* Open(string path)
    {
        FF.Init();
        AVFormatContext* f = null;
        FF.Check(ffmpeg.avformat_open_input(&f, path, null, null), "Не открывается файл");
        int r = ffmpeg.avformat_find_stream_info(f, null);
        if (r < 0) { ffmpeg.avformat_close_input(&f); FF.Check(r, "Файл повреждён"); }
        return f;
    }

    static string Tag(AVStream* s, string k)
    {
        var e = ffmpeg.av_dict_get(s->metadata, k, null, 0);
        return e == null ? "" : System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)e->value) ?? "";
    }

    public static bool HasOurTag(string path)
    {
        FF.Init(); AVFormatContext* f = null;
        if (ffmpeg.avformat_open_input(&f, path, null, null) < 0) return false;
        try { var e = ffmpeg.av_dict_get(f->metadata, "comment", null, 0); return e != null && System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)e->value) == "Otkat"; }
        finally { ffmpeg.avformat_close_input(&f); }
    }

    public static ClipInfo Read(string path)
    {
        var f = Open(path);
        try
        {
            var c = new ClipInfo { Path = path, Duration = f->duration > 0 ? f->duration / 1e6 : 0 };
            var all = new List<ClipTrack>();
            for (int i = 0; i < f->nb_streams; i++)
            {
                var s = f->streams[i];
                if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO && c.VideoStream < 0)
                {
                    c.VideoStream = i; c.Width = s->codecpar->width; c.Height = s->codecpar->height;
                    c.Fps = s->avg_frame_rate.den > 0 ? ffmpeg.av_q2d(s->avg_frame_rate) : 60;
                    double tb = ffmpeg.av_q2d(s->time_base);
                    int n = ffmpeg.avformat_index_get_entries_count(s);
                    var k = new List<double>();
                    for (int j = 0; j < n; j++) { var e = ffmpeg.avformat_index_get_entry(s, j); if ((e->flags2_size30 & 1) != 0) k.Add(e->timestamp * tb); }
                    // индекс хранит время декодирования, оно раньше времени показа на постоянную величину
                    double t0 = n > 0 ? ffmpeg.avformat_index_get_entry(s, 0)->timestamp * tb : 0; for (int j = 0; j < k.Count; j++) k[j] -= t0;
                    c.Keys = k.ToArray();
                }
                else if (s->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                {
                    var n = Tag(s, "handler_name");
                    int kind = Array.IndexOf(Otkat.Tracks.Names, n);
                    all.Add(new ClipTrack(i, kind >= 0 ? n : "Звук", kind >= 0 ? (Track)kind : null));
                }
            }
            // «Всё вместе» нужна обычным плеерам; в редакторе она бы удвоила звук
            c.Tracks = all.Count > 1 && all.Any(t => t.Kind is not null and not Track.Mix) ? all.Where(t => t.Kind != Track.Mix).ToList() : all;
            return c;
        }
        finally { ffmpeg.avformat_close_input(&f); }
    }

    /// <summary>Ближайший опорный кадр слева: с него можно резать без потери качества.</summary>
    public double SnapStart(double t) { double r = 0; foreach (var k in Keys) { if (k <= t + 0.02) r = k; else break; } return r; }
}

public sealed unsafe class AudioReader : IDisposable
{
    sealed class T
    {
        public int Stream; public AVCodecContext* C; public SwrContext* S; public double Tb;
        public float[] Buf = new float[96000]; public int Len; // в отсчётах-парах
        public long End = -1;
        public void Append(float* p, int n)
        {
            if ((Len + n) * 2 > Buf.Length) Array.Resize(ref Buf, Math.Max(Buf.Length * 2, (Len + n) * 2));
            if (p == null) Array.Clear(Buf, Len * 2, n * 2);
            else new ReadOnlySpan<float>(p, n * 2).CopyTo(Buf.AsSpan(Len * 2));
            Len += n;
        }
    }
    AVFormatContext* _f; readonly T[] _t; AVPacket* _p; AVFrame* _fr; bool _eof; long _pos; float[] _tmp = new float[16384];
    public long Pos => _pos;

    public AudioReader(string path, IEnumerable<int> streams)
    {
        _f = ClipInfo.Open(path);
        var set = streams.ToList();
        for (int i = 0; i < _f->nb_streams; i++) _f->streams[i]->discard = set.Contains(i) ? AVDiscard.AVDISCARD_DEFAULT : AVDiscard.AVDISCARD_ALL;
        _t = new T[set.Count];
        for (int k = 0; k < set.Count; k++)
        {
            var s = _f->streams[set[k]];
            var codec = ffmpeg.avcodec_find_decoder(s->codecpar->codec_id);
            var c = ffmpeg.avcodec_alloc_context3(codec);
            FF.Check(ffmpeg.avcodec_parameters_to_context(c, s->codecpar), "audio par");
            c->pkt_timebase = s->time_base;
            FF.Check(ffmpeg.avcodec_open2(c, codec, null), "audio dec");
            AVChannelLayout o; ffmpeg.av_channel_layout_default(&o, 2);
            SwrContext* sw = null;
            FF.Check(ffmpeg.swr_alloc_set_opts2(&sw, &o, AVSampleFormat.AV_SAMPLE_FMT_FLT, 48000, &c->ch_layout, c->sample_fmt, c->sample_rate, 0, null), "swr");
            FF.Check(ffmpeg.swr_init(sw), "swr");
            _t[k] = new T { Stream = set[k], C = c, S = sw, Tb = ffmpeg.av_q2d(s->time_base) };
        }
        _p = ffmpeg.av_packet_alloc(); _fr = ffmpeg.av_frame_alloc();
    }

    public void Seek(double sec)
    {
        _pos = (long)(Math.Max(0, sec) * 48000);
        if (_t.Length == 0) return;
        ffmpeg.av_seek_frame(_f, _t[0].Stream, (long)(Math.Max(0, sec - 0.1) / _t[0].Tb), ffmpeg.AVSEEK_FLAG_BACKWARD);
        foreach (var t in _t) { ffmpeg.avcodec_flush_buffers(t.C); t.Len = 0; t.End = -1; }
        _eof = false;
    }

    bool Pump()
    {
        if (_eof) return false;
        int r = ffmpeg.av_read_frame(_f, _p);
        if (r < 0) { _eof = true; return false; }
        foreach (var t in _t)
        {
            if (t.Stream != _p->stream_index) continue;
            ffmpeg.avcodec_send_packet(t.C, _p);
            while (ffmpeg.avcodec_receive_frame(t.C, _fr) >= 0)
            {
                int cap = _fr->nb_samples * 48000 / Math.Max(8000, t.C->sample_rate) + 256;
                if (_tmp.Length < cap * 2) _tmp = new float[cap * 2];
                fixed (float* o = _tmp)
                {
                    byte* op = (byte*)o;
                    int n = ffmpeg.swr_convert(t.S, &op, cap, _fr->extended_data, _fr->nb_samples);
                    if (n <= 0) continue;
                    long at = _fr->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE ? t.End : (long)Math.Round(_fr->best_effort_timestamp * t.Tb * 48000);
                    if (t.End < 0) t.End = _pos;
                    if (at > t.End + 480) { t.Append(null, (int)Math.Min(at - t.End, 48000 * 60)); t.End = at; }
                    int skip = at < t.End - 480 || t.End == _pos && at < t.End ? (int)Math.Min(n, t.End - at) : 0;
                    if (skip < n) { t.Append(o + skip * 2, n - skip); t.End += n - skip; }
                }
            }
        }
        ffmpeg.av_packet_unref(_p);
        return true;
    }

    /// <summary>Читает frames отсчётов каждой дорожки; false — файл кончился.</summary>
    public bool Read(float[][] dst, int frames)
    {
        while (_t.Any(t => t.Len < frames) && Pump()) { }
        bool any = false;
        for (int k = 0; k < _t.Length; k++)
        {
            var t = _t[k]; int n = Math.Min(frames, t.Len);
            Array.Copy(t.Buf, 0, dst[k], 0, n * 2);
            if (n < frames) Array.Clear(dst[k], n * 2, (frames - n) * 2);
            if (n > 0) { any = true; Array.Copy(t.Buf, n * 2, t.Buf, 0, (t.Len - n) * 2); t.Len -= n; }
        }
        _pos += frames;
        return any;
    }

    public void Dispose()
    {
        if (_f == null) return;
        foreach (var t in _t) { var c = t.C; ffmpeg.avcodec_free_context(&c); var s = t.S; ffmpeg.swr_free(&s); }
        var p = _p; ffmpeg.av_packet_free(&p); var fr = _fr; ffmpeg.av_frame_free(&fr);
        var f = _f; ffmpeg.avformat_close_input(&f); _f = null;
    }
}

public sealed unsafe class VideoReader : IDisposable
{
    AVFormatContext* _f; AVCodecContext* _c; SwsContext* _sws; AVPacket* _p; AVFrame* _fr; readonly int _si; readonly double _tb; bool _drain;
    public readonly int W, H; public readonly double Fps;
    public double Time { get; private set; }

    AVFrame* _cpu; public bool Gpu;
    /// <summary>Отстали: пропускаем кадры, от которых не зависят другие.</summary>
    public bool Hurry { set => _c->skip_frame = value ? AVDiscard.AVDISCARD_NONREF : AVDiscard.AVDISCARD_DEFAULT; }

    public VideoReader(string path, int maxW, int maxH, int threads = 8, bool gpu = false)
    {
        _f = ClipInfo.Open(path);
        _si = ffmpeg.av_find_best_stream(_f, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
        FF.Check(_si, "В файле нет видео");
        for (int i = 0; i < _f->nb_streams; i++) if (i != _si) _f->streams[i]->discard = AVDiscard.AVDISCARD_ALL;
        var s = _f->streams[_si]; _tb = ffmpeg.av_q2d(s->time_base); Fps = s->avg_frame_rate.den > 0 ? ffmpeg.av_q2d(s->avg_frame_rate) : 60;
        var codec = ffmpeg.avcodec_find_decoder(s->codecpar->codec_id);
        if (gpu && s->codecpar->codec_id == AVCodecID.AV_CODEC_ID_AV1) { var native = ffmpeg.avcodec_find_decoder_by_name("av1"); if (native != null) codec = native; }
        if (codec == null) throw new InvalidOperationException("Формат видео не поддерживается");
        _c = ffmpeg.avcodec_alloc_context3(codec);
        FF.Check(ffmpeg.avcodec_parameters_to_context(_c, s->codecpar), "video par");
        _c->thread_count = threads;
        if (gpu)
        {
            AVBufferRef* hw = null;
            if (ffmpeg.av_hwdevice_ctx_create(&hw, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0) >= 0) { _c->hw_device_ctx = hw; _c->thread_count = 1; _c->extra_hw_frames = 4; Gpu = true; }
        }
        FF.Check(ffmpeg.avcodec_open2(_c, codec, null), "video dec");
        double k = Math.Min(1, Math.Min((double)maxW / _c->width, (double)maxH / _c->height));
        W = (int)(_c->width * k) & ~1; H = (int)(_c->height * k) & ~1;
        _p = ffmpeg.av_packet_alloc(); _fr = ffmpeg.av_frame_alloc();
    }

    public void Seek(double sec)
    {
        ffmpeg.av_seek_frame(_f, _si, (long)(Math.Max(0, sec) / _tb), ffmpeg.AVSEEK_FLAG_BACKWARD);
        ffmpeg.avcodec_flush_buffers(_c); _drain = false;
    }

    public bool Next()
    {
        while (true)
        {
            int r = ffmpeg.avcodec_receive_frame(_c, _fr);
            if (r >= 0) { Time = _fr->best_effort_timestamp * _tb; return true; }
            if (r != ffmpeg.AVERROR(ffmpeg.EAGAIN) || _drain) return false;
            while (true)
            {
                if (ffmpeg.av_read_frame(_f, _p) < 0) { ffmpeg.avcodec_send_packet(_c, null); _drain = true; break; }
                bool mine = _p->stream_index == _si;
                if (mine) ffmpeg.avcodec_send_packet(_c, _p);
                ffmpeg.av_packet_unref(_p);
                if (mine) break;
            }
        }
    }

    AVFrame* Cpu()
    {
        if ((AVPixelFormat)_fr->format != AVPixelFormat.AV_PIX_FMT_D3D11) return _fr;
        if (_cpu == null) _cpu = ffmpeg.av_frame_alloc(); else ffmpeg.av_frame_unref(_cpu);
        FF.Check(ffmpeg.av_hwframe_transfer_data(_cpu, _fr, 0), "gpu frame"); _cpu->color_range = _fr->color_range;
        return _cpu;
    }

    public void Convert(byte[] bgra)
    {
        var s = Cpu();
        _sws = ffmpeg.sws_getCachedContext(_sws, s->width, s->height, (AVPixelFormat)s->format, W, H, AVPixelFormat.AV_PIX_FMT_BGRA, 2, null, null, null);
        var co = ffmpeg.sws_getCoefficients(1); var t = new int_array4();
        for (uint i = 0; i < 4; i++) t[i] = co[i];
        ffmpeg.sws_setColorspaceDetails(_sws, t, s->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0, t, 1, 0, 1 << 16, 1 << 16);
        fixed (byte* d = bgra)
            ffmpeg.sws_scale(_sws, s->data, s->linesize, 0, s->height, new byte*[] { d, null, null, null }, new[] { W * 4, 0, 0, 0 });
    }

    public void Dispose()
    {
        if (_f == null) return;
        var c = _c; ffmpeg.avcodec_free_context(&c); if (_sws != null) ffmpeg.sws_freeContext(_sws); if (_cpu != null) { var q = _cpu; ffmpeg.av_frame_free(&q); }
        var p = _p; ffmpeg.av_packet_free(&p); var fr = _fr; ffmpeg.av_frame_free(&fr);
        var f = _f; ffmpeg.avformat_close_input(&f); _f = null;
    }
}

public static unsafe class Exporter
{
    /// <summary>Видео копируется без пережатия, звук сводится заново с выбранной громкостью.</summary>
    public static void Run(ClipInfo clip, string dst, double from, double to, (int Stream, string Name, float Gain)[] tracks, bool separate, Action<double> progress, CancellationToken ct)
    {
        AVFormatContext* fi = ClipInfo.Open(clip.Path), fo = null;
        var used = tracks.Where(t => t.Gain > 0.001f).ToArray();
        int outs = used.Length == 0 ? 0 : separate ? used.Length : 1;
        var enc = new AVCodecContext*[outs];
        AudioReader ar = null; AVPacket* p = ffmpeg.av_packet_alloc(), q = ffmpeg.av_packet_alloc(); AVFrame* fr = ffmpeg.av_frame_alloc();
        bool ok = false;
        try
        {
            from = clip.SnapStart(from);
            var vi = fi->streams[clip.VideoStream];
            for (int i = 0; i < fi->nb_streams; i++) if (i != clip.VideoStream) fi->streams[i]->discard = AVDiscard.AVDISCARD_ALL;
            FF.Check(ffmpeg.avformat_alloc_output_context2(&fo, null, "mp4", dst), "mp4");
            var vo = ffmpeg.avformat_new_stream(fo, null);
            FF.Check(ffmpeg.avcodec_parameters_copy(vo->codecpar, vi->codecpar), "par");
            vo->codecpar->codec_tag = vi->codecpar->codec_id == AVCodecID.AV_CODEC_ID_HEVC ? 0x31637668u : 0;
            vo->time_base = vi->time_base; vo->avg_frame_rate = vi->avg_frame_rate;
            var aac = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_AAC);
            for (int i = 0; i < outs; i++)
            {
                enc[i] = AudioEncoders.Open(aac, 320_000);
                var so = ffmpeg.avformat_new_stream(fo, null);
                FF.Check(ffmpeg.avcodec_parameters_from_context(so->codecpar, enc[i]), "apar");
                so->time_base = enc[i]->time_base;
                var name = separate ? used[i].Name : used.Length == 1 ? used[0].Name : "Всё вместе";
                ffmpeg.av_dict_set(&so->metadata, "handler_name", name, 0); ffmpeg.av_dict_set(&so->metadata, "title", name, 0);
                so->disposition = i == 0 ? ffmpeg.AV_DISPOSITION_DEFAULT : 0;
            }
            ffmpeg.av_dict_set(&fo->metadata, "comment", "Otkat", 0);
            FF.Check(ffmpeg.avio_open(&fo->pb, dst, ffmpeg.AVIO_FLAG_WRITE), "Не удалось создать файл");
            AVDictionary* o = null; ffmpeg.av_dict_set(&o, "movflags", "+faststart", 0);
            int hr = ffmpeg.avformat_write_header(fo, &o); ffmpeg.av_dict_free(&o); FF.Check(hr, "header");

            fr->nb_samples = 1024; fr->format = (int)AVSampleFormat.AV_SAMPLE_FMT_FLTP; fr->sample_rate = 48000;
            ffmpeg.av_channel_layout_default(&fr->ch_layout, 2); FF.Check(ffmpeg.av_frame_get_buffer(fr, 0), "frame");
            var bufs = used.Select(_ => new float[2048]).ToArray(); var mix = new float[2048];
            if (outs > 0) { ar = new AudioReader(clip.Path, used.Select(u => u.Stream)); ar.Seek(from); }
            double tb = ffmpeg.av_q2d(vi->time_base), len = to - from; long apos = 0;
            var fx = fo; var qx = q; var frx = fr;

            void Drain(int i)
            {
                while (ffmpeg.avcodec_receive_packet(enc[i], qx) >= 0)
                {
                    qx->stream_index = i + 1; ffmpeg.av_packet_rescale_ts(qx, enc[i]->time_base, fx->streams[i + 1]->time_base);
                    FF.Check(ffmpeg.av_interleaved_write_frame(fx, qx), "Ошибка записи на диск");
                }
            }
            void Audio(double until)
            {
                while (outs > 0 && apos / 48000.0 < Math.Min(until, len))
                {
                    ar.Read(bufs, 1024);
                    if (!separate)
                    {
                        Array.Clear(mix);
                        for (int k = 0; k < used.Length; k++) for (int i = 0; i < 2048; i++) mix[i] += bufs[k][i] * used[k].Gain;
                    }
                    for (int k = 0; k < outs; k++)
                    {
                        var src = separate ? bufs[k] : mix; float g = separate ? used[k].Gain : 1;
                        FF.Check(ffmpeg.av_frame_make_writable(frx), "frame");
                        float* l = (float*)frx->data[0], r = (float*)frx->data[1];
                        for (int i = 0; i < 1024; i++) { l[i] = AudioEncoders.Soft(src[i * 2] * g); r[i] = AudioEncoders.Soft(src[i * 2 + 1] * g); }
                        frx->pts = apos; FF.Check(ffmpeg.avcodec_send_frame(enc[k], frx), "aac"); Drain(k);
                    }
                    apos += 1024;
                }
            }

            ffmpeg.av_seek_frame(fi, clip.VideoStream, (long)Math.Round(from / tb), ffmpeg.AVSEEK_FLAG_BACKWARD);
            long shift = long.MinValue; int nn = 0;
            while (ffmpeg.av_read_frame(fi, p) >= 0)
            {
                ct.ThrowIfCancellationRequested();
                if (p->stream_index != clip.VideoStream) { ffmpeg.av_packet_unref(p); continue; }
                if (shift == long.MinValue) { shift = p->pts; from = shift * tb; len = to - from; ar?.Seek(from); } // звук ровно с первого кадра
                p->pts -= shift; p->dts -= shift;
                double t = p->dts * tb;
                if (t >= len) { ffmpeg.av_packet_unref(p); break; }
                Audio(t + 0.2);
                p->stream_index = 0; p->pos = -1;
                ffmpeg.av_packet_rescale_ts(p, vi->time_base, vo->time_base);
                FF.Check(ffmpeg.av_interleaved_write_frame(fo, p), "Ошибка записи на диск");
                if (++nn % 60 == 0) progress?.Invoke(Math.Clamp(t / len, 0, 1));
            }
            Audio(len);
            for (int k = 0; k < outs; k++) { ffmpeg.avcodec_send_frame(enc[k], null); Drain(k); }
            FF.Check(ffmpeg.av_write_trailer(fo), "trailer");
            progress?.Invoke(1); ok = true;
        }
        finally
        {
            ar?.Dispose();
            for (int i = 0; i < outs; i++) { var c = enc[i]; if (c != null) ffmpeg.avcodec_free_context(&c); }
            ffmpeg.av_packet_free(&p); ffmpeg.av_packet_free(&q); ffmpeg.av_frame_free(&fr);
            if (fo != null) { if (fo->pb != null) ffmpeg.avio_closep(&fo->pb); ffmpeg.avformat_free_context(fo); }
            ffmpeg.avformat_close_input(&fi);
            if (!ok) try { File.Delete(dst); } catch { }
        }
    }
}
