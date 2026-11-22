# PlotSharp 通用曲线库设计提案

**状态　待评审 · 2026-11-22**

**目标平台　C# / .NET 11 / Avalonia，Windows 桌面优先验收**

第 2 节看应用接入，第 3 节看分层，第 4、5 节审公共 API 与行为，第 7、8 节审验收和交付顺序。现有实现以主线提交 `d6009d6` 为基准。下文把现有接口标为「已有」，拟新增的接口按交付阶段标记。

## 1. 面向哪些使用者

PlotSharp 用一个可嵌入 Avalonia 的控件显示工程曲线。横坐标可以是位置、频率、时间等数值。上位机提供带单位的坐标和数据，决定设备时钟如何对齐，并拥有采集任务的生命周期。

| 用户工作流 | 输入特点 | 用户应能完成的操作 |
| --- | --- | --- |
| 打开一份历史测试记录 | 各曲线各有一组 X/Y，点数、间隔、覆盖范围都可不同 | 叠加显示、按真实 X 对齐，拖动、缩放、隐藏，查看和导出选定区间的原始点 |
| VOFA 式实时监视 | 多个通道独立成批到达，频率不同，可能断流 | 动态增减通道、跟随最新 X、暂停观察、恢复跟随。一个源同时供全览图和细节图使用 |
| 示波器采集与回看 | 等间隔 Y，多个通道共享采样时钟，按边沿触发 | 复用已有的同步采集、触发、冻结、时基、通道零位和 A/B 测量 |

