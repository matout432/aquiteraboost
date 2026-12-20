# Builds dist\AquiteraGameBoosterUltimate-<version>-x64.msi
#   1. self-contained Release publish of the app (no .NET install needed on the target PC)
#   2. WiX MSI from that publish folder
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\build-installer.ps1
$ErrorActionPreference = 'Stop'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_UI_LANGUAGE = 'en'
$root = $PSScriptRoot

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw 'Version not found in Directory.Build.props' }
Write-Host "Version $version"

$publish = Join-Path ([System.IO.Path]::GetTempPath()) 'aquitera-build\publish-win-x64\'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

Write-Host 'Publishing (self-contained, win-x64)...'
dotnet publish (Join-Path $root 'src\Aquitera.GameBooster.UI') -c Release -r win-x64 --self-contained true -o $publish -nologo -v:q
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Write-Host 'Building MSI...'
# --no-incremental: WiX's up-to-date check ignores property changes (a new version would not be relinked).
dotnet build (Join-Path $root 'installer\Aquitera.GameBooster.Installer.wixproj') -c Release -nologo -v:m --no-incremental "-p:ProductVersion=$version" "-p:AppPublishDir=$publish"
if ($LASTEXITCODE -ne 0) { throw "MSI build failed ($LASTEXITCODE)" }

$name = "AquiteraGameBoosterUltimate-$version-x64.msi"
$built = Get-ChildItem (Join-Path ([System.IO.Path]::GetTempPath()) 'aquitera-build\installer\bin') -Recurse -Filter $name | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $built) { throw "Built MSI $name not found" }

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item $built.FullName (Join-Path $dist $name) -Force
$out = Get-Item (Join-Path $dist $name)
Write-Host ("MSI: {0} ({1:N1} MB)" -f $out.FullName, ($out.Length / 1MB))
Write-Host "SHA256: $((Get-FileHash $out.FullName -Algorithm SHA256).Hash)"
