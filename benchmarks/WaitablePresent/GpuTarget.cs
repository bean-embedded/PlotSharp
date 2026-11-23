using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Skia.Helpers;
using SkiaSharp;

namespace PlotSharp.WaitablePresent;

// 把同一交换链的 D3D11 后缓冲绑定为 Avalonia 绘图目标。曲线、坐标轴和批号仍由原有 PlotView 绘制。
internal sealed class GpuTarget : IDisposable
{
    private const int End = 0x3038, D3D11Device = 0x33A1, PlatformDevice = 0x313F, D3DTexture = 0x33A3;
    private const string Angle = "av_libglesv2";
    [DllImport(Angle)] private static extern nint EGL_CreateDeviceANGLE(int type, nint device, nint attributes);
    [DllImport(Angle)] private static extern nint EGL_GetPlatformDisplayEXT(int type, nint device, nint attributes);
    [DllImport(Angle)] private static extern int EGL_Initialize(nint display, out int major, out int minor);
    [DllImport(Angle)] private static extern int EGL_ChooseConfig(nint display, int[] attributes, out nint config, int size, out int count);
    [DllImport(Angle)] private static extern nint EGL_CreateContext(nint display, nint config, nint shared, int[] attributes);
    [DllImport(Angle)] private static extern nint EGL_CreatePbufferFromClientBuffer(nint display, int type, nint buffer, nint config, int[] attributes);
    [DllImport(Angle)] private static extern int EGL_MakeCurrent(nint display, nint draw, nint read, nint context);
    [DllImport(Angle)] private static extern int EGL_DestroySurface(nint display, nint surface);
    [DllImport(Angle)] private static extern int EGL_DestroyContext(nint display, nint context);
    [DllImport(Angle)] private static extern int EGL_Terminate(nint display);
    [DllImport(Angle)] private static extern int EGL_ReleaseDeviceANGLE(nint device);
    [DllImport(Angle)] private static extern int EGL_GetError();
    [DllImport(Angle)] private static extern nint EGL_GetProcAddress([MarshalAs(UnmanagedType.LPStr)] string name);
    private nint device, display, context, surface;
    private GRGlInterface? gl;
    private GRContext? gr;
    private GRBackendRenderTarget? target;
    private SKSurface? canvas;

    private static void Check(bool ok, string operation)
    {
        if (!ok) throw new InvalidOperationException($"{operation} failed, EGL 0x{EGL_GetError():X}");
    }

    public GpuTarget(nint presenter, int width, int height)
    {
        try
        {
            device = EGL_CreateDeviceANGLE(D3D11Device, Native.gpu_device(presenter), 0);
            Check(device != 0, "import device");
            display = EGL_GetPlatformDisplayEXT(PlatformDevice, device, 0);
            Check(display != 0 && EGL_Initialize(display, out _, out _) != 0, "initialize display");
            // EGL_SURFACE_TYPE=PBUFFER_BIT, EGL_RENDERABLE_TYPE=OPENGL_ES2_BIT, RGBA8.
            Check(EGL_ChooseConfig(display, [0x3033, 1, 0x3040, 4, 0x3024, 8, 0x3023, 8, 0x3022, 8, 0x3021, 8, End], out var config, 1, out int count) != 0 && count == 1, "choose config");
            context = EGL_CreateContext(display, config, 0, [0x3098, 2, End]);
            Check(context != 0, "create context");
            surface = EGL_CreatePbufferFromClientBuffer(display, D3DTexture, Native.gpu_backbuffer(presenter), config, [End]);
            Check(surface != 0 && EGL_MakeCurrent(display, surface, surface, context) != 0, "bind back buffer");
            gl = GRGlInterface.CreateGles(EGL_GetProcAddress) ?? throw new InvalidOperationException("GLES interface unavailable");
            gr = GRContext.CreateGl(gl) ?? throw new InvalidOperationException("Cannot create GPU rendering context");
            target = new GRBackendRenderTarget(width, height, 0, 0, new GRGlFramebufferInfo(0, 0x8058));
            canvas = SKSurface.Create(gr, target, GRSurfaceOrigin.TopLeft, SKColorType.Rgba8888) ?? throw new InvalidOperationException("Cannot wrap GPU framebuffer");
        }
        catch { Dispose(); throw; }
    }

    public void Draw(Visual visual)
    {
        DrawingContextHelper.RenderAsync(canvas!.Canvas, visual).GetAwaiter().GetResult();
        gr!.Flush();
        gr.Submit();
    }

    public void Dispose()
    {
        canvas?.Dispose(); target?.Dispose(); gr?.Dispose(); gl?.Dispose();
        if (display != 0)
        {
            EGL_MakeCurrent(display, 0, 0, 0);
            if (surface != 0) EGL_DestroySurface(display, surface);
            if (context != 0) EGL_DestroyContext(display, context);
            EGL_Terminate(display);
        }
        if (device != 0) EGL_ReleaseDeviceANGLE(device);
    }
}
