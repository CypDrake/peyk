# ASCII only: Windows PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page.
#
# Builds the release folder (default: dagitim\Peyk):
#   Peyk.exe        self-contained single file; runs on 64-bit Windows 10/11 without installing .NET
#   hizli\Peyk.dll  the same app as a framework-dependent build. Peyk.exe starts it through dotnet.exe
#                   when the .NET 10 Desktop Runtime is installed (README: "Hizli kip").
#
# Usage:  powershell -ExecutionPolicy Bypass -File yayinla.ps1 [-Zip]
#   -Zip  also writes dagitim\Peyk-<version>-win-x64.zip for a GitHub release
param(
    [string]$Cikti = (Join-Path $PSScriptRoot 'dagitim\Peyk'),
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$proj = Join-Path $PSScriptRoot 'uygulama\Peyk.csproj'
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('peyk-yayin-' + [guid]::NewGuid().ToString('N').Substring(0, 8))

try {
    dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
        -nologo -v q -o (Join-Path $tmp 'tek')
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (single file) failed' }

    dotnet publish $proj -c Release -r win-x64 --self-contained false -p:DebugType=none -nologo -v q -o (Join-Path $tmp 'fd')
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (framework-dependent) failed' }

    New-Item -ItemType Directory -Force -Path (Join-Path $Cikti 'hizli') | Out-Null
    Copy-Item (Join-Path $tmp 'tek\Peyk.exe') $Cikti -Force
    foreach ($name in 'Peyk.dll', 'Peyk.deps.json', 'Peyk.runtimeconfig.json') {
        Copy-Item (Join-Path $tmp "fd\$name") (Join-Path $Cikti 'hizli') -Force
    }
}
finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

if ($Zip) {
    $version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    $archive = Join-Path (Split-Path $Cikti -Parent) "Peyk-$version-win-x64.zip"
    Remove-Item $archive -Force -ErrorAction SilentlyContinue
    Compress-Archive -Path $Cikti -DestinationPath $archive
    "zip: $archive"
}

Get-ChildItem $Cikti -Recurse -File | Select-Object @{ n = 'File'; e = { $_.FullName.Substring($Cikti.Length + 1) } }, Length | Format-Table -AutoSize | Out-String
