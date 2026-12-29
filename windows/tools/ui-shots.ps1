# 画面の見た目の確認: unpackaged の exe を起動し、左の画面切り替えと条件・設定の一覧を順に選んで、画面を PNG に撮る（windows-ui-shots.yml が使う）。
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$State, [Parameter(Mandatory)][string]$Out, [int]$Width = 1920, [int]$Height = 1080, [int]$Scale = 100)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Out | Out-Null
try { Set-DisplayResolution -Width $Width -Height $Height -Force; Start-Sleep 3 } catch { Write-Host "resolution unchanged: $_" }
Add-Type -Namespace Win -Name Dpi -MemberDefinition '[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, int b, System.IntPtr c, uint d); [DllImport("user32.dll")] public static extern bool MoveWindow(System.IntPtr h, int x, int y, int w, int t, bool r); [DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr h, int c); [DllImport("user32.dll")] public static extern uint GetDpiForWindow(System.IntPtr h);'
if ($Scale -ne 100) { Write-Host "scale request: $([Win.Dpi]::SystemParametersInfo(0x9F, ($Scale - 100) / 25, [IntPtr]::Zero, 1))"; Start-Sleep 3 }
$data = Join-Path $env:LOCALAPPDATA "Magi"
New-Item -ItemType Directory -Force $data | Out-Null
Copy-Item $State (Join-Path $data "magi_autosave.json") -Force
# ランナーは管理者で動き、管理者のアプリは Windows の通知を出せない。知らせを見る大きさだけ、ふだんの利用者と同じ権限（中）で起動する。
$asUser = ""
if ($Width -eq 1280) {
    $probe = Join-Path $Out "whoami.exe"; Copy-Item "$env:windir\System32\whoami.exe" $probe -Force
    $levelOf = { param($text) if ($text -match "S-1-16-8192") { "medium" } elseif ($text -match "S-1-16-12288") { "high" } else { "?" } }
    $null = icacls $probe /setintegritylevel Medium
    $byLabel = & $levelOf ((& $probe /groups) -join " ")
    $txt = Join-Path $Out "whoami.txt"; runas /trustlevel:0x20000 "cmd /c whoami /groups > `"$txt`"" | Out-Null; Start-Sleep 4
    $byRunas = & $levelOf ((Get-Content $txt -ErrorAction SilentlyContinue) -join " ")
    Write-Host "integrity: label=$byLabel runas=$byRunas"
    Remove-Item $probe, $txt -ErrorAction SilentlyContinue
    $asUser = if ($byLabel -eq "medium") { "label" } elseif ($byRunas -eq "medium") { "runas" } else { "" }
    if (-not $asUser) { Write-Host "::warning::ふだんの権限で起動できないので、Windows の通知は確かめられません" }
}
if ($asUser -eq "runas") {
    runas /trustlevel:0x20000 "`"$Exe`"" | Out-Null; Start-Sleep 5
    $p = Get-Process ([IO.Path]::GetFileNameWithoutExtension($Exe)) | Select-Object -First 1; $null = $p.Handle
} else {
    if ($asUser -eq "label") { $null = icacls $Exe /setintegritylevel Medium }
    $p = Start-Process $Exe -PassThru
}
Start-Sleep 15
$p.Refresh(); Write-Host "started: responding=$($p.Responding) cpu=$($p.CPU)"
# 起動に失敗するとエラーの窓だけが残り、プロセスは動いたままになる。窓が出れば記録に「ウィンドウ表示」が残る。
$startLog = Join-Path $data "startup_error.log"
if (-not (Test-Path $startLog) -or -not ((Get-Content $startLog -Encoding UTF8 -Raw) -match "ウィンドウ表示")) { Get-Content $startLog -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 80 | Write-Host; Stop-Process -Id $p.Id -Force; throw "the app failed to start" }
# 画面が固まると下の操作は戻ってこない。別プロセスで見張り、固まったら画面のスレッドの居場所を残して終わらせる。
$watch = Start-Process powershell -PassThru -NoNewWindow -ArgumentList "-NoProfile", "-Command", "Start-Sleep 900; dotnet-stack report -p $($p.Id); Stop-Process -Id $($p.Id) -Force"

