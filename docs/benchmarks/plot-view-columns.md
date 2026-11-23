# 完整 PlotView 增量列缓存桌面验收

2026-11-23，在当前 Windows 开发机的普通 Avalonia 窗口中，四轮的批就绪到可见延迟 P95 下界均超过 50 ms。漏刷新率有三轮低于 1%。每轮使用 1920×1080 物理像素绘图区、四通道各 1 MSa/s、十秒保留窗口、两秒预热、60 秒稳态、物理 60 Hz。

| 轮次 | 漏刷新周期 | 可见 P95 下界（ms） | 桌面回读 P95 上界（ms） | UI 记录 P95（ms） | 桌面直接读到的批号 | 指针移动事件 / 四通道读数更新 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| idle1 | 140 / 3598（3.89%） | 79.22 | 153.60 | 0.98 | 1344 / 3600 | 0 / 0 |
| sweep1 | 23 / 3598（0.64%） | 61.01 | 119.89 | 1.23 | 1259 / 3600 | 29090 / 232 |
| sweep2 | 18 / 3598（0.50%） | 58.06 | 116.47 | 1.04 | 1272 / 3600 | 29093 / 245 |
| idle2 | 13 / 3598（0.36%） | 61.26 | 117.86 | 1.14 | 1268 / 3600 | 0 / 0 |

后续查明原扫动基准在绘图区内产生了大量指针退出事件。原记录中的 750 和 867 ms 受测试输入影响。[修正后的指针与呈现实测](cursor-present.md)

## 场景

窗口使用 `PlotView.FollowLatest`、真实同步数据源、坐标轴、标题、网格，以及 `PlotView` 的指针读数与覆盖层。宿主额外绘制 A/B 两个固定相对时间位置的参考标记。实验曲线层按绝对样本序号切列，重新计算尾部变化列，并以不可变的 64 列位图保存历史。每次视口更新都把完整场景交给 Avalonia 合成器，由它管理窗口交换链。上一轮独立绘图区的 D3D11 宿主自行等待和提交交换链。缓存实现只在本次验收宿主中启用。

静止轮无指针移动。扫动轮只向测试窗口投递鼠标移动消息。两轮在 60 秒内各收到约 2.91 万次移动，发布完整四通道读数 232 和 245 次。计入稳态首尾的读数更新间隔 P95 为 750 和 867 ms。短测还从桌面终态逐列抽查了 110 处双通道历史色标，分别在两条参考线上检测到 120 个彩色笔画像素，并核对了横轴文字。四轮各通道均接收 7200 万点，保留 1000 万点。

## 延迟口径

每批从生产线程准备写入时开始计时。首次把包含该批的缓存视口记录到场景时，记录这一批号和 QPC。只有随后进入 Present 的同窗口交换链帧才有可能包含该视口。取这些候选帧最早的 ETW 显示时间，得到每批的乐观下界。合成器可能提交较旧的场景。找不到尾部提交时，下界退回到场景记录时刻。直接桌面读取使用 CH1、CH2 右端波形的互补色标，取首次读到含该批全部样本的窗口时刻，得到保守上界。两组界限分别在全部 3600 个稳态批次上计算 P95。

各轮桌面直接读到约 35% 至 37% 的批号，其余批次均由后续保留全部样本的视口覆盖。四轮均未出现无效色标。漏刷新按 PresentMon 显示时间间隔和 60 Hz 刷新周期估算，鼠标读数覆盖层也可能触发窗口提交。判定依据是窗口漏刷新率与数据可见延迟同时满足门槛。

[四轮逐批 QPC、鼠标记录、ETW、桌面像素及核验结果](plot-view-columns-runs.zip)

## 复算与复跑

解压记录，在仓库根目录运行 `python benchmarks/DesktopDisplay/verify_plot.py <单轮目录>`。重新采集可在已解锁的 Windows x64 桌面执行，需 .NET 11、C++ 编译器、Python 和 PresentMon 2.6.0。短测使用 Pillow。为 `$presentmon` 设置本机可执行文件路径。

```powershell
$root = 'artifacts/full-plot-trial'
./benchmarks/WaitablePresent/Build.ps1 -OutputDirectory "$root/native"
dotnet build benchmarks/DesktopDisplay -c Release -o "$root/host"
$chart = "$root/host/PlotSharp.DesktopDisplay.exe"
python benchmarks/DesktopDisplay/check_plot_pixels.py $chart "$root/proof"
foreach ($trial in 'idle1','sweep1','sweep2','idle2') {
    $env:PLOTSHARP_PLOT_TRIAL = $trial.TrimEnd('1','2')
    python benchmarks/DesktopDisplay/run.py $chart "$root/native/observer.exe" "$root/$trial" --seconds 60 --panel-hz 60 --presentmon $presentmon
    if ($LASTEXITCODE) { throw "测量失败 $trial" }
    python benchmarks/DesktopDisplay/verify_plot.py "$root/$trial"
}
```
