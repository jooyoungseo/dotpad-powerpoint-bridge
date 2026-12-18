<#
.SYNOPSIS
  Build, test, publish and package DotPad PowerPoint Bridge (portable ZIP, win-x64).

.EXAMPLE
  pwsh tools\build.ps1                      # build + all automated tests + publish + ZIP
  pwsh tools\build.ps1 -SkipPowerPointTests # without the tests that drive a real PowerPoint
  pwsh tools\build.ps1 -InstallSdk          # install the .NET 10 SDK for this user first (no admin)

.NOTES
  * .NET SDK: the version pinned in global.json (10.0.404, roll-forward within 10.0) is used.
    Looked up in $env:DOTNET_ROOT, %LOCALAPPDATA%\Microsoft\dotnet, then PATH.
  * DotPad SDK 3.0.2 (x64) is fetched by tools\fetch-sdk.ps1 (pinned commit + SHA-256).
  * Output: artifacts\DotPadPowerPointBridge-<version>-win-x64.zip and its .sha256.
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipPowerPointTests,
    [switch]$InstallSdk
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

function Find-Dotnet {
    $candidates = @()
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
    $candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe')
    $onPath = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if ($onPath) { $candidates += $onPath }
    foreach ($c in $candidates) {
        if ((Test-Path $c) -and ((& $c --list-sdks 2>$null) -match '^10\.0\.')) { return $c }
    }
    return $null
}

$dotnet = Find-Dotnet
if (-not $dotnet -and $InstallSdk) {
    $installer = Join-Path ([IO.Path]::GetTempPath()) 'dotnet-install.ps1'
    Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -UseBasicParsing
    if ((Get-AuthenticodeSignature $installer).Status -ne 'Valid') { throw 'dotnet-install.ps1 signature is not valid.' }
    & $installer -Channel 10.0 -Quality GA -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet') -NoPath
    $dotnet = Find-Dotnet
}
if (-not $dotnet) { throw '.NET 10 SDK not found. Run: pwsh tools\build.ps1 -InstallSdk  (installs for this user, no admin rights).' }
$env:DOTNET_ROOT = Split-Path $dotnet
Write-Host "Using $dotnet ($(& $dotnet --version))"

if (-not (Test-Path (Join-Path $Root 'third_party\DotPadSDK\3.0.2\x64\DotPadSDK-3.0.2.dll'))) {
    & (Join-Path $PSScriptRoot 'fetch-sdk.ps1')
}

& $dotnet build DotPadPowerPointBridge.sln -c $Configuration -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'build failed' }

if (-not $SkipTests) {
    & $dotnet test --project tests\DotPadBridge.Core.Tests\DotPadBridge.Core.Tests.csproj -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw 'core tests failed' }
    $filter = @()
    if ($SkipPowerPointTests) { $filter = @('--filter-not-trait', 'Category=PowerPoint') }
    & $dotnet test --project tests\DotPadBridge.Windows.Tests\DotPadBridge.Windows.Tests.csproj -c $Configuration --no-build @filter
    if ($LASTEXITCODE -ne 0) { throw 'windows tests failed' }
}

$version = ([xml](Get-Content (Join-Path $Root 'Directory.Build.props'))).Project.PropertyGroup.Version | Select-Object -First 1
$name = "DotPadPowerPointBridge-$version-win-x64"
$publish = Join-Path $Root "artifacts\publish\DotPadPowerPointBridge"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

# Self-contained portable folder. No single-file packing, no trimming, no Native AOT,
# no ReadyToRun: COM late binding and WPF are not validated for those modes.
& $dotnet publish src\DotPadBridge.App\DotPadBridge.App.csproj -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=false -p:PublishTrimmed=false -p:PublishAot=false -p:PublishReadyToRun=false -o $publish -nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

# Must-have files next to the exe (unmodified SDK files and liblouis tables).
foreach ($f in 'DotPadPowerPointBridge.exe', 'DotPadSDK-3.0.2.dll', 'TTBEngine.dll', 'MeCab.dll', 'liblouis.dll', 'mecabrc', 'tables\ko-g2.ctb', 'tables\en-ueb-g2.ctb', 'tables\en-ueb-g1.ctb', 'tables\unicode.dis') {
    if (-not (Test-Path (Join-Path $publish $f))) { throw "missing in publish output: $f" }
}
$pdbs = Get-ChildItem $publish -Filter *.pdb
$pdbs | Remove-Item -Force

# Documentation and licence notices.
$docs = Join-Path $Root 'docs'
$licenses = Join-Path $publish 'licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item (Join-Path $Root 'LICENSE') (Join-Path $licenses 'DotPadPowerPointBridge-LICENSE.txt')
Copy-Item (Join-Path $Root 'THIRD-PARTY-NOTICES.md') (Join-Path $publish 'THIRD-PARTY-NOTICES.md')
Copy-Item (Join-Path $Root 'third_party\DotPadSDK\3.0.2\licenses\*') $licenses -Recurse -Force
Rename-Item (Join-Path $licenses 'LICENSE') 'DotPadSDK-sample-code-Apache-2.0-LICENSE.txt' -Force
Copy-Item (Join-Path $Root 'third_party\DotPadSDK\3.0.2\provenance.json') (Join-Path $licenses 'DotPadSDK-3.0.2-provenance.json')
Copy-Item (Join-Path $env:DOTNET_ROOT 'LICENSE.txt') (Join-Path $licenses 'dotnet-LICENSE.txt')
Copy-Item (Join-Path $env:DOTNET_ROOT 'ThirdPartyNotices.txt') (Join-Path $licenses 'dotnet-ThirdPartyNotices.txt')

