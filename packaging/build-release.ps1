<#
.SYNOPSIS
    Reproducible portable release build of FancyADBMirror for Windows x64.

.DESCRIPTION
    1. Bootstraps the pinned .NET 10 SDK into packaging\.tools\dotnet (no system-wide install).
    2. Copies src\ and tests\ into packaging\.work\stage, excluding bin\obj\data,
       so the developer's source tree is never written to.
    3. Runs the Core test suite (tests\FancyADBMirror.Core.Tests) from the isolated copy
       (skippable with -SkipCoreTests).
    4. Publishes src\FancyADBMirror.App\FancyADBMirror.App.csproj as a self-contained
       single-file win-x64 Release build using ONLY the pinned SDK, an isolated NuGet
       package cache and isolated CLI home.
    5. Stamps BUILD-INFO.txt, creates a deterministic ZIP in packaging\dist with fixed
       entry timestamps and ordering, and writes a .sha256 sidecar.
    6. Copies the managed payload files into <repo>\release\ so the unpacked app is
       ready at release\FancyADBMirror.exe. Only the managed payload files are
       overwritten; any other files/folders in release\ (data\, tools\, adb.exe,
       scrcpy.exe, user files) are preserved untouched.

    The resulting ZIP contains FancyADBMirror.exe + README.txt + BUILD-INFO.txt +
    THIRD-PARTY-NOTICES.txt under a single "FancyADBMirror\" folder. No settings, no
    personal paths, no adb/scrcpy or other third-party binaries are included.

.NOTES
    Run from anywhere:  pwsh -NoProfile -File packaging\build-release.ps1
    Requires: Windows x64, PowerShell 5.1+ or PowerShell 7+, network on first run
    (SDK + .NET runtime packs download); later runs reuse packaging\.tools and
    packaging\.cache.
#>
[CmdletBinding()]
param(
    [string]$SdkVersion = '10.0.405',
    [string]$SourceRoot = '',
    [string]$ReleaseDir = '',
    [switch]$SkipCoreTests
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$PackagingDir = $PSScriptRoot
$RepoRoot = Split-Path -Parent $PackagingDir
if ([string]::IsNullOrWhiteSpace($SourceRoot)) { $SourceRoot = $RepoRoot }
$SourceRoot = [IO.Path]::GetFullPath($SourceRoot)
if ([string]::IsNullOrWhiteSpace($ReleaseDir)) { $ReleaseDir = Join-Path $RepoRoot 'release' }
$ReleaseDir = [IO.Path]::GetFullPath($ReleaseDir)

$Product    = 'FancyADBMirror'
$ExeName    = 'FancyADBMirror.exe'
$AppProjRel = 'src\' + $Product + '.App\' + $Product + '.App.csproj'
$TestsRel   = 'tests\' + $Product + '.Core.Tests\' + $Product + '.Core.Tests.csproj'

$ToolsDir   = Join-Path $PackagingDir '.tools\dotnet'
$Dotnet     = Join-Path $ToolsDir 'dotnet.exe'
$CacheDir   = Join-Path $PackagingDir '.cache'
$WorkDir    = Join-Path $PackagingDir '.work'
$StageDir   = Join-Path $WorkDir 'stage'
$PublishDir = Join-Path $WorkDir 'publish'
$LogDir     = Join-Path $WorkDir 'logs'
$ArchiveDir = Join-Path $WorkDir 'archive'
$DistDir    = Join-Path $PackagingDir 'dist'
$AssetsDir  = Join-Path $PackagingDir 'assets'
$Bootstrap  = Join-Path $PackagingDir 'bootstrap\dotnet-install.ps1'

function Write-Step([string]$Text) { Write-Host "[build] $Text" }

function Get-Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Copy-CleanTree([string]$From, [string]$To) {
    if (-not (Test-Path -LiteralPath $From -PathType Container)) { throw "Source directory not found: $From" }
    New-Item -ItemType Directory -Force -Path $To | Out-Null
    $rcArgs = @($From, $To, '/E', '/XD', 'bin', 'obj', '.vs', 'data', 'node_modules',
                '/XF', '*.user', '*.suo', '/R:1', '/W:1', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    & robocopy @rcArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE) copying $From" }
    $global:LASTEXITCODE = 0
}

function Set-IsolatedDotnetEnv {
    $env:DOTNET_ROOT = $ToolsDir
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_HOME = Join-Path $CacheDir 'dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $CacheDir 'nuget\packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $CacheDir 'nuget\http'
    $env:NUGET_PLUGINS_CACHE_PATH = Join-Path $CacheDir 'nuget\plugins'
    $env:NUGET_SCRATCH = Join-Path $CacheDir 'nuget\scratch'
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
    foreach ($d in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:NUGET_HTTP_CACHE_PATH,
                     $env:NUGET_PLUGINS_CACHE_PATH, $env:NUGET_SCRATCH, $LogDir, $DistDir)) {
        New-Item -ItemType Directory -Force -Path $d | Out-Null
    }
}

