using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Z8Wall.Services;

/// <summary>
/// Native desktop video surface. Media Foundation decodes the MP4 into a D3D11
/// dynamic texture which is drawn by a full-screen shader into a DXGI flip-model
/// swap chain on a layered child of Explorer's desktop window. Windows 11's raised
/// desktop only composites layered Progman children that present through DXGI.
/// </summary>
public sealed unsafe class DxgiVideoSurface : IDisposable
{
    private const string WindowClassName = "Z8WallDesktopSurface";

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_VISIBLE = 0x10000000;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const uint LWA_ALPHA = 0x00000002;

    private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    private const uint MF_SOURCE_READERF_ERROR = 0x1;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x2;
    private const uint MF_VERSION = 0x00020070;

    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const uint D3D11_SDK_VERSION = 7;
    private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    private const uint D3D11_USAGE_DYNAMIC = 2;
    private const uint D3D11_BIND_SHADER_RESOURCE = 0x8;
    private const uint D3D11_BIND_CONSTANT_BUFFER = 0x4;
    private const uint D3D11_CPU_ACCESS_WRITE = 0x10000;
    private const uint D3D11_MAP_WRITE_DISCARD = 4;
    private const uint D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST = 4;
    private const uint D3D11_FILTER_MIN_MAG_MIP_LINEAR = 0x15;
    private const uint D3D11_TEXTURE_ADDRESS_CLAMP = 1;
    private const uint D3D11_COMPARISON_ALWAYS = 1;

    private static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private static readonly Guid IID_IMF2DBuffer = new("7dc9d5f9-9ed9-44ec-9bbf-0600bb589f0b");
    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

    private const string VsSource = @"
cbuffer Params : register(b0) { float4 uvRect; };
struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
VSOut main(uint vid : SV_VertexID) {
    float2 p = float2((vid == 1) ? 2.0 : 0.0, (vid == 2) ? 2.0 : 0.0);
    VSOut o;
    o.pos = float4(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    o.uv = uvRect.xy + p * uvRect.zw;
    return o;
}";

    private const string PsSource = @"
Texture2D tex : register(t0);
SamplerState smp : register(s0);
struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
float4 main(VSOut i) : SV_TARGET { return float4(tex.Sample(smp, i.uv).rgb, 1.0); }";

    // ---------------------------------------------------------------- Win32
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string? lpszClassName;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WNDCLASSW wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string? moduleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint flags);

    private static readonly object ClassGate = new();
    private static bool _classRegistered;
    private static readonly WndProcDelegate StaticWndProc = WindowProc;

