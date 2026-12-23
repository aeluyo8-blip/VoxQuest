using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace QuestDub.App.Services;

/// <summary>
/// Windows Graphics Capture (WGC) 纯 GPU 异步窗口采集会话：
/// - 支持窗口被其他应用遮挡或拖出屏幕边缘后仍获取完整 100% 画面
/// - 100% 只读、零内存侵入、CPU 占用极低
/// - Win11 / Win10 2104+ 自动隐藏黄色录屏边框（IsBorderRequired = false）
/// </summary>
internal sealed class WgcCaptureSession : IDisposable
{
    private readonly nint _hwnd;
    private readonly object _frameGate = new();
    private IDirect3DDevice? _d3dDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _lastSize;

    private CapturedFrame? _latestFrame;
    private readonly ManualResetEventSlim _firstFrameReady = new(false);
    private int _processingFrame;
    private long _lastCaptureTickMs;
    private const long MinFrameIntervalMs = 70; // 限频至 ~14Hz，避免 60~144Hz 持续回读显存引发 DWM 卡顿
    private volatile bool _disposed;
    private volatile bool _closed;

    public nint TargetHwnd => _hwnd;
    public bool IsHealthy => !_disposed && !_closed && _session is not null;

    private WgcCaptureSession(
        nint hwnd,
        IDirect3DDevice device,
        GraphicsCaptureItem item,
        Direct3D11CaptureFramePool framePool,
        GraphicsCaptureSession session)
    {
        _hwnd = hwnd;
        _d3dDevice = device;
        _item = item;
        _framePool = framePool;
        _session = session;
        _lastSize = item.Size;

        _item.Closed += OnItemClosed;
        _framePool.FrameArrived += OnFrameArrived;
        _session.StartCapture();
    }

    public static bool IsSupported()
    {
        try { return GraphicsCaptureSession.IsSupported(); }
        catch { return false; }
    }

    public static string LastError { get; private set; } = "";

