# 普通窗口可等待交换链实验

2026-11-23，在当前 Windows 开发机上，GPU 直绘的四轮对照表明，等到交换链可接收下一帧再读取视口，能降低提交时的数据年龄。最大帧延迟设为 1、Present 同步间隔为 1 时，候选的两轮桌面可见延迟上界 P95 为 90.54 和 91.35 ms，估算漏刷新率为 16.53% 和 17.50%。两项均超出 50 ms 和 1% 的验收门槛。

## 测量方法

- 有标题栏的 Win32 窗口居中显示。主屏固定 60 Hz，曲线区域为 1920×1080 物理像素。实时输入、信号、四路峰值包络和色标与[原始验收](v010-acceptance.md)一致。每路 1 MSa/s、保留 10 秒，预填 1000 万点，再预热 2 秒、测量 60 秒。每轮结束核验每路接收了 7200 万点，仍保留 1000 万点。
- 实验宿主拥有实际显示该窗口的 D3D11 双缓冲 flip-discard 交换链。Win32 线程处理窗口消息，采集线程写入同步环形缓冲。呈现线程使用这条链的 `GetFrameLatencyWaitableObject()`，读最新已写批次并更新 `PlotView` 的视口和颜色。等待期间仍允许采集。多批到来可合并呈现，同一视口只提交一次。
- 两组都调用等待函数。对照先读视口、绘制，随后等待并提交。候选在绘制前等待。位图路径用 `RenderTargetBitmap` 绘制并上传 BGRA 帧。GPU 路径把同一个 D3D11 后缓冲通过 ANGLE 交给 Avalonia 的 `DrawingContextHelper.RenderAsync` 绘制真实 `PlotView`。窗口宿主管理交换链，控件按原有方式绘制曲线和坐标轴。
- 桌面观察器按曲线互补色读取批号。每次提交前后各取一次 QPC，只有相同 PID、交换链的 ETW Present 入口准确落入本次原生调用的时间区间，才赋予该条显示记录对应的批号。核验器检查所有稳态提交都匹配并且唯一。ETW 的显示时间和桌面像素回读完成时间分别报告。推算被后续窗口覆盖的批次时，逐批检查保留范围。

## 结果

每轮单独计算 P95。顺序栏说明读取视口的时点，参数栏给出最大帧延迟和 Present 同步间隔。绘制列从视口取样开始计时，GPU 路径止于命令发出。数据年龄从批就绪计到 Present 入口。两列可见延迟都从批就绪起算。

| 轮次 | 绘制 | 顺序 | 参数 | 绘制 P95，ms | 提交时数据年龄 P95，ms | ETW 记录覆盖 P95，ms | 桌面回读覆盖 P95，ms | 估算漏刷新 |
| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| A1 | 位图上传 | 取视口后等待 | 1 / 1 | 18.43 | 42.19 | 88.52 | 130.36 | 705 / 3600（19.58%） |
| B1 | 位图上传 | 等待后取视口 | 1 / 1 | 14.64 | 32.47 | 91.83 | 118.17 | 1688 / 3598（46.91%） |
| B2 | 位图上传 | 等待后取视口 | 1 / 1 | 15.49 | 32.20 | 77.11 | 111.39 | 1583 / 3599（43.98%） |
| A2 | 位图上传 | 取视口后等待 | 1 / 1 | 19.41 | 45.09 | 91.90 | 137.45 | 810 / 3600（22.50%） |
| GA1 | GPU 直绘 | 取视口后等待 | 1 / 1 | 10.04 | 38.19 | 79.10 | 102.12 | 437 / 3598（12.15%） |
| GB1 | GPU 直绘 | 等待后取视口 | 1 / 1 | 9.96 | 20.89 | 58.33 | 90.54 | 595 / 3599（16.53%） |
| GB2 | GPU 直绘 | 等待后取视口 | 1 / 1 | 9.30 | 22.56 | 65.68 | 91.35 | 630 / 3601（17.50%） |
| GA2 | GPU 直绘 | 取视口后等待 | 1 / 1 | 9.96 | 36.17 | 78.13 | 98.98 | 307 / 3597（8.53%） |
| GQ2 | GPU 直绘 | 等待后取视口 | 2 / 1 | 10.49 | 20.97 | 80.95 | 108.28 | 379 / 3599（10.53%） |
| GS0 | GPU 直绘 | 等待后取视口 | 1 / 0 | 9.48 | 13.16 | 51.67 | 81.04 | 601 / 3599（16.70%） |

GPU 主对照按 GA1、GB1、GB2、GA2 顺序运行。GQ2 放宽最大帧延迟至 2，GS0 保持最大帧延迟 1 并启用零同步间隔。两组参数探索各测一次。桌面直接读到的不同批号受观察器读取速率限制，完整核验 JSON 单列覆盖率。此实验的选择依据是原门槛同时满足，当前实现保留为性能探针。[十轮原始记录、逐批 QPC、ETW、像素与核验结果](waitable-present-runs.zip)

## 复跑

在 Windows x64 的开发者 PowerShell 中运行。编译器可使用 MSVC 或 MinGW-w64，外部追踪使用 PresentMon 2.6.0。将命令中的 PresentMon 路径替换为本机路径。每轮选择新的输出目录。

```powershell
./benchmarks/WaitablePresent/Build.ps1
$env:PLOTSHARP_FRAME_ORDER = 'wait-first'
$env:PLOTSHARP_FRAME_TRANSPORT = 'gpu'
$env:PLOTSHARP_MAX_LATENCY = '1'
$env:PLOTSHARP_PRESENT_INTERVAL = '1'
python benchmarks/DesktopDisplay/run.py artifacts/waitable-present/host/PlotSharp.WaitablePresent.exe artifacts/waitable-present/host/observer.exe artifacts/waitable-present/trial --seconds 60 --panel-hz 60 --presentmon C:/tools/PresentMon-2.6.0-x64.exe
python benchmarks/DesktopDisplay/analyze.py artifacts/waitable-present/trial
python benchmarks/WaitablePresent/verify.py artifacts/waitable-present/trial
```

将 `PLOTSHARP_FRAME_ORDER` 设为 `snapshot-first` 可复跑对照，`PLOTSHARP_FRAME_TRANSPORT=bitmap` 可复跑位图路径。`analyze.py` 用退出码报告性能门槛，`verify.py` 校验时序和序号并输出分阶段读数。解压原始记录后也可直接运行两个分析脚本。