第一版通用图交付二维笛卡尔折线和线性轴。从 v0.1 开始区分**有序 XY** 与**等间隔 Y** 的存储和查询。后续的无序散点与回环轨迹有各自的点序和命中规则，单独评审。ScottPlot 对这几类输入也提供了不同的绘图入口，后续对比按相同输入能力选择对手。[ScottPlot 的 SignalXY 示例](https://scottplot.net/cookbook/5/SignalXY/) · [Scatter 与 Signal 的适用范围](https://www.scottplot.net/faq/scatter-vs-signal/)

## 2. 上位机接入代码

以下为**拟议调用方式**，用于审阅命名、参数和线程边界。S1 是首个可试用版本，S2 加入独立通道的实时写入。

### 2.1 从文件载入两条历史曲线（S1）

假设文件里记录了两次行程测试。两次都测了位置和力，但测量位置不同。窗口用一条位置轴叠加两条曲线。

```csharp
using PlotSharp.Avalonia;
using PlotSharp.Core;

var forward = new StaticXySource(
    x: [0.0, 0.2, 1.7, 2.0], y: [0.0, 1.3, 2.8, 3.0]);
var repeat = new StaticXySource(
    x: [0.0, 1.0, 2.0], y: [0.1, 2.0, 3.1]);

// UI 线程。控件可以直接放进现有 Window、UserControl 或页签。
var plot = new PlotView();
plot.XAxis.Title = "位置 (mm)";
plot.YAxis.Title = "力 (N)";
plot.Series.Add(new LineSeries(forward) { Name = "首次行程" });
plot.Series.Add(new LineSeries(repeat) { Name = "重复行程" });
plot.FitToData();

// 按业务坐标读取原始点。两条曲线在同一个 X 附近可以命中不同位置。
if (forward.TryGetNearestSample(1.6, out var sample))
    Console.WriteLine($"{sample.X} mm, {sample.Y} N"); // 1.7 mm，2.8 N
```

MVVM 接入使用同一个系列集合。宿主 ViewModel 提供 `ObservableCollection<LineSeries> Curves`，窗口中的控件写作 `<ps:PlotView Series="{Binding Curves}" />`，其中 `ps` 指向 `using:PlotSharp.Avalonia`。曲线的显隐和名称支持绑定，宿主可用自己的通道树或图例控制它们。

### 2.2 从已有设备回调写入独立通道（S2）

以下成员放在宿主的采集页面中。设备适配器把自己的时间戳换算为同一会话起点的相对秒，再调用对应通道的方法。本例按第 9 节待审的复制式批写契约编写。

```csharp
readonly StreamingXySource chamber = new(capacity: 120_000);
readonly StreamingXySource ambient = new(capacity: 12_000);

void Attach(PlotView plot) // UI 线程
{
    plot.XAxis.Title = "经过时间 (s)";
    plot.YAxis.Title = "温度 (°C)";
    plot.Series.Add(new LineSeries(chamber) { Name = "箱内温度" });
    plot.Series.Add(new LineSeries(ambient) { Name = "环境温度" });
    plot.FollowLatest(xSpan: 10);
}

// 各通道的采集线程可独立调用。返回后采集端即可复用数组。
void OnChamberBlock(ReadOnlySpan<double> seconds, ReadOnlySpan<double> values)
    => chamber.Append(seconds, values);

void OnAmbientBlock(ReadOnlySpan<double> seconds, ReadOnlySpan<double> values,
                    bool firstAfterGap)
    => ambient.Append(seconds, values, breakBeforeFirst: firstAfterGap);
```

收到设备丢包标记时，宿主把下一段的 `breakBeforeFirst` 设为 `true`。设备重连且序号重新计时时，宿主可换算到原会话坐标后断段续写，也可以创建新数据源记录新会话。

### 2.3 回看、取数和跨图联动

宿主持有主图 `overview`、详情图 `detail` 及上一例的 `plot` 和 `chamber`。绑定生命周期随宿主页签，在页签释放时解除跨图事件订阅。

```csharp
// UI 线程。详情图跟随主图的 X，保留自己的 Y 轴。
void SyncX(object? sender, ViewRangeChangedEventArgs e) => detail.SetXRange(e.Current.X);
overview.ViewRangeChanged += SyncX;            // S1，页面打开时

plot.PauseFollowing();                         // S2，固定当前视口
var capture = chamber.CaptureRange(plot.ViewRange.X);
for (int i = 0; i < capture.Samples.Count; i++)
{
    var point = capture.Samples[i];            // 独立快照，可交给后台写文件
    // CSV 导出器记录 point.X、point.Y 和 point.BreakBefore。
}
plot.FollowLatest(xSpan: 10);                 // 返回最新十秒
// 页面关闭时执行 overview.ViewRangeChanged -= SyncX;
```

静态记录导出时可直接使用数据源的索引区间，见第 4 节。串口、TCP、文件解码、存储格式和设备控制由宿主实现。库负责图上的坐标、曲线、交互和原始样本访问。

### 2.4 等间隔设备块接入（已有）

```csharp
var group = new SynchronizedWaveformBuffer(channelCount: 4, capacity: 80_000, sampleRate: 20_000);
var scope = new WaveformView { Source = group }; // UI 线程
void OnDeviceFrames(ReadOnlySpan<float> interleaved) => group.AppendInterleaved(interleaved);
```

四路共享同一时钟的设备可以直接交付交错帧。S3 的通用图适配器还可把其中一路作为普通系列叠加到另一条按秒对齐的历史曲线上。

## 3. 总体架构与现有代码迁移

```mermaid
flowchart TD
    Host["上位机 / 文件回放 / 设备适配器"] --> XY["Core · 静态 XY / 流式 XY"]
    Host --> Group["Core · 已有同步等间隔缓冲"]
    XY --> Plot["Avalonia · PlotView + LineSeries"]
    Group --> Adapter["拟增等间隔通道适配器"]
    Adapter --> Plot
    Group --> Scope["Avalonia · 已有 WaveformView"]
    Plot --> Surface["Avalonia DrawingContext"]
    Scope --> Surface
```

| 层 | 负责的决策 | 实现与依赖 |
| --- | --- | --- |
| `PlotSharp.Core` | 原始点、范围、缺口、样本所有权、环形历史、索引、稳定快照 | 纯 .NET。已有 `SampleStore` 和 `IWaveformSource` 按绝对样本序号工作。新增有序 XY 存储与按 X 查询，两条路径共享适用的极值选择与保真规则 |
| `PlotSharp.Avalonia` | 系列外观、轴布局、坐标变换、视口、命中、交互、合并重绘 | 新增 `PlotView`。物理像素宽度和业务视口用于查询可见几何；样式、屏幕坐标和指针事件留在 UI 层 |
| 场景功能 | 上位机的改名、通道树、协议、报警；示波器的触发、时基、零位和同步测量 | 通用宿主和示波器各提供独立示例。已有 `WaveformView`、`SynchronizedWaveformBuffer`、冻结快照和触发配置继续作为现有入口 |
| 基准和验收 | 原始数据真值、三库适配器、桌面窗口与离屏回放 | 相同的数据与交互脚本分别驱动各库。先记录保真、内存和时延，再从测量结果选择优化 |

**迁移顺序。** 第一份功能 PR 在已有两个程序集内增加独立的通用入口。零位、触发线和伏/格由示波器控件维护。通用图接入等间隔组时，按组查询同一写入版本，各通道用采样率和序号计算 X，延用已有 `float` 原始存储。每次抽取共用逻辑，都同时跑现有示波器回放和 XY 的新用例。依赖方向为宿主 → Avalonia → Core，采集服务可单独引用 Core。

## 4. 建议对宿主开放哪些 API

下表为公共契约草案。S1、S2、S3 对应第 8 节的功能交付。接口以宿主确实需要的调用为单位，具体的索引、锁、选点缓存和绘制后端由库维护。

| 所在层 / 阶段 | 签名或成员 | 宿主能依赖的行为 |
| --- | --- | --- |
| Core · S1 | `AxisRange(double min, double max)`、`PlotViewport(AxisRange X, AxisRange Y)` | 业务坐标。视口要求端点和跨度有限且 `max > min`。范围查询包含两端的样本 |
| Core · S1 | `XySample(double X, double Y, bool BreakBefore = false)` | 保留原始坐标及线段边界。单点读数、快照、导出使用相同语义 |
| Core · S1 | `StaticXySource(ReadOnlySpan<double> x, ReadOnlySpan<double> y)`、`StaticXySource(ReadOnlySpan<XySample> samples)` | 构造时校验并复制，可在后台加载。随后只读，可跨线程、多视图共享 |
| Core · S1 | `bool XySource.TryGetNearestSample(double x, out XySample sample)` | 静态及流式源公用的原始点查询；命中规则见第 5 节。`XySource` 初期由库提供实现 |
| Core · S1 | `StaticXySource.Count`、`this[int index]`、`Range FindRange(AxisRange x)` | 半开索引区间 `[start,end)` 覆盖请求范围内的所有点；可遍历、导出并保留重复 X |
| Avalonia · S1 | `PlotView.Series`、`LineSeries(XySource source)` | 每个控件默认拥有独立的可绑定 `ObservableCollection<LineSeries>`。支持添加、移除、排序、整体替换。多图共享源，每图用自己的系列对象与样式 |
| Avalonia · S1 | `LineSeries.Source / Name / Stroke / StrokeThickness / IsVisible`、`PlotView.XAxis.Title / YAxis.Title / ShowGrid` | 宿主可替换来源、改名、换色、设线宽、显隐。线宽单位 DIP；默认颜色和字体跟随主题，轴标签显示数值及宿主指定的单位 |
| Avalonia · S1 | `ViewRange`、`SetViewRange(PlotViewport)`、`SetXRange(AxisRange)`、`FitToData()` | 一次写入一个完整视口；滚轮围绕指针缩放，左键拖动平移。Fit 以可见曲线的有限值求范围 |
| Avalonia · S1 | `event EventHandler<ViewRangeChangedEventArgs> ViewRangeChanged`、`TryGetDataPosition(Point local, out double x, out double y)` | 事件给出 Previous、Current 和原因（用户操作、宿主设值、自动适配，S2 增加跟随）。相同范围重复写入不再通知；绘图区外坐标转换返回 false |
| Core · S2 | `StreamingXySource(int capacity)`、`Append(ReadOnlySpan<double> x, ReadOnlySpan<double> y, bool breakBeforeFirst = false)`、`Append(ReadOnlySpan<XySample> samples)` | 每路独立的有界缓冲。批写同步复制，整个批次成功后对读者可见；样本结构重载可表达批内多个缺口 |
| Core · S2 | `XyCapture CaptureRange(AxisRange x)`、`SourceStatistics GetStatistics()` | `XyCapture.Samples` 是不可变的 `StaticXySource`，同时返回捕获时的源统计。统计包括总接收点数、保留点数、覆盖点数和当前保留 X 范围（空源为 null） |
| Avalonia · S2 | `FollowLatest(double xSpan)`、`PauseFollowing()`、`IsFollowing` | 固定长度的 X 窗口跟随可见实时系列中最大的最新 X；拖动、滚轮或宿主手动设范围时切入回看，恢复跟随由宿主显式调用 |
| Core · S3 | `UniformChannelSource.FromChannel(WaveformGroup group, int channel, double xAtIndexZero = 0)` | 等间隔源在通用图上复用原始 Y 和组内一致性。通道从 0 起，X 单位为秒。已有示波器入口仍支持按 64 位序号进行精确触发与测量 |

**扩展入口。** 先让静态、实时和等间隔三种来源验证读契约。第三方内存映射文件、数据库分页等自有存储需要额外约定读取版本、块租约、取消和释放，再单独评审 `IXyBlockProvider`。用户现在审的是这个扩展方向，具体签名由一个真实适配器验证。PNG 导出、注释层、可替换交互工具及自定义轴格式器也各按独立用例增加。

**宿主诊断与成本。** `SourceStatistics` 拟公开 `TotalAccepted`、`RetainedCount`、`EvictedCount` 和 `RetainedXRange`，前三项满足「累计接收 = 当前保留 + 累计覆盖」。`RetainedXRange` 类型为 `(double Min, double Max)?`，单点时两端可相等。`XyCapture` 把 `RequestedRange`、`Samples` 和同一版本的 `Statistics` 一并交给调用方。库另用 .NET Metrics 暴露批写耗时、绘制耗时和合并刷新次数，宿主按需订阅。两个 `double` 列存储一千万个 XY 点需要约 160 MB 原始坐标空间，另计缺口标记、索引、输入数组与临时快照。容量按每路单独配置，基准报告同时列出稳态占用与加载峰值。

## 5. 容易影响接入的行为契约

| 问题 | 建议规则 |
| --- | --- |
| 坐标、点序和精度 | 各路 X 用有限 `double`，按非递减顺序写入。重复 X 保留输入顺序，可表示垂直阶跃。相同 X 的点数可逐路不同。时间戳在宿主以整数时间差减去会话起点后再转换为相对秒，绝对日期由轴标签格式化 |
| 非法输入与重试 | 长度不等、无穷或 NaN 的 X、批内倒序、首 X 小于已提交的尾 X，整批抛 `ArgumentException`，缓冲内容和已接收计数维持原值。空批次为空操作。成功重放的批次属于宿主去重职责 |
| 缺口与读数 | 非有限 Y 保留原值并切断连线，`BreakBefore` 表示这个有效点开始新段。X 间隔长短本身没有丢包含义。空源、超出保留域、查询落在断段两侧之间时返回 false；精确命中缺样坐标时返回原始缺样值。两点等距选较小 X，同 X 选最后写入的点。命中结果携带真实 X |
| 容量与会话 | 容量以每路点数计。超容量时保留最新的点。单批超过容量也累计全批接收量，超出部分计入历史覆盖。设备报告的丢包、缓冲覆盖、UI 合并刷新使用三个独立口径 |
| 并发和所有权 | 一路由一个逻辑生产者按序提交；多路可并行，读取与写入可并发。读者看到同一路的完整提交版本。跨独立源比较采用 X 对齐；要求同批原子性的设备使用同步组。首次 API 以复制换取所有权明确，超大快照的复制时间与峰值内存纳入基准 |
| 暂停和跟随 | 暂停只固定视口，写入继续；历史被覆盖后图中相应区间显示为空。长期回看先 CaptureRange。快照含请求范围与当时的保留范围，宿主可看出覆盖边界。隐藏所有实时曲线时跟随停在最近位置，重新显示后继续。Y 范围只在明确适配时调整 |
| 自动范围 | 空图初始轴为 0..1。Fit 遇到全隐藏或没有有限点时维持当前视口；单点、常值曲线给出可见边距。视口裁剪包含跨边界线段的相邻端点，隐藏曲线退出适配和命中 |
| 线程与生命周期 | 系列集合、属性、视口操作和视口事件使用 UI 线程。数据源查询可在后台进行。视图在挂载时订阅，移除、替换源或卸载时解绑；重开页签读取最新版本。一个视图关闭后，其他视图和采集任务继续工作 |

## 6. 一帧怎样生成

1. **提交数据。** 静态数据一次建索引；流式 XY 批量校验、写入有界缓存、提交版本，再发刷新通知。各视图将多次到达合并为一次待绘请求。窗口重新挂载时校验版本，处理最后一批通知与绘制相遇的情况。
2. **裁出可见区间。** 有序 XY 按 X 二分找到可见范围与左右相邻点。等间隔序列直接换算样本序号。统一使用实际绘图区的物理像素宽度，缩放与命中使用同一组轴变换。
3. **选取用于显示的点。** 点稀疏时按原始点序画线；密集时按真实 X 所在的像素列保留首、末、极小、极大点，按原始序号还原顺序并去重。先按连续段拆分，再连接。缺口密集时允许工作量随可见段数增长，复杂度和耗时须实测。
4. **绘制和交互。** Avalonia 绘制轴、标签、网格、曲线和交互叠加，复用缓冲及画笔。输入按 DIP 换算业务坐标。原始读数直接查数据源。主题、DPI、大小或视口变更会使相应缓存失效。第一轮实现使用项目已有的 Avalonia 绘制路径。

## 7. 如何证明好用、画对且够快

三类基准各用自己的输入数据、参考图和通过条件。下列规模和耗时是**候选验收目标**，在固定目标机记录第一份基线后定稿。

| 工作负载 | 固定场景 | 记录什么、怎样验收 |
| --- | --- | --- |
| 静态历史 XY | 先跑小规模真值集，再跑 100 万和 1,000 万点；含不等距 X、重复 X、单点尖峰和缺口 | 分开报告加载、复制/建索引、首帧、连续平移与滚轮缩放 P50/P95、原始查询、峰值内存。小数据源逐点对照坐标和断段，大数据固定视口验证极值位置 |
| 独立实时通道 | 8 路异步测试源，以 1 kSa/s 和 10 kSa/s 混合写入，固定每批 100 点；一个全览和一个细节视图，持续 60 秒 | 记录各路接收和覆盖计数、Append P95、批就绪到 UI 记录 P95、绘图时间、GC 与工作集。暂停其中一图、断流重连、关闭再打开，检查剩余视图与数据连续性 |
| 等间隔高速回归 | 复用仓库既有四路 × 1 MSa/s、每路十秒历史、1920×1080 及三库离屏回放 | 检查同步、触发位置、尖峰、缺口和现有像素用例。按原脚本比较修改前后 P95 和内存，再决定是否共享实现。[既有负载与结果](benchmarks/live-stress.md) · [历史回放方法](benchmarks/four-channel-replay.md) |

公共候选目标为目标机 60 Hz 交互时稳态帧生成 P95 ≤ 12 ms，实时批就绪到可见 P95 ≤ 50 ms。实显指标需要呈现观测，UI 测量报告单列。ScottPlot 与 OxyPlot 对照使用适用于同类数据的配置，固定像素、保真、线宽、硬件与输入，至少交错跑 5 轮。候选相对目标为在声明的主负载上帧生成 P95 比两者中较快者低 20%。记录每项的实际差值与内存代价。CI 验证确定性数据和画面，专用机器承担性能门槛与 8 小时稳定性测试。

## 8. 交付顺序与审阅单位

| 阶段 | 交付 | 用户验收 |
| --- | --- | --- |
| S1 · 静态 XY | 数据源、`PlotView`、多系列、两条线性轴、轴标题、原始命中、视口 API 与绑定。独立 Avalonia 宿主只引用作为产品的库项目 | 在自己的窗口加载两组不同间隔、不同长度的 X/Y。相同 X 画在同一位置，缺口处断线；可缩放、拖动、改名、开关显示，能按坐标取原始点 |
| S2 · 独立实时通道 | 后台批写、有界缓存、断段、自动跟随、暂停、区间快照与统计。提供一个模拟设备回调的宿主示例 | 两路不同频率同时更新；暂停一张图后另一张继续滚动；输入缓冲可复用，截取的快照在环形覆盖后仍可导出 |
| S3 · 高负载与复用 | XY 索引、确定性三方回放、等间隔适配器和同步组读版本。按可验收能力分 PR | 用同一通用控件看历史 XY 及已有等间隔通道；现有示波器与新控件分别出具性能和保真结果 |
| S4 · 工程应用与发布 | 评审原始游标和多图联动体验，完成公共 API 清单、XML 注释、线程/内存说明、版本及 NuGet 打包 | 空白上位机项目从包引用启动；接入一份真实录制数据，完成写入、回看、取数与关闭重开。每个增加的能力独立评审 |

每个可用功能集中一次提交、一个 PR，提交信息用类型前缀和中文描述。PR 附宿主复现步骤、截图或读数、对应测试和已测性能范围。评审通过后更新 README 入口与路线图，把历史示波器任务保留为一个应用方向。

## 9. 评审决定与待审事项

| 状态与事项 | 设计 | 对接入方的影响 |
| --- | --- | --- |
| 已确认 · 首版坐标轴 | 每张通用图一条 X 轴、一条 Y 轴 | 同图的多条曲线共用这组坐标轴 |
| 已确认 · 首版曲线与点序 | 沿用提案中的有序 XY 折线。每路 X 非递减，允许不等间隔和重复 X | 重复 X 按写入顺序连接，在该 X 查单个原始点时取末点，区间导出保留所有点 |
| 待审 · 接入所有权 | 建议成功的 `Append` 在返回前把本批数据写入数据源自有的有界缓冲。多个视图共享该源，调用 `CaptureRange` 时生成独立快照 | 宿主可在返回后立即覆写或归还输入数组。S2 验收应在返回后覆写输入，再从两张图读取同一原值，并测量批写耗时和峰值内存 |
| 待审 · 公共 API 的稳定时点 | 先用 S1 独立宿主与 S2 实时宿主检验调用面，再随预发布包标记稳定范围 | 宿主可以早期试接和反馈命名、绑定方式、数据类型。已有示波器 API 单独做兼容回归 |

### VOFA+ 的缓冲区由谁持有

VOFA+ 官方公开的 FireWater 协议引擎读取宿主传入的字节缓冲，将解析出的数值写入每帧自己的 `QVector<float>`。宿主在解析调用返回后，通过常量引用读取插件的帧列表。示例在下一次解析开始时清空该列表，因此跨批保存历史需要另外持有数据。[官方协议引擎接口与 FireWater 源码示例](https://www.vofa.plus/docs/learning/dataengines/development/)

官方将波形图列为未开源控件。上述接口能解释协议帧的生命周期，无法确认从协议帧到曲线历史缓冲的复制次数、共享方式或快照实现。表中的复制式批写是 PlotSharp 拟向上位机提供的契约。[VOFA+ 官方控件说明](https://www.vofa.plus/docs/learning/widgets/introduce/)
