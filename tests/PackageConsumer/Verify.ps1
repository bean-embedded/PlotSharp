# 单独的还原目录保证每次从刚生成的 nupkg 安装相同预发布版本。
[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/packages')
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
    Copy-Item (Join-Path $PSScriptRoot '*.csproj'), (Join-Path $PSScriptRoot 'Program.cs') -Destination $run
    $cache = Join-Path $run 'packages'
    # 独立工程依赖只来自包。宿主已还原的第三方 nupkg 可作为离线源复用。
    $shared = (dotnet nuget locals global-packages --list --force-english-output) -replace '^global-packages:\s*', ''
    $sources = @('--source', $feed, '--source', $shared.Trim())
    dotnet restore $run @sources --packages $cache -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Package-only restore failed' }
    foreach ($id in @('PlotSharp.Core', 'PlotSharp.Avalonia')) {
        $package = Get-Item (Join-Path $feed "$id.0.1.0-preview.1.nupkg")
        $installed = Get-Item (Join-Path $cache "$id/0.1.0-preview.1/$($package.Name)")
        if ((Get-FileHash $package).Hash -ne (Get-FileHash $installed).Hash) { throw "Unexpected $id package" }
    }
    dotnet run --project $run -c Release --no-restore -- (Join-Path $run 'working-set.csv')
    if ($LASTEXITCODE) { throw 'Package-only replay failed' }
} finally { Pop-Location }
