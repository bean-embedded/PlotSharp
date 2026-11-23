# PlotSharp 上位机接入

面向 .NET 11 和 Avalonia 12.1.4。UI 项目引用 `PlotSharp.Avalonia`，它会自动引入 `PlotSharp.Core`。仅采集、存储和查询数据的服务可以单独引用 Core。

## 0.1.x 公共 API 契约

`0.1.0` 定版的公共声明分别收录在 [Core 清单](../src/PlotSharp.Core/PublicAPI.Shipped.txt) 与 [Avalonia 清单](../src/PlotSharp.Avalonia/PublicAPI.Shipped.txt)。清单覆盖类型、成员、参数、返回类型与可空标注。补丁版本保留这些签名以及下文的采样顺序、批次所有权、区间与线程约定。新声明进入各项目的 `PublicAPI.Unshipped.txt`，发版时更新已发布清单。变更已有契约需要单独说明版本和迁移方式。CI 编译两个库时校验清单，并从刚打的 NuGet 包还原独立窗口程序、录制数据再回放。

## Windows x64 低延迟呈现

```csharp
var plot = new PlotView { UseWindowsPresentation = true, IsSampleCursorEnabled = true };
plot.Series.Add(new LineSeries(UniformChannelSource.FromChannel(group, 0)) { UsePeakEnvelope = true });
plot.FollowLatest(10);
```

`group` 是上位机持有的同步采样组。主窗口显示首帧后，`IsWindowsPresentationActive` 可供界面显示实际状态。勾选此选项的图采用独立的矩形子窗口，坐标轴、读数线和选区随曲线一起提交。需要在图上叠放其他 Avalonia 控件、使用非矩形裁剪或旋转时，保留默认合成模式。缺少受支持的窗口、设备或本机运行库时自动回退。Windows x64 原生库随包分发，源码构建使用 x64 MinGW-w64 或 Visual Studio C++ 和 CMake。

串口监视器的「A/B 游标」在当前窗口放置两条可拖动的边线，并暂停跟随以方便读数。开启 `IsXRangeSelectionEnabled` 的上位机也可以用 Shift 加左键划定 `SelectedXRange`，拖动任一边线调整区间。

## 三种数据来源

| 数据来源 | 创建与写入 | 原始读数与所有权 |
| --- | --- | --- |
| 有序 XY 文件 | `new StaticXySource(x, y)` 或传入 `XySample[]` | 构造时复制。按 `FindRange` 返回的半开下标范围读取 `source[i]` 可保留重复 X |
| 独立设备通道 | 每路一个 `StreamingXySource(capacity)`，调用 `Append(x, y, breakBeforeFirst)` 或 `Append(samples)` | 成功返回即可复用输入。最新一批对读者原子可见，超过容量会覆盖最老的点 |
| 共用采样时钟 | 用 `SynchronizedWaveformBuffer.AppendInterleaved` 写整帧，使用 `UniformChannelSource.FromChannel(group, channel, xAtIndexZero)` 显示 | 按绝对序号除以采样率得到相对秒；同一图帧内同时读取组内所有可见通道。冻结组可按同样方式显示 |

```csharp
var temperature = new StreamingXySource(capacity: 60_000);
var plot = new PlotView();
plot.XAxis.Title = "经过时间 (s)";
plot.YAxis.Title = "温度 (°C)";
plot.Series.Add(new LineSeries(temperature) { Name = "箱内温度" });
plot.SetViewRange(new(new(-10, 0), new(0, 120)));
plot.FollowLatest(10);

// 设备回调可在后台线程执行。X 是相对秒，须有限且逐路非递减。
temperature.Append([0.00, 0.02, 0.05], [21.5, 21.6, 21.8]);
```

## 视图、回看与测量

在 UI 线程维护 `PlotView.Series`。可绑定 `ObservableCollection<LineSeries>`，设置 `Source`、`Name`、`Stroke`、`StrokeThickness` 和 `IsVisible`。每个视图有自己的 X/Y 线性轴、`ShowGrid`、系列样式和跟随状态。滚轮围绕指针缩放，拖动平移。`FitToData()` 对可见曲线求范围。`SetViewRange` 设置两轴，`SetXRange` 可单独联动横轴。

```csharp
// 主图驱动详情的 X。详情的 Y 范围可独立设置。
void LinkX(object? sender, ViewRangeChangedEventArgs e) => detail.SetXRange(e.Current.X);
detail.SetXRange(plot.ViewRange.X);
plot.ViewRangeChanged += LinkX;
detailWindow.Closed += (_, _) => plot.ViewRangeChanged -= LinkX;

plot.PauseFollowing();
var capture = temperature.CaptureRange(plot.ViewRange.X);
var stats = capture.Statistics;
var last = capture.Samples.Count > 0 ? capture.Samples[^1] : (XySample?)null;
plot.FollowLatest(10);
```