function Ensure-Sdk {
    $needInstall = $true
    if (Test-Path -LiteralPath $Dotnet -PathType Leaf) {
        try {
            $installed = @(& $Dotnet --version 2>$null)
            $code = $LASTEXITCODE
            if ($code -eq 0 -and $installed.Count -gt 0 -and "$($installed[0])".Trim() -eq $SdkVersion) { $needInstall = $false }
        } catch { $needInstall = $true }
    }
    if ($needInstall) {
        if (-not (Test-Path -LiteralPath $Bootstrap -PathType Leaf)) {
            throw "Bootstrap script missing: $Bootstrap"
        }
        Write-Step "Installing pinned .NET SDK $SdkVersion into packaging\.tools\dotnet ..."
        New-Item -ItemType Directory -Force -Path $ToolsDir | Out-Null
        & $Bootstrap -Version $SdkVersion -InstallDir $ToolsDir -NoPath | Out-Null
    }
    if (-not (Test-Path -LiteralPath $Dotnet -PathType Leaf)) {
        throw "dotnet-install.ps1 did not produce $Dotnet"
    }
    $verOut = @(& $Dotnet --version)
    $verCode = $LASTEXITCODE
    $ver = if ($verOut.Count -gt 0) { "$($verOut[0])".Trim() } else { '' }
    if ($verCode -ne 0 -or $ver -ne $SdkVersion) {
        throw "Isolated SDK mismatch: expected $SdkVersion, got '$ver' (exit $verCode)"
    }
    return $ver
}

function Show-BuildFailure([string]$LogPath, [string]$What) {
    $lines = @()
    if (Test-Path -LiteralPath $LogPath) {
        $lines = @(Get-Content -LiteralPath $LogPath | Where-Object { $_ -match ': error [A-Za-z]+\d+|error [A-Z]{2,}\d+|error MC\d+' } | Select-Object -Unique)
    }
    if ($lines.Count -eq 0 -and (Test-Path -LiteralPath $LogPath)) {
        $lines = @(Get-Content -LiteralPath $LogPath | Select-Object -Last 8)
    }
    Write-Host "[FAIL] $What" -ForegroundColor Red
    foreach ($l in $lines) { Write-Host "       $($l.Trim())" -ForegroundColor Red }
    if (Test-Path -LiteralPath $LogPath) { Write-Host "       Full log: $LogPath" }
}

function Write-TextFile([string]$Path, [string]$Text, [switch]$Bom) {
    $normalized = ($Text -replace "`r`n", "`n" -replace "`r", "`n") -replace "`n", "`r`n"
    [IO.File]::WriteAllText($Path, $normalized, [System.Text.UTF8Encoding]::new($Bom.IsPresent))
}

function Test-BytesContain([byte[]]$Haystack, [string]$Needle) {
    if ([string]::IsNullOrEmpty($Needle)) { return $false }
    foreach ($enc in @([Text.Encoding]::UTF8, [Text.Encoding]::Unicode)) {
        $n = $enc.GetBytes($Needle)
        if ($n.Length -eq 0 -or $n.Length -gt $Haystack.Length) { continue }
        $limit = $Haystack.Length - $n.Length
        $first = $n[0]
        for ($i = 0; $i -le $limit; $i++) {
            if ($Haystack[$i] -ne $first) { continue }
            $ok = $true
            for ($j = 1; $j -lt $n.Length; $j++) {
                if ($Haystack[$i + $j] -ne $n[$j]) { $ok = $false; break }
            }
            if ($ok) { return $true }
        }
    }
    return $false
}