# 倍率を変えられないランナーでは、同じ広さ（画面 ÷ 倍率、タスクバー 48 を除く）の窓にして確かめる。
if ($Scale -ne 100) {
    $dpi = [Win.Dpi]::GetDpiForWindow($p.MainWindowHandle); Write-Host "window dpi: $dpi"
    if ($dpi -eq 96) {
        $null = [Win.Dpi]::ShowWindow($p.MainWindowHandle, 9); Start-Sleep 1
        $null = [Win.Dpi]::MoveWindow($p.MainWindowHandle, 0, 0, [int]($Width * 100 / $Scale), [int]($Height * 100 / $Scale) - 48, $true); Start-Sleep 3
    }
}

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
$p.Refresh(); $mainHandle = $p.MainWindowHandle
$byPid = New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $p.Id
# 選択欄の一覧などは別の窓で開くことがあるので、本体の窓はハンドルで取る。
function Get-MainWindow { $A::FromHandle($mainHandle) }
$script:treeMayBeEmpty = $false
function Pick([string]$name) {
    Write-Host "open: $name"
    $isItem = New-Object System.Windows.Automation.PropertyCondition $A::IsSelectionItemPatternAvailableProperty, $true
    $isName = New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, $name
    $win = (Get-MainWindow)
    $el = if ($win) { $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition $isItem, $isName)) }
    if (-not $el) { if ($script:treeMayBeEmpty) { Write-Host "::warning::not found: $name" } else { Write-Host "::error::not found: $name"; $script:failed = $true }
        return $false }
    try { $el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    catch { Write-Host "::error::$name を開けません: $($_.Exception.InnerException)"; $script:failed = $true; return $false }
    Start-Sleep 3
    return $true
}

# 画像を開けない環境でも配置を追えるよう、見えている部品の位置をログへ書く（勤務表のマスは数が多いので除く）。
function Dump([string]$at) {
    $win = (Get-MainWindow)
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

# 月の全日が横に見切れずに見えているか（見えているマスの右端と、画面に出ている日数）。
function Write-MonthFit([string]$at) {
    $win = (Get-MainWindow)
    $isCell = New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::DataItem)
    $rows = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isCell) | Where-Object { $_.Current.Name -like "*Enterで変更" -and -not $_.Current.IsOffscreen } | ForEach-Object { $_.Current.BoundingRectangle } | Group-Object { [int]$_.Y }
    $row = $rows | Select-Object -First 1
    $right = ($row.Group | ForEach-Object { $_.X + $_.Width } | Measure-Object -Maximum).Maximum
    Write-Host "MONTH|$at|days=$($row.Count) right=$right cell=$($row.Group[0].Width) window=$($win.Current.BoundingRectangle)"
}
# 一覧で押した行が、右の入力欄の対象になるか。
function Test-ListPick([string]$list, [string]$combo) {
    $win = (Get-MainWindow)
    $find = { param($id) $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::AutomationIdProperty, $id)) }
    $l = & $find $list; $c = & $find $combo
    if (-not $l -or -not $c) { Write-Host "::warning::not found: $list / $combo"; return }
    $item = $l.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition $A::IsSelectionItemPatternAvailableProperty, $true))[2]
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2; Stop-IfDead $list
    $now = $c.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection() | ForEach-Object { $_.Current.Name }
    Write-Host "PICK|$list|row='$($item.Current.Name)' form='$now'"
}

