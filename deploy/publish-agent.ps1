# Publishes the Shop Agent for shop PCs (docs/deploy-vps.md, "Shop Agent on each shop PC"):
# a self-contained folder (no .NET install needed) with CSCMasterPro.Agent.exe and the OCR
# language files, zipped as dist/CSCMasterPro.Agent-<version>.zip.
#
#   powershell -ExecutionPolicy Bypass -File deploy\publish-agent.ps1
#
# The zip holds no server address, key or data: each PC is paired once on first start
# (server address https://csc.retinuesoft.com + an agent key from Config > Storage).
param(
    [string]$Output = (Join-Path $PSScriptRoot "..\dist")
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$project = Join-Path $root "backend\src\CSCMasterPro.Agent\CSCMasterPro.Agent.csproj"

# The OCR language files are linked from the API project's tessdata folder.
& (Join-Path $root "tools\get-tessdata.ps1")

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$folder = Join-Path $Output "CSCMasterPro.Agent"
if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $folder
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

# Nothing from this PC goes into the zip.
Get-ChildItem $folder -Recurse -Include "appsettings.Local.json", "agent.json" | Remove-Item -Force

$zip = Join-Path $Output "CSCMasterPro.Agent-$version.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $folder "*") -DestinationPath $zip
Write-Host "Shop Agent $version -> $((Resolve-Path $zip).Path)"
