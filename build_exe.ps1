param(
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "src\AgentFlowStudio.App\AgentFlowStudio.App.csproj"
$outDir = Join-Path $root "release"

if (Test-Path $outDir) {
    Get-ChildItem $outDir -Filter "AgentFlowStudio*" | Remove-Item -Force -ErrorAction SilentlyContinue
}

$selfContained = if ($FrameworkDependent) { "false" } else { "true" }
Write-Host "Publishing AgentFlowStudio.exe (SelfContained=$selfContained)..." -ForegroundColor Cyan

dotnet publish $proj `
    -c Release `
    -r win-x64 `
    --self-contained $selfContained `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $outDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exePath = Join-Path $outDir "AgentFlowStudio.exe"
$sizeMb = [Math]::Round((Get-Item $exePath).Length / 1MB, 2)
Write-Host "Build succeeded: $exePath ($sizeMb MB)" -ForegroundColor Green
