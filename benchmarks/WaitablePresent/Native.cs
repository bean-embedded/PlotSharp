using System.Runtime.InteropServices;

namespace PlotSharp.WaitablePresent;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    private const string Dll = "plotsharp_presenter";
    [DllImport(Dll)] internal static extern nint window_open(int width, int height, out Point origin);
    [DllImport(Dll)] internal static extern void pump_messages();
    [DllImport(Dll)] internal static extern void window_close(nint hwnd);
    [DllImport(Dll)] internal static extern int presenter_open(nint hwnd, int width, int height, int maxLatency, int columnTrial, out nint presenter);
    [DllImport(Dll)] internal static extern int wait_slot(nint presenter);
    [DllImport(Dll)] internal static extern void upload_pixels(nint presenter, nint pixels, int pitch);
    [DllImport(Dll)] internal static extern int submit(nint presenter, int interval);
    [DllImport(Dll)] internal static extern void upload_columns(nint p, int slot, int count, int height, [In] uint[] pixels, int pitch, int offset);
    [DllImport(Dll)] internal static extern void copy_columns(nint p, int slot, int count, int height, int x);
    [DllImport(Dll)] internal static extern int submit_columns(nint p, int interval, int width, int height, int shift, int dirtyColumns);
    [DllImport(Dll)] internal static extern void presenter_close(nint presenter);
    [DllImport(Dll)] internal static extern nint gpu_device(nint presenter);
    [DllImport(Dll)] internal static extern nint gpu_backbuffer(nint presenter);
}