    public static WgcCaptureSession? TryCreate(nint hwnd)
    {
        if (hwnd == nint.Zero || !IsSupported())
        {
            LastError = hwnd == nint.Zero ? "hwnd=0" : "IsSupported=false";
            return null;
        }

        IDirect3DDevice? device = null;
        Direct3D11CaptureFramePool? pool = null;
        GraphicsCaptureSession? session = null;

        try
        {
            device = CreateDirect3DDevice();
            if (device is null) { LastError = "D3D11Device=null"; return null; }

            // Win11 24H2+ 要求 CreateForWindow 在带消息泵的 STA 线程调用
            var item = Avalonia.Threading.Dispatcher.UIThread.CheckAccess()
                ? CreateCaptureItemForWindow(hwnd)
                : Avalonia.Threading.Dispatcher.UIThread.Invoke(() => CreateCaptureItemForWindow(hwnd));
            if (item is null || item.Size.Width < 64 || item.Size.Height < 64)
            {
                LastError = item is null ? "CaptureItem=null" : $"ItemTooSmall:{item.Size.Width}x{item.Size.Height}";
                device.Dispose();
                return null;
            }

            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                1,
                item.Size);

            session = pool.CreateCaptureSession(item);

            // 注意：不强制设置 IsCursorCaptureEnabled = false。
            // Win11 23H2/24H2 + NVIDIA MPO 环境下关闭 WGC 光标捕获会迫使 DWM 禁用硬件光标层，
            // 导致系统鼠标出现明显拖影/掉帧；保留默认硬件光标层可彻底消除拖影。

            // Win11 / Win10 2104+ 自动隐藏黄色录屏边框（静默兼容旧版 Win10）
            TryDisableYellowBorder(session);

            LastError = "";
            return new WgcCaptureSession(hwnd, device, item, pool, session);
        }
        catch (Exception ex)
        {
            LastError = $"{ex.GetType().Name}: {ex.Message}";
            try { session?.Dispose(); } catch { }
            try { pool?.Dispose(); } catch { }
            try { device?.Dispose(); } catch { }
            return null;
        }
    }

    public CapturedFrame? GetLatestFrame(int waitFirstFrameMs = 250)
    {
        if (_disposed || _closed) return null;
        if (!_firstFrameReady.IsSet && waitFirstFrameMs > 0)
            _firstFrameReady.Wait(waitFirstFrameMs);

        lock (_frameGate)
            return _latestFrame;
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        _closed = true;
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        if (_disposed || _closed) return;
        long nowMs = Environment.TickCount64;
        if (_firstFrameReady.IsSet && nowMs - Volatile.Read(ref _lastCaptureTickMs) < MinFrameIntervalMs)
        {
            try { sender.TryGetNextFrame()?.Dispose(); } catch { }
            return;
        }
        // 丢弃重入帧，保持最新帧零积压
        if (Interlocked.Exchange(ref _processingFrame, 1) == 1)
        {
            try { sender.TryGetNextFrame()?.Dispose(); } catch { }
            return;
        }
        Volatile.Write(ref _lastCaptureTickMs, nowMs);

        _ = Task.Run(async () =>
        {
            try
            {
                using var frame = sender.TryGetNextFrame();
                if (frame is null || _disposed || _closed) return;

                var contentSize = frame.ContentSize;
                if (contentSize.Width < 64 || contentSize.Height < 64) return;

                if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
                {
                    _lastSize = contentSize;
                    if (_d3dDevice is not null && !_disposed)
                    {
                        sender.Recreate(
                            _d3dDevice,
                            DirectXPixelFormat.B8G8R8A8UIntNormalized,
                            1,
                            contentSize);
                    }
                }

                using var softBmp = await SoftwareBitmap.CreateCopyFromSurfaceAsync(
                    frame.Surface,
                    BitmapAlphaMode.Premultiplied).AsTask().ConfigureAwait(false);

                int rawW = softBmp.PixelWidth;
                int rawH = softBmp.PixelHeight;
                if (rawW < 64 || rawH < 64) return;

                var rawPixels = new byte[rawW * rawH * 4];
                softBmp.CopyToBuffer(rawPixels.AsBuffer());

                var cropped = CropToClientArea(_hwnd, rawPixels, rawW, rawH);
                lock (_frameGate)
                    _latestFrame = cropped;
                _firstFrameReady.Set();
            }
            catch
            {
                // 窗口缩放/设备瞬断时忽略单帧，下一帧自动恢复
            }
            finally
            {
                Interlocked.Exchange(ref _processingFrame, 0);
            }
        });
    }

    /// <summary>
    /// WGC 捕获整窗表面（含标题栏与阴影边框），此处按客户端区域精确裁剪，保证与 PrintWindow/BitBlt 坐标 100% 一致。
    /// </summary>
    private static CapturedFrame CropToClientArea(nint hwnd, byte[] rawPixels, int rawW, int rawH)
    {
        try
        {
            if (!GetClientRect(hwnd, out RECT clientRect))
                return new CapturedFrame(rawW, rawH, rawPixels);

            int cw = clientRect.Right - clientRect.Left;
            int ch = clientRect.Bottom - clientRect.Top;
            if (cw < 64 || ch < 64 || (cw == rawW && ch == rawH))
                return new CapturedFrame(rawW, rawH, rawPixels);

            var clientOrigin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref clientOrigin))
                return new CapturedFrame(rawW, rawH, rawPixels);

            RECT winRect;
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out winRect, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hwnd, out winRect))
                    return new CapturedFrame(rawW, rawH, rawPixels);
            }

            int offX = Math.Clamp(clientOrigin.X - winRect.Left, 0, Math.Max(0, rawW - 1));
            int offY = Math.Clamp(clientOrigin.Y - winRect.Top, 0, Math.Max(0, rawH - 1));
            int outW = Math.Min(cw, rawW - offX);
            int outH = Math.Min(ch, rawH - offY);

            if (outW < 64 || outH < 64 || (offX == 0 && offY == 0 && outW == rawW && outH == rawH))
                return new CapturedFrame(rawW, rawH, rawPixels);

            var dst = new byte[outW * outH * 4];
            int srcStride = rawW * 4;
            int dstStride = outW * 4;
            for (int y = 0; y < outH; y++)
            {
                Buffer.BlockCopy(rawPixels, (offY + y) * srcStride + offX * 4, dst, y * dstStride, dstStride);
            }
            return new CapturedFrame(outW, outH, dst);
        }
        catch
        {
            return new CapturedFrame(rawW, rawH, rawPixels);
        }
    }

    private static IDirect3DDevice? CreateDirect3DDevice()
    {
        nint d3dDevicePtr = nint.Zero;
        nint d3dContextPtr = nint.Zero;
        nint dxgiDevicePtr = nint.Zero;
        nint inspectablePtr = nint.Zero;

        try
        {
            int hr = D3D11CreateDevice(
                nint.Zero,
                D3D_DRIVER_TYPE_HARDWARE,
                nint.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                nint.Zero,
                0,
                D3D11_SDK_VERSION,
                out d3dDevicePtr,
                out _,
                out d3dContextPtr);

            if (hr < 0 || d3dDevicePtr == nint.Zero)
            {
                // 无硬件显卡或远程桌面时退回 WARP 软渲染设备
                hr = D3D11CreateDevice(
                    nint.Zero,
                    D3D_DRIVER_TYPE_WARP,
                    nint.Zero,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                    nint.Zero,
                    0,
                    D3D11_SDK_VERSION,
                    out d3dDevicePtr,
                    out _,
                    out d3dContextPtr);
                if (hr < 0 || d3dDevicePtr == nint.Zero) return null;
            }

            Guid iidDxgi = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            hr = Marshal.QueryInterface(d3dDevicePtr, in iidDxgi, out dxgiDevicePtr);
            if (hr < 0 || dxgiDevicePtr == nint.Zero) return null;

            hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevicePtr, out inspectablePtr);
            if (hr < 0 || inspectablePtr == nint.Zero) return null;

            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr);
        }
        finally
        {
            if (inspectablePtr != nint.Zero) Marshal.Release(inspectablePtr);
            if (dxgiDevicePtr != nint.Zero) Marshal.Release(dxgiDevicePtr);
            if (d3dContextPtr != nint.Zero) Marshal.Release(d3dContextPtr);
            if (d3dDevicePtr != nint.Zero) Marshal.Release(d3dDevicePtr);
        }
    }

    private static GraphicsCaptureItem? CreateCaptureItemForWindow(nint hwnd)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        Guid iidInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        int hr = Marshal.QueryInterface(factory.ThisPtr, in iidInterop, out nint interopPtr);
        if (hr < 0 || interopPtr == nint.Zero) return null;

        nint itemPtr = nint.Zero;
        try
        {
            // IGraphicsCaptureItemInterop 继承自 IUnknown (0..2)，slot 3 = CreateForWindow
            nint vtable = Marshal.ReadIntPtr(interopPtr);
            nint createForWindowFn = Marshal.ReadIntPtr(vtable, 3 * nint.Size);
            var createForWindow = Marshal.GetDelegateForFunctionPointer<CreateForWindowDelegate>(createForWindowFn);

            Guid iidItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            hr = createForWindow(interopPtr, hwnd, ref iidItem, out itemPtr);
            if (hr < 0 || itemPtr == nint.Zero) return null;

            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            if (itemPtr != nint.Zero) Marshal.Release(itemPtr);
            Marshal.Release(interopPtr);
        }
    }

    private static void TryDisableYellowBorder(GraphicsCaptureSession session)
    {
        try
        {
            if (!ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
                return;

            // 通过 COM IGraphicsCaptureSession3 (F2CDD966-22AE-5EA1-9596-392894480D5D) 直接关闭黄色录屏边框
            nint unk = MarshalInspectable<GraphicsCaptureSession>.FromManaged(session);
            if (unk == nint.Zero) return;
            try
            {
                Guid iidV3 = new("F2CDD966-22AE-5EA1-9596-392894480D5D");
                if (Marshal.QueryInterface(unk, in iidV3, out nint v3Ptr) == 0 && v3Ptr != nint.Zero)
                {
                    try
                    {
                        // IInspectable 有 6 个虚函数 (0..5)，IGraphicsCaptureSession3: [6]=get_IsBorderRequired, [7]=put_IsBorderRequired
                        nint vtable = Marshal.ReadIntPtr(v3Ptr);
                        nint putBorderFn = Marshal.ReadIntPtr(vtable, 7 * nint.Size);
                        var putBorder = Marshal.GetDelegateForFunctionPointer<PutBoolDelegate>(putBorderFn);
                        putBorder(v3Ptr, 0);
                    }
                    finally
                    {
                        Marshal.Release(v3Ptr);
                    }
                }
            }
            finally
            {
                Marshal.Release(unk);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_item is not null) _item.Closed -= OnItemClosed; } catch { }
        try { if (_framePool is not null) _framePool.FrameArrived -= OnFrameArrived; } catch { }
        try { _session?.Dispose(); } catch { }
        try { _framePool?.Dispose(); } catch { }
        try { _d3dDevice?.Dispose(); } catch { }
        _session = null;
        _framePool = null;
        _item = null;
        _d3dDevice = null;
        _firstFrameReady.Dispose();
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PutBoolDelegate(nint thisPtr, byte value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateForWindowDelegate(nint thisPtr, nint window, ref Guid iid, out nint result);

    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const int D3D_DRIVER_TYPE_WARP = 5;
    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        nint pAdapter, int driverType, nint software, uint flags,
        nint pFeatureLevels, uint featureLevels, uint sdkVersion,
        out nint ppDevice, out int pFeatureLevel, out nint ppImmediateContext);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
}
