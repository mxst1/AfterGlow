[CmdletBinding()]
param(
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')]
    [string]$Version = '1.11.1'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'Afterglow.csproj'
$dist = Join-Path $root 'dist'
$release = Join-Path $dist $Version
$app = Join-Path $release 'Afterglow'
$offline = Join-Path $dist 'offline'
New-Item -ItemType Directory -Path $offline,$app -Force | Out-Null
dotnet restore $project --source $offline -p:NuGetAudit=false
if ($LASTEXITCODE) { throw "Afterglow restore failed ($LASTEXITCODE)." }
dotnet publish $project --configuration Release --no-restore --no-self-contained -o $app "-p:Version=$Version" -p:DebugType=None -p:DebugSymbols=false -warnaserror
if ($LASTEXITCODE) { throw "Afterglow build failed ($LASTEXITCODE)." }
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $app -Force
$binary = Join-Path $dist "Afterglow-$Version-Windows.zip"
Compress-Archive -Path $app -DestinationPath $binary -Force
Get-Item -LiteralPath $binary
Get-FileHash -LiteralPath $binary -Algorithm SHA256

