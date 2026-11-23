# 单独的还原目录保证每次从刚生成的 nupkg 验证本次打包版本。
[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/packages', [switch]$WindowsDesktop)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
Push-Location $root
try {
    $feed = [IO.Path]::GetFullPath($OutputDirectory)
    $run = Join-Path $feed ('smoke-' + [Guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $run -Force
    foreach ($project in @('PlotSharp.Core', 'PlotSharp.Avalonia')) {
        dotnet pack "src/$project" -c Release -o $feed --no-build
        if ($LASTEXITCODE) { throw "Could not pack $project" }
    }
    # 无桌面 CI 也要拒绝缺少原生资产的包。开发机可加 -WindowsDesktop 验证真实设备。
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $feed 'PlotSharp.Avalonia.0.1.0.nupkg'))
    try {
        $native = $archive.GetEntry('runtimes/win-x64/native/PlotSharp.Windows.dll')
        if (!$native -or $native.Length -eq 0) { throw 'Missing Windows x64 presenter in NuGet package' }
    } finally { $archive.Dispose() }
    # 还原产物位于项目目录之外，避免把包自带的源文件编入宿主。
    $cache = Join-Path $run 'packages'
    $project = Join-Path $run 'host'
    $null = New-Item -ItemType Directory -Path $project
    Copy-Item (Join-Path $PSScriptRoot '*.csproj'), (Join-Path $PSScriptRoot 'Program.cs') -Destination $project
    '<Project />' | Set-Content (Join-Path $project 'Directory.Build.props')
    # 独立工程依赖只来自包。宿主已还原的第三方 nupkg 可作为离线源复用。
    $shared = (dotnet nuget locals global-packages --list --force-english-output) -replace '^global-packages:\s*', ''
    $sources = @('--source', $feed, '--source', $shared.Trim())
    dotnet restore $project @sources --packages $cache -p:NuGetAudit=false "-p:RestoreFallbackFolders=$($shared.Trim())"
    if ($LASTEXITCODE) { throw 'Package-only restore failed' }
    foreach ($id in @('PlotSharp.Core', 'PlotSharp.Avalonia')) {
        $package = Get-Item (Join-Path $feed "$id.0.1.0.nupkg")
        $installed = Get-Item (Join-Path $cache "$id/0.1.0/$($package.Name)")
        if ((Get-FileHash $package).Hash -ne (Get-FileHash $installed).Hash) { throw "Unexpected $id package" }
    }
    dotnet run --project $project -c Release --no-restore -- (Join-Path $run 'working-set.csv')
    if ($LASTEXITCODE) { throw 'Package-only replay failed' }
    if ($WindowsDesktop) {
        $desktop = Join-Path $run 'desktop'
        $null = New-Item -ItemType Directory -Path $desktop
        Copy-Item "$root/benchmarks/DesktopDisplay/*.cs", "$root/benchmarks/DesktopDisplay/*.csproj" -Destination $desktop
        Copy-Item "$root/Directory.Build.props" -Destination $desktop
        $props = @('-p:UsePlotSharpPackages=true', '-p:NuGetAudit=false')
        dotnet restore $desktop @sources @props --packages $cache "-p:RestoreFallbackFolders=$($shared.Trim())"
        if ($LASTEXITCODE) { throw 'Desktop package restore failed' }
        dotnet build $desktop -c Release --no-restore @props -o "$run/window" -warnaserror
        if ($LASTEXITCODE) { throw 'Desktop package build failed' }
        & "$run/window/PlotSharp.DesktopDisplay.exe" --lifecycle
        if ($LASTEXITCODE) { throw 'Desktop package lifecycle failed' }
        Write-Output "Package desktop acceptance host: $run/window/PlotSharp.DesktopDisplay.exe"
    }
} finally { Pop-Location }
