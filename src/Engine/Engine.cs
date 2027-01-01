using System.IO;

namespace Otkat;

/// <summary>Держит захват живым: любой сбой видео или звука лечится перезапуском, буфер при этом сохраняется.</summary>
public sealed class CaptureEngine
{
    readonly Settings _s;
    public readonly PacketHub Hub = new();
    readonly long _t0 = Clock.Now;
    readonly CancellationTokenSource _stop = new();
    readonly TrackBuffer[] _tracks = Enumerable.Range(0, Tracks.Count).Select(_ => new TrackBuffer()).ToArray();
    Thread _v, _a, _r;
    AudioRouter _router;
    VideoPipeline _pipe;
    long _frameNo;
    public string LastError { get; private set; }
    public int Restarts { get; private set; }
    public event Action Discontinuity;

    public CaptureEngine(Settings s) { _s = s; FF.Init(); SetLength(s.ReplaySeconds); }
    public void SetMic(bool on, double gain) { _s.MicEnabled = on; _s.MicGain = gain; }
    public void SetLength(int seconds) => Hub.KeepTicks = (seconds + 1) * 10_000_000L;

    public float Level(Track t) => _tracks[(int)t].Peak;
    public (string Name, Track Kind)[] ActiveApps => _router?.Active ?? Array.Empty<(string, Track)>();
    public uint GamePid(uint foreground, Dictionary<uint, (uint Parent, string Name)> ps)
    {
        var r = _router; if (r == null) return 0;
        return r.GamePid != 0 && ps.ContainsKey(r.GamePid) ? r.GamePid : r.Classify(foreground, ps) == Track.Game ? foreground : 0;
    }
    public long Jumps => _router?.Jumps ?? 0;
    public long Duplicated => _pipe?.Duplicated ?? 0;
    public long Encoded => _pipe?.Encoded ?? 0;
    public string Info => _pipe?.Info ?? "";
    public long Heartbeat => _pipe?.Heartbeat ?? 0;

    public void Start()
    {
        _router = new AudioRouter(_s, _tracks, _t0);
        _v = Run("video", ThreadPriority.Highest, () =>
        {
            _pipe = new VideoPipeline(_s, Hub, _t0) { Discontinuity = Gap };
            _pipe.Run(_stop.Token, ref _frameNo);
        });
        _a = Run("audio", ThreadPriority.AboveNormal, AudioLoop);
        _r = Run("router", ThreadPriority.Normal, () => { while (!_stop.IsCancellationRequested) { _router.Poll(); _stop.Token.WaitHandle.WaitOne(1000); } });
    }

    void Gap() { Hub.Clear(); ThreadPool.QueueUserWorkItem(_ => Discontinuity?.Invoke()); }

    Thread Run(string name, ThreadPriority pr, Action body)
    {
        var t = new Thread(() =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try { body(); LastError = null; }
                catch (Exception e)
                {
                    LastError = e.Message; Restarts++;
                    Log.Error(name, e);
                    _stop.Token.WaitHandle.WaitOne(700);
                }
            }
        }) { IsBackground = true, Name = name, Priority = pr };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        return t;
    }

    long _pos = -1;
    void AudioLoop()
    {
        var enc = new AudioEncoders(Hub);
        var buf = new float[2048]; var mix = new float[2048];
        try
        {
            void Jump() { _pos = (long)((Clock.Now - _t0) * 0.0048) / 1024 * 1024; foreach (var t in _tracks) t.Reset(_pos); }
            if (_pos < 0) Jump();
            while (!_stop.IsCancellationRequested)
            {
                long ready = (long)((Clock.Now - _t0) * 0.0048) - 14400; // запас 300 мс, чтобы все источники успели
                if (ready - _pos > 48000 * 3) { Jump(); continue; }
                while (ready >= _pos + 1024)
                {
                    Array.Clear(mix);
                    for (int t = 1; t < Tracks.Count; t++)
                    {
                        _tracks[t].Read(buf, 1024);
                        for (int i = 0; i < 2048; i++) { mix[i] += buf[i]; buf[i] = Math.Clamp(buf[i], -1f, 1f); }
                        enc.Encode(t, buf, _pos);
                    }
                    for (int i = 0; i < 2048; i++) mix[i] = AudioEncoders.Soft(mix[i]);
                    enc.Encode(0, mix, _pos);
                    _pos += 1024;
                }
                Thread.Sleep(10);
            }
        }
        finally { enc.Dispose(); }
    }

    public void Stop()
    {
        _stop.Cancel();
        _v?.Join(3000); _a?.Join(3000); _r?.Join(3000);
        _router?.Stop();
        Hub.Clear();
    }

    /// <summary>Сохраняет последние секунды. Захват при этом не прерывается.</summary>
    public double SaveReplay(string path, int seconds)
    {
        // звук отстаёт от видео на 300 мс: ждём, чтобы конец отката не остался немым
        Thread.Sleep(450);
        var snap = Hub.Snapshot((long)(seconds * 1e7) + 4_500_000, out long start) ?? throw new InvalidOperationException("Буфер ещё пуст");
        double len = (snap[0].Max(p => p.T) - start) / 1e7;
        try { Mp4Writer.WriteSnapshot(path, Hub, snap, start); }
        catch { try { File.Delete(path); } catch { } throw; }
        return len;
    }
}
