# Downloads the Tesseract language files used for local OCR (English + Tamil) from
# the official tesseract-ocr/tessdata_best repository into the API's tessdata folder.
# Run once per shop PC:  powershell -ExecutionPolicy Bypass -File tools\get-tessdata.ps1
param(
    [string]$Target = (Join-Path $PSScriptRoot "..\backend\src\CSCMasterPro.Api\tessdata"),
    [string[]]$Languages = @("eng", "tam")
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force $Target | Out-Null
foreach ($lang in $Languages) {
    $file = Join-Path $Target "$lang.traineddata"
    if (Test-Path $file) { Write-Host "$lang.traineddata already present"; continue }
    $url = "https://github.com/tesseract-ocr/tessdata_best/raw/main/$lang.traineddata"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $file -UseBasicParsing
}
Write-Host "Done: $((Resolve-Path $Target).Path)"
