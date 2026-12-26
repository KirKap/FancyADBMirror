<#
.SYNOPSIS
    Verifies the FancyADBMirror portable release: ZIP + unpacked release\ folder.

.DESCRIPTION
    Checks:
      * ZIP extracts into a path with spaces and Cyrillic; payload hygiene;
        SHA-256 of FancyADBMirror.exe / ZIP match BUILD-INFO.txt and .sha256.
      * release\ contains FancyADBMirror.exe and docs directly in the folder and
        they are byte-identical to the ZIP payload. Extra user files in release\
        (data\, tools\, adb.exe, scrcpy.exe, etc.) are allowed and never touched.
      * Both FancyADBMirror.exe copies are launched in isolation (PATH with only
        System32, no adb/scrcpy/dotnet; redirected LOCALAPPDATA/APPDATA/USERPROFILE/
        TEMP; single-file bundle extracted into the sandbox).

    Safety rules built into this script:
      * It never touches existing FancyADBMirror, adb or scrcpy processes. If any
        FancyADBMirror.exe is already running, verification stops instead of
        launching (the app is single-instance and would otherwise activate the
        existing one).
      * Only the process started by this script (its own PID / Process object) is
        asked to close. Nothing is ever stopped by image name.
      * Real settings locations (src\FancyADBMirror.App\data,
        %LOCALAPPDATA%\FancyADBMirror\settings.json, release\data\settings.json)
        are hashed before and after; any change fails verification.
      * The autostart registry value HKCU\Software\Microsoft\Windows\CurrentVersion\Run
        \FancyADBMirror is snapshotted. If it is registered for a path other than
        the copy being tested, that launch is refused (starting the app would
        rewrite the value to its own path); any change fails verification.
      * If release\data\settings.json already exists with "CloseAction": "tray",
        closing the main window is expected to hide the release copy to the tray;
        the verifier then terminates only its own PID. Settings are never edited.

.NOTES
    Usage: pwsh -NoProfile -File packaging\verify-release.ps1 [-ZipPath <zip>]
           [-ReleaseDir <dir>] [-AliveSeconds 5] [-WindowTimeoutSeconds 30]
#>
[CmdletBinding()]
param(
    [string]$ZipPath = '',
    [string]$ReleaseDir = '',
    [int]$AliveSeconds = 5,
    [int]$WindowTimeoutSeconds = 30
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$PackagingDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent $PackagingDir
$Product = 'FancyADBMirror'
$ExeName = "$Product.exe"
$DistDir = Join-Path $PackagingDir 'dist'
$VerifyDir = Join-Path $PackagingDir 'verify'
$ExtractBase = Join-Path $VerifyDir 'Распаковка тест'
$ExtractDir = Join-Path $ExtractBase "$Product портативная"
$SandboxRoot = Join-Path $VerifyDir 'sandbox'
$LogPath = Join-Path $VerifyDir 'verify-result.txt'
if ([string]::IsNullOrWhiteSpace($ReleaseDir)) { $ReleaseDir = Join-Path $RepoRoot 'release' }
$ReleaseDir = [IO.Path]::GetFullPath($ReleaseDir)

$requiredArchiveFiles = @($ExeName, 'README.txt', 'THIRD-PARTY-NOTICES.txt', 'BUILD-INFO.txt')

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-FileState([string]$Path) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $f = Get-Item -LiteralPath $Path
        return [pscustomobject]@{ Exists = $true; Length = $f.Length; Ticks = $f.LastWriteTimeUtc.Ticks; Sha = (Get-Sha256 $Path) }
    }
    return [pscustomobject]@{ Exists = $false; Length = 0; Ticks = 0; Sha = '' }
}

function Test-SameState($A, $B) {
    return ($A.Exists -eq $B.Exists -and $A.Length -eq $B.Length -and $A.Ticks -eq $B.Ticks -and $A.Sha -eq $B.Sha)
}

function Get-StateText($S) {
    if (-not $S.Exists) { return 'absent' }
    return ("present, {0} bytes, sha256 {1}" -f $S.Length, $S.Sha)
}

