# Windows 原生窗口的交换链测量。只跟踪本次创建的 Demo PID；不提权、不启动后台服务、不安装 PresentMon。
[CmdletBinding(DefaultParameterSetName='Stress')]
param(
    [Parameter(Mandatory,ParameterSetName='Stress')][string]$DemoExe,
    [Parameter(Mandatory,ParameterSetName='Pointer')][string]$PointerExe,
    [Parameter(Mandatory)][string]$PresentMonExe,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(ParameterSetName='Stress')][ValidateRange(1,120)][int]$Seconds = 60,
    [Parameter(ParameterSetName='Pointer')][switch]$CompositionStages,
    [Parameter(ParameterSetName='Pointer')][switch]$SkipReadoutPaint,
    [Parameter(ParameterSetName='Pointer')][switch]$RenderThreadCpu,
    [Parameter(ParameterSetName='Pointer')][switch]$BatchMarkers,
    [Parameter(ParameterSetName='Pointer')][switch]$NarrowRange,
    [switch]$DefaultComposition
)
$ErrorActionPreference = 'Stop'
if (($RenderThreadCpu -or $SkipReadoutPaint) -and !$CompositionStages) { throw 'RenderThreadCpu/SkipReadoutPaint require CompositionStages.' }
$pointer = $PSCmdlet.ParameterSetName -eq 'Pointer'
$app = if ($pointer) { (Resolve-Path -LiteralPath $PointerExe).Path } else { (Resolve-Path -LiteralPath $DemoExe).Path }
$monitor = (Resolve-Path -LiteralPath $PresentMonExe).Path
# 使用新目录；不能把上轮 CSV 和本轮 JSON 拼在一起，也不能覆盖已保存的测量。
$dir = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$json = if ($pointer) { Join-Path $dir 'pointer.json' } else { Join-Path $dir 'stress.json' }
$csv = Join-Path $dir 'present.csv'
if ($pointer) { $arguments = @('1000', 'live-zoom') }
else { $arguments = @('--stress', '--auto-exit', '--seconds', "$Seconds", '--output', "`"$json`"") }
if (!$DefaultComposition) { $arguments += '--low-latency' }
if ($BatchMarkers) { $arguments += '--batch-markers' }
if ($NarrowRange) { $arguments += '--narrow-range' }
if ($CompositionStages) { $arguments += '--composition-stages' }
if ($SkipReadoutPaint) { $arguments += '--skip-readout-paint' }
if ($RenderThreadCpu) { $arguments += '--render-thread-cpu' }
if ($pointer) { $arguments += @('--report', "`"$json`"") }
$traceTimeout = if ($pointer) { 30 } else { $Seconds + 30 }
# 探针窗口退出后仍保留场景校验的失败原因；没有完整 JSON 的运行不能进统计。
$stderr = Join-Path $dir 'app.stderr.log'
$demo = Start-Process -FilePath $app -ArgumentList $arguments -PassThru `
    -RedirectStandardOutput (Join-Path $dir 'app.stdout.log') -RedirectStandardError $stderr
try {
    & $monitor --process_id $demo.Id --session_name "PlotSharp-$($demo.Id)" --output_file $csv `
        --v1_metrics --qpc_time --no_console_stats --no_track_input --terminate_on_proc_exit --timed $traceTimeout --terminate_after_timed
    if ($LASTEXITCODE) { throw "PresentMon exit code: $LASTEXITCODE" }
    if (!$demo.WaitForExit(30000) -or $demo.ExitCode -ne 0 -or !(Test-Path -LiteralPath $json)) { throw "Demo did not produce a complete report. See: $stderr" }
    if (!(Test-Path -LiteralPath $csv)) { throw "没有观测到本进程的交换链事件；不能报告为 0 ms。UI 报告：$json" }
    python (Join-Path $PSScriptRoot 'summarize.py') $json $csv
    if ($LASTEXITCODE) { throw 'Cannot summarize this trace.' }
} finally { $demo.Dispose() }
