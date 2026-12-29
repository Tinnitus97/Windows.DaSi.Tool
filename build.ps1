#Requires -Version 5.1
<#
======================================================================
 Build script for Windows DaSi Tool (Avalonia / .NET 10)
----------------------------------------------------------------------
 Creates a native Windows EXE from the C#/Avalonia project.

 USAGE (normal PowerShell, NO admin rights needed):

   .\build.ps1                          # default: Native AOT, otherwise fallback
   .\build.ps1 -Mode aot                # Native AOT or a failed build, no fallback
   .\build.ps1 -Mode selfcontained      # without C++ tools: EXE with .NET inside
   .\build.ps1 -Mode framework          # small EXE, needs the .NET 10 runtime
   .\build.ps1 -Clean                   # delete bin/ and obj/ first
   .\build.ps1 -Sign -PfxPath cert.pfx  # sign after the build (PFX)
   .\build.ps1 -Sign                    # sign with a certificate from the store

 The result is placed at:  .\publish\WindowsDaSiTool.exe
======================================================================
#>
[CmdletBinding()]
param(
    # Publish variant (what exactly it means is in Bauart.targets):
    #   auto          = aot if the C++ tools of Visual Studio are there,
    #                   otherwise selfcontained
    #   aot           = Native AOT: smallest, fastest to start. Needs
    #                   "Desktop development with C++" to build.
    #   selfcontained = standalone EXE including .NET, trimmed and precompiled
    #   framework     = small EXE, needs the .NET 10 Desktop Runtime installed
    # All but framework run on every target computer without installing anything.
    [ValidateSet('auto', 'aot', 'selfcontained', 'framework')]
    [string]$Mode = 'auto',

    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [string]$OutputDir = (Join-Path $PSScriptRoot 'publish'),

    [switch]$Clean,

    # Signing (optional)
    [switch]$Sign,
    [string]$PfxPath,
    [string]$PfxPassword,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

function Write-Step($msg) { Write-Host "==> $msg" -ForegroundColor Cyan }
function Write-Ok($msg)   { Write-Host "[OK] $msg"  -ForegroundColor Green }
function Write-Warn($msg) { Write-Host "[!] $msg"   -ForegroundColor Yellow }
function Fail($msg)       { Write-Host "[ERROR] $msg" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------------
# 1. Find the project file
# ---------------------------------------------------------------------
$projectFile = Get-ChildItem -Path $PSScriptRoot -Filter '*.csproj' -File | Select-Object -First 1
if (-not $projectFile) {
    Fail "No .csproj file found next to build.ps1. Please put the script into the project folder."
}
Write-Step "Project: $($projectFile.Name)"

# ---------------------------------------------------------------------
# 2. Check the .NET SDK (10.0)
#    The project is pinned to .NET 10 through global.json: built with
#    .NET 11, the EXE did not start on Windows 10 computers. A .NET 11 SDK
#    installed alongside does no harm - dotnet still picks 10 here.
# ---------------------------------------------------------------------
Write-Step "Checking the .NET SDK..."
$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    Fail @"
The .NET SDK was not found.
Please install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0
(Open a new PowerShell after installing, so that 'dotnet' is on the PATH.)
"@
}

$sdks = (& dotnet --list-sdks) 2>$null
$hasSdk = $sdks | Where-Object { $_ -match '^\s*10\.' }
if (-not $hasSdk) {
    Write-Warn "Installed SDKs:"
    $sdks | ForEach-Object { Write-Host "    $_" }
    Write-Warn "global.json pins the project to .NET 10 - a newer SDK (e.g. .NET 11) is not used for it."
    Fail ".NET 10 SDK not found. Please install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
}
Write-Ok "SDK found: $(($hasSdk | Select-Object -First 1).Trim())"

# ---------------------------------------------------------------------
# 3b. Check the package sources (cause of NU1100 = no nuget.org source)
# ---------------------------------------------------------------------
Write-Step "Checking the NuGet package sources..."
$localConfig = Join-Path $PSScriptRoot 'NuGet.config'
if (Test-Path $localConfig) {
    Write-Ok "Local NuGet.config found - nuget.org is enforced."
} else {
    $sources = (& dotnet nuget list source) 2>$null
    $hasNuget = $sources | Where-Object { $_ -match 'nuget\.org' -and $_ -notmatch '\[Disabled\]|\[Deaktiviert\]' }
    if (-not $hasNuget) {
        Write-Warn "No active nuget.org source is configured."
        Write-Warn "Add it once with:"
        Write-Host  "    dotnet nuget add source https://api.nuget.org/v3/index.json -n nuget.org" -ForegroundColor Yellow
        Write-Warn "Or put the supplied NuGet.config next to the .csproj (recommended)."
    } else {
        Write-Ok "nuget.org is configured as a source."
    }
}

# ---------------------------------------------------------------------
# 3. Optional clean-up
# ---------------------------------------------------------------------
if ($Clean) {
    Write-Step "Cleaning bin/ and obj/..."
    Get-ChildItem -Path $PSScriptRoot -Include 'bin', 'obj' -Directory -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }
    if (Test-Path $OutputDir) { Remove-Item $OutputDir -Recurse -Force -ErrorAction SilentlyContinue }
    Write-Ok "Cleaned."
}

