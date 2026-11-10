<#
.SYNOPSIS
    從原始碼乾淨地編譯出可分享的版本，輸出到 dist\ 並打包成 zip。

.DESCRIPTION
    - 用 Release 設定從原始碼重新編譯，不會帶到 bin\ 裡你自己的 settings.json、曲庫(Songs)、背景圖(Backgrounds)。
    - 先編譯到這次專用的暫存資料夾，全部檢查通過才取代 dist\DFHarmonica；編譯或檢查失敗時舊的輸出與舊的 zip 都會保留。
    - 舊的 dist\DFHarmonica 不會被刪除：整個改名成 dist\DFHarmonica.old-<時間> 保留下來，改名失敗就中止。
      確認裡面沒有要留的東西後，請自行刪除這些備份資料夾。
    - 不產生 .pdb，並把編譯時內嵌的本機路徑改寫成相對路徑。
    - 附上 README、LICENSE 與第三方授權聲明。
    - 打包前檢查輸出資料夾：若出現 settings.json、Songs、Backgrounds、.pdb，或檔案內含這台電腦的使用者資料夾路徑、
      專案路徑，就中止不打包。這是針對這幾項的檢查，不代表輸出裡絕對沒有任何個人資訊。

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
$stage = Join-Path $dist ('.staging-' + [guid]::NewGuid().ToString('N')) # 每次用新的名稱，不會碰到別的資料夾

[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object Version | Select-Object -First 1).Version
$flavor = if ($SelfContained) { 'win-x64-standalone' } else { 'win-x64' }
$zip = Join-Path $dist "DFHarmonica-$version-$flavor.zip"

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

try {
    Write-Host "編譯中（$flavor）..." -ForegroundColor Cyan
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失敗（代碼 $LASTEXITCODE）" }

    Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'README.zh-TW.md'), (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $stage

    # ── 打包前的隱私檢查 ──
    $problems = @()
    $problems += Get-ChildItem $stage -Recurse -File -Include 'settings.json', '*.pdb' | ForEach-Object { "不該出現的檔案：$($_.Name)" }
    $problems += Get-ChildItem $stage -Recurse -Directory | Where-Object Name -in 'Songs', 'Backgrounds' | ForEach-Object { "不該出現的資料夾：$($_.Name)" }

    # 要找的字串：這台電腦的使用者資料夾與專案路徑，包含正斜線與 JSON 跳脫（雙反斜線）的寫法
    $needles = @()
    foreach ($p in @($env:USERPROFILE, $root)) {
        $needles += $p, $p.Replace('\', '/'), $p.Replace('\', '\\')
    }
    $scan = @(Get-ChildItem $stage -Recurse -File)
    if ($SelfContained) {
        # 單一 exe 裡的組件經過壓縮，掃描 exe 的位元組看不到裡面的字串，
        # 所以另外檢查這次編譯出來、封裝前的 DFHarmonica.dll。其他內嵌的組件沒有解開檢查。
        $unbundled = Join-Path $root 'DFHarmonica\obj\Release\net10.0-windows\win-x64\DFHarmonica.dll'
        if (-not (Test-Path $unbundled)) { throw "找不到封裝前的組件，無法完成隱私檢查：$unbundled" }
        $scan += Get-Item $unbundled
    }
    foreach ($f in $scan) {
        $bytes = [IO.File]::ReadAllBytes($f.FullName)
        $text = [Text.Encoding]::UTF8.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes)
        foreach ($n in $needles) {
            if ($text.IndexOf($n, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $problems += "含有這台電腦的路徑：$($f.Name)"; break }
        }
    }
    if ($problems.Count -gt 0) {
        $problems | ForEach-Object { Write-Host "  ✗ $_" -ForegroundColor Red }
        throw '隱私檢查未通過，已中止打包。'
    }
    Write-Host '隱私檢查通過：輸出中沒有 settings.json、Songs、Backgrounds、.pdb，也沒有這台電腦的使用者資料夾或專案路徑字串。' -ForegroundColor Green
    Write-Host '（檢查範圍只有以上項目。第三方元件自帶的建置路徑、圖片或 MIDI 的中繼資料不在檢查範圍內。）'
    if ($SelfContained) { Write-Host '（單一 exe 內的壓縮內容，只檢查了封裝前的 DFHarmonica.dll。）' }

    # ── 先做出新的 zip，成功後才動舊的輸出與舊的 zip ──
    $newZip = [IO.Path]::ChangeExtension($zip, '.new.zip')
    if (Test-Path -LiteralPath $newZip) { Remove-Item -LiteralPath $newZip -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $newZip

    if (Test-Path -LiteralPath $out) {
        # 舊的輸出可能被執行過而留有設定、曲子、背景或其他自己放的檔案。
        # 資源回收筒在某些磁碟或設定下會變成永久刪除，所以不刪，只改名保留；改名失敗就中止。
        $backup = Join-Path $dist ('DFHarmonica.old-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        if (Test-Path -LiteralPath $backup) { $backup += '-' + [guid]::NewGuid().ToString('N').Substring(0, 6) }
        Move-Item -LiteralPath $out -Destination $backup
        if ((Test-Path -LiteralPath $out) -or -not (Test-Path -LiteralPath $backup)) { throw "無法備份舊的輸出：$out" }
        Write-Host "舊的 dist\DFHarmonica 已改名保留為 $(Split-Path $backup -Leaf)，確認不需要後請自行刪除。" -ForegroundColor Yellow
    }
    Move-Item -LiteralPath $stage -Destination $out
    Move-Item -LiteralPath $newZip -Destination $zip -Force
}
finally {
    # 只清掉這次自己建立的暫存資料夾
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

$sizeMb = [math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host "完成：$zip（$sizeMb MB）" -ForegroundColor Green