Shot "00_start"; Stop-IfDead "start"
# 起動直後から、選んでいる「今月」の字が主色の上の白で読めるか（一度ほかの画面へ移ると直るので、起動直後に見る）。
$home0 = (Get-MainWindow).FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "今月"))
if ($home0) {
    $r = $home0.Current.BoundingRectangle; $bmp = New-Object System.Drawing.Bitmap ([int]$r.Width - 12), ([int]$r.Height - 12); $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen([int]$r.X + 6, [int]$r.Y + 6, 0, 0, $bmp.Size); $g.Dispose(); $white = 0
    for ($y = 0; $y -lt $bmp.Height; $y++) { for ($x = 0; $x -lt $bmp.Width; $x++) { if ($bmp.GetPixel($x, $y).GetBrightness() -gt 0.9) { $white++ } } }
    $bmp.Dispose(); Write-Host "NAV|今月 white=$white"
    if ($white -lt 20) { Write-Host "::error::起動直後の「今月」の字が読めません"; $script:failed = $true }
} else { Write-Host "::warning::not found: 今月（起動直後）" }
$pages = [ordered]@{
    "今月" = @(); "勤務表" = @()
    "条件" = @("対象の月", "希望シフト", "日別の必要人数", "職員", "個人別の回数", "全体の確認・日数", "① シフト", "①② グループ・スキル", "① 担当できるシフト", "③ 適切回数", "④⑤ ルール")
    "設定" = @("データ", "計算", "表示", "詳細設定（上級者向け）", "ログ", "アプリの更新")
}
$lists = @{ "職員" = @("StaffListView", "StaffCombo"); "① シフト" = @("ShiftListView", "MasterShiftCombo"); "①② グループ・スキル" = @("GroupListView", "MasterGroupCombo") }
$n = 1
foreach ($page in $pages.Keys) {
    $ok = Pick $page; Stop-IfDead $page
    if ($ok -and $pages[$page].Count -eq 0) { Shot ("{0:00}_page" -f $n); Dump $page; if ($page -eq "勤務表") { Write-MonthFit $page } }
    $n++
    foreach ($sec in $pages[$page]) { $ok = Pick $sec; Stop-IfDead "$page / $sec"; if ($ok) { Shot ("{0:00}_section" -f $n); Dump $sec; if ($lists[$sec]) { Test-ListPick $lists[$sec][0] $lists[$sec][1] } }; $n++ }
}

# ハイコントラスト: 使っている途中で切り替えて、開いている画面の色がその場で OS の配色に変わり、切ると元へ戻るか。画像を開けないので画面の色を数える。
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class Contrast {
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct HC { public int Size; public int Flags; public IntPtr Scheme; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SystemParametersInfoW(uint a, uint b, ref HC c, uint d);
    [DllImport("user32.dll")] static extern uint GetSysColor(int i);
    public static bool Set(bool on) {
        var h = new HC(); h.Size = Marshal.SizeOf(h);
        SystemParametersInfoW(0x42, (uint)h.Size, ref h, 0);
        h.Flags = on ? h.Flags | 1 : h.Flags & ~1;
        return SystemParametersInfoW(0x43, (uint)h.Size, ref h, 3);
    }
    public static string Sys(int i) { var c = GetSysColor(i); return string.Format("{0:x2}{1:x2}{2:x2}", c & 255, (c >> 8) & 255, (c >> 16) & 255); }
}
"@
function Measure-Colors([string]$at) {
    $r = (Get-MainWindow).Current.BoundingRectangle; $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $x0 = [Math]::Max(0, [int]$r.X); $y0 = [Math]::Max(0, [int]$r.Y) + 40
    $w = [Math]::Min($b.Width, [int]$r.Right) - $x0; $h = [Math]::Min($b.Height - 50, [int]$r.Bottom) - $y0
    $bmp = New-Object System.Drawing.Bitmap $w, $h; $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x0, $y0, 0, 0, $bmp.Size); $g.Dispose()
    $count = @{}; $total = 0
    for ($y = 2; $y -lt $h; $y += 5) { for ($x = 2; $x -lt $w; $x += 5) { $c = $bmp.GetPixel($x, $y).Name.Substring(2); $count[$c] = 1 + $count[$c]; $total++ } }
    $bmp.Dispose()
    $share = @{}; foreach ($k in $count.Keys) { $share[$k] = [Math]::Round(100 * $count[$k] / $total, 1) }
    $top = $share.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 8
    Write-Host "CONTRAST|$at|$(($top | ForEach-Object { "$($_.Key)=$($_.Value)%" }) -join ' ')"
    return $share
}
function Expect-Contrast([string]$what, [bool]$ok) { Write-Host "CONTRAST|$what|$ok"; if (-not $ok) { Write-Host "::error::ハイコントラストの色が違います: $what"; $script:failed = $true } }
foreach ($page in "勤務表", "今月", "条件") {
    if (-not (Pick $page)) { continue }
    $before = Measure-Colors "$page / 切"
    try {
        Write-Host "CONTRAST|set on|$([Contrast]::Set($true))"; Start-Sleep 8; Stop-IfDead "high contrast on"
        $on = Measure-Colors "$page / 入"; Shot "70_contrast_$page"
        Write-Host "CONTRAST|system|window=$([Contrast]::Sys(5)) text=$([Contrast]::Sys(8)) highlight=$([Contrast]::Sys(13)) highlightText=$([Contrast]::Sys(14))"
        Expect-Contrast "$page の地が OS の色" ([double]$on[[Contrast]::Sys(5)] -ge 60)
        # 切っているときに広く使っていた色（紙色・白いカード・シフトの塗り）が残っていない。
        $left = $before.Keys | Where-Object { $before[$_] -ge 0.3 -and $_ -notin [Contrast]::Sys(5), [Contrast]::Sys(8), [Contrast]::Sys(13), [Contrast]::Sys(14) -and [double]$on[$_] -ge 0.2 }
        Expect-Contrast "$page に元の色が残らない（$($left -join ' ')）" (-not $left)
    } finally { $null = [Contrast]::Set($false); Start-Sleep 8 }
    Stop-IfDead "high contrast off"
    $after = Measure-Colors "$page / 戻す"
    $lost = $before.Keys | Where-Object { $before[$_] -ge 2 -and [Math]::Abs($before[$_] - [double]$after[$_]) -gt $before[$_] * 0.2 }
    Expect-Contrast "$page の色が元へ戻る（$($lost -join ' ')）" (-not $lost)
}

