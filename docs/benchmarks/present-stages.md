# 慢帧在哪里：把提交、渲染就绪和显示分开

**先说结论：** 在上轮最慢的 B2 全览（四路 1080p）里，下一帧迟迟没有显示，主要不是「早已画好却一直等显示」。163 次显示间隔超过 40 ms；从上一帧显示起算，到第 30 ms 时有 **161 次已经调用 Present 但还没 Ready**，另 2 次尚未调用 Present。到第 40 ms 则已有 126 次 Ready，说明最后等待显示也确实存在。**Ready 之前不等于 GPU 一直在算**；本轮用两点线替换复杂描边，GPU 活跃时间有下降，而显示长间隔没有稳定减少。没有修改生产控件，也没有启用 Skia 自绘。

## 读数的含义

PresentMon 2.6.0 的 v1 CSV 同一条记录给出 Present 入口 P、就绪 R 和系统观测的显示 D。见 [v1 起点/Ready/GPU 活跃的实现](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorAnimation.cpp#L158-L166) 和 [显示时间的实现](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/IntelPresentMon/CommonUtilities/mc/MetricsCalculatorDisplay.cpp#L14-L34)。

- `P→R = msUntilRenderComplete`，**不是**纯 GPU 执行时间。`R→D = msUntilDisplayed − msUntilRenderComplete`，逐行相减后再取分位数。`msGPUActive` 和 `msInPresentAPI` 是辅助观测，可能与上述区间重叠，不能相加。
- `P→D` 是**单次 Present 的时延**；`Dᵢ − Dᵢ₋₁` 是**相邻两次显示的间隔**。对过长间隔，在「上一帧 D + 20/30/40 ms」查看**下一张实际显示的画面**当时有没有提交、有没有就绪。这些是诊断截点（20 ms/采集批），不是假定显示器的刷新周期。
- 仅按 PID、交换链及稳态 QPC 区间分析，排除 dropped 和越界；若有显示状态未知的记录，宁可不报告该链的相邻间隔归因。若 R 缺失/无效，不当成零等待。UI 帧、鼠标事件、ETW Present **没有共享帧号**：不按时间最近认领，不把上述时延说成输入到光子的延迟。

## 拆回上轮数据：没有用换机器或换构建后的结果替 B2 解释

下表是[上轮保存的四对原始记录](dense-runs/)。除计数外均为各轮独立的 P95，单位 ms。

| 轮次 | UI 请求→开始绘制 | P→R | R→D | GPU 活跃 | 显示间隔 | >40 ms 的间隔 / 全部 |
|---|---:|---:|---:|---:|---:|---:|
| A1 旧版 | 6.95 | 26.68 | 7.07 | 7.91 | 33.33 | 50 / 2985 |
| B1 优化版 | 0.18 | 15.33 | 7.55 | 6.54 | 33.35 | 42 / 3051 |
| **B2 同一优化版** | **15.26** | **31.57** | **8.22** | **9.66** | **41.58** | **163 / 2930** |
| A2 旧版 | 0.38 | 16.14 | 7.75 | 6.67 | 33.36 | 63 / 3052 |

B2 里实际有一段 **41.63 ms** 的显示空档：以上一次显示为零，下一帧在 **16.54 ms** 调用 Present，**36.93 ms** 渲染就绪，**41.63 ms** 显示。这段空档在 30 ms 时还不是「只差刷新」。从另一个角度看，B2 有 251 个单帧 `P→D > 30 ms`，**251/251** 都是 `P→R` 比 `R→D` 长。它们不是上面 163 个相邻间隔的同一个集合。

UI 端也有独立的等待：B1/B2 请求→开始 P95 从 0.18 升至 15.26 ms。不能断言某个 ETW 慢帧正好对应某次 UI 等待，也不能单凭这些列在驱动排队、线程调度与合成器之间定责。

## 对照：只把最终提交的四条曲线换成两点线

同一 `7ae64cd`、.NET 11 Release、Windows x64 build 26200、Ryzen 7 5800H、`--low-latency`。每次新开进程，1920×1080 物理绘图区，每路 1 MSa/s，显示最近 1000 万点，测 60 秒。**F** = 正常路径；**L** = 实验副本，真实输入、取点和完整 `StreamGeometry` 构造都照旧，只把最终提交物换成四条随帧移动的两点描边（仍用 Avalonia）。这不是视觉等价的优化，只用于隔离复杂路径的下游成本；不能把两种构建的差全算作 GPU 时间。

| P95（ms），按运行顺序 | F1 完整 | L1 两点 | L2 两点 | F2 完整 |
|---|---:|---:|---:|---:|
| 锁内取点 | 4.80 | 4.26 | 4.36 | 5.09 |
| UI 记录 | 5.90 | 5.48 | 5.73 | 6.51 |
| GPU 活跃 | 8.85 | 6.18 | 6.35 | 7.98 |
| P→R | 17.12 | 14.10 | 15.50 | 16.48 |
| R→D | 7.94 | 7.85 | 8.14 | 8.26 |
| 相邻显示间隔 | 33.36 | 33.34 | 33.34 | 33.36 |
| >40 ms 的间隔 / 全部 | 35 / 3054 | 29 / 3056 | 53 / 3059 | 46 / 3050 |

四轮都是 3000/3000 个采集批进入过 UI 窗口，且每轮实际显示超过 3000 帧；两点线对照不是空窗口或停止更新。它降低了活跃绘制负担，但没消除长间隔。新四轮未重现历史 B2 的 41.58 ms 显示间隔 P95，不用历史 B2 与新 L 单轮算「收益」。

## 放大后快速扫鼠标：与稠密全览不是同一个慢点

用正式 Demo 的正常绘制路径，实际滚轮放大到每路 **110 点**，绘图区 **1392×464**，各用新进程对探针自己的窗口投递 6 秒 `WM_MOUSEMOVE`，目标 1000 Hz。实际每轮收到 3142–3309 次，不冒充 1000 Hz 硬件输入。仅对扫动区间的同一 PID 交换链分解；包含游标等界面更新，不假定每次显示都有新样本。Z1–2 仅取区间；Z3–4 加入输入送达与 Avalonia UI 记录时间戳；Z5–6 再加入控件的失效请求与 Render 开始时间戳。数据在扫动结束后才落盘。

| 轮次 | 显示间隔 P95，ms | >40 ms 个数 / 间隔数 | 长间隔从扫动开始后第几 ms 起 | 长间隔，ms | 上次显示→下次 Present，ms | 该次 Present→Ready，ms |
|---|---:|---:|---:|---:|---:|---:|
| Z1 | 16.68 | 1 / 624 | 144.52 | 83.32 | 72.09 | 2.70 |
| Z2 | 16.66 | 1 / 667 | 144.21 | 41.61 | 32.59 | 3.43 |
| Z3 | 16.67 | 1 / 652 | 169.04 | 41.63 | 32.72 | 3.00 |
| Z4 | 16.70 | 1 / 612 | 100.94 | 41.62 | 37.93 | 1.84 |
| Z5 | 16.69 | 0 / 629 | — | — | — | — |
| Z6 | 16.67 | 1 / 654 | 90.14 | 49.91 | 34.64 | 8.70 |

**5 个长间隔都在这次扫动起步时，且大部分时间花在下一次 Present 之前。** 在 Z3、Z4、Z6 的提交前空档内，控件仍分别收到了 **16、21、17** 次鼠标移动；最大输入送达间隔分别为 2.91、2.58、3.06 ms，而三个空档内的 UI 绘制完成记录都是 **0**。Z6 的单控件时间线更具体：以上一显示为零，**−3.35 ms** 已发出失效请求，**+43.97 ms** 才再次进入 `WaveformView.Render`，相隔 **47.32 ms**。同一段里下一次 Present 在 **+34.64 ms**，甚至早于这次 Render，所以不能把那条 Present 说成这次 Render 的画面。

这把鼠标场景的排查点缩到了 **UI 仍在收输入，但下一轮绘制没有及时开始**，而非认定所有卡顿都是 GPU 在描边。六轮短测不代表用户所有卡顿都在开始时；亦未证明是调度优先级、合成器正在等前一帧、JIT 或某个驱动造成。下一步优先跟踪这一小段的 Avalonia 帧调度/合成提交，不先换后端、关抗锯齿或改变波形精度。

## 复核

```powershell
# 不需要重新开窗口就可复查历史慢轮、鼠标慢帧与 UI 请求等待。
python benchmarks/Present/stage_summary.py docs/benchmarks/dense-runs/B2.json.gz docs/benchmarks/dense-runs/B2.csv.gz
python benchmarks/Present/stage_summary.py docs/benchmarks/present-stages-runs/zoom-6.json.gz docs/benchmarks/present-stages-runs/zoom-6.csv.gz
python -B -m unittest discover -s benchmarks/Present

# Windows + .NET 11 + PresentMon 2.6.0；不要遮挡测量窗口。所有替换都发生在 artifacts 下的新副本。
./benchmarks/Present/CompareTraceCost.ps1 -Revision 7ae64cd -PresentMonExe <PresentMon.exe> -Seconds 60
# 鼠标场景用含 --report 选项的当前构建：
dotnet build benchmarks/PointerSweep -c Release
./benchmarks/Present/Capture.ps1 -PointerExe benchmarks/PointerSweep/bin/Release/net11.0/PointerSweep.exe -PresentMonExe <PresentMon.exe> -OutputDirectory artifacts/my-zoom
```

[本轮四个绘制对照和六个鼠标窗口的原始 PID/QPC JSON 与 PresentMon CSV（gzip）](present-stages-runs/)。两点线二进制仅供诊断，不进入库和正式 Demo。

后续：[放大后第一次扫动为何等几十毫秒才进入 Render？批次、渲染线程和读数对照](zoom-composition.md)。
