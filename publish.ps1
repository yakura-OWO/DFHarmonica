<#
.SYNOPSIS
    從原始碼乾淨地編譯出可分享的版本，輸出到 dist\ 並打包成 zip。

.DESCRIPTION
    - 用 Release 設定從原始碼重新編譯，不會帶到 bin\ 裡你自己的 settings.json、曲庫(Songs)、背景圖(Backgrounds)。
    - 先編譯到 dist\.staging，全部檢查通過才取代 dist\DFHarmonica；編譯或檢查失敗時舊的輸出會保留。
    - 舊的 dist\DFHarmonica 若被執行過而留有設定檔、曲庫或背景圖，整個資料夾會移到資源回收筒（可還原），不會直接刪除。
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
$stage = Join-Path $dist '.staging'

[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object Version | Select-Object -First 1).Version
$flavor = if ($SelfContained) { 'win-x64-standalone' } else { 'win-x64' }
$zip = Join-Path $dist "DFHarmonica-$version-$flavor.zip"

# 暫存資料夾只放編譯產物，可以直接清掉
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $dist | Out-Null

$publishArgs = @(
    'publish', $project,
    '-c', 'Release',
    '-r', 'win-x64',
    '-o', $stage,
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

Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'README.zh-TW.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $stage

# ── 打包前的隱私檢查 ──
$problems = @()
$problems += Get-ChildItem $stage -Recurse -File -Include 'settings.json', '*.pdb' | ForEach-Object { "不該出現的檔案：$($_.Name)" }
$problems += Get-ChildItem $stage -Recurse -Directory | Where-Object Name -in 'Songs', 'Backgrounds' | ForEach-Object { "不該出現的資料夾：$($_.Name)" }
$profile = $env:USERPROFILE
$scan = @(Get-ChildItem $stage -Recurse -File)
if ($SelfContained) {
    # 單一 exe 裡的組件經過壓縮，掃描 exe 的位元組看不到裡面的字串。
    # 本機路徑只可能出現在這次編譯出來的 DFHarmonica.dll，所以另外檢查封裝前的那一份。
    $unbundled = Join-Path $root 'DFHarmonica\obj\Release\net10.0-windows\win-x64\DFHarmonica.dll'
    if (-not (Test-Path $unbundled)) { throw "找不到封裝前的組件，無法完成隱私檢查：$unbundled" }
    $scan += Get-Item $unbundled
}
foreach ($f in $scan) {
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
if ($SelfContained) { Write-Host '（單一 exe 內的壓縮內容，是以封裝前的 DFHarmonica.dll 檢查；內含的 .NET 與 NAudio 是既有的發行檔，未逐一解開。）' }

# ── 用新的輸出取代舊的 ──
if (Test-Path $out) {
    # 有人直接執行過 dist\DFHarmonica 裡的程式時，會留下設定檔、匯入的曲子或背景圖
    $userData = @(Get-ChildItem $out -Force | Where-Object {
        $_.Name -eq 'settings.json' -or
        ($_.Name -in 'Songs', 'Backgrounds' -and (Get-ChildItem $_.FullName -Recurse -File -Force | Select-Object -First 1))
    })
    if ($userData.Count -gt 0) {
        Add-Type -AssemblyName Microsoft.VisualBasic
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($out, 'OnlyErrorDialogs', 'SendToRecycleBin')
        Write-Host "舊的 dist\DFHarmonica 含有使用者資料（$($userData.Name -join '、')），已整個移到資源回收筒，需要時可以還原。" -ForegroundColor Yellow
    } else {
        Remove-Item $out -Recurse -Force
    }
}
Move-Item $stage $out

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "完成：$zip（$sizeMb MB）" -ForegroundColor Green