# マウスだけで使えるか: 実際に押して、数字の欄とルールの欄を入れ、ルールを 1 件足して元に戻す（キーは使わない）。
Add-Type -Namespace Win -Name Mouse -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, System.UIntPtr e);'
function Find-Part([string]$by, [string]$value) {
    $prop = if ($by -eq "id") { $A::AutomationIdProperty } else { $A::NameProperty }
    $cond = New-Object System.Windows.Automation.PropertyCondition $prop, $value
    $popups = @($A::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $byPid)) | Where-Object { $_.Current.NativeWindowHandle -ne [int]$mainHandle }
    @($popups) + @(Get-MainWindow) | Where-Object { $_ } | ForEach-Object { $_.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) } | Where-Object { $_.Current.ControlType.ProgrammaticName -ne "ControlType.Text" -and ($_.Current.IsOffscreen -or -not $_.Current.BoundingRectangle.IsEmpty) } | Select-Object -First 1
}
function Click-Part([string]$by, [string]$value) {
    $el = Find-Part $by $value
    if (-not $el) { Write-Host "::error::マウスで押す部品がありません: $value"; $script:failed = $true; return }
    $o = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern, [ref]$o)) { try { $o.ScrollIntoView(); Start-Sleep -Milliseconds 1200 } catch { } }
    elseif ($el.Current.IsOffscreen) { $el.SetFocus(); Start-Sleep -Milliseconds 600 }
    $r = $el.Current.BoundingRectangle; Write-Host "MOUSE|press $value|$($el.Current.ControlType.ProgrammaticName) $r"
    $null = [Win.Mouse]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); Start-Sleep -Milliseconds 200
    [Win.Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60; [Win.Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 900; Stop-IfDead "mouse $value"
}
function Text-Of([string]$id) { $box = Find-Part "id" $id; if (-not $box) { return "（部品なし）" }; $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value }
function Expect([string]$what, [string]$want, [string]$got) {
    Write-Host "MOUSE|$what|want='$want' got='$got'"
    if ($want -ne $got) { Write-Host "::error::マウスだけの入力が違います: $what"; $script:failed = $true }
}

function Invoke-Named([string]$name) {
    $el = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, $name))
    if (-not $el) { Write-Host "::warning::not found: $name"; return $false }
    $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 3
    return $true
}

# 作成が終わったときの知らせ: 窓を最小化して作成を終わらせ、知らせを出せたかを記録で見る（時間がかかるので 1 つの大きさだけ）。
if ($Width -eq 1280 -and (Pick "勤務表")) {
    $win = (Get-MainWindow)
    if (((Invoke-Named "▶ 再作成する") -or (Invoke-Named "▶ 勤務表をつくる")) -and ((Invoke-Named "再作成") -or (Invoke-Named "勤務表をつくる"))) {
        Start-Sleep 5; Stop-IfDead "running"; Dump "作成中（勤務表）"
        $null = [Win.Dpi]::ShowWindow($mainHandle, 6)
        $until = (Get-Date).AddSeconds(500); $said = $null
        while (-not $said -and (Get-Date) -lt $until) { Start-Sleep 5; Stop-IfDead "running (minimized)"; $said = Get-Content $startLog -Encoding UTF8 | Select-String "作成の知らせ" }
        Get-Content $startLog -Encoding UTF8 | Select-Object -Last 20 | ForEach-Object { Write-Host "NOTICE|$_" }
        if (-not $said -or ($asUser -and -not ($said -match "出しました"))) { Write-Host "::error::作成が終わった知らせを出せていません"; $script:failed = $true }
        Shot "71_notice"
        $null = [Win.Dpi]::ShowWindow($mainHandle, 3); Start-Sleep 3; Stop-IfDead "restore"; Dump "作成のあと（窓を戻した）"
    } else { Write-Host "::error::作成を始められません"; $script:failed = $true }
}

