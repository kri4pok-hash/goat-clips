using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Otkat;

/// <summary>Просмотр клипа с живым микшером: громкость дорожек меняется прямо во время игры.</summary>
public sealed class ClipPlayer : IDisposable, IWaveProvider
{
    readonly ClipInfo _clip; readonly VideoReader _v; readonly AudioReader _a; readonly object _al = new();
    readonly float[][] _bufs; readonly Thread _t; readonly AutoResetEvent _wake = new(false);
    WasapiOut _out; volatile bool _playing, _quit; double _seek = 0; readonly object _sl = new();
    long _readEnd; long _readAt; const double Latency = 0.07;
    public readonly float[] Gains, Levels;
    public double End;
    public double Position { get; private set; }
    public bool Playing => _playing;
    public int W => _v.W; public int H => _v.H;
    /// <summary>Кадр готов (вызывается из рабочего потока; массив нужно скопировать сразу).</summary>
    public event Action<byte[]> Frame;
    public event Action Stopped;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    public ClipPlayer(ClipInfo clip, int maxW, int maxH)
    {
        _clip = clip; End = clip.Duration;
        _v = new VideoReader(clip.Path, maxW, maxH, 8, true);
        _a = new AudioReader(clip.Path, clip.Tracks.Select(t => t.Stream));
        _bufs = clip.Tracks.Select(_ => new float[9600]).ToArray();
        Gains = clip.Tracks.Select(_ => 1f).ToArray();
        Levels = new float[Gains.Length];
        _t = new Thread(Loop) { IsBackground = true, Name = "player" };
        _t.Start();
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        var dst = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(buffer.AsSpan(offset, count));
        dst.Clear();
        int frames = count / 8, done = 0;
        lock (_al)
        {
            while (done < frames)
            {
                int n = Math.Min(4800, frames - done);
                _a.Read(_bufs, n);
                for (int k = 0; k < _bufs.Length; k++) { float g = Gains[k], m = 0; if (g > 0) for (int i = 0; i < n * 2; i++) { float x = _bufs[k][i] * g; dst[done * 2 + i] += x; m = Math.Max(m, Math.Abs(x)); } Levels[k] = m; }
                done += n;
            }
            for (int i = 0; i < dst.Length; i++) dst[i] = AudioEncoders.Soft(dst[i]);
            _readEnd = _a.Pos; _readAt = Clock.Now;
        }
        return count;
    }

    double Now { get { lock (_al) return _readEnd / 48000.0 - Latency + Math.Min(0.1, (Clock.Now - _readAt) / 1e7); } }

    public void Seek(double t) { lock (_sl) _seek = Math.Clamp(t, 0, Math.Max(0, _clip.Duration - 0.02)); _wake.Set(); }
    public void Play()
    {
        if (_playing) return;
        if (Position >= End - 0.05) Position = 0;
        lock (_sl) if (_seek < 0) _seek = Position;
        _playing = true; _wake.Set();
    }
    public void Pause() { _playing = false; _wake.Set(); }

    void StopAudio() { var o = _out; _out = null; if (o != null) try { o.Stop(); o.Dispose(); } catch { } }
    void StartAudio()
    {
        try { _out = new WasapiOut(AudioClientShareMode.Shared, true, 60); _out.Init(this); _out.Play(); }
        catch (Exception e) { Log.Error("player audio", e); _out = null; }
    }

    void Loop()
    {
        var px = new byte[_v.W * _v.H * 4]; bool have = false; double shown = -1; var sw = Stopwatch.StartNew(); double silentBase = 0;
        void Show() { _v.Convert(px); Frame?.Invoke(px); shown = _v.Time; }
        try
        {
            while (!_quit)
            {
                double s; lock (_sl) { s = _seek; _seek = -1; }
                if (s >= 0)
                {
                    StopAudio();
                    _v.Hurry = false;                     _v.Seek(s); have = false;
                    while (!_quit && _v.Next()) { have = true; if (_v.Time >= s - 0.5 / _v.Fps) break; lock (_sl) if (_seek >= 0) break; }
                    lock (_sl) if (_seek >= 0) continue;
                    if (have) Show();
                    Position = s;
                    lock (_al) { _a.Seek(s); _readEnd = (long)(s * 48000); _readAt = Clock.Now; }
                    silentBase = s; sw.Restart();
                    if (_playing) StartAudio();
                    have = false;
                }
                if (!_playing)
                {
                    if (_out != null) { StopAudio(); lock (_sl) if (_seek < 0) _seek = Position; continue; }
                    _wake.WaitOne(200); continue;
                }
                if (!have && !_v.Next()) { Finish(); continue; }
                have = true;
                double now = _out != null ? Now : silentBase + sw.Elapsed.TotalSeconds;
                Position = Math.Max(0, now);
                if (now >= End) { Finish(); continue; }
                double wait = _v.Time - now;
                _v.Hurry = wait < -0.15;
                if (wait > 0.002) { _wake.WaitOne((int)Math.Clamp(wait * 1000, 1, 15)); continue; }
                // 120 к/с показываем как 60: глазу в окне просмотра этого хватает, процессору легче
                if (wait > -0.08 && _v.Time - shown >= 0.0155) Show();
                have = false;
            }
        }
        catch (Exception e) { Log.Error("player", e); }
        finally { StopAudio(); _v.Dispose(); lock (_al) _a.Dispose(); }
    }

    void Finish() { _playing = false; StopAudio(); Position = Math.Min(End, _clip.Duration); Stopped?.Invoke(); }

    public void Dispose() { _quit = true; _playing = false; _wake.Set(); _t.Join(2000); }
}