使用 `TryGetDataPosition` 把本地指针位置变成业务坐标，再向各可见系列的 `Source.TryGetNearestSample` 读取原始 X/Y。等距选较小 X，同 X 选末点；缺口内部无命中，精确命中非有限值保留缺样值。CSV 导出应保留原始 X/Y 和 `BreakBefore`。暂停跟随只固定视口，采集继续。要在环形覆盖后回看原值，保存 `CaptureRange` 返回的独立快照。

### 显示指针位置附近的原始样本

设置 `plot.IsSampleCursorEnabled = true` 后，可绑定只读的 `plot.SampleCursor`，也可以订阅 `SampleCursorProperty` 的变化。`SampleCursor.X` 是读数线的业务坐标，`Readings` 按图上可见且已接入数据的系列排序。每条读数给出 `Series`、可空的 `Sample` 和 `IsGap`。显示每路时间时使用 `Sample.X`，不同采样率的曲线可能命中不同时间。

| 指针位置 | Sample | IsGap |
| --- | --- | --- |
| 命中有效点 | 原始 X/Y | false |
| 精确命中非有限 Y | 原始 X/Y | true |
| 落在两段之间或缺样区间内 | null | true |
| 超出该路保留范围或数据为空 | null | false |

读数按动画帧更新，同一同步组的通道在一次组锁内读取。指针离开绘图区或开始拖动时，`SampleCursor` 变为 `null`。暂停跟随后，旧样本被实时源覆盖时，读数会反映新的保留范围。

### 总览拖选与细节图

`PlotView.IsXRangeSelectionEnabled` 默认关闭。启用后，Shift + 左键在绘图区拖出横向区间。用户松开时，控件按 X 升序提交一次 `XRangeSelected` 事件。拖出绘图区会将端点限制在可见 X 范围；Esc、丢失捕获和小于 3 DIP 的横向移动保留上一次选区。实时图开始拖选时暂停该图的跟随，采集继续写入。

```csharp
overview.IsXRangeSelectionEnabled = true;
overview.SelectedXRange = detail.ViewRange.X;
overview.XRangeSelected += (_, e) => detail.SetXRange(e.Range);
detail.ViewRangeChanged += (_, e) => overview.SelectedXRange = e.Current.X;
```

`SelectedXRange` 使用业务坐标，支持双向绑定，设置为 `null` 可清除高亮。宿主程序赋值只更新高亮，因此细节图可以反向标记自己在总览中的位置。两张图可共享同一数据源，只有 `CaptureRange` 才会复制区间样本。两图生命周期不同时，应在关闭其中一图时解除这些事件订阅。

### 高密度全览的峰值包络

创建系列时可写成 `new LineSeries(source) { UsePeakEnvelope = true }`。这项设置适用于同步采样、静态 XY 和实时 XY。全览时，每个像素列按连续段填充最低值到最高值的范围；峰值、缺样和断段保留。同一列内的折返顺序要放大后查看。稀疏视口使用原始折线。包络支持不透明纯色，透明或渐变曲线沿用普通描边。是否开启由每条系列独立设置，默认关闭。

## 线程、内存和诊断

- 按批在任意采集线程写入。输入 X 无效、倒序或两列长度不同时整批拒绝。一个逻辑生产者负责一个通道的时间顺序，时间原点与设备丢包标记由宿主提供。
- 视口、显示属性和集合在 UI 线程设置。多个视图共享数据源，关闭页签会解除该图订阅。采集任务由宿主管理。
- `GetStatistics()` 提供累计接收、当前保留、累计覆盖及保留 X 范围。独立通道分别提交，需同一采样时钟时使用同步组。
- 静态 XY 当前每点使用 24 字节的原始结构，4096 点起另建两级索引。流式源在构造时按容量分配，区间快照按实际保留点数复制。可在后台构造大记录或导出快照。
- 同步采集的触发、时基、零位线与 A/B 测量由 `WaveformView`、`SynchronizedWaveformBuffer` 和 `FrozenWaveformGroup` 提供。

使用 .NET `MeterListener` 可按需订阅下列指标。时间单位为毫秒。

| Meter | 指标 | 观测区间 |
| --- | --- | --- |
| `PlotSharp.Core.Xy` | `plotsharp.xy.append.duration` | 每个成功非空 XY 批次从等待写锁到提交完成 |
| `PlotSharp.Avalonia.Xy` | `plotsharp.xy.render.duration` | 通用图在 UI 线程记录完整绘图区的耗时，含轴、选点和几何 |
| `PlotSharp.Avalonia.Refresh` | `plotsharp.refresh.coalesced` | 已有待处理刷新时合并的唤醒次数，每个视图独立统计 |

完整示例见仓库的 `samples/PlotSharp.SerialMonitor`。
