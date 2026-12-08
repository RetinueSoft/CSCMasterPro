# Writes this PC's service setup (which services are on, which were checked, and each service's
# questions and documents) to dist/service-setup.json, for import-services on the server
# (docs/deploy-vps.md, "Copy the service setup"). No customers, applications, logins, portal
# passwords or bank details are in the file.
#
#   powershell -ExecutionPolicy Bypass -File deploy\export-services.ps1
#
# Uses the database in backend/src/CSCMasterPro.Api/appsettings.Local.json. Builds in Release, so
# it also works while the API runs from Visual Studio / dotnet run (Debug).
param(
    [string]$Output = (Join-Path $PSScriptRoot "..\dist\service-setup.json")
)

$ErrorActionPreference = "Stop"
$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$project = Join-Path $root "backend\src\CSCMasterPro.Api"
New-Item -ItemType Directory -Force (Split-Path $Output) | Out-Null
$Output = [System.IO.Path]::GetFullPath($Output)

dotnet run -c Release --project $project --launch-profile http -- export-services $Output
if ($LASTEXITCODE -ne 0) { throw "export-services failed" }
