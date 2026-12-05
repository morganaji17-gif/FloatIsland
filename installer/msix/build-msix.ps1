# Builds a signed-later MSIX package for Float Island.
#
#   powershell -ExecutionPolicy Bypass -File installer\msix\build-msix.ps1
#
# What it does:
#   1. publishes the app self-contained (win-x64)
#   2. stages it with AppxManifest.xml and the tile images MSIX requires
#   3. generates those tiles from Assets\logo.png (no image editor needed)
#   4. packs the staging folder with makeappx  ->  dist\FloatIsland.msix
#   5. if -Pfx <path> is given, signs the package with signtool
#
# Requirements (NOT optional for MSIX):
#   * makeappx.exe  - Windows SDK, "MSIX Packaging Tools" component.
#     Ships at  %ProgramFiles(x86)%\Windows Kits\10\bin\<ver>\x64\makeappx.exe
#   * signtool.exe  - same SDK, "Signing Tools" component (Windows Kits\10\bin\<ver>\x64\signtool.exe)
#   * a code-signing certificate whose Subject matches the manifest Publisher exactly.
#     Windows will not sideload an unsigned or mis-signed MSIX. Create a self-signed cert for
#     local testing (see -SelfSign below); a real distribution needs a trusted authenticode cert.
#
# This script fails with an explicit message when the SDK tools are missing rather than
# producing a package Windows would reject.
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [string]$Publisher = 'CN=Float Island',
    [string]$Version,                       # defaults to <Version> from FloatIsland.csproj
    [string]$Pfx,                           # optional: sign with this .pfx
    [string]$PfxPassword,
    [switch]$SelfSign                       # create a throwaway self-signed cert and sign with it
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path (Split-Path $here -Parent) -Parent      # repo root
$stage = Join-Path $here 'build\stage'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'FloatIsland.msix'

function Find-Sdk([string]$tool) {
    $roots = @(
        "${env:ProgramFiles(x86)}\Windows Kits\10\bin",
        "$env:ProgramFiles\Windows Kits\10\bin"
    )
    foreach ($r in $roots) {
        if (-not (Test-Path $r)) { continue }
        $hit = Get-ChildItem $r -Recurse -Filter $tool -File -ErrorAction SilentlyContinue |
               Where-Object { $_.FullName -match '\\x64\\' } |
               Sort-Object FullName -Descending | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

$makeappx = Find-Sdk 'makeappx.exe'
$signtool = Find-Sdk 'signtool.exe'

if (-not $makeappx) {
    throw @"
makeappx.exe was not found - building an MSIX requires the Windows SDK.

Install it with one of:
  * Visual Studio Installer -> Individual components -> "MSIX Packaging Tools" (+ "Windows 10/11 SDK")
  * winget install Microsoft.WindowsSDK

Then re-run this script.
"@
}

# ---- version -----------------------------------------------------------------
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'FloatIsland.csproj'))).Project.PropertyGroup.Version |
        Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) { throw "could not read <Version> from FloatIsland.csproj" }
}
# MSIX Identity Version is 4-part; pad a 3-part app version with .0
$appxVersion = if (($Version -split '\.').Count -ge 4) { $Version } else { "$Version.0" }

Write-Host "Float Island MSIX $appxVersion  publisher='$Publisher'"

# ---- clean + publish ---------------------------------------------------------
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $out -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $stage, $dist | Out-Null

