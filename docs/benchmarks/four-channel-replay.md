# 四通道离屏历史平移：首个对照基线

**测什么**：数据已载入后，把同一段四通道历史从左往右平移，在 CPU 位图上绘制一帧的耗时。不采集新数据，不测屏幕刷新、设备延迟或 GPU。请不要用本表换算桌面 FPS 或推断对所有负载更快。

## 在自己的机器上复跑

从仓库根目录执行 `./benchmarks/Replay/Compare.ps1`（PowerShell）。默认 Release 构建并跑 5 轮，轮换启动顺序；每个引擎在独立进程中运行。输出在 `artifacts/replay/<时间>/`，包含每轮每库的 PNG、逐帧计时 JSON、输入 SHA-256 和汇总 `results.json`。CI 只跑 1 轮检查输入和截图，无机器相关时间门槛。

- 每路载入 **1,011,776 点**，显示 **1,000,000 点**；24 个视口，每次前进 512 点。采样率 500 kSa/s，1920×1080、同一纵轴范围 −1..2 V、相同线色和 1 px 线宽；关闭坐标装饰、网格、游标和图例。
- 输入来自同一个确定性发生器，使用原始交错 float 字节的 SHA-256 对照。三者都在原始数据上保留 CH1 的单采样 1.80 V 尖峰、CH4 的缺口。脚本验证首帧对应像素，检查缺口两侧都有蓝色波形、中间没连线；这不是全图逐像素等价证明。
- **PlotSharp**：真实 `WaveformView` + `RenderTargetBitmap`（Avalonia 12.1.4 / SkiaSharp 3.119.4），在一个锁定的窗口内查询四个通道。
- **ScottPlot 5.1.59**：使用预索引的 `SignalConst`，在完整有效段上绘制，已知缺口处拆段，保留绝对 X 偏移。通过 `Plot.Render` 画到 CPU Skia surface。
- **OxyPlot 2.2.0**：`LineSeries` 使用内建 `Decimator.Decimate`、`MinimumSegmentLength=0`、`PreferGeometricAccuracy`，不加标记，通过官方 SkiaRenderContext 画到 CPU surface。OxyPlot 适配器使用 SkiaSharp 2.88.9，和另外两库隔离加载。
- 数据准备/建索引/对象构造单独记录 `setupMs`，不计入帧时间；首 5 帧预热，接着计 24 帧。PNG 编码、落盘和验图不计时。引擎、抗锯齿、运行时分层编译和后台负载仍可能产生差异。

## 本机实测：2026-11-18

Ryzen 7 5800H，Windows x64 build 26200，.NET 11.0.0，Release。[五轮原始数据与输入哈希](four-channel-replay.json)。表中每轮 P95 是这一轮 24 帧的第 23 个排序值；最后取五轮 P95 的中位数，不是汇总帧池的 P95。

| 引擎 | 五轮 P95 的中位数 | 单轮 P95 最小–最大 | 15 张图中该引擎的保真检查 |
| --- | ---: | ---: | ---: |
| PlotSharp | 15.889 ms | 11.706–31.880 ms | 5/5 |
| ScottPlot SignalConst | 52.677 ms | 33.784–98.391 ms | 5/5 |
| OxyPlot LineSeries | 86.677 ms | 73.272–102.229 ms | 5/5 |

在这台机器和这段历史回放上，PlotSharp 的离屏帧时间较短，但仍有慢帧。真实窗口、高 DPI、多实例、持续写入时的锁等待和长时间运行需分别测量。
