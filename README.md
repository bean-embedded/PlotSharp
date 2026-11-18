# PlotSharp

面向等间隔采样信号的 C# / Avalonia 波形控件。**当前为单通道 MVP**：可以从采集线程批量写入，在实时全览里找到一个只有一个采样周期的尖峰，再冻结并放大到原始点。不是设备驱动，也没有声称比 ScottPlot、OxyPlot 或 VOFA+ 更快。

![真实 Avalonia Demo：单次上升沿捕获，保留 1.80 V 的尖峰](docs/images/capture.png)

## 运行和验收

所有项目均面向 `net11.0`。从源码运行需要 .NET 11 SDK（最低 `11.0.100`，不使用预览版）；在仓库根目录执行 `dotnet --version` 可确认选中的是 `11.0.xxx`。首个验收平台是 Windows。

```sh
dotnet run --project samples/PlotSharp.Demo -c Release
```

1. Demo 以标称 20 kSa/s 输入波形，每两秒注入一个 1.80 V 的单采样尖峰；这是桌面定时器模拟，不是硬实时采集。
2. 点 **单次触发 ↑ 1 V**。达到阈值并收齐触发后的数据时自动冻结。画面含 4096 个触发前样本、触发点本身和 4095 个触发后样本。后台仍在采集。
3. 点 **放大触发点**，可见连续的 17 个原始点。鼠标移到中心点可读绝对样本序号及电压。支持滚轮锚点缩放、左键拖动平移；**全览**查看当前记录，**实时跟随**回到采集尾部。
4. 也可以手动点 **冻结** 保存当前保留的历史（Demo 约 4 秒）。

![同一次冻结记录放大到 17 个原始采样点](docs/images/detail.png)

## 接自己的采集线程

引用 `src/PlotSharp.Avalonia/PlotSharp.Avalonia.csproj`（包含 Core 依赖）。例如在 XAML 命名空间 `xmlns:ps="using:PlotSharp.Avalonia"` 中使用 `<ps:WaveformView Source="{Binding Channel}" />`，或在代码中：

```csharp
// UI 线程；20 kSa/s，保留最近 4 秒
var channel = new WaveformBuffer(capacity: 80_000, sampleRate: 20_000);
var view = new WaveformView { Source = channel };
view.SetVerticalRange(-1, 2);
view.SetWindow(null, 8192); // null = 实时跟随

// 采集回调线程可直接调用。返回后即可复用设备缓冲区。
void OnSamples(ReadOnlySpan<float> block) => channel.Append(block);
```

`WaveformBuffer` 在 `PlotSharp.Core`；`WaveformView` 在 `PlotSharp.Avalonia`。`ArmSingle(new SingleTrigger(1f, 4096, 4095))` 在**原始样本**上检测边沿，允许跨批触发。`Capture` 在完成前为 null，完成后是拥有独立数据的 `FrozenWaveform`；UI 可把它赋给 `Source`。也可设置 `TriggerEdge.Falling`。`NaN` 或无穷值表示已知缺失，渲染不跨缺口连线，也不会跨缺口触发；本版不会自动推断设备丢包。

## 实现与边界

- **Core**：固定容量环形历史、64 位绝对序号、每 64 个样本的区块极值索引。每个像素列按时间顺序输出首、末、最小、最大样本；含缺口时分连续段处理；数据稀疏时输出原始点。没有假设所有帧都只需 O(像素宽度) 时间。
- **Avalonia**：单个自绘控件，约 16 ms 检查一次数据变化，默认 1 个物理像素线宽，不对样本逐个发 UI 事件。控件的配置与视口操作都在 UI 线程上进行。
- **线程与内存**：追加和实时查询按操作加锁，保证单帧一致；冻结/触发时会在锁内复制所需历史。对于极长窗口或超大单批写入，两者可能互相等待。需要稳定回看的数据必须先冻结，活跃环形缓冲中的旧样本终会覆盖。更深的摘要索引、短租约读取与多通道同步留待单独验证。

## 测试和性能探针

```sh
dotnet build PlotSharp.sln -c Release
dotnet test tests/PlotSharp.Tests -c Release --no-build
dotnet run --project benchmarks/PlotSharp.Benchmarks -c Release --no-build
```

测试包含随机窗口与原始数据对照、环绕、尖峰/缺口、跨块上升/下降沿、后台继续写时的冻结所有权，以及真实 Skia 像素、滚轮和 Demo 按钮的无头测试。要重新导出上方截图，可在运行测试前将 `PLOTSHARP_PREVIEW_DIR` 设置为目标目录。

探针为**单线程、非限速的 Core 测量**，4 个独立通道各保留 100 万点，每轮追加 16,667 点/通道，再查询各自整个窗口（1920 列）。预热 30 轮，统计 120 轮，写入和查询分别计时。**不含** UI 绘制、实际上屏、设备输入延迟或竞品；不要将它换算成 FPS。全项目目标与同画质竞品基准口径见 [路线图](ROADMAP.zh-CN.md)。下一里程碑优先做四通道同步显示与同数据回放对照。