try {
    $appProj = Join-Path $SourceRoot $AppProjRel
    if (-not (Test-Path -LiteralPath $appProj -PathType Leaf)) { throw "Project not found: $appProj" }

    [xml]$projXml = Get-Content -LiteralPath $appProj -Raw
    $version = @($projXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
    if (-not $version) { $version = '0.0.0' }
    $version = "$version".Trim()
    $archiveName = "$Product-$version-win-x64-portable.zip"
    $zipPath = Join-Path $DistDir $archiveName

    Write-Step "Source root: $SourceRoot"
    Write-Step "Product: $Product $version"

    $sdk = Ensure-Sdk
    Set-IsolatedDotnetEnv
    Write-Step "Using isolated .NET SDK $sdk ($Dotnet)"

    # Never leave an old archive around if this build fails.
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    $shaPath = "$zipPath.sha256"
    if (Test-Path -LiteralPath $shaPath) { Remove-Item -LiteralPath $shaPath -Force }

    # 1. Clean source copy ---------------------------------------------------
    Write-Step "Copying clean sources to packaging\.work\stage ..."
    if (Test-Path -LiteralPath $StageDir) { Remove-Item -LiteralPath $StageDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $StageDir | Out-Null
    Copy-CleanTree (Join-Path $SourceRoot 'src') (Join-Path $StageDir 'src')
    if (-not $SkipCoreTests) {
        if (Test-Path -LiteralPath (Join-Path $SourceRoot 'tests')) {
            Copy-CleanTree (Join-Path $SourceRoot 'tests') (Join-Path $StageDir 'tests')
        }
    }
    $stageAppProj = Join-Path $StageDir $AppProjRel
    $stageTestsProj = Join-Path $StageDir $TestsRel

    # 2. Core tests (from isolated copy) ------------------------------------
    if (-not $SkipCoreTests) {
        if (Test-Path -LiteralPath $stageTestsProj -PathType Leaf) {
            Write-Step "Running $Product.Core.Tests from isolated copy ..."
            $testsLog = Join-Path $LogDir 'core-tests.log'
            $testArgs = @('run', '--project', $stageTestsProj, '-c', 'Release',
                          '-p:UseSharedCompilation=false', '-p:NuGetAudit=false', '-nodeReuse:false')
            # The test runner emits UTF-8; make PowerShell decode it as UTF-8 for the log.
            $prevEnc = [Console]::OutputEncoding
            try {
                [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                & $Dotnet @testArgs *> $testsLog
                $testCode = $LASTEXITCODE
            } finally {
                [Console]::OutputEncoding = $prevEnc
            }
            if ($testCode -ne 0) {
                Show-BuildFailure $testsLog 'Core tests failed; release build aborted.'
                exit 1
            }
            $summary = ''
            try {
                $testText = [IO.File]::ReadAllText($testsLog, [Text.Encoding]::UTF8)
                $m = [regex]::Match($testText, '(?m)^\s*(Проверок|Checks):.*$')
                if ($m.Success) { $summary = ' (' + $m.Value.Trim() + ')' }
            } catch { }
            Write-Step "Core tests OK$summary"
        } else {
            Write-Step "Core test project not found; skipping tests."
        }
    } else {
        Write-Step "Core tests skipped (-SkipCoreTests)."
    }

    # 3. Publish ------------------------------------------------------------
    Write-Step "Publishing self-contained single-file win-x64 Release ..."
    if (Test-Path -LiteralPath $PublishDir) { Remove-Item -LiteralPath $PublishDir -Recurse -Force }
    $publishLog = Join-Path $LogDir 'publish.log'
    $pathMap = "$StageDir=/_/src"
    $pubArgs = @(
        'publish', $stageAppProj,
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '--disable-build-servers',
        '-o', $PublishDir,
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        '-p:Deterministic=true',
        '-p:ContinuousIntegrationBuild=true',
        "-p:PathMap=$pathMap",
        '-p:NuGetAudit=false',
        '-p:UseSharedCompilation=false',
        '-nodeReuse:false',
        '-v:minimal'
    )
    & $Dotnet @pubArgs *> $publishLog
    if ($LASTEXITCODE -ne 0) {
        Show-BuildFailure $publishLog 'dotnet publish failed.'
        exit 1
    }
    $exePath = Join-Path $PublishDir $ExeName
    if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
        Show-BuildFailure $publishLog "Publish succeeded but $ExeName was not produced."
        exit 1
    }
    $published = @(Get-ChildItem -LiteralPath $PublishDir -Recurse -File | Sort-Object FullName)
    Write-Step ("Published files: " + (($published | ForEach-Object { "{0} ({1:N0} bytes)" -f $_.Name, $_.Length }) -join ', '))

    # 4. Archive staging ----------------------------------------------------
    Write-Step "Preparing archive payload ..."
    if (Test-Path -LiteralPath $ArchiveDir) { Remove-Item -LiteralPath $ArchiveDir -Recurse -Force }
    $payloadDir = Join-Path $ArchiveDir $Product
    New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null
    foreach ($f in $published) {
        $rel = $f.FullName.Substring($PublishDir.Length + 1)
        $dst = Join-Path $payloadDir $rel
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath $f.FullName -Destination $dst -Force
    }

    $forbidden = @('adb.exe', 'scrcpy.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'settings.json')
    $payloadFiles = @(Get-ChildItem -LiteralPath $payloadDir -Recurse -File)
    foreach ($f in $payloadFiles) {
        if ($forbidden -contains $f.Name.ToLowerInvariant()) { throw "Forbidden file in payload: $($f.Name)" }
        if ($f.Extension -in @('.pdb', '.log', '.user')) { throw "Debug/log artifact in payload: $($f.Name)" }
    }

    $exeSha = Get-Sha256 (Join-Path $payloadDir $ExeName)

    # Leak check: no local repository / user profile path inside the payload.
    $needles = @($RepoRoot, $SourceRoot, $StageDir)
    if ($env:USERPROFILE) { $needles += $env:USERPROFILE }
    $needles = @($needles | Where-Object { $_ -and $_.Length -gt 3 } | Select-Object -Unique)
    foreach ($f in $payloadFiles) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        foreach ($n in $needles) {
            if (Test-BytesContain $bytes $n) { throw "Local path leak in $($f.Name): contains '$n'" }
        }
    }

    $readmeSrc = Join-Path $AssetsDir 'README.txt'
    $noticesSrc = Join-Path $AssetsDir 'THIRD-PARTY-NOTICES.txt'
    if (-not (Test-Path -LiteralPath $readmeSrc)) { throw "Missing asset: $readmeSrc" }
    if (-not (Test-Path -LiteralPath $noticesSrc)) { throw "Missing asset: $noticesSrc" }
    Write-TextFile (Join-Path $payloadDir 'README.txt') ([IO.File]::ReadAllText($readmeSrc)) -Bom
    Write-TextFile (Join-Path $payloadDir 'THIRD-PARTY-NOTICES.txt') ([IO.File]::ReadAllText($noticesSrc)) -Bom

    $buildInfo = @(
        "$Product $version - portable build for Windows x64",
        "RuntimeIdentifier: win-x64",
        "SelfContained: true (bundled .NET 10 runtime, no installation required)",
        "PublishSingleFile: true (IncludeNativeLibrariesForSelfExtract=true, EnableCompressionInSingleFile=false)",
        "Configuration: Release",
        "DotNetSdk: $SdkVersion",
        "$ExeName SHA256: $exeSha"
    ) -join "`n"
    Write-TextFile (Join-Path $payloadDir 'BUILD-INFO.txt') $buildInfo

    # 5. Deterministic ZIP --------------------------------------------------
    Write-Step "Creating $archiveName ..."
    $tmpZip = "$zipPath.tmp"
    if (Test-Path -LiteralPath $tmpZip) { Remove-Item -LiteralPath $tmpZip -Force }
    $fixedTime = [DateTimeOffset]::new(2026, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $files = @(Get-ChildItem -LiteralPath $payloadDir -Recurse -File |
        ForEach-Object { [pscustomobject]@{ Full = $_.FullName; Rel = ($_.FullName.Substring($payloadDir.Length + 1)).Replace('\', '/') } } |
        Sort-Object Rel -CaseSensitive)
    $zip = [IO.Compression.ZipFile]::Open($tmpZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($f in $files) {
            $entry = $zip.CreateEntry("$Product/$($f.Rel)", [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $fixedTime
            $out = $entry.Open()
            try {
                $in = [IO.File]::OpenRead($f.Full)
                try { $in.CopyTo($out, 81920) } finally { $in.Dispose() }
            } finally { $out.Dispose() }
        }
    } finally { $zip.Dispose() }
    Move-Item -LiteralPath $tmpZip -Destination $zipPath -Force

    $zipSha = Get-Sha256 $zipPath
    [IO.File]::WriteAllText($shaPath, "$zipSha  $archiveName`r`n", [System.Text.UTF8Encoding]::new($false))

    # 6. Unpacked release folder (managed files only; user files preserved) --
    Write-Step "Updating unpacked release in $ReleaseDir (managed files only; user files preserved) ..."
    New-Item -ItemType Directory -Force -Path $ReleaseDir | Out-Null
    $managedRel = @($files | ForEach-Object { $_.Rel })
    foreach ($rel in $managedRel) {
        $src = Join-Path $payloadDir ($rel.Replace('/', '\'))
        $dst = Join-Path $ReleaseDir ($rel.Replace('/', '\'))
        $dstParent = Split-Path -Parent $dst
        if ($dstParent) { New-Item -ItemType Directory -Force -Path $dstParent | Out-Null }
        Copy-Item -LiteralPath $src -Destination $dst -Force
    }
    foreach ($rel in $managedRel) {
        $dst = Join-Path $ReleaseDir ($rel.Replace('/', '\'))
        if ((Get-Sha256 $dst) -ne (Get-Sha256 (Join-Path $payloadDir ($rel.Replace('/', '\'))))) {
            throw "Release folder verification failed for $dst"
        }
    }
    $managedTop = @($managedRel | ForEach-Object { ($_ -split '/')[0] } | Select-Object -Unique)
    $preserved = @(Get-ChildItem -LiteralPath $ReleaseDir -Force | Where-Object { $managedTop -notcontains $_.Name } | ForEach-Object Name | Sort-Object)
    if ($preserved.Count -gt 0) {
        Write-Step ("Preserved non-package entries in release\: " + ($preserved -join ', '))
    } else {
        Write-Step "No extra entries in release\ yet."
    }

    $zipSize = (Get-Item -LiteralPath $zipPath).Length
    $exeSize = (Get-Item -LiteralPath (Join-Path $payloadDir $ExeName)).Length
    Write-Host ""
    Write-Host "[OK] Release archive built." -ForegroundColor Green
    Write-Host ("     ZIP : {0}" -f $zipPath)
    Write-Host ("     Size: {0:N0} bytes ({1:N1} MB)" -f $zipSize, ($zipSize / 1MB))
    Write-Host ("     SHA : {0}" -f $zipSha)
    Write-Host ("     EXE : {0} {1:N0} bytes, SHA256 {2}" -f $ExeName, $exeSize, $exeSha)
    Write-Host ("     SDK : .NET {0} (isolated: packaging\.tools\dotnet)" -f $SdkVersion)
    Write-Host ("     Entries: {0}" -f (($files | ForEach-Object { "$Product/$($_.Rel)" }) -join ', '))
    Write-Host ("     Release folder (updated managed files only): {0}" -f $ReleaseDir)
    Write-Host ("       {0}" -f ($managedRel -join ', '))
    Write-Host ("       User entries preserved: {0}" -f $(if ($preserved.Count -gt 0) { $preserved -join ', ' } else { '(none)' }))
    exit 0
} catch {
    Write-Host "[FAIL] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
