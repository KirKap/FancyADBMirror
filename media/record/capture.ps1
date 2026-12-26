param([string]$scene='first')
$ErrorActionPreference='Stop'
$media=Split-Path $PSScriptRoot
$work=Join-Path $media '.studio'
$null=New-Item -Force -ItemType Directory "$work/shots"
$env:TMP=$env:TEMP=$work
$env:DOTNET_CLI_HOME=$work
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe "/out:$work\adb.exe" "$PSScriptRoot\TestTool.cs"
if($LASTEXITCODE){throw 'test tool'}
Copy-Item "$work/adb.exe" "$work/scrcpy.exe" -Force
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR="$work/runtime"
$env:FANCYADBMIRROR_CONSOLE_STORE="$work/console"
$env:FANCYADBMIRROR_DEVICE_IMAGE_CACHE="$work/images"
$env:FANCYADBMIRROR_ODF_BASE_URL='http://127.0.0.1:1/'
$env:STUDIO_SCENE=$scene
$dotnet="$media/../packaging/.tools/dotnet/dotnet.exe"
& $dotnet build "$PSScriptRoot/Studio.csproj" --disable-build-servers -v q -o "$work/hook" "-p:BaseIntermediateOutputPath=$work/obj/"
if($LASTEXITCODE){throw 'build'}
Copy-Item "$media/../release/FancyADBMirror.exe" "$work/FancyADBMirror.exe" -Force
if((Get-FileHash "$work/FancyADBMirror.exe").Hash -ne '55c32100cbde87b0d5ff630155d2255ba27b4de3b23fe225c3f78564b4705621'){throw 'binary mismatch'}
if($scene -eq 'first'){
 Remove-Item "$work/devices","$work/console","$work/calls","$work/shots","$work/move" -Force -Recurse -ErrorAction Ignore
 $null=New-Item -ItemType Directory "$work/shots"
 @{Theme='light';Language='ru';AdbPath="$work\adb.exe";ScrcpyPath="$work\scrcpy.exe"} | ConvertTo-Json | Set-Content -Encoding UTF8 "$work/settings.json"
}
Remove-Item "$work/failure" -ErrorAction Ignore
$env:DOTNET_STARTUP_HOOKS="$work/hook/Studio.dll"
$env:PATH="$work;$env:SystemRoot\System32;$env:SystemRoot"
if(!(Test-Path "$work/adb.exe")){throw 'test adb required'}
$p=Start-Process "$work/FancyADBMirror.exe" '--autostart' -WorkingDirectory $work -PassThru
if(!$p.WaitForExit(90000)){$p.Kill();throw 'timeout'}
if(Test-Path "$work/failure"){Get-Content "$work/failure" -TotalCount 12;throw 'capture'}
Get-Content "$work/assembly"
if($scene -eq 'first'){
 $env:STUDIO_SCENE='again'
 $p=Start-Process "$work/FancyADBMirror.exe" '--autostart' -WorkingDirectory $work -PassThru
 if(!$p.WaitForExit(20000)){$p.Kill();throw 'second launch timeout'}
 if(Test-Path "$work/failure"){Get-Content "$work/failure" -TotalCount 12;throw 'restart capture'}
}