function Get-ProcessSnapshot([string[]]$Names) {
    $res = @()
    foreach ($n in $Names) {
        $res += @(Get-Process -Name $n -ErrorAction SilentlyContinue | ForEach-Object { [pscustomobject]@{ Name = $_.ProcessName; Id = $_.Id } })
    }
    return $res
}

function Get-AutostartValue {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path -Path $key)) { return $null }
    $item = Get-ItemProperty -Path $key -Name $Product -ErrorAction SilentlyContinue
    if ($null -eq $item) { return $null }
    $value = $item.$Product
    if ($null -eq $value) { return $null }
    return [string]$value
}

$failures = New-Object System.Collections.Generic.List[string]
$notes = New-Object System.Collections.Generic.List[string]
$report = New-Object System.Collections.Generic.List[string]
$script:exitCode = 1

function Add-Report([string]$Line) { $script:report.Add($Line); Write-Host $Line }
function Add-Fail([string]$Text) { $script:failures.Add($Text); Write-Host "[FAIL] $Text" -ForegroundColor Red }

function Invoke-IsolatedLaunch {
    param(
        [string]$Label,
        [string]$ExePath,
        [string]$WorkingDir,
        [string]$PortableSettingsPath
    )
    $tag = "[verify:$Label]"
    # Autostart guard: on startup the app updates an already registered, outdated
    # HKCU\...\Run value to its own exe path. Launching a copy whose path differs
    # from the registered value would modify the user's real autostart entry.
    $expectedAutostart = '"' + [IO.Path]::GetFullPath($ExePath) + '" --autostart'
    if ($null -ne $script:autostartBefore -and -not [string]::Equals($script:autostartBefore.Trim(), $expectedAutostart, [StringComparison]::OrdinalIgnoreCase)) {
        Add-Fail ("$tag Autostart registry value is registered for another path ('{0}'); launching this copy would rewrite the user's autostart entry. Launch skipped; disable autostart in the app and re-run." -f $script:autostartBefore)
        return
    }
    $sandbox = Join-Path $SandboxRoot $Label
    if (Test-Path -LiteralPath $sandbox) { Remove-Item -LiteralPath $sandbox -Recurse -Force }
    $profileDir = Join-Path $sandbox 'profile'
    $localDir = Join-Path $sandbox 'appdata-local'
    $roamingDir = Join-Path $sandbox 'appdata-roaming'
    $tempDir = Join-Path $sandbox 'temp'
    $bundleDir = Join-Path $sandbox 'bundle-extract'
    foreach ($d in @($profileDir, $localDir, $roamingDir, $tempDir, $bundleDir)) { New-Item -ItemType Directory -Force -Path $d | Out-Null }

    $portableDir = Split-Path -Parent $PortableSettingsPath
    $beforePortable = Get-FileState $PortableSettingsPath
    $beforePortableDir = Test-Path -LiteralPath $portableDir
    $trayOnClose = $false
    if ($beforePortable.Exists) {
        try {
            $portableJson = Get-Content -LiteralPath $PortableSettingsPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($null -ne $portableJson.CloseAction -and [string]$portableJson.CloseAction -ieq 'tray') { $trayOnClose = $true }
        } catch {
            $notes.Add("$tag Could not parse existing portable settings ($PortableSettingsPath): $($_.Exception.Message)")
        }
    }
    if ($trayOnClose) {
        Add-Report "$tag Existing portable settings request CloseAction=tray; closing the main window is expected to hide the app to the tray (settings are not modified by the verifier)"
    }
    $beforeProcs = @(Get-ProcessSnapshot @('adb', 'scrcpy'))
    $proc = $null
    $ownPid = -1
    $launched = $false

    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ExePath
        $psi.WorkingDirectory = $WorkingDir
        $psi.UseShellExecute = $false
        $envMap = $psi.Environment
        if ($null -eq $envMap) { $envMap = $psi.EnvironmentVariables }
        $envMap['LOCALAPPDATA'] = $localDir
        $envMap['APPDATA'] = $roamingDir
        $envMap['USERPROFILE'] = $profileDir
        $envMap['HOME'] = $profileDir
        $envMap['TEMP'] = $tempDir
        $envMap['TMP'] = $tempDir
        $envMap['PATH'] = "$env:SystemRoot\System32;$env:SystemRoot"
        $envMap['DOTNET_ROOT'] = (Join-Path $sandbox 'no-dotnet')
        $envMap['DOTNET_ROOT(x86)'] = (Join-Path $sandbox 'no-dotnet')
        $envMap['DOTNET_MULTILEVEL_LOOKUP'] = '0'
        $envMap['DOTNET_BUNDLE_EXTRACT_BASE_DIR'] = $bundleDir
        foreach ($key in @('ADB_SERVER_SOCKET', 'ANDROID_ADB_SERVER_PORT', 'ANDROID_SERIAL', 'ANDROID_HOME', 'ANDROID_SDK_ROOT')) {
            if ($envMap.ContainsKey($key)) { $envMap.Remove($key) }
        }
        Add-Report ("{0} Launching isolated: {1} (PATH=<System32 only>; LOCALAPPDATA={2}; TEMP={3})" -f $tag, $ExePath, $localDir, $tempDir)

        $launchAt = (Get-Date).ToUniversalTime()
        $proc = [System.Diagnostics.Process]::Start($psi)
        if ($null -eq $proc) { throw "Process.Start returned null" }
        $launched = $true
        $ownPid = $proc.Id
        Add-Report "$tag Started $ExeName PID $ownPid"

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        try { $null = $proc.WaitForInputIdle(15000) } catch { }
        while ($sw.Elapsed.TotalSeconds -lt $WindowTimeoutSeconds) {
            if ($proc.HasExited) { break }
            $proc.Refresh()
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { break }
            Start-Sleep -Milliseconds 200
        }

        if ($proc.HasExited) {
            Add-Fail ("$tag $ExeName exited before showing a window (exit code {0})" -f $proc.ExitCode)
            try {
                $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $launchAt.AddSeconds(-2); Level = 2 } -MaxEvents 30 -ErrorAction SilentlyContinue |
                        Where-Object { $_.Message -match $Product } | Select-Object -First 2)
                foreach ($e in $ev) { Add-Report ("$tag EventLog {0} {1}: {2}" -f $e.TimeCreated, $e.ProviderName, (($e.Message -split "`r?`n" | Select-Object -First 4) -join ' | ')) }
            } catch { }
        } else {
            $proc.Refresh()
            $handle = $proc.MainWindowHandle
            if ($handle -eq [IntPtr]::Zero) {
                Add-Fail "$tag $ExeName is running but no main window appeared within $WindowTimeoutSeconds s"
            } else {
                $title = $proc.MainWindowTitle
                Add-Report ("$tag Main window shown in {0:N1} s; title: '{1}'; HWND 0x{2:X}; responding: {3}" -f $sw.Elapsed.TotalSeconds, $title, $handle.ToInt64(), $proc.Responding)
                if ($proc.Responding -ne $true) { Add-Fail "$tag Main window is not responding" }
                if ([string]::IsNullOrWhiteSpace($title)) { $notes.Add("$tag Main window title is empty") }

                $aliveSw = [System.Diagnostics.Stopwatch]::StartNew()
                $exitedEarly = $false
                while ($aliveSw.Elapsed.TotalSeconds -lt $AliveSeconds) {
                    Start-Sleep -Milliseconds 250
                    $proc.Refresh()
                    if ($proc.HasExited) { $exitedEarly = $true; break }
                }
                if ($exitedEarly) {
                    Add-Fail ("$tag $ExeName exited during the {0} s alive check (exit code {1})" -f $AliveSeconds, $proc.ExitCode)
                } else {
                    $proc.Refresh()
                    Add-Report ("$tag Process alive and window present after {0} s (PID {1})" -f $AliveSeconds, $ownPid)
                    if ($proc.MainWindowHandle -eq [IntPtr]::Zero) { Add-Fail "$tag Main window disappeared during the alive check" }

                    # Child processes / adb / scrcpy activity
                    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $ownPid" -ErrorAction SilentlyContinue)
                    foreach ($c in $children) {
                        if ($c.Name -match '^(adb|scrcpy)\.exe$') { Add-Fail "$tag App spawned $($c.Name) (PID $($c.ProcessId))" }
                        else { $notes.Add("$tag Child process observed: $($c.Name) (PID $($c.ProcessId))") }
                    }
                    $nowProcs = @(Get-ProcessSnapshot @('adb', 'scrcpy'))
                    $beforeKeys = @($beforeProcs | ForEach-Object { "$($_.Name):$($_.Id)" })
                    $newProcs = @($nowProcs | Where-Object { $beforeKeys -notcontains "$($_.Name):$($_.Id)" })
                    if ($newProcs.Count -gt 0) {
                        Add-Fail ("$tag New adb/scrcpy processes appeared during launch: " + (($newProcs | ForEach-Object { "$($_.Name) PID $($_.Id)" }) -join ', '))
                    } else { Add-Report "$tag No adb/scrcpy processes were started (no phone interaction)" }
                    if ($children.Count -eq 0) { Add-Report "$tag App spawned no child processes" }

                    # Settings side effects while running
                    $writes = @(Get-ChildItem -LiteralPath $profileDir, $localDir, $roamingDir -Recurse -File -Filter 'settings.json' -ErrorAction SilentlyContinue)
                    if ($writes.Count -gt 0) {
                        Add-Fail ("$tag App wrote settings into redirected profile on startup: " + (($writes | ForEach-Object FullName) -join ', '))
                    } else { Add-Report "$tag No settings.json was created in the redirected profile" }
                    $portableRun = Get-FileState $PortableSettingsPath
                    if (-not (Test-SameState $beforePortable $portableRun)) {
                        Add-Fail ("$tag Portable settings changed during startup: {0} -> {1}" -f (Get-StateText $beforePortable), (Get-StateText $portableRun))
                    } elseif ($beforePortable.Exists) {
                        Add-Report "$tag Existing portable settings untouched: $PortableSettingsPath ($(Get-StateText $portableRun))"
                    } else {
                        Add-Report "$tag No portable settings created next to exe: $PortableSettingsPath"
                    }
                    if ($beforePortableDir -ne (Test-Path -LiteralPath $portableDir)) {
                        Add-Fail "$tag Portable data directory existence changed: $portableDir"
                    }
                }
            }
        }

        # Close ONLY the process started here.
        if ($launched -and $null -ne $proc) {
            $closedGracefully = $false
            $killedOwn = $false
            if (-not $proc.HasExited) {
                $sent = $false
                try { $sent = $proc.CloseMainWindow() } catch { $sent = $false }
                if ($trayOnClose) {
                    # CloseAction=tray from the user's existing settings: WM_CLOSE hides the window.
                    if ($sent) {
                        $hideSw = [System.Diagnostics.Stopwatch]::StartNew()
                        while ($hideSw.Elapsed.TotalSeconds -lt 4) {
                            Start-Sleep -Milliseconds 200
                            $proc.Refresh()
                            if ($proc.HasExited -or $proc.MainWindowHandle -eq [IntPtr]::Zero) { break }
                        }
                    }
                    $proc.Refresh()
                    if ($proc.HasExited) {
                        $closedGracefully = $true
                    } elseif ($proc.MainWindowHandle -eq [IntPtr]::Zero) {
                        Add-Report "$tag CloseAction=tray: main window hidden to tray as configured; terminating only own PID $ownPid"
                        $killedOwn = $true
                        try { $proc.Kill(); $null = $proc.WaitForExit(5000) } catch { Add-Fail "$tag Could not terminate own process PID ${ownPid}: $($_.Exception.Message)" }
                    } else {
                        Add-Fail "$tag Main window did not hide or close within 4 s (CloseAction=tray); verifier terminated only its own PID $ownPid"
                        $killedOwn = $true
                        try { $proc.Kill(); $null = $proc.WaitForExit(5000) } catch { Add-Fail "$tag Could not terminate own process PID ${ownPid}: $($_.Exception.Message)" }
                    }
                } else {
                    if ($sent) { $closedGracefully = $proc.WaitForExit(10000) }
                    if (-not $proc.HasExited) {
                        Add-Fail ("$tag App did not exit within 10 s after its main window was closed (application shutdown is missing); verifier terminated only its own PID $ownPid")
                        $killedOwn = $true
                        try { $proc.Kill(); $null = $proc.WaitForExit(5000) } catch { Add-Fail "$tag Could not close own process PID ${ownPid}: $($_.Exception.Message)" }
                    }
                }
            }
            if ($proc.HasExited) {
                if ($closedGracefully) {
                    Add-Report ("$tag Own process PID {0} closed via main window, exit code {1}" -f $ownPid, $proc.ExitCode)
                    if ($proc.ExitCode -ne 0) { Add-Fail "$tag App exited with code $($proc.ExitCode) after closing its window" }
                } elseif ($killedOwn) {
                    $notes.Add("$tag Own process PID $ownPid was terminated by verifier only; exit code $($proc.ExitCode)")
                } else {
                    $notes.Add("$tag Own process PID $ownPid ended with exit code $($proc.ExitCode)")
                }
            } else {
                Add-Fail "$tag Own process PID $ownPid is still running after cleanup attempt"
            }
        }
    } catch {
        Add-Fail "$tag $($_.Exception.Message)"
    } finally {
        if ($launched -and $null -ne $proc) {
            try {
                if (-not $proc.HasExited) {
                    $null = $proc.CloseMainWindow()
                    if (-not $proc.WaitForExit(5000)) { $proc.Kill(); $null = $proc.WaitForExit(3000) }
                }
            } catch { }
        }
    }
}

