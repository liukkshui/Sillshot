# Publish script: produce a single-file Sillshot.exe into dist/.
# Usage: .\scripts\build.ps1           # Debug config
#        .\scripts\build.ps1 -Release  # Release config (recommended for distribution)
param(
    [switch]$Release
)

$configuration = if ($Release) { "Release" } else { "Debug" }
$root = Split-Path -Parent $PSScriptRoot

Write-Host "Building Sillshot ($configuration)..."

dotnet publish "$root\src\Sillshot\Sillshot.csproj" -c $configuration -r win-x64 `
    -p:PublishSingleFile=true `
    -p:SelfContained=false `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -o "$root\dist"

if ($LASTEXITCODE -ne 0) {
    Write-Error "publish failed, exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host "Output: dist/Sillshot.exe"
exit 0