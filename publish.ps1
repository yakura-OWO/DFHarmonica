<#
.SYNOPSIS
    從原始碼乾淨地編譯出可分享的版本，輸出到 dist\ 並打包成 zip。

.DESCRIPTION
    - 用 Release 設定從原始碼重新編譯，不會帶到 bin\ 裡你自己的 settings.json、曲庫(Songs)、背景圖(Backgrounds)。
    - 不產生 .pdb，並把編譯時內嵌的本機路徑改寫成相對路徑。
    - 附上 README、LICENSE 與第三方授權聲明。
    - 打包前檢查輸出資料夾：若出現設定檔、曲庫、背景圖，或含有目前使用者資料夾路徑的檔案，就中止不打包。

.PARAMETER SelfContained
    產生內含 .NET 執行階段的單一 exe（對方不用安裝 .NET，但檔案較大）。
    不加時產生小型版本，對方需要安裝「.NET 10 桌面執行階段」。

.EXAMPLE
    .\publish.ps1
    .\publish.ps1 -SelfContained
#>
param([switch]$SelfContained)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'DFHarmonica\DFHarmonica.csproj'
$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'DFHarmonica'

[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object Version | Select-Object -First 1).Version
$flavor = if ($SelfContained) { 'win-x64-standalone' } else { 'win-x64' }
$zip = Join-Path $dist "DFHarmonica-$version-$flavor.zip"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $dist | Out-Null

$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $out,
    '-p:DebugType=none',
    '-p:DebugSymbols=false',
    '-p:Deterministic=true',
    "-p:PathMap=$root=."
)
if ($SelfContained) {
    $publishArgs += @('--self-contained', 'true', '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
} else {
    $publishArgs += @('--self-contained', 'false')
}

Write-Host "編譯中（$flavor）..." -ForegroundColor Cyan
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失敗（代碼 $LASTEXITCODE）" }

Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'README.zh-TW.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $out

# ── 打包前的隱私檢查 ──
$problems = @()
$problems += Get-ChildItem $out -Recurse -File -Include 'settings.json', '*.pdb' | ForEach-Object { "不該出現的檔案：$($_.Name)" }
$problems += Get-ChildItem $out -Recurse -Directory | Where-Object Name -in 'Songs', 'Backgrounds' | ForEach-Object { "不該出現的資料夾：$($_.Name)" }
$profile = $env:USERPROFILE
foreach ($f in Get-ChildItem $out -Recurse -File) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    $text = [Text.Encoding]::UTF8.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes)
    if ($text.IndexOf($profile, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $problems += "含有使用者資料夾路徑：$($f.Name)" }
    if ($text.IndexOf($root, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $problems += "含有專案的本機路徑：$($f.Name)" }
}
if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "  ✗ $_" -ForegroundColor Red }
    throw '隱私檢查未通過，已中止打包。'
}
Write-Host '隱私檢查通過：沒有設定檔、曲庫、背景圖或本機路徑。' -ForegroundColor Green

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "完成：$zip（$sizeMb MB）" -ForegroundColor Green