# ---------------------------------------------------------------------
# 3c. Native AOT: are the C++ tools there?
#     Native AOT links with the linker of Visual Studio. It is looked for
#     the same way the AOT compiler does it (findvcvarsall.bat): via vswhere.
#     From here on $Mode is aot, selfcontained or framework.
# ---------------------------------------------------------------------
function Find-CppTools {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path $vswhere)) { return $null }
    & $vswhere -latest -prerelease -products * `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
        -property installationPath | Select-Object -First 1
}

function Show-CppHint {
    Write-Host '    How to get them (once, several GB):' -ForegroundColor Yellow
    Write-Host '      Visual Studio Installer -> Modify -> "Desktop development with C++"' -ForegroundColor Yellow
    Write-Host '    or without Visual Studio:' -ForegroundColor Yellow
    Write-Host '      winget install Microsoft.VisualStudio.2022.BuildTools --override "--wait --passive --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"' -ForegroundColor Yellow
}

if ($Mode -eq 'auto' -or $Mode -eq 'aot') {
    $cpp = Find-CppTools
    if ($cpp) {
        Write-Ok "C++ tools found: $cpp"
        $Mode = 'aot'
    } elseif ($Mode -eq 'aot') {
        Write-Warn 'Native AOT needs the C++ tools of Visual Studio - they were not found.'
        Show-CppHint
        Fail 'No Native AOT without C++ tools. Without installing anything: .\build.ps1 -Mode selfcontained'
    } else {
        Write-Warn 'C++ tools of Visual Studio not found - building without Native AOT.'
        Write-Warn 'The EXE works the same, but is larger and starts more slowly.'
        Show-CppHint
        $Mode = 'selfcontained'
    }
}

# ---------------------------------------------------------------------
# 4. Restore
#    Some .NET installations cannot resolve their workloads and fail right
#    here:
#      MSB4236: The SDK
#      "Microsoft.NET.SDK.WorkloadAutoImportPropsLocator" specified could not be found.
#    This project needs no workloads; without workload resolution the EXE
#    is byte-for-byte the same. So if exactly this error occurs, it is
#    switched off for restore and publish - only for this run; the
#    variable is reset afterwards in any case (even on abort).
# ---------------------------------------------------------------------
$workloadResolverBefore = $env:MSBuildEnableWorkloadResolver
try {
    Write-Step "Restoring NuGet packages..."
    & dotnet restore $projectFile.FullName | Tee-Object -Variable restoreOutput
    if ($LASTEXITCODE -ne 0 -and ($restoreOutput -match 'WorkloadAutoImportPropsLocator')) {
        Write-Warn "The .NET installation cannot resolve its workloads (MSB4236)."
        Write-Warn "This project needs none - second attempt without workload resolution..."
        $env:MSBuildEnableWorkloadResolver = 'false'
        & dotnet restore $projectFile.FullName
        if ($LASTEXITCODE -eq 0) {
            Write-Warn "Worked without workload resolution; the EXE is the same. Permanent fix: see README, section 'Selbst bauen'."
        }
    }
    if ($LASTEXITCODE -ne 0) { Fail "dotnet restore failed." }
    Write-Ok "Restore finished."

    # -----------------------------------------------------------------
    # 5. Publish
    # -----------------------------------------------------------------
    $publishArgs = @(
        'publish', $projectFile.FullName,
        '-c', $Configuration,
        '-r', $Runtime,
        '-o', $OutputDir,
        "-p:DebugType=none",
        "-p:DebugSymbols=false"
    )
    if ($Mode -ne 'framework') {
        # Everything else is in Bauart.targets - in ONE place for this script
        # and the workflows.
        $publishArgs += "-p:Bauart=$Mode"
    } else {
        $publishArgs += @(
            "--self-contained", "false",
            "-p:PublishSingleFile=true",
            "-p:IncludeNativeLibrariesForSelfExtract=true"
        )
    }

    Write-Step "Compiling ($Mode, $Runtime, $Configuration)..."
    Write-Host "    dotnet $($publishArgs -join ' ')" -ForegroundColor DarkGray
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { Fail "dotnet publish failed." }
} finally {
    # Assigning $null removes the variable completely again.
    $env:MSBuildEnableWorkloadResolver = $workloadResolverBefore
}

# ---------------------------------------------------------------------
# 5b. Clean-up: remove native debug symbols (.pdb)
#     SkiaSharp/HarfBuzzSharp ship libSkiaSharp.pdb and
#     libHarfBuzzSharp.pdb. They are not needed at runtime and cannot be
#     suppressed reliably through the .csproj, so they are deleted here
#     after publishing.
# ---------------------------------------------------------------------
$pdbFiles = Get-ChildItem -Path $OutputDir -Filter '*.pdb' -File -ErrorAction SilentlyContinue
if ($pdbFiles) {
    foreach ($pdb in $pdbFiles) {
        try { Remove-Item $pdb.FullName -Force -ErrorAction Stop }
        catch { Write-Warn "Could not delete $($pdb.Name): $($_.Exception.Message)" }
    }
    Write-Ok "Debug symbols removed: $($pdbFiles.Count) .pdb file(s)."
}

# ---------------------------------------------------------------------
# 6. Check the result
# ---------------------------------------------------------------------
$exePath = Join-Path $OutputDir 'WindowsDaSiTool.exe'
if (-not (Test-Path $exePath)) {
    Fail "The build reported success, but $exePath was not found."
}
$sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 1)
Write-Ok "EXE created: $exePath ($sizeMb MB)"

# ---------------------------------------------------------------------
# 7. Optional signing
# ---------------------------------------------------------------------
if ($Sign) {
    Write-Step "Signing the EXE..."

    # Find signtool (Windows SDK)
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if (-not $signtool) {
        $candidates = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match 'x64' } | Sort-Object FullName -Descending
        if ($candidates) { $signtool = $candidates[0] }
    }
    if (-not $signtool) {
        Write-Warn "signtool.exe not found (part of the Windows 10/11 SDK). Signing skipped."
    } else {
        $stArgs = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256')
        if ($PfxPath) {
            if (-not (Test-Path $PfxPath)) { Fail "PFX file not found: $PfxPath" }
            $stArgs += @('/f', $PfxPath)
            if ($PfxPassword) { $stArgs += @('/p', $PfxPassword) }
        } else {
            # Pick the certificate automatically from the personal certificate store
            $stArgs += '/a'
        }
        $stArgs += $exePath

        & $signtool.Source @stArgs
        if ($LASTEXITCODE -ne 0) { Fail "Signing failed." }
        Write-Ok "EXE signed and timestamped."
    }
}

# ---------------------------------------------------------------------
# 8. Done
# ---------------------------------------------------------------------
Write-Host ""
Write-Ok "Done."
Write-Host "Output: $exePath" -ForegroundColor Green
switch ($Mode) {
    'framework'     { Write-Warn "Framework-dependent: the target computer needs the .NET 10 Desktop Runtime." }
    'aot'           { Write-Host "Native AOT: runs without an installed .NET and starts fastest." -ForegroundColor DarkGray }
    default         { Write-Host "Self-contained: runs without an installed .NET as well." -ForegroundColor DarkGray }
}
if (-not $Sign) {
    Write-Host "Tip: sign with -Sign (and -PfxPath if needed) to reduce SmartScreen/scanner warnings." -ForegroundColor DarkGray
}
