# PlotSharp

面向 .NET 11 / Avalonia 的曲线库。`PlotView` 支持单 Y 轴多条有序 XY 折线，每条曲线可以有自己的 X、点数和间隔。`WaveformView` 用于等间隔采样、多路同步捕获和示波器回看。

## 用包接入

从主线 GitHub Actions 成功构建的 `PlotSharp-0.1.0` 产物中解压两个 NuGet 包到同一目录，把该目录添加为 NuGet 源，再在 .NET 11 窗口项目安装 `PlotSharp.Avalonia`。纯采集服务可单独安装 `PlotSharp.Core`。[公共接口、线程与内存说明](docs/integration.md)

从源码复验打包时，先执行 `dotnet build PlotSharp.sln -c Release`，再在 PowerShell 运行 `./tests/PackageConsumer/Verify.ps1`。独立宿主从生成的包还原，录制进程工作集到 CSV，关闭采集窗口后重开回放并核对原始读数。

Windows x64 上可设置 `PlotView.UseWindowsPresentation = true` 使用低延迟绘制。模拟串口监视器已启用此模式，可以用「A/B 游标」放置和拖动两条测量线。独立桌面包的交互测试使用 `./tests/PackageConsumer/Verify.ps1 -WindowsDesktop`，测试期间会操作测试窗口内的鼠标，完成后恢复指针位置。

## 千万点历史回看

```sh
dotnet run --project samples/PlotSharp.SerialMonitor -c Release -- --history
```

上方总览和下方细节共享四路各 1000 万点的模拟记录。在总览图按住 **Shift + 左键** 横向拖选，松开后细节图显示选中时段，Esc 可取消本次拖选。细节图上滚轮缩放或拖动时，总览里的高亮区同步更新。可用「查看 5 s 尖峰」观察单点脉冲，或选中 6.5–7 秒检查 CH3 的缺样区间。 将鼠标移到细节图，底栏按通道列出实际采样时间和电压。

## 模拟串口监视器

```sh
dotnet run --project samples/PlotSharp.SerialMonitor -c Release
```

需要全屏监看时，用 `dotnet run --project samples/PlotSharp.SerialMonitor -c Release -- --fullscreen` 启动。按 **Esc** 返回窗口，按 **F11** 切换全屏，可与 `--history` 同用。Windows 宿主在此模式下优先使用低延迟 DXGI 交换链。开发机的 60 Hz 对照中，全屏宿主的两轮漏刷新率分别为 0.39% 和 0.25%，对应 1920×1080 物理像素绘图区。[全屏与普通窗口对照](docs/benchmarks/refresh-slot-investigation.md)

打开窗口即连接内置模拟设备。三路信号分别按 100、50、25 Hz 生成 ASCII 行（通道号、相对秒、电压），经过分块和解帧后显示在同一坐标系上。后台任务每 100 ms 向三路有界缓冲批写数据，每路最多保留 600 点。底部显示 RX 字节数、有效帧数、历史覆盖点数和最后一帧。

打开「实时副图」，主图跟随最近六秒，副图跟随最近两秒。点主图的「暂停跟随」固定其视口，副图和采集继续运行；旧点随缓冲覆盖后移出历史。要保留当前窗口，点「截取窗口」，快照支持缩放、回看及导出全部通道的原始 CSV。重连会新建一次会话，已打开的快照仍可使用。

自己的设备回调可以直接写入长期持有的数据源：

```csharp
var channel = new StreamingXySource(capacity: 20_000);
plot.Series.Add(new LineSeries(channel) { Name = "温度" }); // UI 线程
plot.FollowLatest(xSpan: 10); // X 单位为秒时，跟随最近十秒

// 采集线程。成功返回后可立即复用 seconds 和 values。
void OnBatch(ReadOnlySpan<double> seconds, ReadOnlySpan<double> values, bool afterGap)
    => channel.Append(seconds, values, breakBeforeFirst: afterGap);

// 所有落入闭区间的原始点和同一时刻的覆盖统计。
var capture = channel.CaptureRange(new AxisRange(2, 5));
```

每路 X 非递减。非法批次整批拒绝；超容量批次保留最新点，全部输入计入累计接收。多个视图可共享数据源，跟随以本图可见实时曲线中最大的最新 X 为右端。多路独立采集时，各路快照分别取自各自的一次完整提交。

