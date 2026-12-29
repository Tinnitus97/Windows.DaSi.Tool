<#
 Starts the finished EXE and checks what only shows on the EXE itself.

 WHY: the published EXE is built with Native AOT (Bauart.targets) - unused
 code is left out, and the graphics DLLs come out of the EXE. If something
 needed is missing, everything compiles without error - and only at the start
 the window stays away. Nobody would notice until the EXE is
 handed out.

 Runs under Windows PowerShell 5.1 and PowerShell 7. The program is ended
 afterwards. Taken over from the COMPULAN Skript-Launcher.
#>
param(
    [string]$Exe = (Join-Path (Get-Location) 'publish\WindowsDaSiTool.exe'),
    [ValidateSet('aot', 'selfcontained')]
    [string]$Bauart = 'aot'
)
$ErrorActionPreference = 'Stop'
$script:fehler = 0
function Pruefe($text, $ok, $detail) {
    if ($ok) { Write-Host "  [OK]   $text" }
    else { $script:fehler++; Write-Host "  [FAIL] $text$(if ($detail) { "  -> $detail" })" }
}

$soll = ([xml](Get-Content 'WindowsDaSiTool.csproj')).Project.PropertyGroup.Version | Where-Object { $_ }

function Teste($exe, $titel, $rechte, $absturz, $ordner) {
    Write-Host "== $(Split-Path $exe -Leaf) ($([math]::Round((Get-Item $exe).Length / 1MB, 1)) MB)"
    Pruefe 'no DLL lies next to it' (-not (Get-ChildItem (Split-Path $exe) -Filter *.dll))

    $nummer = (Get-Item $exe).VersionInfo.ProductVersion
    Pruefe "file properties name $soll" ("$nummer".StartsWith($soll)) $nummer
    $text = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($exe))
    Pruefe "manifest requests $rechte" ($text.Contains("requestedExecutionLevel level=`"$rechte`""))

    $absturz | ForEach-Object { Remove-Item $_ -ErrorAction SilentlyContinue }
    $uhr = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process $exe -PassThru
    while ($uhr.Elapsed.TotalSeconds -lt 60 -and -not $p.HasExited) {
        $p.Refresh()
        if ($p.MainWindowHandle -ne 0 -and $p.MainWindowTitle) { break }
        Start-Sleep -Milliseconds 50
    }
    $dauer = $uhr.ElapsedMilliseconds
    Pruefe "window `"$titel...`" appears" ("$($p.MainWindowTitle)".StartsWith($titel)) "$($p.MainWindowTitle)"
    Write-Host "         after $dauer ms"

    if (-not $p.HasExited) {
        Start-Sleep -Seconds 3      # draw, look for the backup, update check
        $p.Refresh()
        Pruefe 'still running after three seconds' (-not $p.HasExited)
        $geladen = @($p.Modules | Where-Object { $_.ModuleName -match '^(libSkiaSharp|libHarfBuzzSharp|av_libglesv2)\.dll$' })
        Pruefe 'graphics DLLs are loaded' ($geladen.Count -eq 3) ($geladen.ModuleName -join ', ')
        if ($Bauart -eq 'aot') {
            $falsch = @($geladen | Where-Object { $_.FileName -notmatch "\\$ordner\\native\\[0-9a-f]{16}\\" })
            Pruefe '... namely the ones from the EXE' ($geladen.Count -and -not $falsch) ($falsch.FileName -join ', ')
        }
        $p | Stop-Process -Force
        $p.WaitForExit()
    }
    $bericht = @($absturz | Where-Object { Test-Path $_ })
    Pruefe 'no crash report' (-not $bericht)
    $bericht | ForEach-Object { Get-Content $_ | Select-Object -First 25 | Out-Host }
}

<#
 A foreign DLL with the name of a graphics DLL next to the EXE - on the stick,
 in the Downloads folder - must never be loaded: its code would run in the
 program, as administrator. The foreign one is a copy of version.dll from
 System32 - loadable, but without Skia. If it is loaded, the first call into
 Skia fails and the window does not appear.
#>
function TesteFremdeDll($exe, $titel, $absturz) {
    Write-Host "== $(Split-Path $exe -Leaf) with a foreign libSkiaSharp.dll next to it"
    $fremd = Join-Path (Split-Path $exe) 'libSkiaSharp.dll'
    Copy-Item (Join-Path $env:SystemRoot 'System32\version.dll') $fremd -Force
    try {
        @($absturz) | Where-Object { $_ } | ForEach-Object { Remove-Item $_ -ErrorAction SilentlyContinue }
        $uhr = [Diagnostics.Stopwatch]::StartNew()
        $p = Start-Process $exe -PassThru
        while ($uhr.Elapsed.TotalSeconds -lt 60 -and -not $p.HasExited) {
            $p.Refresh()
            if ($p.MainWindowHandle -ne 0 -and $p.MainWindowTitle) { break }
            Start-Sleep -Milliseconds 50
        }
        Pruefe "window `"$titel...`" appears all the same" ("$($p.MainWindowTitle)".StartsWith($titel)) "$($p.MainWindowTitle)"
        if (-not $p.HasExited) {
            Start-Sleep -Seconds 2
            $p.Refresh()
            $geladen = @($p.Modules | Where-Object { $_.FileName -ieq $fremd })
            Pruefe '... and the foreign DLL is not loaded' ($geladen.Count -eq 0) ($geladen.FileName -join ', ')
            $p | Stop-Process -Force
            $p.WaitForExit()
        }
        $bericht = @(@($absturz) | Where-Object { $_ -and (Test-Path $_) })
        Pruefe '... no crash report' (-not $bericht)
        $bericht | ForEach-Object { Get-Content $_ | Select-Object -First 25 | Out-Host }
    }
    finally { Remove-Item $fremd -Force -ErrorAction SilentlyContinue }
}

# The crash report lands on the desktop, otherwise in the temp folder.
$berichte = @(
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'WindowsDaSiTool_Absturz.log'),
    (Join-Path ([IO.Path]::GetTempPath()) 'WindowsDaSiTool_Absturz.log')
)
Teste $Exe 'Windows DaSi Tool' 'requireAdministrator' $berichte 'WindowsDaSiTool'
TesteFremdeDll $Exe 'Windows DaSi Tool' $berichte

Write-Host ''
if ($script:fehler) { Write-Host "::error::Start test: $script:fehler failed."; exit 1 }
Write-Host 'Start test passed.'
exit 0
