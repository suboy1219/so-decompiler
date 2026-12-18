[CmdletBinding()]
param(
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$project = Join-Path $root 'src\SoDecompiler\SoDecompiler.csproj'
$backend = Join-Path $root 'backend\retdec'
$backendExe = Join-Path $backend 'bin\retdec-decompiler.exe'
$dist = [System.IO.Path]::GetFullPath((Join-Path $root 'dist\SoDecompiler'))
$expectedDist = [System.IO.Path]::GetFullPath((Join-Path $root 'dist\SoDecompiler'))

if (-not (Test-Path -LiteralPath $project)) {
    throw "Project file not found: $project"
}

[xml]$projectXml = Get-Content -LiteralPath $project -Raw -Encoding UTF8
$appVersion = [string]($projectXml.Project.PropertyGroup |
    ForEach-Object { $_.Version } |
    Where-Object { $_ } |
    Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($appVersion)) {
    throw "Unable to read Version from $project"
}

$zip = Join-Path $root "dist\SO-Decompiler-v$appVersion-win-x64.zip"

if (-not (Test-Path -LiteralPath $backendExe)) {
    throw "RetDec backend not found: $backendExe"
}

if ($dist -ne $expectedDist -or -not $dist.StartsWith($root + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to clean unexpected path: $dist"
}

if (Test-Path -LiteralPath $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

dotnet publish $project `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -o $dist `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:PublishReadyToRun=false

$backendTarget = Join-Path $dist 'backend\retdec'
New-Item -ItemType Directory -Path $backendTarget -Force | Out-Null
Copy-Item -Path (Join-Path $backend '*') -Destination $backendTarget -Recurse -Force
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $dist
Copy-Item -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Destination $dist
Copy-Item -LiteralPath (Join-Path $root 'docs') -Destination $dist -Recurse -Force

$exe = Join-Path $dist 'SoDecompiler.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "Published executable not found: $exe"
}

if (-not (Test-Path -LiteralPath (Join-Path $backendTarget 'bin\retdec-decompiler.exe'))) {
    throw "Backend was not copied to the distribution."
}

if (-not $NoZip) {
    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force
    }

    Compress-Archive -Path (Join-Path $dist '*') -DestinationPath $zip -CompressionLevel Optimal
}

$exeSize = [math]::Round((Get-Item -LiteralPath $exe).Length / 1MB, 1)
Write-Host ""
Write-Host "Build complete"
Write-Host "  EXE: $exe ($exeSize MB)"
if (-not $NoZip) {
    Write-Host "  ZIP: $zip ($([math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)) MB)"
}
