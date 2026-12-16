param([Parameter(Mandatory=$true)][string]$BuildDirectory)

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw "Visual Studio locator was not found: $vswhere" }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or -not $installation) { throw 'No Visual Studio installation with x64 C++ build tools was found.' }

$cmake = Get-Command cmake.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $cmake) {
    $cmake = Join-Path $installation 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
}
if (-not (Test-Path -LiteralPath $cmake -PathType Leaf)) { throw "CMake was not found: $cmake" }

& $cmake -S $PSScriptRoot -B $BuildDirectory -A x64
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& $cmake --build $BuildDirectory --config Release --target ShapeTemplateNative
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$redistRoot = Join-Path $installation 'VC\Redist\MSVC'
$redistVersion = Get-ChildItem -LiteralPath $redistRoot -Directory -ErrorAction Stop |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    Select-Object -First 1
if (-not $redistVersion) { throw "No MSVC x64 redistributable version was found under $redistRoot" }

$crtDirectory = Join-Path $redistVersion.FullName 'x64\Microsoft.VC143.CRT'
$nativeOutputDirectory = Join-Path $BuildDirectory 'bin\Release'
$crtFiles = @('concrt140.dll', 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')
foreach ($crtFile in $crtFiles) {
    $source = Join-Path $crtDirectory $crtFile
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Required MSVC runtime file is missing: $source" }
    Copy-Item -LiteralPath $source -Destination (Join-Path $nativeOutputDirectory $crtFile) -Force
}
