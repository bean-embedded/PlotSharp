# 普通窗口 Present1 滚动提交实测

2026-11-23，Windows 开发机，物理 60 Hz。在同一张缓存纹理上比较两种提交方式，验收目标为漏刷新率小于 1%、批就绪到桌面可见的 P95 不超过 50 ms。按桌面实测口径，还要求直接读到至少 95% 的批号。

| 轮次 | 提交方式 | 漏刷新周期 | 桌面覆盖延迟 P95 上界（ms） | 桌面直接读到的批次 | ETW 覆盖延迟 P95（ms） | 准备并发出绘制命令 P95（ms） |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| A1 | 整帧 | 4 / 3598（0.11%） | 77.64 | 1326 / 3600（36.83%） | 22.14 | 0.105 |
| B1 | 滚动 | 135 / 3598（3.75%） | 84.54 | 1368 / 3600（38.00%） | 33.41 | 0.096 |
| B2 | 滚动 | 5 / 3598（0.14%） | 72.16 | 1364 / 3600（37.89%） | 31.55 | 0.087 |
| A2 | 整帧 | 1 / 3598（0.03%） | 77.25 | 1301 / 3600（36.14%） | 21.47 | 0.094 |

两轮整帧提交均达到漏刷新目标。滚动提交的每张稳态画面只复制 4 至 8 列，第一轮漏了 135 个周期，第二轮漏了 5 个。四轮的显示模式均为 `Hardware Composed: Independent Flip`。按相邻显示帧推算，滚动第一轮可归属的 134 个内部漏刷新周期中，118 个在检查时刻已经提交、尚未记录为渲染就绪。该分类无法进一步区分驱动执行与 GPU 排队。

滚动两轮的系统显示记录均在 50 ms 目标以内。桌面像素回读分别直接读到 38.00% 和 37.89% 的批号。在同批号匹配的子集中，从系统记录显示到首次读回完成的时间差 P95 分别为 37.91 和 25.41 ms。现有像素证据只能给出表中的可见延迟上界。两轮均未通过综合验收。

## 实验边界与核验

- 实验宿主创建带标题栏的 Win32 普通窗口。1920×1080 物理像素全部用于绘制四路真实峰值包络。采集使用 `SynchronizedWaveformBuffer`，每路 1 MSa/s，保留 10 秒，预热 2 秒后测量 60 秒。结果适用于这个独立的曲线绘图区，完整 `PlotView` 的轴、文字及交互叠加层需要另外测量。
- 按 A1、B1、B2、A2 顺序运行。两组都使用 D3D11 双缓冲 `FLIP_SEQUENTIAL`、等待槽位后取最新视口、最大帧延迟 1、同步间隔 1。两组都只查询并上传有变化的时间列，修补先前未写满的尾列。A 将环形纹理中的整个视口复制进后缓冲，然后调用 `Present1`。B 将右端变化列复制进后缓冲，并将向左滚动的目标矩形、偏移和右端脏矩形传给 `Present1`。每帧都记录批号、提交参数和返回值。
- 色标直接绘在 CH1、CH2 的新样本包络上。短测从桌面分别取得 46 张整帧图和 50 张滚动图，对所有图验证两条曲线横贯 1920 列的批号历史。两组共同采到批次 0、7、108、300，四对完整图像的 SHA-256 均一致。7 和 108 覆盖部分尾列。校验只保存摘要。
- 每个正式稳态提交的 QPC 时间区间与同窗口交换链的 ETW 入口逐帧核对。按显示时间间隔估算漏刷新周期。ETW 列使用系统记录的显示时间，桌面列使用像素读取完成时间。两者都从采集批次就绪开始计时。对跳过的批号，逐批检查后继图像显示的时间列仍覆盖该批全部样本。每轮 3600 批全部获得覆盖，四路各接收 7200 万点，保留 1000 万点。

[四轮原始记录、核验结果与短测像素摘要](scroll-present-runs.zip)

## 复跑

在 Windows x64 交互桌面执行。使用 .NET 11、MSVC 或 MinGW-w64、Python、PresentMon 2.6.0。短测需要 Pillow。将 `$presentmon` 设置成本机的 PresentMon 可执行文件路径，为每次实验使用新的输出目录。

```powershell
$root = 'artifacts/scroll-trial'
./benchmarks/WaitablePresent/Build.ps1 -OutputDirectory "$root/host"
$chart = "$root/host/PlotSharp.WaitablePresent.exe"
python benchmarks/WaitablePresent/check_scroll_pixels.py $chart "$root/proof"
$env:PLOTSHARP_FRAME_ORDER = 'wait-first'
$env:PLOTSHARP_MAX_LATENCY = '1'
$env:PLOTSHARP_PRESENT_INTERVAL = '1'
foreach ($trial in 'A1','B1','B2','A2') {
    $env:PLOTSHARP_FRAME_TRANSPORT = if ($trial.StartsWith('A')) { 'columns-full' } else { 'columns-scroll' }
    python benchmarks/DesktopDisplay/run.py $chart "$root/host/observer.exe" "$root/$trial" --seconds 60 --panel-hz 60 --presentmon $presentmon
    if ($LASTEXITCODE) { throw "测量中断 $trial" }
    python benchmarks/WaitablePresent/verify.py "$root/$trial"
}
```

解压原始记录后，对单轮目录运行 `benchmarks/WaitablePresent/verify.py` 即可复算两种延迟、漏刷新率及复制列数分布。`benchmarks/DesktopDisplay/analyze.py` 使用退出码报告验收结果。
