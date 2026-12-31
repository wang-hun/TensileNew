param([Parameter(Mandatory = $true)][string]$BuildDirectory)

$ErrorActionPreference = 'Stop'
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $installation) { throw 'Visual Studio x64 C++ build tools are required.' }

$cmake = Get-Command cmake.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $cmake) {
    $cmake = Join-Path $installation 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
}

$redistRoot = Join-Path $installation 'VC\Redist\MSVC'
$redist = Get-ChildItem -LiteralPath $redistRoot -Directory |
    Where-Object {
        (Test-Path -LiteralPath (Join-Path $_.FullName 'x64\Microsoft.VC143.CRT\msvcp140.dll')) -and
        (Test-Path -LiteralPath (Join-Path $_.FullName 'x64\Microsoft.VC143.OpenMP\vcomp140.dll'))
    } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1
if (-not $redist) { throw "Missing the x64 Visual C++ CRT or OpenMP redistribution files under $redistRoot." }

& $cmake -S $PSScriptRoot -B $BuildDirectory -G 'Visual Studio 17 2022' -A x64
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $cmake --build $BuildDirectory --config Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$runtimeDirectory = Join-Path $BuildDirectory 'runtime'
$crtDirectory = Join-Path $redist.FullName 'x64\Microsoft.VC143.CRT'
$openMpDirectory = Join-Path $redist.FullName 'x64\Microsoft.VC143.OpenMP'
New-Item -Path $runtimeDirectory -ItemType Directory -Force | Out-Null
foreach ($name in @('concrt140.dll', 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')) {
    Copy-Item -LiteralPath (Join-Path $crtDirectory $name) -Destination $runtimeDirectory
}
Copy-Item -LiteralPath (Join-Path $openMpDirectory 'vcomp140.dll') -Destination $runtimeDirectory
