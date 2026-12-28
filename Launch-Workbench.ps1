param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src/SpiralLoader.Workbench.Desktop/SpiralLoader.Workbench.Desktop.csproj'
$dll = Join-Path $root 'src/SpiralLoader.Workbench.Desktop/bin/Release/net10.0/SpiralLoader.Workbench.Desktop.dll'
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($CheckOnly) {
    dotnet $dll --headless-check
    exit $LASTEXITCODE
}
# User-invoked desktop only. Workbench does not start the game or server.
dotnet $dll
exit $LASTEXITCODE
