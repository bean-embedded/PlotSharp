# 0.1.0 在 Windows 上的实时曲线验收

测量对象是 .NET 11 的 `PlotView`。四路共享采样时钟，每路每秒写入 100 万个 `float`，保留并显示最近 10 秒。每条曲线开启 `UsePeakEnvelope`。独立包宿主使用公开接口还原依赖、录制工作集、重开并核对原始读数。[接入与包验证](../integration.md)

## Windows x64 安装包验收

2026-11-23，在同一开发机通过两个 `0.1.0` NuGet 包还原独立窗口宿主，打开 `UseWindowsPresentation`。四路各 1 MSa/s，保留十秒，每轮在普通窗口内连续 60 秒扫动读数线。主屏 60 Hz、150% 缩放，绘图区 1920 × 1080 物理像素，使用集成显卡首选项。采集从 `AppendInterleaved` 前计时，ETW 计数实际刷新，桌面复制读取两路曲线上的互补色批号。

| 指标 | 门槛 | 第一次 | 第二次 |
| --- | --- | --- | --- |
| UI 记录 P95 | ≤12 ms | 1.00 ms | 1.06 ms |
| 可见延迟 P95 上界 | ≤50 ms | 26.33 ms | 33.19 ms |
| 漏刷新 | <1% | 12 / 3598（0.33%） | 10 / 3598（0.28%） |
| 直接读到的不同批号 | ≥95% | 3589 / 3600 | 3570 / 3600 |

两轮各接收每路 7200 万个样本（含预填与预热），保留 1000 万个。单独的实窗测试使用系统鼠标，完成十轮挂载、调整尺寸、通道显隐、读数、A/B 拖动、平移、滚轮缩放和卸载。下文的八小时报告覆盖采集和离屏绘制。[两个包测试轮次的原始数据](v010-windows-package-runs.zip)

在交互式开发机上从包复测，先构建 Release，然后执行以下命令。`$hostExe` 取包验证脚本输出的独立窗口路径，`$observer` 和 `$presentMon` 分别为桌面复制观察器和 PresentMon 2.6.0。

```powershell
./tests/PackageConsumer/Verify.ps1 -WindowsDesktop
$env:PLOTSHARP_PLOT_TRIAL = 'product'
python benchmarks/DesktopDisplay/run.py $hostExe $observer artifacts/package-window-run --observer-method dxgi-duplication --low-power-gpu --panel-hz 60 --seconds 60 --presentmon $presentMon
python benchmarks/DesktopDisplay/analyze.py artifacts/package-window-run
```

## 默认合成路径与采集长稳基线

Windows x64 build 26200，Ryzen 7 5800H，.NET SDK 11.0.100，Avalonia 12.1.4，Release。主屏 2560 × 1600，缩放 150%，绘图区实测 1920 × 1080 物理像素。窗口优先选用 `LowLatencyDxgiSwapChain`。

| 测量 | 目标 | 2026-11-23 开发机实测 | 结果 |
| --- | --- | --- | --- |
| UI 线程生成绘图指令的 P95 | ≤12 ms | 8.45 ms | 通过 |
| 批就绪到含该批的窗口出现在桌面的 P95 | ≤50 ms | 桌面回读上界 63.01 ms | 未通过 |
| 物理 60 Hz 的漏刷新比例 | <1% | 132 / 3598 个刷新周期，3.67% | 未通过 |
| 四路连续采集 | 8 小时 | 28800.028 秒，480 条分时记录及结束记录 | 通过 |

长稳于北京时间 11 月 23 日 00:23 至 08:23 运行。每路累计接收 288.1 亿点，保留 1000 万点并按预期覆盖 288 亿点。四路批末标记通过 950171 次抽查。进程峰值工作集为 311.70 MB，八个小时的私有内存中位数介于 237.10 至 237.43 MB。

长稳结束后的 60 Hz 桌面轮测量了 60 秒。观察器直接读到 3488 / 3600 个不同批号，全部批次都被可见窗口覆盖。PresentMon 记录了 3597 次提交、72 次丢弃和 0 个未知显示状态。日志使用带 BOM 的 UTF-16 编码，包含正常结束标记。[正式轮原始记录及核验结果](v010-acceptance-runs.zip)