try {
    New-Item -ItemType Directory -Force -Path $VerifyDir | Out-Null

    if ([string]::IsNullOrWhiteSpace($ZipPath)) {
        $candidates = @(Get-ChildItem -LiteralPath $DistDir -Filter "$Product-*-win-x64-portable.zip" -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
        if ($candidates.Count -eq 0) { throw "No release ZIP found in $DistDir. Run build-release.ps1 first." }
        $ZipPath = $candidates[0].FullName
    }
    $ZipPath = [IO.Path]::GetFullPath($ZipPath)
    if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) { throw "ZIP not found: $ZipPath" }

    # Single-instance guard: never steal focus / interfere with an already running app.
    $existing = @(Get-Process -Name $Product -ErrorAction SilentlyContinue)
    if ($existing.Count -gt 0) {
        throw ("$Product is already running (PID: " + (($existing | ForEach-Object Id) -join ', ') + "). " +
               "Verification will not launch or stop it; close it manually and re-run.")
    }

    $realPortable = Join-Path $RepoRoot "src\$Product.App\data\settings.json"
    $realPortableDir = Join-Path $RepoRoot "src\$Product.App\data"
    $realFallback = Join-Path $env:LOCALAPPDATA "$Product\settings.json"
    $beforePortable = Get-FileState $realPortable
    $beforeFallback = Get-FileState $realFallback
    $beforeDirExists = Test-Path -LiteralPath $realPortableDir
    $script:autostartBefore = Get-AutostartValue
    if ($null -eq $script:autostartBefore) {
        Add-Report "[verify] Autostart registry value (HKCU Run\FancyADBMirror): absent"
    } else {
        Add-Report "[verify] Autostart registry value (HKCU Run\FancyADBMirror): $($script:autostartBefore)"
    }

    Add-Report "[verify] ZIP: $ZipPath"
    Add-Report ("[verify] ZIP size: {0:N0} bytes, SHA256 {1}" -f (Get-Item -LiteralPath $ZipPath).Length, (Get-Sha256 $ZipPath))
    $zipSidecar = "$ZipPath.sha256"
    if (Test-Path -LiteralPath $zipSidecar -PathType Leaf) {
        $expectedZipSha = ((Get-Content -LiteralPath $zipSidecar -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        if ($expectedZipSha -ne (Get-Sha256 $ZipPath)) { Add-Fail "ZIP SHA-256 does not match sidecar $zipSidecar" }
        else { Add-Report "[verify] ZIP SHA-256 matches sidecar" }
    }

    # 1. Extract into a path with spaces and Cyrillic ------------------------
    foreach ($d in @($ExtractBase, $SandboxRoot)) {
        if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
    }
    New-Item -ItemType Directory -Force -Path $ExtractDir | Out-Null
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $ExtractDir -Force
    Add-Report "[verify] Extracted to: $ExtractDir"

    $exe = @(Get-ChildItem -LiteralPath $ExtractDir -Recurse -Filter $ExeName -File)
    if ($exe.Count -ne 1) { throw "Expected exactly one $ExeName in archive, found $($exe.Count)" }
    $exe = $exe[0]
    $payloadDir = $exe.DirectoryName
    if ($payloadDir -ne (Join-Path $ExtractDir $Product)) { Add-Fail "Unexpected archive layout: $payloadDir" }
    if ($exe.FullName -notmatch '[А-Яа-яЁё ]') { Add-Fail "Extraction path has no Cyrillic/spaces: $($exe.FullName)" }
    Add-Report ("[verify] EXE: {0} ({1:N0} bytes), SHA256 {2}" -f $exe.FullName, $exe.Length, (Get-Sha256 $exe.FullName))

    $payloadFiles = @(Get-ChildItem -LiteralPath $payloadDir -Recurse -File | Sort-Object FullName)
    Add-Report ("[verify] Payload: " + (($payloadFiles | ForEach-Object { $_.FullName.Substring($payloadDir.Length + 1) }) -join ', '))
    $forbidden = @('adb.exe', 'scrcpy.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'settings.json')
    foreach ($f in $payloadFiles) {
        if ($forbidden -contains $f.Name.ToLowerInvariant()) { Add-Fail "Forbidden file in archive: $($f.Name)" }
        if ($f.Extension -in @('.pdb', '.log', '.user')) { Add-Fail "Debug/log artifact in archive: $($f.Name)" }
    }
    foreach ($req in $requiredArchiveFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $payloadDir $req) -PathType Leaf)) { Add-Fail "Missing required archive file: $req" }
    }

    $buildInfoPath = Join-Path $payloadDir 'BUILD-INFO.txt'
    if (Test-Path -LiteralPath $buildInfoPath) {
        $buildInfo = Get-Content -LiteralPath $buildInfoPath -Raw
        $m = [regex]::Match($buildInfo, [regex]::Escape($ExeName) + '\s+SHA256:\s*([0-9a-fA-F]{64})')
        if (-not $m.Success) { Add-Fail "BUILD-INFO.txt has no $ExeName SHA256 line" }
        elseif ($m.Groups[1].Value.ToLowerInvariant() -ne (Get-Sha256 $exe.FullName)) { Add-Fail "$ExeName SHA256 does not match BUILD-INFO.txt" }
        else { Add-Report "[verify] $ExeName SHA-256 matches BUILD-INFO.txt" }
    }
    $readmePath = Join-Path $payloadDir 'README.txt'
    if (Test-Path -LiteralPath $readmePath) {
        $readme = Get-Content -LiteralPath $readmePath -Raw
        if ($readme -notmatch [regex]::Escape($Product) -or $readme -notmatch 'RU' -or $readme -notmatch 'EN' -or $readme -notmatch 'adb' -or $readme -notmatch 'scrcpy') {
            Add-Fail "README.txt is missing $Product / RU / EN / dependency notes"
        } else { Add-Report "[verify] README.txt contains $Product, RU/EN instructions and external adb/scrcpy dependency notes" }
    }
    $dataDir = Join-Path $payloadDir 'data'
    if (Test-Path -LiteralPath $dataDir) { Add-Fail "Archive already contains a data\ directory (settings must not be shipped)" }

    # 2. Unpacked release\ folder completeness --------------------------------
    Add-Report "[verify] Release folder: $ReleaseDir"
    if (-not (Test-Path -LiteralPath $ReleaseDir -PathType Container)) {
        Add-Fail "Release folder not found: $ReleaseDir"
    } else {
        foreach ($req in $requiredArchiveFiles) {
            $rp = Join-Path $ReleaseDir $req
            $zp = Join-Path $payloadDir $req
            if (-not (Test-Path -LiteralPath $rp -PathType Leaf)) {
                Add-Fail "release\ is missing $req (expected directly in $ReleaseDir)"
                continue
            }
            if ((Test-Path -LiteralPath $zp -PathType Leaf) -and ((Get-Sha256 $rp) -ne (Get-Sha256 $zp))) {
                Add-Fail "release\$req differs from the ZIP payload copy"
            } else {
                Add-Report ("[verify] release\{0}: {1:N0} bytes, SHA256 {2}" -f $req, (Get-Item -LiteralPath $rp).Length, (Get-Sha256 $rp))
            }
        }
        $releaseExe = Join-Path $ReleaseDir $ExeName
        if (Test-Path -LiteralPath $releaseExe -PathType Leaf) {
            if ((Get-Sha256 $releaseExe) -eq (Get-Sha256 $exe.FullName)) {
                Add-Report "[verify] release\$ExeName is byte-identical to the ZIP payload exe"
            }
        }
        $releaseRequiredTop = $requiredArchiveFiles
        $extra = @(Get-ChildItem -LiteralPath $ReleaseDir -Force | Where-Object { $releaseRequiredTop -notcontains $_.Name } | ForEach-Object { if ($_.PSIsContainer) { $_.Name + '\' } else { $_.Name } } | Sort-Object)
        if ($extra.Count -gt 0) {
            Add-Report ("[verify] release\ extra entries (user files/tools, preserved and not checked): " + ($extra -join ', '))
        } else {
            Add-Report "[verify] release\ contains only the managed program files"
        }
    }

    # 3. Isolated launches ----------------------------------------------------
    if ($failures.Count -gt 0) {
        Add-Report "[verify] Launch checks skipped because artifact checks failed."
    } else {
        Invoke-IsolatedLaunch -Label 'zip' -ExePath $exe.FullName -WorkingDir $payloadDir -PortableSettingsPath (Join-Path $payloadDir 'data\settings.json')
        Invoke-IsolatedLaunch -Label 'release' -ExePath (Join-Path $ReleaseDir $ExeName) -WorkingDir $ReleaseDir -PortableSettingsPath (Join-Path $ReleaseDir 'data\settings.json')
    }

    # 4. Real settings untouched ---------------------------------------------
    $afterPortable = Get-FileState $realPortable
    $afterFallback = Get-FileState $realFallback
    $afterDirExists = Test-Path -LiteralPath $realPortableDir
    if ((Test-SameState $beforePortable $afterPortable) -and (Test-SameState $beforeFallback $afterFallback) -and ($beforeDirExists -eq $afterDirExists)) {
        Add-Report ("[verify] Real settings untouched: {0} -> {1}; {2} -> {3}" -f $realPortable, (Get-StateText $afterPortable), $realFallback, (Get-StateText $afterFallback))
    } else {
        Add-Fail ("Real settings state changed! portable: {0} -> {1}; fallback: {2} -> {3}; data dir existed: {4} -> {5}" -f (Get-StateText $beforePortable), (Get-StateText $afterPortable), (Get-StateText $beforeFallback), (Get-StateText $afterFallback), $beforeDirExists, $afterDirExists)
    }

    # 5. Autostart registry value untouched ----------------------------------
    $autostartAfter = Get-AutostartValue
    $sameAutostart = (($null -eq $script:autostartBefore) -and ($null -eq $autostartAfter)) -or
                     (($null -ne $script:autostartBefore) -and ($null -ne $autostartAfter) -and ($script:autostartBefore -eq $autostartAfter))
    if ($sameAutostart) {
        Add-Report ("[verify] Autostart registry value untouched: " + $(if ($null -eq $autostartAfter) { 'absent' } else { $autostartAfter }))
    } else {
        Add-Fail ("Autostart registry value changed! '{0}' -> '{1}'" -f $script:autostartBefore, $autostartAfter)
    }

    $stray = @(Get-Process -Name $Product -ErrorAction SilentlyContinue)
    if ($stray.Count -gt 0) {
        $notes.Add("Another $Product instance is running after verification (not touched by this script): PID " + (($stray | ForEach-Object Id) -join ', '))
    }
} catch {
    Add-Fail $_.Exception.Message
} finally {
    foreach ($n in $notes) { Add-Report "[verify] NOTE: $n" }
    $summary = if ($failures.Count -eq 0) { "PASS" } else { "FAIL ($($failures.Count) problem(s))" }
    Add-Report ""
    Add-Report "[verify] RESULT: $summary"
    try { [IO.File]::WriteAllLines($LogPath, $report, [System.Text.UTF8Encoding]::new($false)) } catch { }
    if ($failures.Count -eq 0) { $script:exitCode = 0 } else { $script:exitCode = 1 }
}
exit $script:exitCode
