# Run from the repository root. Only the recovery snippets run, with fake OS APIs.
$ErrorActionPreference='Stop'
$tok=$null;$errs=$null
[void][System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path power-manager.ps1),[ref]$tok,[ref]$errs)
if ($errs){throw $errs[0]}
$exe=Join-Path $env:TEMP "TrayTest-$PID-$(New-Guid).exe"
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /utf8output /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Core.dll /r:System.Management.dll /out:$exe src\AIKeepAliveTray.cs
if($LASTEXITCODE){exit 1}
(Get-Item -LiteralPath $exe).Length
Remove-Item -LiteralPath $exe

$ErrorActionPreference='Stop'
$cs=Get-Content src/AIKeepAliveTray.cs -Encoding utf8 -Raw
$a=$cs.IndexOf('public static void SuppressWindowsScreenSaver(')
$methods=$cs.Substring($a,$cs.IndexOf('public static void EnableAiMode()',$a)-$a)
$mock=@'
using System;
public class AppState {
 public bool PreviousScreenSaveActive;
 public bool ScreenSaverSuppressed;
}
public static class NativeMethods {
 public const uint SPI_GETSCREENSAVEACTIVE=16,SPI_SETSCREENSAVEACTIVE=17,SPIF_UPDATEINIFILE=1,SPIF_SENDCHANGE=2;
 public static bool read=true,write=true,active=true;
 public static int calls,saved;
 public static bool SystemParametersInfo(uint action,uint val,ref bool cur,uint flags){cur=active;return read;}
 public static bool SystemParametersInfo(uint action,uint val,IntPtr param,uint flags){calls++;if(write)active=val!=0;return write;}
 public static void SaveState(AppState state){saved++;}
'@
Add-Type -TypeDefinition ($mock+[Environment]::NewLine+$methods+'}')
$psSrc=(Get-Content power-manager.ps1 -Encoding utf8 -Raw).Replace('[AIKeepAlive.PowerApi]','[NativeMethods]')
$b=$psSrc.IndexOf('function Restore-ScreenSaver')
. ([scriptblock]::Create($psSrc.Substring($b,$psSrc.IndexOf('function Ensure-AiScheme',$b)-$b)))
$c=$psSrc.IndexOf('    $suppressed = [bool]$state.screenSaverSuppressed')
$setBlock=[scriptblock]::Create($psSrc.Substring($c,$psSrc.IndexOf('    $newState =',$c)-$c))
function Save-State($state){[NativeMethods]::SaveState($state)}
function Invoke-TestSet {
 if($lang -eq 'cs'){[NativeMethods]::SuppressWindowsScreenSaver($state);return}
 . $setBlock 3>$null
 $state.ScreenSaverSuppressed=$suppressed
 $state.PreviousScreenSaveActive=$prevSsActive
}
function Invoke-TestRestore {
 if($lang -eq 'cs'){[NativeMethods]::RestoreWindowsScreenSaver($state)}else{Restore-ScreenSaver $state}
}
foreach($lang in 'cs','ps'){
 foreach($initial in $true,$false){
  $state=New-Object AppState
  [NativeMethods]::active=$initial
  [NativeMethods]::read=$false
  [NativeMethods]::calls=0
  Invoke-TestSet
  if([NativeMethods]::calls -or $state.ScreenSaverSuppressed){throw 'read fail'}
  [NativeMethods]::read=$true;[NativeMethods]::write=$false
  Invoke-TestSet
  if($state.ScreenSaverSuppressed){throw 'write fail'}
  [NativeMethods]::write=$true
  Invoke-TestSet
  Invoke-TestSet
  if(!$state.ScreenSaverSuppressed -or $state.PreviousScreenSaveActive -ne $initial -or [NativeMethods]::active){throw 'set'}
  [NativeMethods]::write=$false
  [NativeMethods]::saved=0
  $rejected=$false
  try{Invoke-TestRestore}catch{if($_.Exception.Message -notmatch '恢复屏保失败'){throw};$rejected=$true}
  if(!$rejected -or !$state.ScreenSaverSuppressed -or [NativeMethods]::saved){throw 'restore failure'}
  [NativeMethods]::write=$true
  Invoke-TestRestore
  Invoke-TestRestore
  if($state.ScreenSaverSuppressed -or [NativeMethods]::active -ne $initial -or [NativeMethods]::saved -ne 1){throw 'retry'}
  "$lang $initial OK"
 }
}
