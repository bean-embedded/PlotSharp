# 放大后第一次扫动：重绘请求在等谁？

[上轮的 Z6](present-stages.md) 有一条 47.32 ms 的 `InvalidateVisual → WaveformView.Render`，当时只测了两端，没有记录中间的合成批次。下面是**新开的进程、新捕获的慢帧**；不是给历史 Z6 补造中间时间戳。没有改控件、采集、正式 Demo 或绘制后端。

## 先看一个可复核的例子

四路各显示 110 点，窗口绘图区 1392 × 464 物理像素。开启显式 DXGI，在自己的窗口内以目标 1000 Hz 投递移动，不移动系统鼠标。每次启动一个 Release/.NET 11 进程，复用 Demo、真实滚轮和呈现路径；滚轮放大后连续测 6 秒。下面的 **0 ms 是波形发出失效请求**，不是鼠标到达、开始扫描或 Present 时间。

| on-2 的事件 | 相对时间 |
|---|---:|
| UI 已为批次 18 记录绘制指令 | −3.26 ms |
| 波形请求重绘；现场读取批次 18 的 Processed/Rendered，均未完成 | 0 ms |
| 一个较早的合成绘制计时区间结束（与本次等待重叠 38.91 ms） | +38.91 ms |
| 更早的批次 17 发出 Rendered 通知 | +40.12 ms |
| 批次 18 发出 Processed 通知 | +44.84 ms |
| UI 进入下一次 `WaveformView.Render` | +46.12 ms |

中间 UI 仍收到了 **23 次鼠标移动**。这里不是 UI 花 46 ms 取点或记录波形，也不是一个已经可以绘制的批次在 UI 队列里等了 46 ms：到 +44.84 ms 才观测到上个批次被渲染线程接收处理，之后只过了 1.27 ms。单项四舍五入，差值以原始 QPC 计算。

## 探针会不会制造这个尖峰？

同一二进制、6 对开关交错（奇数对先开，偶数对先关），每轮都有采集区间和 PID 对齐的 PresentMon 2.6.0 记录。关掉合成探针时，仍保留原有的请求/入 Render/移动仪表。

| 新探针 | 每轮是否有 >30 ms 的请求 | >30 ms 请求 / 完整配对 | 最慢的请求，六轮范围 | >40 ms 显示间隔 / 间隔总数 |
|---|---:|---:|---:|---:|
| 关 | 6/6 | 6/1782 | 33.88–59.30 ms | 6/3916 |
| 开 | 6/6 | 6/1791 | 35.44–57.44 ms | 5/3937 |

开探针时另有 2 个尾部请求在窗口结束前未收到下一次 Render，不纳入分母。这里按**所有请求**找慢例，没有用 ETW 筛选进入分析的帧。两个阈值分别描述控件和显示，分母不同，也没有将一次请求绑定到时间最近的 Present。上述对照只能说明尖峰并非只在开探针时出现，不能说明探针没有开销。

以下是开探针的全部六个 >30 ms 请求。B 是发出失效请求时最近一次 UI 绘制所记录的合成批次；这六次请求现场读到的 B 均未 Processed。除扫动起点和移动次数外，各时间均为 ms；B−1 指**此前观测到**的批次编号。

| 轮次 | 扫动开始后 | 请求→Render | 与最长单段合成绘制重叠 | 请求→B−1 Rendered | 请求→B Processed | B Processed→Render | 收到移动 |
|---|---:|---:|---:|---:|---:|---:|---:|
| on-1 | 160.36 | 35.46 | 32.08 | 32.88 | 33.98 | 1.47 | 17 |
| on-2 | 167.16 | 46.12 | 38.91 | 40.12 | 44.84 | 1.27 | 23 |
| on-3 | 166.22 | 35.44 | 29.42 | 30.16 | 34.49 | 0.95 | 18 |
| on-4 | 170.23 | 36.23 | 31.70 | 32.53 | 35.24 | 0.99 | 19 |
| on-5 | 159.03 | 57.44 | 47.17 | 48.32 | 56.14 | 1.30 | 30 |
| on-6 | 157.56 | 37.13 | 32.52 | 33.68 | 36.24 | 0.89 | 18 |