# まとめて入れるダイアログ（中身が出ること・閉じられること）。
foreach ($d in @("希望シフト", "曜日や全職員でまとめて入れる・消す"), @("職員", "職員をまとめて追加する"), @("① シフト", "シフトをまとめて追加する")) {
    if (-not ((Pick "条件") -and (Pick $d[0]))) { continue }
    $win = (Get-MainWindow)
    if (Invoke-Named $d[1]) { Stop-IfDead $d[1]; Dump $d[1]; Shot "70_bulk"; [System.Windows.Forms.SendKeys]::SendWait("{ESC}"); Start-Sleep 2; Stop-IfDead "$($d[1]) を閉じた" }
}

# 登録済みのルールを一覧で押すと、右の欄にその行が入るか。
if ((Pick "条件") -and (Pick "④⑤ ルール")) {
    (Find-Part "id" "Rule_cons3n_1").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2; Stop-IfDead "rule row"
    $row = (Find-Part "id" "ConstraintRowCombo").GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection() | ForEach-Object { $_.Current.Name }
    Write-Host "PICK|Rule_cons3n_1|form='$row'"; Shot "82_rule"
    if (-not "$row".StartsWith("2: ")) { Write-Host "::error::一覧で押したルールが右の欄に入りません"; $script:failed = $true }
}

# 下書きを作って勤務表が変わったあとの画面と、セルを選んだときの欄も見る。
$null = Pick "今月"
$win = (Get-MainWindow)
$draft = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "希望と期間の制約で下書きをつくる"))
if ($draft) {
    $draft.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep 2
    $yes = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "置き換える"))
    if ($yes) { $yes.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    Start-Sleep 25; Stop-IfDead "draft"; Shot "90_home_after"; Dump "今月（下書きのあと）"
    if (Invoke-Named "くわしい診断") { Stop-IfDead "detail"; Dump "今月（くわしい診断を開いた）"; Shot "90_detail"
        # 「直せない理由」の行は種類があるときだけ出る。出ている行を 1 つずつ開き、中身が出ることを見る。
        $opened = 0
        foreach ($pair in @("CoverageRow", "ShortageLine"), @("ForbiddenRow", "ForbiddenNote"), @("C1Row", "C1Title"), @("PinRow", "PinSummaryText")) {
            $row = Find-Part "id" $pair[0]
            if (-not $row) { Write-Host "REASON|$($pair[0])|なし"; continue }
            $row.SetFocus(); $row.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2; Stop-IfDead $pair[0]
            $body = (Get-MainWindow).FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::AutomationIdProperty, $pair[1]))
            Write-Host "REASON|$($pair[0])|$($row.Current.Name)|$($body.Current.Name)"
            if (-not $body) { Write-Host "::error::直せない理由の中身が出ません: $($pair[0])"; $script:failed = $true }
            $opened++
        }
        if ($opened -eq 0) { Write-Host "::error::直せない理由の行がありません"; $script:failed = $true }
        # 「今月」は縦に長いので、下まで送りながら撮る（診断を開き、理由も開いた状態）。
        $canScroll = New-Object System.Windows.Automation.PropertyCondition $A::IsScrollPatternAvailableProperty, $true
        $pane = (Get-MainWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $canScroll) | Where-Object { $_.Current.BoundingRectangle.Width -gt 600 -and $_.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable } | Select-Object -First 1
        if ($pane) {
            $sp = $pane.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern); $step = [Math]::Max(5, $sp.Current.VerticalViewSize)
            $screens = [Math]::Min(8, [Math]::Ceiling((100 - $step) / $step))   # 1 画面ぶんずつ
            for ($k = 1; $k -le $screens; $k++) { $sp.SetScrollPercent(-1, 100 * $k / $screens); Start-Sleep -Milliseconds 900; Shot "90_scroll_$k" }
            Write-Host "SCROLL|今月|screens=$screens view=$step"; $sp.SetScrollPercent(-1, 0); Start-Sleep 1
        } else { Write-Host "::warning::「今月」を送れません" }
        $null = Invoke-Named "くわしい診断"
    }
    foreach ($key in "^z", "^y") {
        [System.Windows.Forms.SendKeys]::SendWait($key); Start-Sleep 3
        $redo = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::AutomationIdProperty, "RedoButton"))
        Write-Host "KEY|$key|redo shown=$([bool]$redo)"
    }
    Stop-IfDead "undo keys"
}
$null = Pick "勤務表"; Stop-IfDead "schedule after draft"
# 画面の大きさ: Ctrl＋「−」で表のマスが縮み、Ctrl＋0 で元へ戻るか。
function Get-CellWidth { $c = New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::DataItem)
    $one = (Get-MainWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $c) | Where-Object { $_.Current.Name -like "*Enterで変更" -and -not $_.Current.IsOffscreen } | Select-Object -First 1
    [Math]::Round($one.Current.BoundingRectangle.Width, 1) }