Write-Host "1/5  publishing the app ..."
dotnet publish (Join-Path $root 'FloatIsland.csproj') -c $Configuration -p:Platform=x64 `
    -r $Runtime --self-contained true -o $stage | Out-Host

if (-not (Test-Path (Join-Path $stage 'FloatIsland.exe'))) {
    throw "publish did not produce FloatIsland.exe in the staging folder"
}

# ---- manifest ----------------------------------------------------------------
Write-Host "2/5  writing the manifest ..."
$manifest = Get-Content (Join-Path $here 'AppxManifest.xml') -Raw
# -creplace, not -replace: PowerShell's -replace is case-insensitive, and the XML declaration's
# lowercase version="1.0" would otherwise be rewritten and make the manifest unparseable.
$manifest = $manifest -creplace 'Publisher="[^"]*"',     "Publisher=""$Publisher"""
$manifest = $manifest -creplace 'Version="[0-9][^"]*"',  "Version=""$appxVersion"""
# BOM-less UTF-8: makeappx rejects a byte-order mark in front of the XML declaration.
[IO.File]::WriteAllText((Join-Path $stage 'AppxManifest.xml'), $manifest, (New-Object System.Text.UTF8Encoding($false)))

# ---- tile images -------------------------------------------------------------
Write-Host "3/5  generating tile images ..."
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

Add-Type -AssemblyName System.Drawing
$logo = [System.Drawing.Image]::FromFile((Join-Path $root 'Assets\logo.png'))
try {
    # name -> width,height. Square tiles centre the logo; the wide tile adds margin.
    $tiles = @{
        'StoreLogo.png'         = @(50, 50)
        'Square44x44Logo.png'   = @(44, 44)
        'Square71x71Logo.png'   = @(71, 71)
        'Square150x150Logo.png' = @(150, 150)
        'Wide310x150Logo.png'   = @(310, 150)
        'SplashScreen.png'      = @(620, 300)
    }
    foreach ($name in $tiles.Keys) {
        $w, $h = $tiles[$name]
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.Clear([System.Drawing.Color]::Transparent)
            $pad = [int]([math]::Min($w, $h) * 0.12)
            $scale = [math]::Min(($w - 2 * $pad) / $logo.Width, ($h - 2 * $pad) / $logo.Height)
            $dw = [int]($logo.Width * $scale)
            $dh = [int]($logo.Height * $scale)
            $dx = [int](($w - $dw) / 2)
            $dy = [int](($h - $dh) / 2)
            $g.DrawImage($logo, $dx, $dy, $dw, $dh)
        }
        finally { $g.Dispose() }
        $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
}
finally { $logo.Dispose() }

# ---- pack --------------------------------------------------------------------
Write-Host "4/5  packing with makeappx ..."
& $makeappx pack /d $stage /p $out /o
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $out)) { throw "makeappx failed (exit $LASTEXITCODE)" }

# ---- sign --------------------------------------------------------------------
function New-SelfSignedCodeCert([string]$subject) {
    # CodeSigningCert sets the code-signing EKU (1.3.6.1.5.5.7.3.3) that MSIX requires.
    return New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject `
        -KeyUsage DigitalSignature -FriendlyName 'Float Island MSIX (test)' `
        -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(3)
}

if ($SelfSign -and -not $Pfx) {
    if (-not $signtool) { throw "signtool.exe not found; cannot self-sign (install the Windows SDK signing tools)" }
    Write-Host "5/5  self-signing ..."
    $cert = New-SelfSignedCodeCert $Publisher
    $password = ConvertTo-SecureString -String 'floatisland' -Force -AsPlainText
    $pfxTmp = Join-Path $env:TEMP 'FloatIsland-test.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfxTmp -Password $password -Force | Out-Null
    # Trust it before installing: right-click the .cer -> Install Certificate -> Local Machine -> Trusted People
    $cerPath = Join-Path $dist 'FloatIsland-test.cer'
    Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null

    & $signtool sign /fd SHA256 /f $pfxTmp /p 'floatisland' $out
    if ($LASTEXITCODE -ne 0) { throw "signtool failed (exit $LASTEXITCODE)" }
    Remove-Item $pfxTmp -Force -ErrorAction SilentlyContinue
    Write-Host "     test cert exported : $cerPath"
    Write-Host "     trust it before installing: right-click $cerPath -> Install Certificate -> Local Machine -> Trusted People"
}
elseif ($Pfx) {
    if (-not $signtool) { throw "signtool.exe not found; cannot sign (install the Windows SDK signing tools)" }
    Write-Host "5/5  signing with $Pfx ..."
    $signArgs = @('sign', '/fd', 'SHA256', '/f', $Pfx)
    if ($PfxPassword) { $signArgs += @('/p', $PfxPassword) }
    $signArgs += $out
    & $signtool @signArgs
    if ($LASTEXITCODE -ne 0) { throw "signtool failed (exit $LASTEXITCODE)" }
}
else {
    Write-Host "5/5  not signed."
    Write-Host "     Windows will refuse to install an unsigned MSIX. Sign it with -Pfx <file.pfx>,"
    Write-Host "     or pass -SelfSign for a local test cert (then trust the exported .cer)."
}

$hash = (Get-FileHash $out -Algorithm SHA256).Hash
$sizeMb = [math]::Round((Get-Item $out).Length / 1MB, 1)
Write-Host ""
Write-Host "done    : $out"
Write-Host "size    : $sizeMb MB"
Write-Host "sha256  : $hash"
Write-Host ""
Write-Host "Install: double-click the .msix (after trusting the cert), or"
Write-Host "  Add-AppxPackage -Path `"$out`""