另一次 120 Hz 主屏、每秒 60 批的对照中，UI 记录 P95 为 5.51 ms，可见延迟上界 P95 为 20.04 ms，桌面读到 3599 / 3600 个不同批号。[120 Hz 原始记录](v010-desktop-120hz.zip)

这次 132 个漏刷新周期的逐帧归因、桌面回读开关对照与全屏宿主对照见[窗口呈现排查](refresh-slot-investigation.md)。

## 如何复测桌面

在支持 60 Hz 的 Windows 主屏上运行。需要 .NET 11、Python 3、MSVC 开发者命令行和 PresentMon 2.6.0。以下命令在仓库根目录的开发者 PowerShell 中执行，最后一个参数指向本机的 PresentMon。输出目录选新名字。

```powershell
dotnet build PlotSharp.sln -c Release
New-Item -ItemType Directory -Force artifacts/desktop-tools | Out-Null
cl /nologo /EHsc /std:c++17 /O2 benchmarks/DesktopDisplay/observer.cpp /Foartifacts/desktop-tools/observer.obj /Feartifacts/desktop-tools/observer.exe user32.lib gdi32.lib
python benchmarks/DesktopDisplay/run.py benchmarks/DesktopDisplay/bin/Release/net11.0/PlotSharp.DesktopDisplay.exe artifacts/desktop-tools/observer.exe artifacts/desktop-run --seconds 60 --panel-hz 60 --presentmon C:/tools/PresentMon-2.6.0-x64.exe
python benchmarks/DesktopDisplay/analyze.py artifacts/desktop-run
```

脚本等待 Windows 会话解锁，将主屏暂时切到 60 Hz 并核对绘图区采样位置。窗口预填四路各 1000 万点，色标校准后预热 2 秒，测量 60 秒，共 3600 批。每批每路按序号差写入 16666 或 16667 点，每个完整采集秒写满 100 万点。完成或异常退出时脚本恢复原刷新率。

- UI 指标由 `PlotView.Render` 提供，覆盖投影、坐标轴和几何指令记录。
- 同一张图中前两路曲线的填充色编码了当前窗口末端的批号。观察器回读两个互补像素，只保存 QPC 和解码后的编号。批次时钟从调用 `AppendInterleaved` 前起算，终点取桌面回读完成时间。若跳过批号，只有后续已观测窗口仍含该批全部样本时，才用它给出首次可见的保守上界。`readyToIdenticalP95Ms` 另外统计读到原批号的样本。
- PresentMon 按图表进程、交换链及稳态 QPC 区间统计 Windows 记录的显示时刻。按相邻显示间隔估算相隔几个刷新周期，漏掉的刷新周期计入分子，稳态首尾一同计入。报告另列丢弃的 Present 次数，此计数的单位是提交。
- `analysis.json` 列出所有结果和未通过原因。正式轮要求原始时钟齐全、窗口覆盖全部批、颜色有效且至少 95% 批号被直接读到，才能评价时延分布。三个性能目标取自上表。仪器精度以 Windows 桌面和交换链为界，面板像素响应需要光学仪器测量。

## 如何复测连续采集

```powershell
dotnet run --project benchmarks/Soak -c Release --no-build -- 28800 artifacts/soak/candidate-eight-hours.jsonl --peak-envelope
python benchmarks/Soak/verify.py artifacts/soak/candidate-eight-hours.jsonl
```

该进程每 20 ms 写四路各 20000 点，用 `PlotView` 离屏绘制并读取批末的四路标记。含预填在内，每路最终应收到 **28,810,000,000** 点，保留 **10,000,000** 点，覆盖 **28,800,000,000** 点。核验器检查分时记录、接受序号、保留计数及抽查次数，输出每小时工作集、私有内存、托管堆中位数和 GC 计数。正式桌面轮在长稳进程结束后单独运行。
