# 放大视图：哪些绘制工作可以不做？

[上一轮的批次时间线](zoom-composition.md)把两类停顿分开：一种主要在等渲染线程处理前批，另一种在前批处理后 UI 仍未开始绘制。本轮只改 Avalonia 绘制内容，**不改 UI 优先级、采集、输入频率、后台线程或渲染后端**。不以某一次更低的峰值宣称解决所有卡顿。

- **默认改动：视口外剔除。** 放大到逐样本可辨时，如果整路所有投影点严格位于绘图区的同一侧，且控件开启裁切，就不构造该路几何。先看第一个点，通常在屏内的通道不用扫描。留足圆点半径、描边尖角和抗锯齿的空间；两个端点在不同侧时，仍绘制穿过视口的线。部分出界只省掉不可见的圆，不删除连线端点。源数据、选点和光标读数没有变。
- **可选改动：将互不接触的圆放进一个填充路径。** `WaveformView.BatchSampleMarkers`（XAML 可绑定）默认 `false`。本机四路、每路 110 个有限且可见样本时，440 条标记指令最多变成 4 条，四条波形描边照旧。每个圆仍使用 2 DIP 半径、波形线仍为 **1 个物理像素**。少于 16 个点、点间距太小或全览模式保留逐圆路径。**指令变少不等于绘制时间等比减少**，图形后端仍需填充整条路径。

在 Demo 的波形区**右键 → 合批绘制采样点（实验）**，不必重新冻结或放大就能原位比较。不更改使用控件的宿主配置。

## 怎样测

Windows x64、.NET 11.0.100 Release、Avalonia 12.1.4；本节的原生窗口采集均显式使用 `--low-latency`，不能直接外推到其他窗口组合模式、GPU 或刷新率。四路实时跟随、每路 110 点、1392 × 464 绘图区，按目标 1000 Hz 给探针自己的窗口投递 6 秒移动。轮换先后顺序；保留每个成功轮次，不将超时、光标离场、缺报告当作零。

- `narrow`：纵轴固定为 **−0.1…0.1 V**，A 为 `67fc409` 生产代码 + 同口径探针，B 为提交版的默认剔除，两边均未启用标记合批；保持相同信号和控件布局。
- `zoom`：默认纵轴 **−1…2 V**，A/B 为同一提交版进程配置，唯一绘制差异是合批关/开。另有同一实现的一组独立 PresentMon 采集（最终清理前，未缓存控件的裁切属性读取）；不要将两组时间戳配对。本机桌面负载会变化，重点看重复性，不把进程间波动说成因果。
- “记录 P95”是 UI 生成**所有曲线几何**的耗时，不含取点/呈现；“起步最长”是 6 秒测量开始后前 500 ms 内**完成**的最长合成绘制段；“绘制 P95”是全窗口的合成绘制墙钟；“请求 P95”是每个可完整配对的重绘请求到下次进入波形 Render。屏幕显示单看 PresentMon。单位均为 ms。

## 最终 Release，3 对交错实测/场景

| 场景/轮次 | 记录 P95 | 起步最长 | 绘制 P95 | 请求 P95 | >30 ms 请求/完整配对 | 游标间隔 P95 |
|---|---:|---:|---:|---:|---:|---:|
| narrow A1 | 0.521 | 45.01 | 1.53 | 28.02 | 9/243 | 33.47 |
| narrow A2 | 0.817 | 3.39 | 2.04 | 33.21 | 31/225 | 33.78 |
| narrow A3 | 0.589 | 43.75 | 1.62 | 32.96 | 17/242 | 33.61 |
| narrow B1 | 0.135 | 37.37 | 1.54 | 28.87 | 10/247 | 33.40 |
| narrow B2 | 0.164 | 50.93 | 1.58 | 31.55 | 17/242 | 33.56 |
| narrow B3 | 0.152 | 39.15 | 1.43 | 31.73 | 13/239 | 33.70 |
| zoom A1 | 0.558 | 43.06 | 2.88 | 39.77 | 29/228 | 41.47 |
| zoom A2 | 0.800 | 46.05 | 3.86 | 44.84 | 40/187 | 47.70 |
| zoom A3 | 0.518 | 46.25 | 3.10 | 36.86 | 32/220 | 41.48 |
| zoom B1 | 1.239 | 6.83 | 4.43 | 33.13 | 26/240 | 35.02 |
| zoom B2 | 1.499 | 5.47 | 5.52 | 34.62 | 21/224 | 41.53 |
| zoom B3 | 1.275 | 5.34 | 4.56 | 30.85 | 13/238 | 33.73 |

**默认剔除：** 三轮几何记录 P95 的中位数从 **0.589 ms 到 0.152 ms**（少约 74%）。这是狭窄纵轴条件下绘图记录的收益，不是整帧或显示延迟降低相同比例。

**只切换标记合批：** 三轮起步最长合成段的中位数从 **46.05 ms 到 5.47 ms**；全轮合成绘制 P95 中位数却从 **3.10 ms 到 4.56 ms**。独立 PresentMon 三对中，逐圆的 >40 ms 显示间隔为 **91/1152**，合批为 **101/1167**。未观察到整体显示长间隔稳定减少，故不把合批作为默认优化，也不调整线宽或降低读数刷新率来美化结果。该实验不能定位另一类“上批已处理但 UI 仍迟到”的调度等待。

## 复跑

[逐轮原始 JSON 与独立的 PresentMon CSV](zoom-marker-runs/)。最终验证 `release-*` 只采集应用时钟，没有显示数据；`verify-zoom-*` 则有同名前缀的 JSON 和 CSV。分析器不在没有 CSV 时猜测显示延迟。

```powershell
dotnet build PlotSharp.sln -c Release
dotnet test tests/PlotSharp.Tests -c Release --no-build
python -B -m unittest discover -s benchmarks/Present
$probe = 'benchmarks/PointerSweep/bin/Release/net11.0/PointerSweep.exe'
& $probe 1000 live-zoom --low-latency --composition-stages --narrow-range --report narrow.json
& $probe 1000 live-zoom --low-latency --composition-stages --batch-markers --report zoom-batch.json
# 删去 --batch-markers 做同一二进制的逐圆对照；--narrow-range 只改变探针纵轴。
./benchmarks/Present/Capture.ps1 -PointerExe $probe -PresentMonExe <PresentMon.exe> -OutputDirectory artifacts/zoom-batch -CompositionStages -BatchMarkers
python -B benchmarks/Present/marker_summary.py docs/benchmarks/zoom-marker-runs/verify-zoom-batch-1.json.gz docs/benchmarks/zoom-marker-runs/verify-zoom-batch-1.csv.gz
```

复建 `narrow` 的历史对照时，在独立目录检出 `67fc409`，只复制本版 `benchmarks/PointerSweep/Program.cs` 到旧探针并去掉 `view.BatchSampleMarkers = batchMarkers;` 一行（旧库尚无此属性，不传 `--batch-markers`），再按上面的 Release 命令构建；不要把本版控件复制进去。

正确性测试把分散的圆逐个与原生 `DrawEllipse` 参考像素比较（1×、1.5×、2× 输出采样；不宣称逐像素完全相同）。另外验证视口外同侧、两端均不可见但连线穿屏、关闭裁切、缺样孤点，以及在 Demo 切换选项后数据源和控件大小不变。