    private static void EnsureWindowClass()
    {
        lock (ClassGate)
        {
            if (_classRegistered) return;
            var wc = new WNDCLASSW
            {
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProc),
                hInstance = GetModuleHandleW(null),
                lpszClassName = WindowClassName,
                hbrBackground = new IntPtr(6)
            };
            var atom = RegisterClassW(ref wc);
            if (atom == 0)
            {
                var err = Marshal.GetLastWin32Error();
                if (err != 1410) throw new Win32Exception(err, "Could not register desktop surface window class.");
            }
            _classRegistered = true;
        }
    }

    private static IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == 0x0014) return new IntPtr(1); // WM_ERASEBKGND: DXGI paints every frame.
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    // ---------------------------------------------------------------- D3D11 / DXGI / D3DCompiler
    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_RATIONAL { public uint Num, Den; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_MODE_DESC
    {
        public uint Width, Height;
        public DXGI_RATIONAL RefreshRate;
        public uint Format, ScanlineOrdering, Scaling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SAMPLE_DESC { public uint Count, Quality; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_SWAP_CHAIN_DESC
    {
        public DXGI_MODE_DESC BufferDesc;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint BufferUsage;
        public uint BufferCount;
        public IntPtr OutputWindow;
        public int Windowed;
        public uint SwapEffect;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public uint Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_SAMPLER_DESC
    {
        public uint Filter, AddressU, AddressV, AddressW;
        public float MipLODBias;
        public uint MaxAnisotropy, ComparisonFunc;
        public float BorderR, BorderG, BorderB, BorderA, MinLOD, MaxLOD;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_BUFFER_DESC
    {
        public uint ByteWidth, Usage, BindFlags, CPUAccessFlags, MiscFlags, StructureByteStride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_MAPPED_SUBRESOURCE { public IntPtr pData; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11_VIEWPORT { public float X, Y, W, H, MinDepth, MaxDepth; }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDeviceAndSwapChain(IntPtr adapter, uint driverType, IntPtr software, uint flags,
        IntPtr* featureLevels, uint numFeatureLevels, uint sdkVersion, ref DXGI_SWAP_CHAIN_DESC desc,
        out IntPtr swapChain, out IntPtr device, out uint featureLevel, out IntPtr context);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte* src, nuint size, string name, IntPtr defines, IntPtr include,
        string entry, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    // ---------------------------------------------------------------- Media Foundation
    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public long hVal;
        public long hVal2;
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    private static extern int MFCreateAttributes(out IntPtr attrs, uint size);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateMediaType(out IntPtr mediaType);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attrs, out IntPtr reader);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    // ---------------------------------------------------------------- state
    private IntPtr _hwnd;
    private IntPtr _device;
    private IntPtr _context;
    private IntPtr _swapChain;
    private IntPtr _rtv;
    private IntPtr _vertexShader;
    private IntPtr _pixelShader;
    private IntPtr _sampler;
    private IntPtr _constantBuffer;

    private IntPtr _frameTexture;
    private IntPtr _frameSrv;

    private int _bufferW;
    private int _bufferH;
    private int _videoW;
    private int _videoH;
    private int _videoStride;
    private float _u0, _v0 = 1f, _su = 1f, _sv = 1f;

    private readonly string _path;
    private Thread? _thread;
    private readonly ManualResetEventSlim _readyEvent = new(false);
    private readonly ManualResetEventSlim _goEvent = new(false);
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private readonly WaitHandle[] _waitHandles;

    private volatile bool _stop;
    private volatile bool _wantPlaying = true;
    private volatile bool _loop;
    private volatile bool _atEnd;
    private volatile bool _restart;
    private volatile bool _resizePending;
    private int _pendingW;
    private int _pendingH;

    private volatile string? _initError;
    private volatile string? _faultMessage;
    private bool _disposed;

    public IntPtr Handle => _hwnd;
    public bool IsFaulted => _faultMessage is not null;
    public string? FaultMessage => _faultMessage;
    public event Action? Ended;

    public DxgiVideoSurface(string path, int width, int height, bool loop)
    {
        _path = path;
        _loop = loop;
        width = Math.Max(2, width);
        height = Math.Max(2, height);
        _pendingW = width;
        _pendingH = height;
        _waitHandles = new WaitHandle[] { _stopEvent.WaitHandle, _wake };

        try
        {
            _hwnd = CreateHostWindow(width, height);
            CreateDeviceAndSwapChain(width, height);
            CreatePipelineResources();

            _thread = new Thread(RenderThreadMain)
            {
                IsBackground = true,
                Name = "Z8Wall Desktop Renderer"
            };
            _thread.Start();

            if (!_readyEvent.Wait(8000))
                throw new TimeoutException("The desktop video decoder did not start in time.");
            if (!string.IsNullOrEmpty(_initError))
                throw new InvalidOperationException(_initError);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static IntPtr CreateHostWindow(int width, int height)
    {
        EnsureWindowClass();
        var hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            WindowClassName,
            "Z8Wall Desktop Surface",
            WS_POPUP | WS_VISIBLE,
            0, 0, width, height,
            IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the desktop surface window.");
        // Must be set before the window is parented to Progman; the raised desktop only
        // composites layered surfaces.
        SetLayeredWindowAttributes(hwnd, 0, 255, LWA_ALPHA);
        return hwnd;
    }

    private void CreateDeviceAndSwapChain(int width, int height)
    {
        var desc = new DXGI_SWAP_CHAIN_DESC
        {
            BufferDesc = new DXGI_MODE_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                RefreshRate = new DXGI_RATIONAL { Num = 60, Den = 1 },
                Format = DXGI_FORMAT_B8G8R8A8_UNORM
            },
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            BufferUsage = 0x20, // DXGI_USAGE_RENDER_TARGET_OUTPUT
            BufferCount = 2,
            OutputWindow = _hwnd,
            Windowed = 1,
            SwapEffect = 4, // DXGI_SWAP_EFFECT_FLIP_DISCARD
            Flags = 0
        };

        int hr = D3D11CreateDeviceAndSwapChain(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, 0,
            null, 0, D3D11_SDK_VERSION, ref desc, out var swap, out var device, out var level, out var context);
        if (hr < 0)
            throw new InvalidOperationException($"Direct3D 11 could not start (HRESULT 0x{hr:X8}).");

        _swapChain = swap;
        _device = device;
        _context = context;
        _bufferW = width;
        _bufferH = height;
        AppLog.Info($"DXGI surface created: {width}x{height}, feature level 0x{level:X}.");
    }

    private void CreatePipelineResources()
    {
        CreateRenderTargetFromSwapChain();

        var vsBlob = CompileShader(VsSource, "main", "vs_4_0");
        var psBlob = CompileShader(PsSource, "main", "ps_4_0");
        try
        {
            _vertexShader = CreateShaderFromBlob(vsBlob, pixel: false);
            _pixelShader = CreateShaderFromBlob(psBlob, pixel: true);
        }
        finally
        {
            ReleaseCom(ref vsBlob);
            ReleaseCom(ref psBlob);
        }

        var sd = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_CLAMP,
            MipLODBias = 0,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11_COMPARISON_ALWAYS,
            BorderR = 0, BorderG = 0, BorderB = 0, BorderA = 0,
            MinLOD = 0,
            MaxLOD = float.MaxValue
        };
        IntPtr sampler = IntPtr.Zero;
        var devVt = *(void***)_device;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_SAMPLER_DESC*, IntPtr*, int>)devVt[23])(_device, &sd, &sampler);
        if (hr < 0) throw new InvalidOperationException($"CreateSamplerState failed (0x{hr:X8}).");
        _sampler = sampler;

        var bd = new D3D11_BUFFER_DESC
        {
            ByteWidth = 16,
            Usage = D3D11_USAGE_DYNAMIC,
            BindFlags = D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = D3D11_CPU_ACCESS_WRITE,
            MiscFlags = 0,
            StructureByteStride = 0
        };
        IntPtr cb = IntPtr.Zero;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_BUFFER_DESC*, IntPtr*, IntPtr*, int>)devVt[3])(_device, &bd, null, &cb);
        if (hr < 0) throw new InvalidOperationException($"CreateBuffer(constant) failed (0x{hr:X8}).");
        _constantBuffer = cb;
    }

    private void CreateRenderTargetFromSwapChain()
    {
        IntPtr backBuffer = IntPtr.Zero;
        var iid = IID_ID3D11Texture2D;
        var swapVt = *(void***)_swapChain;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, Guid*, IntPtr*, int>)swapVt[9])(_swapChain, 0, &iid, &backBuffer);
        if (hr < 0 || backBuffer == IntPtr.Zero)
            throw new InvalidOperationException($"Swap chain GetBuffer failed (0x{hr:X8}).");

        IntPtr rtv = IntPtr.Zero;
        var devVt = *(void***)_device;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, IntPtr*, int>)devVt[9])(_device, backBuffer, null, &rtv);
        ReleaseCom(ref backBuffer);
        if (hr < 0 || rtv == IntPtr.Zero)
            throw new InvalidOperationException($"CreateRenderTargetView failed (0x{hr:X8}).");
        _rtv = rtv;
    }

    private static string ReadBlob(IntPtr blob)
    {
        if (blob == IntPtr.Zero) return string.Empty;
        var vt = *(void***)blob;
        var ptr = ((delegate* unmanaged[Stdcall]<IntPtr, byte*>)vt[3])(blob);
        var size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)vt[4])(blob);
        return ptr != null && size > 0 ? Encoding.ASCII.GetString(ptr, (int)size) : string.Empty;
    }

    private static IntPtr CompileShader(string source, string entry, string target)
    {
        var bytes = Encoding.ASCII.GetBytes(source);
        fixed (byte* p = bytes)
        {
            int hr = D3DCompile(p, (nuint)bytes.Length, "z8wall.hlsl", IntPtr.Zero, IntPtr.Zero,
                entry, target, 0, 0, out var code, out var errors);
            var detail = errors != IntPtr.Zero ? ReadBlob(errors).Trim() : string.Empty;
            ReleaseCom(ref errors);
            if (hr < 0 || code == IntPtr.Zero)
                throw new InvalidOperationException($"Shader compile failed for {target} (0x{hr:X8}). {detail}");
            return code;
        }
    }

    private IntPtr CreateShaderFromBlob(IntPtr blob, bool pixel)
    {
        var blobVt = *(void***)blob;
        var ptr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)blobVt[3])(blob);
        var size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)blobVt[4])(blob);
        IntPtr shader = IntPtr.Zero;
        var devVt = *(void***)_device;
        int hr;
        if (pixel)
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)devVt[15])(_device, ptr, size, IntPtr.Zero, &shader);
        else
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, nuint, IntPtr, IntPtr*, int>)devVt[12])(_device, ptr, size, IntPtr.Zero, &shader);
        if (hr < 0 || shader == IntPtr.Zero)
            throw new InvalidOperationException($"Create{(pixel ? "Pixel" : "Vertex")}Shader failed (0x{hr:X8}).");
        return shader;
    }

    // ---------------------------------------------------------------- public controls
    public void Go() => _goEvent.Set();

    public void SetPlaying(bool playing)
    {
        if (_disposed) return;
        if (playing)
        {
            var wake = false;
            if (_atEnd)
            {
                _atEnd = false;
                _restart = true;
                wake = true;
            }
            if (!_wantPlaying)
            {
                _wantPlaying = true;
                wake = true;
            }
            if (wake) _wake.Set();
        }
        else if (_wantPlaying)
        {
            _wantPlaying = false;
            _wake.Set();
        }
    }

    public void SetLoop(bool loop)
    {
        if (_disposed || _loop == loop) return;
        _loop = loop;
        if (loop && _atEnd)
        {
            _atEnd = false;
            _restart = true;
        }
        _wake.Set();
    }

    public void RequestResize(int width, int height)
    {
        if (_disposed) return;
        width = Math.Max(2, width);
        height = Math.Max(2, height);
        Volatile.Write(ref _pendingW, width);
        Volatile.Write(ref _pendingH, height);
        _resizePending = true;
        _wake.Set();
    }

    // ---------------------------------------------------------------- render thread
    private void RenderThreadMain()
    {
        IntPtr reader = IntPtr.Zero;
        var comInitialized = false;
        var mfStarted = false;
        var readySignalled = false;
        try
        {
            int hr = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
            comInitialized = hr >= 0;
            hr = MFStartup(MF_VERSION, 0);
            if (hr < 0) throw new InvalidOperationException($"Media Foundation could not start (0x{hr:X8}).");
            mfStarted = true;

            if (!OpenReader(out reader, out var vw, out var vh, out var stride, out var error))
                throw new InvalidOperationException(error);

            _videoW = vw;
            _videoH = vh;
            _videoStride = stride;
            CreateFrameTexture(vw, vh);
            RecomputeUvRect();

            readySignalled = true;
            _readyEvent.Set();
            _goEvent.Wait();
            if (_stop) return;

            RenderLoop(ref reader);
        }
        catch (Exception ex)
        {
            _faultMessage = ex.Message;
            AppLog.Error("Desktop renderer stopped: " + ex.Message, ex);
        }
        finally
        {
            if (!readySignalled)
            {
                if (_initError is null && _faultMessage is not null) _initError = _faultMessage;
                _readyEvent.Set();
            }
            ReleaseCom(ref reader);
            ReleaseCom(ref _frameSrv);
            ReleaseCom(ref _frameTexture);
            if (mfStarted) MFShutdown();
            if (comInitialized) CoUninitialize();
        }
    }

    private void RenderLoop(ref IntPtr reader)
    {
        var clock = Stopwatch.StartNew();
        long pauseAccumMs = 0;
        long firstTs = -1;
        var firstPresented = false;

        while (!_stop)
        {
            if (_resizePending)
            {
                _resizePending = false;
                var w = Volatile.Read(ref _pendingW);
                var h = Volatile.Read(ref _pendingH);
                ResizeSwapChain(w, h);
                RecomputeUvRect();
                if (firstPresented && (!_wantPlaying || _atEnd))
                    DrawCurrentFrame(); // keep the last frame visible across a display change while paused.
            }

            if (_restart)
            {
                _restart = false;
                if (!RewindOrReopen(ref reader))
                    throw new InvalidOperationException("The video could not be rewound for replay.");
                clock.Restart();
                pauseAccumMs = 0;
                firstTs = -1;
            }

            if (!_wantPlaying && firstPresented)
            {
                var pauseStart = clock.ElapsedMilliseconds;
                WaitHandle.WaitAny(_waitHandles);
                if (_stop) break;
                pauseAccumMs += clock.ElapsedMilliseconds - pauseStart;
                continue;
            }

            if (_atEnd)
            {
                WaitHandle.WaitAny(_waitHandles);
                continue;
            }

            uint actualIndex = 0, flags = 0;
            long ts = 0;
            IntPtr sample = IntPtr.Zero;
            var readerVt = *(void***)reader;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)readerVt[9])(
                reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &actualIndex, &flags, &ts, &sample);
            if (hr < 0)
                throw new InvalidOperationException($"ReadSample failed (0x{hr:X8}).");

            if ((flags & MF_SOURCE_READERF_ERROR) != 0)
            {
                ReleaseCom(ref sample);
                throw new InvalidOperationException("The video decoder reported a stream error.");
            }

            if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
            {
                ReleaseCom(ref sample);
                if (_loop)
                {
                    if (!RewindOrReopen(ref reader))
                        throw new InvalidOperationException("The video could not be looped.");
                    clock.Restart();
                    pauseAccumMs = 0;
                    firstTs = -1;
                }
                else
                {
                    _atEnd = true;
                    RaiseEnded();
                }
                continue;
            }

            if (sample == IntPtr.Zero) continue;
            if (firstTs < 0) firstTs = ts;
            long dueMs = (ts - firstTs) / 10000;

            // Pace to presentation timestamps, freezing the media clock while paused.
            while (true)
            {
                if (_stop) { ReleaseCom(ref sample); return; }
                if (!_wantPlaying && firstPresented)
                {
                    var pauseStart = clock.ElapsedMilliseconds;
                    WaitHandle.WaitAny(_waitHandles);
                    if (_stop) { ReleaseCom(ref sample); return; }
                    pauseAccumMs += clock.ElapsedMilliseconds - pauseStart;
                    continue;
                }
                var effectiveMs = clock.ElapsedMilliseconds - pauseAccumMs;
                var remain = dueMs - effectiveMs;
                if (remain <= 0) break;
                _wake.WaitOne((int)Math.Min(remain, 10));
            }

            if (!_wantPlaying && firstPresented)
            {
                var pauseStart = clock.ElapsedMilliseconds;
                WaitHandle.WaitAny(_waitHandles);
                if (_stop) { ReleaseCom(ref sample); return; }
                pauseAccumMs += clock.ElapsedMilliseconds - pauseStart;
            }

            UploadSample(sample);
            ReleaseCom(ref sample);
            DrawCurrentFrame();
            firstPresented = true;
        }
    }

    private void RaiseEnded()
    {
        try
        {
            Ended?.Invoke();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Desktop surface ended handler failed: " + ex.Message);
        }
    }

    private void CreateFrameTexture(int width, int height)
    {
        ReleaseCom(ref _frameSrv);
        ReleaseCom(ref _frameTexture);

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE_DYNAMIC,
            BindFlags = D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = D3D11_CPU_ACCESS_WRITE,
            MiscFlags = 0
        };

        IntPtr texture = IntPtr.Zero;
        var devVt = *(void***)_device;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr*, IntPtr*, int>)devVt[5])(_device, &desc, null, &texture);
        if (hr < 0 || texture == IntPtr.Zero)
            throw new InvalidOperationException($"CreateTexture2D({width}x{height}) failed (0x{hr:X8}).");
        _frameTexture = texture;

        IntPtr srv = IntPtr.Zero;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, IntPtr*, int>)devVt[7])(_device, texture, null, &srv);
        if (hr < 0 || srv == IntPtr.Zero)
            throw new InvalidOperationException($"CreateShaderResourceView failed (0x{hr:X8}).");
        _frameSrv = srv;
    }

    private void RecomputeUvRect()
    {
        if (_videoW <= 0 || _videoH <= 0 || _bufferW <= 0 || _bufferH <= 0) return;
        float screenAspect = _bufferW / (float)_bufferH;
        float videoAspect = _videoW / (float)_videoH;
        _u0 = 0;
        _v0 = 0;
        _su = 1;
        _sv = 1;
        if (screenAspect > videoAspect)
        {
            _sv = videoAspect / screenAspect;
            _v0 = (1f - _sv) / 2f;
        }
        else
        {
            _su = screenAspect / videoAspect;
            _u0 = (1f - _su) / 2f;
        }
    }

    // ---------------------------------------------------------------- Media Foundation reader
    private bool OpenReader(out IntPtr reader, out int width, out int height, out int stride, out string error)
    {
        reader = IntPtr.Zero;
        width = 0;
        height = 0;
        stride = 0;
        error = string.Empty;

        IntPtr attrs = IntPtr.Zero;
        int hr = MFCreateAttributes(out attrs, 2);
        if (hr < 0)
        {
            error = $"Media Foundation attributes could not be created (0x{hr:X8}).";
            return false;
        }

        try
        {
            hr = SetU32(attrs, MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, 1);
            if (hr < 0)
            {
                error = $"Video processing could not be enabled (0x{hr:X8}).";
                return false;
            }

            hr = MFCreateSourceReaderFromURL(_path, attrs, out reader);
            if (hr < 0 || reader == IntPtr.Zero)
            {
                reader = IntPtr.Zero;
                error = $"Media Foundation could not open this video (0x{hr:X8}). It may be damaged or use an unsupported codec.";
                return false;
            }
        }
        finally
        {
            ReleaseCom(ref attrs);
        }

        var readerVt = *(void***)reader;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)readerVt[4])(reader, MF_SOURCE_READER_ALL_STREAMS, 0);
        if (hr < 0)
        {
            ReleaseCom(ref reader);
            error = $"Could not select the video stream (0x{hr:X8}).";
            return false;
        }
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)readerVt[4])(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 1);
        if (hr < 0)
        {
            ReleaseCom(ref reader);
            error = $"No decodable video stream was found (0x{hr:X8}).";
            return false;
        }

        uint sourceW = 1920, sourceH = 1080;
        IntPtr nativeType = IntPtr.Zero;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)readerVt[5])(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &nativeType);
        if (hr >= 0 && nativeType != IntPtr.Zero && GetU64(nativeType, MF_MT_FRAME_SIZE, out var nativeSize) >= 0)
        {
            var nw = (uint)(nativeSize >> 32);
            var nh = (uint)(nativeSize & 0xFFFFFFFF);
            if (nw >= 2 && nh >= 2)
            {
                sourceW = nw;
                sourceH = nh;
            }
        }
        ReleaseCom(ref nativeType);

        // Decode at native size; only downscale very large sources so 4K imports stay light on integrated GPUs.
        uint outW = sourceW, outH = sourceH;
        double pixels = (double)sourceW * sourceH;
        const double maxPixels = 1920.0 * 1080.0;
        if (pixels > maxPixels)
        {
            double scale = Math.Sqrt(maxPixels / pixels);
            outW = (uint)Math.Max(2, Math.Round(sourceW * scale / 2.0) * 2.0);
            outH = (uint)Math.Max(2, Math.Round(sourceH * scale / 2.0) * 2.0);
        }

        hr = SetRgb32Type(reader, outW, outH, includeSize: true);
        if (hr < 0)
            hr = SetRgb32Type(reader, 0, 0, includeSize: false);
        if (hr < 0)
        {
            ReleaseCom(ref reader);
            error = $"Windows could not convert this video to a desktop frame (0x{hr:X8}).";
            return false;
        }

        IntPtr currentType = IntPtr.Zero;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)readerVt[6])(reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, &currentType);
        if (hr < 0 || currentType == IntPtr.Zero)
        {
            ReleaseCom(ref currentType);
            ReleaseCom(ref reader);
            error = $"Could not read the decoded video format (0x{hr:X8}).";
            return false;
        }

        GetU64(currentType, MF_MT_FRAME_SIZE, out var frameSize);
        width = (int)(frameSize >> 32);
        height = (int)(frameSize & 0xFFFFFFFF);
        stride = width * 4;
        if (GetU32(currentType, MF_MT_DEFAULT_STRIDE, out var rawStride) >= 0 && rawStride != 0)
            stride = unchecked((int)rawStride);
        ReleaseCom(ref currentType);

        if (width < 2 || height < 2)
        {
            ReleaseCom(ref reader);
            error = "The video returned an invalid frame size.";
            return false;
        }

        AppLog.Info($"Desktop video ready: {Path.GetFileName(_path)} -> RGB32 {width}x{height} stride={stride}.");
        return true;
    }

    private static int SetRgb32Type(IntPtr reader, uint width, uint height, bool includeSize)
    {
        IntPtr mediaType = IntPtr.Zero;
        try
        {
            int hr = MFCreateMediaType(out mediaType);
            if (hr < 0) return hr;
            hr = SetGuid(mediaType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            if (hr < 0) return hr;
            hr = SetGuid(mediaType, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
            if (hr < 0) return hr;
            if (includeSize)
            {
                hr = SetU64(mediaType, MF_MT_FRAME_SIZE, ((ulong)width << 32) | height);
                if (hr < 0) return hr;
            }
            hr = SetU32(mediaType, MF_MT_INTERLACE_MODE, 2); // progressive frames
            if (hr < 0) return hr;

            var readerVt = *(void***)reader;
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)readerVt[7])(
                reader, MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mediaType);
        }
        finally
        {
            ReleaseCom(ref mediaType);
        }
    }

    private static bool TrySeekToStart(IntPtr reader)
    {
        if (reader == IntPtr.Zero) return false;
        var format = Guid.Empty;
        var position = new PROPVARIANT { vt = 20, hVal = 0 }; // VT_I8, 0 = start of stream
        var readerVt = *(void***)reader;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT*, int>)readerVt[8])(reader, &format, &position);
        return hr >= 0;
    }

    private bool RewindOrReopen(ref IntPtr reader)
    {
        if (TrySeekToStart(reader)) return true;

        AppLog.Warn("Media Foundation seek to start failed; reopening the video stream to loop.");
        ReleaseCom(ref reader);
        if (!OpenReader(out var fresh, out var vw, out var vh, out var stride, out var error))
        {
            AppLog.Warn("Could not reopen video for looping: " + error);
            return false;
        }

        reader = fresh;
        _videoStride = stride;
        if (vw != _videoW || vh != _videoH)
        {
            _videoW = vw;
            _videoH = vh;
            CreateFrameTexture(vw, vh);
        }
        return true;
    }

    // ---------------------------------------------------------------- frame upload + draw
    private void UploadSample(IntPtr sample)
    {
        var sampleVt = *(void***)sample;
        IntPtr buffer = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)sampleVt[41])(sample, &buffer);
        if (hr < 0 || buffer == IntPtr.Zero)
        {
            ReleaseCom(ref buffer);
            return;
        }

        var ctxVt = *(void***)_context;
        D3D11_MAPPED_SUBRESOURCE mapped;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)ctxVt[14])(
            _context, _frameTexture, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped);
        if (hr < 0)
        {
            ReleaseCom(ref buffer);
            throw new InvalidOperationException($"Could not map the video texture (0x{hr:X8}).");
        }

        var dst = (byte*)mapped.pData;
        if (QueryInterface(buffer, IID_IMF2DBuffer, out var buffer2D) >= 0 && buffer2D != IntPtr.Zero)
        {
            var vt2d = *(void***)buffer2D;
            byte* scan0 = null;
            int pitch = 0;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, int*, int>)vt2d[3])(buffer2D, &scan0, &pitch);
            if (hr >= 0 && scan0 != null)
            {
                CopyRows(scan0, pitch, dst, mapped.RowPitch);
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)vt2d[4])(buffer2D);
            }
            ReleaseCom(ref buffer2D);
        }
        else
        {
            var bufferVt = *(void***)buffer;
            byte* scan0 = null;
            uint maxLength = 0, currentLength = 0;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)bufferVt[3])(buffer, &scan0, &maxLength, &currentLength);
            if (hr >= 0 && scan0 != null)
            {
                var pitch = _videoStride != 0 ? _videoStride : _videoW * 4;
                CopyRows(scan0, pitch, dst, mapped.RowPitch);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)bufferVt[4])(buffer, 0);
            }
        }

        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)ctxVt[15])(_context, _frameTexture, 0); // Unmap
        ReleaseCom(ref buffer);
    }

    private void CopyRows(byte* source, int sourcePitch, byte* destination, uint destinationPitch)
    {
        var rowBytes = _videoW * 4;
        for (var y = 0; y < _videoH; y++)
        {
            var sourceRow = sourcePitch >= 0
                ? source + (long)y * sourcePitch
                : source + (long)(_videoH - 1 - y) * sourcePitch;
            var destinationRow = destination + (long)y * destinationPitch;
            Buffer.MemoryCopy(sourceRow, destinationRow, rowBytes, rowBytes);
        }
    }

    private void DrawCurrentFrame()
    {
        var ctxVt = *(void***)_context;

        D3D11_MAPPED_SUBRESOURCE mapped;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)ctxVt[14])(
            _context, _constantBuffer, 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped);
        if (hr >= 0)
        {
            var values = (float*)mapped.pData;
            values[0] = _u0;
            values[1] = _v0;
            values[2] = _su;
            values[3] = _sv;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)ctxVt[15])(_context, _constantBuffer, 0);
        }

        var rtv = _rtv;
        var cb = _constantBuffer;
        var srv = _frameSrv;
        var sampler = _sampler;
        var vp = new D3D11_VIEWPORT { X = 0, Y = 0, W = _bufferW, H = _bufferH, MinDepth = 0, MaxDepth = 1 };

        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)ctxVt[33])(_context, 1, &rtv, IntPtr.Zero);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, D3D11_VIEWPORT*, void>)ctxVt[44])(_context, 1, &vp);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)ctxVt[11])(_context, _vertexShader, null, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, uint, void>)ctxVt[9])(_context, _pixelShader, null, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)ctxVt[7])(_context, 0, 1, &cb);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)ctxVt[8])(_context, 0, 1, &srv);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)ctxVt[10])(_context, 0, 1, &sampler);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, void>)ctxVt[24])(_context, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, void>)ctxVt[13])(_context, 3, 0);

        var swapVt = *(void***)_swapChain;
        hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, int>)swapVt[8])(_swapChain, 1, 0);
        if (hr < 0)
            throw new InvalidOperationException($"Desktop presentation failed (DXGI 0x{hr:X8}).");
    }

    private void ResizeSwapChain(int width, int height)
    {
        if (width < 2 || height < 2) return;
        if (width == _bufferW && height == _bufferH) return;

        var ctxVt = *(void***)_context;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, void>)ctxVt[33])(_context, 0, null, IntPtr.Zero);
        ReleaseCom(ref _rtv);

        var swapVt = *(void***)_swapChain;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, int>)swapVt[13])(
            _swapChain, 0, (uint)width, (uint)height, DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        if (hr >= 0)
        {
            _bufferW = width;
            _bufferH = height;
        }
        else
        {
            AppLog.Warn($"Swap chain resize to {width}x{height} failed (0x{hr:X8}); keeping previous buffers.");
        }

        // Works with either the resized buffers or the previous ones if ResizeBuffers failed.
        CreateRenderTargetFromSwapChain();
    }

    // ---------------------------------------------------------------- cleanup
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop = true;
        try
        {
            _goEvent.Set();
            _stopEvent.Set();
            _wake.Set();
        }
        catch
        {
            // Events may already be disposed on a repeated path.
        }

        var thread = _thread;
        if (thread is not null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            if (!thread.Join(8000))
            {
                AppLog.Warn("Desktop renderer did not stop within 8 seconds; leaving its resources until process exit.");
                return;
            }
        }
        _thread = null;

        ReleaseCom(ref _rtv);
        ReleaseCom(ref _constantBuffer);
        ReleaseCom(ref _sampler);
        ReleaseCom(ref _pixelShader);
        ReleaseCom(ref _vertexShader);
        ReleaseCom(ref _frameSrv);
        ReleaseCom(ref _frameTexture);
        ReleaseCom(ref _swapChain);
        ReleaseCom(ref _context);
        ReleaseCom(ref _device);
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        try
        {
            _wake.Dispose();
            _stopEvent.Dispose();
            _goEvent.Dispose();
            _readyEvent.Dispose();
        }
        catch
        {
        }
    }

    // ---------------------------------------------------------------- COM helpers
    private static void ReleaseCom(ref IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) return;
        var vt = *(void***)pointer;
        try
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vt[2])(pointer);
        }
        finally
        {
            pointer = IntPtr.Zero;
        }
    }

    private static int QueryInterface(IntPtr instance, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (instance == IntPtr.Zero) return unchecked((int)0x80004003);
        var vt = *(void***)instance;
        var guid = iid;
        IntPtr found = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vt[0])(instance, &guid, &found);
        result = found;
        return hr;
    }

    private static int SetU32(IntPtr target, Guid key, uint value)
    {
        var vt = *(void***)target;
        var guid = key;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vt[21])(target, &guid, value);
    }

    private static int SetU64(IntPtr target, Guid key, ulong value)
    {
        var vt = *(void***)target;
        var guid = key;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)vt[22])(target, &guid, value);
    }

    private static int SetGuid(IntPtr target, Guid key, Guid value)
    {
        var vt = *(void***)target;
        var k = key;
        var v = value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vt[24])(target, &k, &v);
    }

    private static int GetU32(IntPtr target, Guid key, out uint value)
    {
        var result = 0u;
        var vt = *(void***)target;
        var guid = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)vt[7])(target, &guid, &result);
        value = result;
        return hr;
    }

    private static int GetU64(IntPtr target, Guid key, out ulong value)
    {
        var result = 0ul;
        var vt = *(void***)target;
        var guid = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)vt[8])(target, &guid, &result);
        value = result;
        return hr;
    }
}