在自己的 Avalonia 窗口中加载静态历史曲线：

```csharp
using PlotSharp.Avalonia;
using PlotSharp.Core;

var curve = new StaticXySource(x: [0, 0.4, 2.0], y: [1, 1.8, 1.3]);
var plot = new PlotView();
plot.XAxis.Title = "位置 (mm)";
plot.YAxis.Title = "力 (N)";
plot.Series.Add(new LineSeries(curve) { Name = "行程" });
plot.FitToData();
// 将 plot 放入窗口。原始点查询可在任意线程执行。
if (curve.TryGetNearestSample(0.5, out var sample)) Console.WriteLine(sample);
```

构造时复制输入数组，X 有限且非递减；重复 X 按原始顺序连线，精确命中取末点。非有限 Y 或 `XySample.BreakBefore` 形成缺口。可将 `PlotView.Series` 绑定到 `ObservableCollection<LineSeries>`，使用 `SetXRange` 和 `ViewRangeChanged` 联动多张图。

已有等间隔采样组也可以与 XY 记录叠加。适配器直接读取组内的原始 `float`，同一张图每帧在同一次组读取中取得各路数据。冻结组使用原采样序号，横坐标等于 `xAtIndexZero + 序号 / 采样率`。

```csharp
var group = new SynchronizedWaveformBuffer(channelCount: 2, capacity: 80000, sampleRate: 20000);
plot.Series.Add(new LineSeries(UniformChannelSource.FromChannel(group, 1)) { Name = "CH2" });
plot.FollowLatest(2);
group.AppendInterleaved([1, 2, 3, 4]); // 两个时刻的 (CH1, CH2)，可在采集线程调用
```

## 示波器示例

![四通道同步捕获：黄色尖峰、青色方波、紫色正弦和蓝色脉冲/已知缺口](docs/images/capture.png)

## 运行和验收

所有项目均面向 `net11.0`。从源码运行需要 .NET 11 SDK（最低 `11.0.100`，不使用预览版）；在仓库根目录执行 `dotnet --version` 可确认选中的是 `11.0.xxx`。首个验收平台是 Windows。

```sh
dotnet run --project samples/PlotSharp.Demo -c Release
```

1. Demo 每路标称 20 kSa/s，CH1 每两秒注入一个 1.80 V 的单采样尖峰；这是桌面定时器模拟，不是硬实时采集。
2. 在触发行选择**触发源、边沿、阈值 (V)**，默认是 `CH1 / 上升沿 / 1 V`。点 **单次触发**，跨过阈值并收齐后自动冻结。画面含 4096 个触发前样本、触发点本身和 4095 个触发后样本。等待期间设置锁定，点 **实时跟随** 可取消等待。
3. 点 **放大触发点**，可见连续的 17 个原始点。鼠标移到中心点可读该序号上所有可见通道的电压。冻结或拖到历史后，滚轮以鼠标下的样本为锚点；在实时跟随中，滚轮只改变时基，最新样本仍在右端。左键拖动平移；**全览**查看当前记录，**实时跟随**回到采集尾部。
4. 可用 `CH2 / 下降沿 / 0.5 V` 验证：应抓住 CH2 方波从约 1.22 V 降到 −0.25 V 的边沿。带 **T** 的横虚线表示阈值，竖虚线标出第一个满足条件的样本，不是两点插值出的时刻。捕获后修改设置只影响下一次触发，旧记录的阈值和边沿不变。即使隐藏 CH2，它仍可触发四路捕获。
5. 也可以手动点 **冻结** 保存当前保留的历史（Demo 约 4 秒）。手动冻结不显示触发线。实时状态下可预览阈值；输入无效时不能布防，阈值超出纵轴范围时不会在边缘画出假读数。
6. **A/B 双游标**：冻结或单次触发完成后勾选工具，在图上依次点击放置 A、B；拖线微调，空白处拖动仍是平移。两线重合时拖顶部 A 或底部 B 标签分开。滚轮缩放、全览和切换**测量通道**不会改变游标指向的样本；取消勾选再打开可重新放置，切回实时会清空。

读数来自所选通道的**原始样本**，不是显示折线：`Δt = (B序号 − A序号) / 采样率`，`ΔV = B电压 − A电压`。例如在 20 kSa/s 下，B 比 A 晚 20 点应显示 **1.000 ms**。`1/|Δt|` 只有在两点相隔一个完整周期时才代表信号频率；重合时显示 `—`。通道缺样时保留时间差，缺失电压和电压差显示 `—`。

