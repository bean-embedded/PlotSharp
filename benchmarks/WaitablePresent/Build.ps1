# 在 x64 的开发者 PowerShell 中运行；也支持 PATH 中的 MinGW-w64 g++。
[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/waitable-present/host')
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    $null = New-Item -ItemType Directory -Force -Path $output
    $source = Join-Path $PSScriptRoot 'presenter.cpp'
    $dll = Join-Path $output 'plotsharp_presenter.dll'
    $observer = Join-Path $PSScriptRoot '../DesktopDisplay/observer.cpp'
    $duplication = Join-Path $PSScriptRoot '../DesktopDisplay/duplication.cpp'
    if (Get-Command cl.exe -ErrorAction SilentlyContinue) {
        cl.exe /nologo /EHsc /O2 /std:c++17 /LD /MT $source "/Fo$output/presenter.obj" "/Fe$dll" /link d3d11.lib dxgi.lib dxguid.lib user32.lib gdi32.lib
        if ($LASTEXITCODE) { throw 'Native swap-chain build failed' }
        cl.exe /nologo /EHsc /O2 /std:c++17 $observer "/Fo$output/observer.obj" "/Fe$output/observer.exe" /link user32.lib gdi32.lib
        if ($LASTEXITCODE) { throw 'Desktop observer build failed' }
        cl.exe /nologo /EHsc /O2 /std:c++17 $duplication "/Fo$output/duplication.obj" "/Fe$output/duplication.exe" /link d3d11.lib dxgi.lib dxguid.lib user32.lib
    } else {
        g++.exe -std=c++17 -O2 -shared -static $source -o $dll -ld3d11 -ldxgi -ldxguid -luser32 -lgdi32
        if ($LASTEXITCODE) { throw 'Native swap-chain build failed' }
        g++.exe -std=c++17 -O2 -static $observer -o (Join-Path $output 'observer.exe') -lgdi32 -luser32
        if ($LASTEXITCODE) { throw 'Desktop observer build failed' }
        g++.exe -std=c++17 -O2 -static $duplication -o (Join-Path $output 'duplication.exe') -ld3d11 -ldxgi -ldxguid -luser32
    }
    if ($LASTEXITCODE) { throw 'Desktop duplication observer build failed' }
    dotnet build $PSScriptRoot -c Release -o $output -warnaserror -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Managed host build failed' }
} finally { Pop-Location }
