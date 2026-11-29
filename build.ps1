# Build DSPMutators (offline).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File Dot-DSPMutators\build.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File Dot-DSPMutators\build.ps1 -Package
#
# -Package also assembles the r2modman/Thunderstore layout into dist\ and zips it.
#
# ASCII only on purpose: PowerShell 5.1 reads BOM-less scripts as ANSI, and this file
# must stay safe to run from any shell.
param(
    [switch]$Package,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$here = $PSScriptRoot
$ws = Split-Path $here -Parent
$tools = Join-Path $ws 'tools'

# Portable, workspace-local .NET environment (mirrors tools\dspenv.ps1 without dot-sourcing it:
# dynamic script sourcing trips the shell safety net).
$env:DOTNET_ROOT = Join-Path $tools 'dotnet-sdk'
$env:DOTNET_CLI_HOME = Join-Path $tools 'dotnet-home'
$env:NUGET_PACKAGES = Join-Path $tools 'nuget-packages'
$env:TMP = Join-Path $tools 'tmp'
$env:TEMP = $env:TMP
$env:APPDATA = Join-Path $tools 'appdata'
$env:LOCALAPPDATA = Join-Path $tools 'localappdata'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

foreach ($p in @($env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $env:TMP, $env:APPDATA, $env:LOCALAPPDATA)) {
    if (-not (Test-Path $p)) { New-Item -ItemType Directory -Force -Path $p | Out-Null }
}

$dotnet = Join-Path $tools 'dotnet-sdk\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $dotnet = 'dotnet'
}

$project = Join-Path $here 'Dot-DSPMutators.csproj'
& $dotnet build $project -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "build failed (exit $LASTEXITCODE)" }

$dll = Join-Path $here "bin\$Configuration\DSPMutators.dll"
if (-not (Test-Path $dll)) { throw "build output not found: $dll" }

$size = (Get-Item $dll).Length
Write-Host ("built: " + $dll + " (" + $size + " B)") -ForegroundColor Green

if ($Package) {
    # 与原 0.2.0 压缩包一致的扁平布局：manifest.json / icon.png / README.md / DSPMutators.dll 全部在根。
    # （r2modman 的「导入本地模组」按这个布局导入；Thunderstore 上传才需要 BepInEx/plugins/<MOD>/。）
    $stage = Join-Path $here 'dist'
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stage | Out-Null

    Copy-Item $dll $stage -Force
    foreach ($f in 'manifest.json', 'icon.png', 'README.md') {
        $src = Join-Path $here $f
        if (Test-Path $src) { Copy-Item $src $stage -Force }
    }

    $version = (Select-String -Path (Join-Path $here 'Dot-DSPMutators.csproj') -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value
    $zip = Join-Path $here ("Dot-DSPMutators-{0}.zip" -f $version)
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
    Write-Host ("packaged: " + $zip) -ForegroundColor Green
}
