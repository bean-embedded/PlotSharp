# Avalonia 窗口中的可等待交换链与实时游标

2026-11-23，当前 Windows 开发机，主屏物理 60 Hz。四路各 1 MSa/s、每路保留十秒、1920×1080 绘图区，两秒预热后每轮测量 60 秒。代码位于 Windows 性能实验宿主。普通 Avalonia 窗口通过 `NativeControlHost` 承载同进程的子 HWND。后台线程等待交换链槽位，UI 线程取得最新批次和指针位置，使用同一视口绘制曲线、坐标轴、网格、A/B 固定参考标记和样本读数线，然后提交整帧。

| 场景 | 桌面观察方式 | 漏刷新周期 | 批就绪到桌面回读 P95 上界 | 直接读到的批号 | 游标画面更新间隔 P95 |
| --- | --- | ---: | ---: | ---: | ---: |
| 原生独立窗口 1 | GDI | 18 / 3598（0.50%） | 74.55 ms | 36.86% | 16.72 ms |
| 原生独立窗口 2 | GDI | 24 / 3598（0.67%） | 78.83 ms | 35.50% | 16.73 ms |
| 原生独立窗口 1 | 桌面复制 | 22 / 3598（0.61%） | 35.05 ms | 99.39% | 16.71 ms |
| 原生独立窗口 2 | 桌面复制 | 24 / 3598（0.67%） | 33.00 ms | 99.33% | 16.71 ms |
| Avalonia 嵌入子窗口 1 | 桌面复制 | 35 / 3598（0.97%） | 32.21 ms | 99.06% | 16.72 ms |
| Avalonia 嵌入子窗口 2 | 桌面复制 | 24 / 3598（0.67%） | 27.79 ms | 99.31% | 16.72 ms |

两轮嵌入场景均通过漏刷新率小于 1%、可见延迟 P95 ≤50 ms 及像素直接覆盖率 ≥95% 的门槛。第一轮距离漏刷新门槛仅一个周期，再漏一个即为 36 / 3598。每轮每路接收 7200 万点，保留 1000 万点。普通 Avalonia 合成路径在同样的低功耗 GPU 首选项和桌面复制观察器下测了一轮，漏刷新为 286 / 3598（7.95%），桌面回读 P95 为 157.94 ms。

## 核验方法

- 自动扫动通过测试窗口私有消息投递位置，窗口线程记录收到的序号、坐标及 QPC。手动模式接收真实 `WM_MOUSEMOVE` 和 `WM_MOUSELEAVE`。两者共用指针位置传递和 `PlotView` 样本查询。呈现时取最近一次位置，自动测试的指针轨迹覆盖中间 80% 绘图区。
- 每帧保存采集批号、被选指针的序号和四通道原始读数。核验器按绝对样本序号与输入信号逐通道复算。ETW 的 Present 入口须落在对应提交的时间区间内。两轮嵌入场景中，窗口收到最近一次所用输入到系统记录显示的 P95 分别为 18.38、18.39 ms。将被合并的输入计入，到首次显示包含该输入或更新位置的帧，P95 为 31.52、31.47 ms。
- 短测在打开和关闭游标的相同终态批次截取绘图区，差异仅覆盖读数线所在的两列，贯穿 1080 像素高度。归档保存了差异范围、读数和摘要。
- 桌面复制观察器在同一张桌面纹理上读取曲线末端两个互补色像素。用于验收的时刻取 GPU 回读完成后的 QPC，另行校验桌面图像的源时间和累计帧数。GDI 与桌面复制沿用相同的性能、色标和日志完整性门槛。桌面复制轮向图表和观察器两个测试进程临时指定低功耗 GPU 首选项。两组测量同时改变了观察方式和 GPU 首选项。

[七轮原始记录、逐帧输入、核验结果与像素摘要](embedded-cursor-runs.zip)

## 手动预览

在 Windows x64 开发者 PowerShell 中使用 .NET 11、MSVC 或 MinGW-w64 构建。启动后移动鼠标可查看读数线，预览运行 60 秒，也可关闭窗口提前退出。

```powershell
./benchmarks/WaitablePresent/Build.ps1 -OutputDirectory artifacts/embedded-host
./artifacts/embedded-host/PlotSharp.WaitablePresent.exe --preview
```

## 复跑正式轮

在交互桌面运行，将 `$presentmon` 设置为 PresentMon 2.6.0 的路径。每轮使用新的输出目录。

```powershell
$env:PLOTSHARP_FRAME_HOST = 'embedded'
$env:PLOTSHARP_FRAME_TRANSPORT = 'plot-cache'
$env:PLOTSHARP_FRAME_POINTER = 'sweep'
$env:PLOTSHARP_FRAME_ORDER = 'wait-first'
$env:PLOTSHARP_MAX_LATENCY = '1'
$env:PLOTSHARP_PRESENT_INTERVAL = '0'
python benchmarks/DesktopDisplay/run.py artifacts/embedded-host/PlotSharp.WaitablePresent.exe artifacts/embedded-host/duplication.exe artifacts/embedded-run --low-power-gpu --observer-method dxgi-duplication --panel-hz 60 --seconds 60 --presentmon $presentmon
python benchmarks/WaitablePresent/verify.py artifacts/embedded-run
```

解压归档后对 `embedded-A` 和 `embedded-B` 运行同一核验器即可复算。`full-dup-retry` 使用 `benchmarks/DesktopDisplay/verify_plot.py`。短测像素校验入口为 `benchmarks/WaitablePresent/check_cursor_pixels.py`，需要 Pillow。
