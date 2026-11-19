# 诊断专用：从同一提交导出两个 Release 构建。只修改新建的实验副本，不切分支，不改工作树中的控件。
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PresentMonExe, [string]$Revision='HEAD', [ValidateRange(1,120)][int]$Seconds=60)
$ErrorActionPreference='Stop'
$monitor=(Resolve-Path -LiteralPath $PresentMonExe).Path
$repo=(Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$commit=(git -C $repo rev-parse --verify "$Revision^{commit}"); if ($LASTEXITCODE) { throw 'Invalid revision' }
$work=(New-Item -ItemType Directory -Path (Join-Path $repo ("artifacts/trace-cost-"+[guid]::NewGuid().ToString('N')))).FullName
$source=Join-Path $work 'source'; $archive=Join-Path $work 'source.zip'
git -C $repo archive --format=zip "--output=$archive" $commit Directory.Build.props global.json samples src
if ($LASTEXITCODE) { throw 'git archive failed' }
Expand-Archive -LiteralPath $archive -DestinationPath $source
$commit | Set-Content -LiteralPath (Join-Path $work 'revision.txt')
Write-Host "Experiment: $work"
$executables=@{}
foreach ($mode in 'full','two-point') {
    if ($mode -eq 'two-point') {
        $view=Join-Path $source 'src/PlotSharp.Avalonia/WaveformView.cs'
        $text=[IO.File]::ReadAllText($view); $needle='        context.DrawGeometry(null, pen, geometry);'
        if ([regex]::Matches($text,[regex]::Escape($needle)).Count -ne 1) { throw 'WaveformView changed; review the diagnostic substitution.' }
        # 保留原路径的建点/分段成本。仍提交四条随帧移动、跨过绘图区的描边，而不是绘制完全静止的空白窗口。
        $replacement=@"
        var probe = new StreamGeometry();
        using (var pair = probe.Open())
        {
            double inset = Math.Abs(points[0].Value) % 1 * size.Height / 4 + w.Start % 4093 / 4093.0;
            pair.BeginFigure(new Point(0, inset), false);
            pair.LineTo(new Point(size.Width, size.Height - inset));
            pair.EndFigure(false);
        }
        context.DrawGeometry(null, pen, probe);
        GC.KeepAlive(geometry);
"@
        [IO.File]::WriteAllText($view,$text.Replace($needle,$replacement))
    }
    $output=Join-Path $work $mode
    dotnet build (Join-Path $source 'samples/PlotSharp.Demo/PlotSharp.Demo.csproj') -c Release --artifacts-path $output -warnaserror -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw "Build failed: $mode" }
    $executables[$mode]=Join-Path $output 'bin/PlotSharp.Demo/release/PlotSharp.Demo.exe'
}
foreach ($run in 'full-1','two-point-1','two-point-2','full-2') {
    $mode=$run.Substring(0,$run.LastIndexOf('-'))
    & (Join-Path $PSScriptRoot 'Capture.ps1') -DemoExe $executables[$mode] -PresentMonExe $monitor -OutputDirectory (Join-Path $work $run) -Seconds $Seconds
}
Write-Output "原始 UI/Present 记录及对照源码：$work"