![同一次冻结记录放大到 17 个原始采样点](docs/images/detail.png)

**高负载试用（独立于普通 Demo）**：运行 `dotnet run --project samples/PlotSharp.Demo -c Release -- --stress`，在窗口点击「开始 60 秒压测」。每路模拟 1 MSa/s，同时显示四路最近 10 秒。结束后窗口会显示吞吐、更新间隔、批就绪到进入绘图窗口的延迟及 JSON 报告位置。[测量口径、无人值守命令和本机基线](docs/benchmarks/live-stress.md)。

### 连续触发：自动 / 正常

触发行默认 **单次**，用法不变。要连续观察周期信号，选 **正常**，设置 `CH2 / 下降沿 / 0.5 V`，选 `10 ms/格`，再点 **开始触发**。CH2 方波的下降沿会反复出现在中间，底栏的触发样本序号会更新。

| 模式 | 没有新触发 | 捕获到有效边沿 |
| --- | --- | --- |
| 单次 | 实时滚动并等待边沿 | 收齐前后样本，冻结这一帧 |
| 正常 | 等首个触发时保留当前画面；之后保留最近一次捕获 | 持续按触发点对齐四路 |
| 自动 | 首次触发前实时滚动；捕获后满 1.5 秒的采样量仍无新捕获时，恢复滚动 | 四路重新按触发点对齐 |

Demo 中可以把 CH2 阈值设为 `2 V`（超出方波幅度）再分别启动两种模式，对比保持与滚动。运行期间可以改时基档位；**冻结**停止触发、保留屏幕上的记录，再用滚轮、平移、放大触发点或 A/B；**实时跟随**取消触发并回到滚动。采集不停止。连续触发只保留最新完整记录，Demo 用样本计数将快照频率限制为每秒最多 20 次，这不是屏幕帧率。

**触发释抑**只在自动、正常模式下可调，默认关闭。它从一帧收齐时起算：在所选时间内仍然连续采样，但不接收新边沿；首次捕获不受影响，原有的快照限速也不变。可用上面的 **正常 / CH2 / 下降沿 / 0.5 V** 试一下：先看底栏的触发序号约每秒增加 20,000，点「冻结」后选 **1 s** 再开始，相邻捕获就会跳过一次下降沿，序号约每次增加 40,000。运行中要改档，先点「冻结」或「实时跟随」。

### 示波器刻度

- **时基**：选择 `10 ms/格`，横向 10 格即 100 ms。实时跟随时最新样本仍在右端；选定档位后，单次捕获以触发点为中心，回看时换档则尽量保留当前画面的中心。滚轮、全览、放大触发点切回 **自由缩放**。底部显示**实际时基**，它按首末样本间隔计算，数据不足时会小于所选档位。
- **通道幅度与零位**：先冻结，再选「垂直通道 → CH1」，把幅度从 `0.5 V/格` 改成 `0.2 V/格`，再把零位从 `-1 格` 改成 `0 格`；只有 CH1 会垂直放大、上移。正零位表示 0 V 在绘图区中心上方；彩色通道编号始终标出各可见通道的 0 V 位置，隐藏一路不会影响其它路的标记。「重置本路」恢复该通道默认刻度。
- 垂直编辑、触发和 A/B 测量的通道各自独立。幅度和零位只改显示，不会改写原始电压或触发阈值。**T** 线按触发源的刻度定位，冻结的单次记录使用捕获时的触发源和阈值。

## 接自己的采集线程

引用 `src/PlotSharp.Avalonia/PlotSharp.Avalonia.csproj`（包含 Core 依赖）。例如在 XAML 命名空间 `xmlns:ps="using:PlotSharp.Avalonia"` 中使用 `<ps:WaveformView Source="{Binding Channel}" />`，或在代码中：

