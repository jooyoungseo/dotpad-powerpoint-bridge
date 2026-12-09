<#
.SYNOPSIS
  Fetches the pinned, unmodified DotPad Windows SDK 3.0.2 (x64) into third_party/.

.DESCRIPTION
  Downloads every file from the official repository at a fixed commit, verifies
  SHA-256 hashes, and unpacks tables.zip (liblouis tables) next to the DLLs.
  ipadic.zip (Japanese dictionary, 44 MB) is only fetched with
  -IncludeJapaneseDictionary because this bridge does not offer Japanese.

  Nothing is modified: the DLL file names and bytes stay exactly as published.

.PARAMETER SourceDir
  Optional folder that already contains the files (for example an earlier
  download). Hashes are still verified; mismatches abort.
#>
[CmdletBinding()]
param(
    [string]$SourceDir,
    [switch]$IncludeJapaneseDictionary,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$Commit  = '9d706efbc3a5293fb19e92c554326697081fd052'   # 2026-11-17, contains SDK 3.0.2 + license files
$Version = '3.0.2'
$RepoRaw = "https://raw.githubusercontent.com/dotincorp/dotpad-sdk-guide/$Commit"

$ProjectRoot = Split-Path -Parent $PSScriptRoot
$Dest        = Join-Path $ProjectRoot "third_party/DotPadSDK/$Version/x64"
$LicenseDest = Join-Path $ProjectRoot "third_party/DotPadSDK/$Version/licenses"

# Repository path -> SHA-256 (uppercase hex)
$Files = [ordered]@{
    "Windows/$Version/DemoApp/x64/DotPadSDK-$Version.dll" = '84858263B1A6CF13D4202A0EB48389A4023CE91DC98562A77FF79AB24CA080C7'
    "Windows/$Version/DemoApp/x64/DotSDKAPI.h"            = 'A06B3ECC18C16048DA5AE788DA7752C0E054EA23523429BAD0CEF621506BAB11'
    "Windows/$Version/DemoApp/x64/TTBEngine.dll"          = 'C43EDCEEF4BE387476B7EB6703718592E57D5F781D8167B31BEBFD6DAEB13FDE'
    "Windows/$Version/DemoApp/x64/MeCab.dll"              = '636497FA8820EE6C8736EC923F3E1824700D6B3E7CDBFDA82ABE9FDA1F42BD6F'
    "Windows/$Version/DemoApp/x64/liblouis.dll"           = '587BE27A03AF74308D2BA2D80294F44E3886F50E1FC098DDCFF527FCAA210EE4'
    "Windows/$Version/DemoApp/x64/mecabrc"                = '1E9E52D4DE8520D34F97747C12DB0DCB6FB13EF27C4F284BA0B7DE63C1CDCFE4'
    "Windows/$Version/DemoApp/x64/tables.zip"             = '031ABBE07EF89953383D5611919CCFC14ED2F69365DB1E426EB061E399ED182C'
}
if ($IncludeJapaneseDictionary) {
    $Files["Windows/$Version/DemoApp/x64/ipadic.zip"] = '509B5D13CA24C17D9F7C1C2CB536230C955DFD573E0164D34ED3DD72884659A6'
}
$Licenses = [ordered]@{
    'LICENSE'                   = 'CFC7749B96F63BD31C3C42B5C471BF756814053E847C10F3EB003417BC523D30'
    'LICENSE-SDK.md'            = '7E923E0F72B7BAB0DB86735E87B8FB300ECDEAF474F241A76F85FE085C29E661'
    'NOTICE'                    = '24B0A3B7B27B1DD5ACBE7815984A59188A47A91CC1B07707F208851266769EB6'
    'THIRD-PARTY-NOTICES.md'    = '84909DA672DF62ABC3EFBD10A2C4D3E80FABF8A8122517C47DE9B870C3963219'
    'LICENSES/LGPL-2.1.txt'     = 'DC626520DCD53A22F727AF3EE42C770E56C97A64FE3ADB063799D8AB032FE551'
    'LICENSES/LGPL-3.0.txt'     = 'E3A994D82E644B03A792A930F574002658412F62407F5FEE083F2555C5F23118'
    'LICENSES/GPL-3.0.txt'      = '3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986'
    'LICENSES/MeCab-BSD.txt'    = '62F4B23450A9AD40E4DB8063D45C1D13C78D07CA27C9ADA62C4CA9C11C1F3E7B'
    'LICENSES/IPAdic.txt'       = '23FBCD73C9656B1D24B982F50539E5CF49B1FA3AFA41934F528FE77AB8C1417C'
}

function Get-VerifiedFile([string]$RepoPath, [string]$Hash, [string]$Target, [string]$LocalName) {
    if ((Test-Path $Target) -and -not $Force) {
        if ((Get-FileHash $Target -Algorithm SHA256).Hash -eq $Hash) { return }
    }
    New-Item -ItemType Directory -Force (Split-Path $Target) | Out-Null
    $tmp = "$Target.download"
    $copied = $false
    if ($SourceDir) {
        $candidates = @((Join-Path $SourceDir $LocalName), (Join-Path $SourceDir ($RepoPath -replace '^Windows/[^/]+/', '')))
        foreach ($c in $candidates) {
            $c = $c -replace '/', '\'
            if (Test-Path $c) { Copy-Item $c $tmp -Force; $copied = $true; break }
        }
    }
    if (-not $copied) {
        Write-Host "Downloading $RepoPath"
        Invoke-WebRequest -Uri "$RepoRaw/$RepoPath" -OutFile $tmp -UseBasicParsing
    }
    $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash
    if ($actual -ne $Hash) {
        Remove-Item $tmp -Force
        throw "SHA-256 mismatch for ${RepoPath}: expected $Hash, got $actual"
    }
    Move-Item $tmp $Target -Force
}

foreach ($entry in $Files.GetEnumerator()) {
    $name = Split-Path $entry.Key -Leaf
    Get-VerifiedFile $entry.Key $entry.Value (Join-Path $Dest $name) $name
}
foreach ($entry in $Licenses.GetEnumerator()) {
    Get-VerifiedFile $entry.Key $entry.Value (Join-Path $LicenseDest ($entry.Key -replace '/', '\')) ($entry.Key -replace '/', '\')
}

# Unpack tables.zip -> tables/ (zip-slip safe).
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Expand-Safely([string]$Zip, [string]$Into) {
    $full = [System.IO.Path]::GetFullPath($Into)
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($e in $archive.Entries) {
            $target = [System.IO.Path]::GetFullPath((Join-Path $full $e.FullName))
            if (-not $target.StartsWith($full, [StringComparison]::OrdinalIgnoreCase)) { throw "Unsafe zip entry: $($e.FullName)" }
            if ($e.FullName.EndsWith('/')) { New-Item -ItemType Directory -Force $target | Out-Null; continue }
            New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
        }
    } finally { $archive.Dispose() }
}
$tablesDir = Join-Path $Dest 'tables'
if ($Force -or -not (Test-Path (Join-Path $tablesDir 'ko-g2.ctb'))) {
    Expand-Safely (Join-Path $Dest 'tables.zip') $Dest
}
if ($IncludeJapaneseDictionary -and ($Force -or -not (Test-Path (Join-Path $Dest 'ipadic')))) {
    Expand-Safely (Join-Path $Dest 'ipadic.zip') $Dest
}

$manifest = [ordered]@{
    sdk = 'DotPad Windows SDK'
    version = $Version
    architecture = 'x64'
    repository = 'https://github.com/dotincorp/dotpad-sdk-guide'
    commit = $Commit
    files = $Files
    licenses = $Licenses
    japaneseDictionary = [bool]$IncludeJapaneseDictionary
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path (Split-Path $Dest) 'provenance.json')
Write-Host "DotPad SDK $Version (x64) ready in $Dest"
