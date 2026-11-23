param([Parameter(Mandatory)][string]$OutputFile)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputFile)
$build = Split-Path $output
$null = New-Item -ItemType Directory -Path $build -Force
if ((Get-Command g++.exe -ErrorAction SilentlyContinue) -and ((& g++.exe -dumpmachine) -match '^x86_64-.*mingw')) {
    & g++.exe -std=c++17 -O2 -static -shared "$PSScriptRoot/presenter.cpp" -o $output -ld3d11 -ldxgi -ldxguid -lcomctl32
} else {
    & cmake -S $PSScriptRoot -B "$build/cmake" -A x64
    if ($LASTEXITCODE) { throw 'Windows x64 C++ toolchain required' }
    & cmake --build "$build/cmake" --config Release
    if (!$LASTEXITCODE) { Copy-Item -LiteralPath "$build/cmake/Release/PlotSharp.Windows.dll" -Destination $output }
}
if ($LASTEXITCODE) { throw 'Windows presenter build failed' }
