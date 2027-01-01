# Builds Multiplayer.dll next to this file. Run:  powershell -ExecutionPolicy Bypass -File build.ps1 -Game "D:\Games\P-06"
# -Game is your P-06 v1.45 folder with the online pack already installed.
param([Parameter(Mandatory=$true)][string]$Game,[string]$Src='',[string]$Out='',[string]$Extra='',[string]$Res='')
$here=Split-Path -Parent $MyInvocation.MyCommand.Path
if(!$Src){$Src=(@('Multiplayer.cs','Online.cs','SteamPlay.cs','Layout.cs') | ForEach-Object { Join-Path $here $_ }) -join ';'}
if(!$Out){$Out=Join-Path $here 'Multiplayer.dll'}
if(!$Res){$Res=Join-Path $here 'layouts.txt'}
$g=$Game.TrimEnd('\'); $m="$g\Sonic the Hedgehog_Data\Managed"
if(!$Extra){$Extra="$g\BepInEx\plugins\KnucklesTrial.dll,$g\BepInEx\plugins\P06Online\Steamworks.NET.dll"}
$srcs=@($Src.Split([char]59))
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
# Reference-only copy of the game code with internal members visible; the game's own DLL is not changed.
$pub="$env:TEMP\p06_ref\Assembly-CSharp.dll"
if(!(Test-Path $pub)){
  New-Item -ItemType Directory -Force (Split-Path $pub) | Out-Null
  [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$g\BepInEx\core\Mono.Cecil.dll")) | Out-Null
  $a=[Mono.Cecil.AssemblyDefinition]::ReadAssembly("$m\Assembly-CSharp.dll")
  foreach($t in $a.MainModule.GetTypes()){
    if($t.IsNested){$t.IsNestedPublic=$true}else{$t.IsPublic=$true}
    foreach($f in $t.Fields){$f.IsPublic=$true}
    foreach($x in $t.Methods){$x.IsPublic=$true}
  }
  $a.Write($pub)
}
$refs=@('mscorlib','System','System.Core','System.Xml','Assembly-CSharp-firstpass','Rewired_Core' | ForEach-Object { "$m\$_.dll" })
$refs+=@([IO.Directory]::GetFiles($m) | Where-Object { [IO.Path]::GetFileName($_) -match '^(UnityEngine|Unity\.).*\.dll$' })
$refs+=$pub; $refs+="$g\BepInEx\core\BepInEx.dll"; $refs+="$g\BepInEx\core\0Harmony.dll"; if($Extra){$refs+=$Extra.Split([char]44)}
$rsp=[IO.Path]::GetTempFileName()
$lines=@('/nologo','/nostdlib+','/optimize+','/target:library','/unsafe+',"/out:`"$Out`"") + ($refs | ForEach-Object { "/r:`"$_`"" }) + ($srcs | ForEach-Object { "`"$_`"" })
if($Res){$lines+="/resource:`"$Res`",layouts.txt"}
[IO.File]::WriteAllLines($rsp,[string[]]$lines)
"references: $($refs.Count)"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /noconfig "@$rsp"
$c=$LASTEXITCODE; Remove-Item $rsp; exit $c
