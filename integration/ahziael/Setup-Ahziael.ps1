<#
.SYNOPSIS
Prepare a new isolated Ahziael source checkout at the supported QA revision.
This does not build or start the server, modify the installed game, or apply to an existing checkout.
#>
param(
    [string]$Destination,
    [string]$LocalSource,
    [switch]$NoSubmodules
)
$ErrorActionPreference = 'Stop'
$base = 'fd9cde3d8ff6f9192e48483753dcc208ac156f63'
$expectedTree = 'f0280d3e8bcf9dad781c7da7b2cb53af2469fe49'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (-not $Destination) { $Destination = Join-Path $repoRoot 'external/Ahziael' }
$Destination = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $Destination) { throw 'Destination already exists. Choose a new isolated checkout; it will not be reset.' }
$parent = Split-Path -Parent $Destination
if (-not (Test-Path -LiteralPath $parent -PathType Container)) { throw 'Destination parent must exist.' }
function Invoke-Git { git @args; if ($LASTEXITCODE -ne 0) { throw "git failed ($LASTEXITCODE)" } }
if ($LocalSource) {
    $source = (Resolve-Path -LiteralPath $LocalSource).Path
    Invoke-Git -C $source cat-file -e "$base^{commit}"
    Invoke-Git clone --no-hardlinks --no-checkout $source $Destination
} else {
    Invoke-Git clone --no-checkout --single-branch --branch quality-assurance https://github.com/Niduus/Imlight.git $Destination
}
Invoke-Git -C $Destination config core.autocrlf false
Invoke-Git -C $Destination switch --detach $base
if ((git -C $Destination rev-parse HEAD) -ne $base) { throw 'Pinned source mismatch.' }
if (-not $NoSubmodules) { Invoke-Git -C $Destination submodule update --init }
$patches = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'patches') -Filter '*.patch' -File | Sort-Object Name | ForEach-Object FullName)
if ($patches.Count -ne 13) { throw 'Expected exactly 13 Ahziael patches.' }
Invoke-Git -C $Destination -c user.name=SpiralLoader -c user.email=spiralloader@localhost am @patches
$tree = git -C $Destination rev-parse 'HEAD^{tree}'
if ($LASTEXITCODE -ne 0 -or $tree -ne $expectedTree) { throw 'Patched tree differs from the reviewed QA candidate.' }
if (git -C $Destination status --porcelain) { throw 'Patched checkout is unexpectedly dirty.' }
Write-Host "Ahziael source patch replay PASS: base $base, tree $tree"
Write-Host 'Source checkout only. No game files, build, server startup, or deployment.'