## 观测点与限制

- [Avalonia 12.1.4 的 UI 绘制记录](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Avalonia.Base/Rendering/Composition/CompositingRenderer.cs#L165-L234)在 `UpdateCore` 末尾已请求本次 commit。探针只在同一 UI 线程的 `avalonia.ui.render.time` 同步回调取[已经存在的同一个批次](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Avalonia.Base/Rendering/Composition/Compositor.cs#L84-L105)，按引用去重。**这个读法依赖具体版本和单窗口场景**，不能搬到鼠标处理器里轮询（可能凭空创建新批）。`recordQpc` 在序列化/入队之前，不是精确入队时刻；不保证记录没有 UI 绘制的纯合成批次。
- [UI 的节流条件](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Avalonia.Base/Media/MediaContext.Compositor.cs#L21-L80) 等上个 commit 的 **Processed**，不是等 Rendered 或屏幕显示。[服务端先发 Processed、再更新/绘制目标、退出该轮时发 Rendered](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Avalonia.Base/Rendering/Composition/Server/ServerCompositor.cs#L208-L270)。探针用批次的公开 Task 同步延续记录跨线程 QPC，不声称是引擎内部指令的精确时间。请求时另读 Task 状态，因此不靠一个可能晚到的回调倒推当时是否 pending。
- [`avalonia.comp.render.time` 的作用域](https://github.com/AvaloniaUI/Avalonia/blob/12.1.4/src/Avalonia.Base/Rendering/Composition/Server/ServerCompositionTarget.cs#L202-L300) 在创建绘图上下文之后、释放上下文之前。由同步回调时间减去仪表时长估计区间，再与请求等待取交集。这是**墙钟时间**，可能包含锁、调用驱动或线程被抢占，不等于同等长度的 CPU/GPU 运算。重叠时长与批次等待不能相加。

## 底部文字是不是必要条件？

另用同一构建做 4 对交错实验，双方都开合成探针。对照组正常绘制；实验组**仅将基准窗口 `CursorReadout.Opacity` 设为 0**，不隐藏布局节点、不停止更新 `Text`、不动波形。两组所有轮次尺寸相同，测量中均未 resize，读数字符串仍实际变化。此对照改变了最终绘制内容/脏区，不是对每个字形调用的单独计时。

| 底部读数绘制 | 有 >30 ms 请求的轮次 | 慢请求 / 完整请求 | 4 轮各自最慢请求（ms） | 单轮读数更新次数 | >40 ms 显示间隔 / 间隔数 |
|---|---:|---:|---|---:|---:|
| 正常 | 4/4 | 5/1191 | 47.74、40.59、34.30、57.60 | 629–700 | 5/2632 |
| 全透明 | 3/4 | 3/1191 | 27.39、44.49、33.59、35.21 | 672–701 | 5/2679 |

**让文本不可见没有消除尖峰**；也不能从 4 对短测断言绘制文字没有成本。反例 `transparent-1` 没有 >30 ms 的请求，却有两段 >40 ms 显示间隔。另一个值得单独追踪的反例在 `paint-2`：扫动起步后 473 ms 的请求共等 39.85 ms，上批在 +6.46 ms 已 Processed，之后还有 **33.39 ms** 才入 Render；最长合成绘制只重叠 0.95 ms。不能用“都在等上个批次”解释所有停顿。

## 渲染线程真的算了几十毫秒吗？

再开 4 个正常绘制的新进程，单独打开 `-RenderThreadCpu`。单一目标的 Update 完成时读一次当前 Windows 线程计数器，在同一线程的合成绘制仪表结束时再读一次；前一个端点略早于绘制仪表起点，所以同时报告两个区间，不把 CPU 时间分摊给相交的局部。目标没画时下一次 Update 覆盖旧样本。下表是每轮**扫动起步时**的慢请求与其时间重叠最长的绘制段，不是整轮平均。

| 轮次 | 请求→Render（ms） | 合成绘制墙钟（ms） | 计数器两端墙钟（ms） | 线程内核+用户记账（ms） | 百万周期 | 本轮所有有效区间中位百万周期 |
|---|---:|---:|---:|---:|---:|---:|
| cpu-1 | 38.99 | 38.17 | 38.48 | 0 | 13.42 | 3.76 |
| cpu-2 | 37.81 | 33.86 | 34.03 | 15.625 | 11.86 | 3.69 |
| cpu-3 | 33.70 | 37.49 | 37.66 | 0 | 15.21 | 4.08 |
| cpu-4 | 44.28 | 44.68 | 44.84 | 0 | 15.45 | 3.83 |

**不支持“整个 34–45 ms 都在这个线程上跑绘制代码”。** 这四段确实比普通段用了更多周期，但线程 CPU 记账明显小于经过的时间。本机的 [GetThreadTimes](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreadtimes) 在这些短区间里取值很粗，0 不等于没运行；[QueryThreadCycleTime](https://learn.microsoft.com/en-us/windows/win32/api/realtimeapiset/nf-realtimeapiset-querythreadcycletime) 也不能按标称 GHz 换算延时。它们**无法区别**驱动/资源等待、线程已就绪但没获调度、或别的线程在工作。此组共 5/1193 个请求超过 30 ms；另一个在 `cpu-3` 的第 2.94 s，上批处理后仍等了 29.25 ms，和 `paint-2` 的反例同类。

**下一步该抓什么：** 对起步尖峰，抓渲染线程的切出/切入、等待栈与唤醒来源，按同一个 QPC 窗口区分阻塞与被抢占；对另外两次“上批已处理仍迟到”，单独看 UI Dispatcher 从投递完成通知到实际执行的间隔。不要因为换文字样式或换绘图库看起来更快，就把其中一个原因当作两个问题的共同修复。

## 复核与重跑

[24 轮原始报告与对应的 PresentMon CSV](zoom-composition-runs/) 均按相同前缀配对。`off/on` 是合成探针关/开；`paint/transparent` 是读数可见/透明；`cpu` 保留正常画面，另开线程计数器。每个实验组内使用相同构建；后续新开关未启用时在早期报告里可能没有相应字段。

```powershell
python -B benchmarks/Present/composition_summary.py docs/benchmarks/zoom-composition-runs/on-2.json.gz
python -B benchmarks/Present/composition_summary.py docs/benchmarks/zoom-composition-runs/cpu-3.json.gz
python -B benchmarks/Present/stage_summary.py docs/benchmarks/zoom-composition-runs/on-2.json.gz docs/benchmarks/zoom-composition-runs/on-2.csv.gz
python -B -m unittest discover -s benchmarks/Present

# .NET 11.0.100 / Avalonia 12.1.4 / Windows，PresentMon 2.6.0；传入本机的可执行文件路径。
dotnet build benchmarks/PointerSweep -c Release
$opts = @{PointerExe='benchmarks/PointerSweep/bin/Release/net11.0/PointerSweep.exe'; PresentMonExe='<PresentMon.exe>'}
./benchmarks/Present/Capture.ps1 @opts -OutputDirectory artifacts/my-control
./benchmarks/Present/Capture.ps1 @opts -CompositionStages -OutputDirectory artifacts/my-batches
./benchmarks/Present/Capture.ps1 @opts -CompositionStages -SkipReadoutPaint -OutputDirectory artifacts/my-transparent
./benchmarks/Present/Capture.ps1 @opts -CompositionStages -RenderThreadCpu -OutputDirectory artifacts/my-thread
```

后续实现：[放大视图的视口外剔除、可选采样点合批及真实窗口 A/B](zoom-markers.md)。