```csharp
// UI 线程；每路 20 kSa/s，保留最近 4 秒。
var group = new SynchronizedWaveformBuffer(channelCount: 4, capacity: 80_000, sampleRate: 20_000);
var view = new WaveformView { Source = group, ShowChannelZeroMarkers = true };
view.SetVerticalRange(-1, 2);
view.SetTimebase(.001); // 1 ms/格 × 10 格；20 kSa/s 时请求 201 个样本。
view.SetChannelScale(0, new(.2, 0)); // CH1：0.2 V/格，0 V 在中心。其余通道仍用公共范围。
// view.SetChannelScale(0, null); // 恢复 CH1 的公共范围。
// 若要直接按样本数设置，改用 view.SetWindow(null, 8192)；null 表示跟随尾部。

// 例如两个采样时刻的数据依次排列为 [a0,b0,c0,d0, a1,b1,c1,d1]。
// 不完整的交错帧整批拒绝；AppendInterleaved 返回后可复用调用者的内存。
void OnSamples(ReadOnlySpan<float> block) => group.AppendInterleaved(block);

// 通道编号从 0 起：任一路都可作为触发源，触发前后点数均不含边沿点本身。
var trigger = new SingleTrigger(Level: 0.5f, Before: 4096, After: 4095, Edge: TriggerEdge.Falling);
view.LiveTriggerChannel = 1; // CH2；让实时预览使用触发源的显示刻度。
view.LiveTriggerLevel = trigger.Level; // 可选；只预览电平，不会替采集端布防。
group.ArmSingle(channel: 1, trigger);
// 收齐后在 UI 线程把 group.Capture 赋给 view.Source。控件用快照的 TriggerSettings 自动显示捕获阈值。
```

连续模式可改用 `group.ArmContinuous(channel: 1, trigger, minimumTriggerSpacing: 1000)`。每次捕获都有独立快照，`group.Capture` 引用只保留最新完整记录；采集线程不会等待 UI 消费。不接收收集后触发样本期间的其他边沿。调用 `group.CancelTrigger()` 取消并清空抓取引用，不影响已持有的快照。`自动` 的滚动回退由 Demo 决定，Core 不合成虚假的边沿。

需要释抑时传第四个参数，例如 `group.ArmContinuous(channel: 1, trigger, minimumTriggerSpacing: 1000, holdoffSamples: 2000)`。每路 20 kSa/s 时，2000 点为 100 ms：若边沿在 #10000、触发后还需 4095 点，则 #14095 收齐，最快到 #16095 才接受新边沿。释抑与边沿最小间隔取更晚的时刻，不相加；期间的边沿不会排队补触发。不传第四个参数与传 `0` 行为相同。

`SynchronizedWaveformBuffer` 在 `PlotSharp.Core`，`WaveformView` 在 `PlotSharp.Avalonia`。实时和冻结数据都可用 `TryReadFrame` 在同一序号上读取全部原始值。`NaN` 表示该路缺样，其他路照常绘制；上位机不会自行推断设备丢包。`SetChannelVisible` 只切换显示，不影响采集和触发。只有一路信号时仍可使用 `WaveformBuffer.Append` 和原来的 `ArmSingle`。

在 UI 线程给 `view.Source` 设置快照，再设置 `view.IsCursorMeasurementEnabled = true` 即可启用双游标。监听或绑定只读的 `view.Cursors` 属性；在多通道快照调用 `snapshot.Measure(view.Cursors, channel: 0)`，单通道快照调用 `snapshot.Measure(view.Cursors)`。不需要停止后台采集。

## 实现与边界

- **Core**：固定容量环形历史、64 位绝对序号、32 / 512 点两级极值索引，写完一块才更新对应摘要。每个像素列按时间顺序输出首、末、最小、最大样本；含缺口时分连续段处理；数据稀疏时输出原始点。没有假设所有帧都只需 O(像素宽度) 时间。
- **Avalonia**：单个自绘控件，内置实时源按批次合并重绘，外部未通知数据源保留约 16 ms 的轮询，默认 1 个物理像素线宽，不对样本逐个发 UI 事件。控件的配置与视口操作都在 UI 线程上进行。
- **线程与内存**：追加和实时查询按操作加锁，保证单帧一致；冻结/触发时会在锁内复制所需历史。对于极长窗口或超大单批写入，两者可能互相等待。需要稳定回看的数据必须先冻结，活跃环形缓冲中的旧样本终会覆盖。同组通道由设备提供相同时钟的完整采样帧；不支持把异步设备自动对时。全览投影在锁内使用摘要。已证明严格单调、恒定或全缺样的块即使被像素列切开也不用逐点扫描；这不是无锁读取；[索引优化前后的锁内耗时与内存账本](docs/benchmarks/indexed-projection.md)。

