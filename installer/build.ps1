# Builds FloatIsland.Setup.exe: publishes the app self-contained, zips its output, then
# compiles the installer with that zip embedded as a resource.
#
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1 -FrameworkDependent
#
# Output: dist\FloatIsland.Setup.exe
param(
    [string]$Configuration = 'Release',
    [string]$Runtime = 'win-x64',
    [switch]$FrameworkDependent,
    # Where FloatIsland.Setup.exe lands. Default 'dist' matches the release workflow's
    # app output folder; CI passes its own so the two never mix.
    [string]$OutDir = 'dist',
    # Overrides the <Version> read from FloatIsland.csproj (CI passes the release tag).
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path $here -Parent

$appOut = Join-Path $here 'build\app'
$payload = Join-Path $here 'payload.zip'
$dist = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }

Remove-Item $appOut -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $payload -Force -ErrorAction SilentlyContinue
Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $appOut, $dist | Out-Null

# The installer reports this in Add/Remove Programs, so it must match the app it carries.
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'FloatIsland.csproj'))).Project.PropertyGroup.Version |
        Where-Object { $_ } | Select-Object -First 1
}
if (-not $Version) { throw "could not read <Version> from FloatIsland.csproj" }

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }

Write-Host "1/3  publishing the app ($Configuration, $Runtime, version $Version, self-contained=$selfContained) ..."
dotnet publish (Join-Path $root 'FloatIsland.csproj') -c $Configuration -p:Platform=x64 -r $Runtime `
    --self-contained $selfContained -p:Version=$Version -o $appOut | Out-Host

Write-Host "2/3  packing the payload ..."
Compress-Archive -Path (Join-Path $appOut '*') -DestinationPath $payload -CompressionLevel Optimal

Write-Host "3/3  building the installer ..."
dotnet publish (Join-Path $here 'FloatIsland.Setup.csproj') -c $Configuration -r $Runtime `
    --self-contained true -p:PublishSingleFile=true -p:Version=$Version -o $dist | Out-Host

$exe = Join-Path $dist 'FloatIsland.Setup.exe'
if (-not (Test-Path $exe)) { throw "installer build produced no $exe" }

$hash = (Get-FileHash $exe -Algorithm SHA256).Hash
$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)

Write-Host ""
Write-Host "done    : $exe"
Write-Host "size    : $sizeMb MB"
Write-Host "sha256  : $hash"
Write-Host ""
Write-Host "Smoke test without touching a real install:"
Write-Host "  & `"$exe`" --silent --dir `"$env:TEMP\FloatIsland-Test`" --no-startup --no-desktop --appid FloatIsland.Test"
Write-Host "  & `"$exe`" --uninstall --silent --dir `"$env:TEMP\FloatIsland-Test`" --appid FloatIsland.Test"
