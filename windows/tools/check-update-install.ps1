# アプリの「更新して開き直す」と同じ呼び方で setup.exe を動かし、入れ替わって開き直すかを見る（windows-installer.yml が使う）。
param([Parameter(Mandatory)][string]$Setup, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = "Stop"
$exe = Join-Path $env:LOCALAPPDATA "Programs\MAGI ShiftOptimizer\MagiApp.WinUI.exe"
function Install([string[]]$More) {
    $p = Start-Process $Setup -ArgumentList (@("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NORESTARTAPPLICATIONS") + $More) -PassThru
    if (-not $p.WaitForExit(180000)) { throw "setup.exe が終わりません" }
    if ($p.ExitCode -ne 0) { throw "setup.exe の終了コード $($p.ExitCode)" }
    Start-Sleep 5
}
Install @()
if (Get-Process MagiApp.WinUI -ErrorAction SilentlyContinue) { throw "RELAUNCH を付けないのにアプリが開いた" }
$got = (Get-Item $exe).VersionInfo.FileVersion
if ($got -ne "$Version.0") { throw "exe の版が違う: $got（期待 $Version.0）" }
Install @("/RELAUNCH=1")
$run = Get-Process MagiApp.WinUI -ErrorAction SilentlyContinue
if (-not $run) { throw "入れ替えのあとアプリが開かない" }
Write-Host "OK: $got を入れ替えて開き直した"
$run | Stop-Process -Force

# 公開済みの最新版より古い版で動かしたとき（version に 0.9.0 などを渡した手動の実行）は、何も押さない自動の更新と、アプリの中のボタンの両方で最新版へ入れ替わるかまで見る。
$latest = (Invoke-RestMethod "https://api.github.com/repos/ichirocc/-MAGI_PC/releases/latest" -Headers @{ Authorization = "Bearer $env:GH_TOKEN" }).tag_name -replace '^win-v', ''
if ([Version]$latest -le [Version]$Version) { Write-Host "アプリからの更新の確認は省く（公開済みの最新版 $latest より新しい）"; exit 0 }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C2E9B41-5A8F-4D63-9E0B-2F4C8A17D5E3}_is1"
function Wait-Latest {
    for ($i = 0; $i -lt 90; $i++) { Start-Sleep 1; if ((Get-ItemProperty $key).DisplayVersion -eq $latest) { Start-Sleep 5; return $i } }
    throw "入れ替わらない: $((Get-ItemProperty $key).DisplayVersion)（期待 $latest）"
}

$pending = Join-Path $env:LOCALAPPDATA "Magi\updates\pending.json"
$app = Start-Process $exe -PassThru
for ($i = 0; $i -lt 120 -and -not (Test-Path $pending); $i++) { Start-Sleep 1 }
if (-not (Test-Path $pending)) { throw "開いても、新しい版が裏で用意されない" }
Write-Host "裏で用意できた（$i 秒）。閉じて、もう一度開く"
$app | Stop-Process -Force; $app.WaitForExit()
$app = Start-Process $exe -PassThru
Write-Host "OK: 何も押さずに $Version → $latest に入れ替わった（$(Wait-Latest) 秒）"
Get-Process MagiApp.WinUI -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
Install @()   # 古い版に戻す。自動の入れ替えは版ごとに 1 回なので、次はボタンだけになる
$app = Start-Process $exe -PassThru
$byName = New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "更新して開き直す"
$byPid = New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $app.Id
$button = $null
for ($i = 0; $i -lt 60 -and -not $button; $i++) {
    Start-Sleep 1
    $win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $byPid)
    if ($win) { $button = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byName) }
}
if (-not $button) { throw "新しい版 $latest の知らせが出ない" }
Write-Host "知らせのボタンが出た（$i 秒）。押す"
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
$i = Wait-Latest
if (-not $app.HasExited) { throw "古いアプリが閉じていない" }
Write-Host "OK: アプリのボタンから $Version → $latest に入れ替わった（$i 秒）"
Get-Process MagiApp.WinUI -ErrorAction SilentlyContinue | Stop-Process -Force
