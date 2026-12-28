param(
    [Parameter(Mandatory)][string]$ManagerAssembly,
    [Parameter(Mandatory)][string]$CoreAssembly
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$managerPath=(Resolve-Path -LiteralPath $ManagerAssembly).Path
$corePath=(Resolve-Path -LiteralPath $CoreAssembly).Path
if([IO.Path]::GetFileName($managerPath) -ne 'ImlightManager.dll' -or [IO.Path]::GetFileName($corePath) -ne 'Imlight.CoreLib.dll'){throw 'Supply the trusted same-version locally built Ahziael assemblies.'}
$sample=Join-Path $repo 'examples/MeridianMend/MeridianMend.ahziael'
$blank=[string](Join-Path $repo ('artifacts/card-gear-sample-'+[guid]::NewGuid().ToString('N')))
if(Test-Path -LiteralPath $blank){throw 'Isolated target must be new.'}
New-Item -ItemType Directory -Path (Join-Path $blank 'Server') -Force|Out-Null
$asm=[Reflection.Assembly]::LoadFrom($managerPath)
$flags=[Reflection.BindingFlags]'Instance,Public,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
function Prop($o,[string]$name){$o.GetType().GetProperty($name,$flags).GetValue($o)}
$ctor=$asm.GetType('Imlight.Setup.ServerManager',$true).GetConstructor($flags,$null,[Type[]]@([string]),$null)
$args1=[object[]]::new(1);$args1[0]=[string]$blank;$manager=$ctor.Invoke($args1)
$share=$asm.GetType('Imlight.Setup.CustomShare',$true)
$args2=[object[]]::new(2);$args2[0]=$manager;$args2[1]=[string]$sample
$receipt=$share.GetMethod('Read',$static).Invoke($null,$args2)
$items=$receipt.GetType().GetProperty('Items',$flags).GetValue($receipt);$left=$receipt.GetType().GetProperty('LeftOut',$flags).GetValue($receipt)
if($items.Count -ne 2 -or $left.Count -ne 0){throw 'Expected exactly two recognized custom entries.'}
$cardTarget=[string](Join-Path $blank 'Server/spiraldb-extra/Customs/CustomCards.json')
$gearTarget=[string](Join-Path $blank 'Server/spiraldb-extra/Customs/CustomGear.json')
$expected=@{'customcard'=$cardTarget;'customgear'=$gearTarget}
$seen=@{}
foreach($item in $items){
    $kind=[string](Prop (Prop (Prop $item 'Item') 'Kind') 'Id')
    $target=[string](Prop $item 'Target')
    if(!$expected.ContainsKey($kind) -or $seen.ContainsKey($kind) -or [IO.Path]::GetFullPath($target) -ne [IO.Path]::GetFullPath($expected[$kind]) -or (Prop $item 'Exists')){throw 'Unexpected manager target or collision.'}
    $seen[$kind]=$true
}
if(@(Get-ChildItem -LiteralPath $blank -Recurse -File).Count -ne 0){throw 'Read-only parser unexpectedly wrote a file.'}
$args3=[object[]]::new(2);$args3[0]=$manager;$args3[1]=$items
$backup=[string]$share.GetMethod('Import',$static).Invoke($null,$args3)
if(!$backup.StartsWith($blank+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)){throw 'Import backup outside sandbox.'}
$core=[Reflection.Assembly]::LoadFrom($corePath)
$cardRead=$core.GetType('Imlight.CoreLib.Game.Spells.CustomCards',$true).GetMethod('Read',$static)
$gearRead=$core.GetType('Imlight.CoreLib.Game.Equipment.CustomGear',$true).GetMethod('Read',$static)
$cardArgs=[object[]]::new(1);$cardArgs[0]=[IO.File]::ReadAllText($cardTarget)
$gearArgs=[object[]]::new(1);$gearArgs[0]=[IO.File]::ReadAllText($gearTarget)
$cards=$cardRead.Invoke($null,$cardArgs);$gear=$gearRead.Invoke($null,$gearArgs)
if($cards.Count -ne 1 -or $gear.Count -ne 1){throw 'Actual CoreLib parsers did not retain both entries.'}
$c=$cards[9150501];$g=$gear[9150502]
if(!$c -or !$g -or (Prop $c 'Name') -ne 'Meridian Mend' -or (Prop $c 'ShownAs') -ne 74836240 -or (Prop $c 'Pips') -ne 2 -or (Prop $c 'Accuracy') -ne 90 -or (Prop $c 'School') -ne 'Life'){throw 'Custom spell changed during import or parse.'}
$effects=Prop $c 'Effects'
if($effects.Count -ne 1 -or (Prop $effects[0] 'Type') -ne 'Heal' -or (Prop $effects[0] 'Amount') -ne 160 -or (Prop $effects[0] 'Target') -ne 'Self'){throw 'Unexpected effect.'}
if((Prop $g 'Slot').ToString() -ne 'Amulet' -or (Prop $g 'Stats').Count -ne 0 -or (Prop $g 'Cards').Count -ne 1 -or (Prop $g 'Cards')[0] -ne 9150501){throw 'Gear linkage changed.'}
[pscustomobject]@{status='PASS';scope='Actual manager import and CoreLib data parsers only; no gameplay or item grant';workspace=$blank;cardSha256=(Get-FileHash -LiteralPath $cardTarget -Algorithm SHA256).Hash.ToLowerInvariant();gearSha256=(Get-FileHash -LiteralPath $gearTarget -Algorithm SHA256).Hash.ToLowerInvariant();backup=$backup}|ConvertTo-Json