## 测试和性能探针

0.1.0 的包验证、60 Hz 实显指标、四路连续采集的复跑方法及当前实测范围见 [Windows 验收记录](docs/benchmarks/v010-acceptance.md)。

```sh
dotnet build PlotSharp.sln -c Release
dotnet test tests/PlotSharp.Tests -c Release --no-build
dotnet run --project benchmarks/PlotSharp.Benchmarks -c Release --no-build
dotnet run --project benchmarks/PlotSharp.Benchmarks -c Release --no-build -- xy-history 10000000
```

`xy-history` 接受 `1000000` 或 `10000000` 个静态有序 XY 点。探针报告一次性构建耗时与分配字节数，在 1920 列视口内分别回放平移和缩放，逐点核对完整扫描结果，再单独统计取点耗时 P50 和 P95。

用 PowerShell 运行 `./benchmarks/Replay/Compare.ps1 -Xy` 可复测有序 XY 的三库离屏平移。每路视口含约 100 万点，输入带重复 X、非等间隔、单点尖峰和缺样。脚本在 1920 × 1080 画布上轮换引擎顺序，检查坐标与样本哈希，并从每个引擎的截图检验尖峰和断线。结果保存在 `artifacts/replay/`。

四路各 1000 万点的短回放可直接比较普通折线与峰值包络。两次运行分别预热 8 帧、测量 24 帧，视口、批次和数据相同，每次使用新的报告文件名。

```sh
dotnet run --project benchmarks/Soak -c Release -- --replay artifacts/replay/line.jsonl
dotnet run --project benchmarks/Soak -c Release -- --replay artifacts/replay/envelope.jsonl --peak-envelope
```

通用图同步组长稳命令为 `dotnet run --project benchmarks/Soak -c Release -- 28800 artifacts/soak/eight-hours.jsonl`。选择新的输出文件名。模拟设备每 20 ms 交付四路各 20000 点，每路保留最近 10 秒；后台持续写入，前台用 `PlotView` 绘制离屏位图并抽查批末的四路原始标记。每分钟保存实际序号、覆盖数、绘制 P95、工作集、私有内存和 GC 计数。完成记录包含最终接收量核对。

测试包含随机窗口与原始数据对照、环绕、尖峰/缺口、跨块上升/下降沿、后台继续写时的冻结所有权，以及真实 Skia 像素、滚轮和 Demo 按钮的无头测试。要重新导出上方截图，可在运行测试前将 `PLOTSHARP_PREVIEW_DIR` 设置为目标目录。

探针为**单线程、非限速的 Core 测量**，同一同步组内 4 个通道各保留 100 万点，每轮追加 16,667 点/通道，再查询各自整个窗口（1920 列）。预热 30 轮，统计 120 轮，写入和查询分别计时。**不含** UI 绘制、实际上屏、设备输入延迟或竞品；不要将它换算成 FPS。另有 [三库 1080p 离屏平移对照、实测结果和复跑命令](docs/benchmarks/four-channel-replay.md)。[实时压力基线](docs/benchmarks/live-stress.md)单独测原生窗口在滚动写入时的 UI 更新间隔与批次覆盖延迟；两者均不等于显示器上屏时间。Windows 可试用 `--low-latency`；[刷新调度对照与进程级呈现测量](docs/benchmarks/refresh-latency.md)区分了 UI 完成和交换链显示。本轮的[真实窗口复测、随机噪声代价和直接 Skia 批量绘制实验](docs/benchmarks/dense-waveform.md)单独列出；Skia 原型不改变控件默认后端。全项目目标见 [路线图](ROADMAP.zh-CN.md)。

针对实时 Demo，还有独立的 [Windows 鼠标移动探针和修复前后实测](docs/benchmarks/pointer-sweep.md)。移动鼠标时，底部读数在下一次动画帧读取最新位置的原始样本，不按鼠标事件数排版；鼠标静止时，约 40 ms 检查一次读数是否随实时窗口变化。

放大视图会跳过完全位于纵轴可视范围外的通道绘制。Demo 的波形区右键可切换“合批绘制采样点（实验）”；默认关闭，不改变采样点或 1 物理像素线宽。见[两种模式的真实窗口对照与取舍](docs/benchmarks/zoom-markers.md)。