$w0 = Get-CellWidth
[System.Windows.Forms.SendKeys]::SendWait("^-"); Start-Sleep 2; Stop-IfDead "zoom out"; $w1 = Get-CellWidth; Shot "90_zoom_out"; Write-MonthFit "勤務表（縮小）"
[System.Windows.Forms.SendKeys]::SendWait("^0"); Start-Sleep 2; Stop-IfDead "zoom auto"; $w2 = Get-CellWidth
Write-Host "ZOOM|cell auto=$w0 out=$w1 back=$w2"
if (-not ($w1 -lt $w0 -and $w2 -eq $w0)) { Write-Host "::error::画面の縮小か自動へ戻す操作が効きません"; $script:failed = $true }
$isCell = New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::DataItem)
$cell = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isCell) | Where-Object { $_.Current.Name -like "*Enterで変更" } | Select-Object -Index 3
if ($cell) {
    $r = $cell.Current.BoundingRectangle
    $at = $A::FromPoint((New-Object System.Windows.Point ($r.X + $r.Width / 2), ($r.Y + $r.Height / 2)))
    Write-Host "click: '$($cell.Current.Name)' $r / at point: '$($at.Current.Name)' pid=$($at.Current.ProcessId) app=$($p.Id) focus='$($A::FocusedElement.Current.Name)'"
    $null = [Win.Mouse]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)); Start-Sleep 1
    [Win.Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 80; [Win.Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep 3; Stop-IfDead "cell"; Shot "91_cell"; Dump "勤務表（セルを選んだ）"
    Write-Host "after click: focus='$($A::FocusedElement.Current.Name)' cursor=$([System.Windows.Forms.Cursor]::Position)"
    if ($A::FocusedElement.Current.Name -ne $cell.Current.Name) {
        # 右の欄が無い幅: セルのそばに編集が開く。続けて Enter を押しても直前の変更が消えないこと。
        [System.Windows.Forms.SendKeys]::SendWait("{ENTER}"); Start-Sleep 2
        Write-Host "FLYOUT|cell after enter='$($cell.Current.Name)' focus='$($A::FocusedElement.Current.Name)'"
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}"); Start-Sleep 1
        $list = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like "必須*▼" } | Select-Object -First 1
        if ($list) { $list.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2; Dump "勤務表（一覧を開いた）"; Write-MonthFit "勤務表（一覧を開いた）" }
        $cell.SetFocus()
    }
    [System.Windows.Forms.SendKeys]::SendWait("{DOWN}"); Start-Sleep 1; [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}"); Start-Sleep 1
    Write-Host "after keys: focus='$($A::FocusedElement.Current.Name)'"
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}"); Start-Sleep 2; Dump "勤務表（キーで選んだ）"
    $null = Invoke-Named "一覧へ"
    if (Invoke-Named "開く") { Stop-IfDead "open button"; Dump "勤務表（開くを押した）" }
}

