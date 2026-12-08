# Builds the Shop Agent installer: one file, CSCMasterPro.Agent-Setup.exe (self-contained, no .NET
# install needed, OCR language files inside), plus version.txt. GitHub Actions runs it on every
# change to the agent (.github/workflows/agent-installer.yml) and puts the file into the API image,
# where admins download it from Config > Storage. See docs/deploy-vps.md, "Shop Agent on each shop PC".
#
#   powershell -ExecutionPolicy Bypass -File deploy\build-agent-installer.ps1
#   powershell -ExecutionPolicy Bypass -File deploy\build-agent-installer.ps1 -Version 1.0.42 -CopyToApi
#
# -CopyToApi also puts it where a locally running API serves it (backend/src/CSCMasterPro.Api/agent-installer).
# The file holds no server address, key or data: each PC is paired by the installer key it is given.
param(
    [string]$Output = (Join-Path $PSScriptRoot "..\dist\agent-installer"),
    [string]$Version = "",
    [switch]$CopyToApi
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$project = Join-Path $root "backend\src\CSCMasterPro.Agent\CSCMasterPro.Agent.csproj"
if (-not $Version) {
    $Version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}

# The OCR language files are linked from the API project's tessdata folder.
& (Join-Path $root "tools\get-tessdata.ps1")

$publish = Join-Path ([System.IO.Path]::GetTempPath()) "cscpro-agent-publish-$PID"
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }

# One self-contained file; everything (native OCR libraries, tessdata) is unpacked next to it on first start.
dotnet publish $project -c Release -r win-x64 --self-contained true -o $publish `
    "-p:Version=$Version" `
    -p:PublishSingleFile=true `
    -p:IncludeAllContentForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

New-Item -ItemType Directory -Force $Output | Out-Null
$setup = Join-Path $Output "CSCMasterPro.Agent-Setup.exe"
Copy-Item (Join-Path $publish "CSCMasterPro.Agent.exe") $setup -Force
Set-Content (Join-Path $Output "version.txt") $Version -Encoding ascii -NoNewline
Remove-Item -Recurse -Force $publish

if ($CopyToApi) {
    $api = Join-Path $root "backend\src\CSCMasterPro.Api\agent-installer"
    New-Item -ItemType Directory -Force $api | Out-Null
    Copy-Item (Join-Path $Output "*") $api -Force
}

$size = [math]::Round((Get-Item $setup).Length / 1MB, 1)
Write-Host "Shop Agent installer $Version ($size MB) -> $((Resolve-Path $setup).Path)"
