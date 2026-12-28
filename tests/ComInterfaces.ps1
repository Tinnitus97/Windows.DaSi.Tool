<#
 Are the COM interfaces still complete after trimming?

 COM calls an interface through its table of methods; which method sits in
 which slot follows from their order in .NET. If trimming removes an unused
 method, everything after it moves up, and a call lands in the wrong method
 of Windows - with 0xC0000005 or, worse, silently with a wrong result.
 Neither building nor starting shows any of it.

 Every [ComImport] interface in a trimmed build is compared with the same one
 in an untrimmed build: if it has fewer methods, the check fails. What is
 kept is in TrimRoots.xml and Bauart.targets.

 Needs PowerShell 7 (System.Reflection.Metadata).

 Usage:  ./tests/ComInterfaces.ps1 -Trimmed <folder> -Untrimmed <folder>
         (both published with -p:PublishSingleFile=false)
#>
param(
    [Parameter(Mandatory)][string]$Trimmed,
    [Parameter(Mandatory)][string]$Untrimmed
)
$ErrorActionPreference = 'Stop'

function Interfaces([string]$file) {
    $list = @{}
    $stream = [IO.File]::OpenRead($file)
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        if (-not $pe.HasMetadata) { return $list }
        $md = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        foreach ($h in $md.TypeDefinitions) {
            $t = $md.GetTypeDefinition($h)
            $attr = [int]$t.Attributes
            if (-not ($attr -band [int][Reflection.TypeAttributes]::Interface)) { continue }
            if (-not ($attr -band [int][Reflection.TypeAttributes]::Import)) { continue }
            $name = $md.GetString($t.Namespace) + '.' + $md.GetString($t.Name)
            $outer = $t.GetDeclaringType()
            if (-not $outer.IsNil) { $name = $md.GetString($md.GetTypeDefinition($outer).Name) + '+' + $name }
            $list[$name] = $t.GetMethods().Count
        }
    }
    catch [BadImageFormatException] { }   # a native DLL
    finally { $stream.Dispose() }
    return $list
}

$checked = 0
$failed = 0
foreach ($dll in Get-ChildItem $Trimmed -Filter *.dll -File) {
    $original = Join-Path $Untrimmed $dll.Name
    if (-not (Test-Path $original)) { continue }
    $full = Interfaces $original
    $short = Interfaces $dll.FullName
    foreach ($name in $short.Keys) {
        $checked++
        if ($full.ContainsKey($name) -and $short[$name] -lt $full[$name]) {
            $failed++
            Write-Host "  [FAIL] $($dll.Name): $name has $($short[$name]) of $($full[$name]) methods" -ForegroundColor Red
        }
    }
}

Write-Host "$checked COM interfaces compared."
if ($checked -eq 0) { Write-Host '::error::No COM interface found - this checks nothing.'; exit 1 }
if ($failed -gt 0) { Write-Host "::error::$failed COM interface(s) cut down by trimming - see TrimRoots.xml."; exit 1 }
Write-Host 'All complete.'
