using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using ID3D11Device = Vortice.Direct3D11.ID3D11Device;
using ID3D11DeviceContext = Vortice.Direct3D11.ID3D11DeviceContext;
using ID3D11Texture2D = Vortice.Direct3D11.ID3D11Texture2D;

namespace Otkat;

/// <summary>Экран → видеокарта (растянуть, перевести в NV12) → NVENC. Кадры не покидают видеопамять.</summary>
public sealed unsafe class VideoPipeline
{
    const string Hlsl = @"
Texture2D src : register(t0); SamplerState lin : register(s0);
cbuffer C : register(b0) { float2 srcSize; float2 dstSize; };
struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; };
V vs(uint id : SV_VertexID) { V o; o.uv = float2((id << 1) & 2, id & 2); o.p = float4(o.uv * float2(2,-2) + float2(-1,1), 0, 1); return o; }
// Catmull-Rom: чётче обычного билинейного растягивания
float3 cubic(float2 uv) {
  if (abs(srcSize.x - dstSize.x) < 0.5 && abs(srcSize.y - dstSize.y) < 0.5) return src.SampleLevel(lin, uv, 0).rgb;
  float2 sp = uv * srcSize; float2 t1 = floor(sp - 0.5) + 0.5; float2 f = sp - t1;
  float2 w0 = f*(-0.5+f*(1.0-0.5*f)); float2 w1 = 1.0+f*f*(-2.5+1.5*f); float2 w2 = f*(0.5+f*(2.0-1.5*f)); float2 w3 = f*f*(-0.5+0.5*f);
  float2 w12 = w1+w2; float2 p0 = (t1-1)/srcSize; float2 p3 = (t1+2)/srcSize; float2 p12 = (t1+w2/w12)/srcSize;
  float3 r = 0;
  r += src.SampleLevel(lin,float2(p0.x,p0.y),0).rgb*w0.x*w0.y;  r += src.SampleLevel(lin,float2(p12.x,p0.y),0).rgb*w12.x*w0.y;  r += src.SampleLevel(lin,float2(p3.x,p0.y),0).rgb*w3.x*w0.y;
  r += src.SampleLevel(lin,float2(p0.x,p12.y),0).rgb*w0.x*w12.y; r += src.SampleLevel(lin,float2(p12.x,p12.y),0).rgb*w12.x*w12.y; r += src.SampleLevel(lin,float2(p3.x,p12.y),0).rgb*w3.x*w12.y;
  r += src.SampleLevel(lin,float2(p0.x,p3.y),0).rgb*w0.x*w3.y;  r += src.SampleLevel(lin,float2(p12.x,p3.y),0).rgb*w12.x*w3.y;  r += src.SampleLevel(lin,float2(p3.x,p3.y),0).rgb*w3.x*w3.y;
  return saturate(r);
}
float psY(V i) : SV_Target { float3 c = cubic(i.uv); return (16.0 + 219.0*dot(c, float3(0.2126,0.7152,0.0722)))/255.0; }
float2 psUV(V i) : SV_Target {
  float3 c = src.SampleLevel(lin, i.uv - float2(0.5/dstSize.x, 0), 0).rgb; float y = dot(c, float3(0.2126,0.7152,0.0722));
  return float2(128.0 + 224.0*(c.b-y)/1.8556, 128.0 + 224.0*(c.r-y)/1.5748)/255.0; }
