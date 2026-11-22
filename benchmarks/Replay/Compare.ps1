# 在同一台机器上串行运行，轮换引擎的启动顺序；输出 PNG、逐帧耗时、输入哈希和五次 P95 的中位数。
[CmdletBinding()]
param([ValidateRange(1,50)][int]$Rounds=5, [string]$OutputDirectory, [switch]$NoBuild, [switch]$SkiaExperiment, [switch]$Xy)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (!$OutputDirectory) { $OutputDirectory=Join-Path $root ('artifacts/replay/'+(Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
$engines=if ($SkiaExperiment) { @('plotsharp','plotsharp-skia') } else { @('plotsharp','scottplot','oxyplot') }
if ($Xy -and $SkiaExperiment) { throw 'Choose one replay mode.' }
$mode=@(); if ($Xy) { $mode=@('xy') }
$results=@(); $hash=$null; $xHash=$null
Push-Location $root
try {
    if (!$NoBuild) { dotnet build PlotSharp.sln -c Release; if ($LASTEXITCODE) { throw 'Build failed' } }
    for ($r=0;$r -lt $Rounds;$r++) {
        $dir=Join-Path $OutputDirectory ('run-'+($r+1))
        for ($i=0;$i -lt $engines.Count;$i++) {
            $name=$engines[($r+$i)%$engines.Count]
            if ($name -eq 'oxyplot') { dotnet run --project benchmarks/Replay/PlotSharp.OxyPlotReplay -c Release --no-build -- $dir @mode }
            else { dotnet run --project benchmarks/Replay/PlotSharp.ScottPlotReplay -c Release --no-build -- $name $dir @mode }
            if ($LASTEXITCODE) { throw "$name failed; inspect its PNG and JSON in $dir" }
            $row=Get-Content -Raw (Join-Path $dir "$name.json") | ConvertFrom-Json
            if ($null -eq $hash) { $hash=$row.inputSha256 }
            if ($row.inputSha256 -ne $hash -or !$row.spikeVisible -or !$row.gapPreserved) { throw 'Input/quality mismatch' }
            if ($Xy) {
                if (!$row.xSha256) { throw 'Missing X coordinates hash' }
                if (!$xHash) { $xHash=$row.xSha256 }
                if ($row.xSha256 -ne $xHash) { throw 'X coordinates differ' }
            }
            $results += $row
        }
        # 两条路径使用同一 RenderTargetBitmap 和 PNG 编码器，解码后逐像素比较，不比较压缩字节。
        if ($SkiaExperiment) {
            $pair = @($results | Select-Object -Last 2)
            if (!$pair[0].firstFrameRgbaSha256 -or $pair[0].firstFrameRgbaSha256 -ne $pair[1].firstFrameRgbaSha256) {
                throw "Skia and standard replay first frames differ; inspect $dir"
            }
        }
    }
    ConvertTo-Json -InputObject $results -Depth 5 | Set-Content -Encoding utf8 (Join-Path $OutputDirectory 'results.json')
    foreach ($name in $engines) {
        $ordered=@($results | Where-Object name -eq $name | Sort-Object p95Ms)
        $lo=[int][Math]::Floor(($ordered.Count-1)/2); $hi=[int][Math]::Ceiling(($ordered.Count-1)/2)
        '{0,-10} median run P95 = {1:F3} ms' -f $name,(($ordered[$lo].p95Ms+$ordered[$hi].p95Ms)/2)
    }
    Write-Output "Full results: $OutputDirectory"
} finally { Pop-Location }
