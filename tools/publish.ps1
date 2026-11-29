param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\SshTunnels\SshTunnels.csproj"
$output = Join-Path (Join-Path $root "dist") $Runtime

Write-Host "发布 SSH 隧道管理器 -> $output" -ForegroundColor Cyan

dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish 失败，退出码 $LASTEXITCODE"
}

$exe = Join-Path $output "SshTunnels.exe"
if (-not (Test-Path $exe)) {
    throw "未找到发布产物：$exe"
}

$sizeMb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "完成：$exe" -ForegroundColor Green
Write-Host "单文件大小：$sizeMb MB" -ForegroundColor Green