$script:treeMayBeEmpty = $true
# 道具のヒントや一覧が開いて閉じたあとは部品の一覧が空になることがあるので、マウスの確認はほかの画面を見終えてから行う。
if ((Pick "条件") -and (Pick "③ 適切回数")) {
    Click-Part "id" "GroupRangeLoBox"; Dump "数字を押して選ぶ"; Shot "80_pick"; Click-Part "name" "12"
    Expect "下限" "12" (Text-Of "GroupRangeLoBox")
}
if (Pick "④⑤ ルール") {
    # 選択欄の一覧をマウスで閉じると、画面は動いているのに部品の一覧（UI オートメーション）が空になり、続きを確かめられない。種類だけは一覧を開かずに選ぶ。
    (Find-Part "id" "ConstraintFamilyCombo").SetFocus()
    $isPeriod = New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "期間（毎週・第3週・14-20）"
    for ($i = 0; $i -lt 16 -and -not (Get-MainWindow).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $isPeriod); $i++) { [System.Windows.Forms.SendKeys]::SendWait("{DOWN}"); Start-Sleep -Milliseconds 500 }
    Click-Part "id" "ConstraintField1Box"; Click-Part "name" "柳"
    Click-Part "id" "ConstraintField2Box"; Click-Part "name" "休"; Click-Part "name" "Pｼ"; Click-Part "name" "決定"
    Click-Part "id" "ConstraintField3Box"; Click-Part "name" "14"; Click-Part "name" "20"; Dump "期間を押して選ぶ"; Shot "81_pick"; Click-Part "name" "決定"
    Click-Part "id" "ConstraintField4Box"; Click-Part "name" "2"
    Expect "ルール" "休・Pｼ / 14-20 / 2" ("{0} / {1} / {2}" -f (Text-Of "ConstraintField2Box"), (Text-Of "ConstraintField3Box"), (Text-Of "ConstraintField4Box"))
    Write-Host "MOUSE|グループ|$(Text-Of 'ConstraintField1Box')"
    Click-Part "id" "AddConstraintButton"; Start-Sleep 2; Dump "ルールを足したあと"
    $one = New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, "指定シフト以外の日（期間ごとに各職員○日以上）: 1件"
    function Has-Rule { [bool](Get-MainWindow).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $one) }
    Expect "ルールの追加" "True" (Has-Rule)
    [System.Windows.Forms.SendKeys]::SendWait("^z"); Start-Sleep 2; Expect "Ctrl＋Z で取り消す" "False" (Has-Rule)
    [System.Windows.Forms.SendKeys]::SendWait("^y"); Start-Sleep 2; Expect "Ctrl＋Y でやり直す" "True" (Has-Rule)
    [System.Windows.Forms.SendKeys]::SendWait("^z"); Start-Sleep 2
}

# 作成中の画面（進み具合の更新で落ちない・固まらないこと）。
if (Invoke-Named "▶ 再作成する") {
    $null = Invoke-Named "再作成"   # つくる前の確認のダイアログ
    Start-Sleep 15; Stop-IfDead "running"; Shot "92_running"; Dump "作成中（勤務表）"
    foreach ($page in "今月", "条件", "設定") { $null = Pick $page; Stop-IfDead "running / $page"; Shot "93_running"; Dump "作成中（$page）" }
}
Stop-Process -Id $watch.Id -Force -ErrorAction SilentlyContinue
if (-not $p.HasExited) { Stop-Process -Id $p.Id; $p.WaitForExit() }

# CSV の種類を選ぶ一覧（開くこと・種類がそろっていること）。一覧を閉じたあとは部品の一覧が空になることがあるので、起動し直して最後に見る。
$p = Start-Process $Exe -PassThru; Start-Sleep 15; Stop-IfDead "restart"
$p.Refresh(); $mainHandle = $p.MainWindowHandle; $script:treeMayBeEmpty = $false
$byPid = New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $p.Id
if ((Pick "設定") -and (Pick "データ")) {
    (Find-Part "id" "ExportCsvMenu").GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep 2; Stop-IfDead "ExportCsvMenu"
    $isMenuItem = New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::MenuItem)
    $names = @((Get-MainWindow).FindAll([System.Windows.Automation.TreeScope]::Descendants, $isMenuItem) | ForEach-Object { $_.Current.Name })
    Write-Host "MENU|ExportCsvMenu|$($names -join '、')"
    if ($names.Count -ne 5) { Write-Host "::error::CSV の種類の数が違います"; $script:failed = $true }
}
if (-not $p.HasExited) { Stop-Process -Id $p.Id }
if ($failed) { exit 1 }
