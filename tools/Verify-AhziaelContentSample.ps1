param(
    [Parameter(Mandatory)][string]$ManagerAssembly
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
if(-not (Test-Path -LiteralPath $ManagerAssembly -PathType Leaf)){throw 'Supply the trusted locally built Ahziael Manager managed assembly.'}
$managerPath=(Resolve-Path -LiteralPath $ManagerAssembly).Path
if([IO.Path]::GetFileName($managerPath) -ne 'ImlightManager.dll'){throw 'Expected the trusted Ahziael Manager managed assembly.'}
$sample=Join-Path $repo 'examples/SpiralObservatoryTrial/SpiralObservatoryTrial.ahziael'
$blank=[string](Join-Path $repo ('artifacts/content-sample-'+[guid]::NewGuid().ToString('N')))
if(Test-Path -LiteralPath $blank){throw 'Isolated target must be new.'}
New-Item -ItemType Directory -Path (Join-Path $blank 'Server') -Force|Out-Null
# Invoke only the actual first-party manager's documented data importer in a fresh workspace.
# No server/manager window, game, network session or production installation is started.
$asm=[Reflection.Assembly]::LoadFrom($managerPath)
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
function Prop($o,[string]$name){$o.GetType().GetProperty($name,$flags).GetValue($o)}
$ctor=$asm.GetType('Imlight.Setup.ServerManager',$true).GetConstructor($flags,$null,[Type[]]@([string]),$null)
$args1=[object[]]::new(1);$args1[0]=[string]$blank;$manager=$ctor.Invoke($args1)
$share=$asm.GetType('Imlight.Setup.CustomShare',$true)
$args2=[object[]]::new(2);$args2[0]=$manager;$args2[1]=[string]$sample
$receipt=$share.GetMethod('Read',$static).Invoke($null,$args2)
$items=$receipt.GetType().GetProperty('Items',$flags).GetValue($receipt)
$left=$receipt.GetType().GetProperty('LeftOut',$flags).GetValue($receipt)
if($items.Count -ne 1 -or $left.Count -ne 0){throw 'Expected exactly one recognized custom area.'}
$item=$items[0];$target=[string](Prop $item 'Target');$entry=Prop $item 'Item'
$expected=Join-Path $blank 'Server/spiraldb-extra/ZoneObjects/Lemuria-Interiors-LM_Z00_I08_HallofHeroesInner@SpiralObservatoryTrial.json'
if([IO.Path]::GetFullPath($target) -ne [IO.Path]::GetFullPath($expected) -or (Prop $item 'Exists') -or (Prop (Prop $entry 'Kind') 'Id') -ne 'area'){throw 'Manager did not recognize the exact isolated variant target.'}
if(@(Get-ChildItem -LiteralPath $blank -Recurse -File).Count -ne 0){throw 'Read-only parser unexpectedly wrote a file.'}
$args3=[object[]]::new(2);$args3[0]=$manager;$args3[1]=$items
$backup=[string]$share.GetMethod('Import',$static).Invoke($null,$args3)
if(!(Test-Path -LiteralPath $target -PathType Leaf)){throw 'Manager did not write isolated test area.'}
$area=Get-Content -LiteralPath $target -Raw|ConvertFrom-Json
if($area.Enabled -ne $false -or $area.Variant -ne 'SpiralObservatoryTrial' -or $area.Encounters[0].MinionCount -ne 2){throw 'Imported variant changed unexpectedly.'}
if(!$backup.StartsWith($blank+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Import backup outside sandbox.'}
[pscustomobject]@{status='PASS';scope='Manager data importer only, disabled isolated area; no game/server launch';workspace=$blank;area=$target;backup=$backup;sha256=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant()}|ConvertTo-Json
