using System.Diagnostics;
using System.Runtime.InteropServices;

// Win32 专用的可选诊断；只读当前线程计数器，不遍历系统线程，也不要求管理员权限。
internal sealed class RenderThreadCpuProbe
{
    [DllImport("kernel32")] private static extern nint GetCurrentThread();
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32")] private static extern bool GetThreadTimes(nint thread, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32")] private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);

    private readonly record struct Sample(uint Id, long Qpc, long Kernel, long User, ulong Cycles);
    internal readonly record struct Delta(uint threadId, long updateEndQpc, long cpu100ns, ulong cycles);
    private Sample? _update;

    private static Sample? Read(long qpc)
    {
        var thread = GetCurrentThread(); // 伪句柄，无需 CloseHandle。
        if (!GetThreadTimes(thread, out _, out _, out long kernel, out long user) || !QueryThreadCycleTime(thread, out ulong cycles)) return null;
        return new(GetCurrentThreadId(), qpc, kernel, user, cycles);
    }

    public void OnUpdateEnd() => _update = Read(Stopwatch.GetTimestamp());

    public Delta? OnRenderEnd(long endQpc)
    {
        // 单目标的 Update 后紧接 Render；若目标跳过绘制，下一次 Update 会覆盖旧样本。
        var start = _update;
        _update = null;
        if (start is not { } a || Read(endQpc) is not { } b || a.Id != b.Id || a.Qpc > b.Qpc ||
            a.Kernel > b.Kernel || a.User > b.User || a.Cycles > b.Cycles) return null;
        return new(b.Id, a.Qpc, (b.Kernel-a.Kernel) + (b.User-a.User), b.Cycles-a.Cycles);
    }
}
