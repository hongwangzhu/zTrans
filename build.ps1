param(
    [string]$OutFile = (Join-Path $PSScriptRoot "zTrans.exe")
)

# Builds zTrans.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK or extra runtime is required.
$ErrorActionPreference = "Stop"

$netDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$cscPath = Join-Path $netDir "csc.exe"
# WinRT metadata for the built-in Windows OCR engine (Windows.Media.Ocr), present on Windows 10/11.
$winMd = Join-Path $env:SystemRoot "System32\WinMetadata"
if (-not (Test-Path $cscPath)) {
    Write-Error "C# compiler not found at $cscPath"
    exit 1
}

$src = Join-Path $PSScriptRoot "src"
$sourceFiles = Get-ChildItem -Path $src -Filter *.cs | ForEach-Object { $_.FullName }
$iconPath = Join-Path $PSScriptRoot "zTrans.ico"
$iconArg = @()
if (Test-Path $iconPath) { $iconArg = @("/win32icon:$iconPath") }

& $cscPath `
    /nologo `
    /target:winexe `
    /platform:anycpu `
    /optimize+ `
    /codepage:65001 `
    /out:"$OutFile" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Security.dll `
    /reference:"$netDir\System.Web.Extensions.dll" `
    /reference:"$netDir\WPF\System.Speech.dll" `
    /reference:"$netDir\System.Runtime.dll" `
    /reference:"$netDir\System.Runtime.WindowsRuntime.dll" `
    /reference:"$netDir\System.Runtime.InteropServices.WindowsRuntime.dll" `
    /reference:"$winMd\Windows.Foundation.winmd" `
    /reference:"$winMd\Windows.Globalization.winmd" `
    /reference:"$winMd\Windows.Graphics.winmd" `
    /reference:"$winMd\Windows.Media.winmd" `
    /reference:"$winMd\Windows.Storage.winmd" `
    @iconArg `
    $sourceFiles

if ($LASTEXITCODE -ne 0) {
    Write-Error "Compilation failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host "Successfully built: $OutFile"
