# 从提交采样批到画面更新：刷新调度与 Windows 交换链

## 先分清两处等待

本次不改索引、采样率、画质、抗锯齿或投影。扩展 60 秒[原生压力探针](live-stress.md)，在写入返回、UI 第一次因新数据调用 `InvalidateVisual`、`WaveformView.Render` 开始、Avalonia 完成 UI 记录四处用同一个 `Stopwatch` 时钟对齐。压力进程只有一个绘图区。

- `writtenToRequestMs` **只统计** `Written <= Requested` 且后来被该帧完整覆盖的批次。写入返回晚于已有请求的批次记 `coveredAfterRequest`（含回调先被 UI 调度的竞态）；无数据重绘请求的帧记 `coveredWithoutRequest`。两类不记为零。三类计数之和等于完整覆盖的批数。
- 每次渲染只取自上次渲染以来第一个数据失效请求。`requestToRenderMs` 统计稳态推进帧，末段排空不计。原来的 `readyToRecordMs` 依然计**所有完整覆盖的批**，从生成就绪、尚未等写锁开始。各项 P95 的样本集合不同，**不能相加**。

## 同机原生窗口，固定 1920×1080 物理绘图区

.NET 11 Release / Avalonia 12.1.4，Windows x64 build 26200，Ryzen 7 5800H。四路各 1 MSa/s，源每 20 ms 提交一批，显示完整 10 秒历史。A=旧轮询+默认组合；B=批次通知+默认组合；C=B+Windows 宿主优先低延迟 DXGI 交换链。A/B 按 A1、B1、B2、A2 串行；随后 C1、C2。每次单独进程、预填、预热 2 秒、测 60 秒；六轮均不带外部 ETW 追踪。表中是各轮 P95 的范围，不混合样本。本轮 A 的更新间隔约 46 ms，不用上轮不同时间的 37 ms 替代。

| 指标 | A：轮询 | B：合并唤醒 | C：合并唤醒 + 低延迟宿主 |
|---|---:|---:|---:|
| 写入返回 → 请求（符合条件的批） | 22.60–23.23 ms | 0.47–0.50 ms | 0.16–0.19 ms |
| 请求 → 开始绘制 | 25.36–26.50 ms | 33.86–34.50 ms | 0.12–0.17 ms |
| 批就绪 → 首次完整进入 UI 记录 | 40.61–40.99 ms | 40.38–41.68 ms | **9.67–10.24 ms** |
| 相邻波形窗口推进间隔 | 46.08–46.30 ms | 45.58–45.63 ms | **23.33–23.69 ms** |
| UI 绘制记录本身 | 8.57–8.82 ms | 8.55–8.58 ms | 8.60–8.90 ms |
| 合并在同一帧更新的批数（每轮共 3000 批） | 1050 / 1082 | 1086 / 1078 | 6 / 4 |

所有运行均完整覆盖 3000/3000 批，未观测或在进入窗口前被覆盖均为 0。A、B 的端到端 **UI 侧**表现接近，说明单靠移除轮询没解决问题。C 在这台机器上大幅缩短请求后的等待；不说明其他设备或默认后端也会这样。原始 JSON（gzip）：[A1](refresh-runs/A1.json.gz)、[B1](refresh-runs/B1.json.gz)、[B2](refresh-runs/B2.json.gz)、[A2](refresh-runs/A2.json.gz)、[C1](refresh-runs/C1.json.gz)、[C2](refresh-runs/C2.json.gz)。

## 如何试用，哪些是默认行为

```powershell
# Windows：普通示波器（可以滚轮放大并移动鼠标）；第二条是原生压力模式
dotnet run -c Release --project samples/PlotSharp.Demo -- --low-latency
dotnet run -c Release --project samples/PlotSharp.Demo -- --stress --low-latency
```

控件默认对内置实时源在非空整批提交后唤醒，采集线程不操作 UI；两次渲染之间最多挂一个刷新请求。内置冻结源不轮询；原有外部 `IWaveformSource` 不用改，仍按约 16 ms 轮询。要主动通知的外部源可实现 `IWaveformUpdateSource`。绑定更换、控件移出可视树都会撤销旧通知。

交换链**不是**控件擅自改的全局选项。Demo 用 `Win32PlatformOptions.CompositionMode` 把 `LowLatencyDxgiSwapChain` 放在默认列表之前，适合不需要透明模糊效果的 Windows 示波器窗口；不开参数维持原后端。不可用时允许平台回退，JSON 的 `lowLatencyRequested` 表示请求，不冒充已成功选中。其他宿主可参考 Demo 的 `ConfigureDesktop`。[Avalonia 12.1.4 选项定义](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Windows/Avalonia.Win32/Win32PlatformOptions.cs)。

## 呈现独立测：不要把 UI 记录说成显示器出光

`benchmarks/Present/Capture.ps1` 只追踪本次启动的 Demo PID，不提权、不安装工具。使用 [PresentMon 2.6.0 x64 CLI](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0)；传入该工具和 Release Demo 的 exe 路径，脚本会打开窗口，测量结束自动退出。需要交互桌面、ETW 访问权限、可被追踪的呈现后端、Python 3。每次使用新输出目录：

```powershell
./benchmarks/Present/Capture.ps1 -DemoExe samples/PlotSharp.Demo/bin/Release/net11.0/PlotSharp.Demo.exe -PresentMonExe C:/Tools/PresentMon-2.6.0-x64.exe -OutputDirectory artifacts/present-01
# 支持直接复算仓库内的 gzip 原始数据，无需 Windows 或 PresentMon
python benchmarks/Present/summarize.py docs/benchmarks/refresh-runs/etw60.json.gz docs/benchmarks/refresh-runs/etw60.csv.gz
```

分析按进程、交换链分开，只取 QPC 落在采集稳态的 Present 调用；`Dropped`、未知显示时间、跨出稳态尾部单独计数。对已观测显示的调用报告 `msUntilDisplayed` 和相邻显示时间间隔。它们是 Windows ETW 观察到的提交/显示事件，不是光电测量。**交换链事件没有波形批号**，绝不按“时间最接近”去配对、或把阶段 P95 相加推算批次到屏幕的延迟。默认组合路径此次没留下可归属该进程的 CSV，不报告“0 次掉帧”或前后呈现加速倍数。

独立的 60 秒低延迟模式 ETW 运行（不混入前面六轮），同一 PID、单个 DXGI 交换链：稳态 3051 个 Present 调用，2997 个在窗口内观测到显示、53 个标记 Dropped、1 个在稳态结束后显示、0 个未知。**Present → 被系统记录为显示 P50 / P95：22.44 / 43.06 ms；相邻显示间隔 P50 / P95：16.71 / 41.68 ms**。有 UI 状态栏等内容，因此 2997 次显示不等于 2997 个不同的波形窗口；53 是交换链提交而非丢失采样批。[同次 UI/采集 JSON](refresh-runs/etw60.json.gz) · [PresentMon 原始 CSV](refresh-runs/etw60.csv.gz)。

## 回归检查

.NET 11 Release，33 个 .NET 测试通过；另有按进程、稳态边界、交换链、Dropped 和未知时间分组的 Python 测试。1080p 离屏回放尖峰可见、缺口不连线。另开普通 Demo 的鼠标探针，目标 1000 Hz、每路放大至 110 点、快速移动 6 秒：低延迟模式实收 3330 次移动、实时窗口推进 290 次，间隔 P95 27.5 ms、最长 38.8 ms；冻结时推进 0 次，游标读数间隔 P95 16.6 ms。它是合成鼠标输入的单次回归检查，不是物理输入到显示的延迟。