$manual = Join-Path $docs '사용설명서.md'
$pandoc = (Get-Command pandoc -ErrorAction SilentlyContinue).Source
if ($pandoc) {
    & $pandoc $manual -s --toc --metadata "title=DotPad PowerPoint Bridge 사용 설명서" --metadata lang=ko -o (Join-Path $publish '사용설명서.html')
    if ($LASTEXITCODE -ne 0) { throw 'pandoc failed' }
}
Copy-Item $manual (Join-Path $publish '사용설명서.md')
Copy-Item (Join-Path $docs '지원-범위와-제한.md') (Join-Path $publish '지원-범위와-제한.md')

# English README for users: the part of README.md before the developers marker. In the package
# the two Korean documents sit next to the exe and README.ko.md is not included, so the links
# are rewritten; a link to a file that is not in the package stops the build.
$utf8 = New-Object System.Text.UTF8Encoding($false)
$readme = [System.IO.File]::ReadAllText((Join-Path $Root 'README.md'))
$marker = '<!-- developers -->'
if (-not $readme.Contains($marker)) { throw "README.md has no $marker marker" }
$userReadme = $readme.Substring(0, $readme.IndexOf($marker)).TrimEnd() + "`n"
$userReadme = $userReadme.Replace('](docs/', '](').Replace('](README.ko.md)', '](사용설명서.md)')
foreach ($m in [regex]::Matches($userReadme, '\]\(([^)#]+)\)')) {
    $target = $m.Groups[1].Value
    if ($target -match '^[a-z]+:') { continue }
    if (-not (Test-Path (Join-Path $publish $target))) { throw "packaged README.md links to a file that is not in the package: $target" }
}
[System.IO.File]::WriteAllText((Join-Path $publish 'README.md'), $userReadme, $utf8)
if ($pandoc) {
    & $pandoc (Join-Path $publish 'README.md') -s --metadata "title=DotPad PowerPoint Bridge" --metadata lang=en -o (Join-Path $publish 'README.html')
    if ($LASTEXITCODE -ne 0) { throw 'pandoc failed (README)' }
}

# Quick start in both interface languages. UTF-8 with a byte order mark, so that older
# editors do not take the Korean half for the system code page.
Set-Content -Encoding utf8BOM (Join-Path $publish 'README.txt') @"
DotPad PowerPoint Bridge $version (win-x64, portable)

ENGLISH

1. Copy this whole folder to any place you like. No installer and no administrator rights are needed.
2. Run DotPadPowerPointBridge.exe.
3. In the settings window, choose your PowerPoint presentation, then search for your DotPad over Bluetooth or USB and connect.

The interface is in English or Korean. It follows the Windows display language; you can change it in the settings window: section 6, Language (Alt+Y).

Press F2 + F3 together to switch between split view and the current slide alone (8 lines).
More: README.md and 사용설명서.md (Korean). HTML copies are included when built with Pandoc.
Requirements: Windows 10/11 x64, Microsoft PowerPoint (desktop), Microsoft Visual C++ 2015-2022 Redistributable (x64).
Settings and logs: %LOCALAPPDATA%\DotPadPowerPointBridge  (nothing is written to the program folder)
Licenses: the licenses folder and THIRD-PARTY-NOTICES.md

한국어

1. 이 폴더 전체를 원하는 곳에 복사합니다 (설치·관리자 권한 불필요).
2. DotPadPowerPointBridge.exe 를 실행합니다.
3. 설정 창에서 PowerPoint 발표를 고르고, Bluetooth 또는 USB로 DotPad를 검색해 연결합니다.

화면 언어는 한국어와 영어입니다. 기본은 Windows 표시 언어를 따르며, 설정 창 6번 구역의 "언어 / Language"(Alt+Y)에서 바꿀 수 있습니다.

F2와 F3을 함께 눌렀다 떼면 분할 보기와 현재 슬라이드만 보기(8줄)를 전환합니다.
자세한 내용: 사용설명서.md, 지원-범위와-제한.md (Pandoc으로 빌드한 경우 HTML 설명서도 포함)
필요 조건: Windows 10/11 x64, Microsoft PowerPoint(데스크톱), Microsoft Visual C++ 2015-2022 재배포 패키지(x64).
설정과 로그: %LOCALAPPDATA%\DotPadPowerPointBridge  (프로그램 폴더에는 쓰지 않습니다)
라이선스: licenses 폴더와 THIRD-PARTY-NOTICES.md
"@

$zip = Join-Path $Root "artifacts\$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Set-Content -Encoding ASCII "$zip.sha256" "$hash  $name.zip"
$size = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
$files = (Get-ChildItem $publish -Recurse -File).Count
Write-Host "Package: $zip ($size MB, $files files) SHA-256 $hash"
