# 画面の見た目の確認: unpackaged の exe を起動し、左の画面切り替えと編集・設定の一覧を順に選んで、画面を PNG に撮る（windows-ui-shots.yml が使う）。
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$State, [Parameter(Mandatory)][string]$Out, [int]$Width = 1920, [int]$Height = 1080)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
try { Set-DisplayResolution -Width $Width -Height $Height -Force; Start-Sleep 3 } catch { Write-Host "resolution unchanged: $_" }
$data = Join-Path $env:LOCALAPPDATA "Magi"
New-Item -ItemType Directory -Force $data | Out-Null
Copy-Item $State (Join-Path $data "magi_autosave.json") -Force
$p = Start-Process $Exe -PassThru
Start-Sleep 15
$p.Refresh(); Write-Host "started: responding=$($p.Responding) cpu=$($p.CPU)"
# 画面が固まると下の操作は戻ってこない。別プロセスで見張り、固まったら画面のスレッドの居場所を残して終わらせる。
$watch = Start-Process powershell -PassThru -NoNewWindow -ArgumentList "-NoProfile", "-Command", "Start-Sleep 280; dotnet-stack report -p $($p.Id); Stop-Process -Id $($p.Id) -Force"

function Shot([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save((Join-Path $Out "$name.png")); $g.Dispose(); $bmp.Dispose()
}
function Stop-IfDead([string]$at) {
    if (-not $p.HasExited) { return }
    $log = Join-Path $data "startup_error.log"
    if (Test-Path $log) { Get-Content $log | Select-Object -Last 60 | Write-Host }
    Get-WinEvent -FilterHashtable @{ LogName = "Application"; Level = 2 } -MaxEvents 5 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host $_.Message }
    throw "the app exited at: $at (code $($p.ExitCode))"
}
$A = [System.Windows.Automation.AutomationElement]
$byPid = New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $p.Id
function Pick([string]$name) {
    Write-Host "open: $name"
    $isItem = New-Object System.Windows.Automation.PropertyCondition $A::IsSelectionItemPatternAvailableProperty, $true
    $isName = New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, $name
    $win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $byPid)
    $el = if ($win) { $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition $isItem, $isName)) }
    if (-not $el) { Write-Host "::warning::not found: $name"; return $false }
    try { $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    catch { Write-Host "::error::$name を開けません: $($_.Exception.InnerException)"; $script:failed = $true; return $false }
    Start-Sleep 3
    return $true
}

# 画像を開けない環境でも配置を追えるよう、見えている部品の位置をログへ書く（勤務表のマスは数が多いので除く）。
function Dump([string]$at) {
    $win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $byPid)
    if (-not $win) { return }
    $req = New-Object System.Windows.Automation.CacheRequest
    foreach ($x in $A::NameProperty, $A::ControlTypeProperty, $A::BoundingRectangleProperty, $A::IsOffscreenProperty) { $req.Add($x) }
    $scope = $req.Activate()
    $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $scope.Dispose()
    $lines = 0
    foreach ($e in $all) {
        $c = $e.Cached; $r = $c.BoundingRectangle
        if ($c.IsOffscreen -or $r.IsEmpty -or -not $c.Name -or $lines -ge 260) { continue }
        $type = $c.ControlType.ProgrammaticName -replace "ControlType\.", ""
        if ($type -eq "Custom" -or $type -eq "DataItem") { continue }
        $name = ($c.Name -replace "\s+", " "); if ($name.Length -gt 40) { $name = $name.Substring(0, 40) }
        Write-Host ("UI|{0}|{1}|{2},{3} {4}x{5}|{6}" -f $at, $type, [int]$r.X, [int]$r.Y, [int]$r.Width, [int]$r.Height, $name)
        $lines++
    }
}

Shot "00_start"; Stop-IfDead "start"
$pages = [ordered]@{
    "ホーム" = @(); "勤務表" = @(); "分析" = @()
    "編集" = @("対象の月", "希望シフト", "日別の必要人数", "職員", "個人別の回数", "全体の確認・日数", "シフト", "グループ・スキル", "担当できるシフト", "適切回数", "ルール")
    "設定" = @("計算", "表示", "データ", "詳細設定（上級者向け）", "ログ")
}
$n = 1
foreach ($page in $pages.Keys) {
    $ok = Pick $page; Stop-IfDead $page
    if ($ok -and $pages[$page].Count -eq 0) { Shot ("{0:00}_page" -f $n); Dump $page }
    $n++
    foreach ($sec in $pages[$page]) { $ok = Pick $sec; Stop-IfDead "$page / $sec"; if ($ok) { Shot ("{0:00}_section" -f $n); Dump $sec }; $n++ }
}

# 下書きを作って勤務表が変わったあとの画面と、セルを選んだときの欄も見る。
$null = Pick "ホーム"
$win = $A::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $byPid)
$draft = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "希望と期間の制約で下書きをつくる"))
if ($draft) {
    $draft.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep 2
    $yes = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "置き換える"))
    if ($yes) { $yes.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep 25; Stop-IfDead "draft"; Shot "90_home_after"; Dump "ホーム（下書きのあと）"
}
$null = Pick "勤務表"; Stop-IfDead "schedule after draft"
$isCell = New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::DataItem)
$cell = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isCell) | Where-Object { $_.Current.Name -like "*Enterで変更" } | Select-Object -Index 3
function Invoke-Named([string]$name) {
    $el = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, $name))
    if (-not $el) { Write-Host "::warning::not found: $name"; return $false }
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 3
    return $true
}
Add-Type -Namespace Win -Name Mouse -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, System.UIntPtr e);'
if ($cell) {
    $r = $cell.Current.BoundingRectangle
    $at = $A::FromPoint((New-Object System.Windows.Point ($r.X + $r.Width / 2), ($r.Y + $r.Height / 2)))
    Write-Host "click: '$($cell.Current.Name)' $r / at point: '$($at.Current.Name)' pid=$($at.Current.ProcessId) app=$($p.Id) focus='$($A::FocusedElement.Current.Name)'"
    $null = [Win.Mouse]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); Start-Sleep 1
    [Win.Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80; [Win.Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep 3; Stop-IfDead "cell"; Shot "91_cell"; Dump "勤務表（セルを選んだ）"
    Write-Host "after click: focus='$($A::FocusedElement.Current.Name)' cursor=$([System.Windows.Forms.Cursor]::Position)"
    [System.Windows.Forms.SendKeys]::SendWait("{DOWN}"); Start-Sleep 1; [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}"); Start-Sleep 1
    Write-Host "after keys: focus='$($A::FocusedElement.Current.Name)'"
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}"); Start-Sleep 2; Dump "勤務表（キーで選んだ）"
    $null = Invoke-Named "一覧へ"
    if (Invoke-Named "開く") { Stop-IfDead "open button"; Dump "勤務表（開くを押した）" }
}

# 作成中の画面（進み具合の更新で落ちない・固まらないこと）。
if (Invoke-Named "▶ 再作成する") {
    $null = Invoke-Named "再作成"   # つくる前の確認のダイアログ
    Start-Sleep 15; Stop-IfDead "running"; Shot "92_running"; Dump "作成中（勤務表）"
    foreach ($page in "ホーム", "分析", "編集", "設定") { $null = Pick $page; Stop-IfDead "running / $page"; Shot "93_running"; Dump "作成中（$page）" }
}
Stop-Process -Id $watch.Id -Force -ErrorAction SilentlyContinue
if (-not $p.HasExited) { Stop-Process -Id $p.Id }
if ($failed) { exit 1 }
