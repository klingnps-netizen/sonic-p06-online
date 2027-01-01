# Builds KnucklesTrial.dll next to this file. Run:  powershell -ExecutionPolicy Bypass -File build.ps1 -Game "D:\Games\P-06"
param([Parameter(Mandatory=$true)][string]$Game,[string]$Src='KnucklesTrial.cs',[string]$Out='',[string]$Extra='')
$g=$Game.TrimEnd('\'); $m="$g\Sonic the Hedgehog_Data\Managed"
if(!$Out){$Out="$PSScriptRoot\KnucklesTrial.dll"}
if(![IO.Path]::IsPathRooted($Src)){$Src="$PSScriptRoot\$Src"}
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
$refs=@('mscorlib','System','System.Core','Assembly-CSharp-firstpass','Rewired_Core' | ForEach-Object { "$m\$_.dll" })
$refs+=@([IO.Directory]::GetFiles($m) | Where-Object { [IO.Path]::GetFileName($_) -match '^(UnityEngine|Unity\.).*\.dll$' })
$refs+=$pub; $refs+="$g\BepInEx\core\BepInEx.dll"; $refs+="$g\BepInEx\core\0Harmony.dll"; if($Extra){$refs+=$Extra.Split([char]44)}
$rsp=[IO.Path]::GetTempFileName()
$lines=@('/nologo','/nostdlib+','/optimize+','/target:library','/unsafe+',"/out:`"$Out`"") + ($refs | ForEach-Object { "/r:`"$_`"" }) + "`"$Src`""
[IO.File]::WriteAllLines($rsp,[string[]]$lines)
"references: $($refs.Count)"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /noconfig "@$rsp"
$c=$LASTEXITCODE; Remove-Item $rsp; exit $c