float4 psCur(V i) : SV_Target { return src.SampleLevel(lin, i.uv, 0); }
";

    readonly Settings _s;
    readonly PacketHub _hub;
    readonly long _t0;
    public long Heartbeat;
    public long Encoded, Duplicated;
    public string Info = "";
    public Action Discontinuity;

    ID3D11Device _dev; ID3D11DeviceContext _ctx;
    IDXGIOutput1 _out; IDXGIOutputDuplication _dup;
    ID3D11Texture2D _clean, _canvas, _curTex;
    ID3D11ShaderResourceView _cleanSrv, _canvasSrv, _curSrv; ID3D11RenderTargetView _canvasRtv;
    ID3D11VertexShader _vs; ID3D11PixelShader _psY, _psUV, _psCur; ID3D11SamplerState _samp; ID3D11Buffer _cb; ID3D11BlendState _blend;
    readonly Dictionary<IntPtr, (ID3D11RenderTargetView Y, ID3D11RenderTargetView UV)> _rtv = new();
    int _sw, _sh, _w, _h, _curX, _curY, _curW, _curH; bool _curVis, _held, _have;
    AVBufferRef* _hwdev, _hwframes; AVCodecContext* _enc; AVPacket* _pkt;
    byte[] _shape = Array.Empty<byte>();
    long _nextDup, _firstTry; int _dupErr;

    public VideoPipeline(Settings s, PacketHub hub, long t0) { _s = s; _hub = hub; _t0 = t0; }

    /// <summary>Работает, пока не попросят остановиться; на серьёзном сбое бросает исключение, движок запускает заново.</summary>
    public void Run(CancellationToken stop, ref long frameNo)
    {
        try
        {
            OpenDevice();
            while (!stop.IsCancellationRequested && !_have) { Heartbeat = Clock.Now; Grab(); if (!_have) Thread.Sleep(20); }
            if (stop.IsCancellationRequested) return;
            OpenEncoder();
            using var timer = new PreciseTimer();
            int fps = _s.Fps;
            long n = Math.Max(frameNo, (Clock.Now - _t0) * fps / 10_000_000 + 1);
            while (!stop.IsCancellationRequested)
            {
                long now = Clock.Now;
                Heartbeat = now;
                long due = _t0 + n * 10_000_000 / fps;
                if (now < due) { timer.Wait(due - now); now = Clock.Now; }
                long behind = (now - due) * fps / 10_000_000;
                if (behind > fps * 3) { Log.Info($"видео: разрыв {behind} кадров (сон или зависание)"); Discontinuity?.Invoke(); n += behind; continue; }
                Grab();
                // если отстали, повторяем кадр: частота в файле остаётся ровной, звук не уезжает
                for (long i = 0; i <= behind; i++) { Encode(n++, i == 0); if (i > 0) Duplicated++; }
                frameNo = n;
            }
        }
        finally { Close(); }
    }

    void OpenDevice()
    {
        using var fac = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        string want = string.IsNullOrEmpty(_s.Monitor) ? System.Windows.Forms.Screen.PrimaryScreen.DeviceName : _s.Monitor;
        IDXGIAdapter1 ad = null;
        for (int pass = 0; pass < 2 && _out == null; pass++)
            for (uint a = 0; _out == null && fac.EnumAdapters1(a, out ad).Success; a++)
            {
                for (uint o = 0; ad.EnumOutputs(o, out var op).Success; o++)
                {
                    if (pass == 1 || op.Description.DeviceName == want) { _out = op.QueryInterface<IDXGIOutput1>(); op.Dispose(); break; }
                    op.Dispose();
                }
                if (_out == null) ad.Dispose();
            }
        if (_out == null) throw new InvalidOperationException("Монитор не найден");
        var gpu = ad.Description1.Description;
        D3D11.D3D11CreateDevice(ad, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out _dev, out _ctx).CheckError();
        ad.Dispose();
        using (var mt = _dev.QueryInterface<ID3D11Multithread>()) mt.SetMultithreadProtected(true);
        // иначе при загрузке видеокарты игрой на 100% запись начнёт терять кадры
        try { using var dx = _dev.QueryInterface<IDXGIDevice>(); dx.GPUThreadPriority = 7; } catch { }
        try { Win.D3DKMTSetProcessSchedulingPriorityClass(System.Diagnostics.Process.GetCurrentProcess().Handle, 4); } catch { }

        _vs = _dev.CreateVertexShader(Comp("vs", "vs_5_0")); _psY = _dev.CreatePixelShader(Comp("psY", "ps_5_0"));
        _psUV = _dev.CreatePixelShader(Comp("psUV", "ps_5_0")); _psCur = _dev.CreatePixelShader(Comp("psCur", "ps_5_0"));
        _samp = _dev.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
        _cb = _dev.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer));
        _blend = _dev.CreateBlendState(BlendDescription.NonPremultiplied);
        Info = gpu;
    }

    static byte[] Comp(string entry, string profile) => Compiler.Compile(Hlsl, entry, "otkat.hlsl", profile).ToArray();

    void DropDup()
    {
        if (_dup == null) return;
        if (_held) { try { _dup.ReleaseFrame(); } catch { } _held = false; }
        _dup.Dispose(); _dup = null;
    }

    /// <summary>Берёт свежий кадр экрана. Смена разрешения или вход в игру просто пересоздают захват.</summary>
    void Grab()
    {
        if (_dup == null)
        {
            if (Clock.Now < _nextDup) return;
            _nextDup = Clock.Now + 1_000_000;
            try { _dup = _out.DuplicateOutput(_dev); }
            catch (SharpGen.Runtime.SharpGenException e)
            {
                if (_dev.DeviceRemovedReason.Failure) throw;
                if (_dupErr != e.HResult) { _dupErr = e.HResult; Log.Info($"видео: экран пока недоступен (0x{e.HResult:X8})"); }
                if (e.HResult != unchecked((int)0x887A0026) && e.HResult != unchecked((int)0x80070005) && e.HResult != unchecked((int)0x887A0022)) throw;
                return;
            }
        }
        if (_held) { _dup.ReleaseFrame(); _held = false; }
        var r = _dup.AcquireNextFrame(0, out var fi, out var res);
        if (r.Failure)
        {
            if (r.Code == unchecked((int)0x887A0027)) return; // нового кадра нет
            if (_dev.DeviceRemovedReason.Failure) throw new InvalidOperationException("Видеодрайвер перезапустился");
            Log.Info($"видео: захват пересоздаётся (0x{r.Code:X8})");
            DropDup(); _nextDup = 0;
            return;
        }
        _held = true;
        using (res)
        {
            if (fi.LastMouseUpdateTime != 0) { _curVis = fi.PointerPosition.Visible; _curX = fi.PointerPosition.Position.X; _curY = fi.PointerPosition.Position.Y; }
            if (fi.PointerShapeBufferSize > 0) LoadCursor(fi.PointerShapeBufferSize);
            if (_firstTry == 0) _firstTry = Clock.Now;
            // до первого обновления экрана Windows отдаёт чёрную картинку: ждём настоящую до полсекунды
            if (fi.LastPresentTime != 0 || !_have && Clock.Now - _firstTry > 5_000_000)
            {
                using var tex = res.QueryInterface<ID3D11Texture2D>();
                var d = tex.Description;
                if (_clean == null || d.Width != _sw || d.Height != _sh) MakeCanvas(d);
                _ctx.CopyResource(_clean, tex);
                _have = true;
            }
        }
    }

    void MakeCanvas(Texture2DDescription d)
    {
        _cleanSrv?.Dispose(); _clean?.Dispose(); _canvasSrv?.Dispose(); _canvasRtv?.Dispose(); _canvas?.Dispose();
        _sw = (int)d.Width; _sh = (int)d.Height;
        var td = new Texture2DDescription(d.Format, d.Width, d.Height, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget);
        _clean = _dev.CreateTexture2D(td); _canvas = _dev.CreateTexture2D(td);
        _cleanSrv = _dev.CreateShaderResourceView(_clean); _canvasSrv = _dev.CreateShaderResourceView(_canvas); _canvasRtv = _dev.CreateRenderTargetView(_canvas);
        Log.Info($"видео: экран {_sw}x{_sh} {d.Format}");
        if (_enc != null) UpdateCb();
    }

    void UpdateCb() { var c = new float[] { _sw, _sh, _w, _h }; _ctx.UpdateSubresource(c, _cb); }

    void LoadCursor(uint size)
    {
        if (_shape.Length < size) _shape = new byte[size];
        OutduplPointerShapeInfo si;
        fixed (byte* p = _shape) if (_dup.GetFramePointerShape(size, (IntPtr)p, out _, out si).Failure) return;
        int w = (int)si.Width, h = (int)si.Height, pitch = (int)si.Pitch; bool mono = (int)si.Type == 1, masked = (int)si.Type == 4;
        if (mono) h /= 2;
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (mono)
                {
                    int bit = 0x80 >> (x & 7);
                    bool and = (_shape[y * pitch + x / 8] & bit) != 0, xor = (_shape[(y + h) * pitch + x / 8] & bit) != 0;
                    px[y * w + x] = and ? (xor ? 0xFF808080 : 0u) : (xor ? 0xFFFFFFFF : 0xFF000000);
                }
                else
                {
                    uint c = BitConverter.ToUInt32(_shape, y * pitch + x * 4);
                    if (masked) c = (c >> 24) == 0 ? c | 0xFF000000 : (c & 0xFFFFFF) == 0 ? 0u : 0xFF808080;
                    px[y * w + x] = c;
                }
        _curSrv?.Dispose(); _curTex?.Dispose();
        fixed (uint* p = px)
            _curTex = _dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource), new[] { new SubresourceData((IntPtr)p, (uint)w * 4) });
        _curSrv = _dev.CreateShaderResourceView(_curTex); _curW = w; _curH = h;
    }

    void OpenEncoder()
    {
        _w = (_s.OutWidth > 0 ? _s.OutWidth : _sw) & ~1; _h = (_s.OutHeight > 0 ? _s.OutHeight : _sh) & ~1;
        UpdateCb();
        _hwdev = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
        var hd = (AVHWDeviceContext*)_hwdev->data;
        var d3 = (AVD3D11VADeviceContext*)hd->hwctx;
        Marshal.AddRef(_dev.NativePointer);
        d3->device = (FFmpeg.AutoGen.ID3D11Device*)_dev.NativePointer;
        FF.Check(ffmpeg.av_hwdevice_ctx_init(_hwdev), "d3d11 device");
        _hwframes = ffmpeg.av_hwframe_ctx_alloc(_hwdev);
        var fc = (AVHWFramesContext*)_hwframes->data;
        fc->format = AVPixelFormat.AV_PIX_FMT_D3D11; fc->sw_format = AVPixelFormat.AV_PIX_FMT_NV12; fc->width = _w; fc->height = _h;
        ((AVD3D11VAFramesContext*)fc->hwctx)->BindFlags = (uint)BindFlags.RenderTarget;
        FF.Check(ffmpeg.av_hwframe_ctx_init(_hwframes), "d3d11 frames");

        var codec = ffmpeg.avcodec_find_encoder_by_name(_s.Codec + "_nvenc");
        if (codec == null) throw new InvalidOperationException("NVENC не найден");
        var c = _enc = ffmpeg.avcodec_alloc_context3(codec);
        c->width = _w; c->height = _h;
        c->time_base = new AVRational { num = 1, den = _s.Fps }; c->framerate = new AVRational { num = _s.Fps, den = 1 };
        c->pix_fmt = AVPixelFormat.AV_PIX_FMT_D3D11; c->sw_pix_fmt = AVPixelFormat.AV_PIX_FMT_NV12;
        c->hw_frames_ctx = ffmpeg.av_buffer_ref(_hwframes);
        c->gop_size = _s.Fps / 2; c->max_b_frames = 3;
        c->bit_rate = 0; c->rc_max_rate = _s.MaxRate; c->rc_buffer_size = (int)Math.Min(int.MaxValue, _s.MaxRate * 2);
        c->color_range = AVColorRange.AVCOL_RANGE_MPEG; c->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        c->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709; c->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
        c->chroma_sample_location = AVChromaLocation.AVCHROMA_LOC_LEFT;
        c->sample_aspect_ratio = new AVRational { num = 1, den = 1 };
        c->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        void O(string k, string v) { int r = ffmpeg.av_opt_set(c->priv_data, k, v, 0); if (r < 0) Log.Info($"nvenc: параметр {k}={v} не принят: {FF.Err(r)}"); }
        O("preset", _s.Fps > 60 ? "p4" : "p5"); O("tune", "hq"); O("rc", "vbr"); O("cq", _s.Cq.ToString());
        O("spatial-aq", "1"); O("aq-strength", "8"); O("b_ref_mode", "middle");
        O("profile", _s.Codec == "h264" ? "high" : "main");
        FF.Check(ffmpeg.avcodec_open2(c, codec, null), "Не удалось запустить NVENC");
        _hub.SetStream(0, c);
        _pkt = ffmpeg.av_packet_alloc();
        Info += $", {_w}x{_h}@{_s.Fps} {_s.Codec}";
        Log.Info("видео: запись " + Info);
    }

    void Encode(long n, bool redraw)
    {
        var f = ffmpeg.av_frame_alloc();
        try
        {
            FF.Check(ffmpeg.av_hwframe_get_buffer(_hwframes, f, 0), "hw frame");
            Draw((IntPtr)f->data[0], redraw);
            f->pts = n;
            f->colorspace = AVColorSpace.AVCOL_SPC_BT709; f->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            f->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709; f->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            FF.Check(ffmpeg.avcodec_send_frame(_enc, f), "NVENC");
            Encoded++;
        }
        finally { ffmpeg.av_frame_free(&f); }
        while (true)
        {
            int r = ffmpeg.avcodec_receive_packet(_enc, _pkt);
            if (r == ffmpeg.AVERROR(ffmpeg.EAGAIN) || r == ffmpeg.AVERROR_EOF) break;
            FF.Check(r, "NVENC");
            _hub.Push(0, _pkt);
        }
    }

    void Draw(IntPtr texPtr, bool redraw)
    {
        if (!_rtv.TryGetValue(texPtr, out var v))
        {
            Marshal.AddRef(texPtr);
            using var t = new ID3D11Texture2D(texPtr);
            v.Y = _dev.CreateRenderTargetView(t, new RenderTargetViewDescription(t, RenderTargetViewDimension.Texture2D, Format.R8_UNorm));
            v.UV = _dev.CreateRenderTargetView(t, new RenderTargetViewDescription(t, RenderTargetViewDimension.Texture2D, Format.R8G8_UNorm));
            _rtv[texPtr] = v;
        }
        _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _ctx.VSSetShader(_vs); _ctx.PSSetSampler(0, _samp); _ctx.PSSetConstantBuffer(0, _cb);
        bool cur = _curVis && _curSrv != null;
        if (cur && redraw)
        {
            _ctx.PSUnsetShaderResource(0);
            _ctx.CopyResource(_canvas, _clean);
            _ctx.OMSetRenderTargets(_canvasRtv); _ctx.OMSetBlendState(_blend);
            _ctx.RSSetViewport(new Viewport(_curX, _curY, _curW, _curH));
            _ctx.PSSetShader(_psCur); _ctx.PSSetShaderResource(0, _curSrv); _ctx.Draw(3, 0);
            _ctx.OMSetBlendState(null);
        }
        _ctx.OMSetRenderTargets(v.Y);
        _ctx.PSSetShaderResource(0, cur ? _canvasSrv : _cleanSrv);
        _ctx.RSSetViewport(new Viewport(0, 0, _w, _h)); _ctx.PSSetShader(_psY); _ctx.Draw(3, 0);
        _ctx.OMSetRenderTargets(v.UV);
        _ctx.RSSetViewport(new Viewport(0, 0, _w / 2, _h / 2)); _ctx.PSSetShader(_psUV); _ctx.Draw(3, 0);
        _ctx.UnsetRenderTargets(); _ctx.PSUnsetShaderResource(0);
    }

    void Close()
    {
        try { DropDup(); } catch { }
        if (_enc != null) { var c = _enc; ffmpeg.avcodec_free_context(&c); _enc = null; }
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        foreach (var v in _rtv.Values) { v.Y.Dispose(); v.UV.Dispose(); }
        _rtv.Clear();
        if (_hwframes != null) { var b = _hwframes; ffmpeg.av_buffer_unref(&b); _hwframes = null; }
        if (_hwdev != null) { var b = _hwdev; ffmpeg.av_buffer_unref(&b); _hwdev = null; }
        foreach (var d in new IDisposable[] { _cleanSrv, _clean, _canvasSrv, _canvasRtv, _canvas, _curSrv, _curTex, _vs, _psY, _psUV, _psCur, _samp, _cb, _blend, _out, _ctx, _dev }) d?.Dispose();
    }
}
