# MAGI ShiftOptimizer — Windows 11 ネイティブ移植（C#/.NET + WinUI 3）

Android版（Kotlin + Jetpack Compose、`ichirocc/magi7ichiro-fork`）の Windows 11 ネイティブ移植。
JVM/Kotlin ランタイムに一切依存しない完全ネイティブな C# アプリを目指す。

移植の根幹決定（grilling で確定・再検討しない）：
- **UI/シェル**：C#/.NET + WinUI 3
- **エンジン**：`v6`/`model`（Kotlin, 22,583行・46ファイル）を C# へ全面手動移植（JVMバックエンドは残さない）

## ソリューション構成

```
windows/
  Magi.sln
  MagiEngine/           プラットフォーム非依存クラスライブラリ（net8.0）。
                         model/v6 の全内容（データモデル・checker/Evaluator/DeltaEvaluator・
                         探索統括・後処理研磨・CSV/JSON I/O・診断）。WinUI/Windows App SDK 参照なし。
  MagiEngine.Tests/      xUnit（net8.0）。ゴールデンフィクスチャ回帰・パリティ三角形テスト。
  MagiApp.WinUI/         WinUI 3 アプリ本体（net8.0-windows10.0.19041.0）。Windows専用ビルド。
  MagiEngine.GoldenGen/  使い捨てのオラクル生成コンソールツール（非配布）。
```

## ビルド・テスト（このリポジトリの開発サンドボックスから可能な範囲）

`MagiEngine`/`MagiEngine.Tests`/`MagiEngine.GoldenGen` はプラットフォーム非依存の `net8.0` で、
Linux 上でもビルド・実行できる（`MagiApp.WinUI` は Windows 専用）：

```bash
cd windows
dotnet build MagiEngine/MagiEngine.csproj
dotnet test MagiEngine.Tests/MagiEngine.Tests.csproj
dotnet run --project MagiEngine.GoldenGen/MagiEngine.GoldenGen.csproj
```

`MagiApp.WinUI` は Windows 11 実機（または `windows-latest` CI ランナー）でのみビルド・起動確認できる
（Windows App SDK の MSBuild ターゲットが Windows 専用のため）。CIは4つのワークフローに分離：
`.github/workflows/windows-engine-check.yml`（Linux, エンジン+テスト）／
`.github/workflows/windows-app-build.yml`（windows-latest, アプリのビルドのみ）／
`.github/workflows/windows-installer.yml`（配布用の setup.exe と MSIX を作る）／
`.github/workflows/windows-ui-shots.yml`（ビルドしたアプリを起動し、画面を撮って部品の位置を記録する）。

## 移植フェーズ

12フェーズに分割して段階的に進める（詳細は移植計画を参照。フェーズ完了ごとに区切りを置く）：

0. ✅ ソリューション雛形・CI・WinUI3足場
1. ✅ `MagiState` データモデル + JSON往復（Android/Web版とのファイル互換を維持する方針）
2. ✅ `Problem`（解決済みビュー）
3. ✅ **パリティ三角形**（`ViolationChecker`/`Evaluator`/`DeltaEvaluator`）＝最重要フェーズ
4. ✅ 初期解生成＋薄い入口
5. ✅ 探索統括（SA→ALNS/RSI/RSI++→Portfolio）＝coroutines→TPL変換の最大リスク
6. ✅ 後処理研磨パス（`V6HotfixPasses.kt` 4,682行、C#では族ごとに複数ファイルへ分割）
7. ✅ `V6FinalPort` 統括・CSV・診断（この時点で MagiEngine は機能的に完結）
8. ✅ WinUI3縦断スライス（フィクスチャ読込→検査→読取専用グリッド表示。DIコンテナで
   `MagiViewModel` を組み立て `MainWindow` へ注入する経路まで Windows CI でビルド実証済み）
9. ✅ UIシェル本体＋ViewModel（4 画面とも移植済み。画面マップは
   [`docs/screen_port_map.md`](docs/screen_port_map.md) を参照＝下調べ資料であり、
   実移植時は必ず元のKotlinソースを直接確認すること）
   - ViewModel層＝**移植完了**。Kotlin原本 `MagiViewModel.kt` の拡張関数86件・コアメンバ関数とも
     すべて対応物あり（`runInBackground`/`applyBgResult` も含め完了。詳細はフェーズ10）。
   - S5「この希望を取り消したら」（2026-09-24、Kotlin cc17c27 同期）: エンジン `WishTrial.cs`、VM `MagiViewModel.WishTrial.cs`
     （試算・鮮度照合・確定 `CancelWishAndRebuild`＝Undo 1 段）、ホームの入口拡大と `ShowWishConflictsAsync` の試算行。仕様は Android の `docs/s5_wish_trial.md`。
   - S6「設定を緩めたら」（2026-09-26、Kotlin claude/merge-wub4fq 058ee56 同日）: エンジン `RelaxTrial.cs`（R1〜R13）・`V6SanityPort.HandPlacedUpperZeroIssue`、
     VM `MagiViewModel.RelaxTrial.cs`（1 手探索が候補なしの後に背景で試算・`CancelRelaxTrial`・確定 `RelaxAndApply`＝上限 0回→1回まで＋手順を Undo 1 段、
     古い試算・再現しない手順は断る）、`NextActionGuide.RelaxTrialTextOf`、ホームの段（希望の段より先）と `ShowRelaxTrialAsync`。仕様は Android の `docs/s6_relax_trial.md`。
   - UI層＝4 画面（今月／勤務表／条件／設定、2026-12-25 までは 5 タブ）すべてに実体あり。勤務表タブはセル編集(タップ→担当可能シフト選択)・
     元に戻す/やり直す・違反ハイライト/希望バッジ・**シフト集計(職員別/日別、Kotlin原本TallyCardの
     最小移植=`RenderStaffTally`/`RenderDayTally`。生カウントは`Schedule`から都度計算・セル枠は
     `CountViolations`/`NeedViolations`で色分け)**まで実装。編集タブは月次条件(希望/日別必要人数の
     一覧・追加・削除)・職員管理(追加/改名/削除、削除確認ダイアログ付き)・年間マスター
     (グループ/シフトの追加/改名/削除に加え、制約(ルール)10族=cons1/cons2/cons3系4/cons41(s)/
     cons42(s)の追加/変更/削除・**スキル区分の追加/改名/削除(`AddSkillGroup`等)・群×シフトの
     担当可否/適切回数マトリクス(`Ws1SetGroupShift`/`Ws1SetGroupApt`/`Ws1ResetGroupApt`、
     `EditView.xaml.cs`の`BuildGroupShiftMatrix`)・上限人数(2パターン目)の使用可否(`Ws1SetUse2`)**
     まで実装。種類ごとに入力欄の構成が異なる=`EditView.xaml.cs` の`ConstraintFamilyMetas` 参照。
     職員管理では職員ごとのスキル区分割当(`SetStaffSkill`)も追加/改名アクションに続けて書く。分析タブは診断一覧＋「直し方を探す」＋**違反の場所**
     （セル単位の違反=`UiState.ViolationCells`に載る族のみ。タップで勤務表タブへ切替＋該当セルへ
     スクロール＋約2.5秒ハイライト=`MainWindow.JumpToCell`/`ScheduleView.FocusCell`）。設定タブは
     最適化設定＋データ入出力(JSON開く/保存・CSV取込/書出)。デザイントークン（ブランド色）も
     `Styles/MagiTheme.xaml` へ移植済み（余白・角丸・文字の決まりは 2026-09-02 に移植）。
     週送り・氏名の検索・違反の種類の絞り込み・凡例の折りたたみは、その後の便で入れた（下の記録）。
     未対応（意図的にスコープ外）：ItemsRepeaterベース化・covU/covO/c41系(日単位)や
     low/high/apt/c2(職員単位)の違反箇所ジャンプ（単一セルを指さないため対象外、上記「違反の場所」参照）。
   - **色設定UI＋データ入出力のエラーハンドリング（2026-09-02）**: 設定タブに「表示色」節を追加
     （`SettingsView.RenderShiftColors`/`RenderViolationColors`）。シフト記号の表示色（`ShiftColorList()`/
     `SetShiftColor`/`ResetShiftColor`）・違反の基準色2種（必須/要調整、`SetViolationColor`/
     `SetViolationSoftColor`）・族別の個別色（19族、`SetViolationFamilyColor`）を、簡易カラーピッカー
     （既存7色パレット`MagiAccent.All`のスウォッチ＋16進テキスト入力の2択、フライアウト）で編集できる。
     **これらのViewModel APIは元々実装済みだったが、勤務表グリッド（`ScheduleView`）側が一切参照して
     おらず、設定を変えても見た目が変わらない「配線されていない箱」だった**——同じタイミングで
     `ScheduleView.ResolveVioBrush`（新設、`ColorHex`経由でシフト背景色/違反枠色を実際に解決）を配線し、
     セル背景（シフト色）・違反枠（族別→基準色→既定色の優先順位、Kotlin原本`resolvedVioColor`と同じ順）
     の両方に反映されるようにした（メイングリッド・シフト集計の両方が共有）。データ入出力の4ハンドラ
     （`OnOpenDataClick`等）は`FileOpenPicker`/`FileIO`の例外を素通りさせ`async void`ハンドラの
     未処理例外でアプリごとクラッシュしうる欠陥があったため、try/catchで`NotifySave`/`NotifyOpenFailure`
     （既存API・呼び出し口が無かった）へ受け止めるよう修正。
   - **群×シフトのcanDo/適切回数マトリクス＋スキル区分CRUD（2026-09-02）**: 「実装済みViewModel APIの
     呼び出し口を全数点検する」作業で発見した、色設定と同種の「配線されていない箱」——
     `Ws1SetGroupShift`/`Ws1SetGroupApt`/`Ws1ResetGroupApt`/`Ws1SetUse2`と`SkillGroups`/
     `AddSkillGroup`/`EditSkillGroup`/`RemoveSkillGroup`/`SetStaffSkill`はいずれもフェーズ9で
     移植・テスト済みだったが、この画面から一度も呼ばれていなかった。**群がどのシフトを担当できるか
     (canDo)を設定する手段がこれしか無く**、新規データでは誰も何のシフトも担当できないまま
     何も割り当てられない状態だった。年間マスターに、群(行)×シフト(列)のチェックボックス(canDo)＋
     テキスト欄(適切回数目標)のマトリクス（`EditView.BuildGroupShiftMatrix`、群/シフト数が変わらない
     限り既存コントロールを使い回してフォーカスを保つ）と、スキル区分の追加/改名/削除、上限人数
     (2パターン目)使用トグルを追加。職員管理にはスキル区分の割当欄(`StaffSkillCombo`)を追加
     （`Ws1AddStaff`/`Ws1EditStaff`自体はSkillIdxを受け取らないAPIのため、追加・改名の直後に
     `SetStaffSkill`を続けて呼ぶ）。
   - **ホーム3機能＋希望一括操作＋即時保存の配線（2026-09-02）**: 同じ全数点検の続き。
     `GenerateSmartInitial`（初期解生成・賢い版）/`RunSoftPolish`（仕上げ最適化のみ・破壊なし）/
     `ApplyAlternative`（Portfolio探索の「他の案」適用、`Ui.Alternatives`が0件のときは節を隠す）を
     ホームタブへボタン3つで追加。`ApplyWishes`/`ClearAllWishes`（登録済み希望の一括反映/一括削除）を
     月次条件へ追加（担当外の希望が混じる場合は「含めて反映/除いて反映/キャンセル」の3択ダイアログ）。
     **`SaveNow`（デバウンス無し即時同期保存、`MagiViewModel.SaveNow`のKDoc「autoSaveの1200msデバウンス
     中にプロセスが破棄されても編集が失われないための保険」）がどこからも呼ばれておらず、直近の編集から
     1200ms以内にウィンドウを閉じると自動保存に間に合わず編集が消えうる欠陥**を発見・修正——
     `MainWindow.OnAppWindowClosing`の実行中でない通常終了経路で必ず呼ぶ。`RestorePreviousData`
     （「データを開く」直前の状態へ戻す）も設定タブへボタンを追加（`Ui.PrevBackupAvailable`が
     falseの間はボタンごと隠す）。
   - **CIビルド失敗の修正＋種類別CSV/ログ書出/新規作成の配線（2026-09-02）**: 直前2コミット
     （色設定UI・群×シフトマトリクス）がいずれもWindows CIでビルド失敗していた
     （`ScheduleView.xaml.cs`が素の`Color`型=`Windows.UI.Color`を使うのに`using Windows.UI;`が
     無くCS0246。このサンドボックスはWindows専用プロジェクトをビルドできずCIでしか検出できない
     既知の制約で、2回連続で見落とした）。`using`を1行追加して解消・CI緑化を確認。続けて同じ
     全数点検の最後のまとまり: 種類別CSV（`ImportStaffCsv`/`ExportStaffCsv`・`ImportWishesCsv`/
     `ExportWishesCsv`・`ImportConstraintsCsv`/`ExportConstraintsCsv`、氏名一致で既存データへ
     追加/更新）・名簿CSVの新規取込（`ImportRosterAs`、「勤務表として/希望として」をダイアログで
     選べる——`ImportCsvSmart`には無い選択肢）・操作ログ書出（`ExportLogs`/`ExportLogsJson`）・
     新規作成（`InitBlankState`、最小構成から作り直す。`Load()`経路のため現在のデータは
     `RestorePreviousData`で復元可能）を設定タブへ配線。
   - **禁止の並び診断＋回数固定の緩和ボタンを分析タブへ配線（2026-09-02）**: `RelaxStaffRangePin`
     （「回数の固定で止まった手」一覧に「±1 緩める」ボタンを追加）と、これまで画面が一度も
     読んでいなかった`UiState.ForbiddenDiag`（禁止の並び(c3n)が「このデータ・希望のままでは
     崩せない」と判定した箇所）＋`RelaxForbiddenRule`（新設の「禁止の並びで止まっている箇所」節、
     崩せないと判定された行だけに「緩める（削除）」ボタン）を配線。前者は診断だけ見えて直す手段が
     無く、後者は診断結果自体が全く表示されていなかった。
   - **個人別の回数（下限/上限）編集UIを職員管理へ配線（2026-09-02）**: `SetStaffRange`/
     `RemoveStaffRange`（フェーズ9で移植・テスト済み）は、色設定・群×シフトマトリクスと同じ
     「実装済みだが呼び出し口が無い箱」の中でも特に基本的な欠落だった——個々の職員の回数上下限を
     設定する手段がアプリのどこにも無かった（`RelaxStaffRangePin`の±1調整は既存値の微調整のみで
     新規設定はできない）。職員管理の「対象の職員」選択を共有し、`StaffCountRules`（個人別レンジと
     適切回数(apt)の実効目標を統合したビュー）から一覧表示＋シフト選択＋下限/上限入力で設定できる。
   - **グループ単位の回数（一括設定）を年間マスターへ配線（2026-09-02）**: `GroupRangeSummary`/
     `SetGroupRange`/`ClearGroupRange`（フェーズ9で移植・テスト済み）も未配線だった。個人別
     （`SetStaffRange`）は1人ずつしか設定できないのに対し、こちらはグループ全員へ一括で下限/上限を
     書く（既に個人別で設定済みの職員はスキップ・保持）＋下限=上限のときは同じシフトの適切回数(apt)
     も同時に設定する——Kotlin原本コメントの言う「Excelのws1 C→ws5展開を1操作で再現」。
   - **見直し候補メモ＋人員不足の代用候補フライアウトを配線、未配線APIの全数点検を完了（2026-09-02）**:
     `AddReviewMemo`/`RemoveReviewMemo`（セッション内のみ・state非保存の軽量メモ）を年間マスター先頭に
     一覧＋手動追加欄で追加、加えて勤務表タブのセル編集フライアウトに「この違反を見直し候補にする」
     項目（違反セルのみ表示）を新設——追加口が無ければ一覧だけあっても意味が無いため両方必要だった。
     `ShortageFixCandidates`（担当可能・希望固定でない・禁止連続にならない・抜けても穴が空かない
     「動かせる人」だけを返す候補探索）も未配線だったため、シフト集計(日別)の人員不足(covU)セルを
     ボタン化しタップで候補フライアウト→選択でワンタップ割当を配線（`AddTallyCell`に`onClick`を追加）。
     `GroupKigouList`/`SkillGroupKigouList`（既存記号の一覧）は年間マスターのグループ/スキル区分
     追加ヒント文に「使用中の記号」として追加——記号衝突を`SymbolTaken`の事後エラーでなく事前に防ぐ。
     残り2件（`AllowedShiftsForGroup`＝群×シフトのcanDoマトリクスと数学的に同じ結果を返す・
     `GroupMemberCount`＝既に配線済みの`Ws1GroupMemberCount`と実装が完全に同一）は精査の結果、
     既存UIと重複するため新規UIを追加しないと判断した（コード自体は削除せず温存）。これで
     この移植のViewModel公開APIは全数、意味のあるUI導線を持つか、その理由が明記された状態になった。
   - **[訂正] 上記「全数点検を完了」は誤りだった＋未配線API9件を追加配線（2026-09-02）**:
     公開メソッド名を再抽出してWinUI呼び出し箇所と再度突き合わせたところ、`SetWishesForDays`/
     `ClearWishesForDays`（希望シフトのカレンダー複数選択）・`ShiftMonth`（前月/次月ボタン）・
     `Ws1ResizeDays`（期間日数の直接変更）・`RefreshCheck`（「問題がないか調べる」単独ボタン）・
     `EditBlockedNow`（セル編集ガードの無言Running判定を置換）・`ClearMessage`（シェル共通の
     `InfoBar`通知バーを新設）・`Notify`（CSV/ログ書出しで対象が無い時の警告）・`ShiftKigouList`
     （制約編集のシフト記号欄を自由入力→選択式コンボボックスへ）・`AptBalances`（適切回数マトリクス
     直下への入力その場警告）・`SetCells`（「まとめて割当」ダイアログ、Kotlin原本の
     `AssignBulkSheet`と同じフィルタ式選択＝ドラッグ不可制約に整合）が未配線のまま残っていた。
     いずれもKotlin原本のUIと突き合わせ、実在するギャップのみ対応（`SetMonth`/`SetShiftNeed`は
     内部ヘルパーまたは既存導線で充足、`SetNativeAccel`/`SetNativeParity`はこの移植にネイティブ層が
     存在しないため意図的に無効のまま維持、`EnvironmentLine`は`ExportLogs`経由で既に使用済み、と
     判断した理由を明記）。あわせて`MagiTheme.xaml`の余白/角丸/タイポグラフィスケール（Kotlin原本の
     `MagiTokens.kt`/`MainActivity.kt`のスケールを1:1移植）も追加——**トークン定義のみで、各Viewの
     ハードコード値(Thickness/CornerRadius/FontSizeが計60箇所超)からの置換は未着手のまま残っている**（この時点。すぐ後の便で適用した＝下の記録）
     （次の全数点検で拾うべき既知の残課題として明記）。実装の教訓: 「全数点検を完了」と明言した
     直後でも、コードは変わり続けるため定期的な再走査が要る＝一度の宣言を恒久の事実として扱わない。
   - **MagiThemeトークンをThickness/CornerRadiusへ適用（2026-09-02）**: 上記の残課題のうち
     Thickness/CornerRadius（計35箇所）を対象に、EditView/ScheduleView/SettingsView.xaml.csを
     並列で精査。**トークン値と厳密一致する8箇所のみ`Application.Current.Resources["MagiSpacingXX"]`へ
     置換**（見た目は不変）し、残り27箇所（密な勤務表グリッドのセル余白6,4/罫線1dp/違反枠2-3dp/
     角丸0など、7段階スケール(4/8/12/16/20)に一致しない意図的な微調整値）は**据え置き＋その場に
     理由コメントを追加**——数値を無理にトークンへ寄せてグリッドの見た目を変えることより、
     デザインシステムに素直に繋がる箇所だけ繋ぐことを優先した。FontSize（31箇所）は`Style`
     オブジェクト全体の割当が絡み判断がより難しいため今回は対象外のまま（次の残課題）。
   - **MagiThemeのTypography(FontSize)トークンを各Viewへ適用（2026-09-02）**: 上記の残課題を消化。
     全View（EditView/ScheduleView/SettingsView/HomeView/AnalysisView/MainWindow.xaml.cs、計39箇所）の
     `FontSize`をMagiTheme.xamlのタイポスケール（`MagiBodySmallTextStyle`等11種、最小14pt〜）と
     突き合わせた結果、**実際の値は10/11/12/13/14の5種類しかなく、厳密一致するのはMainWindow.xaml.cs
     の未使用タブ向けプレースホルダ1箇所（`FontSize=14`・FontWeight未指定→`MagiBodySmallTextStyle`
     =14/Normal と完全一致）だけ**だった。この1箇所のみ`Style = (Style)Application.Current
     .Resources["MagiBodySmallTextStyle"]`へ置換し（実質未到達コードのため影響ゼロ）、残り38箇所は
     2種類の理由で意図的に据え置いた（各ファイルの最初の該当箇所に理由コメントを追加）:
     - **型として不可能**（Button/TextBoxのFontSizeが約15箇所）: トークンは`TargetType="TextBlock"`の
       `Style`のため、`Button.Style`/`TextBox.Style`へ代入すると型不一致で実行時例外になる。
     - **値が一致しない**（TextBlockのFontSize=10/11/12/13が約23箇所）: このアプリの一覧行・
       密グリッド・ダイアログ本文はスケール最小値(14)より小さい値を使っており、Thickness/
       CornerRadiusパスと同じ理由（無理に14へ引き上げると一覧行が全画面で目に見えて大きくなる）で
       据え置いた。**タイポグラフィスケールは元々「読み物用の大きい文字」向けで、この移植の密な
       業務UIとは前提が異なる**ことが今回の調査で判明した（Thickness/CornerRadiusより一致率が低い）。
     これで「デザイントークン全面移植」の残課題（Thickness/CornerRadius/FontSize）はすべて着手・
     判断済み。据え置いた箇所は全てその場に理由コメントがあり、無言のハードコードは残っていない。
   - **群×シフトの担当可否を2次元マトリックスへ再設計（2026-09-02, ユーザー提示案・Android と同時対応）**:
     旧: チェックボックス＋適切回数の数字欄を同じセルに重ねた表で、担当可否だけを一目で見比べられなかった。
     新: 行=群・列=シフトの✓/—マトリクス。**左列（群名）は横スクロールの外に固定**（`GroupShiftNameColumn`、
     行高44で右側と揃える）、右側（シフト名ヘッダ＋セル）だけ横スクロール。**セルは全面がタップ標的**の
     Button（44×44、ON=主色地＋白✓ / OFF=薄い地＋—。色だけに依存しない）。**行ヘッダ（群名）タップで
     その群の全シフトを一括、列ヘッダ（シフト名）タップでそのシフトを全群へ一括**（1つでもOFFがあれば全ON、
     全ONなら全OFF）。適切回数は別マトリクス（`GroupAptMatrixHost`）へ分離（Android の③回数分離と同じ構成）。
     エンジン: `Ws1Ops.SetGroupShiftRow/SetGroupShiftColumn`（Kotlin 原本と同値）を追加。**行OFFでも「休」は
     残し、休の列はOFFにできない**（担当可能シフトが無い群を作ると validate が拒否し職員が行ごと groupViol に
     なるため＝3.418.0/3.442.0 と同じ理由。列OFFの拒否は VM が `Notify` で案内）。テスト2件追加（`Ws1OpsTest`）。
   - **並行処理・決定性バグの監査（2026-08-28実施分）を再検証＋横断スイープ（2026-09-02）**:
     過去の監査で見つかった3件（`V6NativeOptimizer.Portfolio.cs`のCancellationToken未観測は監査当日中に
     既に修正済みと確認・対応不要／`SaOptimizer.Run`の`Task.WhenAll`が兄弟ワーカーの障害時に
     フェイルファストしない／`ViolationChecker.cs`の`CountViolations`等6種のマップがKotlin原本の
     `LinkedHashMap`と異なりC#の`Dictionary`で列挙順が契約上保証されない）を最新コードで再検証し、
     後の2件が依然として存在することを確認して修正（前者は`CancellationTokenSource`の連結で兄弟を
     フェイルファスト化、後者は新設の`InsertionOrderDictionary<TKey,TValue>`で挿入順を保証）。
     同種のバグを他領域へも横断的に探索し、`MagiViewModel.Diagnostics.cs`の`AnalyzeParallelAsync`
     （5つの診断`Task.Run`が未観測例外を起こしうる）と、CSV取込・違反詳細ログの「未知の記号/職員別
     集計」が同型の列挙順問題を抱えていたことを新規発見・修正。いずれもkeep-best判定が最終採否を
     担うため無効な解には至らない（`IsBetter`ゲート）＝並行処理のフェイルファスト化と列挙順の
     決定性のみの改善で、スコアリング・重みロジックは不変。
   - **OneDrive対応（2026-09-01, ユーザー確認）**: データ入出力(`SettingsView`)は
     `FileOpenPicker`/`FileSavePicker`（実ファイルパスを指す `StorageFile`）経由で読み書きするため、
     OneDrive同期フォルダ内のファイルも特別な対応なしにそのまま開く/保存できる（クラウドのみの
     プレースホルダーファイルも、ピッカー選択時にシェルが自動的に実体化する。アンパッケージ
     Win32アプリなので `CachedFileManager.CompleteUpdatesAsync` 等のブローカー越し更新通知も不要）。
     追加実装は無し（既定保存先の変更・自動保存のOneDrive化・Graph API直接連携は明示的に不要と確認済み）。
   - **残画面の ralph-loop（2026-09-05〜06, 完了）**: `docs/phase9/queue.md` の 24 行を 1 周 1 行で移植。結果＝**済 24／済(既存) 0／保留 0／対象外 0**、
     CI（`windows-app-build.yml`）は全行緑。仕様は `docs/phase9/specs/1.md`〜`24.md`、判断は `docs/phase9/blockers.md`（判断待ち 0・保留 0・
     気づき 6 件＝#2 処方箋の暫定導線、#5 空状態とフィクスチャ自動読込、#9 日別不足 ▼N、#17 重み表の実在（#22 で解消）、#18 族名 c1 の
     Android とのずれ、#23 ホーム大ボタンと下部バーの作成導線の重複）。主な追加: ホーム（被覆・次の一手・スマートアクション・進捗・副操縦・空状態）、
     勤務表（週ナビ・違反フィルタ・検索・祝日色・不足サマリー・集計詳細）、編集（職員×シフト回数マトリクス・必要人数/希望のカレンダー一括・
     月次チェックリスト・実働チェック・制約ヘルプ）、分析（要確認トリアージ `AnalysisTriage`・設定の見直し・C1 頭打ち／回数固定の影響）、
     設定（36 色ピッカー・重み表）、シェル（状態バッジ・下部コマンドバー）、ホームの「なおし方を見る」。
     VM 追加は各行のテストつき（MagiApp.ViewModels.Tests 416 緑）。
10. ✅ 背景実行（**完了**。Android の WorkManager に直接対応する Windows デスクトップの機構は
    無いため、`OptimizationRepository` が元々プロセス内 pub/sub として設計されていた点を活かし、
    同一プロセス内の `Task` として実装した——設計判断の詳細は
    `MagiApp.ViewModels/MagiViewModel.Background.cs` のクラスKDoc参照。ウィンドウを閉じてもプロセスを
    生かし続けるか（トレイ常駐等）は「生かし続けない・その代わり実行中は閉じる前に確認する」で
    決着（`MainWindow.OnAppWindowClosing` 参照。トレイアイコンはWin32相互運用か追加パッケージが
    要り、このサンドボックスでは実機検証できないリスクを避けた）。**2026-09-01、ユーザーが
    「Windows11版はトレイ常駐不要・ウィンドウを閉じてもプロセスを生かし続ける必要は無い」と
    明示的に再確認**＝上記の決着どおりで確定（再提案しない）。
    **kill耐性は撤去済み（2026-09-01, ユーザー明示判断「クラッシュからの復旧はそこまで重視しない」）**:
    当初は `RunFiles`（背景実行専用の共有ファイル4種＝入力・完了結果・8秒ごとの途中最良スナップショット・
    所有権マーカー）と実行中マーカー（`magi_run_marker.json`）で、プロセスがkillされても次回起動時に
    「前回の計算は中断されました」バナーから再開できる仕組みを実装していたが、全撤去した
    （`Work/RunFiles.cs`・`MagiViewModel.RunMarker.cs`・`UiState.InterruptedRun`/`InterruptedInfo`・
    `DismissInterrupted()` を削除、`MagiViewModel.RunMarker.cs`→`MagiViewModel.Restore.cs` へ縮小
    改名）。背景実行(`RunInBackground`)はディスクI/Oを一切行わない純粋なインメモリ処理になり、前景実行
    (`RunV6FullOptimize`)と同型になった。**残したもの**（クラッシュ復旧とは別の、通常運用のUX）:
    自動保存(`magi_autosave.json`)からの起動時復元（編集のたびに継続保存され、次回起動時に前回の続きを
    開く。クラッシュの有無に関係なく毎回使う）と、「データを開く」直前の退避(`PrevBackupAvailable`)。
    詳細・撤去理由は `MagiViewModel.Background.cs`/`MagiViewModel.Restore.cs` のクラスKDoc参照。
    自動保存等が使う原子置換（一時ファイル→rename）は書込のごく短いウィンドウ中にkillされると
    `*.tmp` を迷子で残し得るため、起動のたびに `DataDir` 直下の迷子 `*.tmp` を無条件で片付ける
    （`CleanupStrayTempFiles`。ディスク容量を脅かす量にはならないが放置しない、というだけの軽微な保険）。
11. ✅ パッケージング/配布（1.0.6 まで公開済み。`windows-installer.yml` が Inno Setup で
    per-user の `setup.exe` を、msbuild で MSIX をそれぞれ生成し Artifacts へ保存する所まで
    実装済み。Authenticode 署名も Secrets 設定時のみ有効化される形で入っている。
    アイコン/ブランディングは `MagiApp.WinUI/Assets/`（Kotlin原本のlauncher iconの意匠を
    現行ブランド配色へ揃えて再構成）に用意済み。**残るのは実機での新規インストール確認のみ**
    （このサンドボックスでは Windows 実機/実インストールの検証ができないため未実施）。

## 変更規律（HF77 を移植作業自体にも適用）

移植中に見つけた「それっぽくない」数値・閾値・重みを、翻訳の都合で勝手に補正しない。
逐語的に移し、凍結したゴールデンフィクスチャの期待値で正しさを判定する。

## Windows 11 での入れ方・起動しないとき（2026-09-04）

### 更新（次の版から）

アプリを開いたとき、新しい版があれば上に知らせが出る。「更新して開き直す」を押すと入れ替わる。設定の「アプリの更新」でも調べられる。

### 入れ方（証明書不要・管理者不要。SHA-256 を照合してから起動する）

[Releases](https://github.com/ichirocc/-MAGI_PC/releases/latest) の本文にある **SHA-256** を控え、PowerShell（スタートで「powershell」）に
次を貼り付けて `<SHA-256>` を置き換えて Enter。ハッシュが一致したときだけインストーラのウィザードが開く（不一致なら止まる）。
Release 本文にはバージョン固定 URL つきの同じ 1 行が SHA-256 込みで載っているので、そちらを貼るのが早い。

```powershell
$expected="<SHA-256>"; $f="$env:TEMP\MagiShiftOptimizer-Setup.exe"; curl.exe -L -o $f https://github.com/ichirocc/-MAGI_PC/releases/latest/download/MagiShiftOptimizer-Setup-x64.exe; if ((Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) { throw "SHA-256 mismatch" }; Unblock-File $f -ErrorAction SilentlyContinue; & $f
```

`Unblock-File` は SmartScreen の印を外す＝ダウンロード物を無条件に信用する操作なので、**照合の後**にだけ行う（コード署名は未導入。
`installer/sign-files.ps1` は証明書がある場合の手順）。公開済みバージョンの実体は差し替えない（同じタグを別コミットから再実行すると
Actions が失敗する）。

なぜ警告が出ないか: SmartScreen は「インターネットから来た印（Mark of the Web＝`Zone.Identifier` 代替ストリーム）」が
付いたファイルを**起動した瞬間**に評価する。ブラウザや Explorer の zip 展開はこの印を付けるが、`curl.exe`（Windows 10 1803
以降に同梱）は付けない。念のため `Unblock-File` で外してから起動するので、SmartScreen の評価自体が走らない。
インストーラが書き出すファイルにも印は付かないので、以後の起動でも出ない。インストールは per-user
（`%LOCALAPPDATA%\Programs\MAGI ShiftOptimizer`）で UAC 昇格なし。無人インストールは末尾を `& $f /VERYSILENT` にする。

`releases/latest/download/...` はタグ `win-vX.Y.Z` を push したときに Actions「Windows Installer」が作る GitHub Release の
固定名添付を指す（常に最新版）。更新の出し方は [`installer/README.md`](./installer/README.md)。

### ブラウザや Actions の Artifacts から落とした場合

- zip を展開する**前**に、zip を右クリック→「プロパティ」→ 下の「ブロックの解除」にチェック→ OK（または
  `Unblock-File .\magi-windows-setup-exe.zip`）。展開後の setup.exe に印が継承されないので SmartScreen は出ない。
- 先に展開してしまった／setup.exe を直接落とした場合は、SmartScreen の「Windows によって PC が保護されました」で
  **「詳細情報」→「実行」**。または setup.exe を右クリック→プロパティ→「ブロックの解除」でも同じ。
- MSIX（`magi-windows-msix`）は署名用 Secrets を入れていない限り未署名で、Windows は「証明書」「セキュリティ」を理由に
  インストールを拒否する＝通常は使わない。

### 「スマート アプリ コントロールによってブロックされました」と出る場合

Windows 11 をクリーンインストールした PC は「スマート アプリ コントロール（SAC）」が有効（または評価モード）のことがあり、
CA 発行の証明書で署名されていないアプリを**例外なく**止める（「詳細情報→実行」の逃げ道が無い）。証明書を買わない前提では
SAC を切るしかない: Windows セキュリティ →「アプリとブラウザー コントロール」→「スマート アプリ コントロールの設定」→
**オフ**。一度オフにすると Windows を再インストールするまで再有効化できない（Microsoft の仕様）。

### 証明書で何が変わるか（早見表）

| 手段 | SmartScreen | SAC | MSIX のダブルクリック | 費用 |
|---|---|---|---|---|
| MotW を付けない／外す（上の1行・ブロックの解除） | **出ない** | 効かない | ― | 0 |
| 自己署名証明書で署名 | 消えない（「不明な発行元」のまま） | 効かない | ○（配布先で1回、管理者で信頼が必要） | 0 |
| CA 発行のコード署名証明書（OV） | 評価が貯まるまで出る | ○ | ○ | 年数万円 |
| EV 証明書／Azure Trusted Signing | ほぼ出ない | ○ | ○ | EV は高額、Trusted Signing は月額少額（個人利用の本人確認と提供地域は要確認） |
| SignPath Foundation | OV 相当 | ○ | ○ | OSS 公開リポジトリなら無料（審査あり） |

証明書を入手したら Secrets（`WINDOWS_CERTIFICATE_BASE64` / `WINDOWS_CERTIFICATE_PASSWORD`）に登録するだけで、
既存のワークフローが中身の exe と setup.exe を二重署名する（[`installer/README.md`](./installer/README.md)）。

### 起動しても画面が出ないとき

`%LOCALAPPDATA%\Magi\startup_error.log` を見る（起動時に必ず1行書く。失敗時は例外と原因の要約を MessageBox でも表示する）。
2026-09-04 以前の setup.exe は publish に `resources.pri` と VC++ ランタイム（vcruntime140/vcruntime140_1/msvcp140）が
入っておらず、この症状で無言終了していた。同日以降に生成した setup.exe（run 33899674768 以降）を入れ直すこと。

## レビュー対応の記録
- 2026-12-29（アプリの更新、計算は不変）: 利用者「自動バージョンアップ機能を追加する。」。インストーラで入れたアプリは、開いたときに GitHub Releases の最新の版の番号を調べ、新しければ上に知らせを出す。「更新して開き直す」を押すと、インストーラを `%LOCALAPPDATA%\Magi\updates` へ落とし、SHA-256（GitHub が添付ごとに返す `digest`）と大きさを照合してから、保存して閉じ、入れ替えて開き直す（`AppUpdate`・`MainWindow.Update.cs`、`installer/MagiApp.iss` の `/RELAUNCH=1`）。押すまで何も入れ替えない。
  - 作成中・入力の画面が開いている間・自動保存に失敗している間は、閉じない。調べるのは設定の「アプリの更新」で切れる。送るのは版の問い合わせだけで、勤務表のデータは送らない（＝初めてアプリ自身が通信する。`docs/ux_test_checklist.md` F7・J3）。
  - exe の版は `windows-installer.yml` が `MagiVersion` で入れる。それ以外のビルド（開発用・MSIX・ui-shots）は 0.0.0 のままで、調べない。1.0.8 までのアプリにはこの機能が無いので、次の版だけは手で入れる。
  - 照合の値もファイルも同じ GitHub から来るので、守れるのは壊れたダウンロードと途中の差し替えまで。公開元が乗っ取られた場合を防ぐには署名が要る（証明書は未導入）。
  - 確認: `tools/check-update-install.ps1`（`windows-installer.yml` が毎回、同じ呼び方で入れ替えと開き直しを見る。`version` に公開済みより古い番号を渡して手で動かすと、アプリのボタンを押して最新版になるまで見る。0.9.0 → 1.0.8 で 6 秒）。
- 2026-12-28（カクカクする所を測って軽くした、見た目と計算は不変）: 利用者「カクカクする」、場所は PC の勤務表・画面の切り替えと「今月」・作成中の 3 つ。Windows の検査機（4 コア）で、30 人・31 日の盤面を実際に操作し、33 ミリ秒を超えたコマを数えた（直す前は 2 回測定）。
  - **画面の切り替え**: 画面を外して入れ直していたので、戻るたびに部品を全部並べ直していた。外さずに隠す（`ITabView.SetShown`。隠れている間は状態の購読を止める）。勤務表へ戻るときの最も長い止まり 514〜726 → 107〜219 ミリ秒。まだ開いていない画面は、起動のあと手の空いたときに作っておく（条件を初めて開くとき 247〜261 → 61〜79 ミリ秒）。
  - **勤務表の送り**: `StackLayout` は見えた分だけマスを作るので、送るたびに作っては捨てていた。表は 31 行 × 32 列までなので全部作ったままにする（`StackAllLayout`）。上下 15 段ずつ送る間の遅いコマの合計 1,838 → 0 ミリ秒。初めて開くときは 1 コマに 3 行ずつ足す（最も長い止まり 1,181〜1,247 → 432 ミリ秒。遅いコマの合計は 2,796〜2,877 → 2,389 ミリ秒）。マスの印の部品 8 個は、出すマスにだけ作る（`x:Load`）。
  - **作成中**: 経過時間が変わるたびに 930 マスを計算し直していたのをやめた。上の帯は状態の変化をまとめて 1 回だけ描く。画面のスレッドの優先度を 1 段上げた。作成中の送りの遅いコマの合計 2,603 → 245 ミリ秒。
  - **残り**: 作成中に画面を切り替えると、100 ミリ秒を超えるコマが 6 秒ほどの間に 11 回残る（計算が全部のコアを使う間）。条件の項目を初めて開くとき、最も長い止まりは 278 ミリ秒で、直す前（266〜303）と変わらない。検査機は画像処理の装置を持たないので、実機の数字とは違う。
- 2026-12-28（画面の画像を見て直した 4 つ、計算は不変）: 利用者「パソコン版の画面キャプチャをして私に教えてください。」。Windows の検査機で撮った画像で見つけた。(1) 起動した直後だけ、左の「今月」の字と印が緑の地に沈んで読めなかった（一覧の行の選択がまだ立たないうちに色を決めていた。起動直後の白い字を `ui-shots.ps1` が毎回数える）。(2) 人員不足が 2 種類以上の日の印「Cｱ▼+1」の両端が切れていた＝その日の印だけ、幅に入るまで縮める（「+1」を次の行へ送る形は、低い画面で問題一覧を開くと職員の行が 1 つも見えなくなったので採らない）。(3) 条件の左の項目名「日別の必要人数（例外38件）」の最後が切れていた＝一覧を 24 広げた。(4) 下書きをつくっただけで「作成が終わりました」「自動作成済み」と出ていた＝下書きの間は出さず、今月の流れは「つくる：下書きまで」に留める（Android は従来のまま）。
  - 続けて、利用者「制約の登録画面などは？」。「登録済みのルール」が種類ごとの件数だけで、何が入っているかは右の選択欄を開かないと見えなかった。1 件ずつ並べ、押すと右の欄に入ってそのまま変更・削除できるようにした（まだ入れていない種類は 1 行にまとめる）。
- 2026-12-28（Android 3.727.189、同期の対象外・アプリは不変）: 利用者「C#版にも3.727.189を同期する」。端末内 AI の聞き返しに声で答えられる機能（`AiAnswer`、[magi7ichiro-fork #600](https://github.com/ichirocc/magi7ichiro-fork/pull/600)）と、CP-SAT を測る道具の重みの直しで、Windows 版には言葉の入口（端末内 AI・音声）も CP-SAT も無く、移す先が無い。採点・重み・判定・保存の形は Android でも変わっていない。C++ の照合の検査の写しと、`docs/business-logic.md`・`docs/data-models.md` は Android と同じ中身であることを確かめた。
- 2026-12-27（「今月」の下半分・「条件」・「設定」の作り直しを減らす、見た目と計算は不変）: [Issue 83](https://github.com/ichirocc/-MAGI_PC/issues/83)。この 3 画面は、状態が 1 つ変わるたびに一覧・カレンダー・表を空にして作り直していた。`PanelCache.Refill` が、中身を決める値（文字・色・押せるか・押したときに使う値）を前回と比べ、違うときだけ空にして詰め直す。比べる文字列は `PanelSignature`（JSON。レコードの `==` は中のリストを参照で比べ、名前つきタプルは既定の JSON では消えるため、テストで固定）。ちらつきの減り方は本物の PC では未確認。
- 2026-12-27（300 秒の「おまかせ」の作り方、Android 3.727.188 と同じ。採点・重みは不変）: `MultiStart` は、探索の段が 4 秒良くならなければ次の段へ進み（`PhaseStall`）、空いた時間で回数を足し、2 回目からはそれまでの一番良い表の 15% のマスを崩した表から始める。C# の 30 組で 21 勝 9 敗・平均 −1.7%（p=0.02）、Android の 240 組で 131 勝 108 敗・平均 −0.7%（p=0.04）、必須は同じ。Android で改善が確かめられたのは golden だけ（−3.5%、ほかの 4 件は合わせて −0.02%）。作り方の名前は「何回かつくって選ぶ」。未確認: 実際の PC、300 秒以外の時間。記録と道具は `windows/docs/measure/stall-kick-300-2026-12-27/`、くわしくは Android の `docs/stall_escape.md` §5.9。
- 2026-12-27（文書だけ、アプリは不変）: 業務ルールとデータ項目の写し（`docs/business-logic.md`・`docs/data-models.md`）を Android にそろえた（[magi7ichiro-fork Issue 585](https://github.com/ichirocc/magi7ichiro-fork/issues/585)）。もう無い部品とスイッチの説明を外し、画面の状態の一覧（Android の `UiState`）を 149 項目に直した。前の月の終わりから続く並びを見る案は、利用者が「作らない」と決めた（2026-12-27）。
- 2026-12-26（測定だけ、アプリは不変）: 「3 回つくって選ぶ」（`MultiStart`、下の 2026-12-25）を C# で測った（[Issue 82](https://github.com/ichirocc/-MAGI_PC/issues/82)）。300 秒・30 組で 17 勝 13 敗、平均 −0.9%、p=0.46、必須は同じ＝Android の改善（12 勝 3 敗、−2.7%）は C# では確かめられなかった。悪くなった証拠も無いので、Android と同じ方式のまま。記録と道具は `windows/docs/measure/multi-start-300-2026-12-26/`。
- 2026-12-26（作成が終わった知らせが、たまに出ない: 原因と直し、計算は不変）: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86)。作成のあと代行が手を当てると、代行は違反チェックを始めて終わる。その「実行中」を次の作成が始まったものと取り違えて、知らせを黙って取りやめていた（代行が何も当てない回だけ知らせが出た＝たまに出ない）。代行が始めたチェックの終わりまで待ち、取りやめるのは本当に次の作成が動いているときだけにした。件数も直したあとの数になる。`MagiViewModelAgentTest.AnnouncesTheEndAfterTheAgentAppliedItsMoves` が前景・バックグラウンドの両方で再現する（直す前は失敗）。
- 2026-12-26（自動の検査の部品の版を固定、アプリは不変）: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86)。ワークフローの `uses:` 23 か所を「v4」のような大まかな版から commit SHA に変えた（Android 3.570.0 と同じ書き方）。SHA は直前の実行の記録にある、いま使っているものそのまま＝動きは変わらない。更新は `.github/dependabot.yml` が同じ大きな版の中だけ週 1 回プルリクエストで知らせる（大きな版の切り上げは挙動が変わりうるので、Android と違い、知らせも止めてある）。あわせて、Android アプリ用で元のコードが無く、一度も動いていない `release-build.yml` を消した。
- 2026-12-26（C++ の照合の検査の写しを Android 3.727.187 に、アプリは不変）: Android は C++ の公平化の計算を表引きにした（探索の結果は不変）。写しだけをそろえた。
- 2026-12-26（Windows のハイコントラスト、画面だけ・計算は不変）: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86)。使っている途中で入り切りや配色の変更をしても、次に描くまで画面が変わらず、カード・シフトの塗り・文字の色は元のままだった。`HighContrast`（`ThemeSettings.Changed`）が、画面全体で共有している `Magi…Brush` の色を OS の色（地・字・選択）へその場で書き換え、各画面を描き直す。シフト・違反・希望の印・曜日のようにその場で作る色も OS の色にする。シフトは記号、必須は太い枠、重い要調整は破線、軽い要調整は角、集計の違反は枠で見分ける。色そのものを見せる 3 か所（設定の色見本・途中経過の小さな盤面・名前の左のグループの帯）は元の色のまま。どのブラシを何の色にするかは `A11y.HighContrastRoleOf`（字と地が必ず OS の決めた組になることを試験で確認）。`ui-shots.ps1` が Windows で実際に切り替え、勤務表・今月・条件の色を数えて確かめる。
- 2026-12-26（C++ の照合の検査の写しを Android 3.727.186 に、アプリは不変）: Android は C++ の違反セルの一覧と回数の数え直しを軽くした（探索の結果は不変）。Windows 版は C++ を使わないので、写しだけをそろえた。
- 2026-12-26（C++ の照合の検査の写しを Android 3.727.185 に、アプリは不変）: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86)。`app/src/main/cpp/`・`tools/native/`・`app/src/test/resources/` は Android 3.653.0 で止まり、その後の 3 つの違反（シフトの間隔・指定シフト以外の日・全員がそろう日）と、変わった重み・数え方を照合していなかった。CP-SAT の C++（`magi_cpsat.h`・`magi_cpsat_jni.inc`）は `magi_native.cpp` が読み込むので一緒に置いた（この検査では使わない）。写しがまた古くならないよう、C# の検査の `Fixtures` と同じ名前のファイルを突き合わせる段を `native-parity.yml` に足した。手元の検証: 自己テスト 8 件、期待値 5 件一致、約 649 万手で不一致 0、TSAN も不一致 0。
- 2026-12-26（文書だけ、アプリは不変）: 利用者「次」（[Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86) の「文書の古い記述」）。リポジトリの表紙を Windows 版の案内に書き直し（Android 版の表紙の写しは `docs/archive/android_readme_snapshot.md`）、この文書の今と違う行を直した。日付つきの記録は消さず、〔2026-12-26 追記〕を足した。
- 2026-12-26（作成が終わったときの知らせ、計算は不変）: [Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86) の「決めてから」の 1 つ。作成（前景・バックグラウンド）が終わったとき、ほかの画面を見ていれば、タスクバーのボタンを光らせ、Windows の通知を出す（`RunDoneNotifier`、文は Android の完了通知と同じ `CompletedText.NotifyDoneLines`）。代行が直している間は待ち、最後の件数を言う（`MagiViewModel.RunDone.cs`）。作れなかったときも知らせる。利用者が止めたときは出さない。通知を出せない PC でも光らせるほうは残る。`ui-shots.ps1` は窓を最小化して作成を終わらせ、知らせを出せたかを記録で確かめる（1280x720 だけ）。
- 2026-12-26（Android 3.727.185 の同期、計算・採点・重み・判定・保存の形は不変）: 利用者「スマホ版の画面とオブジェクトとダイアログと小さい画面の整理整頓と断捨離する」「全部進める（A〜E）」。機能は減らさず、置き場所と重なりだけを直した。
  - **今月**: 「前回との差」は主カードの 1 行だけにし、族ごとの増減は「くわしい診断」へ。残っている問題のカードに必須違反の原因も入れた。直せない理由の 4 枚（人員・禁止の並び・期間の制約・回数の固定）を「直せない理由」1 枚にまとめ、行を押すと中身が開く。操作の助言と「要調整をもう少し減らせるか試す」は「直し方を探す」の中へ。主カードの下の必須違反の数は、上の札と同じ数なら出さない。
  - **条件**: 希望シフトと日別の必要人数の入力数を左の項目名に出し、職員管理の見出しカードと「基本設定を開く」を外した（人数は一覧の見出し）。
  - **小さい画面**: 希望と割当のまとめ操作は `BulkDialog` の 1 つ（希望も選んだ何人かに入れられる）。引用符が閉じていない CSV の確認は、取り込む前の確認と 1 つにした（確認は多くて 2 回）。
  - **設定**: CSV は「取り込む」「書き出す」の 2 行で種類を選ぶ。「問題がないか調べる」は「詳細設定（上級者向け）」へ、バックグラウンド作成は作る前の確認の「バックグラウンドでつくる」へ移した。同じデータと設定で続けて作るときは確認が出ないので、そこからは選べない。
  - **対象外**: 「ほかの候補」はパソコンでは一覧のカードがもともと 1 か所、職員を選ぶ画面は選択欄なので、そのまま。テスト `UnfixableRowsTest` を追加。
- 2026-12-26（Android にあって Windows に無い操作、計算・採点・判定は不変）: 利用者「Issueを進める」（[Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86) の 2 節）。①職員とシフトを 1 行 1 件でまとめて追加（`Ws1AddStaffBulk`・`Ws1AddShiftsBulk`。すでにある記号は飛ばして知らせる）。②職員の並べ替え（一覧の行をつかんで動かす。`Ws1MoveStaffTo`、右の入力欄は同じ職員を指し続ける＝`CellSheetLogic.IndexAfterMove`）。③希望を曜日か期間全体 × 全職員か 1 人へまとめて入れる・消す（計算と文は `WishBulk`）。④選んだ日だけ拡張希望を消す（`RemoveExtWishDays`）。⑤グループの上限・下限を「すべて解除する」（`ClearGroupRangeSection`）。⑥シフトの色の CSV（`ShiftColorsCsvIO`、載っている記号だけ上書き）。⑦「違反の場所」は必須を先に並べる（旧: 職員の順で 40 か所で切れ、下の職員の必須が隠れることがあった）。
- 2026-12-26（Android 3.727.184 の同期、採点・重み・探索は不変）: 利用者「作る」（Android の Issue 575）。「今月」の「直し方を探す」の下に「休の上限を増やすと良くなる日」。休の上限が 0 人の日を 1 日ずつ 1 人にして 10 秒ずつ解き直し（`RestCapTrial`・`MagiViewModel.RestCap.cs`・`RestCapText`）、比べる元より重みが 10% 以上減った日と、そのとき実際に休む人数を並べる。上限は変えない。まだ途中の勤務表では比べずに作り直しを勧める。OR-Tools が使えない PC と、上限 0 の日が無いデータでは出さない。
- 2026-12-25（Android 3.727.183 の同期、盤面と採点は不変）: ①「回数の固定で止めた手」は、共同 LNS の試し走りと本番の両方を足す（`CyclicSwapResult.After`。旧: 本番の数だけ）。②人手不足の内訳は「担当できる人数」と同じ条件で数える（旧: 個人の上限 0 でも希望で固定された人を内訳だけ飛ばし、合計が合わなかった）。③「仕上げも省く」の説明から「測定中」を外し、測った結果（要調整は減らない）を書いた。④`THIRD_PARTY_NOTICES.txt` に BSD・MIT・zlib の条文も載せた（旧: アドレスだけ）。
- 2026-12-25（Android と表示が食い違う所、計算と判定は不変）: 利用者「Issueを進める」（[Issue 86](https://github.com/ichirocc/-MAGI_PC/issues/86) の 1 節）。①人が足りない勤務に入っている人のマスを赤い「必須」にしない。「必要な勤務です（変えると不足が増えます）」とだけ言う（族は `DisplaySnapshots.CellMarkFamilies` の 1 か所で決める。旧: `CellProblemFamilies` が足りない側を除かず、表示の写しとも食い違っていた）。②足りない人数の文は、チェッカーと同じ実効の必要数で言う（旧: 上限人数だけの日に「必要-1人」）。③「下限を0にする」「…に下げる」は、今の下限のほうが高いときだけ書く。設定が無ければ作らない。④関係する日の札は要調整でも出す。⑤マスを開いている間、違反の範囲（何日から何日まで）を表で枠で示す（`ViolationRange`）。⑥職員別の集計に ▼▲▽△。⑦「ぶつかっている希望」と、つくる前の確認の希望の行は、希望の画面を開く。⑧拡張希望の日は希望のボタンを押せず、理由と行き先を先に出す。⑨絞り込みで印を隠している種類なら、そう添える。⑩案内のボタン名・⚠ の説明・「容認 6%」の説明を今の画面に合わせ、直す順番が優先順位のときは押せなくする。
- 2026-12-25（Android 3.727.182 の同期、計算・判定は不変）: CI の Windows で画面を動かして見つけた直し。①起動時に落ちていた（画面に載る前は `DiagPanel.Parent` が null）。`ui-shots.ps1` は起動の失敗と見つからない画面を合格にしていたので、失敗として扱う。②流れの「見直し 15件」と一覧の「18件」の食い違い（差は上限0の案内）を `MonthFlow.SettingIssuesTitle` で分けて言う。③探す前から「案は見つかりませんでした」と出ていたので、探す前の文を分けた。
- 2026-12-25（Android 3.727.181 と 3.727.174〜176 の画面の同期、計算・重み・判定・保存の形は不変）: 利用者「UXデザインをすべてあなたが大幅に見直す」「スマホ版とPc版を相互水平展開する」。①画面を 5 つから 4 つ（今月／勤務表／条件／設定）へ。旧「ホーム」と「分析」は `MonthView` の 1 本のスクロールにまとめ、先頭に「条件 → つくる → 直す → 配る」の帯（`MonthFlow`、いまの段は 1 つだけ、条件に見直しが残る間は ✓ にしない）。旧「分析」への移動はすべて `MainWindow.GoProblems()`＝「残っている問題」の位置まで送る。②「残っている問題」は結果があるか必須違反が残るときだけ、左から 場所／原因と設定の見直し／直し方。設定の見直しは 1 か所だけ（旧: 要確認にも同じ行）。件数の内訳と直らない理由の説明は「くわしい診断」に畳む（開くまで中を作らない）。③上の帯は月と札 1 つ（旧: 自動作成の状態の語と、件・人・回・pt の混ざった要調整の札）。設定では計算していない間、作成のボタンを出さない。設定の並びは「データ」が先頭。④文言の「編集タブ」「分析タブ」「ホームの」を今の画面の名へ（エンジンの案内文・診断のスナップショットも Android と同じ文）。⑤勤務表のマスは設定の色を白へ半分なじませた淡い塗り（`ShiftAppearance.Tile`、保存した色は不変）、淡い色の自動の輪郭は廃止（ハイコントラストだけ引く）、日付を大きく曜日を小さく、名前の左にグループの色、希望が反映済みの印は下の短い緑の線。集計は格子をやめ、違反の数だけ淡く塗る。Android と違う所: 条件の画面は左の一覧で 1 節ずつ開く形のまま（希望と必要人数の切替の代わり）、行の間の線は引かない。WinUI の見え方は実機では未確認（コンパイルは CI）。
- 2026-12-25（Android 3.727.47〜136 の速さの同期、結果は不変）: 利用者「スマホ版とPc版を相互水平展開する」。スマホ版が先に入れていた計算の高速化のうち、C# に無かった分を移した。①差分評価: 期間の制約と並びの件数をビット演算で数え、直前の値を表に持つ（`DeltaEvaluator`）。②禁止の並びの判定は「そのシフトを含む並び」の索引を引く（`Problem.MakesForbiddenRun`、`C1DeltaPrefilter.StaffC3nFires`）。③研磨の候補は差分の比較キーで採点し、良くなるときだけチェッカーで確かめる（`DeltaScreen`。C1 ビーム・個人回数の組み直し・循環交換・並びの修復・間隔ほか）。④月内の再配置の状態表を辞書から原始型の表へ（`C1TemporalDp`）。実データ 5 件・4 コアで、差分評価 100 万手が 2620〜4416ms → 1454〜2445ms、後処理 1 回が 8.6〜18.2 秒 → 5.8〜9.4 秒。前後で盤面のハッシュ・必須・重みは全件同じ。検査は Kotlin の `DeltaScreenTest`・`ForbiddenRunIndexTest`・`C1TemporalDpTableTest` を移した。
- 2026-12-25（Android 3.727.179 の同期）: 「おまかせ」の 211 秒以上を、短い作成を 3 回して一番良い表を選び、残りの時間でその表を CP-SAT で解き直す形へ（`MultiStart`。旧: 方式ミックス 1 回）。Android 側の測定は 300 秒で 12 勝 3 敗・平均 −2.7%、必須は同じ。進みの採点と途中の表は前の回の最良より悪い方へ戻らない（`KeepBest`）。方式を手で選んだときは今までどおり。C# では測っていない〔2026-12-26 追記: 測った。はっきりした差は無い〕。
- 2026-12-25（Android 3.727.178 の同期）: 利用者の決定「必須違反を防ぐ分だけにする」。上限が 0 人の日に残る勤務（休など）は、必須違反を防ぐ分だけにする。探索を上限 0 のセルを外した入力から始め（旧: 生の入力）、上限 0 の日の勤務を残した段を最終の候補にしない（`DayCapKeptStages` を削除）。置く分は `DayCapHardRelief` が決め、救済しても残した版の入力より必須が多いときだけその入力へ戻って `Trim` で余りを外す。上限 0 の日に頼っていた盤面は点数が悪くなる＝前の版の点数とは比べない。
- 2026-12-24（Android 3.727.176・3.727.177 の同期、件数の数え方が変わる・重みは不変）: 利用者の決定「数えない」。守る／推奨の並び（複数シフト）で、同じシフトから始まる別の並びができている日を違反に数えない（`C3Run.WantFires` に同じ族の一覧を渡す。チェッカー・評価器・差分・後処理が共有）。差分評価は、相手の並びのシフトと長さの分だけ見る範囲を広げた。CP-SAT の式（`CpsatModel.AddC3`）も同じ数え方にした。画面の文言も Android にそろえ、マスの説明は実際に途切れている並びと日を言い、途切れさせている側の日にも「この日で途切れています」と出す。
- 2026-12-24（Android と同期・OR-Tools を組み込む）: 利用者「ORツールを入れます。」「1番の目的は、勤務表最適化の質の向上です。」。Android の CP-SAT の使い道 5 つを NuGet `Google.OrTools` 9.12 で移植した（2026-11-29 の「移植しない」はここで改める）。①作成との併走（`CpsatCoRun`、下限・証明・差 1% 以下で終了）②最後の解き直し（`CpsatResolve.Polish`、3 人の組と日の窓。［自動で整える］も使う）③［グループ内の回数をそろえる］のあとの組み直し（`GroupCountEqualizer.ResolveKeepingCounts`、`MagiViewModel.EqualizeAndResolve`）④上限 0 の日の救済（`DayCapHardRelief.ApplyCpsat`）⑤必須違反の原因（`HardCauses`、分析タブの札）。ホームに根拠の行（`StopExplanation.BoundLineOf`）。重み・採用基準・時間配分は Android と同値で不変。モデルの採点は `CpsatModelParityTest` がチェッカーと照合する。DLL は win-x64 だけ＝ほかの CPU や DLL が欠けた配置では `CpsatBridge.Available`=false で従来どおり動く。テストは既定で CP-SAT を止め、使うテストだけ入れる。質の比較（Linux 4 コア・優先順位方式・種をそろえて あり／なし、必須の件数は全部同じ、数は重みの平均で小さいほど良い）: 組む時間 60 秒は 4 データ×3 回の 12 組中 10 組で「あり」が良い（golden 59,566→49,033、sept2026 36,080→33,675、oct2026 103,849→102,321、sample 13,219→12,461。悪かった 2 組はどちらも sept2026）。300 秒は 3 データ×1 回で 3 組とも良い（49,042→44,078、50,691→29,785、102,116→100,768）。回ごとのばらつきが大きく（sept2026 の「なし」は 26,759〜50,691）、「なし」は停滞で早く終わる回がある＝差には使った時間の違いも含む。C# の後処理は予約の時間をほぼ使い切り、最後の解き直しに残るのは 7〜12 秒。後処理から 8 秒を回す案も 2 データ×1 回だけ試したが、解き直しの時間は増えず判断できない（入れていない）。
- 2026-12-24（C# だけ・マウスだけの操作、計算と判定は不変）: 利用者「全てマウス操作だけで完結できるか。」。数字の欄（日・人数・回数・適切回数）と、ルールの並び・グループ・シフト・期間の欄は、押すと候補が並び、押して入れられる（`Controls/PickPad.cs`、キー入力もそのまま使える）。名前・記号・メモ・承認の理由は自由な文なのでキー入力のまま。ルールの種類や対象を選んでも［追加する］［変更する］［削除］が押せないまま（別の描き直しが起きるまで）だったのを直す。`ui-shots.ps1` が実際のマウスで、数字の入力とルールの追加・元に戻すまでを確かめる。
- 2026-12-24（C# だけ・使い心地の机上検証と 1 か月の表示、計算と判定は不変）: 利用者「UXデザインをテキストアートであなたが机上検証する」「1920x1080、倍率 125%（ノートに多い設定）で、1ヶ月で表示できるようにしてください。」。日の列の最小幅を 40→36、右の欄は月の全日が入る幅があるときだけ最初から開く（足りなければ表の下、押したときだけ）。編集の左の一覧に、知らせの文が指す番号（①〜⑤）を戻す。職員・シフト・グループの一覧で押した行が入力欄の対象になる。Ctrl＋Z／Ctrl＋Y。画面の「タップ」「長押し」「ログ出力を参照」を PC の言い方と実際の場所に直す（共有層の文は Android と同じまま）。勤務表の必須件数の重複を減らす。セルの編集を開いた直後の Enter で直前の変更が消えるのを直す。`ui-shots.ps1` は倍率 125% と、月の全日・一覧の選択・キー操作も確かめる。
- 2026-12-24（C# だけ・画面の机上検証と直し、計算と判定は不変）: 利用者「下流から上流に向かってボトムアップで机上検証する」「画像はテキストアートで」。`ui-shots.ps1` が出す部品の位置（`UI|` の行）を 1920x1080 と 1280x720 で文字の図に起こし、重なり・はみ出し・高さ 44 未満と、配色のコントラストを計算した。直したもの: ①入力欄・選択欄・一覧の行・文字のボタン・色のタイルが 32〜40 だった→44（`MagiTheme.xaml` で一括）。②字の大きさ 12・13 が残っていた→14。③幅 56 のシフトのボタンは共通の余白 16 で字が切れた→余白 2。④右の欄がいつも出る広い画面で塗りのボタンが 2 つになった→欄の側を枠に（INV-09）。⑤「前の状態に戻す」が使えないとき題だけ残った→行ごと隠す。⑥「同時に計算する数 N」の読み上げ名が最初の値のままだった。⑦人員不足の「今の希望では埋まらない」の橙は白地で 4.0:1→7.7:1。⑧左の一覧が Ctrl＋クリックで選択なしになった。⑨勤務表の状態の 1 行を、上の帯と同じ数え方（必須 N件・M人）に。⑩作成中のホームは途中経過を最初から開く。
- 2026-12-24（C# だけ・画面の作り直し、計算と判定は不変）: 利用者「画面デザインに合ったオブジェクトなどで作り直す」「進める・A 紙色とティール」「パソコンの画面を最大限に活用します。」。①配色を Android と同じ紙色の地＋白いカード＋ティールへ（`Styles/MagiTheme.xaml`。ハイコントラストの扱いは維持）。②共通部品を `Controls/` に: 幅に合わせて列の数が変わる `ResponsiveColumns`、設定の 1 行 `SettingRow`、問題の行 `ProblemItem`、お知らせ `Notice`、大きい数字 `BigNumberText`、札 `TagChip`。③枠: 左端の画面切り替え＋上の操作の帯（下部バーは廃止）、起動時は最大化。④5 画面とも幅の上限を外した。ホーム＝最大 3 列、勤務表＝日の列を窓の幅まで広げ、1100px 以上では右の欄で直す、分析＝①何が残っているか ②なぜか ③どう直すかの 3 列、編集・設定＝左の一覧から節を 1 つずつ開く（編集は開いている区分だけを描く）。⑤分析・編集・設定は、計算中の経過時間などの更新では描き直さない（`RunTick`）。⑥日別の集計は表のすぐ下で日の列と縦にそろえ、表のセルは幅を固定した（見出しの文字で列がずれていた）。実機での見た目と操作感は未確認。
- 2026-12-24（C# だけ・勤務表の不具合 2 件）: Windows ランナーで実際に起動する確認（`windows-ui-shots.yml`＋`tools/ui-shots.ps1`。5 画面・下書き・セルのクリックとキー・作成中を 1920×1080 と 1280×720 で操作し、画面の PNG と部品の位置を残す）を足して見つけた。①「勤務表」を開くとアプリが落ちた（cba28333 で再現。`ItemsView` は行のテンプレートの根が `ItemContainer` でないと例外）→ `ItemsRepeater` に替えた。②セルのクリック・矢印キー・Enter が何も起こさなかった（`x:Bind` のテンプレートでは `ItemsRepeater` が `DataContext` を入れない）→ セルの行を `Tag` で渡す。クリックしたセルへ注目も移す。
- 2026-12-24（C# だけ・画面の速さとちらつき、出力不変）: 利用者「画面を高速化する」「ちらつきやガタツキを直す」。①勤務表のセルは再描画のたびに色ブラシを new しており、見た目が同じでも全セル（最大 930）の全ブラシが変更扱い＝全バインディングが更新されていた → 色ごとに 1 つを使い回す `SolidBrushes.Of`（`ObservableProperty` は参照が同じなら通知しない）。シフト色の解釈・輝度の計算・資源の検索はセルごとでなく描画 1 回に 1 度。②集計表（職員別・日別、約 800 部品）は中身を先に並べ、前回と同じなら作り直さない（`TallyPlan`）。③作り直す前に前回と同じ中身かを確かめる `PanelCache.Same` を、ホームの主カード（作成・札・状態の行・次にやること）と勤務表の種類フィルタ・凡例に当てた（作成中は進み具合のたびに作り直し、高さの揺れと状態の行の読み上げの繰り返しが出ていた）。主ボタンの中身も文字が変わったときだけ。④ホームの途中経過の盤面は形が同じならタイルを書き換えるだけ。WinUI は CI でのみコンパイル（実機の体感は未確認）。
- 2026-12-23（C# のテストだけ・製品コードは不変）: 3.727.172 の同期を main に入れた直後の CI で `ACsvImportStoppedBeforeItsQuestionShowsNothing` が 1 回だけ「no continuation was posted」で落ちた。2026-10-05 と同じ競合（裏の計算が `await` に届く前に終わると、続きがその場で走り UI の列に積まれない）。今回は `TestSupport/QueuedSyncContext` の側で直した: 裏の計算（`Task.Run`）は、画面のスレッドが処理を終えるか待ちに入るまで始めない（`AsyncLocal` の変更の通知で、計算が始まる直前に待たせる）＝新しい呼び出しに `ForceYielding` を付けなくても順序が決まる。続きも必ず同じ列で走らせる（xUnit のスレッドへ渡していた経路は、1 コアの機械で毎回詰まった）。確かめ方: 全ての `Task.Run` を「終わるのを待ってから返す」に変えた写しで弱いテストを洗い出し（8 件）、直した後は 1,077 件とも通る。中止・世代・盤面の確認を 9 か所外した写しでは、対象の 12 件が落ちる（`AWaitingDeepDiagnosisOfAnOldBoardIsNotStarted` は外しても通ることがあったので、次の依頼が終わるまで進めてから数える形に変えた）。
- 2026-12-23（Android 3.727.172 と同期）: Android が、測って効果を示せなかった試験のスイッチ 3 つを外し、狙いを既存の機能へ組み込んだ（利用者「既存機能に融合する」）。C# も同じ形にする。①「残りの違反に合わせて探し方を選ぶ」→ 違反集中（RSI）が前からしている「いちばん多く残った族を次に狙う」（`MaxViolatedFamily`）に任せる。選び方は変えていない（件数に直す順番の重みを掛ける形は Android で測り、良くならなかったので採らない＝Android `docs/algorithm_portfolio.md`）。`OpportunityController`・`PolishGate.RogsController`・`EscapeRoleList`・`AssignmentOf` を撤去。②「禁止の並びの壁を 1 手探索で確かめる」→ 分析の判定: 作成の結果を出したあと、塞がっていると出た並びを「変更案を探す」と同じ探索で裏で確かめ（1 人 3 秒・合計 8 秒まで、`V6PortAnalyzer.ConfirmForbiddenWalls`・`ConfirmForbiddenWallsFollowUp`）、崩せるものは崩せる側へ移し、ログに結果を書く。「崩せる」は、その並びのどれかの日がどの禁止の並びからも外れ、必須も減る手があるとき（`BreaksForbiddenRun`、セルのパネルの案と同じ物差し）。前の結果を維持した回・エージェントの後・他の案・設定だけ直した後も確かめ、結論は盤面と設定が同じ間は保つ（`DeepDiag`）。下書きと、手で直した盤面では行わない。手の固定を付け外ししたら診断を作り直す（`ForbiddenDiagAfterPin`）。残存分析の「証明済みの壁」は、全マスが希望か手動固定で埋まる並びだけ（`AllBlockedCertified`）、ほかは「試した手では崩せない」。見出しと注記は `CellSheetLogic.ForbiddenHeadline`・`ForbiddenWallHeading`・`ForbiddenWallNote`。直す場所は壁の中身に合わせ（希望と手の固定だけの並びに「担当を見直す」と言わない。希望と手の固定が重なったマスは両方を言い、並べた日の一部しか効かないときは効く日を名指しする。効くかどうかは、その固定や希望を外した設定で判定し直し、抜けた席が不足しても、外して作り直せば必須の合計が減る手も数え、外した直後は「もう一度つくると直る場合があります」と言う〔`ForbiddenCellEscape.Remake`〕。「『変更案を探す』で直せます」は、その案が本当に出る手だけに言う〔`FixSuggester` と同じ規則。旧: 固定した回数を崩す手などにも言い、押しても案が出なかった〕。無ければ「1か所だけ変えても、崩せる手は見つかりませんでした」）、案内のボタン名は画面と同じ「変更案を探す」。`PolishGate.C3nWallDeepCheck`・`C3nWallRefutedByOneMove`・`C3nWallProof.DiagnoseBoard` を撤去。③「頭打ちのあと一部を解き直す」は CP-SAT の段なので C# には元から無い＝対象外（Android では作成の最後の段「組の解き直し」へ）。④仕上げ最適化と代行の研磨が、固定した回数（下限＝上限）を目標から遠ざけない（`PinGuard`、`Hf80PostPolish` の `keepPins`。旧: 重みが下がれば動かすことがあった）。⑤セルから開く変更案は、そのセルの違反が消える案を先に（`CellFixesFirst`。旧: 効き目の順の上位 8 件だけで、消える案が入らないことがあった）。⑥所要時間とスコア収支の行に「他の案からの仕上げ」を分けて出す（旧: 追加精製の時間に入っていた）。⑦写し漏れの補い（Android 3.515.0・3.515.1）: 人員過剰が残ったとき、ほかの人や別の日との組み合わせまで試した診断に差し替える（`DiagnoseCoverage` の `deepSurplus`・`DeepSurplusFollowUp`、合計 8 秒まで・裏で）。裏の診断 2 本は 1 つずつ、始めた時点の盤面の写しを読む（求めている間に直して戻したセルの途中の盤面を読まない。`FollowUp`）。⑧写し漏れの補い（Android 3.627.0）: 「変更案を探す」・代行・壁の確かめの探索に、後処理と同じ多段の玉突き連鎖の段を足した（`FixKind.Eject`、`FixSuggester.Suggest` の `ejectionChain`、残り時間の半分まで）。旧: この段が無く、3 人・6 マスを順に入れ替えれば崩せる並びを「試した手では崩せない」と案内することがあった（同じ小さい盤面 600 枚を両方に通した比較で、確かめ終えた並び 1,555 件のうち 8 件。足したあとは答えが全部一致）。⑨置けるシフトが 1 つも無い人（担当を全部外したグループの人など）がいると「変更案を探す」が途中で落ちて案が出なかった、前からの不具合を直した（Android も同じ）。**移さなかったもの**: CP-SAT が要るもの（作成の最後の段の窓、上限 0 の日の救済のあとの磨き直し、［要調整を減らせるか試す］の先頭の解き直し、「必須違反の原因」から直す所への 1 タップ。C# に無い）。重み・既定値・族・チェッカーの判定・採用の基準は不変（HF77）。検証: エンジン 1,341 件（1 件は既存のスキップ）・ViewModel 1,077 件緑。禁止の並びの診断は、同じ盤面 20,667 枚を Android と C# に通して答えが全部一致。WinUI は CI でのみコンパイル。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）〕
- 2026-12-23（Android 3.727.157〜3.727.171 と同期）: ①［グループ内の回数をそろえる］`GroupCountEqualizer`（3.727.160・164・165・167）: 画面からは常に `boost`（焼きなましを 200 万手まで延ばした走りを足す。既定の手数の走りを先に終えて全体の最良を採る＝既定より悪くならない。エンジンの既定値は変えない）、ずれ 0 では探さない、そろえる対象に効いていない入れ替えは押す前へ戻す（`DropIdleSwaps`）、そろえる対象が無い回は `Result.NoTarget` で別の文、始めた知らせと 2 度押しの知らせ。②上限 0 の日の救済 `DayCapHardRelief`（3.727.168・170・171）: 回数固定（下限＝上限）を必須違反より優先し、採らなかった手を `PinHold`・`PinBlocks` で持ち帰る。ログ「上限0の日」は救済の前後の盤面の差から書く（`LogLine`・`PinHoldLine`）。所要時間の行に救済の時間を足した。③終わり方（3.727.168・170・171）: 種別は `StopKindOf`（救済が必須を減らした回を先に分ける）、`StopSummary.PinHold` があれば「どの固定を何回にできれば減るか」を先に言う（`StopNext.RelaxPin`）。［回数の固定が最適化に与えた影響］は必須を残している固定を先頭に（`OrderedPinTargets`・`PinTargetText`）。案内先は、Android がホームの「原因の診断」、Windows はそのカードのある分析タブ。④勤務表 CSV（3.727.171）: 入らない行と列を、取り込む前の確認・完了の知らせ・ログで名前と数を挙げて言う（`UnlistedNames`・`BlankRow`・`StaffAfterBlank`・`CellsBeyondPeriod`、`CsvSkipNote`・`CsvLostNotes`・`CsvImportDoneHead`）。CSV に行が無いだけの人を「氏名が合わず」と言わない。空欄を、記号が空のシフトと読まない。⑤取り消しと控え（3.727.168、控えは 3.727.171）: CSV の取り込みと下書きが途中で止まったら、消えたやり直しの段・30 段から落ちた古い段（`PushLoss`）・結果の旗・要約・直し方・代行の記録まで戻す（`UiBefore`・`KeepUi`・`RollbackBoardCommit`）。置き換える前の控えは、取り込み終えた・読み込み終えたときだけ捨てる（`DropPreDraft`）。C# の `UiState` は書き換える 1 つの物なので、Kotlin の写し 1 つの代わりに要る欄を控え、反映の前に書き換える `KeptPrevious` も戻す。⑥バックグラウンド作成: 停止・失敗・結果なしで終わったら始める前の旗と件数へ戻して理由を言う（`EndBackgroundWithoutResult`・`RecountShownAsync`）。結果に終わり方・所要・回数固定の記録・ほかの案を付ける（`RunNotes`・`Alternatives`）。比べる基準は前景と同じく上限 0 のセルを外した盤面（`CapZeroClearedReport`）。計算が終わったあと、反映の前に止めた結果は当てない。⑦作成の枠を使い切ったあとの「残り 0:00」は「仕上げ中」（`RunFinishing`、3.727.168）。⑧画面の見え方（3.727.161・162・164・168・169、配色は変えていない）: 今の配色で読めなかった所を直した。主カードの文字ボタンと代行の記録の字は、カードの字の色で描く（`SurfaceText`。リンクの既定の色は濃い地で 1.01:1）。問題一覧で選んだ行は淡い面と主色の枠（濃い地に黒い字で 1.59:1）。［集中］は地だけを淡くし、記号は濃いまま。札「希望のまま」・必要人数カレンダーの「—」・日見出しの「過剰」の印の字も 4.5:1 以上に。セルの輪郭は表の地と比べ、本文の地を明示した。ほかに、でき具合と必須の件数の数字を大きく（`AnalysisHeroDigits`）、文字の大きさの段、`TagChip` は枠なし、上部バーの地、カードの題を読み上げの見出しに。⑨Android では前から在り、Windows で抜けていた所: 下書きの直後に代行を始めない（2026-10-25・版なし、3.725.0 の実機ログの照合）、データを開き直したら前の実行の結果と比べない（3.716.0）、ソフト研磨の停止・失敗で実行前の旗と件数へ戻す。C# だけの誤った文 2 つ（作成中に編集できる・終わったら通知する）も直した。⑩写しを見直して見つけた、この同期より前からの違い: 仕上げ最適化の文を「採ったか」で選ぶ（旧: 件数が減らなければ、勤務表が変わっていても「変えていません」と言った）。1 マスも変わらない回は「変えていません」（Android も 3.727.172 で同じ）。代行の始まり: 仕上げ最適化とバックグラウンドの作成のあとも始まる（旧: 編集のガードが開く前に `Running` を下ろし、画面からの呼び出しが全部断られた）、設定を変えて必須違反が無くなった直後には始めない（旧: 件数を写す前に `Running` を下ろし、前の件数で始めて勤務表を書き換えた）、ログに重みの前後を書く（`AgentLoop.Step`）。「ほかの案」を調べている間に「やめる」を押したら、文のとおり前の勤務表へ戻す。診断を待っている間に止めた・次の検査に替わった結果は画面へ書かない（`PushReportAsync`）。CSV を読んでいる間に止めたら、確認も断りも出さない（`OffUi`）。「ほかの案」を続けて当てたら、先の案の診断は捨てる（旧: 画面だけ先の案へ戻ることがあった）。「ほかの案」を反映しても自動作成の結果として扱う。色だけの変更は、同じ色への続けての変更だけを 1 段にまとめ、戻してもやり直しても作成の印・完了の要約・ほかの案を消さず検査も回さない（`DisplayOnlyUndo`・`RestoreDisplayOnly`）。勤務表のひな形の取り込みで、凡例に無い記号を休にした件数と記号を言う。引用符の閉じ忘れを、職員・希望・制約・ひな形の取り込みでも理由として言う。計算の途中経過は、入力の必須数を下回ったときだけ「改善」と書く。作成中は並列数・組む時間・仕上げ・方式を変えない。希望を外して作り直した回は、残りの必須違反をどこから直すかまで言う。採用後の失敗の文に例外のクラス名を出さない。操作ログの文（開始・完了の行の「直す順番」、「この実行で減らしきれなかった制約」、早期終了の理由）。読めない記号の見本を 12 字で切る（`ScheduleCsvBridge.SymSample`）。最終番兵が退けた盤面の記録に「[棄却盤面の観測]」を付ける（`AnnotateStaleLogsIfRegressed`）。頭打ちの理由と読めない行の呼び名「窓の要件」を「期間の制約」に。バックグラウンドの作成を始めたら前の実行の経過時間を消し、前景と同じ時計を動かす（Android は 3.727.172）。**移さなかったもの**: 端末内 AI（言葉と画像の入口、3.727.157・163・168・170・171。C# に無い）。CP-SAT に依るもの（「必須違反の原因」、証明つきの終わり方の `provenHard`・`capDays`、`applyCpsat`（3.727.158・159）、回数を固定した組み直し。C# に無い）。配色（3.727.162 の紙色の地と白いカード。Windows は UD 配色のままで、そろえるかは利用者に確認中）。スマホの幅の計算。組み直し中の進み具合の行（3.727.167、CP-SAT の組み直しだけ）。C# だけ: ［そろえる］の計算中の知らせは、結果が出るまで閉じない（Windows には組み直しの進み具合の行が無いため）。重み・既定値・族・チェッカーの判定は不変（HF77）。`docs/business-logic.md`・`docs/data-models.md` は Android の写し。フィクスチャとスナップショットは 3.727.157〜171 で変わっていない。テストは Kotlin の追加分の写しと、C# だけの配線の確認。検証: エンジン 1,327 件（1 件は既存のスキップ）・ViewModel 1,063 件緑。WinUI は CI でのみコンパイル。`tools/engine_test_times.tsv` は測り直した。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）。配色も同じ日に Android と同じ紙色とティールに決まり、そろえた〕
- 2026-12-17（Android 3.727.156 と同期）: 新しい族「全員がそろう日」`allHands`（SOFT・重み 50・優先順位方式は T1＝200、24 族目）。`AllHandsRow`／`ConsAllHands`（JSON `consAllHands`・CSV「全員そろう日」・指紋の札 19）、`AllHandsRule`（窓ごとにグループの全員が除くシフト以外に就く日を数えて不足日数、違反の印はいちばんそろいに近い日の出勤していない人）、チェッカー・評価器・差分評価（規則×日の不在人数と窓ごとのそろった日数を持ち、出勤の出入りが変わる手だけ数え直す）・段（T1、職員には割り振らない）・玉突き連鎖の族の一覧・改名と参照数・編集画面（シフトは「・」区切りの文字入力）。Android 3.727.153〜155 と 3.727.156 の AI の行は端末内 AI（AICore）だけの変更＝対象外。検証: エンジン 1,309 件（1 件は既存のスキップ）・ViewModel 1,012 件緑。フィクスチャとスナップショットは Android が作り直した版の写しのまま一致（全族フィクスチャの最終盤面ハッシュ・段の並び・チェッカー出力）。チェッカーのダイジェストは内訳のキーが増えただけ（allHands を除いて計ると旧値と一致）。
- 2026-12-16（Android 3.727.149・3.727.152 と同期、画面と読むだけの診断・出力不変）: 人が見落としやすい点 `OversightCheck`（MagiEngine/V6、Kotlin と同じ 6 項目＝最長の連勤・担当できる人の中の回数の差・土日の休み・1 日だけの休み・人数の少ない日・スキルグループの不在。中央値と比べて外れた人・日だけ、採点に入れない）と文 `OversightText`（Kotlin `AiInput.oversightLines`）、`MagiViewModel.OversightLines()`。分析画面を 3 段（① 何が起きているか＝サマリー・要確認／② なぜ起きているか＝違反の場所・設定の見直し・期間の制約・回数の固定・禁止の並び・見落としやすい点／③ どう直すか＝直し方を探す）に並べ替え、段の見出しは `AnalysisTriage.StageWhat` など。作成中は①の見出しと作成中の一文だけ。Android ③の「次の一手」（端末内 AI の `AiGuideCard`）と 3.727.147〜148・150・151〜154 の AI 入力は C# に AI が無いので対象外。テストは Kotlin `OversightCheckTest` を 1 対 1 で写し、文は `OversightTextTest`。WinUI は CI でのみコンパイル。
- 2026-12-08（Android 3.727.146 と同期）: 新しい族「指定シフト以外の日」`freeDay`（SOFT・重み 90・優先順位方式は T1＝200、23 族目）。`FreeDayRow`／`ConsFreeDay`（JSON `consFreeDay`・CSV「指定以外の日」）、`FreeDayRule`（期間の文字列を窓へ・不足日数・違反セル）、チェッカー・評価器・差分評価・段・研磨の職員目的・指紋・改名と参照数・編集画面（シフトは「・」区切りの文字入力）。.NET の正規表現の `\d`・`\s` は Unicode を含むので、Kotlin（java.util.regex＝ASCII だけ）と同じ読みになるよう `[0-9]` と ASCII の空白だけを使う。端末内 AI のルール入力は Android だけの機能なので移植しない。
- 2026-11-29（Android 3.727.139、同期の対象外）: 最終盤面への 3 人の組の CP-SAT 解き直し（`cpsatCohortPolish`、Android で既定 ON）。C# は CP-SAT（OR-Tools）を持たないので移植しない。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）。この解き直しも移植済み〕
- 2026-11-28（Android 3.727.138 と同期）: 下書きの「間隔で配る／詰めて配る」（`SmartInitialScheduler.DealSpaced`、既定 ON＝`SpacedDeal`）。③の前に、間隔の規則があり必要人数のあるシフトを月全体で配る（前日から続けられる人→間隔の空いた人のうち翌日がもう休の人→翌日が空きの人）。3.727.134〜137 は C++/CP-SAT・出力不変の高速化・既定 OFF の測定のみで同期の対象外。
- 2026-11-24（Android 3.727.132 と同期）: 外部レビュー B1（RectSwap の不足シフトの選び方に `MayPlace`）・B5（V5 の hf67 修復は SA の結果より良いときだけ採る）。解き直しの切り替え条件・CP-SAT の停止（`StopRelay`）は C# に CP-SAT が無いので対象外。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）〕
- 2026-11-24（追記）: 希望衝突の床の選択肢を 2 つに（Android 3.727.129「早めに終える（既定）／早めに終えて仕上げも省く」）。C# は `PolishGate.FloorCountsUpperZero` が既定 true で画面から変えられない＝`wishOn` は常に真で、Off と E0A は同じ動き（机上で確認）。
- 2026-11-24（Android 3.727.124〜3.727.131 と同期）: ①そろえるのずれを採点の fair と同じ物差しに（`GroupCountEqualizer`、担当のシフトだけ・冷やし方 2 通り）②`OpportunityController.PhaseOf` は採点の重み・下書きの全部禁止マスは重みの軽い違反から・`V6LateOperators` の範囲外の判定をチェッカーと同じに ③設定から既定 ON の 5 つのスイッチ（仕上げ・膜の細胞 LNS・他の案を手がかりに・早めに終える・ネイティブ加速の表示）を外す ④`GapPolish` を 2 人の区間入れ替え＋崩れた期間の制約の埋め直しに ⑤職員 1 人の証明で期間の制約の最少日数を希望の日付の位置まで見る（`MinDaysWithFixed`・`StaffConflictReason`、診断スナップショット 5 件を Android と同じに）⑥`SeesawRelink.IsTradeoff` ⑦c1 の表示・解析・診断を `C1Applies` へ・入口の上限 0 の通知を内訳で・最終番兵と作り直しの比べる基準に「日の上限 0 を残した版」（入力と各段、検査は `KeepsExtWishBan`）。**移さなかったもの**: CP-SAT にかかわる部分（そろえて組み直す・解き直し・CP-SAT の必須の最少による早期終了と終わり方 `HARD_FLOOR_PROVEN`、C# に CP-SAT が無い）、セルの札の高さ（スマホ専用）。`GapPolish` は差分の採点（`DeltaScreen`）が無いのでチェッカーで採点する（採否は同じ）。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）〕
- 2026-11-16（Android 3.727.88 と同期）: 組む時間の選択肢を 3分・5分・7分・ユーザー指定（2〜10分を 1 分ずつ）に（`CellSheetLogic.BudgetPresetSecs`・`BudgetCustomStep`、WinUI の「組む時間を選ぶ」）。既定 60→300 秒、`MaxOptimizeSec` 300→600、画面の下限 `MinBudgetSec` 120。`ObjectiveWeights` の apt/fair 許容の説明を今の重みに合わせ、`docs/business-logic.md` を Android の写しに揃えた（3.727.80・3.727.87 の記録が抜けていた）。
- 2026-11-15（Android 3.727.87 と同期）: 優先順位方式の c2（個人の合計）と apt（目安の回数との差）の重みを 1→20（利用者の明示数値指示、HF77。`ObjectiveWeights`）。重み（従来）の c2 4・apt 4 は不変。
- 2026-11-13（Android 3.727.80 と同期）: 優先順位方式の fair の重みを 20→50（利用者の明示数値指示、HF77。`ObjectiveWeights`）。重み（従来）の fair 5 は不変。
- 2026-11-13（Android 3.727.79 と同期）: 期間の制約（c1）の件数を「不足の窓 1 つ＝1 件」から「窓ごとの不足量 `Day2 − 回数` の和」に（利用者決定、重みは不変）。`Evaluator`・`DeltaEvaluator`・`ViolationChecker`・`TierObjective` と、研磨側の計数（`C1TemporalDp`・`SmartInitialScheduler`・`C1JointLnsPolish` の下界・`C1RepairAnalysis`・`C1DeltaPrefilter`・`C1TemporalFlowPolish`・`CountChainPolish`・`V6HotfixPasses` の Shared／C1Window／RunPostOptimization・`V6SanityPort`）を同じ式に。期待値・基準・指紋は Android の写し。同期で表に出た C# の古い差 2 つを直した（Kotlin の出力に合わせる）: ①C1 共同 LNS の目標セルを Kotlin の `HashMap<Triple>` の走査順（ハッシュ `(i*31+j)*31+x`、表は 16 から 0.75 を超えるたびに倍、同じ桶の中は挿入順）で取り出す＝旧は挿入順で、どちらも採用 0 束の間は盤面に出なかった ②曜日平準化は採用した職員の x ループだけ抜ける（Android 3.475.0 の未移植分。旧: パス全体の旗で抜けて 1 パス 1 手まで）。盤面指紋は 6 fixture とも Android と一致、エンジン 1,245 件・ViewModel 1,002 件。Android 3.727.78（必須違反の原因の札）は CP-SAT が要るので同期なし。〔2026-12-26 追記: C# にも 2026-12-24 に CP-SAT（OR-Tools）が入った（PR 76）。この札も移植済み〕
- 2026-10-29（C# 単独・出力不変）: 勤務表のセルのパネルの「直す手」は描き直しのたびに全候補を検査していた（WinUI はパネルを毎回作り直す）。同じセル・同じ検査世代（`CheckRev`）なら前の結果を使う（`_fixMoveCache`）。Android は `LaunchedEffect(cell, rev)` で同じ扱い。
- 2026-11-06（テストの時間）: `tools/engine_test_sharded.sh` を追加。エンジンのテストをコア数の `dotnet test` プロセスへ、実測の所要（`tools/engine_test_times.tsv`）の重い順に振り分けて並列に流す（同じプロセスの中は `AssemblyInfo.cs` の理由で並列にできないが、プロセスが別なら static も別）。最後の 1 本は表に無いクラスも含む残り全部＝新しいクラスを取りこぼさない。4 コアで 17 分 42 秒→5 分 15 秒（ビルド込み、1266 件・件数は 1 本のときと一致）。
- 2026-11-05（Android 3.727.36 と同期）: 重みを使わない目的関数の P1＝`TierObjective`（段の鍵・T1 の職員ごとの不満・fair の leximin）を新規に写し、`HandleOptimize` の残存分析のログに「段の鍵」を足す（採否には使わない＝出力不変）。`TierObjectiveTest` 2 件。
- 2026-11-05（Android 3.727.35 と同期）: 膜の細胞 LNS の `StaffOrder` を `Union`→`Concat`（盤面の印と回数の印を別々に数える、Android の 2 腕比較で合格）。盤面ハッシュの基準版を Android の写しに更新（言語間で一致）。
- 2026-11-05（Android 3.727.34 と同期）: 他の案の 1 案ぶん（`AltLineOf`・`AltTradeLine`）の差の計算を `AltDeltas`／`AltDeltaPart` に 1 本化し、必須の族を先に並べる。必須の件数が違う札に件数を添える。反映後の札の読み替え `AltTagAfterApply`。WinUI のカードも配線済み（`UiState.AlternativeLines`・`AltSnap.Lines/Worse`・`RelaxRollback`・ホームの「他の案」で 札→減る→増える、反映後は「反映中」と「元」の読み替え）。
- 2026-11-04（Android 3.727.29 と同期）: 編集タブの見出し「条件」を外す（`EditTabHeading` 削除）。ホームの主カードは作成後に作成の行が見出しを兼ねる（`HomeCardSectionsOf`）。分析ページの見出しは残す（Windows は上部バーが無く、ページの唯一の題）。ダイアログ見出し・勤務表の絞り込みは Android の Compose 側だけの変更。
- 2026-11-04（Android 3.727.28 と同期）: 実機ログの言い方 3 件（計算は不変）。後処理タイミングの「最終段(…)」に膜の細胞 LNS を足す。期間の制約の頭打ちを最終盤面の残りの不足窓の多い順に並べ「残N件」を付ける（`RefreshedWithCounts`）。残存分析の c1 から窓の中が希望・固定で埋まり足りない窓を「もう直せない」へ（`V6SanityPort.WishC1Floor`）。
- 2026-11-04（Android 3.727.27 と同期）: 「他の案」のカードの 1 案の行（札・減る・増える）を `CellSheetLogic.AltLineOf`（Kotlin `altLine`）として ViewModel 層に移植し、テスト `cardLineHasTagDownAndUp` を 1 対 1 で写した。WinUI のカードはまだ従来の 1 文のまま（この環境では WinUI をビルドできないため）。〔2026-12-26 追記: WinUI のカードも、減るもの・増えるものに分けた形になっている〕
- 2026-11-04（Android 3.727.26 と同期）: 決定的モードの膜の細胞 LNS を 12 細胞×2 万回に。`BoardHashFixtureTest` を `StateFingerprint.OfBoard` で照合（`Of` は盤面を読まず常に一致していた）し、Android と同じ基準版の写しに。それで見えた食い違い＝膜の `StaffOrder` が `Concat` で同じ文字列の鍵を 2 回数えていたのを、Kotlin と同じ集合の和（`Union`）に。6 fixture すべてで盤面のハッシュが Kotlin と一致。
- 2026-11-04（Android 3.727.24 と同期）: 膜の細胞 LNS（`PolishGate.MembraneCellLns`、既定 ON）を詳細設定のスイッチ「最後に職員をまとめて組み直す」に出す（保存しない・実行中は操作不可）。
- 2026-11-04（Android 3.727.23 と同期。同期時は 3.727.22 と記したが、Android 側で版数が重なったため 3.727.23 に繰り下げ）: 膜の細胞 LNS の上限を残り時間まで（上限 8 秒）に戻す（残りの半分は Android の 36 対の比較で効果なし）。
- 2026-11-03（Android 3.727.21 と同期・膜の細胞 LNS のレビュー是正）: 有効条件を `MembraneCellEnabled || PolishGate.MembraneCellLns` から `&&` へ（既定 true の引数と OR だったためゲートを false にしても切れず、Kotlin と食い違った）。上限を残り時間の半分（上限 8 秒）にして最後の人員過剰の退避に時間を残す。職員 0 人で外側のループが進まないのを空なら抜ける形に。
- 2026-10-31（Android 3.727.17 と同期）: 自動の作り直しの下書きを回ごとに変える（`V6FinalPort.RerunDraft`＝`HypothesisStartFor`、`HandleSmartInitial(variant)`、VM の `_rerunDraftVariant`）。`RerunDraftTest`。
- 2026-10-31（Android 3.727.16 と同期）: 希望衝突の床の到達判定で盤面を必須・重み・合計で照合（取り違え防止）、ログ表示 4 件（後処理の最終段の時間・締切までの残り・止まり方の表示に FloorShortStall・入口修復の見送り理由）。
- 2026-10-31（Android 3.727.15 と同期・出力不変）: `SmartInitialScheduler.SolveConstructionDp` の相殺していた同点割り `Tie(day)` と `Generate` の seed 引数を撤去。
- 2026-10-30（Android 3.727.14 と同期・重みの入れ替え、HF77 ユーザー明示指示）: high 25→50・c3mn 50→25。`MirrorKeys`・`Evaluator`・`DeltaEvaluator`、C# には `PenaltyWeights` が無いので研磨・修復の重複リテラル 6 か所（`V6NativeOptimizer.Repair`・`V6HotfixPasses.DayAssign` 2・`V6HotfixPasses.Range` 2・`C1TemporalFlowPolish`）、期待値 3 ファイル、`ParityTest`・`ChangeSummaryTest`。破線枠の重い族 `GridDisplayMarks.HeavySoftFamilies` から c3mn を外す。
- 2026-10-29（Android 3.727.13 と同期・通知の札と触覚）: 共通の通知バー（`GlobalMessageBar`）を左右 16 の余白で浮かせ、角をカードと同じ `MagiCornerSM`（26）に。触覚の手応え（`MagiHaptic` 確定／拒否）は Windows のデスクトップに振動が無いのでスコープ外（規則 `HapticRules` も写さない）。
- 2026-10-29（Android 3.727.12 と同期・UI-S5）: 月次条件の見出しカードの下に「回数の目標 ›」の入口（押すと年間マスターの③に着地）。月次・職員・年間の 3 分割は変えない。
- 2026-10-29（Android 3.727.11 と同期・UI-S7）: 設定タブを 計算・表示（色は「色」の Expander に畳む）・直す優先順位（畳む）・データ・詳細設定（畳む）に。見出し「設定」→「計算」、「表示色」→「表示」。
- 2026-10-29（Android 3.727.10 と同期・UI-S1 の仕上げ）: 問題の一覧を見る段の主ボタンを「1を開く（アリフの並び）」（`HomeOpenFirstLabel`）＝次にやることの先頭のセルのシートへ。でき具合の意味と下書きから作り直すはカード末尾の「…」（`MenuFlyout`）へ、`HomeSection.DraftLink` は廃止。
- 2026-10-29（Android 3.727.9 と同期・画面案の取り込み）: ホームの「次にやること」＝必須違反の上位 3 件（`HomeSection.NextItems`・`HomeNextItems`・札は `FixableHardKeys` で直せる見込み／確認が必要、希望のまま）、押すとそのセルのシート、「問題をすべて見る」は勤務表の問題一覧（`MainWindow.OpenProblemList`）。勤務表の問題パネルは題「問題 必須 N件」、行は印・名前・理由の 2 段（`ProblemRowParts`、`HomeView.ProblemItemRow`）＋［開く］、要調整は「要調整 (N)」で畳む。セルのパネルに関係する日の札・「直す手」（`ShiftMarks.Best`＋［この手を使う（元に戻せます）］＝SetCell）・希望／手動固定の行。`NextItemsTest` を追加、`CellSheetLogicTest` に Best の検算。
- 2026-10-29（Android 3.727.8 と同期・iOS 26 の同心の角とカプセル）: 角丸の段を同心に（XS 10＝カードの中の面・SM 14→26＝カード・LG 24→28＝シート、`MagiCornerCapsule` を追加）。上部の MAGI と状態の札をカプセルに、分析タブのカードの中の面（8）を XS へ。下部の元に戻す・やり直しと勤務表の週送りを、それぞれ細い線で区切った 1 本のカプセルに束ねる。表示のみ。
- 2026-10-28（Android 3.727.7 と同期・UI 整理 A2/A4/A6）: 勤務表の絞り込み札を常用 3 つ（人員・希望・回数）＋「その他」に（`VioBuckets.CommonKeys`/`VisibleBuckets`、外している札は閉じていても見せる）。下部バーの「◀違反／違反▶」と違反日の状態を撤去（巡回はセルのシートが持つ）。分析タブの主ボタン（`AnalysisPrimary`）を撤去＝「次の問題へ」はホームの主と重ねない。`VioBucketsVisibleTest` を追加、`Review3705Test` を Kotlin と同じ形へ。エンジン不変。
- 2026-10-28（Android 3.727.6 と同期・外部レビュー No.1/No.8）: `StateFingerprint.OfBoard` を行数・各行の長さ・各値を 1 つずつ強く混ぜる式へ（旧 `h*31+v` は `[1,0]`/`[0,31]` 等が作りの上で衝突し、「計算中に盤面が変わったか」の照合が誤って同じと見得た）。golden を Kotlin と同じ値へ、`OfBoardSeparatesTheOldStructuralCollisions`・`EveryStateFieldIsCoveredOrDeliberatelyExcluded`（`MagiState` の欄が増えたら落ちる）を追加、`MagiViewModelDiagnosticsTest` の旧式の検算を新しい固定値へ。Worker の入力退避（No.5）は Android の背景実行だけの経路＝C# に該当なし。
- 2026-10-28（Android 3.727.5 と同期・直したあと問題一覧の同じ位置へ、画面のみ・出力不変）: `CellSheetLogic.ListResumeIndex`（見ていた行が残ればそれ、直して消えていれば同じ位置に繰り上がった次の問題）。`ScheduleView` の問題パネルは戻ったときにその行を選んで `StartBringIntoView`、繰り上がった行を選んだときは表もそのセルへ送る。`ListResumeTest` 3 件（Kotlin と 1 対 1）。WinUI は CI でのみコンパイル。
- 2026-10-28（Android 3.727.4 の残件と同日同期）: ①`V6HotfixPasses.ComputeStaffObjective`（ブロック交換・3 者回転の前フィルタ）が HARD を c3n だけ数えていた→c3w・extWish をセル単位の静的表（`C3wBanned`・`ExtBanned`）で数えて HARD と重みに足す（Kotlin `C3RotationPolish.staffObjective` と同じ、盤面ハッシュ・チェッカーのスナップショット不変）②`BuildingNow` は閉じている間の作成（`_bgRunId != 0`）も作成中と見なす（Kotlin `engineBuilding`）。Engine 1249・ViewModels 980 合格。
- 2026-10-28（Android 3.723.0〜3.727.4 の一括同期・4 便を並列で写して統合）: 3.722.1 以降の 10 版を、エンジン（重みの入れ替え＋3.723.x／3.724.0〜3.727.3）と画面（3.723.1〜3.724.0／3.725.0〜3.727.3）の 4 便に分けて写し、1 本に合わせた。統合で手当てしたもの: ①`AgentText` は代行役の本体側（`AgentRecord`・見出し・判断待ち）に 3.727.1 の `SoftHeadDelta`・`Notice`・`SoftDetail` を足して 1 つに（見出しの要調整は動いた単位 1 つ、通知はカードの文を繰り返さない）②`BeginBoardJob` で代行を止めて記録を消す（3.727.1）、停止ボタンの語に代行中を渡す ③`CsvSavedMark`（3.723.2 で切り出した側）を 3.727.1 の中身＝盤面の写しと文字列そのもので比べる形に ④途中最良の形の照合は `V6NativeOptimizer.LiveBestShaped` に寄せる ⑤開閉の語は `Disclosure.Set`（3.725.0）に揃える ⑥置き換え前の勤務表の比較は `UnifiedViolationChecker.CompareReportKeys`（`ReportComparer` の中身を出したもの、Android 7f03050 と同じ一本化＝写しをやめる）⑦チェッカー・盤面ハッシュ・診断のスナップショットを Android 44ca89f の版へ、`DiagnosisSnapshotTest` の Skip を外す ⑧Skip を外して見つかった取り残し＝「シフトの回数下限の合計」の案内（検査 6 の A）に `capKnown` のゲートが無く、必要人数が未設定の日のあるシフト（oct2026_grid の Pｼ）にも「全員の下限は同時に満たせず」と出していた→Android と同じく、未設定の日があるシフトは休を除き判定しない（診断のみ・出力不変）。代行役の通知を Notice に変えたので `MagiViewModelAgentTest` の期待値を更新。
- 2026-10-28（Android 3.727.1〜3.727.3 と同期・作成のあとのホームのカード・日の配置のシート・CSV 取込の確認・下書きからの作り直し・置き換え前の勤務表との比較、画面と VM・出力不変）: `CellSheetLogic` に `TopBarTourLabel(n, covU)`（「必須Nか所・不足M人を見る」）・`StopButtonLabel`・`RunProgressFraction`・`DayStripMark`/`DayStripMarks`/`DayStripSummary`/`DayMarkSpoken`/`DayStripLegend`/`DayStripTitle`・`PreDistributionOrder`・`CellSheetMoreBelow`。`AnalysisTriage` に `SameResultNextDraft`・`RerunFromDraft*`・`RunDeltaText`/`RunDeltaTitle`・`AnalysisBuildingNote`・`PreDraftBoard`/`PreDraftBetter`/`PreDraftNoticeText`/`PreDraftRestoreButton`。新設 `DayDetail`（`DaySlotRow`/`DaySlotRows`/`DayStep`）・`CsvImportPreview`・`AgentText.SoftHeadDelta`（代行役の本体は 3.724.0 の移植側にあり、合流時に同じファイルへまとめる）・`MonthMovePlan.MonthMoveStale`。VM: 前回と同じ結果のあとの作成 1 回だけ下書きから作り直す（採否は今の盤面との keep-best のまま）、`UiState.RunDelta`/`PreDraftNotice`/`CsvImportPrompt`、完了の行に「重み=」、下書きの確認は `_draftConfirmSeq` と指紋・実行中で古ければ出さない（確認のあとに別の実行が始まっていたら確認を閉じずに断る）、作成の完了で Running は finally（`EndBoardJob` の後）で下ろす、勤務表 CSV は反映の前に確認（`ConfirmCsvImport`/`CancelCsvImport`、指紋が変われば当てない）、CSV の保存済みの照合は盤面の写しと本文で比べる、月の移動の確認は確定時に数え直す、`RestorePreDraft`（`ScheduleWriteSitesTest` の許可に追加）、`BuildingNow`、途中最良の表示は形が同じときだけ（Kotlin `liveBestShaped`）。WinUI: 上部の札・停止の語、CSV 取込の確認ダイアログ、ホームの `AfterRunHost`（置き換え前の勤務表の知らせと戻す・ハイライト・日ごとのようす＝問題のある日だけ折り返し、押すとその日の列へ）、作成中の輪を経過の輪（40px・`IsIndeterminate=False`）、配布前の確認を丸い印（済み／要対応／未確認）と要対応を上に、日ヘッダはどの日でも日の配置のシート（`ShowDaySheet`、旧 `ShowDayPickDialog`・`ShowMarkDialog` を置き換え）、分析タブは作成中に 1 行だけ、セルのシートの「続きを読む ▼」。移さないもの: iOS 26 の上部の帯の縮み・シートのつまみ（Compose 固有）、表の読み上げ構造 R-02（C# は視覚弱点者対応 第3便で対応済み）、Worker の `GateLease`・進捗の錠（Android の背景実行）、俯瞰カードの必須の分け方・`v6MetricLine`（C# に V6 俯瞰カードが無い）、代行役に依る `agentNotice`/`agentSoftDetail`・`beginBoardJob` での代行の記録の消去（代行役の移植と合わせる）、`ConstraintCatalog` 経由の族の組（エンジン側）。テスト: `DayDetailTest` 4・`CsvImportPreviewTest` 2・`IosPatternsTest` 4・`AgentTextTest` 1・`PreDraftNoticeTest` 3（Kotlin と同名＋VM の筋 1）、`MagiViewModelCsvTest` に取込前の確認・写しの照合、`MagiViewModelWs1Test` に月移動の数え直し、既存の CSV 取込のテストは確認を通す形に、`Review3711Test`・`MagiViewModelOptimizeTest` の期待値を更新。WinUI は CI でのみコンパイル。
- 2026-10-28（Android 3.725.0・3.726.0 と同期・開閉の印の読み上げ・巡回の位置・走行中の検査で固定と色を戻さない、画面のみ・出力不変）: `A11y.DisclosureState`/`DisclosureText`（見た目「名前 ▸／▾」、読み上げは名前と「開いています／閉じています」）と WinUI `Views/Disclosure.Set` を開閉の 9 か所へ。`MoreOpsLabel`/`StaffOtherFixesLabel` から ▸ を外し `DiagDetailsClose` を廃止。`CellSheetLogic.TourCursorOf`（Kotlin `tourCursor`、C# は型 `TourCursor` と名前がぶつかるので Of）、`ScheduleView` は `_tourBase`/`_tourAt` を持ち、直して消えた項目は入っていた所の次・前へ、同じセルが 2 件の違反に属しても［次 ▶］で進む。`KeepDisplayOf`（`PushReportAsync` の最後）と `DisplayOnlyUndo.DiffersOnlyInPinsOrColors`（C# の record は一覧を参照で比べる＝写しが違えば従来どおり検査の結果のまま。`ScheduleWriteSitesTest` の許可に追加）。ホームの帰り札「なおし方」→「直し方」。移さないもの: iOS の一覧の形（`MagiGroup`）・カレンダーの丸・TalkBack 中に下部タブを縮めない（Compose 固有）、案探しの時間切れの戻り値 `suggestResult`（エンジン側）。テスト: `TourCursorTest` 7・`CheckKeepsDisplayTest` 3・`A11yGridTest` +1。
- 2026-10-28（Android 3.726.0 と同期・エンジン）: `C1RepairAnalysis.SolveWindow` は葉が 1 つも無い探索を exhaustive にしない（v63-F1、偽の「証明済み壁」、`UnrealizedWishOutsideTheMultisetMustNotClaimAWall`）。`FixSuggester` の静的 `LastTimedOut` を廃止し、呼出ごとの `SuggestResult`（`Result.Suggestions`/`TimedOut`、V61-04）へ。ViewModel の改善案探索 3 か所を `SuggestResult` へ（`TimedOutBelongsToEachCall`）。「グループのレンジが未設定です」を警告から注記へ。`ZeroCapExclusionTest.EntryHardeningMatchesNativeFixture`（入口修復の埋めシフト。C# は既に一致）。
- 2026-10-28（Android 3.727.1 と同期・エンジンの不具合と性能、重みの入れ替えは別便）: ①SOFT の桁あふれ＝`Ws1Ops.COUNT_SETTING_MAX`（1 万）と `CountSettingError`（staffRange・cons2 の回数）を読込検証（`MagiViewModel.Validate`）へ、`DeltaEvaluator.ScoreFrom` も `Evaluator.FullEval` と同じく soft が桁を超えたら例外（`SoftOverflowGuardTest`）②M-04＝`V6NativeOptimizer.RsiPlusPhaseSecs` に按分を出し、下限の合計が予算を超えるときだけ予算の締切でも止める（`RsiPlusPhasePlanTest`）③玉突きパイプラインの終了理由＝深い探索が走らなかった焦点は `probe_only` ④出力不変の高速化＝チェッカーの並びの窓（c3/c3n/c3m/c3mn の複数シフト・禁止）を職員×シフトの勤務日ビットの AND に（`ForceScalarC3`、`C3FamilyBitTest`）、`Problem.MakesForbiddenRun`・`C1DeltaPrefilter` の早期打ち切り、`FairDevOfBucket(members:)`（合計だけの呼び出しは内訳を作らない・回数は 1 人 1 回）⑤`FixSuggester.RestoreWishLocked` を常時にしてフラグを削除（3.724.0 P2d）。
- 2026-10-28（Android 3.727.3 と同期・エンジン）: `V6NativeOptimizer.LiveBestShaped`（同じ形の盤面のときだけ途中最良を返す）、ライブ表示もこれを読む。`LiveBestPublishTest`（Kotlin の 4 件を 1 対 1）。
- 2026-10-28（Android 3.724.0〜3.727.1 の全面改修 P0・T-16 のテストを写す）: `CheckerSnapshotTest`（6 fixture のチェッカー出力を Android 生成の `Fixtures/snapshots/checker_*.txt` と照合＝C# と一致）、`BoardHashFixtureTest`（決定的モードの後処理の最終盤面の `StateFingerprint` が Android の `board_hash.txt` と 6 fixture すべて一致）、`BoundaryFixtureTest`（1/30 名×1/28/31 日）、`DiagnosisSnapshotTest`（3.723.1〜3.723.3 の診断の移植待ちで Skip、`wishFingerprint` は言語ごとの値なので有無だけ比べる）。比較用の Kotlin 風の文字列化は `TestSupport/KotlinText`。fixture に `full_coverage_state.json` を追加。checker のスナップショットは重みの入れ替え前（3.726.0）の写し＝c1/c3mn の入れ替えを入れるときに 44ca89f の `checker_*.txt` へ差し替える。
- 2026-10-28（写さないもの・理由）: 全面改修の出力不変の構造変更（P2a〜P2c の `EngineConfig`/`EjectionFlags`、P2d の否決済みの腕と `quantitativeRangeEval` の撤去、P3 の `TimeBudget`/`BudgetShare`、P4 の `PostStages`/`PostStep`/`PostChain`、P5 の `ConstraintCatalog`、P10 の `OptimizerRuntime`/`PortfolioSearch`/`AlnsSearch`/`RsiSearch`/`SearchPolish`/`SearchCommon` への分割、`PenaltyWeights`）は C# の分割が既に別（`V6NativeOptimizer.*.cs` の partial）で、写す費用が大きく出力は変わらないので見送り。`PolishGate.snapshot` の `shallowOnly`（Android の背景 Worker 専用）、`NativeGate.saSeamForTest`（C++ 専用）、`wideC3nBreakDays` を実行の写しから渡す変更（EngineConfig 前提）も見送り。`AgentLoop` は画面の担当（sync-ui1）が写す。
- 2026-10-28（Android 3.723.1 と同期・個人の上限0を「対象外（上限0）」と中立表示・期間を超える c1/c2 行の取込警告、画面のみ・出力不変）: `SettingIssue.ZeroCap`・`SettingIssues.ZeroCapLabel`/`FixItems`（エンジンの最小限。V6SanityPort の診断文はエンジン同期で写す）。直す項目の件数（分析の集約 `AnalysisTriage`・編集の見出し `EditView`・`MonthlyChecklist`）を `FixItems` に。`CellSheetLogic.ZeroCapText`/`ZeroCapWishText`/`ZeroCapNote`/`WishZeroCapLine`・`FixSearchText.NoFixReasons`・`PreRunCheckText`（3.724.0 の短い文言まで）・つくる前の確認の見出し「対象外のシフト（上限0）」。`MagiConstraintsView`（Kotlin `cons1InputError`/`cons2InputError`/`periodOverflowWarnings`/`periodOverflowNote`）を新設し、読込と各制約 CSV 取込の完了メッセージに「｜⚠ 期間を超える行が N件…」、個人の合計の確定を期間で止める（`ConstraintInputError` の cons2）。`MagiConstraintsViewTest` 2 件（golden_state の代わりに oct2026）、`CellSheetLogicTest`・`GridDisplayMarksTest`・`PreRunCheckTextTest` を Kotlin の期待値へ。見送り: `RelaxTrialTextTest` の zeroCap/neutral の 1 行（エンジン同期の V6SanityPort に依存）。
- 2026-10-28（Android 3.723.2 と同期・S6 承認の復旧・つくる前の確認の呼び名・CsvSavedMark、画面と操作ログのみ・出力不変）: `RelaxRollback<S,R,A>`（C# の UiState は可変なので Kotlin が UiState ごと持つ所を戻す欄だけの値で持つ。editRev は C# に無い）。`RestoreBeforeRelax` は Undo/Redo の段・結果盤面・他の案・確定の 1 行・画面の欄を反映前へ。`RelaxAndApply` はどの終わり方でも「S6反映 結果=…」を 1 行（`RelaxApplyLogSitesTest`＝各 return の区間に ApplyLog が 1 つ）。`RelaxApproval.Start(…, searching, failed)`＝`EndReason.Searching`/`Failed`。`CsvSavedMark`（`CsvSavedMarkTest` 3 件、sample_state_v6 の代わりに oct2026）。`PreRunCheckText.PinSourceWord`（希望／手で固定したマス／両方）。開く前のデータの退避で原子置換を諦めたら操作ログへ W。`RelaxRollbackTest` 3 件・`RelaxApprovalTest` +1・`PreRunCheckTextTest` +1。見送り: 非同期 enqueue 失敗・停止経路の解除の切り出し（Android の work/ だけの経路）。
- 2026-10-28（Android 3.723.3 と同期・画面側、出力不変）: `FixTiers.EntryMoves` は置けるシフトの無いセルを飛ばし評価の上限でだけ打ち切る（`FixTiersTest.AStaffWhoCannotTakeTheShiftDoesNotStopTheScan`）。`SettingFixLogic` のグループのレンジの下限修正は対象行が消えていたら null（`MagiViewModelSettingFixTest.ClampGroupRangeLoReturnsNullWhenTheRowIsGone`）。職員一覧 CSV が同姓同名だけで 0 件なら失敗として伝える。回数マトリクスの範囲外は C# では起きない（回数をその場で数える）＝変更なし。
- 2026-10-28（Android 3.723.4 と同期・画面側、出力不変）: `FixSearchText.NoFixReasons` がセル・職員×シフト・日×シフトの各経路で手動固定を「手で固定したマス」と書き、固定条件の区分に入れる（`GridDisplayMarksTest.NoFixReasonsNameManualPinsApartFromWishes`）。c3n 診断の呼び名（V6PortAnalyzer）はエンジン同期で写す。
- 2026-10-28（Android 3.724.0 と同期・画面側、AX 代行役・画面の整理）: `AgentLoop`（MagiEngine、Kotlin 1 対 1 の新規。`Run` は async＝widen が Task。C# の `FixSuggester.Suggest` に `ejectionChain` がまだ無いので玉突きの手を含まない探索）＋`AgentLoopTest` 5 件・`AgentLoopEdgeTest` 7 件。`AgentText`（`AgentRecord`・見出し・判断待ち・`PendingLineFor`）、VM `MaybeRunAgent`/`UndoAgent`/`SetAgentAuto`/`AgentDecisionApproved`（S6 承認・禁止の並びの削除・設定ミスの修正・担当外の希望の一括クリア・回数固定の緩和）、`UiState.AgentAuto`/`AgentRunning`/`AgentRecord`、自動の探索は代行中に走らせない、［やめる］で代行も止める（`ScheduleWriteSitesTest` に `RunAgentCoreAsync`）。WinUI: ホームの主カードの先頭に代行の記録（実行中の 1 行・当てた手 ▸・代行の分を元に戻す・判断待ち）、詳細設定に「作成のあと代行で仕上げる」、`MainWindow` が Running/EngineRan/BestHard/CheckRev の変化で `MaybeRunAgent`（Kotlin の LaunchedEffect）。ホームの原因の診断を「原因の診断（N件） ▸」に畳む（**C# だけの差**: C# のホームにある診断はコパイロットと人員の 2 枚＝数はその 2 枚から。`CellSheetLogic.HomeDiagnosisCount` はパリティ用に写した）、主カードの［やめる］を外す、主カードが［勤務表をつくる］を出す段は下部バーの同じボタンを隠す（`HomeCardShowsMake`）。`SaveFailNotifier.Report`/`SaveOutcome`（`SaveRetryWiringTest`、C# には persistNow が無いので retryLater は使う所が無い）。文言（直し方を見る・評価の札・案なしの文・停止の説明・説明文の短縮・開閉の ▸/▾・相談の［勤務を見る］［相談の一覧を見る］・セルのシートの前後の日を外枠の「◀ 日／日 ▶」ほか）とテストの期待値。撤去: `SetBlockSwapC3nFilter`・`SetC1MoveARepair` と UiState の 2 欄・設定の非表示スイッチ（Kotlin で否決済みの腕・定着フラグ）。`MagiViewModelAgentTest` 3 件・`AgentTextTest` 4 件・`CellSheetLogicTest` +2。見送り（WinUI に当たる形が無い）: 浮く下部タブ（`navCollapseNext`、WinUI は NavigationView）・`MagiTextButton` の薄い背景・カードの統合（`bare`）・セルのシートの固定部の並べ替え・設定の種類別 CSV を畳む。**エンジン同期への依存**: `MagiViewModel.Optimize.cs` の `TuningTelemetry.StartSettings(… filterC3nIncrease: PolishGate.FilterC3nIncrease …)` はエンジン同期で引数が減ったら合わせる（OpLogTextTest の期待値も）。WinUI は CI でのみコンパイル。〔2026-12-26 追記: `FixSuggester.Suggest` の `ejectionChain` は 2026-12-23 に入った（⑧）〕
- 2026-10-28（Android 3.727.1 の重みの入れ替えと同期、HF77 ユーザー明示指示「期間の制約 (c1) 90、回避の並び (c3mn) 50にする」）: `MirrorKeys.WeightOf`・`Evaluator.FullEvalParts`（c1 の #fire・c3mn）・`DeltaEvaluator.WeightedSoft` を c1 50→90・c3mn 90→50。表示は `ShiftAppearance.SeverityFromVioKey` の c3mn を HIGH→WARN（c1 と同じ注意）。言語跨ぎ期待値（golden／sample_v6／blocked_covu の `*_eval_expected.txt`、`wish_trial_expected.txt`）は Android の写しで更新、`CheckerReportDigestTest` の期待値は C# 独自なので取り直し（重みだけで動くことを、丸めの是正を外した状態でも同じ値になることで確認）。CLAUDE.md の重みの行・`docs/business-logic.md` §2（重みの経緯の節を Android から写す）・`docs/sudo_model.md` の階層も同じコミットで揃えた。
- 2026-10-28（Android 3.723.0〜3.723.4 のエンジン層と同期）: ①3.723.0 職員 1 人の証明（`ConstraintMus.AnalyzeStaffConflicts`）も手動固定を数える（`LockedPin`）。C# に未移植だった設定ミス診断 6f（必須・推奨と禁止の並びの矛盾 `mustForbiddenSeqIssues`、3.534.0）をまるごと写し、3.723.0 の「複数シフトの並びの中に禁止の並びがそのまま入る組」も案内する。テスト `ConstraintMusTest` +2・`V6SanityPortTest` +4（3.534.0 の 2 件を含む）。②3.723.1 個人の上限0を「対象外（上限0）」と中立表示（`SettingIssue.ZeroCap`・`SettingIssues.ZeroCapLabel`/`FixItems`。名前と置き場所は画面側の担当と合わせた）、`HandPlacedUpperZeroIssue`・上限0×希望の案内・`ZeroCapShortfallNote` の文言。③3.723.2 1 件のクラス列を読み取り専用で包み直す（`ViolationChecker.BuildFamilyMaps`、`CheckerReportDigestTest.SingleClassFamilyListsAreReadOnly`）、回数表の注記（`V6NativeOptimizer.Repair`）。④3.723.3 `CovOReliefPolish` の採否を `AdoptionGate` へ（回数固定 lo==hi を崩す手を採らない、残存理由「回数固定」、`ExactPinIsNotDriftedEvenWhenTheWeightsPreferIt`）、apt 相互交換に `MayPlace`、職員一覧 CSV の取込で同姓同名だけの結果も返す（`ExtWishRulesTest`）、予算配分ログの総秒と猶予の書き方、SOFT 桁溢れの閾値を `SCORE_HARD_UNIT` から。⑤3.723.4 `KotlinInterop.MathRound` が C++ の旧 `jround` と同じ `floor(x+0.5)` で 0.49999999999999994 を 1 にしていた→端数で比べる（Java `Math.round` と一致、`KotlinInteropTest.MathRound_MatchesJavaAtTheBoundaries`）。禁止の並びの診断で手動固定のセルを「本人希望」と呼ばない（`V6PortAnalyzerForbiddenTest.ManuallyPinnedForbiddenRunIsNotCalledAWish`）。写していないもの: 3.723.3 ⑦グループのレンジ修正の no-op（`SettingFixLogic`＝ViewModel 層）・⑤回数マトリクス・⑥背景実行、3.723.4 の `noFixReasons`（画面層）と C++ の JNI 入口検査（C# に該当なし）。
- 2026-10-19（Android 3.722.1 と同期・S6 承認ダイアログのデザインレビュー、画面のみ・出力不変）: `HomeView.ShowRelaxTrialAsync` の R2 見出しに Android と同じ規模の添え書き（「勤務表に当てる手順（N人の勤務、Mか所）」、欠けていたパリティ差）。R4 の終了理由・R5 の「反映後の確認」に `LiveSetting=Polite`、「試算の条件」「手順」の畳みに `ItemStatus`（開いています／閉じています）。ContentDialog の Title は WinUI が見出しとして読むため Android の heading() に当たる追加はなし。
- 2026-10-19（C# 側のみ・視覚弱点者対応 第3便＝セルを個別に読み上げる、画面のみ・出力不変）: 第2便の `AutomationProperties.Name` はセルの `Border` に付けたが、`Border` は自動化ピアもキーボードフォーカスも持たず、ナレーターは表の外の LiveRegion（`GridAnnounce`）しか読めなかった。セルのテンプレートの根を `Views/ScheduleCellHost`（`UserControl` の派生。ピアは `FrameworkElementAutomationPeer`＝ControlType DataItem・子なし＝記号の TextBlock を二重に読まない）で包み、名前はそちらへ移した。`IsTabStop` はデータセルだけ、`ScheduleItemsView` に `TabFocusNavigation="Once"`（Tab は表に 1 回だけ入る＝セル数ぶんの Tab 停止を作らない）、矢印キーで `_kbCell` を動かしたら実体化済みのセルへ `Focus(Keyboard)`（取れなければ従来の LiveRegion の読み上げ）、Tab やナレーターでセルにフォーカスが来たら `OnScheduleCellGotFocus` が `_kbCell` を合わせる（ポインターのフォーカスでは描き直さない）。注目の枠は従来どおり `_kbCell` の太枠＝`UseSystemFocusVisuals="False"`。**性能**: 2026-09-11 に `Button` から `Border` へ替えた理由（`Button` のテンプレート＝ContentPresenter と視覚状態がセル数×で重い）は崩さない。`UserControl` はテンプレートを持たず Content を直接描くため、増えるのはセル 1 つにつき要素 1 つとピア（ピアはナレーター等が問い合わせたときだけ作られる）。ItemsView／ItemsRepeater の仮想化と使い回しはそのまま。ロジックの追加は無いので ViewModels のテストは増えない。**未確認**: WinUI は CI でのみコンパイル、ナレーターでの実機の読み上げと大きな表でのスクロール性能は Windows 実機で要確認。
- 2026-10-18（Android 3.722.0 と同期・S6 の確定を承認フロー R1〜R5 に分ける、画面と操作ログのみ・出力不変）: `RelaxApproval`（Kotlin `ui/RelaxApproval.kt` の 1 対 1。`Step`・`EndReason`＋`TextOf`・`Verdict`・`Flow`・`Start`/`Next`/`DeclineFlow`/`CanApprove`/`Press`/`PostCheckOk`/`Finish`/`ApprovalLog`/`ApplyLog`、Kotlin の `decline` は C# では定数 `Decline` と名前がぶつかるので `DeclineFlow`、Kotlin の enum の文は C# では `TextOf`）、`UiState.RelaxFlow`、VM `OpenRelaxFlow`/`RelaxFlowNext`/`RelaxFlowDecline`/`CloseRelaxFlow`/`ApproveRelax`、`RelaxAndApply` は `Verdict` を返す（古い・再現しないの文言は R4 が出す）、反映後の `Check.Hard≠Rr` か保存失敗は `RestoreBeforeRelax`（Undo 段を外して戻す、`ScheduleWriteSitesTest` の許可に追加）。decisionId のハッシュは Kotlin と同じ式（`string.GetHashCode` は実行ごとに変わるので使わない）。WinUI `HomeView.ShowRelaxTrialAsync` は 1 つの ContentDialog で状態を描き直す（主ボタンは `PrimaryButtonText`、`args.Cancel` で閉じずに進む、R3 の理由の欄が空なら主を無効）。テスト: `RelaxApprovalTest` 9 件（Kotlin と同名）、`MagiViewModelRelaxTrialTest` +2（理由必須と二度押し・古いデータで R4）と既存 2 件の期待値を `Verdict` へ。`RelaxTrialEnabled=false` のまま。WinUI のビルドは CI で確認。
- 2026-10-18（C# 側のみ・視覚弱点者対応 第2便＝読み上げ名・キーボード操作・ハイコントラスト、画面のみ・出力不変）: `A11y.CellDescription`（Kotlin FlatCell の `cd` と同じ語順・語彙「氏名 日 記号・必須/要調整・期間の制約の窓・希望/希望未反映（希望=X）・手動固定・拡張希望…、タップで変更」）を勤務表セルの `AutomationProperties.Name` に、`A11y.MoveCell`（端で止まる）で矢印キーの注目セル（主色 3px の枠＝時間で消えない `_kbCell`）を動かし、移動先を `GridAnnounce`（LiveSetting=Assertive）で読み上げる。Enter/Space でセルを開く（タップと同じ分岐）、Esc で下のパネルを閉じる（パネル外にフォーカスがあっても）。`A11y.CellBorderOf`（注目＞必須違反＞輪郭）で Windows のハイコントラスト時は無違反セルにも `SystemColorWindowTextColor` の 1px 輪郭、注目は `SystemColorHighlightColor`。Android はタッチ前提でこの操作系が無いため C# 単独（エンジン・採点・出力は不変）。未対応: HC 切替の即時再描画（次の描画で反映）、シフト色の地は HC でも原色のまま、テーマ全体の ThemeDictionaries 化。〔2026-12-26 追記: ボタンと絞り込みの色だけ `ThemeDictionaries` に入れた。残りは同日の「Windows のハイコントラスト」で直した〕
- 2026-10-18（Android 3.721.1 と同期・問題一覧の選んだ行が別の問題へ飛ぶ不具合、画面のみ・出力不変）: `CellSheetLogic.ProblemPickedIndex` に `pickedFamily`（既定 null＝従来どおり）を足し、行番号のマス・族一致 → 同じマス・族の先頭 → そのマスの先頭の順で引く。`ScheduleView` は `_panelPickFamily` を行のクリックで持つ。`Review3721_1Test`（Kotlin と 1 対 1）。WinUI は CI でのみコンパイル。
- 2026-10-18（Android 3.721.0 と同期・再作成の主を譲る、画面のみ・出力不変）: `AnalysisTriage.RerunDemoted`（`fresh && hard > 0 && hard <= floor`、fresh は既存の `SameResultVisible`、floor は `NoteRunResult` で `PreRunCheck.Build(...).FloorCount` を `SameResultNote.Floor` に持たせる）と `RerunFooterOf`（`RerunFooter` Filled/Outlined/FixSearch/ProblemList）、VM `RerunFooterNow`。WinUI `MainWindow`: 下部バーに `FixPrimaryButton`（塗りの「変更案を探す」、探し終えて案が無ければ「問題一覧」＝分析タブへ）を足し、その間は「▶ 再作成する」を外枠に（塗りは 1 つ＝INV-09）。説明の 1 行は足さない（ホームの `SameResultNoticeNow` が既に言う）。`Review3721Test`（Kotlin と 1 対 1）。WinUI は CI でのみコンパイル。
- 2026-10-18（Android 3.720.0 と同期・編集タブ②、画面のみ・出力不変）: `CellSheetLogic.EditHeaderPlanOf` の scope1/2（年間マスターの点「ルール N件」「ひとりの回数の上限・下限 N件」「担当が足りないシフト N種類」・副題「制度が変わったときだけ」・`Notice`「まず①でシフトを追加しましょう」）、`StaffingRowText`（体制の行は人の単位だけ）、`RaiseCapButton`/`LowerFloorButton`（「回」を付ける）、`ProblemPickedIndex`（問題一覧の選択を行で持つ＝同じマスの複数行が全部強調され題が先頭行になっていた不具合、INV-01。`ScheduleView` は `_panelPickRow`）。WinUI `EditView`: 職員管理・年間マスターに見出しカード（職員管理の主「職員を追加する」＝`AddStaffButton` を塗り、年間マスターの主「基本設定を開く」＝シフトの節へ寄せる）、区分の 1 行 `DoorHintText` は全区分で隠す、ボタンを動詞に（日数を変える／シフトを追加する／グループを追加する／スキルグループを追加する／追加する・変更する／まとめて設定する／目標をすべて空欄に戻す／済みにする）、回数のシートは `DefaultButton=Primary`（塗りは「変更を適用」だけ、1 タップの解決は外枠、解除は赤字）、下部の作成ボタンの外枠判定を全区分に。C-2: cons3w（希望の前日に禁止）を `ConstraintFamilies`／`AddCons3w`／`UpdateConstraint`／`RemoveConstraint`／`ConstraintRowValues`／`ConstraintInputError`／`ConstraintHelp` に足し、種類の選択肢に出す（Android は 3.542.0 から編集できた＝C# の取り残し）。C-4: 見直し候補メモが 0 件なら「メモを足す」だけ。**C# だけの差（Place との食い違い）**: 年間マスターは Android の折りたたみ節（①〜⑤、3.720.0 で全節既定で畳む）でなく平らな見出しの並びのまま＝Expander 化（L）は未実施、見出しの「①〜⑤」番号も C# には無い（Place の固定文言『年間マスター』『①〜⑤』は診断文の行き先として Android と共通のまま）。`Review3720Test`（Kotlin と 1 対 1）、`MagiViewModelEditingTest` に cons3w 2 件、`ConstraintHelpTest` は 11 族。WinUI は CI でのみコンパイル。〔2026-12-26 追記: 2026-12-24 に、番号つきの一覧から 1 つずつ開く形にした〕
- 2026-10-18（Android 3.719.0 と同期・視覚弱点者対応 第1便＝拡大・読み上げ・コントラスト、画面のみ・出力不変）: `A11y`（`MaxLines(fontScale)`・`WcagLuminance`・`ContrastRatio`・`LowContrastOutline`、Kotlin `A11y.kt` の 1 対 1）。`AnalysisTriage.HomeTargetLabel(…, fontScale = 1.0)`＝18 字 ÷ 倍率。`MagiAccent.Orange` #E08A1E → **#B86E00**（白地 3.99:1）、`ColorHex.DefaultSoftVioHex` も同値（旧 #F59E0B 2.15:1）＝表示のみの既定色、保存済みの指定色は不変。WinUI: `HomeView` の作成の段・進捗の文・探索中の状態の行と `MainWindow` の InfoBar・`ScheduleView` の状態の文に `AutomationProperties.LiveSetting=Polite`、`ProgressRing`/`ProgressBar` に `AutomationProperties.Name`、シフトの色チップ `Height=32` → `MinHeight=32`、セル地が surface と 1.5:1 未満なら 1px の輪郭（`UpdateDataCell`）。Android の dp 寸法の拡大（`ScheduleLayoutMetrics.growth`）は移さない（WinUI の文字倍率は OS が扱う。グリッドに固定高・固定幅の行はなく `IsTextScaleFactorEnabled` は既定 ON）。第2便＝セルの UIA（名前・状態）・キーボード操作・ハイコントラストテーマ。`Review3719Test` 新設。
- 2026-10-18（Android 3.718.0 と同期・問題パネル、画面のみ・出力不変）: `CellSheetLogic` に `PanelMode`/`PanelAction`/`NextPanelMode`/`PanelModeOf`（セルを開いていれば編集が優先）/`PanelMaxHeight(windowHeight, fallback)`（÷3、測れていなければ従来の値＝C# のみの引数）/`ProblemRow`/`ProblemRows`（必須→要調整のセル、日→職員→族）/`SoftRowsHeading`/`PanelListButton`「一覧へ」。WinUI `ScheduleView`: 必須違反の一覧の `ContentDialog` を下のパネル `ProblemPanel`（`MaxHeight = ActualHeight/3`、モードレス＝背面の表はそのまま押せる、✕・Esc で閉じる）に置き換え。問題一覧の行を押すとパネルは閉じずに `FocusCell`（表をそのセルへ送って強調）、選んだ行の 1 行を題に。パネルを開いたままセルを押すとパネルがそのセルの編集（1 行目＝名前・日・今の勤務、2 行目＝札＋原因、担当できるシフトの札＝選ぶと既存の「影響を確認して適用」へ、「詳しく見る」「一覧へ」）に切り替わる。残るダイアログ・フライアウト（まとめて割当・勤務変更案・セルのシート・追加候補日）の `MaxHeight` は `DialogMaxHeight`＝1/3（モーダルのまま＝確認の流れを守る）。デスクトップの規律: パネルは下に固定、Esc で閉じる（Android の `docs/DESIGN.md` 4b「片手の可動域・導線・目線」に対応）。`Review3718Test` 新設（Kotlin と 1 対 1）。WinUI は CI でのみコンパイル。
- 2026-10-18（Android 3.717.0 と同期・日の証明と置ける人数に手動固定を数える、出力不変）: `ConstraintMus` の日の証明（`AnalyzeDayConflicts`/`DayProofsWithoutZeroCap`/`DayShortProofs`）は `WishLocked`/`LockTo` で `WishPin(Manual)` を積む（手動固定は希望より強い・上限 0 のシフトでも席を埋める）。`V6SanityPort.PlaceableFor`・`ZeroCapInShortfall`・`V6PortAnalyzer` の capacity・`HandPlacedUpperZeroIssue`/`PreRunCheck.HandPlacedCells` も同じ基準。設定ミス診断の文は手動固定を「手動固定「…」」・「勤務表タブで…の固定を外す」、`PreRunCheckText` の行は希望のセルだけへ飛ぶ。`WishConflictFloorTest` に 4 件追加。変わるのは手動固定のある盤面の早期終了の時機と診断の文だけ。
- 2026-10-18（Android 3.716.0 と同期・論理監査の是正、画面・記録のみ・出力不変）: `ProblemLine` は前置き（名前と日）を残して型の側を「…」で切る（`syms` で禁止の並びの全日を「→」でつなぐ、pref は「希望と違う勤務です」）。`NoFixLineOf(repeated, timedOut)`＝締切なら「時間内に見つかりませんでした」。`NextEmptySearchStreak(auto)`＝自動の探索は数えず、鍵に `quick`。`NoteRunResult(hard, kept)`＝維持の実行は印を付けず、`load` で `SameResult` を消す。`HomeCardSectionsOf` の札は `CheckRev>0` のときだけ。分析の一文「必須0件」。`ScheduleView` のシートを開いたときの `Find(auto: true)`、案なしの「問題一覧」は足りない側の塗りがあれば `HyperlinkButton`（INV-09、`AttachFixSearch(primaryElsewhere)`）。C# のみ: `TourProblemLine`/`HardViolationRows` に `labelOf` を通す、`HomeView` の人員不足の札を 3 色（橙＝`MagiAccent.Orange`）。`Review3716Test` 新設・Review3698/3705/3711/3714 更新。
- 2026-10-17（Android 3.715.1 と同期・コードレビューの是正、画面のみ・出力不変）: WinUI `HomeView` の `_consultOpen` が「開く」のあと戻らず、2 回目以降の作成中も相談の一覧が出続けていた → `RenderConsults` の先頭で作成中でなければ false に。`CellSheetLogic.HomeHeadline` の未使用の `startDate` 引数を削除（Review3698/3714Test 更新）。
- 2026-10-17（Android 3.715.0 と同期・不要なテストと使われない関数の削除、出力不変）: 本番から呼ばれない `CellSheetLogic.HomeBadges`/`HomeMonthHeadlineOf`/`NextTourCell`/`PeekHeading`/`CountGapLine`、`GridDisplayMarks.StaffCountLines`、`MojibakeRepair.LooksMojibake` とそのテスト（`FairAndWeeklyAppearInTheStaffSheet`、`CountGapLineNamesCurrentTargetAndDifference` は `CountChipRowTextNamesTargetAndDifference` に改名して CountChip の行だけ残す、ほかは該当行）、Review3699/3703/3713/3714 の重複 assert を削除。`ViolationTour` は `ScheduleView.xaml.cs` が使うので本体とテストを残す（Kotlin 側は呼び出しが無く削除済み＝C# だけに残る）。`HomeMonthHeadline` const と `NextActionGuide.InvolvedWishes` は維持。
- 2026-10-17（Android 3.714.0 と同期・デザイン例の残り、画面のみ・出力不変）: `CellSheetLogic` に `ProblemLine`/`ProblemLineMax`（18）/`TourProblemLine`、`TourItem` に `Syms`/`DayMd`、`HardListRow.Line`、`HardListTitle`「残っている問題 N件」・`HardListStartButton`「直し方を見る」、`CellRuleLine`/`CellDetailButton`、`SettingsHeading`/`BudgetShortLine`/`BudgetChangeButton`/`EditTabHeading`/`EditTabLine`（`SettingsTimeTitle` は撤去）、`HomeMakeHeadline`「まだ作っていません」・`EmptyStateTitle`「データを開く」。`GuidedFixRules` に `ShortageWishButton`/`ShortageSkillButton`/`ShortageWishLanding`/`ShortageSkillLanding`、`NextActionGuide` に `C3wShortLine`・`WishKeepButton`/`WishConsultShort`/`WishHoldShort`、`WishTrialRow.C3wLine`。`AnalysisTriage` に `NoFixListButton`/`NoFixCloseButton`。`StopExplanation` の行き先の語を「組む時間を変える」に。WinUI: 必須の一覧の行は 1 行、案なしに「問題一覧」（巡回の先頭のセル）と「閉じる」、セルのシートはルールの 1 行＋「詳しく見る」、設定の見出し「設定」と組む時間の 1 行（仕上げの秒数はツールチップ）、編集の見出し「条件」＋1 行、作成中の相談の行に「開く」、なおし方に「希望を見る」「担当を編集」、希望の前日の行に「希望のまま」「相談」「保留」。
- 2026-10-17（Android 3.713.0 と同期・ユーザー提示のデザイン例に合わせた短い骨格、画面のみ・出力不変）: `CellSheetLogic` に `HomeHardPill`・`HomeMonthHeadline`（定数「今月の判断」。月の見出しの関数は `HomeMonthHeadlineOf` へ改名＝定数と名前が衝突するため）・`ShortageTag`、`ShortageHeadlineOf` は「10/10のAｱが1人不足」「配置 0 / 必要 1」、`HomeListButton`「必須を見る」・`HomePreDistButton`「配布前の確認」・`CreationDoneTitle`「作成が終わりました」、`HomeCardSectionsOf` は結果があれば札。`ChainFixPreview` に `PreviewCountLine`/`PreviewRowLine`、題「変更の確認」。`AnalysisTriage` に `NoFixTitle`/`NoFixLine`/`NoFixLineOf`/`AnalysisCountLine`、`RepeatedEmptyLine` 短縮。`ConsultList.Line`「相談中 N件（保留 M）」。WinUI: ホームの札は `HomeHardPill`、補助は `HyperlinkButton`、状態の文から「必須違反が N 残っています」を外す。変更の確認は件数と行を先に、残りは「詳しく」で開く。案なしの区画に見出しと 1 行。決定済みのボタンの語は変えていない。
- 2026-10-17（Android 3.712.0 と同期・見出し＋1 行＋主ボタン、画面のみ・出力不変）: `CellSheetLogic` に `ShortageRowLine`/`ShortageRowTag`/`ShortageRowNote`/`ShortageCardLine`/`SurplusShortReason`/`ForbiddenRunTag`/`ForbiddenRunCellsLine`/`WishRowHead` と定数（`DiagDetailsLabel` ほか）。`WishConflictSummary` は撤去。`AppliedLines` は「必須 N件→M件」と「次：」1 回（見ている問題の残りは 1 行目だけ）。`V6PortAnalyzer.ForbiddenChainHint` は文字列を定数にしただけ（出力不変）。HomeView: 人員不足カードの行は事実と札、見出しの説明・理由・内訳は「詳しく」（`OnCoverageDetailsClick`）、ぶつかっている希望の要約と段落を撤去、実行中は相談の一覧を隠し相談の 1 行は主カードに出す（Android と同じ）。ScheduleView: 案のカードの日ごとの人数と回数は「詳しく」の中。禁止の並びのカードは C# に無いので該当なし。決まっているボタンの語は変えていない。
- 2026-10-17（Android 3.711.0 と同期・ホームの主ボタンと自動の案探し・同じ結果の注記、画面とログのみ・出力不変）: `AnalysisTriage.HomeTargetLabel` は対象を前置き・18 字（`HomeButtonMaxChars`）を超えれば元の文言、主ボタンは `TextBlock`（MaxLines=1・省略記号）。`FindFixSuggestions(auto:)` を新設しホームの自動探索から渡す（ログ「案を探す（自動）: 全体」「案（自動）: …」＝操作の要約に数えない、探し直しも運ぶ）。作成完了で（状態指紋, 盤面指紋）が前回と同じなら「同じ結果（盤面指紋 …）」と `SameResultNoticeNow()` の 1 行（`HomeView.SameResultText`）。C# は editRev を持たないので照合は状態指紋＋盤面（`SameResultNote.StateKey`）。同じ依頼の 2 回続けての 0 件は `UiState.FixEmptyRepeatKey` と `RepeatedEmptyLine`（セルのシートだけ希望／設定の行き先ボタン）。Review3711Test（新規）・AnalysisTriageTest・Review3698Test。
- 2026-10-17（Android 3.710.0 と同期・ボタンの文言を 1 行に、文言のみ・出力不変）: 同じ文字列を写した（`CellSheetLogic` の状態の語・`AppliedNextButton`・`SoftPolishLink`＋新設 `SoftPolishNote`・`BulkClear`・`MultiFix`・`WishConflictLinkText`・`TopBarSaveFailed`・新設 `TopBarTourLabel`、`FixOutcomeText`・`AnalysisTriage`・`NextActionGuide`）。WinUI は氏名入りのボタンを `TextBlock`（MaxLines=1・省略記号）に、`RedraftNote`・`SoftPolishNoteText` を追加。Android の半幅・FlowRow・行ボタンの角丸は WinUI に同じ形が無いので対象外。Review3683/3693/3701/3703/3705/3707・CountShortageText・CellChangeReview の期待値を更新、ViewModels 871 件通過。
- 2026-10-17（古い Kotlin の写しを削除、ユーザー指示）: `tools/design_lint.py` はこの写しを検査していた（C# は対象外）ので、Kotlin のソースが無ければ P8（デザインシステム文書と実装の照合）を飛ばし、P10 の baseline を 0 に（P7 の文字化け検査は repo 全体のまま有効）。`app/src/main/java`・`app/src/test/java`（移植時点 3.464 前後の Android の写し 150 ファイル余り、どのビルドにも使っていない）を削除。外部レビューがこれを正の Kotlin と取り違えた（ABI 7・旧い重み・`Shift.role`/`Staff.id` なし等）。CI が使う `app/src/main/cpp`・`app/src/test/resources` は残し、`app/README.md` に用途を書いた。
- 2026-10-17（Android 3.709.0 と同期・早期終了の床を上限0込みに）: `PolishGate.FloorCountsUpperZero` を既定 true（Kotlin と同値。Android の実機データの計測で必須/合計/重み同一・300 秒→78 秒）。`V6PortAnalyzerCoverageTest` の既定の検査を更新。
- 2026-10-17（Android 3.708.1 と同期・ぶつかっている希望の要約、文言のみ・出力不変）: `CellSheetLogic.WishConflictSummary` の「うち計算では消せない N件」が人数の行の後ろにあり 7 人の内訳に読めたので、件数の行の括弧へ移して 2 点までにした（Review3707Test 更新）。Android の名字の欠け（Compose の行ボタンの丸い端）は WinUI に同じ形が無いので対象外。
- 2026-10-17（Android 3.708.0 と同期・画面文言を yomiyasu の規則で見直す、文言のみ・出力不変）: Kotlin の 34 行（35 か所）のうち C# に同じ文言がある 26 行を同文に写した（ダッシュつなぎ→句点、「件 減る」等の単位後の空白、「勤務表 CSV」の英字前後の空白、「＝」つなぎ、言い換えカッコ、「効く」「壊れる」、硬い漢語。`NextActionGuide`・`MagiViewModel.Csv`/`Persistence`・`PreDistributionCheck`・`PreRunCheckText`・`MonthMovePlan`・`GridDisplayMarks`・`AnalysisTriage`・`V6SanityPort.Build`/`Guidance`・WinUI `HomeView` の不足/過剰の見出し）。写さなかった 8 行＝C# に該当文言が無い: `AnalysisTriage.kt:152`（設定の見直しの where — problem 連結）、`CellSheetLogic.kt:524`（rr の残り文）、`MagiDashboardCards.kt:1013`（禁止の並びの残り見出し）、`MagiSetupCards.kt:155/165`（「──」装飾見出し。WinUI は ComboBox の区分名）、`MagiSetupCards.kt:490`（玉突きの余り時間の注記）、`V6RemainingScreens.kt:72`（基準色の見出し）、`Ws1Editor.kt:377`（休みの ON の注意）。ログ専用の「—」は据え置き。テスト期待値の更新: WishTrialCandidatesTest・MagiViewModelRelaxTrialTest・PreRunCheckTextTest・PreDistributionCheckTest・Review3698Test・Review3701Test・MagiViewModelCsvTest・RelaxTrialTest（エンジン）。
- 2026-10-17（Android 3.707.0 と同期・編集タブ① 月次条件の見出しカード、画面のみ・出力不変）: `CellSheetLogic.EditHeaderPlanOf`（`EditHeaderCounts`/`EditHeaderPlan`/`EditHeaderPrimary`/`EditHeaderSecondary`）・`EditBarSecondary`・`WishStaffSummary`・`WishConflictLinkText`・`WishApplyButton`・`ExtWishApplyButton`・`NeedApplyButton`・`ClearSelectionButton`・`WishOutOfScopeNote`・`ExtWishFailedText`・`WishConflictSummary`・`EditReturnLines`・`EditReturnProblem` と `EditScope*Note`/`EditNeedButton`/`WishConflictsButton` を足し、`EditReturn` に `Problem` を足した。`WishEntryCounts.Text` は「名」→「人」（Android の仮定に合わせる）。WinUI: `EditView` の `MonthlyCountsText`・`NextStepPanel` と月次条件の題を外し、先頭に見出しカード（題・副題・点 3 つ・「必要人数を編集する」・「ぶつかっている希望を見る」）、月次条件では区分の 1 行を隠す。点の希望・必要人数とボタンは `StartBringIntoView` で寄せるだけ（選んだ日は消さない）。着地の帯はスクロールの外に固定し、`MainWindow.GoEditLandingFrom` が必要人数の日なら人員不足の 1 文を 1 行目に入れる。下部バーは Q10（結果のあとに月次条件を変えたら＝`MainWindow.CondEdited` か `RanBeforeEdit` のときだけ塗り、パネルを開いている間はパネルの適用ボタンだけ Accent、それ以外は見出しのボタンが Accent）。希望の欄に職員の件数の行と `ShowWishConflicts` への文字ボタン、パネルのボタン文言、必要人数の欄に「例外 N件」、入力欄の「既定」→「標準」、例外 0 件なら一覧の見出しを隠す。`HomeView` のぶつかっている希望のダイアログに W-1 の要約。**C# での読み替え**: `condEdited` は Android の onEditEvent の代わりに EditView の月次条件の書き込み操作（希望・拡張希望・必要人数の追加／削除）で立てる。必要人数の「標準 N人 ›」のリンクは C# のカレンダーに標準のシートが無いので写さない（例外の件数だけ）。拡張希望の登録ボタンは同じパネルにあるので塗りにしない。`Review3707Test` を 1 対 1 で移植し、`ChecklistLogicTest` を「人」に更新。WinUI は CI でのみコンパイル。
- 2026-10-17（Android 3.706.0 と同期・設定タブの「組む時間を変える」、画面のみ・出力不変、既定 60 秒・範囲 10〜300 秒は不変＝HF77）: `CellSheetLogic` に `BudgetText`/`BudgetStatusLine`/`BudgetPresets` を足し、`PreRunPlanLine` は `BudgetText` を使う。`SettingsView` は組む時間のスライダーを状態の 1 行と Accent「組む時間を変える」（ContentDialog「組む時間を選ぶ」＋RadioButtons、候補でない今の値は「いまの値 N秒」、主ボタン「この時間にする」）に置き換え、保存失敗の間は時間の上に `HomeSaveFailedLine`＋Accent「もう一度保存する」を出してデータ欄の同じ文とボタンを隠し、「組む時間を変える」を既定スタイルへ落とす。`MainWindow` の下部バーは設定タブで外枠。C# だけ: S8＝同時に計算する数（旧 並列数）・仕上げ・ネイティブ加速を Expander「詳細設定（上級者向け）」へ移し、禁止連続の事前フィルタは Collapsed（設定値と配線は保持）、利き手は表示色のまとまりへ移す。S9＝`DataStatusText` を外す。Android の S5・S6（ボタンの動詞化・版表示の移動）は C# が既に動詞のため写さない。`Review3706Test` を 1 対 1 で移植。
- 2026-10-16（Android 3.705.0 と同期・分析タブの状態の段と主ボタン、画面のみ・出力不変）: `AnalysisTriage.AnalysisSummaryOf(ui, tourCount, fixResolved)`（`AnalysisSummary(Sentence, Points, Primary, PrimaryLabel)`、`AnalysisPrimary { Tour, Guided, None }`）と `IssueSettingsLabel(kind)` を足し、注記を「作成後も残っている項目です。設定を変えないと消えないものは上に分けています。」に。`UiState.FixResolvedUnion`（`FixResolvedUnion(OpsList, Schedule, Keys)`＋`Matches`）、`CellSheetLogic.ResolvedHardKeys`/`FixResolvedUnionOf`/`AnalysisFixResolved`。VM `RefreshFixResolvedUnion`（`MagiViewModel.FixSuggestions.cs`）は既にある deltaHard<0 の案だけを背景で検査して和集合を作り（探索しない・保存しない）、届いた時点で盤面か案が変わっていれば捨てる（Kotlin の collectLatest 相当）。WinUI: 分析タブのサマリー（A11 の件数・重みつきスコア・満足度）を一文・3 点・Accent の主ボタン 1 つに置き換え、札「計算済み／未計算」と末尾の実行中の注記・行末の「（構造的に残ると判定）」を外した。設定の見直しの行の「設定へ」は節の名（`IssueSettingsLabel`）を本文の下に全幅で。主ボタンを出している間は `MainWindow` の下部バーを外枠に（上部の札は押せるまま）。主ボタンの巡回は札と同じ先頭のシート、なおし方はホームの人員不足の手伝い。違反の場所の行は「勤務を開く」でそのセルのシートを開く（`OpenCellSheet`）。**据え置き**: Android の ConfirmRow の「勤務表でこの日を見る」に当たる日単位の行は C# の分析タブに無い（違反の場所はセル単位のみ）＝対応なし。計画の C# だけの行（A13 場所の族ごと 3 行・`DayText.Short`・行全体を押せる／A15 4 つのカードを HomeView へ／直し方の節の見出し「改善の提案」と自動探索）と A10（docs の書き直し）は、Windows でビルドできないまま大きく組み替える危険があるので次の便。テストは `Review3705Test`（Kotlin の 5 件を 1 対 1）と `AnalysisTriageTest` の注記の期待値。WinUI は CI でのみコンパイル。〔2026-12-26 追記: 4 つのカードをホームへ移す案は、2026-12-25 に「今月」の 1 画面にしたので済み〕
- 2026-10-16（Android 3.704.0 と同期・配布前の確認・作成前のシート・ダイアログの型、画面のみ・出力不変）: P-1 `PreDistRow` に `Primary` を足し、`PreDistributionCheck.Top`/`Details`/`PeriodLine`/`EdgeFoot`（Kotlin `preDistributionTop`/`preDistributionDetails`/`preDistributionPeriodLine`/`PRE_DIST_EDGE_FOOT`）。「対象」「月の境目」の行は外し、`HomeView.ShowPreDistributionAsync` は題の下に期間、上段（! は MagiErrorBrush）＋脚注、要調整と注記は `Expander`「詳しく」へ（主ボタンは「配ると決めて書き出す」のまま＝Q8）。R-1/R-3/R-4 `CellSheetLogic.PreRunConditionLine(floor, rerun, overCaps, pins)`・`PreRunProceedLabel(hasResult)`（Q3、`PreRunProceed` は削除）。`MainWindow.ShowPreRunCheckAsync` は条件の行の下に前回と同じ設定の一言、節の中のボタンは `HyperlinkButton`、戻り先の名前は `PreRunTitle`。`ReopenPreRun` は残る項目が無くてもシートを出す。G-3 緩める試算の主ボタンを `PrimaryButtonText` へ（塗りは 1 つ）。G-2 まとめて割当・希望／必要人数の選択の「キャンセル」→「閉じる」。G-4 `CellSheetLogic.ConfirmDialogPoints`/`ConfirmMaxPoints`(3) と共有の `Views/ConfirmDialog.ShowAsync`（既定 Close）へ EditView・AnalysisView の `ConfirmAsync` を委譲。G-1（`DialogOptionButton`）は C# では DefaultButton で既に推奨側が塗り＝対応不要。テストは Kotlin `Review3704Test` を 1 対 1 で写し、`PreDistributionCheckTest`・`CountShortageTextTest` を Kotlin と同じく更新。
- 2026-10-16（Android 3.703.0 と同期・人員不足の手伝いと変更の確認、画面のみ・出力不変）: `FixOutcomeText` に `GuidedStage`（Candidates/Chain/Blocked/Done）・`GuidedFixTitle`（段と日・記号／`CoverageShortfall` の 2 形）・`GuidedStatusPoints`（「いまN人／必要M人」「動かせる人がN人います」）・`GuidedCandidateLabel`（「山田さんを「A4」に入れる（休から）」）・`GuidedTourButton` を足し、`OtherHardAfterShortage` を「…が残っています」に。`ChainFixPreview` は `Title` を外して `Summary` を足し、`PreviewEffectLines`・`PreviewSummaryLine`・`PreviewPurpose`・`FillPreview` を写した（C# の `NewHard` は鍵の一覧なので `PreviewSummaryLine` は件数 `int?` を受ける。null＝未評価は同じ）。`ApplyChangeButton`「この変更を適用する」、`ApplyCountButton`「このNか所の変更を適用する」。VM は候補・玉突き・案の一覧（3.700.0 の争点カードもこの経路）の組み立てを `OpenPreview` 1 か所に集め、玉突きの経路でも `NewHard` と目的・対象の数の変化・前後の 1 行を埋める。`GuidedFixPlan.Title` は `StageFor(candidates)`／`TitleFor(candidates)` に置き換えた。WinUI: 人員不足の手伝い（`HomeView.ShowGuidedFixAsync`）は題を段ごと、状態を 2 点、候補を `GuidedCandidateLabel`（2 行まで）、設定へ行くボタンを Accent、終わりの段でほかの必須が残れば Accent の［残っている必須違反を順に見る（Nか所）］（`MainWindow.OpenCellSheet` で巡回の先頭のシート）。勤務表の日の印の `MenuFlyout`（`ShowShortageFixFlyout`）は同じ題・2 点・候補の行（8 人まで＋「すべて表示（ほかN人）」の下位メニュー、「押すと、当てる前に変更と影響を確認できます」の注記）にし、「玉突きなし」を外した。確認の画面は ApplyError の次に `Summary` を太字、効果の 1 行目と必須の行の太字を外し、doc コメントの「やめる」を「今は変更しない」に（計画 D-6）。`ScheduleView` の効果の 3 行は `PreviewEffectLines`。**G2-8 の描画を入れた**: `ScheduleCellVm` に `DashVisibility`/`DashBrush`/`CornerVisibility`/`CornerBrush`、セルのテンプレートに破線の `Rectangle`（StrokeDashArray 3,2）と右上の `Polygon` を押下フィードバックの手前に足し、`GridDisplayMarks.IsHardCellViolation`＝実線 3 の枠、`IsHeavySoftCellViolation`＝破線の枠、それ以外の要調整＝右上の角（旧は要調整も実線 1.5 で、凡例の「破線の枠」と食い違っていた）。凡例の見本も破線の四角と右上の角に揃えた。D-4（閉じるボタンを 1 つ）は C# では［別案を見る］が本文のリンクで別の動作＝据え置き（計画どおり）。テストは `Review3703Test`（Kotlin の 6 件を 1 対 1）と旧文言の期待値（`ChainFixPreviewTest`・`CountShortageTextTest`・`Review3682Test`・`GuidedFixTest`）。WinUI は CI でのみコンパイル。
- 2026-10-16（Android 3.702.0 と同期・勤務表タブの状態の 1 行とセルの確認シート、画面のみ・出力不変）: `CellSheetLogic` に `ScheduleStateMax`(23)・`ScheduleStateLineOf`（`ScheduleStateLine(Text, Hard, TourFirst)`、未作成／組んでいます／必須あり（次：M/D 名さん）／必須は人員不足だけ／必須 0 の 5 通り）・`CapStateLine`・`HardListTitle`・`HardListStartButton`「上から順に見る」・`CellSheetTitle`「このマスの確認」・`CellSheetTarget`・`CellSheetBadge`・`ShortSideFilled` を足し、`PeekHopelessAction` を `PeekSearchAction(mode, severity)`（問題のあるセルでは常に「変更案を探す」、主は 1 つ＝INV-09）に置き換えた。WinUI: 人員不足の帯（`ShortageBanner`）を状態の 1 行 `StateLineButton`（必須は赤、押すと巡回の先頭のセル）に。必須違反の一覧は題に単位ごとの件数、先頭に Accent の［上から順に見る］。セルのシートは題「このマスの確認」＋札（`AnalysisView.TagChip`、巡回中は「必須 2/5」）と対象の行（「現在の勤務」の行は外した）。ちら見は 1 行目＝対象、2 行目＝札＋`status.Cause`、シフト行の下に全幅の Accent［変更案を探す］1 つ（印の非同期を待たない）。足りない側の人探しはセルに別の問題があれば外枠、そのとき「変更案を探す」が主。［自分で勤務を選ぶ］・前日／翌日・閉じるは文字ボタン（`HyperlinkButton`）。**C# だけ**（計画 ui8s_plan 3.696.0 の行）: G2-2 `FilterTitle` を「要確認 Nか所」、`NavLabel` の違反を「違反 –/N」「違反 k/N」（Kotlin の下部バーと同じ）／G2-9 上段の［元に戻す］［やり直す］を外しシェルのボタンに一本化（シートの［↶］は残す）／G2-8 は判定だけ写した（`GridDisplayMarks.IsHardCellViolation`・`HeavySoftFamilies`・`IsHeavySoftCellViolation`、テストは Kotlin `exactFamilyMatchAgreesWithLegacySubstringRule`）。**据え置き**: G2-8 の描画（重い要調整の破線枠・軽い要調整の右上の角・凡例の見本）は次の便＝2026-10-16 の Android 3.703.0 同期で入れた（凡例の「破線の枠＝要調整（重）」とセルの実線の食い違いもそこで解消）。テストは `Review3702Test`（Kotlin の 6 件を 1 対 1）と `Review3699Test.AllBlockedPeekOffersOneSearch` の更新。WinUI は CI でのみコンパイル。
- 2026-10-16（Android 3.701.0 と同期・保存の失敗を 8 秒で知らせる／上部の札の狭い幅、画面のみ・出力不変）: `CellSheetLogic.TopBarSaveWord(SaveState)`（失敗のときだけ「自動保存できていません」）を `MainWindow` の札の左に error 色の `SaveWordButton` で出し、押すと保存の失敗のダイアログ。`SaveFailNotifier.OnResult(ok, retried)` が VM の `_autoSaveOk` を置き換え、成功から失敗に変わった瞬間に `UiState.SaveFailDialog=First` を 1 回、失敗中の `RetrySave()` も失敗したら `Again`（題 `SaveFailDialogTitle`「まだ保存できていません」）。ContentDialog は主［もう一度保存する］（DefaultButton=Primary）・閉じる［閉じる］、`ShowSaveFailDialog()`／`DismissSaveFailDialog()`。通知 `SaveFailedNotice`・ホームの行 `HomeSaveFailedLine`・ダイアログ本文 `SaveFailDialogBody` は Kotlin の「端末」を「PC」と言う。`HomeStatusLines(..., saveFailed)` は保存の行を段に関係なく先頭に置き 2 行まで、ホームは状態の行に外枠の［もう一度保存する］（作成の行の中の再試行は外した）。反映の帯の再試行は失敗中だけ Accent。勤務表 CSV の書き出しに失敗したら配布前の確認を開き直す（`CsvExportReopensPreDist`、`SettingsView.ExportCsvAsync` は `bool?` を返す）。TB-4 は `TopBarNarrowDp=396`／`TopBarStatusWrapped` の文言だけ写す（窓の幅を変えられるので札の下の行へ畳む描画は持たない）。Q5 により保存の失敗の段（SaveFailed）は足さない。決定 A4: 休は特別扱いしない＝covO はそのまま数え、隠さない（避けたいなら休の人数を空欄にする）。テストは `Review3701Test`（Kotlin 1 対 1）と `MagiViewModelPersistenceTest.SaveFailDialogOpensOnceOnFailureAndAgainOnFailedRetry`。
- 2026-10-16（Android 3.700.0 と同期・D03 争点カード（推奨A／案B）、画面のみ・出力不変）: 日の人員の不足（単一の枠）を見て段の案（T1/T2）を出すとき、一覧の上に争点カードを置く。`CellSheetLogic.ContestCardOf`（Kotlin `contestCard`）が主一覧（T1+T2 の順のまま）から対象を直す案の上位 2 件を推奨A／案B にし、理由は推奨A だけ（`CountEffect.AfterNote`＋`GapLine`）。`ContestOption`/`ContestCard` record、`ContestAButton`「推奨Aで進む」（Accent）／`ContestBButton`「案Bにする」は各案の「変更内容を確認する」と同じ `PreviewFix` へ。小さな覗き（quick）には出さない。テストは `Review3700Test` を 1 対 1 で写した。
- 2026-10-16（Android 3.699.0 と同期・画面精査の是正、画面のみ・出力不変）: A1 日から開いた変更案の一覧はその日のセルに触れる案だけ（`CellSheetLogic.ListableFix(t, board, ops, day)`・`FixListDay(focus)`、`ScheduleView.AttachFixSearch` の `shown`）。A2 見ている問題を減らさない案は一覧に出さない（T3 の畳みを `ListableFix(target, …)` で絞る＝適用の門と同じ既存の `ImprovesTarget`。対象が無く族の判定だけのときに限り「別の問題を改善する案」を畳んで出す）。A3 過剰の 1 人を移す案の題 `SurplusMoveTitle`「X さんを A から 休 へ移して過剰を減らす」。A5 ちら見で候補が全部 ⚠ なら「変更案を探す」1 つ（`PeekHopelessAction`・`PeekSearchButton`。C# の印は非同期なので `FillPeekMarksAsync` の後で上の行に足す。押すと大きく開き、このセルの変更案の一覧を開いた状態から始める＝`_searchOnOpen`）。D08 下書きの確認に前後の必須（`FixExplain.DraftConfirmText(hard, after)`。`GenerateSmartInitial` は確認の前に下書きを 1 回作って `_pendingDraft` に設定と盤面の指紋つきで持ち、置き換えで指紋が同じならそれを使い、違えば作り直す。確認の文は非同期に出る＝`LastDraftPreviewTask`、既存の `AsksBeforeReplacingAnExistingBoard` はそれを待つ形へ）。下書き直後の主ボタンは「勤務表をつくる」（`HomePlanKind.Draft`・`HomePlanOf(…, draft)`・`HomeDraftStatus`・`UiState.DraftStage`＝`PushReportAsync` が runLabel から立てる、ホームは `DraftStage && EngineRan`）。**A4（休の必要 0 の過剰）は Android でも未変更**＝covO の数え方（評価）の変更で HF77 の利用者判断待ちのため触れていない。テスト: `Review3699Test`（Kotlin の 6 件を 1 対 1）。WinUI は CI でのみコンパイル。〔2026-12-26 追記: 2026-10-16 に「数え方は変えない」と決まった（Android の記録）〕
- 2026-10-16（Android 3.698.0 と同期・「8秒理解UI 第2便」＝ホームの主カードを 見出し → 状態 2 行 → 主ボタン 1 つ に、画面のみ・出力不変）: 並びの純関数 `CellSheetLogic.HomeCardSectionsOf(plan, ui)`（`HomeSection` 12 区画、実行中は進捗だけ、でき具合は結果があるときだけ、主ボタンが分析へ行く段では「ほかの問題を見る」を出さない）・見出し `HomeHeadline`/`HomeMonthHeadline`（番号②③を外し「2026年10月の判断」）・札 `HomeBadges`（INV-07）・状態 `HomeStatusLines`（2 行まで）・人員不足の 1 文 `ShortageHeadlineOf`（`ShortageHeadline(Headline, Status, Badge)`）・段の対象 `CreationNextTarget`（INV-01、`CreationTopLines(next, kept, headlineTarget)`）・語（`ReviewChangeButton`「変更内容を確認する」、`HomeListButton`、`HomePreDistButton`、`PreDistTitle`、`HomeScheduleHelper`、`HomeSoftNote`、`HomeOthersButton`、`InterruptedTitle`、`EmptyStateTitle`、`EmptyStateSubtitle(loading)`）を Kotlin と同じ文字列で。`Review3698Test`（7 件）。WinUI: `HomeView.xaml` は区画を `HomeCardSectionsOf` の正順で静的に置き、`RenderNextAction` が区画ごとの表示と中身だけを決める（Kotlin の `for (sec in sections) when (sec)` と同値＝Kotlin の並びは常に正順の部分列）。人員不足の手伝いの 1 文は `ShortageHeadlineOf(target).Headline`、配布前の確認の題は `PreDistTitle`、分析の案のボタンは `ReviewChangeButton`。探索中（Searching）はカードの中の「やめる」で止め、下部バーはホームでは `!Running` のあいだ外枠のまま（INV-09）。空状態は読込中（`Running && !Loaded`）に補足を 1 文にして 3 つを押せなくする。**C# だけ**（Android に同型が無い部分、計画 ui8s_plan 3.694.0 の行）: S0-5 未読込では下部バー `BottomBar` を Collapsed・`EmptyOpenButton` を Accent／HN-10・Z-6 札「組み立て／完成／未完成」を撤去し Kotlin の `HomeBadges` へ／HN-12 `MessageText` を撤去（`Ui.Message` はシェルの InfoBar、読込中の 1 文は空状態の補足）／HN-13・CR-4 `MakeButton`・`BackgroundButton`・`StopButton` を外し、背景実行は `SettingsView` の「バックグラウンドで勤務表をつくる」（説明に「最適化」を使わず「ウィンドウを閉じると止まります」）へ、`BigButton` を Accent／HN-14 `CreationResultCard` を撤去し作成の行は `NextActionCard` の上端 `CreationHost`／Z-5 完成の前後比較（`RunSummary`）は主ボタンの下の本文の大きさ、「担当できない希望」→「担当外の希望が N 件あります。」／ページ見出し「ホーム」を外す（シェルの上部バーが持つ）／A16 分析の未読込は同じ語の空状態カード（`EmptyCard`、開く操作はホームへ誘導するだけ＝`AnalysisView` は `MainWindow` を持たないため 3 ボタンは置かない）。Android の帯（`InterruptedBanner`・`ImportGuidanceBanner`）は C# に無く対応不要。WinUI は CI でのみコンパイル。
- 2026-10-16（Android 3.697.0 と同期・操作ログで人間の迷いを読む、出力不変。Android では 3.695.0 として実装し、3.696.0 が先に main へ入ったため 3.697.0 に繰り上げ）: 画面の操作を操作ログへ。`OpLogText` に `UiOp`（抽象 record: `Tab`/`TourStart`/`TourEnd`/`PreRunOpen`/`PreRunCheckConditions`/`PreRunClose`/`PreDistOpen`/`PreDistExport`/`PreDistBack`/`GuidedOpen`/`GuidedClose`）・`UiLine`・`TabNames`・`CellChangeLine`/`EmptyCell`/`CellsChangeLine`・`DraftReplaceLine`・`FixOriginAll`/`FixSearchStartLine`/`FixSearchEndLine`・`PreviewOpenLine`/`PreviewDismissLine`/`ConsultKeepLine`/`WithSeenSeconds`・`HesitationHead`/`RightAfterMs`/`Hesitation`（record）/`HesitationOf`/`HesitationSummary`（Kotlin の `hesitation()` は型と同名のため C# では `HesitationOf`。文字列は Kotlin と同一）。VM: `LogUi(UiOp)` の 1 入口（同じタブの連続・開始の無い巡回の終了・案を当てたあとの「閉じる（適用なし）」は捨てる＝`_loggedTab`/`_tourTotal`/`_guidedApplied`）。`SetCell` は「編集: 名 N日 → 記号」を「手で変更: 名 M/D 前→後」（空欄は「空」）、`SetCells` は「一括編集: Nマス → 記号」を「手で変更: Nセル → 記号（一括）」に置き換え。`GenerateSmartInitial` の「下書きで置き換え（確認済み）」は完了行の後へ移り「: 必須 a件→b件」（置き換える前の `BestHard` を Core へ渡す）。`RunV6FullOptimize`/`ReopenPreRun` で `PreRunOpen`、`DismissPreRun(how)`（開いていなければ書かない）。`FindFixSuggestions` の前後に「案を探す: 起点」（対象＝`FixTargetLabel`、職員＝氏名、無ければ「全体」）と「案: N件（S秒）」/「案: なし（S秒）」。確認の画面を開く 3 か所（`PrepareShortageChainFix`・`PreviewFixSuggestion`・`PreviewFix`）で `NotePreviewOpened`＝「変更の確認: 開く ラベル」と開いた時刻、`DismissChainPreview(afterConsult)` で「変更の確認: 今は変更しない ラベル」（相談に残してからは出さない）、`AddConsult` で「相談に残す: ラベル」、`ApplyFixSuggestion` の fromPreview で末尾に「 ・ 案を見てから N秒」、`ResolvePendingGuidedFix` で `_guidedApplied`。`ExportLogs` は状態行の後に「==== 操作の要約（迷いの指標）====」6 行、`ExportLogsJson` に `hesitation` オブジェクト（`longestGapMs`/`medianSeenSec` は無ければ null、`longestGapFrom`/`To` は空白があるときだけ）。WinUI: `MainWindow.ShowTab` で `Tab`（Tag→番号は `TabTags`）、つくる前の確認は閉じる／「条件を確認する」（Secondary か着地のリンク）を区別、`ShowChainPreviewAsync` の相談は `DismissChainPreview(afterConsult: true)`、`HomeView.ShowGuidedFixAsync` は枠ごとに `GuidedOpen`・閉じたら `GuidedClose`（候補か着地を押して閉じた場合は出さない＝Android の `onDismiss` 経由でない閉じ方に相当）、`ShowPreDistributionAsync` で `PreDistOpen`/`PreDistExport`/`PreDistBack`。巡回の開始・終了（`TourStart`/`TourEnd`）は Windows 版に Android の `tourActive` に当たる状態が無い（セルのシートの「次の違反 ▶」で回る）ため VM 側の入口だけ移植し、画面からは呼ばない。出力不変の理由: 追加は LogOp・純関数・時刻の記録だけで、盤面・採点・探索・採否・乱数に触れない。テスト: `Review3697Test`（Kotlin の 6 件を 1 対 1）。既存の `MagiViewModelEditingTest` 2 件の期待行を Kotlin と同じく置き換え後の文へ、`MagiViewModelFixSuggestionsTest.PreviewFixSuggestion_SingleOpShowsThePreviewThenAppliesOnConfirm` の正規表現は末尾の「案を見てから N秒」を含める形へ（815 件 pass）。
- 2026-10-16（Android 3.696.0 と同期・端末報告 3 件、画面のみ）: ①「相談中」の札の隣に「取り消す」（`HomeView.ConsultedChip`＝`ConsultButton` の積み済み側、つくる前の確認の行は押した場で「相談」⇄「相談中＋取り消す」を置き換える）。VM `CancelConsult`＝一覧から外すだけで、`RemoveConsult`（済＝確認した記録）とは別の通知・別のログ行「相談を取り消しました: 対象」。②ぶつかっている希望の行は文を全幅・「希望のまま」の札をその下（Android で札を右に並べると名前の先頭が欠けた）。③実行中は診断の束（`CopilotCard`・`CoveragePanel`・`AlternativesPanel`）を畳む（前の盤面の説明が途中経過の下に長く並んだ）。相談中カードの行は文を全幅にし操作を下の 1 行へ。テスト: `ConsultListTest.ViewModelCancelsByItemWithoutMarkingDone`。
- 2026-10-16（Android 3.694.0 と同期・端末ログの強化、出力不変）: 端末ログで G1〜G8（期間と名簿・改善手の盤面・盤面の出どころ・容認採用の内訳・不足の根拠・開始時の設定・捨て件数・盤面指紋）に答える行を足した。L14 `OpLogText`（`Hex16`・`Period`・`Keys`・`Dropped`・`DropNote`・`Note`・`OpLogCap`）と `StateFingerprint.OfBoard`（`MagiViewModel.BoardKey` は委譲、式は同じ）。L9 `LogOp` の上限を `OpLogText.OpLogCap`（1000 のまま）に・捨て件数 `_opLogDropped`・記録の開始時刻 `_opLogStartedAtMs`。L8 `ExportLogs` の状態行の直後に「期間=2026-10-01〜2026-10-31（31日） ・ 状態指紋=… ・ 盤面指紋=…」（勤務表がなければ「期間=なし」）、見出しの直後に「※この記録は yyyy/MM/dd HH:mm:ss からの分です。上限1000件を超えて捨てた古い操作は N 件です。」（「実行#」を含めない）、`_opLog` の読みを `_opLogLock` の内側へ、JSON に `startDate`/`endDate`/`stateFingerprint`/`boardFingerprint`/`opLogStartedAt`/`opLogDropped`。L1 「最適化 開始」を `BeginBoardJob` の後（#N 付き）へ移し「 ・ 期間=… ・ 職員=N名 ・ 状態指紋=… ・ 盤面指紋=…」（`RunInputWords`、背景の開始行も同じ）。L12a その直後に「設定の開始時: ネイティブ加速（設定）=… / Kotlin照合（設定）=… / … / 回数連鎖研磨=…」（`TuningTelemetry.StartLine`、語は `ToggleWords` で「設定の効き」と共用、停止・失敗の実行にも残る。背景にも出す）。L2 「初期解生成 開始 ・ 期間=…」（#N 付き）と完了行の末尾に生成した下書きの盤面指紋。L3 「最適化 完了 … ・ 盤面指紋=…」（採用後の `_currentSchedule`）。L4 改善手を断る 2 分岐に W「改善手を見送り: ラベル（案を出したときと違う: 盤面指紋 案=… 今=… ・ 状態指紋 案=… 今=…）」「…（案の出どころが違う: 画面の理由文）」（画面の message は不変）。L5 「改善手を適用: …（必須 a→b・合計 c→d） ・ 期間=… ・ 盤面指紋=前→後 ・ 状態指紋=…」。L6 「読込 N名/M日/Kシフト ・ 期間=… ・ 状態指紋=… ・ 盤面指紋=… ・ 取得元=起動時の復元｜利用者の読込」（`fromRestore` を `LoadAsyncCoreAsync` へ渡す。ファイル名は記録しない）。L7 「期間変更: … ・ 要求期間=…」（`Ws1Ops.ResizeDays` は純関数なので LogOp の前に取り、同じ結果を `ApplyStructure` へ渡す）。L10 `SearchStrength.Flags()`（`Apply` と表示の単一の源）と「設定変更: 探索の強さ → じっくり（結合探索を粘り強く=ON・禁止連続の崩し範囲=ON・回数連鎖研磨=ON・公平化/適切回数の他ソフト許容(6%)=ON）」。L11 `TuningTelemetry.NoteTolerated`（`ToleratedBetter` の既存の加算の隣で、判定に使った値を渡すだけ。保持は先頭 `ToleratedNoteCap`=5 件、総数は既存の計数、`Reset` で空）。L12b 「設定の効き」の直後に MirrorLog（tag「容認採用」、本文「1/3: apt 件数 4→3 ・ 合計 120→118 ・ 必須 0→0 ・ 容認 1.8 ・ 素の差 +5.0 ・ 実効差 -1.8」、6 件目以降は「ほか N 件（先頭 5 件のみ）」、小数は InvariantCulture）。L13 CoverageDiag の枠行の末尾に「（根拠: 日の証明／希望固定を含む人数の不足／担当できる人数の不足／試した入れ替えの範囲、証明ではない）」（`CoverageDiagnosis.ShortfallBasis`、`DayProof`・`Verdict`・`WishPinned`・`BlockedNow`・`SearchMiss` の値だけで決める。既存の語は不変）。出力不変の理由: 追加は LogOp・MirrorLog・純関数・記録・委譲だけで、盤面・採点・探索・採否・順序・乱数に触れない。L11 は容認採用の分岐の中で計算済みの値を渡すだけ（戻り値と判定式は不変、満杯後は既存の加算だけ）。L4 は `ob != 0` のとき盤面が違っても `StateKey` を 1 回計算する（旧は短絡で省いた。利用者操作の断りの経路で、判定の真偽は同じ）。L7 は `ResizeDays` を先に呼ぶだけで適用は同じ値。迷った判断: 容認採用の行は VM の「[I] tag: message」で「容認採用: 1/3: …」と出る（本文側に「1/3:」を置く）、`ToleratedNote` に必須の前後も持つ（行の「必須 a→b」のため）、背景実行にも「設定の開始時」を出す。テスト: `OpLogTextTest`（新規）・`StateFingerprintTest`（OfBoard の golden `ed03fffa6bc6c427`＝Kotlin と同じ盤面・同じ定数）・`MagiViewModelCsvTest` +4・`MagiViewModelOptimizeTest` +2・`MagiViewModelSmartInitialTest`・`MagiViewModelFixSuggestionsTest` +2・`MagiViewModelPersistenceTest` +1・`MagiViewModelWs1Test`・`MagiViewModelTest`・`MagiViewModelBackgroundTest`・`AptFairPolishToleranceTest` +3・`PolishRobustnessTest` +3・`V6PortAnalyzerCoverageTest` +4。既存の文言照合（`操作ログ（新しい順 N件…）`・「実行#」の不在・`改善手を適用: テスト改善手（必須 7→6`・`期間変更: 7日 → 10日`・`— 充足不可:`・`設定の効き` タグ）は維持。
- 2026-10-16（Android 3.693.0 と同期・「8秒理解UI 第1便」、出力不変）: 必須違反の数は件と人を足さない（INV-07）を実行中の札（`AnalysisTriage.RunningBadgeLabel`「組んでいます 必須1件・2人」、必須 0 は「組んでいます」。旧「実行中 必須5」と「{InitSoft}→{BestSoft}」の枝を撤去）・反映の帯の次の一歩（`CellSheetLogic.AppliedNextButton` の か所の数を巡回できる項目数 `tourCount`＝上部の札と同じ `DisplaySnapshot.TourItems`、無ければ `HardViolationItemsFor` で数える）・適用の通知（`FixOutcomeText.Applied` に `beforeBreakdown`、「必須違反 1件・2人→1人」）へ。分析タブの場所の「ほか N件」→「ほか Nか所」。同じ画面のコロンを全角に（`NextActionGuide.FixImpactLines`「必須違反：」「増える要調整：」、`RelaxTrialText.HardLine`）。テスト: `Review3693Test`（新規）、`CountShortageTextTest`・`FixOutcomeTextTest`・`NextActionGuideTest`・`ChainFixPreviewTest`・`ConsultListTest`・`MagiViewModelRelaxTrialTest` の期待値。C# だけの 10 件（Kotlin に対応なし）: C1 ホームの要約行「満足度…・必須違反…・合計…」（`HomeView.SummaryText`）を撤去（Kotlin は撤去済み、必須の合計は単位が混ざる）、分析タブの「違反の内訳」節（全部「件」）を撤去（単位つきの要確認の一覧が同じ内容を持つ）／ C2 禁止の並びの診断から英字符号 (c3n) を外し、ボタンを「この並びの禁止を解除」＋ContentDialog「禁止の並びを解除しますか？」（解除する／解除しない、既定は閉じる）で確認してから `RelaxForbiddenRule`、日付「N日目〜」は `DayText.Range` の実日付の範囲へ（`AnalysisTriage.HardDetail` と同じ式）。節の説明文も「緩める」→「解除する」に合わせた／ C3 担当外の希望の一括クリアは ContentDialog「担当外の希望をまとめて消しますか？」（まとめて消す／消さない、Kotlin `SettingIssuesCard` と同じ本文）で確認し、ボタンは一覧を開いているときだけ出す／ C4 編集タブの「選択した日を未設定に戻す」は確認なしで消していたので、Kotlin の希望の一括操作と同じ確認（「N件の希望を消しますか？」希望を消す／消さない。消える希望が無ければ確認せず VM の「消す希望はありませんでした」）を出し、Content を「選択した日の希望を消す（N件）」（N＝選んだ日の数）・文字色を `MagiErrorBrush` に／ C5 並び替えの説明「ドラッグで並び替え（Android 3.515.6 同期…）」（開発者向け）を「行を長押しして上下に動かすと並びを変えられます。」に（2 か所）／ C6 ルールの種類の ComboBox の固定項目（「窓の要件（cons1）」等）を `_vm.ConstraintFamilies()`・`SkillConstraintFamilies()` の Title から作る（`EditView.SyncConstraintFamilyItems`、Tag＝Key、選択は Key で保つ）＝一覧・違反チップと同じ語で英字符号を出さない。職員の「スキルグループ（cons41s/cons42sの対象。…）」も符号を外す／ C7 編集タブの断り 6 か所「最適化の実行中は…を変更できません。終わってからにしてください。」→「勤務表づくりの実行中は…を変更できません。終わるか「やめる」を押してから、もう一度お試しください。」（VM の `BusyEditMessage` と同じ形）／ C8 終了確認の題を問いの形「計算を中断して終了しますか？」、本文「閉じると、実行中の計算（バックグラウンドを含む）が止まります。」／ C9 配布前確認の既定ボタンを Primary（塗りが「戻る」に付いていた）／ C10 不足枠の候補ボタンの MinHeight 44→48（他の操作と同じ最小高さ）。WinUI のビルドは CI で確認。
- 2026-10-15（Android 3.692.0 と同期・人員不足の診断の根拠を揃える）: `ConstraintMus.DayShortProofs`（日の証明のコアのシフトと最大マッチングの不足数、`DayDeficit` に分離）を `DiagnoseShortfalls` の末尾で読み、その日の不足の下限ぶんを `Infeasible`・`DayProof=true`・理由 `DayProofReason`「この希望と上限のままでは埋まりません…」へ。残存分析の covU 壁の理由は `CovUWallWhy`（「実証済み」は証明つきだけ、`SearchMiss` は「試した入れ替えでは埋まらなかった」）。HF70 に「（うち人員不足 N 件はこの希望と上限のままでは埋まらない）」（`V6PortAnalyzer.DayProofCovU`）。`PolishGate.FloorCountsUpperZero`（既定 OFF・測定待ち）で早期終了の希望衝突の床を上限0込みに。下書きの置き換えの確認を操作ログに（「下書きで置き換え（確認済み）」／「下書きで置き換えない（確認で取りやめ）」）。テスト: `V6PortAnalyzerCoverageTest` +5、玉突きの 2 件は日の証明が立つ盤面として期待値を更新、`MagiViewModelSmartInitialTest`。
- 2026-10-15（Android 3.691.0 と同期・画面の文言の仕上げ、文言のみ）: VM の断り（`BusyEditMessage`・設定変更の断り・回数の断り・読込/元に戻すの断り「…押してから、もう一度お試しください」、案の適用「案をもう一度作ってください」）と CSV 取込の失敗（`CSV取込失敗:`・`〜の取込失敗（…）` → 「〜を取り込めませんでした。原因。次の行動」、書式の「ご確認ください」→「直してから、もう一度取り込んでください」）を Kotlin と同じ文に。`CsvPartialImport.CancelLabel`「取り込まない」。WinUI の ContentDialog: 確認の題を問いの形（「読める部分だけ取り込みますか？」「…月 に移りますか？」「案Nを反映しますか？」「どちらとして取り込みますか？」）、閉じるボタンを動詞の否定（置き換えない・終了しない・反映しない・移らない・作成しない・取り込まない・削除しない・縮めない）、確定のボタンを動詞（削除する・破棄する・期間を縮める・担当外も含めて反映する・上下限を解除する・確定する・新規作成する・勤務表として取り込む・希望シフトとして取り込む）、自動保存の失敗の行と凡例の文。Android の表（`docs/history/l10n_3.691.0.md`）のうち C# に該当画面が無いもの（シフト色の取込・目標の全リセット確認・担当外の希望の一括クリア確認・スキルグループの OK など）は対象外。テストの期待値（`MagiViewModelCsvTest`・`MagiViewModelSmartInitialTest`・`CsvPartialImportTest`）。WinUI のビルドは CI で確認。
- 2026-10-15（Android 3.690.0 と同期・適用経路の強化）: `FixApplyGate.FamLabel` の既定を「必須条件」に（internal、`MirrorKeys.Hard` の全族が固有の名前を持つテスト）、KDoc を実装どおりに。`PreviewOrApplyFix` → `PreviewFixSuggestion(s, originBoard, originState, fixTarget, globalPolish)`（WinUI の呼び出しはホーム・分析の 2 か所で `globalPolish: true`）。`ChainTarget.FixTarget/GlobalPolish`（相談はセッション内のみ）、`PreviewShortageCandidate` と玉突き（`PrepareShortageChainFixCoreAsync`）は不足枠の `FixTarget` を持つ。`ApplyFixSuggestion` は bool を返し、確認の画面からの適用は指紋 0 を断る（`CellSheetLogic.FixOriginRefusal`）、対象も `globalPolish` も無い案を断る（`FixTargetRefusal`）。`ApplyChainPreview` は成功時だけ閉じ、断られたら `ChainFixPreview.ApplyError` を付けて出し直す（WinUI は ContentDialog が閉じたあと `PropertyChanged` で再表示、先頭に理由をエラー色で）。ホームの段は `CellSheetLogic.HomePlanOf`（`HomePlanKind`/`HomeAction`、純関数）で決め、`HomeView` は段ごとの文言と色だけ。テスト `Review3690Test`・`ScheduleWriteSitesTest`（ViewModels の勤務表の書き込みを囲むメソッド名の許可リスト）・`MagiViewModelFixSuggestionsTest` +2（指紋なしは断り確認の画面を残す・対象なしは断る）、既存の `ApplyFixSuggestion` のテストは `globalPolish: true`。WinUI のビルドは CI で確認。

- 2026-10-15（Android 3.689.0 と同期・画面の文言を読みやすく、文言のみ）: yomiyasu の提案 34 件のうち C# に同じ文言があるものを同じ書き換えに（CSV 取込の期間・保存の断り・試算の適用・実行中の設定変更・職員名の照合・トリアージ・ルールのヘルプ・相談の一覧・なおし方・元に戻す・ホームの「解消する場合があります」「勤務している人」・勤務表の「試せます」・人員の余裕の説明・設定の注記・削除確認の「使うルール」）。C# に対応のない文言（Android の通知・バブル・作業ブランチの設定注記・職員の一括入力など）と通知チャンネルの表示名は移植なし。C# の VM の「バックグラウンド最適化…」は Android の VM と同じ文言のまま。削除確認は C# の文に「評価対象から外れます」が無いため前半だけ。
- 2026-10-15（Android 3.688.0 と同期・画面の「探索」をふつうの言葉へ、文言のみ）: 「探索 N分」「探索時間」→「組む時間」（設定・止まり方の説明・再作成の確認）、「探索中…」→「探しています…」、「探索を止めました。」→「探すのを止めました。」、「探索の強さ」→「探す強さ」、「今回の探索では」→「今回探した範囲では」、「探索範囲内で改善なし」→「探した範囲で改善なし」、「探索を早めに終了しました」→「組むのを早めに終えました」、分析の詳細「探索は希望を動かしません」→「勤務表づくりは希望を動かしません」。`docs/operator_ux.md` §2 に行を追加。CI: `design-lint.yml`・`native-parity.yml` に Android a2f2d32 と同じ gate ジョブ（compare API で作業ブランチの push が main と同一・後れなら飛ばす＝取り消された重複実行が main のコミットに ✗ を付けない）。ホームの段階バッジ「探索」（WinUI だけの表示）は Android に対応がないため据え置き。
- 2026-10-15（Android 3.680.0 と同期・後処理の出力不変の無駄取り）: `ApplyBlockRotationPolish` で `DeltaEvaluator.ReportKey` が現最良に勝てない 3 者回転を checker の前に捨てる（`PolishGate.RotationDeltaPrescreen`、基準盤面でキーが正式評価と一致しなければフル評価へ戻る）／`RunPostOptimization` の巡回研磨で、乱数種を取らないパス（C1厳密窓・C3SequencePolish・BlockRotationPolish・アンカー窓交換・希望島・ブロック交換・C2Polish・C42FlowPolish）が前回と同じ盤面で採用 0 なら結果を再生（`PolishGate.RoundPassMemo`、締切で打ち切った呼び出しは記録しない）。どちらも既定 ON・出力不変。C# だけの差: `Chain.Timed` の doc コメントが `MemoHit` の上に重ならないよう位置を直した（Kotlin は KDoc が 2 つ続く形）。テストは Kotlin の `PostWasteRemovalTest` と 1 対 1（乱数は `JavaRandom(23)`＝Kotlin の `Random(23)` と列は異なる）。
- 2026-10-15（Android 3.681.0 と同期・外部レビュー指摘の修正）: `SettingIssue.WishShift`（診断時の希望）を持ち、希望が変わっていたら `SettingFixLogic.Apply` は取り消さず `WishChanged` の文言を出す／人員不足の候補と診断（`V6PortAnalyzer` の capacity・内訳、`C1Display.Changeable`）を `MayPlaceAt`（拡張希望で禁止の日を除く）、候補は純関数 `CellSheetLogic.ShortageCandidates` に移し手動固定・上限到達を除外／玉突きが見つからない枠は断定せず `ChainNotFoundInTried`、分析の一文も同じ／半自動修正の候補は直接書かず 1 セルの CHANGE 案として `PreviewShortageCandidate`→`PreviewOrApplyFix`（押下後の無効化は廃止、閉じたら `_pendingGuided` を消す）／探索を止めたら `FixCancelledKey`＝`FixPanelState.Cancelled`「探索を止めました。」＋［もう一度探す］、締切打ち切りの NoFix にも同じボタン／確認の画面に見ている問題の前後（`FixTargetReviewName`）と「このセル自体の違反はありません」、残る差は `RemainingGapLine`（単位つき）／`StateFingerprint` に職員 ID／職員×シフトのダイアログはグループの目標も「変更を適用」で確定。テストは Kotlin の `Review3681Test` ほか 1 対 1。
- 2026-10-15（Android 3.687.0 と同期・外部監査 R01〜R12）: 不足枠の候補は `V6PortAnalyzer.EvaluatedSuggestion`（正式チェッカーの前後で採点、`SuggestionOf` を `ChainFixSuggestion` と共有）で確認の画面へ／`SettingIssue.WishStaffId`・`WishFingerprint` と `WishDiagnosis.Fingerprint`（Kotlin `wishDiagnosisFingerprint` と同じ入力の並び）、`SettingFixLogic.CurrentWishKey`・`WishDiagnosisStale`・`WishStaleMessage`（並び替えのあとも ID で同じ人、入力が変われば取り消さない）／`CoverageShortfall.SearchMiss`（`BlockedNow && cascade>0`）と `SearchMissSlots`・`ProvenBlockedSlots`、ログ・ホームのカード・トリアージ・札 `ShortageLabelSearchMiss` を Kotlin と同じ文言に／`FixExplain.ExplainExtras` は初め・主の変更だけ・全部の 3 点で鍵の場所と因果を判定（`ExtraReason.Incidental`、`AllExplained` は付随を除く、`KeyInFrame`・`ExtraStaffWhere`）／`Problem` の c41/c41s は空欄・数値でない・負を未設定、0 は 0（設定の見直しの文言に「または負の値」、`docs/business-logic.md` を Android と同一に）／`ChainFixPreview.PreviewGateNote`、`ChangeRow.StaffKey` と同名の職員の「名前（グループ記号）」、確認の画面は `StaffKey` で束ねる。C# だけの差: 指紋の値は言語ごと（FNV-1a、保存しない＝入力の並びだけ揃える）。色の札の件数（R11）は WinUI の設定画面が件数を出していないため配線なし（`AnalysisTriage.UnitOf` のテストだけ）。テストは Kotlin の `Review3687Test` を 1 対 1。
- 2026-10-15（Android 3.686.0 と同期・コードレビュー／デザインレビューの指摘）: 結果を差し替える全経路（読込・下書き・他の案・CSV 取込・背景結果・仕上げ・最適化の採用）で `KeptPrevious=false`／`FixApplyGate.Apply(state, schedule, ops, p, before)` の多重定義（結果は同じ）と、`FixTiers.EntryMoves` は Problem と before を 1 回だけ作り置き換え先を `Problem.MayPlaceAt` に絞る／`PreRunCheck.Fingerprint` を削除し `PreRunCheck.RerunClears`、作成前シートの指紋 `PreRunAckFingerprint(st, clears)` に再作成で外れる手置きのセルを混ぜる／進捗の基準の指紋 `InitBaseKeyOf(stateKey, _boardReplaceRev)`（CSV 取込・下書き・他の案で上げる）と `UiState.InitBreakdown`、進捗の行 `CellSheetLogic.ProgressSummary`（WinUI から VM へ移し、開始も単位つき・要調整は `UnitTotals`）／`AlternativeSummary(..., worse, better)` は採用の基準で比べる／`_lastResultBreakdown` 削除／ホームの見出しの解消行は VM が `UiState.TopFixResolved` に作り `TopFixResolvedLabels` で鮮度を照合して読む（`ResolvedHardLabelsFor` 削除）／`SettingFixLogic.WishAlreadyRemoved`（「この希望はすでに外れています」、消えた希望は `WishChanged` でない）／セルのシートの直し方の一覧は一度に 1 つ／`DraftConfirmText(string?)`（結果が無ければ件数を言わない）／回転研磨の差分評価に抜き取り検査（`PrescreenNeedsVerify`・`PrescreenVerifyEvery=64`、食い違えば残りは正式評価）／名前・記号が引けないときは `CellSheetLogic.UnknownLabel`（「—」）、「Nか所」の空白。C# だけの差: 表示の写しは Kotlin では CAS の外で作るが、C# の `MakeUi` は UI スレッドで `Ui` を直接書き換える（CAS が無い）ため `MakeUi` の最後で作り、`FreshFor` で照合して古ければ付けず、失敗は操作ログ（W）へ。C# だけの修正: `docs/business-logic.md` に 3.679.0（変更案の段）・3.685.0（`restoreWishLocked` の例外）の段落の欠けを足して Android と同一の写しに、`ChangeSummary.FamilyLine` の引数順を Kotlin と同じ (unit, label) に。テストは Kotlin の `Review3686Test` と `PostWasteRemovalTest` の 2 件を 1 対 1、`PreRunCheckTest` の指紋テストを削除。
- 2026-10-15（Android 3.685.0 と同期・改善提案の候補）: `FixSuggester.RestoreWishLocked`（既定 ON）。単一変更に限り、希望・手動固定のセルが固定値から外れていれば固定値へ戻す 1 手（`LockTo`）を通常の `TryOps` の採用基準で候補にする。テストは Kotlin の `restoreWishLockedProposesWishValueOnlyWhenOn` を `FixSuggesterTest` へ 1 対 1。
- 2026-10-15（Android 3.684.0 と同期・印と一文を 1 か所で、表示のみ）: `DisplaySnapshot`（セルの印 `CellMark`・必須の言い方・巡回・人員不足の人数・次の一手）を `MakeUi` の最後で 1 回だけ作り（`DisplaySnapshots.Build`、失敗は null）、`UiState.Display`（保存しない）に置く。上部の札と「必須 N ▼」は `DisplaySnapshots.DisplayHardText`、巡回は `HardViolationItemsFor`、セルの状態の 1 行は `CellStatusFor` が、写しが今の検査に追いついていて（`FreshFor`）族が同じときだけ読み、でなければ従来の計算。C# だけの差: Kotlin の `CellSheetRev` は editRev が C# に無いため CheckRev・盤面・希望を写しに持って比べる、族名は `FamilyLabelOf` で受ける。テストは `DisplaySnapshotTest` を 1 対 1。あわせて 3.683.0 で WinUI に見送っていた 4 点を反映: 集計の凡例 `TallyLegendText`、職員の勤務状況の行の事前選択（`StaffSheetPreselect`）と「この職員のほかの変更案 ▸」（開いたときだけ探す）、セルのシートで案が無いときの `CompactNoFixLine` と問題が 1 つなら前後の日を開くボタン、最適化方式を「詳細設定（上級者向け）」へ移動（設定の先頭は「勤務表をつくる時間」のまま）。
- 2026-10-15（Android 3.683.0 と同期・画面の点検の残り、画面と文言のみ）: ホームの作成結果は 1 枚のカードをやめ、上端の 2 行（`CreationTopLines`＝作成の完了／前のままにした札 `KeptResultText.KeptTitle` と「次に確認する問題：」、職員の問題は `CreationNextProblem`）と［ほかの問題を見る］だけに／作成前の確認は `PreRunPlanLine`（期間・人数・探索時間の 1 行）と `PreRunConditionLine`（希望が上限を超える組も数える）、`PreRunRepeatHintText`、出し直さない基準は設定と希望だけ（`PreRunAckFingerprint`＝`StateFingerprint.Of`）。`PreRunPlanLines`・`PreRunAutoNote`・`CreationResultLines` は削除／前のままにしたお知らせは件数で言う（`KeptResultText.Screen(nowBreakdown, prevBreakdown)`、`UiState.KeptPrevious`）／`ChangeSummary.Line()`＝「変更：N人・Nか所／希望どおり a/b件」、`FamilyLine` は「減った：…／増えた：…」で単位つき・重みを出さない（後処理の収支ログも同じ形）／分析の上段を「必須違反（配る前に直す必要があります）」と「設定を変えないと消えない項目」に分け、`ConditionStatusTitle`・`BulkClearWishesLabel`／他の案は今の盤面と比べた 1 行（`AlternativeSummary`、`UiState.AlternativesWorse`）と反映前の確認、すべて悪いときは `AlternativesAllWorseText`／セルのシートは状態の 1 行を先頭に、希望・手動固定・見直し候補を「ほかの操作 ▸」へ畳む、回数の節は回数の族があるときだけ（`ShowCountSection`）、希望への行き先は `WishDayButton` の 1 つ／人員不足の札（`ShortageLabel*`）、仕上げは `SoftPolishLink` のリンク 1 つ、設定の見出し「勤務表をつくる時間」。C# だけの差: 定数 `ALTERNATIVES_ALL_WORSE` は同名メソッドと並べられないため `AlternativesAllWorseText`、通知の `NotifyDoneLines` は `CompletedText` に置く（WinUI に完了通知が無いため未使用）。WinUI で見送り: 集計の凡例 `TallyLegendText`・職員の勤務状況の行の事前選択と「ほかの変更案」の畳み・案が無いときの `CompactNoFixLine`・最適化方式の詳細設定への移動（関数は移植済み）。テストは Kotlin の `Review3683Test` と文言テストを 1 対 1。
- 2026-10-15（Android 3.682.0 と同期・残りの UX 監査、画面と文言のみ）: セルのシートは「足りない側」の族（当日の自分の勤務の人員不足・自分の回数の下限割れ／目標未満、`ShortSideFamilies`）を赤で出さず注意の 1 行（`ShortSideCaution`）と人員不足なら［… に入れる人を探す］／確認の画面に `Verdict`（必須違反が増える＝赤、またはこのセルの問題が解消）と量が増える違反（`ViolationKeyGap`）、見出し「新しく生じる・悪くなる問題」、［今は変更しない］、希望・固定が無いときは節を出さない／［希望を外す（元に戻せます）］はちら見では希望の登録中だけ／反映の帯は期間全体の過不足・新たに生じた問題（`AppearedFamiliesLine`）を先に、保存は保存中・失敗のときだけ、次の一歩は `AppliedNextButton`（同じ問題が残れば帯をたたむ）／回数の案は他の職員の基準越え（`CountCrossNote`・`NewCountBreakLines`）と「＝別の職員へ移るだけです」で後ろへ／ホームの見出しは解消する必須違反を名指し（`HomeFixHeadline`・`ResolvedHardLabels`）、分析の案は効き目（`FixBenefitLine`）を先頭に／案の名と通知は `FixDisplayLabel`、仕上げは `PolishResultText`、「当てました」→「適用しました」、人員不足の候補に回数の影響（`GuidedCandidateImpact`）と終わりの題 `ShortageDoneTitle`（C# は `GuidedFixPlan.Title` が持つ）。C# だけの差: 族名は WinUI の `LabelOf` を受ける（`AppliedLines` は省略可の `labelOf`）、セルの判定と注意は VM の `CellShortSideFamilies`・`ShortSideCautionFor`、ホームの名指しは `ResolvedHardLabelsFor`。テストは Kotlin の `Review3682Test` と文言テストを 1 対 1。
- 2026-10-15（Android 3.679.0 と同期・案を入口に揃える＋下書きの上書き確認）: `FixTiers.cs`（`EntryMoves`＝入り口の範囲の中の 1 セルを `FixApplyGate` で評価、`EntryMoveEvals` 60 回まで／`ClassifyTiers`＝T1・T2・MoveOnly・T3、説明は 8 件まで）と `FixExplain.cs`（`SplitPrimary`／`ExplainExtras`＝付随の変更を 3 つまでは 1 つずつ、4 つ以上は先頭 2 つを 1 つずつ＋残りをまとめて外して正式な検査で理由を出す／`HardUnchangedLines`）を Kotlin と同じ名前で移植。`FindFixSuggestions` は見ている問題があるとき入り口の候補→`Suggest(40)`→`RankForTarget` 上位 8→`ClassifyTiers`（鍵＝依頼の `focusKey`）で `UiState.FixTiers` を作り、`ClearFixState` と読込で消す。ScheduleView の案のパネルは段ごとの見出し・適用できない 1 セルは理由だけ（セルのシートは 1 行、ほかは 3 行まで）・移すだけと T3 は畳む・全カードに `HardUnchangedLines`。`GenerateSmartInitial(confirmed)`＋`UiState.DraftConfirm`＋`DismissDraftConfirm`（MainWindow の確認ダイアログ、確認して置き換えたら通知に「元に戻すで前の勤務表に戻せます」）。C# との差: `FixSuggester` に EJECT（ejection chain）が無いので T2/T3 に入る候補の集合は Android と異なる（Tier 1 と段の規則は同じ）。族の表示語は WinUI が持つため `MagiViewModel.FamilyLabelOf` を MainWindow が差し込む。C# の `RollbackBoardCommit` はもともと UI 旗を戻さない（3.678.0 で対象外）ので `FixTiers` の復元も無い。テストは Kotlin の `FixTiersTest`/`FixExplainTest` と 1 対 1（ただし `HardUnchangedLinesOnlyWhenRequiredRemain` の covO は Kotlin の -1 だと重みの和が +5 で 2 行目が出ないため -2）。
- 2026-10-15（Android 3.678.0 と同期・必須違反の単位表示統一・結果説明・次の一手の整理）: `AnalysisTriage.HardText`（必須違反を「1件・2人」の単位ごとに）を足し、上部の札・巡回の入口（「必須違反を順に見る（N か所）」）・必須一覧・ホームの結果カードと進捗行・変更の確認・当てたあとの 1 行（`FixOutcomeText`）・停止の説明（`StopExplanation`、必須 0 は無言・探索時間が上限なら「延ばす」を勧めない・次の一手の文は主ボタンに任せて外した）・再作成のヒント・希望調整の通知・配布前の確認で使う。`UiState.RanBeforeEdit`（「自動作成：済み（そのあと手で変更あり）」）、同じデータの再作成ではでき具合の基準（`InitHard/InitSoft`）を据え置く `_initBaseKey`、採用の理由 `CompletedText.AdoptedDespiteMore`、相談の未完了は回答待ちと保留だけ（`ConsultList.Unresolved`）、配布前の確認の要調整は `SoftSummary` の重み順、`ChainFixPreview.PreviewTitle` に統一し担当者・期限の「未設定」行（`ChangeDutyLines`/`ChangeDutyNote`）を削除、「他 ▸」→「詳しく ▸」（`PeekPickCount` は 64dp）、「直し方を探す」の案内文→「変更案を探す」、`OtherEffectLines(hardShown)`。Android にあって C# に無いもの（ホームの段階札の必須違反表示、日ヘッダの印のシートの「過不足なし」判定、取込失敗の巻き戻しでの UI 旗の復元）は対象外。テストは Kotlin の該当テストと 1 対 1。
- 2026-10-15（Android 3.677.0 と同期・実際に動いた方式の表示・パネルを職員 ID で・下限到達の短縮の測定腕）: `V6FinalPort.RunLabel(requested, seconds)` を足した（手で方式を選んだら選んだ方式の名前、おまかせは従来の `GetAlgorithmLabel`）。`HandleOptimize` の名前（作成中の表示・後処理チェーンの algoName・結果の `optimize:{Tech}`）はこれで決める＝V5 などを選んでも予算の名前（「RSI→ALNS」）が出ていた件を直した。変更案のパネル（`ScheduleView.AttachFixSearch`）は開いた時点の職員 ID（`Ui.StaffIds`）を覚え、`CellSheetLogic.ResolveFixFocus` で探すたび・描くたびに今の番号へ引き直す（統合仕様 5.1）。削除されていれば `FixStaffGoneNote` を出して探さない。`Ui.StaffIds` の変化でも描き直す（探し直しは従来どおり盤面・希望・実行の変化だけ）。測定腕 `PolishGate.FloorShortStall`（既定 true＝従来どおり）を足し、`EffectiveStallMs(..., floorShort)` の下限到達の短縮（basePlateau の構造の下限側。希望の床は対象外）を切れるようにした＝既定の出力は不変。C# の `PolishGate` には snapshot/restore の表が無いので登録は無い。テストは Kotlin の `fixFocusFollowsTheStaffIdAcrossReorderAndDeletion`・`runLabelFollowsTheChosenAlgorithm`・`floorShortStallCanBeTurnedOff` と 1 対 1。変更案のカードの順も同期した（Kotlin `FixSearchPanel`）: 日の人員の対象は同じ勤務の期間全体の過不足（`CellSheetLogic.ShiftPeriodGap`）が減る案を主一覧の先に並べ、各カードの先頭に必須違反の変化（`HardChangeLine`、太字）を出し、カードごとの「残ります」の行（`RemainingSameShift`）は期間全体の前後の 1 行（`PeriodGapLine`、減らなければ「別の日へ移るだけです」。確認の画面の効果の行にも同じ）に替え、同じ勤務のほかの日の過不足（`OtherDaysGapLine`）は主一覧の見出しの上に 1 回だけ出す。テストは Kotlin の `movingTheExcessToAnotherDayIsSaidAsAMove` と 1 対 1。
- 2026-10-14（Android 3.676.0 と同期・単位を足さない表示）: 件・人・回・pt を 1 つの数に足さない（統合仕様 INV-07）。`AnalysisTriage.UnitOf` を族ごとに（fair/weekly＝pt、low/high/apt＝回、covU/covO＝人、ほか件）し、`UnitTotals`（単位ごとの合計、全部 0 なら null）・`UnitDeltaText`（単位ごとの増減）・`FamilyDeltaList`（族ごとの増減、族名は `labelOf`）・`ReportCountsText`（「必須違反 …・要調整 …」）を足した。`HomeRemainingLabel`・`CellSheetLogic.OtherEffectLines`／`ReadyBadgeLabel`（内訳を任意引数で）／`BoardStatusLines`（同）／`CreationResultLines`（0 件は「なし」）／`AppliedLines`（`AppliedFix.BreakdownBefore`/`BreakdownAfter` を新設）・`NextActionGuide.FixImpactLines`（必須は単位ごと、注意に単位）・`CompletedText.Of(hard, breakdown, how)`・`FixOutcomeText.Applied(label, hb, ha, softBefore, softAfter)`・`PreDistributionCheck.Rows` の必須の行を単位ごとにした。VM の通知（再作成の完了・停止・調べました・下書き・他の案・設定変更の再検査・改善手の適用）は `ReportCountsText`／`UnitTotals` で言う。WinUI はホームの次の一手と分析タブの案の「違反 ±N（…）」「必須 ±・合計 ±」を「変化：」＋`FamilyDeltaList` に、上部の札に `ui.Breakdown` を渡し、分析タブのサマリーの「違反の合計」も `ReportCountsText` にした（C# だけの画面、Android に対応する行なし）。テストは Kotlin の更新分と `UnitsAreNotSummedAcrossKinds`・`completedTextSeparatesDoneFromZeroHard` を写し、VM のメッセージの期待値を直した。据え置き: バックグラウンド完了の通知（C# は従来から `CompletedText` を使わない別文言）・ログの「必須= 合計=」・`ScheduleView` の状態行（2026-10-16 の Android 3.702.0 同期で人員不足の帯を `CellSheetLogic.ScheduleStateLineOf` の 1 行に置き換え、必須は `DisplayHardText`＝単位ごと）。
- 2026-10-14（Android 3.675.0 と同期・統合仕様の残件）: 保存の失敗をその場でやり直せるようにした。`CellSheetLogic.SaveRetryButton`（「もう一度保存する」）を足し、`SaveStateLine(Failed)` は「失敗（「もう一度保存する」で保存し直してください）」。保存が失敗している間だけ、ホームの作成結果のカード（`HomeView.RenderCreationResult`）・「変更を反映しました」の欄（`ScheduleView.AttachFixSearch`）・設定のデータ欄（`SettingsView` の `RetrySaveButton`、失敗の文言も「もう一度保存する」を案内、「端末」は「PC」のまま）に［もう一度保存する］を出し、VM `SaveNow` を呼ぶ。人員の案が無いときの一文 `NoNeedFixLine` に `timedOut` を足し、時間切れは「制限時間内には見つかりませんでした。もう一度探すと続きを探せます。」と案なしから分けた（INV-08。`NoFixBlock` は `ui.FixTimedOut` を渡す）。相談の操作（`ToggleConsultHold`/`CycleConsultAnswer`/`RemoveConsult`）は番号でなく `ConsultItem` で指し、`IndexOf`（record の等値）で引く＝描いたあとに一覧が変わっても別の項目を操作しない（DISP-5）。見つからなければ何もしない。テストは Kotlin の `timeoutAndSaveFailureAreSaidSeparately` を `CountShortageTextTest` に写し、相談の済の 2 件は項目で呼ぶよう直した。
- 2026-10-14（Android 3.674.0 と同期・統合仕様の 1〜4）: 適用は見ている問題の改善と正式な門の両方を要する（INV-03）。`CellSheetLogic.ImprovesTarget`（対象を持たない案は判定しない）を足し、VM `ApplyFixSuggestion` は `FixApplyGate` の前に、見ている問題が減らない案を `NotImprovingTargetMessage` で見送る（ログ W「改善手を見送り: …（見ている問題が減らない）」、門の見送りと同じく `ClearFixState`）。変更案のパネルの「別の問題を改善する案」の［変更内容を確認する］は、目的・効果の行・対象を渡さない（INV-01）。確認の画面の「新たな必須違反」は `NewHardLine` で必ず 1 行出し、評価していない（`NewHard` が null）ときは「未評価（適用の直前に検査します）」と書く（INV-10）。Kotlin の `newHardLine` は名前の一覧を受けるが、C# の `ChainFixPreview.NewHard` は `ViolationKey` の一覧なので、`NewHardLine` は名を付けた一覧（`IReadOnlyList<string>?`）を受け、MainWindow が `ViolationKeyLabel` で名を付ける。ホームの作成結果のカードは、見せる問題を `GuidedFixRules.GuidedFixTarget` から取る（無ければ巡回の先頭、それも無ければ最初の人員不足）。押したときも同じ枠を開く（人員不足の対象が無く巡回の先頭があればそのセル、ほかはなおし方）。主操作は画面に 1 つ（INV-09）なので、作成結果のカードの［この問題の変更案を見る］と、ホームでの下部の［勤務表をつくる／再作成する］は外枠にした（やめるは従来どおり）。セルのシートで問題が 2 件以上あり、まだ選んでいなければ案を出さず `PickProblemFirstNote` を出す。思考誘導カードの［変更を適用］は、もともとカードに出した案（`top`）を渡していたので変更はない。Android は正式な検査（セルの確認の画面の `cellChangeReview`、案ごとの `resolvesAtCell`）を描画の外へ移し、結果が出るまで `REVIEW_CHECKING_TEXT`／`ADDRESS_CHECKING_TEXT` を出す。C# は VM `CellChangeReviewFor` と `CellResolver`（案ごとに覚える）を UI スレッドで同期に呼んでいて、未評価の状態が画面に出ない。そのため定数（`ReviewCheckingText`／`AddressCheckingText`）だけ写し、非同期化は据え置いた。テストは Kotlin `applyRequiresTargetImprovementAndShowsUnevaluated` と 1 対 1。
- 2026-10-14（WinUI だけの残件・出力不変）: 3.670.0〜3.673.0 で据え置いた WinUI の差 4 件を埋めた（ViewModels・エンジンは無変更）。①確認の画面で適用が通ったら、同じ依頼の変更案のパネルを開き直す（`ScheduleView.ReopenFixPanel`＝確認を開いたパネルの引数を `FixPanelOrigin` に覚える）＝「変更を反映しました」が Android と同じく適用の直後に見える。セルのシートの探索（quick）は反映の欄を出さないので開き直さない。②確認の画面に［別案を見る］（ContentDialog のボタンは 3 つまでなので本文の末尾のリンク）。閉じてから同じパネルを開き直し、閉じる前に探した案をそのまま出す（`AttachFixSearch(reuse:)`＝`FixDoneKey` が同じ依頼なら探し直さない）。③上部の札を押せるようにした（必須違反が残り巡回できるセルがある＝「必須 N件を順に見る」で巡回の先頭のセルへ。人員不足だけなら押せない「必須違反 N」のまま＝screen_spec「巡回」。必須 0＝ホームの配布前の確認）。開き直したパネルの題は確認の画面の目的。/code-review の指摘で直した: 適用が見送られたら開き直さない（`AppliedFix` が新しく記録されたときだけ＝前回の反映の欄を今回の結果と読ませない）、開き直したパネルは選んでいた問題の族（picked）を引き継ぎ、閉じたセルのフライアウトに結び付く whenNoFix は使わない、開けなかったら知らせる、札の色は中の Border が持ちボタンの背景は重ねた時・押した時も透明、巡回の有無はセル別の族の参照ごとに 1 回だけ数える。2 回目の /code-review で直した: 開き直すパネルの探索と購読はダイアログが開いてから（開けなかったときに裏で探し続けたり、開いている画面の探索を取り消したりしない）、適用が見送られたときも同じ依頼のパネルを開き直す（Kotlin はパネルが確認の画面の下に残る）、セルのシートから来た案は同じセルのシートを開き直す（手が無いときのボタンを保つ）、札の「順に見る」は巡回の先頭のセルのシートを開く（`ScheduleView.OpenCellSheet`＝必須違反の一覧と同じ）、配布前の確認を開けなければ知らせる、巡回の有無の鍵に盤面も足す、`ChainFixPreview.FromList` の説明を今の画面に合わせる。④設定タブの「データ」に自動保存の状態（未保存・保存中・失敗、保存済みは出さない。Kotlin `DataCard` の文言で、「端末」は「PC」）。
- 2026-10-14（Android 3.673.0 と同期・残件）: エンジンの既定を 1 つ変えた: `PolishGate.C3nWallShortStall` を既定 false にした（Kotlin と同じ。60 s の予算では c3n 壁での短縮が損＝sample 24 対で +95.7・区間 [+40.6, +153.8]、利用者「60秒の損失を取り返す方法を採用する」。`StallEscapeSpecTest` の既定値の検査も false に）。同じ勤務の人員不足の日々をまとめて見る対象を足した。`FixTarget` に `Days`/`Needs`/`Multi`/`GapOf`（日ごとの不足の合計＝ある日の過剰で別の日の不足を相殺しない）、`CountEffect.Gaps` と複数日の `AfterNote`（「対象の日はすべて…」「適用後も、合計 N人不足」）、`CellSheetLogic.MultiNeedTarget`・`MultiFixButton`、複数日の `FixTargetLabel`（「A（2日）」）・`FixTargetPurpose`・`FixTargetHead(t, count, schedule, startDate)`。`FixFocus.AllDays`（鍵の末尾「,all」）で `PanelTarget` がまとめた対象を返し、VM `FindFixSuggestions(allDays:)` は探し直しの経路でも引き継ぐ。Kotlin の data class は List を中身で比べるので、C# の `FixTarget` は `Days`/`Needs` を要素で比べる `Equals`/`GetHashCode` を持つ。WinUI: 集計の「計（期間）」の勤務の人員で不足の日が 2 日以上なら［両日／N日の不足をまとめて調整する案を探す］（選ぶと「選択中：…」、日を選ぶとまとめは外れる）。日ヘッダの選ぶ画面に［{日付}の勤務を見る］を足した（`FocusCell(-1, j)`＝勤務表をその日の列へ送って強調）。テストは Kotlin `multiDayTargetSumsPerDayShortages` と 1 対 1。WinUI だけ据え置きの差 4 件（反映の欄・［別案を見る］・押せる札・設定タブの保存状態）は同日の次の記録で埋めた。
- 2026-10-14（Android 3.672.0 と同期・自動作成と半自動修正の分担）: `CellSheetLogic` に `PreRunPlanLines`・`PreRunAutoNote`/`PreRunTitle`/`PreRunProceed`/`PreRunCheckConditions`・`SoftSummary`（`MirrorKeys.Soft` と `WeightOf`、単位は `AnalysisTriage.UnitOf`、族名は `labelOf`）・`CreationResultLines`/`CreationDoneTitle`・`AppliedStatusWord`・`ChangeDutyLines`・`ConsultNotContactNote` を足した。`BackToFixesButton` は「別案を見る」。`AppliedLines` の先頭は「今回の問題：{解消|減少|残存}（…）」。VM `RunV6FullOptimize` は、指紋が未確認なら直す項目が無くても「勤務表を作成する」シートを出して止まる。直ちに始まる前提だった VM テスト（Optimize 17 か所・WishTrial 2 か所）は、テスト補助 `RunV6FullOptimizeThroughSheet`（シートが出たら `ProceedPreRun`＝利用者の操作と同じ順）に置き換えた。項目の無い盤面でもシートが出ることを確かめる `PreRunGate_ShowsTheSheetEvenWithoutIssues` も足した。ログの語も「勤務表を作成する 表示／勤務表を作成」。WinUI: シートの題・作成の要点（`V6FinalPort.PostReserveSec + ChainReserveSec`）・自動で行うことの注記、ボタンは［勤務表を作成］［条件を確認する］。ホームに作成結果のカードを足した（題・結果の行・次に確認する問題＝最初の人員不足「{日}の人員不足」か必須違反の巡回の先頭、［この問題の変更案を見る］［ほかの問題を見る］［配布前の確認］）。必須 0 の見出しは「③ 必須違反はありません。配布前の確認で中身を確かめてから配ってください。」。確認の画面は「判断に必要な情報」で、効果の行に「今回の{不足/超過 N → M}」を加え、対応する人と時期の 2 行・相談の注記を添える。閉じるボタンは WinUI では従来どおり［今は変更しない］だけ（ContentDialog はボタンが 3 つまでで、主・相談で 2 つ使うため［別案を見る］は置いていない）。反映の欄に［残っている問題を見る］（巡回の先頭のセルへ、無ければ分析タブ＝`ScheduleView._goAnalysis` を戻した）と［今回の変更内容を見る］の開閉を足した。テストは Kotlin `autoAndOperatorSplitTexts` と更新された `appliedLines` を 1 対 1 で写した。
- 2026-10-14（Android 3.671.0 と同期・開いた問題と探す対象を結び付ける）: `CellSheetLogic` に `ViolationKeyLabel`（`CellChangeReview` も使う）・`NewHardLabels`（＋鍵だけの `NewHardKeys`）・`PreviewWishLines`・`ResolvesAtCell`・`TargetSearchingLines`・`ChangeSizeLine`。人員の目的は「{対象}{不足/超過}を解消する」、`PanelTarget` は日があれば職員に絞っても人員の対象のまま。`AppliedFix` に `HardBefore/HardAfter/SoftBefore/SoftAfter`（`FixApplyGate` の前後）を足し、`AppliedLines` が「必須違反（勤務表全体）：…」「要調整（勤務表全体）：…」を出す。`PreviewOrApplyFix` は 1 セルの案も必ず確認の画面を出し（直接適用しない）、`PreviewFix` とともに新たな必須違反を評価する。テスト `PreviewOrApplyFix_SingleOpAppliesDirectly` は「確認の画面 → `ApplyChainPreview` で適用」に書き換えた（`…SingleOpShowsThePreviewThenAppliesOnConfirm`）。`ChainFixPreview.NewHard` は Kotlin の名前の一覧と違い `ViolationKey` の一覧（族名の表は WinUI にある＝確認の画面が `ViolationKeyLabel` で名を付ける）。WinUI: 確認の画面の「評価結果」（新たな必須違反・希望への影響・注意・必要な相談）。変更案のパネルは探索中に何を減らす案を探しているかを出し、案に「変更箇所：N人・Nセル」を付け、反映の欄に［今回の変更を元に戻す］を付けた。人員不足で案が無ければ［担当できる職員を見る］（yr_ws1）［当日の希望・固定勤務を見る］も出す。勤務を指定した探索は日も渡す。日ヘッダの選ぶ行は「この不足／過剰の変更案を見る」で、［必要人数の設定を見る］を足した。集計の日別の詳細の「◯◯さんの勤務変更案を探す」は分析タブへ行かず、その場で `FixFocus(職員, 勤務, 日)` に絞って探す（「◯◯さんに絞って探しています」「（選択中）」、`ScheduleView` の `_goAnalysis` は使わなくなったので外した）。セルのシートの変更案は `AttachFixSearch(resolveAt:)`＝VM `CellResolver`（`ResolvesAtCell` を案ごとに覚える）で「このセルの{問題}：解消します」の案を主にし、ほかは「別の問題を改善する案」へ畳む。テストは Kotlin の追加 4 件と更新 2 件を 1 対 1 で写した。ただし `FixTargetPurpose` の人員の期待値は Kotlin の実装どおり「10/3のA不足を解消する」とした。Kotlin のテストは「10/3のAの不足を解消する」を期待していて、実装と合わない。
- 2026-10-14（Android 3.670.0 と同期・セルのシートを 3 段階に）: セルのフライアウト（`ShowCellEditor`）を ① 問題を確認（題「◯◯さん｜日付」・現在の勤務・問題の一文 `CellProblemSentence`・並びの日々 `SequenceLine`・「関連する問題をすべて見る：ほかN件」・「どのように調整しますか？」＝［変更案を探す］（押してから探す）／［自分で勤務を選ぶ］／［希望を確認・登録する］・今月の勤務回数 `CellCountLines`・`PinTitle`/`PinNote` と手動固定・［{日付}へ］）→ ② 自分で勤務を選ぶ（`NotCanDoNote`、選んでも反映しない）→ ③ この変更を適用しますか？（`CellSheetLogic.CellChangeReview`＝`UnifiedViolationChecker` の前後と `ViolationIdentity.Of` の差、VM `CellChangeReviewFor`、［この変更を適用］／相談事項に登録 `ConsultList.CellChange`／［別の勤務を選ぶ］）に組み直した。ちら見のシフトボタンも割当では即反映せず ③ へ進む。段の切替はほかの切替と同じくフライアウトを開き直す（`Reopen(i, j, mode, step, pickTo)`）。希望の画面は［割当に戻る］＋希望の中身・シフトのボタン・希望を取り消す。上部の札の前に `BoardStatusLines(EngineRan, HasResult, CheckRev > 0, …)` の 1 行目（自動作成：…）、札が無い盤面の「未計算」は 2 行目（評価：…）に置き換えた（XAML に `StatusPrefixText`）。テストは Kotlin `CellChangeReviewTest` と 1 対 1（族名は `labelOf` で受けるのでテストに c3n→禁止の並びの表を持つ。実データの最初の c3n セルは辞書の列挙順で Kotlin と別のセルになりうるが、検証は選んだセルに対して同じ式）。Android との差: 板挟みの［他の人で補う（推奨）］は Android の固定部でなく ① の本文に置く（フライアウト全体が縦に送られるため）。［変更案を探す］で開いた探索やほかの開閉はフライアウトを開き直すと閉じる。旧「詳しく」の職員の回数・偏りの一覧（`StaffCountLines`）は Android と同じく出さない。
- 2026-10-14（Android 3.669.0 と同期・どの日の不足を直す案かと別の日への影響を分ける）: 案のカードは「{対象}：前 → 後　不足 N → M」・`CountEffect.AfterNote`（人員は「必要 N人を満たします」「適正 N人以内になります」）・同じ勤務のほかの日に残る過不足（`RemainingSameShift`）、続けて変更する勤務・「同じ日のほかの勤務」／「別の日への影響」（日の無い対象は「日ごとの人数への影響」、`HeadcountImpact`＝必要・適正は設定の値で言う）・「この組み合わせで変わる回数」（`StaffCountNotes`）。確認の画面は行ごとに「人数：休 1人 → 0人、A 1人 → 2人」（`ChangeRow.Impact`）と「この組み合わせで変わる回数」（`ChainFixPreview.CountNotes`）。`PreviewFix`／`ApplyChainPreview`→`ApplyFixSuggestion` は依頼の鍵と対象（`FocusKey`・`FixTarget`）を運び、成功時に `UiState.AppliedFix` を残す。同じ依頼のパネルは今の盤面がその手の直後のとき「変更を反映しました」（`AppliedLines`＝対象の前後・ほかの枠の人数・保存・次に確認すること）を先頭に出す。WinUI のパネルは ContentDialog の中にあり確認の画面の前に閉じるので、この欄は同じ依頼をもう一度開いたときだけ見える（Android は開いたまま）。集計の「計（期間）」は日を選んでから探す（`ShiftDayPickHeading/ShiftDayPickRow`、［変更案を見る］／選択中）。休の過剰は題「休みの人数を確認」・`RestOverIntro`・`RestOverRow`・［人数の設定を確認］で、過剰の日が無ければ題に「不足」を添える。「保存：…」のため、Android 3.529.0 の自動保存の状態 `SaveState`（`UiState.SaveState`、`AutoSave`／`SaveNow` で Dirty→Saving→Saved/Failed）をこの移植で初めて入れた。出力不変・表示だけ。VM に `RestIdx`（`ScheduleUtil.RestShiftIndex`、無ければ -1）。テストは Kotlin の追加 4 件と 1 対 1（`AppliedFix.IsCurrent` の確認を 1 行足した。Kotlin の `after == ui.schedule` を C# のリスト比較で書いたもの）。移植しないもの: 設定タブに保存状態の表示は足していない（Android 3.529.0 の設定タブ表示は C# に元から無い）。
- 2026-10-14（Android 3.668.0 と同期・回数と人員の勤務変更案を「今回の問題がどう変わるか」から）: 見ている問題 `FixTarget`（回数＝職員×シフト／人員＝シフト×日、`CellSheetLogic.CountFixTarget/NeedFixTarget/PanelTarget`）を案ごとに盤面へ当てて数え直し（`FixTarget.Effect`→`CountEffect.Title/CountLine/GapLine/AfterNote`）、その問題を変える案を主一覧に、変えない案は「別の問題を改善する案（N件）」へ畳む。カードは「案N：…」・変更する勤務・ほかの問題への影響（`OtherEffectLines`、族名は `labelOf`）・［変更内容を確認］＝VM `PreviewFix`（1 セルの案も確認の画面へ、`ChainFixPreview.Purpose/Effect/FromList/Rows`＋`ChangeRow`）。確認の画面は「この変更を適用しますか？」・今回の目的・職員ごとの表・確認が必要なこと・［この N 件の変更を適用］／［今は変更しない］（案の一覧のダイアログは確認の前に閉じる＝ContentDialog は同時に 1 つなので、Android の［案の一覧に戻る］は言わない。`FromList` は持つ）。VM の探索は対象があれば 40 件集めて `RankForTarget` で上位 8 件。回数不足の理由は追加候補日（`NoFixExplain.Candidates`・`AddCandidate`／`AddCandidateGo`＝Kotlin の入れ子 enum `Go` は C# でプロパティ名と衝突するので外に出した）と相談事項 `ConsultList.CountShortage`、案が無いときの見出し文言（`NoFixKind.Fixed`・`NoFixHead`）、探索中の文言と［変更案の検索を中止］、集計の詳細の見出し（`FixTargetHead`＋`PeriodLine`、題「◯◯さんの A」「11/3(火)・A」、「A の担当:」）、行末の印は「◯◯さんの勤務状況」＋全文の行（`CountChip.RowText`）から勤務を選んで案へ、日ヘッダの印は過不足が 2 勤務以上なら選んでから探す（`DayPickHeading/DayPickRow`）。テストは Kotlin `CountShortageTextTest` と 1 対 1。移植しないもの: Android の新しい 2 つの切替（余った時間も玉突きに使う／禁止の並びだけ残ったら早めに切り上げる）は C# に玉突きの設定画面が無いので入れない。上部の札は `ReadyBadgeLabel` を出すが押せない（配布前の確認を札から開く導線は無い）。［追加候補日を確認］は ContentDialog が同時に 1 つのため入れ子のダイアログでなく同じパネルの Expander で開き、［該当する勤務を見る］はセルを開かずに勤務表のそのセルを強調する（`FocusCell`）。集計表の凡例「▼ 不足（数字は現在の値）」は C# の集計に凡例が無いので対象外。〔2026-12-26 追記: 札は押せるようになった〕
- 2026-10-13（Android 3.666.0 と同期・時間モデルの残り）: 前景の計算結果を採ったあと最初の自動保存で「計算結果の保存が完了しました（計算完了から X 秒）」（`_resultAdoptedAtMs`）、玉突きパイプラインの終わりに「玉突きパイプライン全体: Nms・終了時の締切まで残り Mms」。出力不変。60 秒対 300 秒・停滞閾値の割合の測定は Android の `docs/stall_escape.md` §11。
- 2026-10-13（Android 3.665.0 と同期・違反セルの半自動修正仕様の第 3 段）: セルのフライアウトの問題の選択（`AttachFixSearch(problems:)`・`CellSheetLogic.ProblemChoiceHeading/FixAddresses/NoFixForProblemLine`・VM `CellProblemFamilies`）、相談の回答（`ConsultItem.Answer`・`ConsultList.AnswerOf/AnswerLine/NextAnswer`・VM `CycleConsultAnswer/ConsultAnswerOf`、ホームの一覧に［回答: …］）、月の境目の未評価の明示（`PreDistributionCheck.MonthEdgeNote/MonthEdgeTouched`、改善案の結果の行は `FixOutcome.Tail`）。テストは Kotlin と 1 対 1。
- 2026-10-13（Android 3.664.0 と同期・違反セルの半自動修正仕様の第 2 段）: `ChainFixPreview.Of` に勤務名（`shiftNames`）と希望（`wishes`）の行の添え書き、`ApplyChangeButton`／`KeepCurrentButton`／`ChangeDutyNote`。複数人の入れ替えのダイアログ・ホーム・分析・セルのシートのボタンを［この変更を適用］［相談事項に登録］［今は変更しない］へ。完了通知（`CompletedText`）と設定画面の「探索時間」を Android と同じ文言へ。テストは Kotlin と 1 対 1（`RowsCarryShiftNamesAndWishImpact`）。
- 2026-10-13（Android 3.663.0 と同期・違反セルの半自動修正仕様の第 1 段）: 違反の同一性 `ViolationIdentity`/`ViolationKey`（種類＋職員＋日付、被覆は種類＋シフト＋日付）と `IntroducesHardViolation`。`FixSuggester`（3 箇所、`strictNewHard` 既定 true）・`ChainFixSuggestion`・`FixApplyGate` で別の場所に必須違反を新たに生む手を出さない・当てない。c3n 壁の反証だけは族の件数（`strictNewHard: false`）。当てたあとの内訳 `FixOutcomeText.Detail`（族の表示語は WinUI から `labelOf` で渡す＝`FixOutcomeLine(labelOf)`、`FixOutcome` が前後の報告を持つ）。テストは Kotlin と 1 対 1（`ViolationIdentityTest`・`ResultDetailSeparatesResolvedAppearedAndMoved`）。
- 2026-10-13（Android 3.662.0 と同期・main 3.660.0 の外部レビューの是正）: 読み込み（`StateJsonSerializer.Parse`）で表・配列の型違い（`ObjOf`/`ArrayOf`）、整数でない番号（`IntOf`＝1.9 を丸めない）、範囲外の勤務番号を項目名つきで拒否。職員 ID の採番は int の上限で負へ回らない（`StaffIds.FreshStaffId`）。停滞ログは主探索の停止と後処理の終了を分ける。終わり方の説明・維持の文言・配布前確認（単位は `AnalysisTriage.UnitOf` を共有）・相談の重複／古い案・人員不足の案内・設定画面の時間（仕上げ＋玉突きは共通の枠）を Android と同じ文言へ。テストは Kotlin と 1 対 1（`MalformedTopLevelTablesThrowWithTheirName`・`FractionalOrOutOfRangeShiftNumberThrows`・`IdsNeverWrapNegativeAtIntMax`）。
- 2026-10-13（Android と同日・判断支援 UX 仕様の第 2 段）: 保留（`ConsultItem.Held`・`ConsultList.HoldButton/HeldLabel/Line(items)/Match`・VM `ToggleConsultHold`、ホームの相談の一覧に［保留する］／［相談に戻す］と「【保留中】」、題は「相談中（a件）・保留（b件）」、希望の行と不足の候補の相談ボタンに［保留する］、配布前確認の相談の行）と、改善案が見つからない理由の 4 区分 §7（`NoFixKind`＋`Head()`・`NoFixExplain.Kind`・`NoFixHead` の新文言・優先＝矛盾＞時間不足＞固定条件＞範囲、`FixSuggester.LastTimedOut`・`UiState.FixTimedOut`）。Kotlin の enum の文言は C# では拡張メソッド `NoFixKindText.Head` に置く（出力同じ）。テストは `ConsultLineCountsHeldSeparately`・`NoFixKindSeparatesTimeContradictionAndScope` と既存の期待値を 1 対 1。
- 2026-10-13（Android と同日・不変の職員 ID、利用者決定「職員にIDを足す」）: `Staff.Id`（既定 0＝未採番）と `StaffIds.WithStaffIds/NextStaffId`。読込は無い・重複・0 以下の ID に読み込み順で最大値＋1、保存はどの経路でも `id` を書く（勤務表だけ・制約編集の経路は元のファイルの職員へ足す `PutStaffIds`）。職員の追加は最大値＋1、並び替え・改名・削除・グループ削除は保つ（`RemoveGroup` の作り直しを `with` に）。名簿 CSV（取込・新規作成）で増えた職員にも振る、CSV の列は不変。相談は `ConsultItem.StaffId` を積むときに付け（`ConsultList.StampStaffId`）、`UiState.StaffIds` で引く＝並び替え・改名・同名でも元の人（UX-02）。ID が消えたら `StaffGone`＝以後は開かず、同じ番号が別の人に振られても結ばない。氏名・並びでの引き直しは ID の無い相談だけの後備え。テスト `StaffIdTest`（新規）・`ConsultListTest`（4 件）＝Kotlin と 1 対 1。
- 2026-10-13（Android 3.660.0 と同期・判断支援 UX 仕様の第 1 段）: 不変の職員 ID（`Staff.Id`・`MagiState.StaffIds`、読み込みで欠け・重複・0 以下に最大＋1）と相談の ID 照合（`ConsultItem.StaffId`・`StaffGone`）、通知の決まり文句（`CompletedText`・`KeptResultText` の「改善が確認できなかったため、前回の勤務表を維持しました」）、配布前確認（`PreDistributionCheck`・HomeView の ContentDialog、完了カードの主ボタン）。テスト `StaffIdTest`・`ConsultListTest`（+4）・`PreDistributionCheckTest`＝Kotlin と 1 対 1。`StateJsonSerializerFixtureTest` の往復は評価情報のキーを比べない（3.659.1 で全体保存が落とすため）。
- 2026-10-13（Android 3.659.1 と同期・外部レビューの高優先の不具合）: 全体保存（`Serialize`）も古い評価情報（`DerivedKeysToDrop`）を Extras から書き戻さない。条件の配列（cons1〜cons3w）と並びの pattern・個人の上下限の値は、型が違えば読み込みを止める（`ArrayOf`・`PatternOf`、未指定は従来どおり空）。休みの役割が無いときのグループ追加は先頭シフトを担当に、グループの唯一の担当シフトは削除しない（`Ws1Ops.GroupLeftWithoutShift`、VM は理由を通知）。`StateFingerprint` に一覧ごとの識別子と件数を混ぜる。テスト `StateParserTest`（2 件）・`Ws1OpsGuardTest`（新規）・`StateFingerprintTest`（切れ目 1 件）＝Kotlin と 1 対 1。
- 2026-10-13（Android 3.659.0 と同期・全画面の文言を 5W2H と人への配慮で照合／既定の時間を探索 60 秒＋後処理 10 秒＋玉突き 10 秒へ／残りの不具合）: VM・CellSheetLogic・表示の文言（AnalysisTriage・C1Display・ConsultList・KeptResultText・StopExplanation・NextActionGuide・GridDisplayMarks・PreRunCheckText）・エンジン（V6SanityPort の `Place` 定数と `ForcedShortMark`、V6FinalPort.KeptNote、ChangeSummary.RangeOutStaff、V6PortAnalyzer、CsvPartialImport、ExtWishRules、ScheduleCsvBridge／WishesCsvIO）と WinUI の各画面へ Kotlin と同じ文言を写した（氏名＋さん、希望は「調整する／外す」、直す場所、DayText）。`BudgetSec` 既定 300→60、`PostReserveSec`＝10・`ChainReserveSec`＝10 を締切に足す（`WatchdogBudgetOf(postReserveFixedMs)`）、`EjectionChainMaxMillis` 6→10 秒、深い探索は残り時間の 1/2。残存分析は希望どうしの衝突を証明済みの壁より先に名指し。人員過剰の「本人の希望」行は希望で固定した人数が適正人数を超えるときだけ言い切る、一括割当の対象 0 日の理由、緩める設定の無い族の案内。Kotlin に対応の無い文（起動診断・WorkManager 等）は対象外。WinUI に無い「いま診断し直す」ボタンへの言及が VM の文に 3 か所ある（Android と同文＝据え置き、要判断）。
- 2026-10-10（Android 3.658.0 と同期・希望だけでできた回避の並びの説明と、複数人の入れ替えの題）: `V6SanityPort.WishAvoidRuns/WishAvoidSoft`（回避の並び c3mn の窓がまるごと希望で固定＝必須の衝突 `WishSelfConflicts` とは分ける）。設定の見直しに案内（`Neutral`）1 件、残存分析は「もう直せない: 希望どうしの回避の並び c3mn N件」へ（旧: 案内なし・「まだ狙える」）。`ChainFixPreview` の題を「複数人の入れ替え」に（人数・マス数は本文 1 行目が持つ。題に入れると途中で折り返した）。テスト `WishSelfConflictTest.AvoidWindowFullyWishedIsGuidanceNotAHardConflict`（Kotlin と 1 対 1）・`ChainFixPreviewTest` の期待値。Android 側のセルのシート（板挟みの選択肢の置き場所）とダイアログ（取消の重なり）の直しは Compose の画面だけ＝WinUI は対象外。

- 2026-10-10（Android 3.657.0 と同期・玉突きパイプラインの「採れたら探し直す」を既定 ON・「必須の違反からも始める」（既定 OFF）・全画面の design-review の ViewModel 側）:
  - エンジン: `PolishGate.EjectionPipelineRounds`（既定 true）・`EjectionPipelineHardLeg`（既定 false）、`EjectionChainPipeline.Config.RepeatRounds/HardLeg`（採用があった巡のあと索引を作り直して最大 4 巡、深い探索の予算は巡をまたいで共有）、`C1EjectionChainPolish.Config.RoundOffset`、記録行の「巡N」。`Origin.HARD` は c1 の起点を入れない（Android と同じ是正。旧は c1 の不足窓の起点も混ざり、必須の焦点が期間の制約を先に直していた。既定 OFF の経路だけ＝既定の出力は不変）。テスト `EjectionChainPipelineTest.RepeatRoundsReindexesOnlyAfterACommit`・`HardLegRunsFirstAndRepairsARemainingHard`・`C1EjectionChainPolishTest.HardOriginSeedsOnlyHardFamilies`（Kotlin と 1 対 1）。
  - ViewModel: 結果の文を `OpNotice`（`Undoable`）へ（元に戻す・やり直す・希望を反映・一括変更・改善手・S6 の確定・グループの範囲の解除・担当外の希望の解除・範囲の解除・制約の削除）。`PushUndo` は段を積めたかを返す（積めないときに通知を前の操作の段へ結ばない）。検査の開始の文言を出さず、結果の文言を「調べました: 必須違反 N件…」の形に。失敗・中止・拒否を失敗の色に（CSV の中止・下書きの拒否・直し方の探索の失敗・背景の結果の破棄・通知から戻せない）。拡張希望の日の希望の拒否の理由、一括の無変更と一部対象外の通知、取込の文言、休みのシフトの拒否、目標の全リセットの件数。`CellSheetLogic.WishTabPinnedNote/ExtWishDayKigou/ExtWishDayNote`。`ApplyWishes` は最初の変更でだけ元に戻すの段を積み、変更が無ければ何もしない（Android 3.592.0 の未移植分。旧は空の段と「希望を反映: 0件」が出た）。
  - C# だけの安全策（出力不変）: `UndoNotice` は `Undoable` でない通知では何もしない（その通知の `UndoSerial` は前の操作の段＝別の操作を戻してしまう）。WinUI の通知バーは `Undoable` のときだけ「元に戻す」を付ける。
  - 移植しないもの: 背景実行の段階名「閉じている間の最適化」（Windows の背景実行はウィンドウを閉じると中断する＝「閉じても大丈夫」と矛盾するので「バックグラウンド最適化」のまま）、玉突きの設定の画面（C# の VM に無い）、表示だけの元に戻す・`clearGroupRangeSection`・cons3w の削除（C# に無い）。期間の注記は WinUI の月次条件に合わせて「編集タブの「月次条件」で直せます」（Android の『対象の月』は WinUI に無い）。〔2026-12-26 追記: 表示だけの元に戻す・`clearGroupRangeSection`（PR 90）・cons3w の削除は入った〕
  - 画面（WinUI）の残り: 希望タブの手動固定版の注記、希望モードで拡張希望の日のシフトボタンを押せなくする・その日の注記の行（`ScheduleView.xaml.cs`）。VM が拒否の理由を出すので、誤って希望が入ることはない。〔2026-12-26 追記: どちらも入った（`ExtWishDayRow`）〕

- 2026-10-10（Android 3.656.0 と同期・玉突き連鎖パイプラインを既定 ON＝利用者提示の仕様と「実装し条件を満たせば既定ON」）: `C1EjectionChainPolish`（新規。パイプラインが使う範囲＝起点の族・差分評価の DFS・穴に絞った候補・入れ替え・重複除去・評価上限／生成上限・起点ごとの評価上限・差分の不一致検出に、起点の限定 `SeedList`/`SkipC1Seeds`・索引 `indexOnly`・収集 `collect`・時間と回数の併用 `TimeWithEvaluations`・SOFT 起点）と `EjectionChainPipeline`（新規。索引→浅い予察→中段→当たりの起点だけ深く→採用キュー→記録）を移植し、後処理の最終の違反起点修復の後に段「玉突きパイプライン」（`PolishGate.EjectionPipelineFocus`＝BOTH・`EjectionPipelineAfterRepair`＝true が既定。`EjectionChainSwapMoves`・`EjectionChainMaxMillis` も Android 同名）。補助: `EngineClock.RemainingMs(deadline, now)`、`DeltaEvaluator.ReportKey`/`CompareReportKey`、`InDeficientC1Window` を internal に。C# 単独の差（出力は同じ）: `volatile long` が書けないので `EjectionChainMaxMillis` は volatile なし、Zobrist の乱数は SplitMix64（衝突しない限り探索は同じ）、整列はすべて安定（LINQ `OrderBy`＝Kotlin `sortWith` と同じ順）、族ごとの集計は挿入順の List。従来の常時フルの玉突き（Kotlin の C1／全族・前段・修復後の各位置）と Android の設定「玉突きで直す」の 4 択は移植しない（C# に前提が無い＝エンジンの既定だけを同期）。パリティ: 実データ 5 件で BOTH の決定的実行と全族起点（20 万評価）の最終盤面のハッシュ・正式評価・記録行・評価数・候補数・終了理由が Kotlin と一致（作業領域の使い捨てプローブ）。測定と判定は Android の `docs/history/3.4xx.md` 3.656.0。テスト（1 対 1）: `C1EjectionChainPolishTest` 11 本（Kotlin の `gateDefaultsOff`・`allFamilyGateDefaultsOff` は C# に無い従来のフラグの既定を見るので写さない）・`EjectionChainPipelineTest` 6 本。本機で既定 ON のまま MagiEngine.Tests 1,145 件（スキップ 1 は既存）・MagiApp.ViewModels.Tests 677 件通過。
- 2026-10-10（Android 3.655.0 と同期・停止理由と上限到達のログ、出力不変）: C1・個人回数の共同 LNS は打ち切りの理由をループを抜けた時点で決める（旧: 正式な再検査の後に評価し直した）、c1 がすべて構造下限なら目標「対象なし」、個人回数は「対象 N/M人」と docstring の是正。範囲研磨は手M の試行上限での打ち切りを「日割当上限」、ログに「パスN/3」。あわせて同期漏れ 2 件: 範囲研磨の手M/手F のピン判定を `AdoptionGate` へ（ピンだけが止めた改善手を数える＝Kotlin 3.475.0。`BlocksImproving` は `ExactPinRegression` と同じ真偽を返して記録を足すだけ＝盤面は同じ）、残存理由に最多以外の理由と不採用の主因を併記（Kotlin 3.491.0）。C1 玉突き連鎖は C# に無い。テスト（1 対 1）2 本。本機で MagiEngine.Tests 1,128 件通過。〔2026-12-26 追記: 2026-10-10 に入った（1 つ上の記録）〕

- 2026-10-10（Android 3.654.0 と同期・共同 LNS の複数セル手の禁止の並び判定）: `C1JointLnsPolish.GenerateMoves` の冒頭で「j に x」が禁止なら goal ごと捨てていたのを、行 i を j だけ変える手に限定し、自己日交換は 2 セルを当てた行で判定（`SelfMoveForbidden`）、本人・同日の移送の重複を除去。`PersonalBalanceJointLnsPolish` の自己日交換・クロス日移送は交換後の盤面 `w` で判定。測定は Android（決定論 LoopBench 46 ケース×2 seed で勝 41／負 4・必須増 0）。テスト（1 対 1）2 本。本機で MagiEngine.Tests 1,126 件通過。

- 2026-10-10（`/code-review` 指摘 1・3、テストだけ・出力不変）: `CheckerReportDigestTest` の盤面を `System.Random`（.NET のバージョン間で数列を保証しない）から `JavaRandom` へ替え、fixture ごとにまとめて回す（交互だと `CachedProblem` の 1 件キャッシュが毎回外れ 2000 回作り直していた。約 11 秒→1 秒）。期待値は取り直し（428718c8…）。指摘 2（Kotlin と同じハッシュで比べる）は乱数と文字列化をそろえる別作業として見送り＝Kotlin との一致は `CrossLanguageFixtureTest`・`ParityTest` が見る。

- 2026-10-09（Android 3.653.0 と同期・拡張希望の違反を必須の族へ＝HF77 明示指示「拡張希望の重みは希望シフトと同じにする」）: `extWish`（HARD・重み 8000＝pref と同じ）を `MirrorKeys.All` の末尾（添字 20）と `Hard`（6 族）に追加し、`WeightsOrdered` の末尾に `("extWish", 8000.0)`（c3w と同じく末尾＝重みは整数なので加算順は結果を変えない）。評価: チェッカー（`Inc`＋`Mark`、`VioClass` に `vio-extWish`）・`Evaluator.FullEvalParts`（hard1）・`DeltaEvaluator`（`_hExt`/`_dExt`・`FamilyRaw`）・`HardDelta.CellHard`・`C1DeltaPrefilter` が同じ静的表（`Problem.ExtBanned`）を引く。必須を部分的に数える箇所（Android lessons #60 の一覧）: `V6PortAnalyzer.Forbidden`（行の正味の必須・診断の重み）・`V6PortAnalyzer.Overview`（概要の必須）・`V6FinalPort.Watchdog`（停滞の内訳）・`V6FinalPort.HandleOptimize` の残存分析（手動固定のセルの違反は「自動では変えない」の壁）・`V6HotfixPasses.HF70`（希望以外の必須から差し引く）・`RelaxTrial.HardCell`・`ShiftAppearance`（CRITICAL）・`V6NativeOptimizer.Rsi.MaxViolatedFamily`（HARD の末尾）。`SoftCascadePolish`・`C1EjectionChainPolish` は C# に無い（スコープ外）。画面のロジック: 内訳の区分「希望」に追加（`VioBuckets`）、表示名「拡張希望の違反」（`AnalysisView.BreakdownLabels`）、セルのシートの説明・違反の巡回・固定の注意・凡例の実線の族・S6 の起点の呼び方・最上位の必須族（`TopHardFamilyJp` は Kotlin と同じ並びへ＝c3w の抜けも直した）。native-parity: `magi_native.cpp`・`host_parity_bench.cpp`・`state_to_flat.py`・`app/src/test/resources` の期待値 5 件と `full_coverage_state.json`・`MagiEngine.Tests/Fixtures` の期待値 3 件を Android と byte 一致に。文書: `docs/business-logic.md` を byte 一致に、`docs/sudo_model.md`・`docs/data-models.md` の族の数と階層（sudo_model の fair 5 の反映漏れも）、CLAUDE.md の階層行。テスト（1 対 1）: `ExtWishRulesTest`（必須 +1・重み +8000・評価器も同じ件数）・`ExtWishOptimizeTest.ExistingViolationsAreRepairedNowThatTheyAreHard`・`StallEscapeSpecTest`・`CheckerReferenceV0`（新旧へ同じ位置で）・`CheckerReportDigestTest` の期待値。C# 独自の `ParityTest` は族の数を 21 へ、合成状態に拡張希望 1 件（全族の発火を確認）。`CheckerReportDigestTest` は不一致のとき全桁を出すように（`Assert.Equal` の文字列差分は途中で切れて期待値の更新に使えない＝テストだけの変更）。本機で MagiEngine.Tests 1,124 件・MagiApp.ViewModels.Tests 677 件通過（スキップ 1 は既存）。WinUI のビルドは CI で確認。〔2026-12-26 追記: `C1EjectionChainPolish` は 2026-10-10 に入った。`SoftCascadePolish` は無いまま〕

- 2026-10-09（Android 3.651.0 と同期・外部レビューの残件）: ① 改名に相談の対象を追従: `ConsultList.FollowRenameInConsults`（人数が同じで 1 か所だけ名前が変わった＝改名とみなし、改名前の名簿で引けた相談を同じ位置の今の名前と名簿の指紋へ書き換える。並び替え・追加・削除は改名とみなさない）を `MagiViewModel.Diagnostics` で `Ui.StaffNames` を書く直前に呼ぶ（元に戻す・やり直すも同じ経路）。② 拡張希望の×: セルのテンプレートで上の余白 4px を Grid の中へ移し（Border の Padding 上 0＋記号の Margin 上 5）、×を 6×6 の `Path`（線）で上端の帯に描く。旧: × は記号と同じ行の範囲の上端にあり、記号の上半分に重なっていた（Android は 48dp のセルで接しかける程度だが、WinUI はセルの高さが記号の行で決まるので重なりが大きかった）。セルの高さは 1px 増えるだけ。凡例に「上端の×＝拡張希望（この日はこのシフト以外）。禁止のシフトが入ると違反の色」（`ExtCrossSwatch`。どの凡例にも無かった）。③ 対象外: 集計の見出し固定（Android `StickyHeaderTable`）。WinUI の集計は Grid 直組みで、移すなら ScrollViewer の ViewChanged で見出しを平行移動する別の作りになる＝今回は移さない。テスト: `ConsultListTest.RenameFollowsTheConsultTarget`（Kotlin と 1 対 1）・`MagiViewModelWs1Test.Ws1EditStaffRenameKeepsTheConsultTarget`（VM の経路。修正を外すと落ちることを確認）。本機で MagiApp.ViewModels.Tests 677 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.650.0 と同期・外部レビュー 4 本の推奨）: ① 相談の照合: `ConsultItem.RosterKey`（積んだときの職員の並びの指紋、`ConsultList.RosterKeyOf`）＝同じ名前の職員が複数いる相談は並びが同じ間だけ位置で開き、並びが変われば「同じ名前の職員が複数いて、どの人か決められません（名前）」で開かない（`ConsultStaff`・`ConsultTargetNote`。職員 ID はデータ項目に無い）。`ChainTarget.BoardKey/StateKey`＝枠を持たない案は出したときの盤面と設定の指紋を持ち、`ConsultList.ConsultChainStale` なら `ResumeConsultChain` は一覧を出さず `ConsultList.Stale`（「直し方を探す」での探し直しを促す）。`PrepareShortageChainFixCoreAsync` の枠に指紋を押し、`ApplyChainPreview`／`PreviewOrApplyFix`／`ApplyFixSuggestion(s, originBoard, originState)` は案の指紋で照合する（旧: 全体の `_fixBoardKey/_fixStateKey` で照合＝あとの探索で上書きされると古い案が門を通り得た）。`AddConsult` は氏名つきの相談に `RosterKey` を押す。② 入力途中の選択: `EditPick`（`GuidedFix.cs`。Kotlin `EditPick`/`resolvePick`/`pickAt`/`pickDays`/`editPeriod` → `EditPick.Resolve`/`PickAt`/`PickDays`/`PeriodOf`。名簿の指紋 `EditPick.RosterOf` は JVM の `List.hashCode()` と同じ値で `ConsultList.RosterKeyOf` と共用＝`string.GetHashCode` はプロセスごとに変わるので使わない。日の集合は中身で比べる `Equals`）。WinUI の `EditView.SyncPick` が希望の職員（`WishStaffCombo`＋`_wishSelectedDays`）と必要人数カレンダーのシフト（`NeedCalShiftCombo`＋`_needSelectedDays`）を名前・記号で追い、並び替え・削除のあとに別の人・別のシフトへ選択日を持ち越さず、期間が変われば選択日を捨てる（旧 `SyncItems` は位置を保つ＝職員の並び替えで別の人の選択日になっていた。Android と同じ欠陥）。選択日を持たない他のコンボ（希望のシフト・日別の一覧のシフトなど）は従来どおり位置のまま。③ 対象外: 勤務表タブの配置（集計の既定・希望の 2 操作の位置）と凡例の短い一覧は、3.648.0 と同じ理由で移さない（Windows の `ScheduleView` は横に全日が見え、集計は常に表示、凡例は phase9 #8 の検索・凡例の折りたたみ）。テスト（Kotlin と 1 対 1）: `ConsultListTest` +2（重複名の期待を新しい規則へ）・`EditLandingTest` +3（Kotlin の 2 件＋名簿の指紋が JVM と同じ値）・`MagiViewModelFixSuggestionsTest` の相談の見直しを指紋つきに＋`ResumeConsultChain_StaleSuggestionIsNotReopened`。本機で MagiApp.ViewModels.Tests 675 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.649.0 と同期・ブロック巡回交換の事前フィルタを必須の正味差分で判定＝探索動学の修正）: `V6HotfixPasses.AdaptiveBlockSwap` の候補生成で c3n の fire 数の前後比較をやめ、巡回を当てた盤面（`work` の浅いコピーに巡回する行だけ差し替え）の `HardDelta.Delta(p, work, cand) > 0`（groupViol/pref/c3w/c3n/covU の厳密な正味差分）で捨てる（Kotlin `hardIncreases`）。正式な採否（`BetterReport`＝HARD が先頭）が必ず却下する候補だけを捨てる＝取りこぼさない。旧は c3w が減って必須の合計が減る交換も捨てていた（反例と測定は Android: 実データ 5 件×開始盤面 7 で最終盤面 35/35 一致、通しの決定論モード 5 件×seed 3 で 15/15 一致）。フラグ名 `PolishGate.FilterC3nIncrease`・カウンタ `c3nFilterSkipped` は互換のため据え置き、ログの語を「必須が増える候補の事前フィルタ＝N 件の必ず却下される検査を省略」へ（`TuningTelemetry`、`MagiViewModel.SetBlockSwapC3nFilter` の操作ログも）。テストから読むため `TuningTelemetry.C3nFilterSkippedCount()` を追加。テスト（1 対 1）: `V6HotfixPassesAdaptiveBlockSwapTest` +2（反例でフィルタ ON/OFF とも必須 2→1／必須が増えるだけの交換は ON が評価前に捨てて OFF と同じ盤面）、`PolishRobustnessTest` の語。本機で MagiEngine.Tests 1,123 件通過（スキップ 1 は既存）。
- 2026-10-09（Android 3.648.0 と同期・勤務表タブの縦配置の見直し）: 移植したのは純ロジックの `ScheduleLayout.VisibleDayRange`（横スクロールで実際に見えている日の範囲＝Kotlin `visibleDayRange`。左上の範囲を暦の週でなく見えている列にする根拠）と `ScheduleLayoutTest` の 1 件。画面側（道具カード 1 枚・凡例のシート・集計の既定折りたたみ・希望の 2 操作の 1 行・週送りでグリッドへ戻す）は電話の縦画面（約 7 列）向けの配置で、Windows の `ScheduleView` は横に全日が見え、検索・凡例の折りたたみ（phase9 #8）と集計の Grid 直組みをそのまま使うため対象外。WinUI の現在週は自前の列計測（`CurrentWeek`）のまま。
- 2026-10-09（Android 3.647.0 と同期・グループ内の回数のばらつき（fair）の重み 2→5＝HF77 明示指示）: `MirrorKeys.WeightsOrdered` fair 5.0・`Evaluator`（`* 5L`）・`DeltaEvaluator.WeightedSoft`（`fair * 5`）・`V6NativeOptimizer.Repair.FairMarginalAt`（`* 5L`）、`MagiEngine.Tests/Fixtures` 3 件の soft（golden 8999・sample_v6 2539・blocked_covu 4758）。native-parity 用の `app/src/main/cpp/magi_native.cpp`・`tools/native/host_parity_bench.cpp`・`app/src/test/resources/*_eval_expected.txt` 5 件を Android 3.647.0 と byte 一致に（C++ の destroy-repair 用 `weeklyMarginalN`/`fairMarginalN` が 3.522.0 から重みなしだった乖離の是正を含む。旧コピーは目次作り直し時点のまま）。テストは Kotlin と同じ直し＝2 人群では退避 1 セルが fair 2 件(10) と covO 1 件(10) で同点になり keep-best に採られないため、`V6HotfixPassesCovOReliefTest`・`WishPinStrictTest`・`V6HotfixPassesAnchoredWindowSwapTest`・`V6NativeOptimizerRsiTest`（C# 独自の `ApplyCovOFree_RelievesFreelyMovableOverCoverage`）は別グループで fair を外し、`AptFairPolishToleranceTest` の算術（非 fair 側を c3m→c2）・`ChangeSummaryTest` の加重 26 と並び・`CheckerReportDigestTest` の期待値を更新。業務ルールの写し `docs/business-logic.md` を Android と byte 一致に（3.643.0〜3.647.0 分の追記を含む）、CLAUDE.md の階層行を 3.647.0 へ。本機で MagiEngine.Tests 1121 件・MagiApp.ViewModels.Tests 668 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.646.0 と同期・外部レビュー 20 項目の是正）: ① B01/B02 相談の対象を氏名・日付で持つ: `ConsultItem(Subject, Note, Staff, Day, StaffName, Date, Chain)`・`ChainTarget(Date, ShiftSymbol, Label, Suggestion)`、`ConsultList.IsoDate`／`DayIndexOf`／`ConsultStaff`／`ConsultDay`／`ConsultCell`／`ConsultChainTarget`／`ConsultChainResumable`／`ConsultTargetNote`（Kotlin と同じ文。「いまの職員一覧にいません（名前）」「いまの期間にない日です（10/12）」「いまの期間・シフトにない枠です（10/3 の「夜」）」）、`Open`「開く」／`Resume`「案を見る」。`Wish(..., date)`・`PreRun(row, staffName, date)`・`Chain(p, hardLine)` は `p.Target`（`ChainFixPreview.Target`＝`PrepareShortageChainFix` が日付・記号で置く）を運ぶ。`HomeView.RenderConsults` は `ConsultCell` が解けるときだけ「開く」、入れ替えの相談は `ConsultChainResumable` なら「案を見る」→`MagiViewModel.ResumeConsultChain`（枠を引き直せれば `PrepareShortageChainFix`、案だけなら `PreviewOrApplyFix`、どちらも無ければ理由をエラーで）、出せない理由は本文の下にエラー色。② T01 別データの読込で `Ui.Consults` を空に（`LoadAsync` の `ClearCsvSaved` と同じ場所）。③ B03 主カードの CSV 保存の行（`CsvSavedLine`）は直した結果の行（`FixOutcomeLine ?? WishCancelOutcomeLine ?? RelaxDoneLine`）と別の `SavedText`（旧: `??` で繋いで片方しか出なかった）。④ L01 `EditLanding.Day`: `LandingFor` は原因が分からない不足で null を返さず `EditLanding(0, null, NeedShift, Day)`、`LandingForProofCore` の DayNeed も日を運ぶ、分析の「設定で直す」相当・セルのシートの「希望を見る」「必要人数を見直す」（`FixSearchText.CoverageFocus`＝人員不足・過剰の印だけ）も日を渡し、`EditView.SelectWishStaff(staff, day)`／`SelectNeedShift(shift, day)` がカレンダーでその日を選んで寄せる。⑤ L03 `EditReturn(Label, Origin, Cell)`（PreRun／Guided／Analysis／CellOrigin）・`EditReturn.Line`「「{label}」から来ました。直したら元の確認へ戻れます。」・`ButtonText`「元の確認へ戻る」、`MagiViewModel.ReopenPreRun`（残る項目が無ければ「つくる前の確認: 残る項目はなくなりました」）。WinUI は `MainWindow.GoEditLandingFrom`→`EditView.SetReturn` の帯（編集タブの先頭）、`ShowTab` で編集タブを離れたら消す。セルからの戻りは `JumpToCell`（WinUI にセルのシートを外から開く口が無いため、注目セルへ寄せるまで）。⑥ L04 原因が分からない着地は月次条件の先頭（`GoEditLanding(null)`＝`OpenEditDoor(0)`＋`EditView.ScrollToTop`）、`VioBuckets.YearSectionForIssueKind`（Range→yr_count・Constraint→yr_cons・Demand/Wish→null）を新設し `AnalysisView` の「設定へ」「設定・希望を編集する」「個人の回数を見直す」が種類で着地（`TriageRow.Kind`）。⑦ 直し方の締切: `CellSheetLogic.FixSearchMs`=8000／`FixSearchQuickMs`=3000・`FixSearchingText(quick)`、`FindFixSuggestions(..., quick)` が `FixSuggester.Suggest(deadlineMs)` へ渡す（セルのシート＝quick、集計のダイアログ＝8 秒）、探索中の行に「やめる」（`CancelFixSearch`）。⑧ `PreviewOrApplyFix`: 2 セル以上は `ChainPreview`（Target＝案そのもの）→一覧、1 セルは即適用。ホームの「この手を使う」・分析の各手・セルのシートの手（ダイアログが閉じてから呼ぶ＝ContentDialog は同時に 1 つ）が通る。一覧のダイアログは `HomeView.MaybeShowChainPreview` から `MainWindow.ShowChainPreviewAsync`（`Ui.ChainPreview` の変化で出す）へ＝ホーム以外のタブからでも出る。⑨ 元に戻す／やり直すで `_pendingGuided = null`、`ApplyFixSuggestion` の成功を操作ログ「改善手を適用: …」にも残す。⑩ U03 `InitBlankState` は来月 1 日からその月の日数（旧 2026-01-01 固定）。⑪ `SetupCounts.Wishes` に拡張希望を数える、希望の試算の失敗は「計算の途中で止まりました。もう一度お試しください」（例外名はログだけ）。⑫ U01 入力破棄の確認: WinUI の編集画面はシフト／グループ／職員／スキル区分／制約／グループ単位の回数／基本の必要人数が**インラインの入力欄**で「閉じる」が無く（シフト種別は選択を替えるときの確認が既存）、ダイアログは個人の上下限（`ShowStaffShiftCellDialogAsync`）だけ＝ここに「入力を破棄しますか？」（破棄／入力を続ける）を同じダイアログの先頭の行で出す（ContentDialog は同時に 1 つ）。一括追加ダイアログは WinUI に無い。⑬ 文言「入替」→「入れ替え」（玉突きの見出し・手順なしの文）。実線枠・編集枠を印の下に敷く件は対象外: WinUI のセルは `Border` の `BorderThickness` で枠を描き、印（×・バッジ・錠）は Border の子＝枠に覆われない（Compose の `Modifier.border` が中身の上に描く問題はこちらに無い）。テスト（Kotlin と 1 対 1）: `ConsultListTest` +3（`TargetIsResolvedByNameAndDate`・`LegacyItemsWithoutNameOrDateFallBackToTheirIndexes`・`ChainTargetIsResolvedByDateAndSymbol`）・`EditLandingTest` +2・`CellSheetLogicTest` +1・`GridDisplayMarksTest.CoverageFocusOnlyForCoverageMarks`・`VioBucketsTest` +1、VM の挙動 `MagiViewModelFixSuggestionsTest` +6（一覧／即適用／相談の見直し 3 通り／元に戻すで案内の結果の行を結ばない）・`MagiViewModelPersistenceTest` +1（読込で相談を消す）。**Kotlin 側の不整合**: `ConsultListTest.targetIsResolvedByNameAndDate` の `listOf("乙", "乙")` の断定は `0 to 11` だが `consultStaff` は位置が一致する 1 を返す（コメント「位置が一致すればそれ」と実装が正、テストの期待値が誤り）＝C# のテストは実装の意味で固定。本機で MagiApp.ViewModels.Tests 668 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.645.2 と同期・実機報告の希望タブ＋design-review の A1）: ① `CellSheetLogic.WishTabLine`（Kotlin `wishTabLine` と 1 対 1）＝`ScheduleView` のセル編集シートの希望タブの行が `Ui.ExtBanned` を読み、拡張希望だけの日を「未登録」と言わず「希望 休・Pｼ 以外（反映済／未反映）」と出す。② 「相談中」を無効 HyperlinkButton から `AnalysisView.TagChip` の札へ（`HomeView.ConsultButton`・`AnalysisView.RenderFix`・`MainWindow` のつくる前の確認は押した場で札に置き換え、入れ替えの一覧は第 2 ボタンを出さず本文に札）＝無効の文字は状態色の 3:1 を割る（ux_test_checklist A1）。テスト `CellSheetLogicTest` に 4 断定。本機で MagiApp.ViewModels.Tests 653 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.645.1 と同期・design-review の是正 3 件）: ① `ConsultList.IsConsulted`／`Done`＝積んだあとの「相談してから決める」は押せない「相談中」（`HomeView.ConsultButton`＝希望の行・候補の下、`MaybeShowChainPreview` の SecondaryButton は `IsSecondaryButtonEnabled=false`、`AnalysisView.RenderFix`、`MainWindow.ShowPreRunCheckAsync` は組み直さないダイアログなので押した場で書き換える）。② 文言: 「入替の一覧と影響を見る」→「入れ替えの一覧と影響を見る」、「この入替を当てる」→「この入れ替えを当てる」、題の「マス」→「セル」、探索中の文。③ Kotlin の第 2 の操作の置き場（主ボタンの下）は WinUI では ContentDialog の SecondaryButton＝既に同じ形。テスト `ConsultListTest`・`ChainFixPreviewTest` の期待値を更新。本機で MagiApp.ViewModels.Tests 653 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.645.0 と同期・思考誘導 UX 仕様の残件 5＝相談してから決める）: `ConsultItem`／`ConsultList`（`Line`・`Wish`・`Shortage`・`Chain`・`Fix`・`PreRun`・`Add`、Kotlin `ui/ConsultList.kt` と 1 対 1）、`UiState.Consults`（セッション内のみ・state 非保存）、`AddConsult`／`RemoveConsult`。入口: ぶつかっている希望の各行（`ShowWishConflictsAsync`）・なおし方の候補の下（`ShowGuidedFixAsync`）・複数人の入替の一覧の SecondaryButton（`MaybeShowChainPreview`）・分析タブの各 1 手（`AnalysisView.RenderFix`）・つくる前の確認の何度つくっても残る行と希望の上限超過の行の右端「相談」（`MainWindow.ShowPreRunCheckAsync` の `Rows(consult: true)`）。表示: 主カードの `ConsultText`「未確認事項 N 件（相談中…）」と `ConsultCard`（`RenderConsults`＝対象・検討内容・［開く］・［済］）。完成の見出しと CSV 書き出しは変えない（ユーザー決定 2026-10-09、Android D10）。`ConsultList.Chain`／`Fix` は必須の増減の文を引数で受ける（族名の表が WinUI にあるため。表示は Kotlin と同じ）。テスト `ConsultListTest` 5 件（Kotlin の 4 件＋VM の追加・重複・削除）。本機で MagiApp.ViewModels.Tests 653 件通過。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.644.0 と同期・思考誘導 UX 仕様の残件 1〜4）: ① `MonthMovePlan.DroppedWishes`（新しい月に無い日番号の通常希望。`NeedsConfirm` に数え、`Lines()` の「消える: 期間の外の通常希望 N 件（新しい月に無い日）」と `KeepNote()`＝「希望を残して移る」でも残らない件数を `EditView` の確認にエラー色で明記）。② 複数人の入替の適用前プレビュー: `PrepareShortageChainFix`（旧 `ApplyShortageChainFix`）は手順を `Ui.ChainPreview`（`ChainFixPreview.Of`＝だれの・どの日の・何→何）に置き、`HomeView.MaybeShowChainPreview` の ContentDialog（必須の増減は `NextActionGuide.FixImpactLines`）→「この入替を当てる」で `ApplyChainPreview`（`ApplyFixSuggestion` の指紋照合・FixApplyGate・Undo を通る）／「やめる」で `DismissChainPreview`。「なおし方を見る」のボタンは「入替の一覧と影響を見る」。Kotlin の `ChainFixPreview` は hardLine/caution も持つが、C# は族名の日本語表が WinUI（`AnalysisView.BreakdownLabels`）にあるため画面側で出す（表示は同じ）。③ CSV 保存済みの印を出力内容に結ぶ: `ExportCsv` が `CsvCtx`（state・盤面・文字列のハッシュ）を記録し `NotifySave` がそれに結ぶ（旧: 保存完了時の盤面＝ピッカーの間に盤面が変わると変わった盤面を保存済みと言った）。`CsvSavedLine` は同じ内容なら「この内容で…保存済み」、違えば「HH:mm に保存した勤務表 CSV は、今の内容と違います（配るなら保存し直してください）」（state と盤面が同じなら比べず、違えば CSV を作り直して比べる＝設定だけの変更は印を消さない）。別データの読込・`SetMonth` で `ClearCsvSaved`。④ つくる前の確認の着地: `PreRunRow.Landing`／`PreRunSheetText.WallLanding`（`GuidedFixRules.LandingForProofCore`・`LandingZeroCap`・`LandingWindow`）、`EditLanding` に `NeedShift`／`CountStaff`／`CountShift`／`Label`、`MainWindow.GoEditLanding`→`OpenEditDoor(needShift, countStaff)`→`EditView.SelectNeedShift`／`SelectStaff`／`ScrollToSection("yr_count")`（`StaffRangeListHost`）。**配置の差**: 個人の回数は Android では年間マスター③（`yr_count`）、Windows では「職員管理」にあるため `GuidedFixRules.DoorFor` が入口 1 に読み替える。テスト（Kotlin と 1 対 1）: `MonthMovePlanTest` +1・`PreRunCheckTextTest` +1・`EditLandingTest` 4・`ChainFixPreviewTest` 2、VM の挙動として `MagiViewModelCsvTest` +2（書き出した内容に結ぶ／書き込み前の変更で「今の内容と違います」）・`MagiViewModelFixSuggestionsTest` +2（一覧を出しても盤面は不変→当てると反映／やめる）。本機で MagiApp.ViewModels.Tests 648 件通過（エンジンは変更なし）。WinUI のビルドは CI（windows-app-build）で確認。
- 2026-10-09（Android 3.643.0 と同期・思考誘導 UX の見直し）: ①「今月の作成条件」の希望の行を `WishEntryCounts`（入力あり N名（拡張希望のみ M名）・未入力 K名、判定記号は「—」）に＝`MonthlyChecklistView.Entry`、未入力があれば「希望なしか、まだ聞いていないかは、ここでは分かりません」の注記。②「AIの解決提案」（`SmartActionCard`）を撤去し、主カードの「直す手があります」の段に手の内容・効果・補助「この手を使う（元に戻せます）」を統合（自動探索も `RenderNextAction` へ）。③直したあとの結果行 `FixOutcomeLine`（`FixOutcomeText.Applied`／`Guided`、`NoteGuidedFix`→`MakeUi` で解消判定、S5 の結果行と同じ鮮度）。④完成見出し「③ 必須条件を満たしました。中身を確認して配ってください。」と `CsvSavedLine`（勤務表 CSV の保存で「この内容で…保存済みです（HH:mm）」）。⑤月の移動の確認: `SetMonth(year, month, bool? clearWishes)` は `MonthMovePlan.Of`（`Ws1Ops.ResizeDays` と同じ規則で引き継ぐもの・消えるものを数える。`ManualPins`／`ExtWishes` の null は空）で確認が要れば `Ui.MonthMovePrompt` を立て、`EditView` が ContentDialog（希望を残して移る／消して移る／やめる）→ `ConfirmMonthMove`／`CancelMonthMove`。テスト: `ChecklistLogicTest`・`FixOutcomeTextTest`・`MonthMovePlanTest`（Kotlin と 1 対 1）、`MagiViewModelEditingTest` の期待値を更新。本機で MagiApp.ViewModels.Tests 636 件通過（エンジンは変更なし）。WinUI のビルドは CI で確認。
- 2026-10-09（Android 3.643.0 と同期・失敗の文言の統一＝棚卸しの残件）: 画面に出す失敗の説明を `FailureWords.Of(e, kind)`（Load／Save／Engine、Kotlin `ui/FailureWords.kt` と同じ分岐）に一本化し、`IoReason` はその委譲に。`Ui.Message` に `e.GetType().Name` が残っていた 11 箇所（背景の反映・背景の失敗・CSV 取込・JSON 読込 2・違反チェック・下書き・最適化失敗・ソフト研磨・他の案・チェック失敗）を利用者の言葉へ。クラス名は従来どおり LogOp に残る。`FailureWordsTest` 2 件（Kotlin と 1 対 1）。`MagiViewModelPersistenceTest` の「読み込めませんでした（」の断定は不変。あわせて `C3nWallRefutedByOneMove` の XML doc を 2 行に縮め、`PolishGate.C3nWallDeepCheck`／`AdaptiveStall` の注記を計測の結果（フィクスチャ待ち／否決）に合わせ、`specs/24.md` の「未対応」を 2026-10-08 の対応済みへ直した。注記: Kotlin の `wallMeasurementSwitchesRoundTripThroughSnapshot`（`PolishGate.snapshot/restore` の往復）は C# に対応テストが無い＝C# の `PolishGate` に snapshot/restore は無く（Android の WorkManager への引き継ぎ専用）、設計上不要。
- 2026-10-09（Android 3.643.0 と同期・適応閾値 PROPOSAL C、既定 OFF）: `V6FinalPort.AdaptiveStallMs`（直近 `AdaptiveStallWindow`=8 個の改善間隔の最大×`AdaptiveStallFactor`=3 を [短, 通常] に挟む。間隔 `AdaptiveStallMinGaps`=3 個未満は無効）、`EffectiveStallMs(adaptiveMs)`（通常分岐だけ縮める＝床・壁の短い閾値はそのまま）、`WatchdogBest.RecentGaps`（改善と改善の間だけ記録）、`PolishGate.AdaptiveStall`（既定 false）、Watchdog 行の「→適応…s」と適応閾値の注記。`HandleOptimize` の呼出は Kotlin と同じ式。テスト 3 件を `StallEscapeSpecTest` に追加（Kotlin と 1 対 1）、既定値の検査に追加。本機で MagiEngine.Tests 1121 件通過（1 件は既存のスキップ）。計測は Android 側ベンチの腕 `adaptive`（結果は Android の history）。
- 2026-10-09（Android 3.643.0 と同期・探索の終わり方の説明）: `V6FinalPort.StopKind`／`StopSummary`（`ActionResult.Stop`。Kotlin と同じ条件と順序で終わり方の種別＝締切／人員不足の床／希望衝突の床／c3n 壁（証明相当・経験的）／通常の停滞、使用秒・予算秒・探索終了時の無改善秒・残る必須件数。壁で止まったときだけ最終盤面を `DiagnoseForbiddenRuns` で診断し、残存分析の `WallProof.DiagnoseBoard` は変えない）とログ行 `StopSummary`、`UiState.StopSummary`（結果が無効になる 8 箇所で null）、`StopExplanation.Of`／`NextLabel`（純関数。`StopExplanationTest` 4 件＝Kotlin `StopExplanationTest` と 1 対 1）、`HomeView` の見出し直下に 1 行（`StopText`）。採否・探索・停止には配線しない＝盤面は不変。本機で MagiEngine.Tests 1118 件通過（1 件は既存のスキップ）・MagiApp.ViewModels.Tests 628 件通過。WinUI のビルドは CI（`windows-app-build.yml`）で確認。
- 2026-10-08（Android 3.643.0 と同期・根拠の精度）: 壁判定の段階化を移植。`ForbiddenRunDiag.Certified`／`ForbiddenRunDiagnosis.AllBlockedCertified`（全セル希望固定＝証明相当）、`V6PortAnalyzer.C3nWallRefutedByOneMove`（`FixSuggester` の 1 手を `Probe.C3nWallDeepMs`=2 000 ms で探し、必須を減らす手があれば壁ではない）、`PolishGate.C3nWallDeepCheck`（既定 false）、`HandleOptimize` の診断デリゲートの段階化と反証／確認の計数（Watchdog 行「1手探索の反証 N 回／確認 M 回」）、`BoardKeyedFlag.Get` の単一実行化。テスト 3 件（`StallEscapeSpecTest`・`V6PortAnalyzerForbiddenTest`）。**パリティの差**: Kotlin は `FixSuggester.suggest(ejectionChain = true)` で多段連鎖の手も探すが、C# の `FixSuggester.Suggest` に `ejectionChain` は無く `C1EjectionChainPolish` も未移植。既定 OFF では同値、ON のときの反証は C# の方が弱い（Kotlin が反証する盤面を C# が「確認」と数えうる）。Android 側の計測（120 s・20 対）では既定 対 HEAD 相当は未決＝区別できず、既定は不変。既定の挙動は不変。本機で MagiEngine.Tests は全件通過（新規 3 件を含む）。〔2026-12-26 追記: `C1EjectionChainPolish` は 2026-10-10、`ejectionChain` は 2026-12-23 に入った〕
- 2026-10-08（Android 3.642.0 と同期・なおし方の件数・玉突き・着地）: ホームの「なおし方を見る」の対象枠を `GuidedFixRules.GuidedFixTarget` に一本化し、ホームの日とダイアログの枠を一致させた。ダイアログは件数行・先頭 8 名（`GuidedFixPreview`）と「すべて表示（ほか N 人）」、候補 0 かつ `ChainVerified` の枠は「複数人の入れ替えを使う（元に戻せます）」（`ApplyShortageChainFix`）、それ以外は原因に対応する着地ボタン（`LandingFor`・`LandingButtonLabel`・`GoEditLanding`）。ホームの「データを見直す」も同じ着地へ送る。保存・読込の失敗文言（`IoReason`）を Kotlin に合わせ、例外のクラス名は画面に出さず W ログへ残す。取込サイズ上限の文言（C# のみ、2026-09-04 レビュー対応）は据え置き。テスト `GuidedFixTest` 2 件を追加し、`MagiViewModelCsvTest` の旧文言の期待値を更新。ViewModels.Tests は本機で 624 件通過。WinUI は本機でコンパイル不可のため CI（windows-app-build）で確認する＝af52ce0 は OpenEditDoor の省略引数で CS1503、7cfe73e で成功。`design-review` と `grilling` は本環境で利用不可のため未実行。エンジン側の 3.642.0 分（`CoverageShortfall.ChainVerified`・`ForbidCount`、`V6PortAnalyzer.ChainFixSuggestion`）は同じ作業ツリーの別作業で、この項では検証していない。2026-10-08 の決定で、年間マスターのシフト編集フォームは未保存の入力があれば別のシフトを選ぶ時に「入力を破棄しますか？」を出す（「入力を続ける」で選択を戻す）。「希望を見直す」は対象の職員を事前に選ぶ（`SelectWishStaff`）。完成の見出しは判定を変えず、担当できない希望が残る時は「必須違反はありません。担当できない希望が N 件あります。」と出す（Android と同じ）。年間マスターの節への着地は `EditView.ScrollToSection`（yr_ws1→シフト一覧、yr_cons→登録済みのルール）で寄せる。仕様は `docs/phase9/specs/24.md`。
- 2026-10-08（Android 3.641.0 と同期・測定スイッチ）: `PolishGate.C3nWallShortStall`（既定 true）。false で c3n 壁による停滞閾値の短縮を外す。測る側（`HandleOptimizeBench`）は Android のみ＝C# は既定のまま、出力不変。
- 2026-10-08（Android 3.640.0 と同期・停滞脱出仕様の残件）: `V6FinalPort.WatchdogBest`（`HandleOptimize` の Volatile ローカル 11 個を 1 クラスへ、`Observe`/`Fire`）・`V6NativeOptimizer.AvoidSets`（RSI の回避集合）を切り出し、`StallEscapeSpecTest` に 3 件（ラッチは改善で降りる・非 covU 内訳・SOFT は avoid に入らない）。`EarlyStop` 行に発火種別。出力不変。
- 2026-10-08（Android 3.639.0 と同期・停滞脱出仕様の固定）: `V6FinalPort.WatchdogBudgetOf`（5 閾値の導出を 1 つの純関数へ）・`ProgressImproved`（1e-6 の監視判定）を抽出し `HandleOptimize` から呼ぶ（ビット単位で同一）。`StallEscapeSpecTest`（Kotlin 1:1、13 件）が Android `docs/stall_escape.md` の表・境界・HF63 の 13 族・effortIters の式・既定値を固定。C# に無い `StallPolishInjection` の既定値だけ除外。
- 2026-10-08（Android 3.638.0 と同期・設定トグル）: 設定画面「探索の強さ」の直下に ToggleSwitch「容認 6% で重い違反の増加も許す」（じっくりのときだけ有効・既定 OFF）。`UiState.AptFairToleranceUnguarded`＝`!V6HotfixPasses.HeavySoftGuard`。テスト `AptFairPolishToleranceTest`（②なしの採用）・`MagiViewModelTest`・`UiStateTest`。出力不変。
- 2026-10-08（Android 3.637.0 と同期・測定スイッチ）: `V6HotfixPasses.HeavySoftGuard`（Kotlin `AptFairPolish.heavySoftGuard`、既定 true）。false で許容 6% の無害化②（重い SOFT の 1 件増を拒む）を外す。切る側の tools/loop は Android のみ＝C# は既定のまま、出力不変。
- 2026-10-08（Android 3.636.0 と同期・実機ログ精査）: 診断ログの設定ミス/案内 12 件打ち切りに「ほか N 件（見出し）」の 1 行、追加精製の進捗段名に「追加精製 」を前置。出力不変。
- 2026-10-08（Android 3.635.0 と同期・外部レビュー UI-02/UI-03/CFG-01）: `Ws1Ops.SetGroupShift/SetGroupShiftRow/SetGroupShiftColumn` は「どの群も担当できるシフトを 1 つ以上残す」を不変条件にし、違反する OFF は同じ state を返す（行一括は休の役割が無い設定で拒否）。ViewModel は休以外の拒否にも理由を出す。`ApplyAlternative` は `Ui.Schedule` を内部と同時に差し替え、再検査失敗は「未確認」と明示。`BeginBoardJob` で `_checkSeq` を進め走っている違反チェックを失効。テスト `Ws1OpsTest` に 3 件。
- 2026-10-08（Android 3.634.0 と同期・外部レビュー対応）: 拡張希望が職員の並べ替え・削除・勤務記号の変更・期間変更に追従（`Ws1Ops`）、保存可否は既存の件との和集合で日ごと（`ExtWishRules.Sanitize`）、登録失敗は `LastExtWishError` を画面に出して選択を残す。`StateFingerprint` に項目の識別子・件数・拡張希望。CSV 取込（職員・希望・個人レンジ）は同姓同名を自動で先頭へ割り当てない（`CsvUtil.AmbiguousStaffKeys`、`StaffUpsertResult.AmbiguousNames`）。希望カレンダーの印は記号 3 つ以上で件数。テスト `ReviewExtWishFollowTest`。SoftCascade・玉突き（NEW-01〜03・05・06）は C# に無い。〔2026-12-26 追記: 玉突き連鎖は 2026-10-10 に入った。`SoftCascade` は無いまま〕
- 2026-10-07（Android 3.633.0 と同期）: 勤務表のセルに拡張希望の印。上端中央の「×」（指定日は控えめな色、割当が禁止のシフトなら MagiErrorBrush）。`ExtWishRules.BannedByCell`→`UiState.ExtBanned`（ApplyWishDisplay で作り直す）、`ScheduleGridModels` に ExtVisibility/ExtBrush。
- 2026-10-07（Android 3.632.0 と同期）: 拡張希望の入力画面。編集タブの希望シフトで日を選んだときの適用パネルに「以外にする（拡張希望）」（禁止シフトを複数選んで登録＝`AddExtWishForDays`）、カレンダーの日に「×記号」、「登録済みの拡張希望」の一覧と削除。ViewModel に `ExtWishViews`・`AddExtWishForDays`（テスト `ExtWishInputTest`）。
- 2026-10-07（Android 3.629.0〜3.631.0・b19aac4 を同期）: 拡張希望（基本希望の否定形＝職員×日の集合×禁止シフトの集合）を移植。`MagiState.ExtWishes`・JSON `extWishes`・`ExtWishRules`（保存規則・希望との排他・禁止表・違反件数 `ViolationReport.ExtWishCells`＝採点外）・ViewModel の `AddExtWish`/`RemoveExtWish` と希望設定の拒否、最適化器の候補生成（約 60 ファイル、Kotlin と同じ箇所に「新しい値が禁止の手を捨てる」判定）・最終番兵（禁止を新しく置いた段を外し、戻した盤面を候補に足す）・`PostChain.StageProbe`。テスト `ExtWishRulesTest`・`ExtWishOptimizeTest`（全アルゴリズム・PolishGate 全 ON の敵対テスト、並列実行しないコレクション）。禁止が無いときの出力は不変（エンジン 1075 件・ViewModel 619 件緑）。移植しないもの: 全SOFT玉突き `SoftCascadePolish`・玉突き連鎖・局所降下・停滞時研磨注入とその外部レビュー対応（OPT-01〜04・OBS-01）・`defaultNarrow`＝いずれも既定 OFF で C# に前提が無い（既定 ON が決まった時点で判断）。C++ の ABI 8 は C# に無関係。入力画面は Android にも未実装。〔2026-12-26 追記: 玉突き連鎖は 2026-10-10 に入った。ほかは無いまま〕
- 2026-10-07（Android 3.624.0〜3.628.0・aed91be まで確認）: 移植の対象なし。玉突き連鎖（`C1EjectionChainPolish`）・停滞時の後処理差し込み（`StallPolishInjection`）・後処理前の局所降下（`PrePostDescent`、測定中）は C# に未移植＝上限秒数・探す範囲・シートの「玉突き」手（`FixKind.EJECT`）・差し込みの設定とログ修正は前提ごと無い。3.628.0 の非表示 3 項目のうち C# にあるのは「禁止の並びも直す」だけで、main `ea2a383` で `Visibility="Collapsed"`。共有文書（business-logic / data-models / sudo_model）に差分なし。玉突き連鎖は既定 OFF のまま＝既定 ON が決まった時点で移植を判断する。〔2026-12-26 追記: 玉突き連鎖は 2026-10-10 に、シートの「玉突き」手は 2026-12-23 に入った。ほかは無いまま〕

- 2026-10-05（Android 3.620.0 同期）: 個人の上限0は緩めない（ユーザー決定）。S6 の試算を自動でも再試行でも始めない（`RelaxTrialEnabled=false`、呼び出し側で止める＝`StartRelaxTrial` 単体のテストは残す）。緩和を誘う文言を「設定で見直す」へ。

- 2026-10-05（C# 単独・出力同一）: CI で `FixSearchFinishingDuringABoardJobWritesNothing` が 1 回だけ「no continuation was posted」で落ちた。背景の探索が `await` に届く前に終わると続きがその場で走り、UI の列に積まれない競合。直し方の探索と違反チェックの `await Task.Run(…)` に `ConfigureAwaitOptions.ForceYielding` を付け、続きを常に UI の列へ積む（実アプリでは元から列で走る経路が大半＝結果は同じ）。

- 2026-10-05（Android 3.619.0 同期）: 画面の日本語の見直し（必須の約束→必須違反、計算では消えない→何度つくっても残る、証明つき・下限の見込みをやめる、目安の回数との差、グループ内の回数のばらつき、でき具合、S6 の文言）。表示のみ。

- 2026-10-04（Android 062a839 同期、3.615.0 探索スイッチ群を「探索の強さ」ふつう／じっくりに統合）: C# 単独の差は 2 つ（出力不変）。①Android の Button/OutlinedButton 2 択は、この移植の既存の選択 UI（旧「希望どうしの衝突で止める」と同じ `ComboBox`）で出す。②`SearchStrength.Apply` は Kotlin の enum メンバー関数に当たる拡張メソッド（C# の enum はメソッドを持てない）。
- 2026-10-04（Android ded1879 同期、後処理チェーンの段ごとの構造化記録）: C# 単独の差は 1 つ（出力不変）。`V6PostOptimizationResult.StageRecords` は positional record の既定値に定数しか書けないため `IReadOnlyList<PostStageRecord>? = null`（Kotlin は `emptyList()`）。`RunPostOptimization` は常に値を入れる。
- 2026-10-04（Android 9039f38 同期、正式 checker の出力同一の高速化）: C# 単独の差が 3 つ（出力不変）。①報告マップの初期容量ヒント `mapCapacity` は移植しない（`InsertionOrderDictionary` に当てはまらない）②`CheckerEquivalenceTest` の乱択は `JavaRandom` なので盤面系列は Android と別③`full_coverage_state.json` は C# に fixture が無く照合対象外（Android 6 件・C# 5 件）。1 回の check は golden 67.8→54.0µs・oct2026 74.9→63.6µs。
- 2026-10-03（Android 05df246 同期、既定 OFF の探索フラグの画面スイッチ）: C# 単独の差分が 2 つ。①`MagiEngine/AssemblyInfo.cs` に `InternalsVisibleTo`（MagiApp.ViewModels・MagiApp.ViewModels.Tests）＝internal の `C1JointLnsPolish.DeltaChildEvalDefault` を画面とテストから切り替えるため（Kotlin は同一モジュールなので不要）。②画面からの実行が `WishConflictFloorMode` を `HandleOptimize` に渡していなかった（Kotlin は渡す＝移植漏れ）ため、`IOptimizationService.OptimizeWithFlagsAsync`（既定実装つき）で 2 引数とも渡す。WinUI の既存スイッチは実行中も無効化しない作りに合わせた。WinUI に「回数の超過を数日がかりで減らす」「公平化/適切回数の研磨をもう一歩広げる」のスイッチが無いのは既存の不足（範囲外）。
- 2026-10-01（Android 勤務表タブの縦寸法の同期、表示のみ・採点・探索は不変）: 移したのは ①セル編集フライアウトの見出し行の［↶ 元に戻す］（ちら見・全体とも。有効条件は `CanUndo && !Running`、押すと戻してシートを開き直す。Kotlin `SheetUndoButton`）②純ロジック `ScheduleLayout`（`BottomBarModeOf`／`ShouldScrollToGridTop`／`WeekRangeCaption`）とテスト 3 本（Kotlin `ScheduleLayoutMetricsTest` の関数部分）。
  移さない: 下部バーの統合（WinUI は `MainWindow` の全タブ共通コマンドバーと `ScheduleView` の `NavBar` が別行で常設、デスクトップは縦に余裕がある）／シートを開く間のバー隠し（フライアウトは軽く閉じる浮き窓で、バーの上に出るだけで下を覆わない）／dp 定数と見える行数の計算（Android 固有の寸法）／タブ入場スクロール・週範囲の左上表示（`ScheduleView` はグリッドを別の ScrollViewer に持ち、日ヘッダの「職員」見出しは固定の別セル。Android の縦スクロール 1 本構成を前提とした変更）。`ScheduleLayout` は表示側から未使用（Kotlin との同名・同値を保つ純関数＝将来 WinUI が使うときの契約）。テスト: ViewModels 612 件（新規 3）。
- 2026-10-01（Android ad62e9b 同期）: 設定の見直しの「必要数を下げる」を日付つきならその日の例外（`NeedDay1/2`）だけ書く形に、「重複を1つ削除」を診断と同じ `V6SanityPort.C3SeqKey`（最初の空白まで）に揃えた。C# は Kotlin 3.475.0 の日別例外の扱いが無く（例外由来の不足でボタンが no-op・診断が残る）、`SettingIssue.DemandDayIdx` を足して Kotlin と同じ挙動にした。純粋部分は `MagiApp.ViewModels/SettingFixLogic.cs`（Kotlin 同名）、ViewModel は単体テスト可なので「見つからない」メッセージも `MagiViewModelSettingFixTest` で固定。C# には 6f（必須/推奨と禁止の連続数矛盾 `mustForbiddenSeqIssues`）が未移植のため、そちらの `c3SeqBody` 置換は対象なし。
- 2026-09-30（Android 364a9bd 同期）: 制約CSVの `群回数`／`スキル群回数` 行も、個人レンジと同じ共有判定 `ConstraintsCsvIO.RangeCellsOk`（空欄か 0 以上の整数・下限≤上限）で取込を中止する（`abc,xyz` 等が 0〜無制限として受理され前の制約一式を置換していた）。すでに不正な c41 値を持つ状態の CSV は直すまで再取込できない（個人レンジと同方針）。CSV 部分取込の文言（「閉じていなくて」）・`UnclosedQuote` のコメントも是正。`KotlinInterop.ToIntOrNull` は全角数字を受理済みで変更なし。
- 2026-09-30（Android 5aa9f1d 同期、利用者決定 B）: 引用符が閉じていない勤務表CSV（重ね合わせ取込）は、読めた部分を確認なしに適用せず、先に「CSV の ○行目までは読めました（N 名分）。…この部分だけ取り込みますか？」［この部分だけ取り込む］［やめる］で確かめる。`CsvPartialImport`（Kotlin 同名・純粋）と `CsvUtil.ParseCsvFull` の行追跡、`UiState.CsvPartialPrompt`、`MagiViewModel.ConfirmCsvPartialImport`/`CancelCsvPartialImport`、WinUI は `MainWindow.ShowCsvPartialPromptAsync`（ContentDialog）。Kotlin の `fun readable` は型 `Readable` と衝突するため `ReadableOf`。C# の ViewModel は単体テストできるので、Kotlin では手順書だけの確認待ちの流れ（保留・適用・破棄・指紋）を `MagiViewModelCsvTest` で固定した（8 件）。乱択の一致テストは `System.Random` のため文字列は Kotlin と別で、検証する性質は同じ。
- 2026-09-30（Android ce2969a 同期、外部レビュー P1・P2）: 手動固定が構造・制約の編集がない保存経路で落ちていた（`ExportWithSchedule`）のに加え、C# は `ExportWithEdits` も `manualPins` を書いていなかった（Kotlin は書く＝移植漏れ）。経路選択を `StateJsonSerializer.ExportCurrent` に切り出して両方直した。同じ名前の職員が複数いる勤務表CSVの行は取り込まず警告（`AmbiguousNames`）。WinUI 側は無変更。
- 2026-09-30（`CheckerReportDigestTest` の移植、Kotlin 同名テスト）: 乱数列（`System.Random` と `kotlin.random.Random`）が違うため
  期待ダイジェストは C# 独自の値。割当削減の移植 be28bba の前（93f7090）と現 main で同じ値になることを確認済み。言語跨ぎの照合はしていない。
- 2026-09-29（C# 単独のテスト修正 0cea50c、製品コード不変）:
  `MagiViewModelEditingTest.UndoAndRedoRestoreWishDisplayImmediatelyFromTheSameSnapshot` が CI で 1 回赤（be28bba、ローカル 8 回は再現せず）。
  Undo が起こした背景の違反チェックが鮮度照合を通った直後に Redo が走ると、Undo 時点の希望表示で上書きする競合。テストで Redo の前に
  Undo の検査を待つようにした（Undo 直後に表示が戻る検証は維持）。テストの 1 対 1 の例外として記録（Kotlin 側に同型の競合があるかは未確認）。
- 2026-09-28（つくる前の確認のゲートとシート、Kotlin 0d085a1 の `runV6FullOptimize`/`proceedPreRun`/`PreRunCheckSheet`）:
  `RunV6FullOptimize` の入口で `PreRunCheck.Build` が `NeedsSheet`（消えない or 外れる ≥1）なら `UiState.PreRunCheck` を立てて止まる。
  `ProceedPreRun`（このままつくる）は指紋を記録して 1 タップで開始（同じ指紋では再表示しない、繰り返しヒントはシート側で出したので
  `hintShown`）、`DismissPreRun` は閉じるだけ。S5 の確定は `StartFullOptimize` を直接呼ぶので通らない。中断の再開は C# に無い（撤去済み）。
  WinUI は `MainWindow.ShowPreRunCheckAsync` の ContentDialog（コードで組む、節と文言は Android と同じ）。行はそのセルへ移る
  （Android の「希望の行は希望シートで開く」は C# のセル編集がタップ起点のため勤務表のセルへの移動まで＝`OpenCell` と同じ扱い）。
  テスト: Android に VM ゲートの単体テストは無いため、C# 側で `MagiViewModelOptimizeTest.PreRunGate_*` の 2 件を追加。
- 2026-09-28（つくる前の確認の同期、Kotlin e8e3648 同日。表示・導線のみ、採点・探索・重みは不変）:
  分類 `MagiEngine/V6/PreRunCheck.cs`（希望どうしの衝突・反映できない希望・配布不可・証明つきの矛盾（コアに希望）・希望件数＞個人の上限／
  手置き×上限 0／上限 0 の密度ヒント／指紋）と行の文 `MagiApp.ViewModels/PreRunCheckText.cs` を Kotlin と同名で移植、テストは
  `PreRunCheckTest`（エンジン）・`PreRunCheckTextTest`（ViewModels、実データの 11 件＋4 件の文を逐語）を 1 対 1。VM の入口ゲートと WinUI のシートは後日（利用者決定 5）→ 同日に上の項で実装。
  同日追記（Kotlin 58e24d0）: 希望件数＞個人の上限は要調整の節へ（シートの条件に数えない）、上限 0 を「入れない指定」と呼び S6 を「例外として上限を緩める」へ
  （NextActionGuide・HomeView の文と確定ボタン）、設定ミス診断 6e の上限 0 は中立の文（`SettingIssue.Neutral`、ログ「[I] 設定の案内」）。採点・MayPlace は不変。
- 2026-09-28（行末の印のシート「回数・偏り」の再構成の同期、Kotlin 5fad61d 同日。表示のみ、採点不変）:
  `GridDisplayMarks.StaffCountSheetOf`（Kotlin `staffCountSheet`、C# は型名 `StaffCountSheet` と衝突するので `Of` を付けた）・`CountChip`・
  `WeeklySkewPhrase`・`Dow0Of`。回数は 2 列のチップ（`Dﾃ  -1回 (3/4)`、個人の下限・上限は `(17/下限20)`）、色は `CountChipBrushes` の 1 箇所
  （不足＝`MagiErrorContainerBrush`・超過＝`MagiWarnContainerBrush`）。曜日の偏りは `Expander`（既定は閉じる、中は `MaxHeight=160` でスクロール）、
  句は e=7×回数−合計・|e|≥4 の曜日を名指し両側併記・各側 round(Σ正のe/7)（`MidpointRounding.AwayFromZero`＝Kotlin `Math.round` と同じ、値は正のみ）。
  公平化は「差 1回 : A4, 有」。`StaffCountLines` はシートの平文。テストは Kotlin の 2 件を 1 対 1（`StaffCountSheetOnTheRealBoard`・`WeeklySkewPhraseMatchesTheScoredDeviation`）。

- 2026-09-27（連携思考誘導UX A〜C の同期、Kotlin f58823f・b2693e8・df41987 同日。表示・導線のみ、採点不変）:
  A＝S6 ダイアログ（`NextActionGuide.RelaxTargetOf`/`RelaxTrialTextOf`＝Kotlin `relaxTarget`/`relaxTrialText`）: 題「設定を緩める候補 — 氏名 8日〜9日 禁止の並び」、
  「希望: 変更しません」「必須違反: h0件 → rr件」「変更規模: 設定 N項目・M人・Kセル」、前提（理由 1 行）／解消に使う設定の見出し分け、
  「この{族}を解消できます。他の必須違反 N件 は残ります。」、窓の外の手は「ほか Nセル（タップですべて表示）」で全件展開（`OtherMoveLines`）。
  族名は C# の慣例どおり `labelOf`（`AnalysisView.BreakdownLabels`）で受ける。テストは `MagiViewModelRelaxTrialTest.TextNamesTheSetAndTheMoves` に Kotlin `RelaxTrialTextTest` の assert を写した。
  B＝ホームの S6 の段（`NextActionGuide.RelaxCardTextOf`＝Kotlin `relaxCardText`）: 見出し「氏名 8〜9日の禁止の並び（必須 5件中 1件）は、設定が壁になっています」＋本文＋
  注記「残りの必須違反 N件はそのまま残ります」（`HomeView.xaml` に `BodyText`/`NoteText`）。S6 の探索中（`RelaxSearching`）は「下限の見込み」と言わず「必須違反が N件 残っています。」、
  進捗行は「希望を変えずに、設定側で直す方法を調べています…」（`RelaxSearchingText`）。主ボタンの順序は不変。
  C＝セルシート→S6 の受け渡し（`CellSheetLogic.RelaxHandoffOf`/`RelaxHandoffLine`/`RelaxSettingsLabel`＝Kotlin `relaxHandoff`、`MagiViewModel.RelaxNoWall`）: ホームで見つかった組の
  起点の窓か手順のセル（必須）なら「設定を緩めると、この禁止の並びを解消できる見込みです（上限 N件）」＋［緩める候補を見る］＝`MainWindow.ShowRelaxTrial` で
  ホームの同じダイアログを開く（セルごとの再試算はしない）。探索中は同じ進捗文。探し終えて組も 1 手も無いときは［設定を見直す］を「回数などの設定を開く」に
  （`AttachFixSearch(settingsLabel)`、行き先は同じ）。テスト `CellSheetLogicTest.RelaxHandoffOnlyForCellsTheFoundSetTouches`（Kotlin 1 対 1）。
  J(7)＝C# 単独のパリティ欠陥: `AnalysisView.BreakdownLabels`／`MagiViewModel.HardFamilyJp` に c3w が無く生キー「c3w」が画面に出ていた（3.542.0 の c3w 追加時の漏れ）。
  族名は計画 §5-d の決定「希望の前日の禁止」で追加（Kotlin `BreakdownLabels.kt`/`hardFamilyJp` は「希望前日の禁止」のまま＝Kotlin 側 J で同語へ揃える）。
  A〜C の同期は Kotlin の 3 コミットに 1 対 1。後続の D〜K（同日）も Kotlin の各コミットに 1 対 1 で、いずれも表示・導線のみ・採点不変:
  D＝板挟みで他の人の手が 0 件なら「同じ違反のもう一方のセル（10/8(木)）を見る」（`CellSheetLogic.ViolationPartnerDays`/`PartnerCellLabel`、`AttachFixSearch(whenNoFix)`）。
  E＝全部 ⚠ でおすすめ無しなら「1 マスでは直りません。前後の日の組み合わせが必要です。」（`SingleCellHopeless`、印が出た後に状態の下へ）。
  E2＝全 ⚠ の理由 1 行（`AllRiskReason`）・「関連セル: 10/9(金) A4（希望・反映済）」（`RelatedCellsLine`）・`FixSearchText.NoFixReasons` の「この並びには本人の希望（…）が入っています。」
  「本人の希望（…）は守ったままです。」（どちらも WishRelated）。
  F＝S5 の改善なしの行「この希望を取り消しても、必須は減らない見込みです（必須 h0件 → pCancel件）。すべての組み合わせを試したわけではありません。」＋S6 の組があるときだけ
  ［希望を残したまま、設定を緩めて試す］、フッタ「希望は、あなたが選ぶまで取り消しません。」、手動固定の行は `WishTrialPinned`、希望タブの注記 2 行。
  未移植＝行タップでセルシートを希望タブで開く（C# のセル編集はタップ位置起点のフライアウト。`MainWindow.OpenCell` はスクロール＋強調まで）。
  G＝手動固定の語（`PinBlockedNote`＝「このセルは手動固定のため、自動では変更しません」、［手動固定する］／［手動固定を外す］、凡例は WinUI が錠を描く位置どおり「左下の錠＝…」）。
  H＝`DayText.Full/Short/Range`（`NextActionGuide.cs`）で日付の表記を 1 か所に。J＝語彙の統一（人員不足・実線の枠＝必須／破線の枠＝要調整（重）・「希望と違う勤務」・
  「本人の希望」「禁止の並び」＝`V6PortAnalyzer` の理由文も・`SettingsLabel.For` の節ごとの行き先＝C の `RelaxSettingsLabel` は撤回）。中断バナー・RunMarker・セルの読み上げ文は C# に無い。
  K＝巡回を違反単位に（`TourItem`/`HardViolationItems`/`TourHeading`/`TourCovULine`、`ViolationRange` が c3n の全日・c3w の 2 日を返す）。C# に巡回の開始ボタンは無いので、
  セルが属する件を「必須違反 k / N ・ …」で示し「次の違反 ▶」が次の件へ移る（旧 `ViolationTour` は据え置き）。
  I＝ホームの主ボタンの優先順位（実行中→未作成→完成→充足不可→不足→1手→探索中→S6 の組→S6 探索中は進捗が主→下限の見込み→関わる希望→問題を見る）は
  Android の `docs/operator_ux.md` §3 の表が正＝`HomeView` の分岐はその順を写す。
- 2026-09-26（手動固定 backlog #41 を同期、Kotlin 0e08cd2 同日）: セル編集シートの［固定する］／［固定を外す］で、そのセルを最適化器だけが書き換えない（`MagiState.ManualPins`、JSON `manualPins`）。
  判定は Kotlin と同じく規則 A の仕組みに載せた: `ScheduleUtil.WishLocked`＝手動固定または実現可能な希望（`WishFixed`）、縛る値 `LockTo`（手動＞希望）、
  `WishMoveAllowed`/`KeepsWishPins(base, cand, strict)` は手動固定を `WishPinStrict` によらず判定。書く経路で `p.Wish` を縛る値として読んでいた所は `LockTo`、
  希望の意味を読む所（`V6SanityPort` 全体・`ConstraintMus`・`ChangeSummary`・`C1DeltaPrefilter`・`V6PortAnalyzer` の pref 件数・S5）は `WishFixed`。
  初期解・入口 Hf66/Hf67・`SoftPolishOnly`・`HandleOptimize` の入口（`WithManualPins`）と最終番兵（固定を崩した段を外す）、`PersonSwapKick`・`ElitePathRelink`、
  S6 `RelaxTrial.ApplyMoves`（固定セルに触れる手順は null）、`FixApplyGate`、「希望で上書き」も Kotlin と同じ。構造編集の添字追従（`Ws1Ops`）・指紋（固定があるときだけ）も同じ。
  WinUI: シートの［割当］で「固定する／固定を外す」、グリッドは左下の錠（希望の丸が右下のため位置は Android の右下と逆）。採点は不変。テストは Kotlin `ManualPinTest` の 1 対 1
  （`MagiEngine.Tests/V6/ManualPinTest.cs`、状態の 1 行は `MagiApp.ViewModels.Tests/ManualPinStatusTest.cs`）。業務ルール・データ項目の写しを Android と揃えた。
- 2026-09-26（希望固定セルの規則 A を同期、Kotlin 同日）: 利用者決定「最適化器は希望固定セルを『希望へ』か『今のまま』にしかしない」
  （希望どおりのセルは動かさない・未反映は希望へ戻してよい・希望でも今の値でもない値へは動かさない）。`PolishGate.WishPinStrict`（既定 true、UI 無し）、
  判定は `ScheduleUtil.WishMoveAllowed`（セル）／`KeepsWishPins`（盤面、規則 A へ緩めた＝未反映セルの持ち越しと希望への復帰を許す）。塞いだ経路は Kotlin と同じ:
  `V6NativeOptimizer.ElitePathRelink`（希望以外は写さない）・`PersonSwapKick`（希望固定の日は交換しない）・`EliteIntegrationPolish`（採用 4 か所を `PinsHold`）・
  `V6HotfixPasses.ApplyCovOReliefPolish` と `V6NativeOptimizer.ApplyCovOFree`/`ApplyC41Free`（2 か所）/`ApplyC42Free`（「希望どおりの値だけ守る」だった）・
  入口 `Hf66DataHardening`／`ClearCappedCells`（上限 0 で外すセルが未反映の希望固定なら埋めシフトでなく希望へ、`Refill`）。hf67・初期解・入口の希望修復は止めない
  （先に検討した「値によらず凍結」はあとから足した希望が載らなくなるので Kotlin でも不採用）。C++ は不変。テストは Kotlin `WishPinStrictTest` の追加 5 件を 1 対 1 で写した
  （あとから足した希望は入口＋決定的後処理の ON/OFF 一致）。業務ルールの写し `docs/business-logic.md` を Android と揃えた。
  Kotlin 側の測定（240 秒×入力 5 件×種 1〜3×OFF/ON）で合格＝既定 ON のまま（開始時に守られていた希望を崩した実行 0・同じ種の HARD 全組一致・
  weighted の差は A/A の揺れの内・あとから足した希望の反映件数は減らない。数値は Android `docs/history/3.4xx.md`「希望固定セルの規則 A」）。
- 2026-09-26（S6 を同期、Kotlin 058ee56 同日）: 実データ fixture `oct2026_grid_state.json` を `MagiEngine.Tests/Fixtures` にも複製（Android と byte 一致）。
  C# の `RelaxTrial.Result` は IReadOnlyList を持つので値の等価を明示（R4 の決定性の比較用）＝出力は Kotlin と同じ（組 {職員11 Cｵ, 職員10 Pｼ}・5→4）。
- 2026-09-25（テスト移植の欠落補填）: Kotlin `SaWishLockTest`（3.334.0）を `MagiEngine.Tests/V6/SaWishLockTest.cs` へ 1 対 1 で写した。`SearchNeverMovesACellThatHoldsAFeasibleWish` は C# でもそのまま通過（パリティ不一致なし、エンジン変更なし）。`StrongPerturbNeverMovesAFeasibleWish` は対象の `strongPerturbFlat` がネイティブ経路専用で C# に移植していない（`SaOptimizer.cs` の移植判断）ため、名前だけ残して Skip とした。
- 2026-09-26（期間の制約（c1）の表示の再設計の C# 移植、Kotlin `claude/merge-wub4fq` 584333f 同日）: `C1Display.Shortages`（新規 `C1Display.cs`）が
  不足区間（From〜To・窓数・印の日・変えられる日の無い窓）を出し、印は不足窓の中の「いまそのシフトでなく、そのシフトに変えられる日」（`Changeable`＝希望固定なら希望どおり、
  それ以外は `MayPlace`）だけ。`DisplayCellClasses` はチェッカーの `vio-c1`（ランの先頭）を落として印に置き換え（チェッカーの場所マップ・採点・探索は不変）、
  窓数 >1 の区間はセル下端の 2px の帯（`BandVisibility`）。セルシート・詳しくは「期間の制約: …」の文と「（この日の○○はすでに数に入っています）」、
  変えられる日の無い窓は「希望や担当の都合で、勤務表だけでは期間の制約を満たせません。」＋希望を見る／設定を見直す（セルシートと職員名の内訳）。
  `UiState.C1Runs` は `C1Shortages` に置き換え、凡例の破線は「期間の制約：この日を○○にすると届く」。テストは Kotlin `GridDisplayMarksTest` の新 5 件を 1 対 1 で写した。
- 2026-09-26（外部レビュー e07bbd5 の是正の C# 移植、Kotlin `claude/merge-wub4fq` b2fe1e7 同日）: 板挟みのボタンを「希望は残して別のシフトを割り当てる
  （希望は未反映になります）」（挙動は据え置き）。`UndoableMessage` を `UiState.OpNotice`（`OpNotice` record、検査の進み具合の `Message` と別のイベント）へ置き換え、
  通知バーは通知の表示中に失敗以外の文言で置き換えない（`CellSheetLogic.MessageMayReplaceNotice`）、「元に戻す」は `UndoSnap.Serial` が先頭のときだけ
  （`UndoNotice`・`NoticeUndoApplies`）。直し方探しは `CellSheetLogic.PanelState`（WaitCheck/NotStarted/Running/Done/Failed、`UiState.FixFailedKey`、
  失敗は［もう一度探す］）で、Running→false・盤面・希望の変化で探し直す。Undo/Redo は `Ui.Schedule` と希望の表示（`ApplyWishDisplay`＝Wishes・
  LockedWishKeys・WishSelfConflicts、報告の反映と共有）を同じ段から即時に戻す。セルの Flyout に［詳しく ▼］（`CellDetailLinesFor`＝重なった族すべて・
  期間の制約（連続 N 区間）、`StaffCountLines`）。Kotlin の `cellSheetRev`（Compose の remember 鍵）は、C# では Flyout が開いている間 `CheckRev`・
  `Wishes` の変更通知で状態の 1 行・補足・印・詳しくを作り直す形にした（editRev は移植していないため。出力の意味は同じ）。テストは Kotlin の追加 4 件のうち
  純ロジック 3 件を `CellSheetLogicTest` に写し、元に戻す/やり直すの希望表示と通知の元に戻すを `MagiViewModelEditingTest` で VM ごと固定。
- 2026-09-25（セル編集シートの再設計の C# 移植、Kotlin `claude/merge-wub4fq` 03f3a2c 同日）: 純ロジックは `CellSheetLogic`（固定配置＝誰も担当できないシフトは出さない・
  利き手で左右反転、1 行の状態＝原因と相手・日・数、印＝おすすめ／必須が増える、板挟み、巡回、回数の 1 行、`FixesByOthers`）を 1 対 1 で移植し、
  `CellSheetLogicTest` は Kotlin と同じ文言を実データで照合する。VM は `MagiViewModel.CellSheet`（状態・印の背景評価）、`FindFixSuggestions` に
  exceptStaff/day、`SetCell` の文言と `UndoableMessage`（通知バーに「元に戻す」）、`UiState.LeftHand`（設定のトグル）。WinUI はデスクトップの
  Flyout のまま同じ順序（見出し→状態→直し方→切替と補足→前日/翌日→固定配置のボタン→閉じる）で薄く組む（画面下の固定パネル・自動スクロール・
  32dp のクッションはタッチ端末の配置なので移植しない＝出力の意味は同じ）。勤務表の要調整の枠を 1.5（必須 3）に。探索・評価は不変。
- 2026-09-25（勤務表の表示専用の印・その場の直し方探しの C# 移植、Kotlin `claude/merge-wub4fq` dd35c1e／dd90119 同日）: チェッカーの場所マップは不変、
  `ViolationReport.C1Runs`（表示専用）と `GridDisplayMarks`／`FixSearchText`（ViewModels、テストは Kotlin `GridDisplayMarksTest` の写し＋実データ
  `oct2026_grid_state.json`）。WinUI: 名前の横の ▼/▲・日ヘッダの「休▲」（旧 ▼N を置換）・c1 は窓幅おきの印・隠れた族の左上の点・セルの
  「この職員の回数・偏り」「連続 N 区間」・凡例の形ごとの族名。違反セル・集計の内訳・印のシートは開いた時点で `FindFixSuggestions(…, focusKey)` を
  始め、`FixDoneKey` で自分の結果を見分けて同じ場所に手／確かめた理由（`NoFixReasons`）と「希望を見る」「設定を見直す」（編集タブの入口 0/2）を出し、
  閉じると `CancelFixSearch`。シフト集計は職員別・日別とも最重 1 クラスでなく族マップの先頭の表示中クラスで塗る（Kotlin 3.559.0 とのパリティ）、
  職員別に「計（期間）」行を足して人員の日数。チップ「連勤」→「並び」、ForbiddenDiag の文言は検証した範囲だけを書く。探索・評価・重みは不変。

- 2026-09-25（画面層の精読 #2 の統合後レビュー 18 件の C# 移植、Kotlin 9f36ad7〈`claude/merge-wub4fq`〉同日）: C# に当たるものだけ。
  停止/失敗の `HasResult` を実行前の値へ（最適化の停止＝`s5 is not null || hadResult`、仕上げの失敗、下書きの停止/失敗）。読込の退避
  （開く前のデータに戻す）は差し替えの確定後に書く（中止で戻しても退避を失わない）。設定の見直しに並び以外の族の同じ行
  （cons1/cons2/cons3w/cons41/cons42/cons41s/cons42s、解決後の値で比較・ワンタップなし）。その比較で `Problem` が Android 3.475.0 の
  数値の trim（cons1/cons2/cons41(s)）を未移植だったと分かり揃えた（前後空白つきの値が 0/∞ に倒れていた＝パリティの修正）。
  期間を縮める確認に勤務表の割り当て、cons1 の入力エラーで欄名を「」で括る。docs の data-models/business-logic は Android の写しへ。
  C# に無いもの: 背景の WorkManager 経路（vm-2 の後始末・再起動後の停止）、表示色の undo（C# の色変更は undo の段を積まない）、要確認バッジ。
- 2026-09-25（画面層の精読 #2 の C# 移植、Kotlin c66a834〈`claude/merge-wub4fq`・main 未マージ〉同日）: Android の検証済み指摘のうち C# に
  当たるものを挙動で 1 対 1 に移植（VM は `MagiApp.ViewModels` にテスト付き、WinUI は配線だけ）。
  **VM**: vm-1 盤面を差し替えるジョブ（`BeginBoardJob`・`RunInBackground`）の開始で直し方の探索を捨てる（`CancelFixSearch`）＋ジョブ中に
  終わった探索は書き戻さない。vm-2 背景結果を反映した後の失敗は「失敗しました」でなく前景 §10 と同じ文言で今の盤面を描き直す（C# は落ちない）。
  vm-3 読込・下書きは差し替え後の診断が中止/失敗したら元へ戻す（読込の undo 消去とヒント記憶のリセットは表示の成功後へ）。`ImportCsvCoreAsync` に
  Android 3.592.0 の巻き戻しが未移植だった＝`RollbackBoardCommit` を足した（外した段の「他の案」も戻す）。vm-4 `RunSummary` を PushUndo・元に戻す・
  やり直し・最適化/仕上げの開始・読込で、`CopilotHint` を読込で消す＋読込で `_lastSettingsSig`/`_lastResultHard`/`_lastTopHardFamily` を
  リセット（Kotlin 925-930 の未移植）。vm-5 読込で他の案・直し方・下限判定を消す。vm-6 通常の実行の失敗も入力の盤面で数え直し `HasResult` は
  実行前の値へ。vm-7 停止で `EngineRan` を実行前の値へ。背景結果の採用/維持で `_lastTopHardFamily` も更新。vmio-5 チップ件数を `NeedFamilies`
  から数える。vmio-6 職員一覧の取込は別形式のCSVを取込の前に断る（`StaffCsvIO.OtherKindOf` 新設＋テスト）。vmio-7 案内先は **C# の画面の
  ボタン名**（設定タブ『データ（種類別のCSV）』の『…CSVを書き出す』、名簿は『名簿CSVを新規データとして取り込む』。Android の「取込種別」
  「コンポーネント別 出力」は C# に無い）。vmio-8 古い重みの数字をコメントから外した（`Editing`・`UiState`・`ViolationChecker`・HF66/HF67/Range）。
  **dashboard**: 1 一括クリアの件数を `WishOutOfScopeCount()` から。3 他の案は適用後も一覧を残し `AlternativeApplied` を太字「適用中」、
  undo の段（`UndoSnap.Alts`）に有効だった一覧を退避して元に戻す/やり直す/巻き戻しで盤面と一緒に戻す。案が長く残るようになったので、
  C# に未移植だった Android 3.529.0 の指紋照合（`_altBoardKey`/`_altStateKey`＝計算後に盤面/設定が変わった案は適用しない）と 3.475.0 の
  再検査の世代（案1→案2 の連打で先の報告が上書きしない）も入れた。5 ホームの自動探索は職員を絞った結果（探索中も）を全体探索へ差し替え、
  「探して0件」の盤面（`FixSearched`）では探し直さない。8 コパイロットの「手修正」は勤務表タブ、取りこぼし分の「希望シフトを編集」は
  編集タブを月次条件で開く（`MainWindow.OpenEditDoor`）。9 「担当できるシフトを増やす」の行き先を年間マスターへ（C# に ① の番号は無い）。
  10 `AnalysisTriage.HomeRemainingLabel`（要調整は件数の族だけ、pt だけなら「残りは偏りのみ」）。11 `GetAlgorithmLabel` の名前（と未同期だった
  3.551.0 の説明文）を Kotlin と一致＋テスト。12 チップの c1 を「期間の制約」、群ルールを「グループルール」。13 「次の一手」は画面下のボタン名。
  15 `RelaxStaffRangePin` は lo==hi の行だけ（連打で2段広げない）。
  **schedule**: 2 上限人数の見出しに「(2パターン時)」（適用パネル・日別の例外一覧・年間マスター）、2パターン目 OFF で上限だけなら適用しない。
  5 右端まで送ったら最終週（`ScheduleNav.CurrentWeekIndex`）・送れないときは「次週」を無効。6 全員への一括の希望は担当できる職員だけ。
  11 同じ見直し候補メモは積まない。取りこぼし分（C# のみ）: 勤務表の希望の丸は担当できる希望だけ（チェッカーの pref と同じ）。
  **editors**: 2 1つだけの並びは受け付けたまま「X（1つだけ）」と出し、禁止の並びは全日禁止の注記（一覧と追加/変更後のヒント）。途中に空欄の
  並びは入力検査と VM の両方で断る（C# は 1番目が空でも通って黙って捨てていた）。3 シフトの改名で表示色のキーを付け替え・削除で取り除く
  （`Ws1Ops`、テスト 4 件を移植。状態の等価のテストは C# の record がリストを参照で比べるので値の比較に置換）。4 個人の合計は 1 以上、
  グループ/スキルグループのレンジは両方空欄を断る（期間の制約は C# が既に厳しい）。5 表示色は `ApplyDisplayOnly`（他の案・直し方を消さず
  検査も回さない、続けての色変更は1つの undo＝`UndoSnap.DisplayEdit`）、何も変えないシフト編集・同じ日数の変更は何もしない（値で比較）。
  7 期間を縮めるとき確認を挟む。取りこぼし分: 全員が個人設定済みのグループ単位の回数は何も書かず知らせる（C# の文言は『解除』ボタン）。
  11 グループ単位の回数の説明を D9 に合わせた。14 画面の語を「グループ／スキルグループ」へ（`Problem` の未解決行・設定の見直し・制約の見出しと
  入力欄・ヘルプ・EditView/AnalysisView の見出しと内訳名。CSV の種別タグとログは据え置き）。15 同じ条件の行は追加/変更で断る（数値は 05=5）。
  並びは Android 3.482.0 の族をまたぐ重複判定も C# に無かった＝同時に移植。既存の重複は消さない（エンジンも dedup しない）。16 入力ガイドの
  ルール件数に cons41s/cons42s/cons3w を足した。
  **当たらない**: vm の「背景投入直後のやめる」（C# は `SetRunning(true)` が先＝隙間が無い）・dashboard-2/4/6/14・schedule-1/3/4/7/8/9/10・
  editors-6/8/9/10(チップ)/12/13（C# に該当画面が無い・既に正しい・デスクトップ）。editors-1 は見出しが無いのでヘルプの一文だけ同期。
  docs は `data-models.md`・`sudo_model.md` の該当行を Android と揃えた。テスト: `MagiApp.ViewModels.Tests` 476→515、`MagiEngine.Tests` 941→947
  （`Ws1OpsShiftColorTest` 4・`StaffImportRecognisesOtherComponentHeaders`・`AlgorithmLabelNamesUseChipVocabulary`）。重み・探索は不変。
- 2026-09-25（診断の文言 2 件を同期、Kotlin 0658d0d 同日）: 設定ミス診断 1c は禁止の並びの窓が 1 セル（単独の禁止シフト）なら関わる希望が
  1 件＝「禁止の並び「X」に希望が当たっています。…」「この希望を取り消すか、…」（複数セルの文言は不変）。HF70・残存分析の集計は 1 件の組も
  数えるので「希望どうしの衝突 N 件」→「希望と禁止の衝突 N 件」（数え方・仕分けは不変）。検査 9 の日別 MUS は証明がコアで希望固定されて
  いない人を `MayPlace` で数える＝上限 0 の人を「。個人上限が0のため置けない人: 名前（シフト）」と名指し（証明・検出は不変）。
  テストは Kotlin の追加・変更を 1 対 1（`WishSelfConflictTest` の 1 セルの窓と複数セルの文言、`ConstraintMusTest` の上限 0 の名指し）。
  `ConstraintMusTest` は Kotlin の `guidanceEmitsDayConflictWithWishLabels` も写した（ヘッダの「`BuildGuidance` 未移植のため対象外」は
  既に移植済みで陳腐化していた）。業務ルールの写し `docs/business-logic.md` を Android と byte 一致に。文言とログだけ＝盤面は不変。
  `dotnet test MagiEngine.Tests` 941/941 緑。
- 2026-09-25（native-parity の道具を Android a493677 と同期、C# 側のツールだけ＝エンジン出力は不変）: この repo の native-parity は直下の
  `app/src/main/cpp/magi_native.cpp`・`tools/native/host_parity_bench.cpp`（フォーク時の写し＝Android 3.442.0〈1e3afa4〉と同一）と、
  3.522.0 より前の重みの期待値（`app/src/test/resources/*_eval_expected.txt`、C# の `MagiEngine.Tests/Fixtures` の複製とも別物）を突き合わせて
  いただけで、緑でも現行の Kotlin とは切れていた。`state_to_flat.py` だけ #38 の skillIdx で部分的に進んでいた。
  差分: `state_to_flat.py`＝restIdx を `Shift.role`（`"rest"`/`"none"`）で解決し明示の role が無いときだけ記号"休"、無ければ -1（旧: 記号"休"、
  無ければ 0。3.603.0/N5）・欠損/null セルを -1（旧: 0。3.475.0）・負の staffRange は未設定（3.509.1）・apt は個人の下限/上限がある組を除外（D9）
  ＋到達範囲クランプ（3.508.0。旧: 個人範囲へのクランプ）・cons3w ブロック（3.542.0）。`host_parity_bench.cpp`＝cons3w の読込と CONS-GUARD・
  `buildPlacementTables`/`buildC3wBan`（3.507.0/3.542.0）・`--expect` の族単位照合（3.524.0）・fair の `fairDevOfBucket`（3.538.0）。
  flat 形式（cons3w）と C++ の関数が 3 ファイルで噛み合うので、変換器だけでは同期できない（旧 bench は cons3w を読まず後続の読み位置がずれる）。
  対応: `tools/native/`（`state_to_flat.py`・`host_parity_bench.cpp`・新規 `test_state_to_flat.py`・`gen_toc.py`）、`app/src/main/cpp/magi_native.cpp`、
  native-parity が読む `app/src/test/resources/`（期待値 3 件を更新、`full_coverage_state.json`/`full_coverage_eval_expected.txt`/
  `sept2026_eval_expected.txt` を追加）を Android と byte 一致にした（期待値は `MagiEngine.Tests/Fixtures` の複製とも一致）。`native-parity.yml` は
  Android と同じく変換の前に変換器の自己テスト（`test_state_to_flat.py`＝restIdx・欠損セル・skillIdx の既定）を回し、fixture を 5 件
  （full_coverage＝20 族すべて非ゼロ、sept2026＝fair の達成率モード）にした。Android との意図的な差は `uses:` の 4 行だけ＝`@v4` のまま
  （Android 3.570.0 の SHA ピン留めはこの repo のほかのワークフローに無い＝repo 内の書式に揃える）。2026-09-24 の「`tools/`・`app/` は触らない」は
  native-parity が読む範囲について撤回＝Android と同日に同期する（`app/` の Kotlin ソースと `release-build.yml`〈`v*` タグのみ〉は対象外のまま。〔2026-12-26 追記: `release-build.yml` は消し、`uses:` は SHA に固定した〕）。
  検証（ローカル、ワークフローと同じ手順）: 自己テスト 6/6、変換 5 件、g++ ビルド、`--expect` 5 件 MATCH（族単位 20 族も一致）・約 600 万手で mismatch 0、TSAN `--shared-only` 緑。
- 2026-09-25（backlog #38 を同期、Kotlin 9764924・60e79d4〈#221、作業ブランチの c03a5ca を squash〉同日＝利用者の決定）: `Staff.SkillIdx` の既定を 0 → **-1（未所属）**＝`MagiState.cs` の
  既定値・`StateJsonSerializer` の `OptInt("skillIdx", -1)`・`tools/native/state_to_flat.py`（native-parity）。職員追加・名簿取込（テンプレ/一覧）・
  キーの無い JSON（白紙開始の種）は -1、保存済みの明示の値はそのまま。`Ws1Ops.AddSkillGroup` を新設して `MagiViewModel.AddSkillGroup` から呼ぶ＝
  スキル群が 0 件で最初の 1 群を作るときだけ全員を -1 にしてから足す（群 0 件の間の値は採点に効かない＝その時点で点は変わらない。
  3.327.0 の検査 2i「自動で書き換えない」からの意図的な逸脱）。群が 1 件以上なら割当は触らない。検査 2i のコメントを実態（範囲外だけを見る）に
  合わせた。探索の組分け（等しい skillIdx で職員をまとめる研磨）はキーの無い JSON で全員一律 0→-1＝組分け不変（Kotlin 側で盤面ハッシュ 8/8 一致）。
  ただし明示の 0 で保存した古いファイルに後から職員を足すと新しい職員だけ -1 になり、`WishIslandPolish`・`AdaptiveBlockSwapPolish`・
  `C3RotationPolish` の組分けが変わる＝スキル群 0 件でも最終盤面は変わりうる（採点は不変。Kotlin の history と同じ注意）。
  `StateFingerprint` はキーの無い JSON で読込直後の値が変わる（鮮度判定だけ、保存ファイルは明示の値を書く）。テスト: `Ws1OpsSkillGroupTest` 6 件を
  1 対 1、`Ws1OpsTest` の群の再追加を `Ws1Ops.AddSkillGroup` 経由へ、`MagiViewModelWs1Test` の既定値の期待を -1 へ（範囲外の 0 を見るテストは
  明示の 0 で組み立て直し）＋最初の群の配線 1 件。docs（data-models・sudo_model）を Android と揃えた。重み・探索は不変。
- 2026-09-25（独立レビュー: 編集タブ「職員管理」のスキル区分コンボ、C# のみ＝出力不変）: ①「追加」がコンボの選択（＝直前に見ていた職員の
  スキル区分）を新しい職員へ書いていた。Android の `addStaff` は区分を選ばない（`Staff` の既定値のまま）＝書かないように揃えた
  （コンボは選択中の職員の値を映すだけ）。②保存値が範囲外（区分が無いのに 0 など）だとコンボが前の職員の選択のまま残り、「改名・所属変更」が
  それを書き戻していた＝`MagiViewModel.StaffSkillComboIndex`（-1・範囲外は「(なし)」、Android `StaffManageCard` と同じ読み）で常にその職員の
  値を映し、`SetStaffSkillFromCombo` は取り込んだ位置からコンボが動いたときだけ書く（触っていない範囲外の 0 を黙って書き換えない）。区分の増減で
  番号がずれたら取り込み直す。③コメント「既定0=未所属」は誤り（0＝先頭の区分、-1＝未所属）＝①の書き換えで削除。`Staff.SkillIdx` の既定値は
  backlog #38 の判断待ちで触らない。テスト 3 件（`MagiViewModelWs1Test`）。盤面・評価は不変。
- 2026-09-25（独立レビュー: `MagiApp.ViewModels.Tests` を CI で回す・間欠的に赤いテストの原因を直す。C# のみ＝出力不変）: このテストは
  どのワークフローからも実行されていなかった（2026-09-20 の記録どおり）＝`windows-engine-check.yml` の ubuntu ジョブに Restore/Test の
  2 ステップを足した（`MagiEngine.Tests` と同じ書き方）。入れる前に、手元で約 4 回に 1 回赤かった
  `ApplyStructureWithMessageWs1ResultAppliesStateAndScheduleAndReportsOnCompletion` の原因を詰めた: xUnit の `AsyncTestSyncContext` は
  `await` の継続をスレッドプールへ投げるだけで（実アプリの UI スレッドのように直列化しない）、背景の違反チェック（最小データで約 0.3 ms）が
  テスト本体の次の行と並行して終わる。このテストは呼び出し直後の「（違反チェック中…）」を読むが、間の `Assert.Equal(int[][])` が
  そのプロセスで初回（JIT 約 7.5 ms）だとエンジン側が温まっていれば毎回完了文に上書きされていた（その条件で 3/3 赤 → 修正後 3/3 緑）。
  途中の文言は `PropertyChanged` で設定された瞬間に捉える形に。同じ型（背景の完了を「まだ」と決め打ち）は、背景チェックを呼び出しの中で
  完了させる一時改造で全件洗い出した: `OpLog[0]` を読む 4 件（完了ログが先頭に積まれる）は位置でなく中身で探す、
  `RefreshCheckDiscardsAStaleRunWhenASecondCallSupersedesTheFirst`（2 ms 止めると赤）と `V11_CancelledTrial_DoesNotStoreResult`（試算
  約 0.5 ms、20 回に 1 回赤）は UI スレッド代わりの `TestSupport/QueuedSyncContext`（継続を溜めてテストが回す）で走らせる＝前者は古い
  チェックが計算を終えてから追い越して seq による破棄を決定的に確かめる。スキップ・無効化はしていない。製品コードは不変。
- 2026-09-25（実データ精読の検証で判明、設定ミス診断の文言 1 件）: 「「X」の必要人数」（全担当者の上限の合計 < 必要数）の本文の 2 か所目が
  `$` の無い文字列で、画面に「合わせて{gap}回ぶん必ず残ります」とそのまま出ていた（Kotlin は数値）。Kotlin と C# の診断を無作為な盤面 300 件で
  突き合わせて見つかった唯一の差（ほかの 298 件は希望どうしの衝突・日別/職員別 MUS・S5 の候補まで一致）。`$` を付けて Kotlin と同じ文に。
  回帰テスト `DemandAboveStaffCapsStatesTheGapInBothPlaces` を Kotlin と両方に置いた（C# は修正を外すと赤）。診断の文言だけ＝盤面は不変。
- 2026-09-25（実データ精読の UI 層を同期、Kotlin ce6b1c2 同日）: S5 の候補に希望どうしの衝突の兄弟の希望を足す＝`MakeUi` が
  `V6SanityPort.WishSelfConflicts(st)` を `UiState.WishSelfConflicts` に載せ、`NextActionGuide.WishTrialCandidatesOf` は pref のセルを含む組の
  ほかの希望を S5a の行にする（古泉 10/25 が pref のとき 10/26・10/27 も並ぶ。既に行がある (職員, 日) には足さない）。設定の見直しの一覧は
  編集タブの入力診断・分析タブとも 6 件で切れ、「分析タブの設定見直しに全件」は誤りだった＝両方に 48px の「すべて表示（ほか N件）」
  （`AnalysisView.ShowAllIssuesButton` を共有）。テストは Kotlin `WishTrialCandidatesTest` の 3 件を 1 対 1 で写した。UI のみ＝盤面は不変。
- 2026-09-25（設定ミス診断の取り残し 2 件を同期、上の実データ照合で判明）: 同じ実データで C# の診断が Kotlin と 3 件食い違っていた。
  ①検査 6e（希望件数＞個人上限＝上限超過は解消できない、Kotlin 3.521.0）が未移植＝荒井 Cｵ 上限 0×希望 12 件（high 12 の原因）と
  大島 有 上限 0×希望 1 件が出ていなかった。②`AptBalances` に Kotlin の capKnown ゲート（必要人数が 1 日でも未定義なら上限として比べない）
  が無く、「有」の適切回数の合計 4 を席 0 と比べて誤警告していた。両方を Kotlin どおり入れ、実データの 10 件が Where/Problem/Fix/WishKey まで
  Kotlin と一致。Kotlin に該当テストが無いため C# 側に `WishCountAboveStaffCapIsReported`・`AptBalances_SkipsShiftWithAnUndefinedDay` を追加
  （外すと両方赤を確認）。診断だけ＝盤面は不変。上流の同日コミットへ rebase 後 `dotnet test MagiEngine.Tests` 931/931・`MagiApp.ViewModels.Tests` 469/469 緑。
- 2026-09-25（実データ精読の是正・エンジン層を同期、Kotlin d2421af 同日）: B1＝`ConstraintMus.DayProvablyInfeasible.CanServe` が希望固定より先に
  `MayPlace` を見て、上限 0 のシフトへ希望固定した人を席に数えず「N件は同時に成立しません」を誤って出していた＝希望固定を優先
  （`Hf66DataHardening` と同じ）。同型で `StaffProvablyInfeasible` の強制下限(C)が置けないシフトへの希望固定の日を差し引く。N2＝
  `V6SanityPort.WishSelfConflicts`（`WishSelfConflict` 組、c3n の窓がまるごと希望固定／c3w の前日も希望固定）を新設し、設定ミス診断 1b を
  それから読み（文言不変）、1c（禁止の並びに希望どうしで当たる、ワンタップなし）を追加。B4/B5＝HF70 の「希望以外HARD」と残存分析の
  「まだ狙える」から組が必ず生む分（`WishSelfConflictHard`）を除き、別項目で出す（ログだけ）。B3＝`SaOptimizer` のコメント是正（挙動不変）。
  テスト `WishSelfConflictTest`（9 件）と `ConstraintMusTest` の 2 件を 1 対 1 で写した。業務ルールの写し `docs/business-logic.md` を Android と揃えた。
  実データ（11 名×31 日）で Kotlin と同じ組（古泉 c3n 10/25-27・福澤 c3w 10/1-2・大島 c3n 10/10-12）・10/11 の誤検出の消失・HF70「希望どうしの衝突 3 件」を確認。
  探索・採否は不変（変更は診断とログだけ）。`dotnet test MagiEngine.Tests` 929/929・`MagiApp.ViewModels.Tests` 469/469 緑。
- 2026-09-25（既定OFF台帳の整理②を同期、Kotlin 同日）: `V6OptimizerOptions.RoleBudgetFit`・`RsiPlusPhaseBudgets` と、`RunRsiPlus` の
  位相 0 秒ガード（既定式では各位相 ≥10s/5s で常に偽）を撤去（Android 3.601.0 で有意差なし、出力不変）。3.600.0 の既定 ON ガードは不変。
- 2026-09-25（既定OFF台帳の整理②を同期、Kotlin 同日）: `PolishGate.PostChainKeepBestFinalOnly`／`PostOptimizationParams.PostChainKeepBestFinalOnly`／
  `PostChain.RestoreBestIfWorse` とテスト `FinalOnlyDefersRollbackToChainEnd` を撤去（Android #36 で勝11/負36 p=0.0003＝不合格、出力不変）。
- 2026-09-25（既定OFF台帳の整理②を同期、Kotlin 同日）: `PostOptimizationParams.PostChainRunningKeepBestAcceptTies` と `PostChain(acceptTies:)` を撤去
  （Android 3.610.0 #36 B で必須増 1＝不合格、出力不変）。テスト `RunningKeepBestAcceptTiesKeepsLateralMove` は既定側だけ残し
  `RunningKeepBestRollsBackLateralMove` へ改名（Kotlin と 1 対 1）。
- 2026-09-25（`HandleOptimize` に任意の `seed` を同期、Kotlin 同日）: 末尾引数 `long? seed = null`。非 null のとき `optsR.Seed` へ渡す（後段 ALNS・ExtraRefine は `optsR with` で継ぐ）。
  null は従来の `Seed = 0`（時刻由来）＝既定出力は不変、0 も時刻由来。並列ワーカー・壁時計予算・後処理の時刻由来の種は残るので盤面の再現は保証しない。
  テストは `ZeroCapExclusionTest.Seed`（静的な `lastOptimizerSeed` を読むので並列化しない collection）。Android backlog #38 D2（`Staff.SkillIdx` 既定 0、
  `Model/MagiState.cs:36`）・#39 SI-3（初期解の C1 充足がシフト順依存）は C# も同じ挙動＝Android の決定待ち。
- 2026-09-25（既定OFF台帳の整理を同期、Kotlin 同日）: Android が測定で否決済みの既定OFF分岐 8 件を撤去（出力不変、決定的後処理の盤面ハッシュ 8/8 一致）。
  C# にあったのは `PostOptimizationParams.CovOReliefEarly`（HF66 直後にも covO 退避、Android 3.554.0 で必須増 4＝不合格）だけ＝分岐ごと撤去、
  最終段の `CovOReliefEnabled` は不変。残り 7 件（`lnsWeightDebt`・`useDynamicBlockLens`・`stallEscalation`・VCR の `familyPriorityScoring`/`bestOfK`/
  `debtLaneSlots`・`SaParams.officialTieBreak`）は C# へ移植していなかった＝変更なし。
- 2026-09-25（S5 T8 言語跨ぎ契約を追加、Kotlin 同日）: `Fixtures/wish_trial_expected.txt`（Android と同一の複製、Kotlin で生成）を `WishTrialCrossLanguageTest` が `WishTrial.ControlOf/Trial` で再計算して照合。調整なしで一致＝出力不変のテスト追加のみ。
- 2026-09-25（HARD 差分の事前却下を同期、Kotlin edbce82 同日）: `HardDelta.cs`＋`PolishGate.HardDeltaPrefilter`（既定ON・UI 無し）を循環交換 k=2,3 と C1広域ビームへ。パスが必ず却下する候補（HARD 正味増）だけ checker を省く速度専用＝盤面は ON/OFF で同一。テスト `HardDeltaPrefilterTest` を 1 対 1 で写した（Δ＝checker 差の性質テスト、ON/OFF 盤面一致）。
- 2026-09-24（S5 VM・画面のレビュー対応を同期、Kotlin 同日）: 本実行の失敗分岐は「盤面は未変更」を前提にしていたが、維持・採用の書き込みの後
  （`PushReportAsync`/`CaptureAlternatives`）で投げると、S5 は入力 (ns, B) を描き直して「つくれませんでした」と出し、VM と自動保存は結果を持つ
  食い違いになっていた（S5 以前の非 S5 も文言だけ失敗で画面は古いまま）。`_state` が st0 から差し替わっていたら今の (state, 盤面) で数え直し
  「勤務表の作成は終わりましたが、最後の処理でエラーが起きました」（S5 は取り消しの注記つき）を出す。差し替え前の失敗は従来どおり。ホームの
  充足不可カードの S5b 版は重複除去前の `WishPinned` で判定し、例の日も希望で固定された人がいる日から取る。§9 の結果行は見出し（太字）に足さず
  別の `OutcomeText`（本文）へ（Kotlin と同じ見た目）。テスト: 採用後の他の案の取り込みで投げる（S5/非 S5）・確定直後の `Ui.Wishes`（I14）・
  Stop/BeginBoardJob で試算の Busy が消える・V1/V12 を B より厳密に良い結果にして採用分岐を通す。`dotnet test MagiEngine.Tests` 912/912・
  `MagiApp.ViewModels.Tests` 468/468 緑。検証での追補（Kotlin 同日）: 描き直しの `PushReportAsync` もまた落ちたときの代替は盤面を入れず、
  採用の分岐では画面が B のまま「表示は今の勤務表です」と出えた＝代替でも `Ui.Schedule`（と Kotlin にある `HasResult`）を今のものへ。操作ログの
  「失敗（結果の採用後）」と §2.1 のコメントも Kotlin に揃え、代替の分岐のテストを足した。

- 2026-09-24（外部レビュー R2/R3/R5/N9/N10 を同期、Android ab9c9a4・72d682f・監査で見つけた N10 の取り残し）: R2＝制約CSVの並びを行末まで読む
  （`ConstraintsCsvIO.Pat`/`PatHasGap`）。R3＝c3n 診断の正味 HARD に c3w を算入（`V6PortAnalyzer.Forbidden.cs`、c3n 壁の停滞閾値選択にも効く）。
  R5＝`V6FinalPort.IsStructuralHardResidual`（covU が床以下のときだけ真、既定 OFF の `extraRefineRequirePostHardDrop` 用）。N9＝無変更パスに巻き戻し印を
  付けない。N10＝`FixSuggester.TryOps` とミニ再最適化（Window）で回数固定を崩す手を弾く（Window は Kotlin 側も同日に修正）。R4 は C# に
  `EpochOverrunCount` が無く対象外。業務ルールの写し `docs/business-logic.md` を Android と揃えた（N11 の明記と許容 ON の判定結果）。

- 2026-09-24（外部レビュー N1/N2 を同期、Android 同日）: N1＝休みOFFが保存→再読込で ON に戻る（保存が非休を `role:""` で書き、読込の後方互換が
  「Rest 無し＝旧JSON」と見て記号"休"へ付け直していた）。`StateJsonSerializer` の保存を `"rest"`/`"none"` にし、明示の role が1つも無いときだけ付与
  （`""` は従来どおり付与＝既存の保存の互換）。CSV 取込（Roster/FlatRosterCsvImport）は C# では元から休みを付けていた（Kotlin 側を今回そろえた）。
  N2＝`StateFingerprint` に `Shift.Role` を混ぜる。`StateParserTest`（Kotlin `StateParserTest.kt` の 1 対 1 移植、N1 の 4 件を含む）・
  `StateFingerprintTest` に休みの付け替え/OFF を追加。N5（`tools/native/state_to_flat.py`）は Android だけ（この repo 直下の `tools/`・`app/` は
  フォーク時の写しで未使用＝触らない）。`dotnet test MagiEngine.Tests` 905/905・`MagiApp.ViewModels.Tests` 463/463 緑。

- 2026-09-24（S5 VM・画面を同期、Kotlin cc17c27）: `RunV6FullOptimize` を `StartFullOptimize(pushUndo, s5)` へ分け、確定は Undo を 1 回だけ積む。
  C# だけの差: 試算の取消（`CancelWishTrial`）は `ClearFixState`/`PushUndo`/`Undo`/`Redo` に入れない（C# の `ClearFixState` は PushUndo 等から
  呼ばれる＝入れると結果保持の規則が崩れる）。WinUI は `dialog.Hide()` の後に確定、finally で試算を止める。`MagiViewModelWishTrialTest`（V1〜V12＋2）を追加。

- 2026-09-24（Kotlin 3.475.0 の取り残しを同期: `ScheduleUtil.NormalizeSchedule` の欠損セル）: 行が短い・行が無いセルを `0`（先頭シフトの勤務）
  で埋めていたのを、Kotlin と同じ `-1`（未割当）へ。自前の doc コメントは元から -1 と書いていた。S×T の盤面では出力不変。Android の S5 設計
  （`magi7ichiro-fork` の `docs/s5_wish_trial.md`、C# 移植計画は §11）の敵対的検証で見つかった。`dotnet test MagiEngine.Tests` 888/888・
  `MagiApp.ViewModels.Tests` 445/445 緑（`NormalizeSchedule_MissingCellsBecomeTheUnassignedSentinel` を追加）。

- 2026-09-22（Kotlin 07e9335 同期: エポック超過の診断をプロセス凍結と締切漏れで出し分け）:
  実機ログの予算超過3回は全ロールが同秒数だけ超過＝プロセス凍結だった。`EpochOverrunLog`（`V6NativeOptimizer.Sizing.cs`）が
  実秒数の幅≤max(30s,最大の5%)なら凍結と書く（探索動学不変）。Kotlinの既存テストと新テストを1対1で
  `V6NativeOptimizerPortfolioSizingTest`へ移植（C#側は元々未移植だった）。`dotnet test MagiEngine.Tests` 880/880緑。

- 2026-09-22（Android backlog#28/#34/#35/#36 のtools/loop A/B判定結果を同期。計装のみ移植・機能は既定OFFのまま）:
  Android側でこのセッションに実施した4件のA/Bベンチ判定はいずれも**既定OFF維持**（Kotlin側もフラグ・コードは
  残すのみで昇格していない）＝C#側の対応する挙動を変える必要はない。
  - `RunRsiPlus`（`V6NativeOptimizer.RsiPlus.cs`）の4フェーズ（Seed/Hypothesis/Refine/Polish）へ実測ms計装を
    追加（Kotlin commit c7abfab を同期）。実機で観測された量子比最大約181倍（backlog#34）がどのフェーズで
    生じたか従来ログでは特定できなかったため。探索動学・スコアは無変更。`dotnet test MagiEngine.Tests` 878/878緑。
  - `RsiFocusRotationPersist`（backlog#28、既に3.592.0でC#へ実装済み）: Android実データ4件のA/Bで全件悪化
    （golden +2.49%等）と判定・既定OFF維持を確認。C#側は元々既定OFFなので変更不要。
    （2026-09-22 Android側の机上見直しで「有意差なし・便益の証拠なし」へ訂正。結論＝既定OFFは不変）
  - **Android 3.612.0 思考誘導 UX（S0/S1/S3/S4）を移植（2026-09-23）**: ホームの未完成時の主ボタンを「今すぐ直せる不足→必須を
    減らす1手→（探索中は見出しのみ）→下限の見込み→希望が関わる→問題」の順に1つ（`HomeView.RenderNextAction`）、1手カードと分析タブの
    候補に「必須の約束: 減る/変わらない/増える」「注意」（`NextActionGuide.FixImpactLines`）、ボタンは「この手を使う（元に戻せます）」、
    「ぶつかっている希望」の一覧（`NextActionGuide.InvolvedWishes`＋`ShowWishConflictsAsync`）。`UiState.FixSearched`/`StalledHardFamilies`
    と、盤面が変わったら古い探索結果を書き戻さず探し直す照合も同じ。テストは Kotlin `FixImpactLinesTest`/`InvolvedWishesTest` を写した。
    **C# だけの差**: 希望の一覧から押したとき、Android はそのセルのシートを開くが、この移植のセル編集はタップ位置を起点に出すため、
    勤務表のそのセルへスクロール＋ハイライトまで（`MainWindow.OpenCell`）。セルシート側の変更（3.612.0 の必須/要調整の見出し・折りたたみ）は、
    この移植のセル編集がセルごとの違反を列挙していないので対応箇所なし。あわせて `_lastTopHardFamily` を採用盤面から取るよう修正
    （Kotlin 3.475.0 と同じ。旧 C#: 入力維持の分岐でも捨てた盤面の族を次回のヒントに使っていた）。
  - `PushUndo()` が改善提案と「他の案」を消していなかった（Kotlin `pushUndo` は 3.475.0/3.529.0 から消す）＝セル編集・取込の
    あとも別の盤面で計算した提案が残りえた→Kotlin と同じく消す（2026-09-23、`PushUndoDropsPendingSuggestionsAndAlternatives`）。
    これで `MagiViewModelBackgroundTest` の潜在的な順序依存が表に出た（止めた背景 Task を待たずに次のテストへ進み、その後片付けの
    `SetRunning(false)` が次のテストの実行中フラグを下ろす）→止めた Task の終了を待つ `StopAndDrain` に（15/15 回緑、修正前 2/8 回赤）。
  - `C3nMarginLnsPolish` の呼び出しに seed（`seedVal ^ SeedTag.C3nMargin`＝Kotlin `seed xor SeedTag.C3N_MARGIN`）を渡すよう修正
    （旧: 既定値固定で Kotlin と乱数列が違った。既定 OFF のため既定出力は不変、2026-09-23）。
  - **`PostChainRunningKeepBest` を移植・既定 ON（Kotlin 3.610.0 同期、2026-09-23）**: 後処理チェーンの走行 keep-best
    （畳み込むたびにチェーン内の最良盤面と比べ、悪化していれば次パスの前に巻き戻す）。構造的 covU 床 > 0 の盤面では
    働かない。Android tools/loop 許容 ON 同士 230 ペアで勝108/負54・必須退行0・必須増0。許容 OFF（既定）ではチェーンが
    単調＝出力不変。同点受け入れ変種 `PostChainRunningKeepBestAcceptTies` も同名で移植していた（不合格、2026-09-25 撤去）。
    **C# だけの差**: Kotlin はパスが評価済みの報告書（`CyclicSwapResult.report`）を再利用するが、C# の結果型は報告書を
    持たないので畳み込みごとに `UnifiedViolationChecker.Check` で評価する。判定が同値である前提＝Kotlin でパスが渡す
    報告書と実盤面の報告書（hard/weightedScore/total）が一致すること。Kotlin の計装ビルド（LoopBench 1seed・46 ケース、
    実データ 4 件込み）で畳み込み 5,928 回を照合し不一致 0＝判定は同値。`PostChain` はテストから
    駆動するため `internal` に（Kotlin も `internal`）。テストは Kotlin `DeterministicPostChainTest` の 4 件を写した。
  - 以下は当時の記録（`PostChainRunningKeepBest` は上で移植済み）: `PostChainRunningKeepBest`（backlog#36、Kotlin 3.608.0で新規実装・既定OFF）／`ExtraRefineRequirePostHardDrop`
    （backlog#35、Kotlin 3.600.0で新規実装・既定OFF）は**C#へポートしない**。Android実データ/合成ベンチとも
    採用基準未達で既定OFF確定＝C#単独で先行実装する必要性が薄いとユーザー判断（2026-09-22）。将来Kotlin側で
    ON昇格の判断が動いた場合に合わせてポートする。
  - backlog#26「停滞判定の精緻化」はAndroid側が調査のみ実施（`improvedThisEpoch`は既に`Better()`の
    hard→weightedScore→total辞書式でHARD優先＝想定した欠陥は無いと確認、コード変更なし）。C#の
    `AdaptiveHypothesisEpochPolicy`も同型の`Better()`辞書式比較を使用済みのため対応不要。

- 2026-09-21（backlog#24: ShiftRole/restIdxの実データ破損バグ修正を同日移植）:
  Android側が確認・修正した実バグ「休みシフトの解決を記号"休"の字面一致に頼り、見つからなければ
  index0へ黙って倒す」（削除・改名でHARD違反が0→60/15→73へ急増、実データで確認済み）をC#へ同日移植。
  - `MagiState.cs`: `ShiftRole{None,Rest}`を新設、`Shift`に`Role`（既定`None`）を追加。
  - `StateJsonSerializer.cs`: `role`フィールドの読み書き（`"rest"`⇔`ShiftRole.Rest`）＋旧JSON
    （roleフィールド無し）の後方互換自動移行（付与が無ければ記号"休"の最初の1件へ付与）。
  - `ScheduleUtil.RestShiftIndex`: 記号一致を撤去し`ShiftRole.Rest`解決・戻り値`int?`（無ければ`null`、
    旧`return 0`フォールバック撤去）。`FillShiftIndex`/`Problem.RestIdx`も`int?`へ。
  - 呼出元は方針ごとに分岐: 入口（`GreedyMirrorScheduler`/`SmartInitialScheduler`/
    `V6NativeOptimizer.Hf66DataHardening`等のHARD修復2箇所）は`?? throw`でブロック、`V6SanityPort.Build`
    のwarns/検査2gの案内文を更新。destroy-repair系（`V6NativeOptimizer.DestroyRepairDayAt/StaffAt`・
    `V6HotfixPasses.RestZeroLns`）とcovO/high起点の`ViolationComponentRepair`はno-opへ。診断専用
    （`V6PortAnalyzer.Overview`）とinert sentinel（`FixSuggester`の`?? -1`）は自然劣化。
  - `Ws1Ops.EditShift`/`AddShift`に`isRest`引数を追加（単一選択トグル、`ApplyRestRole`ヘルパー新設）。
    `EditShift`の改名ロジックが裸の`new Shift(...)`で`Role`を落とす実バグも同時に修正（`with`式へ）。
  - ViewModel層（`MagiViewModel.Ws1EditShift/Ws1AddShift/SetShiftNeed`）に`isRest`を配線。
    `MagiApp.WinUI/Views/EditView.xaml`のシフト追加・改名ダイアログに`MasterShiftRestToggle`
    （ToggleSwitch「休みとして扱う」）を追加し、選択中シフトのRoleを反映・改名/追加時に送信
    （Android版`ShiftDialog`の単一選択トグルと同型）。WinUI自体はこのサンドボックスでビルド検証
    できないため、`android-sdk.yml`相当のCIワークフロー（このリポジトリの`windows-app-build.yml`）
    での実コンパイル確認は次回のWindows実機/CI検証待ち。
  - CSV取込（`RosterCsvImport.cs`/`FlatRosterCsvImport.cs`）が生成する「休」シフトにも`Role`を付与。
  - テスト: `MinimalState`（両テストプロジェクト）と個別テストの「休」シフト fixture 約70箇所に
    `ShiftRole.Rest`を追加（`Ws1OpsTest`の旧フォールバック挙動アサーションは新仕様へ更新）。
    `dotnet test MagiEngine.Tests` 878/878・`MagiApp.ViewModels.Tests` 440/440 緑。
  - スコープ外: `HardRepairCore.kt`相当の独立ファイルはこの移植に存在せず該当箇所なし（`NativeEval.kt`の
    JNI meta配列も本移植にはネイティブブリッジが無いため対象外）。

- 2026-09-20（3.535.0: `aptFairSoftTolerance`をC#へ新規移植。grillingで設計を確定）:
  Android側は実装済み（`AptFairPolish.toleratedBetter`/`nonFamilySoftTolerance`）だが、C#側は
  `ApplyAptPolish`/`ApplyFairPolish`の全採否箇所が生の`IsBetter`のままで一度も移植されていなかった。
  - `V6HotfixPasses.Shared.cs`へ`SoftToleranceFraction`(0.06)・`NonFamilySoftTotal`・`ToleratedBetter`
    をKotlinと同じ算術で追加（研磨開始時点比+6%の累積予算、`count`引数でpinBad診断分岐からの
    二重計上を防ぐガードも含め忠実に移植）。
  - `ApplyAptPolish`/`ApplyFairPolish`の全採否判定（自己振替・相互交換・玉突きチェーン・
    `CombinatorialRepair.CombineAndApply`の比較デリゲート含む）を`IsBetter`から`ToleratedBetter`へ置換。
  - `TuningTelemetry`に`AptFairToleranceUsed`カウンタを追加し、`Summary`をKotlinと同じ7引数
    （combineExhaustPairs/lnsAdaptive/aptFairSoftTolerance/countChainPolishの4つを追加）へ拡張。
    grillingで「4つ全て今回含める」と決定（C#はこれまで3引数のままでこの4トグルが「設定の効き」
    ログに一切出ていなかった）。
  - `PolishGate.AptFairSoftTolerance`を新設（`CombineExhaustPairs`/`CountChainPolish`と同型の
    既定OFF static トグル）。grillingで「C#はRunPostOptimizationを常にparameters:nullで呼ぶため
    PostOptimizationParamsのフィールドだけでは実際に効かない」既存の設計（CountChainEnabledの
    迂回配線と同型）を踏襲する方針に決定、`RunPostOptimization`のApt/Fair呼出しと
    `V6FinalPort.HandleOptimize`のログ行の両方から参照する。`LnsAdaptive`はUIトグルが無いため
    `PostOptimizationParams`の既定値(true)を文字どおりログへ反映。
  - Kotlin原本`AptFairPolishToleranceTest`（5件）を1対1移植。`dotnet test MagiEngine.Tests` 878/878緑
    （既存873+新規5）。

- 2026-09-20（backlog#26/#27相当: 3.580.0/3.590.0の既定OFF専用修復腕4クラス＋再活性化フラグをC#へ新規移植）:
  前エントリで「ベース機能未移植のため見送り」としていた3.580.0（既定OFF専用修復腕5種の再活性化）と
  3.590.0（fair候補分類の黒箱観測統一）を、ベース機能ごとフル移植する方針に転換して実施。
  - **新規クラス3つ**（Kotlinと同名の独立クラス、既存の`PinBlockAttribution`/`RejectCulpritStats`/
    `V6SearchOperators.FindCovUChain`/`AdoptionGate`等の共有ヘルパをそのまま再利用）: `C2Polish.cs`
    （個人合計c2専用研磨、不足分を一括適用してから1回だけ判定）、`C42FlowPolish.cs`（群ペア禁止c42/c42s
    専用のmin-cost-flow研磨、`FlexibleDayFlow`を流用）、`C3nMarginLnsPolish.cs`（c3n禁止連続の前後余白込み
    destroy-rebuild LNS）。
  - **`AptFairPolish`は既に`V6HotfixPasses.Fair.cs`として移植済み**と判明（`FairTarget`/`WorsensOwnFair`が
    同構造で存在）だったため、新規移植は不要。`ApplyFairPolish`に`fairAchievementDirection`フラグと
    `FairAchievementDir`（`Problem.FairDevOfBucket`の仮想入力±1による黒箱分類）を追加する小規模拡張のみ。
  - **c1ComponentRepair（連結成分化）は既存の稼働中パスの改造を要した**: `C1RepairAnalysis.cs`へ
    `WindowComponent`record・`Components()`（同一職員内の重複窓を連結成分へグラフ分割）・`SolveComponent`
    （既存`SolveWindow`の一般化＝単一違反でなく複数窓の成分を起点に厳密探索）を追加し、`SolveWindow`自体は
    `SolveComponent`への委譲へ書き換え（既存11件のC1RepairAnalysis/C1ExactWindow系テストで無退行を確認）。
    `V6HotfixPasses.ApplyC1ExactWindowRepair`/`C1RepairOperators.ExactWindow`に`useComponents`引数を追加し、
    Analyze/SolveWindow経路とComponents/SolveComponent経路を分岐（採否ロジックは`ApplyResult`へ共通化）。
  - **`V6HotfixPasses.TargetFamiliesRemain`**（Kotlin `targetFamiliesRemain`の移植）を新設し、5つの
    `xxxReactivate`フラグ（`C2PolishReactivate`/`C42FlowPolishReactivate`/`C1ComponentRepairReactivate`/
    `C3nMarginLnsReactivate`/`CountChainReactivate`）を`PostOptimizationParams`へ追加、対象違反が
    breakdownに残っている局面でだけ既定OFFの腕を条件付きで呼ぶよう`RunPostOptimization`へ配線した。
    全フラグ既定OFF＝挙動不変（Android実測: c2/c42Flow/countChainの3腕はtools/loopベンチでゲート不合格・
    既定OFF確定、c1成分修復/c3nMarginLnsは専用合成ケースが作れず未計測のまま）。
  - `ArmReactivationTest.cs`（4件、`TargetFamiliesRemain`の判定を固定）と、Kotlin原本の
    `C2PolishTest`/`C42FlowPolishTest`/`C3nMarginLnsPolishTest`/`FairAchievementDirectionTest`を1対1で
    移植（計17件の新規テスト）。`AdoptionKeys`に新規パス名（`c2玉突き`/`c42フロー`、ついでに既存の
    `回数連鎖`の抜け）を追加しないと`RunPostOptimization`がKeyNotFoundExceptionで落ちることをテストで発見・修正。
    `dotnet test MagiEngine.Tests` 873/873緑（既存856+新規17）。

- 2026-09-20（C#同期ギャップ解消: Android 3.573.0〜3.600.0のうちエンジン層に触れる6版を移植）:
  `docs/backlog.md`の3.572.0〜3.601.0（30版）を精査し、UI/WorkManager/CSV/docs/CI専用の24版を除いた
  6版をKotlinから1対1で移植した（`dotnet test` 856/856緑で各版ごとに確認）。
  - **3.592.0**（HF63 self-correction）: `Hf63Infeasibility.Update()`/`UpdateFromBreakdownFocused()`の
    `curV==0`到達分岐に`_gInfeasibleLikely`解除を追加（0到達もself-correction対象）。
    `V6FinalPort.HandleOptimize`の`c3nWallCheckedVersion`/`c3nWallResult`をKotlin原本と同じ単一
    `Tuple<int,bool>`キャッシュへ統合（TOCTOU的な競合の芽を除去）。
  - **3.575.0**（多重防御の全段比較化）: `StageCandidate`/`PickBestStage`を新設し、`V6FinalPort.HandleOptimize`の
    「入力 vs 最終結果」2点比較を「入力/探索/統合/後処理」4段の`BetterReport`辞書式比較へ拡張
    （途中段の改善が後段の退化で丸ごと戻される機会損失バグの修正）。
  - **3.573.0**（HARD族オフセット防止）: `ViolationChecker.NewHardFamilyViolation`を新設し、
    `FixApplyGate`/`FixSuggester`の採用判定に「別のHARD族が新たに崩れていないか」ガードを追加
    （weighted単層比較だとHARD族間のオフセットで悪化を採用しうるバグの修正）。
  - **3.596.0/3.573.0系**（`SmartInitialScheduler`）: `MinDaysForFullCompliance`を指数DPから
    O(T×rules)貪欲（右から詰める）へ置換（Kotlin原本のbrute-forceオラクル照合済み構成と同値）、
    `SolveConstructionDp`に`MaxDpStates=200_000`の決定的カットオフを追加。
  - **3.597.0**（最小費用割当の契約修正）: `MinCostAssignment.Solve`にINF辺を含む解を返さない
    ガード（`j1==-1`だけでは全INF行しか捕まえず、全INF列や2行1列競合の禁止辺混入解を見逃していた）。
    `V6HotfixPasses.DayAssign`の日ごと厳密割当に`identityFallback`（対角線=自分の元slotを常に有限化）を
    配線、`PostOptimizationParams.DayAssignIdentityFallback`（既定OFF）で切替。
  - **3.600.0**（締切・ロール予算の正しさ）: `V6NativeOptimizer.Portfolio`の各ロール呼出し前に
    「既に締切／停止済みならロールを始めない」ガードを追加（始めれば位相下限ぶん必ず超過するため）。
    `V6OptimizerOptions.RoleBudgetFit`（既定OFF、時間配分を変える実験フラグ）と
    `RsiPlusPhaseBudgets`（RSI+の4位相秒数を予算ちょうどに収める配分式）も移植していた（Android 3.601.0 で有意差なし、
    2026-09-25 撤去）。`RunRsiPlus`は入口で停止済みなら
    入力をそのまま返す（位相下限ぶんの無駄走りをしない）。
  - **保留（backlog#26/#27①相当、3.580.0/3.590.0）**: 両版とも「既定OFFの専用修復腕を条件付きに
    再活性化する」実験で、依存する腕本体（`C2Polish`/`C42FlowPolish`/`C3nMarginLnsPolish`/
    `AptFairPolish`）がいずれもC#に一度も移植されていない（Kotlin側でも3.511.x〜3.540.0の
    「測定中」既定OFF実験がベース）。Android側のtools/loopベンチ（3.582.0〜3.584.0/3.591.0）でも
    5腕中3腕（c2/c42Flow/countChain）はゲート不合格で既定OFF確定、残り2腕（c1成分修復/
    c3nMarginLns）は専用合成ケースが作れず未計測のまま。**測定で無効と確定した/未計測の既定OFF
    実験を、対応するベース機能ごと新規にC#へ持ち込むのは費用対効果が低い**と判断し見送る。
    Android側の判定が既定ONへ覆った場合はbacklog化して再検討する。
- 2026-09-20（`MagiApp.ViewModels.Tests`の既知欠落2件を修正・検証、`git status`で誤commitされていた
  未サンドボックス実行のフォークworkflowを整理）: 前エントリで「未着手（別対応）」としていた`c3w`の
  UI分類漏れを解消。Kotlin原本`ui/VioBuckets.kt`は`seq`（連勤）バケットに`c3w`を含むが、C#の
  `VioBuckets.cs`は`c3, c3n, c3m, c3mn`のみで`c3w`が抜けていた（1対1移植の単純な追随漏れ）。
  `AnalysisTriageTest.ZeroCountFamiliesGoToTheCollapsedSummary`も期待値を`19`のハードコードで持っていたが、
  Kotlin原本のテストは`MirrorKeys.all.size`を動的参照している＝C#側の乖離を`MirrorKeys.All.Count`へ
  修正しKotlinと1対1に揃えた。`MagiApp.ViewModels.Tests` 440/440緑（`dotnet test`を初めてこのサンドボックス
  へ`dotnet-install.sh`でセットアップして直接検証、既知のflaky`Cancelled_ReportsStoppedAndReleasesRunningFlag`
  は単体実行では常に緑）。あわせて`android-sdk.yml`・`v6-engine-check.yml`を削除
  （リポジトリ直下の`app/`はフォーク時の1コミット2026-09-06から一度も更新されず実質未使用＝
  このコピーをビルドする2ワークフローは常時無関係な赤としてCIダッシュボードを汚すだけだった。
  `native-parity.yml`・`release-build.yml`も同じ`app/`向けだが今回は対象外＝ユーザー未承認。〔2026-12-26 追記: `release-build.yml` は消した〕）。
- 2026-09-20（前コミットのCS0246修正が別の赤=CS0103を露呈、Windows CIログで確認して即修正）:
  `ScheduleGridModels.cs`の`FontWeight`修正でビルドが1歩進んだ結果、同ファイルの`Colors.Black`等
  （4箇所）が`using Windows.UI;`では解決できず`CS0103`（名前が存在しない）で落ちることが判明。
  このコードベースの`Colors.Xxx`はどこも`using Microsoft.UI;`経由（`AnalysisView.xaml.cs`等5ファイルで
  確認、`Microsoft.UI.Colors`がWinAppSDK提供の実体）＝`Windows.UI`ではなかった。`using Windows.UI;`を
  `using Microsoft.UI;`へ置換（`Windows.UI.Color`型自体はこのファイルで未使用のため道連れの喪失なし）。
  **依然サンドボックスでは`MagiApp.WinUI`をビルドできず未検証**——3回連続で別々のビルドエラーを後追いで
  踏んだことは、この種の修正を「1回のpushで確定」と扱うべきでない実例として記録する。

- 2026-09-20（1b33b5b の回帰修正、CI待たずに自己発見）: 直前コミットで `V6FinalPort.HandleOptimize` に
  追加した `extraRefineRequirePostHardDrop` を `onProgress`/`cancellationToken` より前に挿入したため、
  `EngineOptimizationService.OptimizeAsync`（位置引数で9個渡す）の実引数がずれ `CS1503` でビルド不能に
  （`windows-app-build.yml` が赤化・Windows CI のログで確認）。**新規オプション引数は必ず末尾に足す**
  （このコードベースの既存規約、他の`bool`フラグは全て末尾追加）という原則を1回破った例。引数順を
  修正して解消。`MagiEngine.Tests` 856/856・`MagiApp.ViewModels.Tests` 438/440 緑（残り2件は本修正と
  無関係の既存赤、後述）。**この2テストは新規に判明した既知の欠落**: `VioBucketsTest`/
  `AnalysisTriageTest` が `c3w`（3.542.0で追加したHARD制約）をUI側のバケット分類・族数(19→20)に
  未反映のまま検出——エンジン層は`ParityTest`で20族に更新済みだが`MagiApp.ViewModels`側の
  `VioBuckets`が追随していなかった。**`MagiApp.ViewModels.Tests`はどのCIワークフローからも実行されて
  おらず**（`windows-engine-check.yml`は`MagiEngine.Tests`のみ対象）、この乖離が何ヶ月も検出されずに
  残っていた。Kotlin側のc3w相当のUI分類を確認してから直す必要があり本コミットでは未着手（別対応）。
- 2026-09-20（3.602.0, backlog#28/#35。既定OFFの測定用フラグ2件を同期。#24はAndroid側も保留継続の
  ためスコープ外）:
  **`V6OptimizerOptions.RsiFocusRotationPersist`（backlog#28）**: `V6NativeOptimizer.MaxViolatedFamily`
  （Kotlin `RsiFocusSelection.maxViolatedFamily` 相当、C#では独立ファイルへ切り出さず本体に残置）の
  apt/covO 周期枠（`round%3`）が `RunRsi` 呼出し単位でリセットされる問題。ワーカー専属で共有される
  `Hf63Infeasibility` へ持続カウンタ `NextFocusRotationRound()` を追加（本来の不能性追跡とは無関係だが
  既存の寿命を流用、Kotlinと同じ設計）。`MaxViolatedFamily` に `rotationRound`（`int?`、既定 `null`＝
  `round` を使う。Kotlinの`rotationRound: Int = round`は他パラメータ参照の既定値でC#のレコード/メソッド
  既定値制約に反するため nullable+フォールバックへ置換）を追加し、`RunRsi` の2箇所（focus選択・
  停滞2ラウンド目の早期終了pivot判定）に配線。既定OFF時は`round`のみを使う旧来の計算式と完全に同じ。
  **`V6FinalPort.HandleOptimize` の `extraRefineRequirePostHardDrop`（backlog#35）**: ExtraRefine
  （後処理後の追加精製ALNS）を「残りHARDが構造的に解けないと証明済み」（非covU HARD=0でcovUが
  `hardFloor`以下、または非covU HARDがc3nのみで`V6PortAnalyzer.DiagnoseForbiddenRuns`の
  `HasRuns && AllBlocked`＝c3n壁確定）のときだけ省略するオプションを追加（既定OFF）。C#には元々
  `hardFloor`（構造的covU床）と`DiagnoseForbiddenRuns`が移植済みだったため機械的に配線できた。
  両フラグとも既定OFF＝出力不変。`MagiEngine.Tests` 856/856 緑（回帰なし）。新規テストは追加せず
  （Kotlin側もこの2件には専用テストを追加していない＝1対1）。
- 2026-09-20（C# 単独修正・Kotlin/C++は無変更、windows-app-build.yml のビルド赤を修正）:
  **`ScheduleGridModels.cs`（`ScheduleCellVm.FontWeight`）が `CS0246` でビルド不能だった**。
  `using Microsoft.UI.Text;` ＋裸の `FontWeight` を書いていたが、`TextBlock.FontWeight` の実体型
  `Windows.UI.Text.FontWeight` はその名前空間に再定義されておらず（値のコンビニエンス定数
  `Microsoft.UI.Text.FontWeights` のほうは `EditView.xaml.cs` 等で使用実績あり＝存在する）、型名だけ
  解決できずビルドが落ちていた（2026-09-02 の `using Windows.UI;` 抜け＝`CS0246`と同型）。少なくとも
  直近2コミット（17ea8fa・b1f4b64）連続で `windows-app-build.yml` が赤だったが、いずれもエンジン層
  のみの変更で気づかれていなかった。型・既定値の両方を完全修飾（`Windows.UI.Text.FontWeight`／
  `Microsoft.UI.Text.FontWeights.Normal`）して解消。**サンドボックスでは`MagiApp.WinUI`をビルドできず
  未検証**（既出の制約）＝Windows CI での緑化確認が必要。
- 2026-09-16（3.570.0、C# 単独修正・Kotlin/C++は無変更＝既にKotlin側で正しかった）
  **`PinInvariantTest.PostOptimizationHoldsPinsAcrossRandomStates` random#1/#4 の赤を根本修正**。
  Android 側で同じ乱数列（`JavaRandom(0x91A7L)`）を再現し、Kotlinの同名テストは全12状態で緑＝
  RNGのパリティは正しく、C#側の後処理チェーン実装にのみ2種類の欠落があると特定（`docs/history/3.4xx.md`
  3.570.0節に再現手順と切り分け過程を記録）。
  ① `V6HotfixPasses.ApplyC1IndexChainRepair` の候補日フィルタに **`WishLocked` チェックが無く**
  （Kotlin `applyC1IndexChainRepair` は 3.522.0 でこの一行を追加済みだったが C# 未移植）、希望固定日が
  動きうる状態だった。random#1（職員0 日5）で実際に発生を確認。
  ② `ApplyHF66IntraStaffRedistribution`/`ApplyHF67InterStaffSwap` の **4 箇所すべて**（メイン探索2＋
  フォールバック2）に `ExactPinRegression` ガードが無かった（Kotlin `HfSwapPolish.kt` は4箇所とも
  `!exactPinRegression(...)` 付き）。
  ③ `ApplyHF80StrategicOscillation` の受理条件にも `ExactPinRegression` ガードが無く、かつ比較基準を
  `original`（全サイクル共通の入口盤面）でなく可変の `best` から取る変数が存在しなかった（Kotlin は
  3.522.0 で `original` を導入済み）。random#4（職員2 シフト0=4回固定）はこの③が原因と特定・修正。
  いずれも `V6SearchOperators.ExactPinRegression(p, 基準盤面, 候補盤面)` を追加するだけの移植漏れ修正。
  検証: MagiEngine.Tests **856/856 緑**（修正前は2件赤）。再現・切り分けは一時的なデバッグ計装
  （`PostChain` に env var 監視フックを追加→原因特定→リバート）で行い、コミットには含めない。

- 2026-09-16 Android 3.569.0 を同期（末尾の待ち時間。結果を変えない改修のみ）: ① `BoardKey.cs` 新設＝盤面の distinct を
  文字列連結でなく `ScheduleHash`＋全セル比較で（`V6NativeOptimizer.{Alns,MultiWorker,Portfolio}.cs` の 4 箇所）。
  ② `PolishResult` に `Report` を持たせ `Hf80PostPolish(initialReport:)` で入口の Check を省く＝Dispatcher の
  ChainFill→研磨→finalReport で同じ盤面を 3 回 Check しない（RsiPlus も `polish.Report`）。③ `ParallelEval.MapParallel`
  新設＝共同 LNS 2 本（`C1JointLnsPolish` / `PersonalBalanceJointLnsPolish`）の候補評価だけを `Parallel.For` で
  入力順に評価し、生成（rng 順）と採否（seen・best）は逐次のまま＝決定論モード（MaxEvaluations）の評価集合は旧実装と同一
  （Kotlin 側は実データ 4 件で旧新の盤面ハッシュ一致を確認、時間 −17〜−40%）。MagiEngine.Tests 856 中 855 緑。
  **残る 1 件 `PinInvariantTest.PostOptimizationHoldsPinsAcrossRandomStates`（random#1: 実現可能な希望（職員0 日5）が
  後処理で動いた）は同期前の 6276edf でも同じ文言で赤＝今回の変更と無関係の既存不一致**（Kotlin 側の同名テストは緑）。
  C# 単独では直さない（パリティの原則）＝Android 側で原因を特定してから同期する。
- 2026-09-15 Android 3.556.0 を同期（重み変更、HF77 明示指示）: c41/c42 1→9、c41s/c42s 6→10、c3m 10→6。
  `MirrorKeys.WeightsOrdered`・`Evaluator.cs`（c41/c42 に ×9 新設、c41s/c42s ×10、c3m ×6）・`DeltaEvaluator.cs` 集約式・
  `Fixtures/*_eval_expected.txt` 3 件の soft を再計算（golden 8990・sample_v6 2530・blocked_covu 4725）。
- 2026-09-15 Android 3.555.0 を同期（休0日の窓LNS `V6HotfixPasses.RestZeroLns.cs`＝Kotlin `RestZeroWindowLns`、既定 OFF）:
  休の必要人数を明示した日に休が余るとき、前後の窓を職員ごとの窓内並べ替えで組み直す。夜勤型シフトの担当列を列挙し、窓の外の
  同日交換で夜勤を人から人へ移す候補も試し、残りをビーム、完成盤面を `BetterReport` で keep-best。`RunPostOptimization` の
  最終段（成分修復の後・退避の前）、`PostOptimizationParams.RestZeroWindowLnsEnabled`（既定 OFF）。推定は Evaluator に族別内訳が
  無いのでチェッカーの Breakdown を使う（結果同一・速度は劣る）。乱択順は Kotlin と乱数列が異なりビット同一ではない。
  テスト `V6HotfixPassesRestZeroLnsTest.cs`（Kotlin 3 件の移植）。`dotnet test`（RestZeroLns＋CovORelief＋LoopFeatureRegression）20 件緑。
- 2026-09-15 Android 3.554.0 を同期（人員過剰(covO)の退避研磨 `V6HotfixPasses.CovORelief.cs`＝Kotlin `CovOReliefPolish`）:
  過剰セルの在勤者を受け皿のある担当可シフト（需要 0 のシフト＝B4 等を含む）へ 1 セルずつ動かし `BetterReport` で採る。
  `RunPostOptimization` の最終段（成分修復の後・HF70 の前）に挿入、`PostOptimizationParams.CovOReliefEnabled`（既定 ON）。
  `CovOReliefEarly`（HF66 直後にも退避、既定 OFF＝Android tools/loop で早期配置は後続パスの経路を変え 8 勝 9 敗の揺れ）。
  テスト `V6HotfixPassesCovOReliefTest.cs`（Kotlin 3 件の移植）。`dotnet test`（CovORelief＋LoopFeatureRegression）17 件緑。
- 2026-09-14 Android 3.522.0〜3.542.0 を同期（ユーザー指示「3.542.0まで全て（c3w新制約・CountChainPolish含む）」）:
  - **重み表全面見直し（3.522.0）**: `MirrorKeys.WeightsOrdered`をAndroidのtools/loop 34ケース×10seedベンチマーク
    結果へ合わせて全面改定（HARD含む: groupViol 11000>covU 10000>c3n 9000>pref 8000、SOFT: low 120>c3mn 90>
    c1 50>high 25>c3 15>c3m 10=covO 10>c41s 6=c42s 6>c2 4=apt 4>fair 2=weekly 2>c41 1=c42 1）。
    `Evaluator`/`DeltaEvaluator`/`V6NativeOptimizer.Repair.cs`/`V6HotfixPasses.{Range,DayAssign}.cs`/
    `C1TemporalFlowPolish.cs`の重み付き集約式、`ParityTest.cs`の期待値、`MagiEngine.Tests/Fixtures/*_eval_expected.txt`
    （Androidの`app/src/test/resources/`と同一の複製、Kotlin側で既に3.542.0まで更新済みの版をそのまま複製）を同期。
    `DeltaEvaluator.PreviewMove`のdSoftにcovO×10の重み乗算が抜けていた既存バグ（戻り値は現状無使用のため実害なし）も
    ついでに修正。
  - **公平化(fair)達成率モードv2（3.538.0→3.541.0）**: `ScheduleUtil.FairDevOfBucket`を新設し、Evaluator/
    DeltaEvaluator/ViolationChecker/`V6NativeOptimizer.Repair.cs`の`FairMarginalAt`（旧`grpTotal`引数を撤去）を
    共通ソースへ統一。範囲staffRange.lo/hi優先・無ければ実効apt目標、母集団はmayPlaceまたは回数>0、基準は幅を
    重みにした中央値、偏差はround(|達成率-基準|×幅)。基準が1人でも無ければ従来の生回数round(平均)へフォールバック。
  - **回数連鎖研磨 CountChainPolish（3.540.0/3.541.1、既定OFF）**: `CountChainPolish.cs`を新規移植（デバウンス
    付き反復深化DFS、low/high/apt/covO救済）。`PolishGate.CountChainPolish`（既定false）でトグル、
    `V6HotfixPasses.RunPostOptimization.cs`は呼出元(`V6FinalPort.HandleOptimize.cs`)を変えずに済むよう
    `PolishGate`を直接読む方式（Android は`PostOptimizationParams`へ配線、C#は`CombineExhaustPairs`と同じ軽量経路）。
    `UiState.CountChainPolish`/`MagiViewModel.SetCountChainPolish`まで配線。WinUIのトグルUI(`SettingsView.xaml`)は
    このサンドボックスでビルド確認不可のため未着手（次回Windows環境での確認が必要）。
  - **新制約 c3w／`cons3w`「希望の前日に禁止」（3.542.0、HARD 9000＝c3n同格）**: `MagiState.Cons3w`
    （末尾・既定null）、JSON `cons3w`キー、CSV種別「希望前日禁止」、`Problem.C3wBan[i][j][k]`（希望は探索中不変の
    静的表）と`Problem.C3wBanned`/`MakesForbiddenRun`枝刈り、Checker/Evaluator/DeltaEvaluator/`C1DeltaPrefilter`
    の5面、`Ws1Ops`の記号改名伝播とシフト参照カウント、`StateFingerprint`、`V6SanityPort.Guidance`の設定ミス診断1b
    （希望どうしの衝突）を移植。**移植中に発見しAndroid側と同型に追加した既存の見落とし**（c3w新設ではなく
    3.522.0/3.538.0時点で既に必要だった箇所）: `V6NativeOptimizer.Rsi.cs`のRSI focus優先順位表・
    `ShiftAppearance.SeverityFromVioKey`のCRITICAL分類・`V6PortAnalyzer.Overview.cs`のhardCore集計（2箇所）・
    `V6FinalPort.HandleOptimize.cs`のbestNonCovUHard/bestNonCovUAllC3n判定にc3wが漏れていた（いずれもAndroidの
    対応箇所は既にc3wを含んでいたが、この移植ではまだ入っていなかった）。新規テスト`C3wConstraintTest.cs`
    （`C3wConstraintTest.kt`の1対1移植、6件）を追加。`ParityTest.cs`の`familyRaw.Count`を17→18、
    「19族」表記を「20族」へ、synthetic fixtureに`Cons3w`を追加。
  - **`ScheduleUtil.WeeklyDevOfBucket`の計算式バグを発見・修正**: 旧実装`Σ|w-round(sum/7)|`（単一の丸めた目標値
    への距離）はKotlinの`Σ|7w-sum|/7`（実数平均sum/7への距離を丸めずに7倍整数のまま計算し最後に1回だけ割る、
    代数的に厳密に等価）と**一致しない**。sumが7で割り切れない実データで±数件ずれ、`CrossLanguageFixtureTest`
    （golden/sample_state_v6 fixture）で発見。この式差はAndroid側でも3.526.0（HF77明示指示）で全く同じ理由
    （旧式は合計が3回以下だと目標が0に丸まり同一曜日集中を検出できない死角があった）で既に修正済みだったが、
    C#側は今回まで未同期だった。`dotnet test`: 850件中849緑（1件は下記の既知の未解決）。
  - **⚠️ 発見した未解決の懸念（Android側の判断が必要、今回のC#移植では手を付けていない）**:
    `PinInvariantTest.PostOptimizationHoldsPinsAcrossRandomStates`のrandom#1（seed 0x91A7L由来の12反復目の1つ）
    が3.522.0の重み表適用後に**再現性のある失敗**として残った（`git worktree`でAndroid同期前のHEADへ戻すと緑、
    `MirrorKeys.cs`だけを新表に差し替えると単独で再現＝重み表そのものが引き金）。原因の当たり：keep-bestの比較
    （`ReportComparer`＝hard→weightedScore→totalの辞書式）はHARD件数が同点のときweightedScoreで決着するが、
    3.522.0はHARD族どうしの相対順位も変えた（旧: groupViol>pref>covU>c3n、新: groupViol>covU>c3n(=c3w)>pref）。
    「実現可能な希望を1件壊す(pref+1)代わりにc3n(禁止連続)またはcovU(人員不足)を1件解消する」というHARD件数
    据え置きの取引が、新表では旧表と逆にweightedScore上「改善」に見えてしまう組合せが存在しうる（`movable`ガード
    が本来一次防御・スコアは二次防御という設計で、この逆転はその二次防御を無効化しうる）。34ケース×10seed
    ベンチマーク（3.522.0の採否根拠）は集計上の違反件数を見るため、この種の低頻度な希望破棄までは検出しない
    可能性がある。**C#単独で探索動学・採用基準を変えない**というこのrepoの方針（Kotlinが正）に従い、C#側での
    ガード追加は見送った。Android側で同じ設計（同じ重み表・同じhard→weightedScore→total比較）を使っている以上
    理論上同じ懸念が当てはまるため、Android側で同種の敵対的fuzzテスト（ランダムseedを多数振っての
    `PostOptimizationHoldsPinsAcrossRandomStates`相当）を通すか、対象パスに`movable`相当のガードを追加するかの
    判断を業務担当者/Android側の検討に委ねる。C#側は現状1件のknown failureとして残置（`MagiEngine.Tests`は
    849/850）。
  - `docs/business-logic.md`・`docs/data-models.md`をAndroidの現行版（3.542.0時点）で丸ごと再同期（このrepoの
    契約どおり同一の複製）。`CLAUDE.md`の重み表記載行も更新。

- 2026-09-11 UX改善: UI用語統一・ゲーム要素廃止（ユーザー指示、Android 3.520.0と同時）:
  フェーズ名バッジ「狩猟」→「未完成」、感嘆符/進捗を煽る前置き（「できました！」「もう少しです。」）を
  平易な文へ、旧語「できあがり度」を正式語「でき具合」へ統一、「最適化」vs「計算」の混在を「最適化を実行
  したか」という同一概念に絞って統一（`違反数の再計算`等の別概念は残置）。
  `HomeView.xaml(.cs)`/`EditView.xaml.cs`/`SettingsView.xaml(.cs)`/`AnalysisView.xaml(.cs)`/
  `MagiViewModel.Background.cs`/`MagiViewModel.SmartInitial.cs`/`MagiViewModel.cs`/`AnalysisTriage.cs`を
  同時に更新。既存テスト5件がハードコードされた旧文言を検証しており修正（`AnalysisTriageTest.cs`・
  `MagiViewModelBackgroundTest.cs`・`MagiViewModelCsvTest.cs`・`MagiViewModelSmartInitialTest.cs`・
  `MagiViewModelTest.cs`）。`MagiApp.ViewModels.Tests` 440件green。`MagiApp.WinUI`側の`.xaml`/`.xaml.cs`
  編集は既出の理由（このサンドボックスでビルド不可）によりコンパイル未確認。

- 2026-09-11 勤務表マトリックスをItemsView化・色選択UIをWindows11「設定＞個人設定＞色」風へ
  （ユーザー指示）: **(1)** `ScheduleView`のマトリックス本体を、コードビハインドで毎回`Grid`を
  組み立てる方式から`Microsoft.UI.Xaml.Controls.ItemsView`＋`ScheduleRowVm`/`ScheduleCellVm`
  （新規`ScheduleGridModels.cs`、`CommunityToolkit.Mvvm`の`ObservableObject`）へ刷新。行(職員)を
  `ItemsView`（`StackLayout`縦方向）、行内の日セルを`ItemsRepeater`（`StackLayout`横方向、列数が
  小さいため仮想化不要）で並べる。`RenderSchedule`は行・セルのコレクション自体を使い回し値だけ
  書き換える（`ItemsSource`を毎回差し替えるとスクロール位置を失うため）。実体化済みセルの参照は
  `Loaded`/`Unloaded`の自己登録で追う（旧`_dayHeaders`/`_nameHeader`固定リストを統合）。
  `FocusCell`のスクロール処理は実体化が非同期になった分、既存の`RenderNavBar`と同じ
  「レイアウト後にもう一度」パターンへ委ねた。外側の`GridScroll`（2軸スクロール）・シフト集計
  （`StaffTallyGridHost`/`DayTallyGridHost`、`Grid`直組みのまま）はこの変更の対象外。
  **(2)** `SettingsView`の色選択フライアウト（`BuildColorPickerFlyout`）を刷新——プリセットは
  丸いタイルの横一列（旧: 角丸正方形の6×6グリッド）、末尾の「その他の色」円をタップすると
  Windows標準の`ColorPicker`（色域＋色相スライダー＋16進入力）がその場に展開する構成へ
  （旧: 独自の16進テキスト欄。`ColorPicker.IsHexInputVisible`に一本化し重複実装を撤去）。
  **検証の限界（重要）**: `MagiApp.WinUI`はこのLinuxサンドボックスでビルド・実行・視覚確認が
  一切できない（XAMLコンパイラがWindows専用ネイティブバイナリのため、既出の制約）。この2件は
  他のC#変更と異なり**コンパイル確認すら出来ていない**（`MagiEngine`/`MagiApp.ViewModels`等の
  プレーンなnet8.0ライブラリと違い、`net8.0-windows10.0.19041.0`のXAMLコンパイルはこの環境で
  動かない）。XAML/C#とも目視レビューのみで作成し、`ItemsView`/`ItemsRepeater`/`StackLayout`/
  `ColorPicker`はこのコードベースで初めて使うAPIのため前例による裏取りも無い。実機での
  ビルド・動作確認を強く推奨し、ビルドエラーや見た目の不具合があれば知らせてほしい。

- 2026-09-11 共同LNSの「短時間試行→採用時だけ本予算」lnsAdaptive を移植（ユーザー指示「同期する」、
  Android 3.510.2/3.518.0）: `PostOptimizationParams.LnsAdaptive`（既定true）・
  `C1LnsFirstEvaluations`/`PersonalLnsFirstEvaluations`/`C1LnsFirstMs`/`PersonalLnsFirstMs` を追加し、
  `RunPostOptimization`のC1共同LNS・個人共同LNS呼出を「先に短い試行→不採用ならそこで終了・採用があれば
  本予算で続行」の2段構成へ変更。Android原本が参照する`stallEscalation`（停滞時の幅拡大）・
  `lnsWeightDebt`（負債係数）はいずれもAndroid側で既に測定・不合格・未昇格のトグルのため、C#側でも
  意図的に移植せず（両方とも既定OFFのまま＝この2段ロジックは常に「本予算で1回」相当に単純化される）。
  本番呼出（`V6FinalPort.HandleOptimize.cs`）は`PostOptimizationParams`を明示構築せず既定値を使うため、
  レコードの既定値変更がそのまま実機挙動に反映される。`MagiEngine.Tests` 844件green（既存挙動を検査する
  テストの回帰なし）。

- 2026-09-11 PORTFOLIO の新役割 PersonSwapIls を移植（ユーザー指示「同期する」、Android 3.517.0/3.519.0）:
  `HypothesisEpochRole.PersonSwapIls`（`AdaptiveHypothesisEpochPolicy.cs`）・`PolishGate.PersonSwapKick`
  （既定true）・`V6NativeOptimizer.PersonSwapKick`/`WeightedBurdenPick`（`V6NativeOptimizer.Portfolio.cs`、
  `internal`昇格＝Kotlin原本の`ForceDiverseKick`等と同じ前例）を追加。同群2名の1ヶ月分割当を丸ごと交換して
  からRSI+でフル再最適化するILS摂動。既存テスト`AssignmentFor_EscapeSlotsCycleThroughSixRoles`が
  ゲート既定値へ暗黙依存していたのをAndroid側と同じ理由で発見・修正、新規`PersonSwapKickTest.cs`
  （Kotlin側と同型のfair不変性・決定的ペア選定の固定）を追加。`MagiEngine.Tests` 844件(838+6)green。

- 2026-09-11 既定OFFトグルのAB結果確定（Android 3.519.0と同時）:
  `CombineExhaustPairs`はAndroid側の正式A/B（170ペア）でlarge/infeasibleの1ペアに必須件数増を確認、
  既定OFFで確定（再提案しない）。コード内コメント「isBetterゲート不変＝退化しない」は個々の手の話で
  あって全体の話ではなかった（探索経路が変わることで最終盤面が別の局所解に着地し得る）ため訂正
  （`SettingsView.xaml`・`MagiViewModel.cs`・`UiState.cs`）。`LnsAdaptive`はC#未移植のため対象外
  （既知のギャップ、前回の記録どおり）。`MagiApp.ViewModels.Tests` 440件green。

- 2026-09-11 勤務表マトリックスのカクつき・張りぼて感・バラツキ（ユーザー報告「カクつき無くす。
  張りぼて感、バラツキある。スムーズおよびスマートなデザインにする」）:
  - **張りぼて感・バラツキの原因**: `RenderSchedule`のデータセルがKotlin原本`FlatCell`
    （`MagiScheduleViews.kt`）と構造的に乖離していた。原本は「角丸6dp・セル間は1.5dp相当の余白で
    分離・違反の無いセルは既定で無枠(`plainBorder`既定false)」という設計だが、この移植は
    「全セル角丸0(直角)・セル同士が密着・全セルへ常時1dp灰色罫線」という**原本に存在しない
    表計算ソフト風の格子線**を描いていた（`grep`で`MagiScheduleViews.kt`のFlatCell/plainBorderの
    定義を確認して発覚）。フォーカス枠も原本の`cs.primary`でなく独自色`DodgerBlue`を使っていた。
    → データセル・ヘッダーセルとも角丸6・`Margin(1)`の余白分離・既定無枠（違反/フォーカス時のみ
    枠を出す）へ変更、フォーカス色を`MagiPrimaryBrush`へ統一。集計グリッド(職員別/日別)は今回は
    対象外（原本の対応Composableが別系統`TallyCard`のため、必要なら別途）。
  - **カクつきの原因（2件）**: (1) データセル1個ごとに完全なFluent `Button`（ControlTemplate＋
    VisualStateManager一式）を使っており、大盤面（最大30職員×31日=約930セル）では
    `RenderSchedule`が毎回グリッド全体を作り直す設計と相まって描画コストが支配的だった
    → 軽量な`Border`＋手動`Tapped`/`Pointer*`（押下時のみOpacityを0.6へ、離すと復帰）へ置換
    （実行中の無効化もOpacity＋ハンドラ未登録で表現）。(2) 2026-09-10のカクつき対策
    (`CoalescedRender`)がバースト対策（進捗イベント連打）だけをカバーしており、
    検索ボックスの1文字ごと(`OnSearchTextChanged`)・セルタップ(`MarkTapped`)・フィルタ切替など
    同ファイル内の直接`Render()`呼び出し9箇所が素通りだった＝文字入力のたびにグリッド全体
    （数百〜千要素）を再構築していた → `_focusCellElement.StartBringIntoView()`が直後の描画結果に
    依存する`FocusCell`の1箇所を除き、全て`_renderCoalescer.Request()`経由へ統一。
  - サンドボックスでは実機検証不可（`XamlCompiler.exe`がWindows専用ネイティブバイナリのため
    このLinux環境ではビルド自体が不可、前回までのコミット同様）。手動コードレビュー＋
    C#構文の目視確認・波括弧/丸括弧の対応数チェックのみで検証。

- 2026-09-11 既定OFFトグルのAB評価（ユーザー指示・Android 3.518.0 と同時）: `PolishGate.FilterC3nIncrease`を
  既定`true`へ昇格（Android既存測定＝ON/OFFで最終盤面完全一致・速度のみの純増、新規A/B不要）。
  `UiState.BlockSwapC3nFilter`の既定も同時に`true`へ（Kotlin側でPolishGateとUiStateの既定が乖離すると
  「表示はOFFなのに実際の挙動はON」になる不整合を発見・両言語で同時に直した）。`UiStateTest`/
  `MagiViewModelTest`の既定値前提を更新（後者は既定→ONのままではsetter方向の検証にならないため
  true→falseの向きに変更）。`MagiEngine.Tests`(838件)・`MagiApp.ViewModels.Tests`(440件)green。
  `lnsAdaptive`はC#未移植（Kotlin 3.510.2で追加された機能。今回の指示は既存トグルの既定値変更が主旨のため
  新規移植はスコープ外＝既知のギャップとして記録）。

- 2026-09-10 配色がOSのダーク/ライト設定に追従してしまっていた（ユーザー実機報告「配色などが見にくい」、
  直前の可読性修正コミットの後もなお発生）:
  `MainWindow.xaml` のルート `Grid` に `RequestedTheme` を一切指定していなかったため、WinUI3 既定の
  「OSのテーマへ追従」が働いていた（`RequestedTheme`/`ElementTheme`/`ActualTheme` の使用箇所はアプリ全体で
  ゼロだったことを grep で確認）。Android本家は `MainActivity.kt:43` で `MagiTheme(3)`＝UD高コントラスト
  配色を**常に固定**で呼び出しシステム設定を一切見ない（D8「外観はUD固定」）。WinUI側に同じ強制が
  無かったため、OSがダークモードのユーザー機では、`MagiTheme.xaml` で明示的にブランド色を上書きした
  要素（白背景・黒文字の高コントラスト固定）と、上書きしていない既定コントロール（ボタン/スクロールバー
  等のchrome）がダーク化される既定WinUI3スタイルとが混在し、一貫性のない配色になっていたと考えられる。
  `MainWindow.xaml` のルート `Grid` へ `RequestedTheme="Light"` を明示し、Android と同じ「システム設定に
  関わらず常に同じ配色」を強制（`ContentDialog` 等は `XamlRoot` 経由でこのルートの配下になるため連動する）。
  サンドボックスでは実機検証不可（前回コミット同様）。XAMLの整形式（XML妥当性）のみ確認済み。

- 2026-09-10 UIの応答性・可読性・勤務表セル編集の3件（ユーザー報告「カクつく/フリーズする/キャンセルが
  効かない」「画面が見にくい」「勤務表をクリックしてもシフトを変更できない」）:
  - **調査で判明した実態**: マルチスレッド化・キャンセル機構は元々実装済みだった（`SaOptimizer`が
    `Task.Run`でワーカー毎に並列実行・既定でCPUコア数まで自動利用、`Stop()`の`CancellationTokenSource`
    連鎖も正しく配線済み）。実際の原因は別: 進捗コールバックが1秒ごと約220msのバースト窓へワーカー数
    （最大8）×プロパティ6個ぶんの`PropertyChanged`を集中発火させ、5タブすべての`OnUiChanged`が
    プロパティを絞らず毎回フル`Render()`（グリッド全消去→再構築等）を呼んでいたため、UIスレッドの
    ディスパッチキューが詰まっていた（Android版はCompose recompositionがフレーム単位で自動的に間引くため
    同じ頻度でも症状が出ない）。Stopボタンのクリックもこのキューの後ろに並ぶため「キャンセルが効かない」
    ように見えていた。
  - **修正**: `CoalescedRender`（新規、`MagiApp.WinUI/CoalescedRender.cs`）を追加し、5タブ
    （ScheduleView/HomeView/EditView/SettingsView/AnalysisView）の`OnUiChanged`が直接`Render()`を
    呼ぶのをやめ、`DispatcherQueue`の次サイクルへ1回だけ間引いて要求する形へ変更。バースト全体で
    最大1回の再描画に収束し、取りこぼし（最後の状態を描き損なう）は無い（`MagiViewModel.Ui`を直接
    読むため）。`Loaded`直後・コンストラクタ初回の`Render()`はバーストと無関係のため従来どおり直接呼ぶ。
  - **可読性**: `docs/DESIGN.md`の本文最小14spを下回るFontSize（10〜13、約70箇所、5View全て）を
    14へ引き上げ（2026-09-02の2回のタイポグラフィ作業では「グリッドが大きくなる」という理由で意図的に
    据え置いていたが、今回の明示的な可読性報告を受けユーザー確認のうえ引き上げ）。副次テキストの弱調が
    `Opacity=0.7/0.8`（背景へ向けて単純に薄めるだけ）で代用され、本家が定義済みで4.5:1コントラストを
    実測保証する`onSurfaceVariant`色に対応する`Brush`が無かったため`MagiOnSurfaceVariantBrush`を追加
    （既存85箇所の`Opacity`使用は無効化状態の表現等と混在しており、実機確認なしの一括置換はリスクが〔2026-12-26 追記: 薄さの見直しは Issue 84〕
    高いためスコープ外＝将来の実機確認つき作業として残す）。
    **[訂正]** 当初「配色トークン(`MagiTheme.xaml`)も本家から乖離している（純黒のonBackground/outline）」
    と報告しユーザーの承認を得たが、これは誤りだった——本家`MainActivity.kt`が実際に出荷する唯一の配色
    （`mode=3`=UD高コントラスト、CLAUDE.mdのD8決定）と19項目すべて完全一致しており、`DESIGN.md`も
    「純黒はUD/mode=3の意図的な最大可読時のみ」と明記している。比較対象を誤った（出荷されない
    `lightColorScheme`と比較した）ため、配色の変更は行っていない。
  - **勤務表セル編集**: `ScheduleView.ShowCellEditor`/`ShowShortageFixFlyout`の`MenuFlyout`が
    `XamlRoot`を未設定のまま`ShowAt(anchor)`していた。このアプリの`ContentDialog`は全箇所（7箇所・
    5ファイル）で`XamlRoot`を明示設定する統一規約があり（`MainWindow.xaml.cs:141`等）、この2つの
    `MenuFlyout`だけがそこから外れていた。ユーザー報告「クリックしてもシフトを変更できない／メニューが
    出ない」と症状が一致するため、他のpopupと同じ`XamlRoot = anchor.XamlRoot`を明示設定。
  - **検証**: サンドボックスからは`MagiApp.WinUI`（Windows専用、XAMLコンパイラがネイティブexeで
    Linux実行不可）を一切ビルド・実行できないため、上記いずれも実機未検証。構文は目視レビュー・波括弧
    対応チェックのみ。影響を受けない`MagiApp.ViewModels.Tests`（440件）・`MagiEngine.Tests`（838件）は
    green。実機確認（Windows 11またはwindows-latest CI起動）を必ず経てから完了とすること。

- 2026-09-10 HF77明示指示で上限超過(high)の重みを45→25に変更（Android 3.516.0 同期）:
  Android側の設定タブ重み表スクリーンショットで「上限超過を人員過剰と期間の制約の間に移動する」という
  要望→表は`MirrorKeys.weights`の実値でソートされる（手動並べ替え不可）ため実際には重み値の変更が要り、
  AskUserQuestionでHF77（業務担当者の明示数値指示）に従い新しい値を確認→25。`MirrorKeys.cs`
  （`("high", 45.0)` → `25.0`）を起点に`Evaluator.cs`・`DeltaEvaluator.cs`・`C1TemporalFlowPolish.cs`・
  `V6NativeOptimizer.Repair.cs`・`V6HotfixPasses.Range.cs`（2箇所）・`V6HotfixPasses.DayAssign.cs`
  （2箇所、`45L * Math.Max(...)`の**乗数が左**＝`grep '\* 45L'`では引っかからない逆順パターン。最終sweepで
  発見）・`ParityTest.cs`（2箇所）のリテラルを同期。`MagiEngine.Tests/Fixtures/*_eval_expected.txt`
  （Android側`app/src/test/resources/`の別コピー）も個別に同期が必要と判明（最初の`dotnet test`で
  `CrossLanguageFixtureTest`が期待4987/2732 vs実測4947/2692で失敗→修正）。
  `ShiftAppearance.cs`の`SeverityFromVioKey`はhigh(25)がc1/c3mn(30)を下回ったためHIGH→WARNへ降格
  （Android側でAskUserQuestion確認済みの判断をそのまま踏襲）。`V6HotfixPasses.C1Window.cs`の
  手R1/R2追加根拠コメント（「X追加はlow/high>c1で必ずisBetterに棄却される」）が単窓局面で不成立になった
  ため、対応する`V6HotfixPassesC1WindowTest.cs`の`ResolvesViaExhaustiveRepackWhenNoPartnerOrDonorExists`を
  `ResolvesViaDirectIncreaseNowThatHighIsCheaperThanC1`へ改名・アサーション再設計（Android
  `C1RelocationPolishTest.kt`と同型）。`SmartInitialScheduler.cs`/`C1JointLnsPolish.cs`/
  `V6LateOperators.cs`は重み比較の根拠コメントが古い数値のままだと誤誘導する箇所のみコメント更新に留め、
  実際の挙動（`isBetter`/`BetterReport`で最終的に保護される）は意図的に無変更。
  `dotnet build`（0 error）・`dotnet test MagiEngine.Tests`（838件、修正前は3件fail→修正後green）で確認。

- 2026-09-10 `windows-installer.yml`のバージョン自動採番（ユーザー指示「自動でバージョン上がるように」）:
  `Package.appxmanifest`のバージョンを毎回手で上げないと、Release を作る run（タグ push／
  `publish_release=true`）が既に公開済みの `win-vX.Y.Z` タグに衝突して失敗する問題（実際に
  `win-v1.0.0`→`win-v1.0.1`で2回踏んだ）。マニフェスト由来のバージョン（明示入力・タグ由来は対象外＝
  尊重してそのまま使う）が既に公開済みなら、`gh release view`で空いているパッチ番号を見つかるまで
  自動で繰り上げる。マニフェスト自体は編集不要になった。

- 2026-09-10 `windows-installer.yml`の公開済みタグ判定バグ修正（run 34504569550で発見）:
  同一コミット（`dede677`）からの再実行にも関わらず「タグは別コミットを指す」と誤判定して失敗した
  （エラーメッセージ上は両辺とも同じSHAが表示されるという矛盾した壊れ方）。旧実装は
  `gh api .../git/tags/$tag_sha --jq '.object.sha' 2>/dev/null || echo "$tag_sha"`で軽量/注釈付き
  タグを1回のフォールバックだけで区別しようとしていたが、このワークフロー自身が作るタグは常に軽量
  （`gh release create --target`、`.object.type=="commit"`）で、フォールバック分岐の実際の終了コード/
  出力の組合せが期待通りに動かなかった。`.object.type`を先に見て、注釈付き（`type=="tag"`）のときだけ
  実際に逆参照するよう修正（軽量タグでは逆参照自体をスキップ＝そもそも壊れようがない形）。

- 2026-09-10 `combineExhaustPairs`（Android 3.514.0 同期。エンジン挙動自体が未移植だった分）:
  `CombinatorialRepair.CombineAndApply` に `exhaustPairs`/`pairCap`（既定5000）引数を追加——ONなら
  2人組(k=2)の全組合せぶん（`min(C(pool,2), pairCap)`）は連続不採用でも停滞打ち切りしない。isBetter
  ゲートは不変のため退化なし・効果は未計測（既定OFF、Kotlin原本と同じ位置付け）。`ApplyC1WindowPolish`/
  `ApplyC3mnPolish`/`ApplyC3nPolish`/`ApplyRangePolish`/`ApplyAptPolish`/`ApplyFairPolish`（6箇所、
  Kotlin原本の5ファイル6関数に対応）と`C1RepairOperators.SelfRelocateAndSameDaySwap`へ`combineExhaustPairs`
  引数を追加し`RunPostOptimization`から`PolishGate.CombineExhaustPairs`を読んで通す。UI側は`UiState`に
  `CombineExhaustPairs`、`MagiViewModel.SetCombineExhaustPairs`、`SettingsView`に「職員どうしの交換探索を
  粘り強く」トグルを追加（既存の`BlockSwapC3nFilter`/`WideC3nBreak`と同じ配線パターン）。
  `CombinatorialRepairTest.cs`に2件（Kotlin `combineAndApplyExhaustPairs*`の逐語移植）、
  `MagiViewModelTest.cs`に1件追加。MagiEngine.Tests 838緑（836+2）・MagiApp.ViewModels.Tests 440緑（436+4、
  うち3件は同日の完了カード前後比較`RunSummary`のテスト）。
  **`lnsAdaptive`は対象外**: Kotlin原本はC1共同LNS/個人共同LNSの「短い試行→停滞なら幅を広げて再試行」制御
  （`StallEscalationConfig`・`stalled`判定・`lnsWeightDebt`/`debtFactor`を伴う）で、この移植には土台となる
  停滞エスカレーション機構自体がまだ無い＝単純なフラグ追加でなく別スコープの移植が必要（別途判断）。

- 2026-09-10 `Package.appxmanifest` のバージョンを 1.0.0.0→1.0.1.0 へ（CI失敗の調査）: `windows-installer.yml`
  の手動実行（run #12・#13）が「GitHub Release (tag win-v* only)」ジョブで失敗。原因はコードの不具合でなく、
  ワークフロー自身の意図的なガード（README 516-517 行に既述）——`win-v1.0.0` タグは2026-09-04の別コミット
  （`0c8868a`）から既に公開済みで、新しいコミットから同じタグを打とうとすると「公開済みバージョンの実体は
  差し替えない」判定で意図的に失敗する（`tag win-v1.0.0 already points at another commit ... bump the version
  instead of overwriting`）。マニフェストが1.0.0.0のままだったため、バージョン入力なしの手動実行は毎回
  この失敗を繰り返す。次にバージョン入力なしで実行すると `win-v1.0.1` を打つよう更新（`Resolve version` が
  マニフェストへフォールバックする既存仕様どおり）。

- 2026-09-10 タイポグラフィの意味階層統一（Android 3.515.4/3.515.5 同期）: `docs/DESIGN.md` §3.3 の規則
  （章=titleMedium／節=titleSmall／本文・行・切替の名前=bodyMedium／補足説明・注意書き=bodySmall／
  `label*`は部品ラベル・チップ・凡例だけ）を`EditView`（Android `Ws1Editor`/`ConstraintEditor`/
  `StaffManageCard`/`SkillGroupEditor`/`StaffRangeEditor`相当、3.515.4）・`SettingsView`（Android
  `MagiSetupCards`相当、3.515.5）・`AnalysisView`（Android側に直接の対応履歴なし、規則をそのまま適用）・
  `ScheduleView`（Android `MagiScheduleViews`相当、3.515.5）へ適用。`MagiTheme.xaml`の共有スタイル定義
  （`MagiTitleMediumTextStyle`等）自体は既にKotlin原本と同値で正しく、個々の`TextBlock`が生の
  `FontSize=`を直書きして節見出しを`label*`＋太字で代用する取り違えが残っていた（Android 3.515.4の
  「見出し＝説明＝行＝全部14sp」と同型）。密なグリッドセル（`ScheduleView`の`AddCell`/`AddDataCell`、
  凡例/チップ/バッジ）は据え置き。`ScheduleView.xaml`の`FilterTitle`（labelLarge→titleSmall、Android
  3.515.5で先に直した`ViolationFilterBar`と同じ見出し）とシフト集計の2節見出し（14sp直書き→titleSmall）、
  `SettingsView.xaml.cs`の色ピッカー見出し2箇所（labelMedium、Androidの「入力欄・ピッカーの見出し」規則）
  は背景作業の後に個別追加で揃えた。WinUIコード-behind/XAMLのためローカルビルド不可、CIでのみ検証可能。

- 2026-09-10 人員過剰(covO)セル詳細ダイアログに在勤者全員と直し方の導線（Android 3.515.2 同期・積み残し分）:
  `ScheduleView.xaml.cs`の`ShowDayTallyDetail`は旧実装が希望で固定している在勤者「だけ」を名指ししており、
  誰が入っているか・希望固定でない人の動かし方が分からなかった（Android実機報告と同型）。その枠の在勤者
  全員を`assigned`として列挙し「在勤: X・Y（希望固定）」を追加、希望固定でない人ごとに「○○の直し方を探す」
  ボタン（`FindFixSuggestions(staff, shift)`→分析タブ）を追加。WinUIコード-behindのため（ローカルにWindows
  ビルド環境が無く）CIでのみ検証可能——ビルド確認後に別途報告。

- 2026-09-10 完了カードの前後比較を HomeView へ表示（Android 3.509.4/3.510.3 同期・エンジン層は同期済みで
  積み残していた分）: `UiState.RunSummary`（生の `ChangeSummary`。族名日本語化は View 層 `AnalysisView.BreakdownLabels`
  にあるため、Kotlin原本のように文字列へ先に整形せず保持し、整形は表示側で行う）。設定箇所は Kotlin原本の3箇所に対応する
  `MagiViewModel.Optimize.cs`（`RunV6FullOptimize`成功時・`RunSoftPolish`完了時）と `MagiViewModel.Background.cs`
  （バックグラウンド最適化完了時、`prev`(=`_bgInput`)からの4引数版）。`HomeView.xaml.cs`の`ui.BestHard==0`分岐で
  見出しへ2行追記。`MagiApp.ViewModels.Tests`に3件追加（436→439緑）。ソフト研磨のテストはkeep-bestが実エンジンで
  再検査するため、フィクスチャに入力と同点(総合4件)になる2職員間スワップが必要だった（単純な1セル追加は
  fair/weekly/apt の偏差で入力より悪化し検証にならない）。WinUI側の見た目確認はビルド環境で（未）。

- 2026-09-10 職員／シフト種別／グループの並び替え（Android 3.515.3/3.515.6 同期）: `Ws1Ops.MoveStaff`/`MoveShift`（隣接swap、逐語移植）と
  新規 `MoveGroup`（Android 3.515.6 で新設された機能。担当可否・群目標の行(軸g)・職員の`GroupIdx`が追従、scheduleは無変化のため`MagiState`を返す＝`RemoveGroup`と同形）。
  ViewModel層は `Ws1MoveStaff`（単発、隣接swap）と `Ws1MoveShiftTo`/`Ws1MoveGroupTo`（任意位置、隣接swapをfrom→to方向へ繰り返し適用し検査・ログ・undoチェックポイントは最後に1回だけ）。
  Android側はUI（WinUIに対応する画面）がドラッグ&ドロップ（片手一本指の既定からの明示的な例外、ユーザー指示）へ刷新されたが、
  対応するWinUI画面はこのリポジトリにまだ無い（ViewModel/Engine層のみ先行同期。UI実装は別途）。〔2026-12-26 追記: 2026-12-26 までに、シフト・グループ・職員とも画面に入った〕
  `Ws1OpsMoveTest.cs`（6件、`Ws1OpsMoveTest.kt`の逐語移植）・`MagiViewModelWs1Test.cs`に6件追加。MagiEngine.Tests 836緑・MagiApp.ViewModels.Tests 436緑。

- 2026-09-08 族別 Credit/Debt の可視化（Android 3.510.3 同期）: `ChangeSummary.FamilyDeltas`（族別の件数増減）と `FamilyLine`（改善した族・悪化した族を重み×増減の大きい順、重み付き合計つき）、
  `Of` は `beforeReport` を受け取る。`RunPostOptimization` は入口で 1 回評価し末尾に「後処理 収支」ログ。採否判定は不変。HomeView への 2 行目表示は WinUI ビルド環境で（未）。

- 2026-09-08 研磨パス共通の採用ゲート `V6SearchOperators.AdoptionGate`（Android 3.509.5 同期）: `IsBetter(...) && !pinBlocks.BlocksImproving(...)` 13 箇所を置換。挙動不変、MagiEngine.Tests 822 緑。

- 2026-09-08 改善提案の適用直前ゲート `FixApplyGate`（仮盤面で完全再評価、辞書式改善・回数固定/希望固定不変のときだけ反映、見送り理由を表示）と
  完了表示用の前後比較 `ChangeSummary`（Android 3.509.4 同期）。`ApplyFixSuggestion` はゲート経由。VM 検査 2 件を新仕様へ（改善する提案で通す／範囲外は見送り）。
  HomeView の完了表示への `ChangeSummary` 表示は WinUI ビルド環境で行う（未）。

- 2026-09-08 制約 CSV の個人レンジ行は「空欄か 0 以上の整数、下限≤上限」だけ受理（Android 3.509.3 同期、自動化方針の必須修正③）。検査追加、MagiEngine.Tests 819 緑。

- 2026-09-07 日割当研磨（`V6HotfixPasses.DayAssign.cs` の厳密/交互）の `AptTarget` を生の `GroupShiftApt` から `Problem.Apt`（実効目標）へ
  （Android 3.509.2 同期）。「頭打ち(採用0=改善手なし・正常)」を「現在の探索範囲では改善手なし」へ。

- 2026-09-07 外部レビュー一覧（Android 3.509.1 の仕分け）: 負数の個人回数を未設定扱い（`Problem`・Sanity 2h「負の値」）／勤務表 CSV の
  ヘッダ判定を構造で（`LooksLikeHeaderRow`）／停止ログの「改善探索」判定をリセット前の値で／CSV 取込の例を `Samples` 全件表示／
  EditView: 「群の目標（X の個人設定がない職員に適用）」、クイック解決で入力欄も同期、動的ボタンに `AutomationProperties` の Name/AutomationId／
  `AptRaw` の XML doc を D9 後の仕様へ／`CrossLanguageFixtureTest`（Android と同じ fixture・期待値ファイルで hard/soft を固定＝3 実装の契約）。
  MagiEngine.Tests 818 / ViewModels 430 緑。EditView（WinUI）はこの環境でビルドできないため CI の Windows ビルドが最終確認。
  据え置き（決定待ち）: D9 の片側優先化・公平性の扱い・群目標のトランザクション化・MSIX 失敗時の Release 条件・署名必須化。

- 2026-09-07 決定 D9（Android 3.509.0）: 個人の下限または上限がある (職員,シフト) には群目標（apt）を適用しない。`Problem.Apt`/`AptRaw` を -1 に、
  旧「個人 [lo,hi] へクランプ」は削除、到達範囲クランプ（3.508.0）は適用される組にだけ残す。EditView のセル編集に
  「この職員・シフトは個人の下限・上限を優先するため、群の目標は適用されません」。`ProblemTest`（D9 の 8 ケース＋二重計上なし）・
  `MirrorEngineTest` を新仕様へ。3.508.2 同期: `ShortageFixCandidates` を CanDo→MayPlace（上限 0 の職員を候補に出さない）＋検査。

- 2026-09-07 HF80 の `LocalBestImprovement` を「その場で 1 セル書き換え→不採用なら戻す」に（試行ごとの盤面コピーを撤去、
  `Problem`/`Evaluator` は入口で 1 回。Android 3.508.1 第 10 段の同期）。`Hf80StrategicOscillationTest` 3 件追加。MagiEngine.Tests 814 緑。

- 2026-09-07 適切回数（apt）の群目標を「構造的に到達できる範囲」へクランプ（Android 3.508.0 同期）。`Problem.Apt` は到達下限
  `T−Σ他の置けるシフトの実効上限`・到達上限 `T−Σ他シフトの実効下限`（希望固定込み、個人 [lo,hi] 優先）へ収め、`Problem.AptRaw`（従来の
  クランプまでの設定値）を新設。Sanity 6b/6d/6-C は AptRaw で判定し「計算では N 回を目標として扱っています」と案内。
  既存テスト `BuildAptProblem` は 1 日盤面だったため 31 日へ（1 日では到達範囲で目標が 1 に丸まる）。MagiEngine.Tests 811 緑。

- 2026-09-07 CSV 層を Android 3.474.0/3.475.0（論理監査）へ同期（Android 3.507.8 第 8 段で未同期が判明）。
  `ScheduleCsvBridge.Parse`: ヘッダは先頭セルが職員名に解決しないときだけ飛ばす、一致は職員単位（`staff一致 N名`）／
  `WishesCsvIO`・`ConstraintsCsvIO`（個人レンジ）: 同キーの重複は同値なら 1 件・値が違えば読めない行／`StaffCsvIO.ParseUpsert`: 同一既存職員は更新 1 名／
  `ConstraintsCsvIO`: 評価されない行は「読めない」側だけに計上（旧: 取込可にも数えていた）／`ComponentImport.Samples`（≤3 件、旧 `Sample` は先頭を返す互換）。検査 5 件追加。

- 2026-09-07 `V6LateOperators` の RectSwap2 の違反者抽出を `BaseViolators` に統一、`IsBalanceable` をシフト別に記憶（Android 3.507.7 第 7 段の同期）。
  Kotlin の `LateSession` 分割は読みやすさの改修で挙動差なしのため C# は構造を変えない。

- 2026-09-07 `V6SanityPort` の「担当できる人数」を最適化器が置ける人数（`PlaceableFor`＝`MayPlace`＋その日の希望固定）で数える（Android 3.507.5 同期）:
  `ForcedCovU`（構造 HARD 下限）・検査 3・`ImpossibleDemandDays`・c1 の作業需要・代用可（上下チェック／6c）。3.507.0 の取り残し。

- 2026-09-07 `FixSuggester` を Android 3.507.4（自律レビュー第 5 段）と同型に改修＝`Session`/`Limits`、連鎖の `MayPlace` ガード、冗長評価と同日重複列挙の撤去。
  併せて移植のドリフト 2 件を修正: Phase 3 の休が index 0 決め打ち（Kotlin は 3.475.0 で `RestIdx`＋担当可否）／重複排除の署名に日が無かった
  （別の日の同じ手を同一視）。テスト `ChainDoesNotPlaceShiftsWithZeroCap` 追加。

- 2026-09-07 後処理の決定的モード（Android 3.507.3 同期）: `C1JointLnsPolish.Config.MaxEvaluations`／`PersonalBalanceJointLnsPolish.Config.MaxEvaluations`
  と `PostOptimizationParams.Deterministic`（ms キャップ・締切・残り時間の判定を回数上限へ。既定 false＝挙動不変）。テスト `DeterministicPostChainTest` 3 本。

- 2026-09-07 仕様 §4「機能同等性」の 14 機能回帰スイート `LoopFeatureRegressionTest.cs`（Android 3.507.2 の移植）: 各機能を最小盤面で作り、
  `RunPostOptimization` を旧腕（`ComponentRepairEnabled=false`）と新腕（true）の両方で走らせて不変条件を検査する。

- 2026-09-06 起点生成をピン対応に（Android 3.507.1 同期）: `ViolationComponentRepair` の `Single`/`Swap` に `BreaksPin` を入れ、厳密ピン（lo==hi）を
  単独で崩す候補は同じ職員の別の日で回数を戻す行内入替／2 日交換に置き換える。テスト `PinBreakingSinglesAreReplacedByRowSwapsAtGeneration`（エンジン 785 本緑）。

- 2026-09-06 個人上限 0（0〜0）のシフトを最適化器が置かない（Android 3.507.0 同期・ユーザー決定「最適化器だけ除外、表示は今のまま」）:
  `Problem.Placeable/PlaceableHas`＋`ScheduleUtil.MayPlace`（担当可かつ上限 0 でない。休は除外しない）、`AllowedShiftsForStaff` は置けるシフトへ
  （UI は新設 `CanDoShiftsForStaff`）、`StaffForShift`・`InitialAssignment` の穴埋めも置けるシフトから。配置先を判定する `CanDo(` 101 箇所を
  `MayPlace(` へ（c1/c2/low の適用ガード複製・群外セルの数え上げ・評価器・チェッカー・SanityPort は `CanDo` のまま＝採点不変）。
  入口 `Hf66DataHardening` が上限 0 のセル（希望固定を除く）を休へ戻し、`HandleOptimize` の最終番兵は `ClearCappedCells` した入力を基準に
  （`CapZero` ログ）。テスト `ZeroCapExclusionTest` 6 本（Kotlin 同名の移植）。

- 2026-09-06 「グループ単位の回数」で下限・上限とも空欄を「全員ぶん解除」として受け付ける（Android 3.506.0 同期・実機報告「なし 設定出来ない」）:
  `MagiViewModel.ClearGroupRangeAll(g,k)`（メンバー全員の個人上下限を値に関係なく削除し群 apt を空、件数つき通知）と
  `GroupRangeMemberCount(g,k)` を追加。`EditView` の「一括設定」は両方空欄なら解除へ振り分け（対象 0 件は案内のみ）。
  `SetGroupRange` の両方空欄 no-op は不変。テスト 2 本追加（ViewModels 429 本緑）。

- 2026-09-06 CLAUDE.md を Windows 版向けに書き直し（Android 3.505.9 と同じ方針＝Claude 5 世代向けの見直し）: 旧 CLAUDE.md は移植時点の
  Android 版の写し（11,938 行・1.4MB・368 節、Windows の記述なし）だったので `docs/archive/android_claude_md_snapshot.md` へ移し、
  新しい CLAUDE.md は 5 節・約 50 行（環境の注意点: Linux でビルドできる範囲・.NET のパス・絶対パス・comment-check／判断の基準:
  Kotlin から降ろす・C# 単独で動学を変えない／確認ゲート: HF77・決定記録・インストーラー差し替え禁止／必要時に読むもの）。

- 2026-09-06 Android 3.505.6 と同期（ループ Iteration 5 第一弾）: `ViolationComponentRepair` の起点生成に同長区間交換（起点の日を含む長さ 2〜影響半径、
  `MaxWindowLength`=7）と同日 3 職員巡回を追加（起点ごと 40・全体 400）。最終段は残り 2 秒以上なら推定 4 倍・正式評価 2.5 倍、締切を stop に畳む。
  MagiEngine.Tests 778 OK。Android 実データ 4/4 盤面同一、ベンチ iter5 は Android 側で報告。

- 2026-09-06 Android 3.505.4 と同期（ループ Iteration 4 第一弾）: `ViolationComponentRepair` に起点からの候補生成（半径 1: セル違反の別シフト変更と
  同日交換、人員不足/過剰の単セル変更、回数違反の足す/休へ戻す。`GenerateFromAnchors`）。巡の中で生成すると単セル covU 修正が共同 LNS の余地を
  先に使い Android 実データで HARD 8→11 に退行したため、巡の中は拒否候補の結合のみ、生成つき修復は共同 LNS の後に 1 回
  （`PostOptimizationParams.ComponentRepairFinal`）。テスト +1。MagiEngine.Tests 778 OK。

- 2026-09-06 Android 3.505.2 と同期（ループ Iteration 3 第一弾）: `ViolationComponentRepair` に①単独で厳密ピンを崩す候補は逆向きの
  相方が同じ起点集合に無ければ探索へ入れない（候補ごとに 1 回だけ数える）、②`DiagnoseCoverage` の Infeasible な covU 起点を末尾へ、を追加。
  Android 実データ 4/4 盤面同一・推定回数は最大 1/2。テスト +2。MagiEngine.Tests 777 OK。ベンチ iter3 の結果は Android 側で報告。

- 2026-09-06 Android 3.505.0/3.505.1 と同期: **違反起点のトランザクション修復 `ViolationComponentRepair`**（ユーザー提示の
  自律改善ループ Iteration 2 第一弾）。各パスが結合に使わなかった拒否候補を `CyclicSwapResult.RejectedCandidates`（`CombineAndApply` の
  `leftover`）で巡ごとに集め、巡の末尾で違反（HARD セル/人数→回数→SOFT）を起点に「主候補＋職員か日を共有する助候補（上限 40）」を
  深さ 1〜4・幅 8 のビームで束ねる。推定は `DeltaEvaluator`、厳密ピンを新たに崩す枝は推定段階で枝刈り、commit は正式チェッカー＋
  `ExactPinRegression`。`QualityVector` は計測専用。`PostOptimizationParams.ComponentRepairEnabled` は Android 3.505.1 の判断
  （340 ペアで必須退行 0・新良 68/同等 249/旧良 23・速度 -3%＝10% ゲート不合格→§6 ハイブリッド併用）に合わせ**既定 ON**。
  テスト +6（Kotlin と同じ 6 件）。MagiEngine.Tests 775 OK。

- 2026-09-06 外部ドッグフーディング（対象 4070b2d）への対応（Android 3.505.0 と同時）:
  - **ISCC の終了コード検査が無い** → Inno Setup ステップに `if ($LASTEXITCODE -ne 0) { throw }` を追加（`upload-artifact` の
    `if-no-files-found: error` 頼みだった失敗検知を、ステップ自身で原因つきに）。
  - **`RoundRobin` は `MoveNext` が例外を投げると取り出し中の cursor を破棄しない** → 取り出し中の cursor を catch で破棄してから伝播。
    `RoundRobinDisposesEveryEnumeratorWhenASourceThrows` で「例外時も全列挙子を破棄」を固定。
  - **月初・月末の専用回帰試験が無い** → `EnumerateWishMovesForTest`（テスト用の列挙口）を足し、月初・月末は両翼なし・全候補の日が
    0..T-1・希望セル不変、対照として月中は両翼あり、を 3 テストで固定（Kotlin も同じ 3 件）。
  - **希望島ビームに盤面の重複排除が無い** → `ScheduleEqualityComparer`（盤面ハッシュ＋衝突時全セル比較。C1 ビームの比較器も
    これへ委譲）で段ごとに同一盤面を 1 回だけ保持。Android 計測: 単体 12 条件・後処理 4/4 とも不変。
  - Android 側で Iteration 2 第一弾 `ViolationComponentRepair`（拒否候補の横断プール＋違反起点のトランザクション、既定 OFF）を実装し
    ベンチ中。**C# への移植はゲートの結果を見てから**（合格したパスだけ置換、の手順）。MagiEngine.Tests 769（+4）。

- 2026-09-06 外部提示の C# 6 ファイル（`V6SearchOperators` / `WishIsland` / `RunPostOptimization` / `C1Beam` / `AnchoredWindowSwap` /
  `CombinatorialRepair`）の優劣検証と移植（Android 3.504.0 と同時。探索動学に触れる差分は Kotlin で計測してから同期）:
  - **採用**: `V6SearchOperators.RoundRobin<T>`（希望島の同日/窓/両翼・ビームの島巡回で共用。**提示版は `yield` 中断中の cursor が
    キューの外にあり、途中終了で enumerator を破棄漏れ**＝`RoundRobinInterleavesSourcesAndDisposesEnumeratorsOnEarlyExit` で捕捉して
    「enqueue してから yield」に修正）。希望島ビームを島ごと・種類ごとの巡回＋段の保持数を残り予算で頭打ち（`WishBeamCandidateLimit`）
    ＋走査枠を frontier へ均等配分（Android 計測: 単体 12 条件中 1 改善・11 不変、後処理 4/4 不変）。`ApplyC1BeamPolish` の重複排除を
    `BeamScheduleComparer`（盤面ハッシュ）へ。`AnchoredWindowSwap` の候補プールを `maxEvaluations` 上限の有界ヒープへ（順位鍵の最後に
    生成順＝Kotlin の安定ソートと同じ同点順。旧 `List.Sort` は不安定）、相手ループに `stop()`、正式評価に try/finally。
    `CombinatorialRepair` / `WishIsland`（増分判定・PickBest・ExpandNode）の評価を try/finally で巻き戻し（テスト
    `CombineAndApplyRestoresBoardWhenEvaluationThrows`）。MagiEngine.Tests 765（+3）。
  - **否決（Android で計測）**: 島予算の逐次公平分配＋`mainBudget` の床（golden 2 件退行・`MinIslandBudget` が事実上効かなくなる）、
    枝刈り分の枠計上（sample で HARD 14→15）、C1 ビームの `bestEver = root`（blocked_covu 退行）、後処理チェーンの族ゲートと
    C1 4 段の再判定（最終盤面 4/4 不変・時間は雑音内・4 実データではどのパスも飛ばない）、`OpsAreValid`（内部候補の防御検査は
    不変条件違反を隠す）。数値は `docs/history/3.4xx.md` 3.504.0。
  - `windows-installer.yml`（提示版との差分）: MSIX の Secrets 片方だけ設定を失敗に、PFX を `RUNNER_TEMP` へ展開して try/finally で
    削除、msbuild の終了コード検査＝採用。**公開 Release で署名を必須にする**案は、証明書未導入のいま入れるとタグ push が必ず失敗する
    ので、リポジトリ変数 `REQUIRE_CODE_SIGNING=true` で有効化する opt-in にした（`sign-files.ps1` に `-RequireSignature` /
    `-ValidateOnly` を追加、publish 前の「Validate release signing policy」で早期に落とす。Release 本文の「署名済み」も同じ変数で切替）。
  - **最終コードレビュー（Android 3.504.1 と同時）**: ビーム `ExpandNode` の走査枠は正式評価した手だけ数える（枝刈りした手を数える形は
    pass 側で否決した方針と同じだった。Android 再計測は 3.504.0 と同一）、`BeamMoves` を `IslandMoves` の島巡回に一本化、
    `BeamBranchFactor`/`ExpandNode` の説明を新実装に合わせる、`AnchoredWindowSwap` は生成が `stop()` で途中終了したプールを正式評価へ
    回さない、`windows-installer.yml` の署名必須式を installer-exe ジョブの `env.REQUIRE_SIGNING` に 1 回だけ定義。MagiEngine.Tests 765 OK。

- 2026-09-06 Android 3.503.0 と同時（自律レビュー第4段）: `V6PortAnalyzer.Coverage.cs` の `DiagnoseCoverage` を `DiagnoseShortfalls`／`BuildRelaxations`／
  `DiagnoseSurpluses` に分割、`Probe`（ChainSeeds=8・SurplusProbeBudget=240・AdjacentSeed=7・MinRelaxCandidates=2。値は不変）と共有 `ChainFills`、
  `Overview.cs` の `SpreadTerm`／`ParseKeyPair`。出力は不変（Android 側の同値検証 24/24 一致）。MagiEngine.Tests で確認。

- 2026-09-06 Android 3.502.0 と同時: ビーム `ExpandNode` を「列挙順の先頭 limit 件」から「limit×2 件を走査して良い順に limit 件保持」へ
  （バックログ #9(c)。Android の計測は希望島単体 12 条件・後処理全体 4 件とも不変＝中立）。族名 c1 を Android の下流語彙「期間の制約」に統一
  （`AnalysisView.BreakdownLabels`・編集タブの族見出し「期間の制約（○日間で○回など）」・`AnalysisTriageTest`）。#9(d)（担当外希望の再判定）と
  #10（連打防止の検査世代）は C# 側が先行済みで Android が同期。

- 2026-09-06 Android 3.501.0 と同時（ユーザー指示）: `V6HotfixPasses.WishIsland.cs` の候補配分を Kotlin と同じ形へ。禁止連（cons3n）は
  「残るだけで拒否」から「変更する職員の件数が増える手だけ拒否」（`IncreasesForbidden`＝`C1DeltaPrefilter.StaffC3nFires` の増分）、
  同日・窓・両翼の候補を `Interleave` で 1 手ずつ交互評価、島の枠の 25% を 3 職員巡回に確保（通常候補は 75% まで）。
  計測は Android 側（後処理全体の最終盤面は 4 実データで不変、単体は混在＝`docs/history/3.4xx.md` 3.501.0）。テスト +2（`V6HotfixPassesWishIslandTest`）。

- 2026-09-06 外部レビュー第3・4段（対象 70c9d1d）への対応:
  - **[高] 案内付き修正の連打防止が Schedule 通知で解除される** → `UiState.CheckRev`（`MakeUi` ごとに増える検査世代）を追加し、
    押下後は押下時より新しい世代が反映されるまで全候補を無効（「再検査中…」表示）。判断（対象枠/BlockedNow/Infeasible/AllDone）を
    `GuidedFixPlan`、有効/無効を `GuidedFixFlow` として ViewModels へ切り出し、`GuidedFixTest` 3 件で「Schedule だけでは解除しない・
    押下前の世代では解除しない・閉じた後は無視」を固定。
  - **[高] 公開済みバージョンのインストーラーを差し替えられる** → `windows-installer.yml`: 既存タグのコミットが `TARGET_SHA` と違えば失敗
    （バージョンを上げることを要求）。同一コミットの再実行ではバージョン付き資産を `--clobber` しない（固定名 latest のみ更新）。
  - **[高] 検証なしで SmartScreen 保護を外して実行** → Release 本文と README の 1 行を「SHA-256 照合→不一致なら throw→Unblock-File→起動」に。
    Release 本文はバージョン固定 URL＋その版の SHA-256 を埋め込む。「警告なし」を主目的にした見出し・文言を改めた（コード署名は未導入と明記）。
  - **[高] 範囲外シフトを勤務表へ保存できる** → `SetCell`/`SetCells` に共通ガード `RejectUnknownShift`（-1＝未割当は可、0..Shifts.Count-1）。
    拒否時は Undo・自動保存・再検査を発生させない。`ApplyFixSuggestion` は前回の上限検査を維持。テスト +5。
  - **[中] 制約読取 API が負インデックスで例外** → `ConstraintRowValues` の入口で `index < 0` を null に。テスト +1（10 族）。
  - **[中] 制約の数値欄へ任意文字列を登録できる** → `MagiViewModel.ConstraintInputError`（非負整数・cons1 は 1≤回数≤日数≤期間・
    cons41 系は空欄可＋下限≤上限・記号は現在の定義に存在）を追加し、`EditView` の追加/変更の両方で先に通す。テスト +1（14 ケース）。
  - MagiApp.ViewModels.Tests 427 緑。Android 側: `setCell`/`setCells` の上限検査と `constraintRowValues` の負添字を 3.500.2 で同期
    （案内付き修正の連打防止は Android も `remember(ui.schedule)` で同型＝バックログ #10）。

- 2026-09-06 外部レビュー（2段・対象 968478b）への対応:
  - **[高] 改善提案の古い結果を適用できる** → Kotlin 3.475.0 の指紋照合を移植（`_fixBoardKey`/`_fixStateKey`＝探索時の盤面/設定、適用時に不一致なら拒否して再探索を促す）
    ＋ `ToShift >= Shifts.Count` を拒否。テスト +2（`ApplyFixSuggestion_RejectsWhenTheBoardChangedSinceTheSearch` ほか）。
  - **[高] Undo/Redo が結果メタデータを復元しない** → Undo/Redo で `EngineRan=false`（手操作）・`FixSuggestions` を空に・`_resultSchedule=null`。
    背景実行の keep-best は Kotlin 3.475.0 と同じく「この実行に渡した入力」（`_bgInput`）と比較するよう修正（旧: 前回の結果と比較＝手編集や
    元に戻した盤面が黙って巻き戻され得た）。診断（C1Plateau/PinTargets）は盤面指紋で自動的に無効化される（`Diagnostics.cs` の diagFresh）。
    テスト +1（`UndoAndRedoDropEngineRanAndPendingSuggestions`）。
  - **[中] 下部バーが改善探索中の Undo/Redo を許可する** → 表示条件は Android と同じ（`canUndo && !running`）のまま。VM 側は上記の指紋照合で
    古い提案の適用を拒否する（Android 3.475.0 の設計＝探索を止めるのではなく適用で照合）。
  - **[中] 担当外希望の一括削除が古い診断を使う** → `ClearOutOfScopeWishes` を現在の state（`Problem.CanDo`）から判定する形に変更。
    テストを差し替え（古い診断が名指ししても担当可能なら消さない）。Android 側は `settingIssues` 由来のまま＝同じ指摘を Android バックログへ。
  - **[中] EngineRan と Undo の契約が未テスト** → 上記テストで最適化相当→Undo→Redo を固定。
  - **[中] GroupShiftApt 正規化の一部が到達不能** → Kotlin も同順（validate→normalize、3.491.0 で「列不足は validate が先に拒否」と注記済み）。
    C# の `NormalizeGroupShiftApt` の説明を同じ契約に訂正（動作は不変）。
  - **[低] XML doc の付与先** → `AptBalances` の summary を正しい位置へ。
  - **[高] 希望島で窓・両翼・巡回が評価されない／禁止連続を減らす候補まで枝刈り／[中] ビームが列挙順に依存** → いずれも C# は Kotlin
    `WishIslandPolish.kt`（3.496.0 の確定仕様）と同一の挙動。探索動学の変更は Kotlin を正として Android 側で計測（PostProbe/`nsp_bench`）つきで
    決め、その後に同期する方針＝Android のバックログに登録。C# 単独では変えない（パリティ維持）。
  - **[中] Android 同等実装が存在しない** → 事実誤認。`ichirocc/magi7ichiro-fork` main（009e780）に `WishIslandPolish.kt`・
    `AnchoredWindowSwapTest.kt`・`WishIslandPolishTest.kt`・`applyStrictWholeWindow` が存在する（upstream `ichirocc/magi7ichiro` を見た疑い）。
  - MagiApp.ViewModels.Tests 416 緑。

- 2026-09-06 3.500.0 と同時: `RunPostOptimization` を Android と同型に再構成（`PostChain` ランナー＝採用・ピン帰属合流・ログ・計時の 1 経路、
  `PostOptimizationParams`（既定値は従来値）・`SeedTag`、`RunPolishCluster`/`SoftPolishVerifyLog`/`FinalC1Plateau` に分割）。
  退化した予算（LNS 0ms）のゼロ除算をガード。テスト +2（`V6PostOptimizationParamsTest`）: MagiEngine.Tests 760 緑。
- 2026-09-05 3.499.0 と同時: `AnchoredWindowSwap` の重複排除を方向フィルタの後へ、range 重みの出典を `MirrorKeys.WeightOf` に。テスト +1: 758 緑。

### 2026-09-05 可変長ブロック交換の自律レビュー第2段（Android 3.499.0 と同時）
- `V6HotfixPasses.AnchoredWindowSwap.cs`: 厳密窓交換の重複排除を方向フィルタの後へ（旧: 回数超過アンカーが捨てた窓を
  別アンカーが二度と作れなかった）。Android 側の実データ計測では盤面・採用は不変、実候補が各条件 +1〜+9 件。
- `PersonalPenaltyOf` / `PersonalBalancePenalty` の range 重み 90/45 の手書きを `MirrorKeys.WeightOf("low"/"high")` に。
- テスト `DegenerateWindowLengthsDoNotCrashAndNeverWorsenTheBoard` 追加。MagiEngine.Tests 758 緑。
- Android 側の Session 化（CyclicSession/StrictSession・KeepBest/RejectStats 共通化）は C# へ未鏡映（既に 2 ファイル分割済み。
  鏡映の要否は人間判断）。

- **2026-09-05（Android 3.498.0 と同時）** 希望島研磨 `ApplyWishIslandPolish` を Kotlin 側の自律レビュー結果どおり再構成:
  `WishIslandSession` クラス化、候補の遅延生成（`IEnumerable`、評価順は旧実装の安定ソートと同一）、`WishIslandParams` record
  （既定値不変、負値は下限へ丸める）、前の島の採用で不活性になった島の評価スキップ。テスト 2 件追加（755→757 緑）。
  採否の意味論と既定値は不変。
- **2026-09-05（ユーザー提示の記事「ルールではなく skill に指示を書くことで、Claude のコメントを減らせた」）** 追加コメントの
  点検を手順化した `comment-check` スキル（`.claude/skills/comment-check/SKILL.md`）と `tools/comment_ratio.py` を Android 側と
  同じものとして導入し、最初の実走として 2026-09-04 の起動修正（08cb3aa..521151a）で追加したコメント行を1行ずつ判定した:
  39→22 行、比率 17.2%→10.5%、4行以上の塊 5→2（最大 9→5 行）。消したのは run ID・実機報告の引用・「旧: …」の履歴で、
  すべてこの記録に既にある。コードは不変（コメントのみ）。
- **2026-09-04（ユーザー指示「これは署名証明書が無い限り残るので賢く解決する」）** SmartScreen は Mark of the Web 付きファイルの
  起動時にしか評価しない事実を使い、証明書なしで警告ゼロにした: ① タグ `win-vX.Y.Z` の push で setup.exe を GitHub Release へ
  添付（固定名 `MagiShiftOptimizer-Setup-x64.exe` も付け `releases/latest/download/…` を常に最新に）、② README に
  `curl.exe`＋`Unblock-File` の1行インストール（MotW が付かない→SmartScreen が走らない）と、zip の「ブロックの解除」手順、
  ③ スマート アプリ コントロール（署名必須・逃げ道なし）の見分け方と対処、④ 自己署名は SmartScreen に効かない等の早見表。
  版はタグから取る（`Resolve version` がタグ優先）。ワークフローの `release` ジョブは ubuntu ランナー・`contents: write`。
  この環境（Claude Code リモート）は git のタグ push が 403 で通らないため、`workflow_dispatch` の `publish_release` 入力
  からも作れるようにした（`gh release create --target` がタグを打つ）。**実走 run 33903452253 で緑**: Release
  <https://github.com/ichirocc/-MAGI_PC/releases/tag/win-v1.0.0> に版付き＋固定名の setup.exe（46,097,340 バイト、
  SHA-256 `3eb81779…c0b2`）が添付され、`releases/latest/download/MagiShiftOptimizer-Setup-x64.exe` から実際に
  落とせて先頭が `MZ`・SHA-256 一致を確認した。
- **2026-09-04（実機報告「Windows11版が起動出来ない。セキュリティが不足。画面でない」）** run 33885296148 の publish 出力を
  数え直して原因を特定: ① `resources.pri` が publish フォルダに無い（MakePri は bin 側へ書き、msbuild /t:Publish は写さない）
  ② VC++ ランタイム DLL が同梱されていない（WindowsAppSDKSelfContained は WinAppSDK 自身しか同梱しない）→ どちらも
  unpackaged WinUI 3 の起動に必須で、無いとウィンドウを出す前に無言終了する。`windows-installer.yml` に両方を publish へ
  写して検証するステップを追加（欠けていればジョブを赤に）。「セキュリティ」は未署名 setup.exe の SmartScreen／未署名 MSIX の
  拒否＝入れ方を README 冒頭に明記。あわせて `Program.cs`（手書き Main・DISABLE_XAML_GENERATED_MAIN）と
  `StartupDiagnostics`（`%LOCALAPPDATA%\Magi\startup_error.log`＋Win32 MessageBox）で起動失敗を必ず見えるようにした。
  **実走確認**: run 33897078757＝`Program.cs` の CS0029（ラムダ引数名 `_`）で赤→修正。run 33897806456＝MakePri の実出力名が
  `MagiApp.WinUI.pri`（`resources.pri` ではない）で bundle 手順が赤→アプリ PRI を検出して `resources.pri` の名で写すよう修正。
  **run 33898775401 で緑**（publish 264→275 ファイル、`resources.pri`＋VC ランタイム 9 DLL を Inno が同梱、setup.exe 生成）。
  その run の VC ランタイムは `onecore\x64` 変種が選ばれていたため、デスクトップ用 `<ver>\x64\Microsoft.VC1xx.CRT` を
  優先する選択へ直し再実行 → **run 33899674768 で緑**（`VC CRT <- …\14.51.36231\x64\Microsoft.VC145.CRT`、
  `resources.pri <- …\win-x64\MagiApp.WinUI.pri`、publish 275 ファイル、成果物 `magi-windows-setup-exe` 45.5MB）。
  これが実機で試してもらう最初の版。起動しなければ `%LOCALAPPDATA%\Magi\startup_error.log` の内容が次の手がかり。
- **2026-09-04（Android 3.496.0 と同時）** 希望島研磨 `ApplyWishIslandPolish`（`V6HotfixPasses.WishIsland.cs`）を移植。
  実現可能な希望日を固定アンカーに、影響範囲が重なる希望を島へ統合、周辺に違反がある島だけ起動。同日→窓→両翼→必要時のみ
  3者巡回、希望周辺も全体も改善する手だけ採用、停滞時のみ短いビーム。テスト `V6HotfixPassesWishIslandTest`（3件）。
- **2026-09-04（Android 3.495.0 と同時）** ユーザー提示の設計「違反アンカー型・可変長ウィンドウ交換」を
  `ApplyAdaptiveBlockSwapPolish(mode: WindowMode.StrictWholeWindow)`（`V6HotfixPasses.AnchoredWindowSwap.cs`）として移植。
  3.494.0 の `ApplyRunSwapPolish` は削除。同じ日付範囲の一括交換（部分交換しない）・回数不足の逆引き・安価な優先度・
  pass ごとに最良1手。テスト `V6HotfixPassesAnchoredWindowSwapTest`（3件）。
- **2026-09-04（Android 3.492.0 と同時・エンジンのみ）** `CoverageSurplus.PinnedStaff`（人員過剰の枠を本人希望で固定している
  在勤者）を追加。Android は集計ダイアログ／ホームの過剰診断カードから「◯◯ の希望を取り消す」導線を出す。WinUI 側の
  表示はフェーズ9の残作業。
- **2026-09-04（main 012960f への外部レビュー第7弾＋Android 側の自己見直しで見つかった同型、全件実在→修正）**
  ① `RunMultiWorker` の各仮説入口の「既に勝者がいれば何もせず抜ける」事前チェック→ 撤去（3.376.0 相当の全本継続
  の仕様に反し、起動順で本数が変わっていた。`V6NativeOptimizerMultiWorkerTest` の「バグではない」コメントは
  矛盾した挙動の仕様化だったので履歴注記へ置換し、`AllHypothesesRunEvenWhenHypothesisZeroReportsHardZeroImmediately`
  を追加）。② workers=1 の短絡（`hSpawn <= 1`）と `HandleOptimize` の終端が停止を正常終了で返していた→
  `ThrowIfCancellationRequested()`（ViewModel は `OperationCanceledException` で「直前の勤務表を保持」へ分岐する
  設計なので、正常終了は途中盤面を「完了」として採用してしまう）。旧テスト
  `SingleHypothesisPathWithPreCancelledTokenReturnsCleanlyWithoutThrowing` はこの非対称を固定していたので
  `…ThrowsOperationCanceled` へ置換。③ `RunSlot.NowMs`（Stopwatch）と `EngineClock`（TickCount64）の
  2つの単調時計が `V6LateOperators.Improve` の締切で混ざっていた→ `EngineClock` に一本化。
  ④ 読込時の正規化（EndDate/GroupShiftApt）が `_originalJson` に反映されず、自動保存・「データを保存」が補正前の値を
  書き戻していた→ 正規化したときは `StateJsonSerializer.Serialize` の結果を原本に
  （`LoadAsyncPersistsTheEndDateCorrectionIntoTheExportedJson`）。⑤ `_saveGen` を `Interlocked.Increment`、
  `SettingsView` の二重 `<summary>` を整理。
- **2026-09-04（main 53f60aa への外部レビュー3件、全件実在→修正）**
  ① `Ws1Ops.SetGroupShift`（単一セル）に休の OFF 拒否が無く、行/列一括だけが保護していた→ 列一括と同じ
  「同じ state を返す」契約で拒否し、`Ws1SetGroupShift` が `ReferenceEquals` で検知して同じ案内を出す
  （`Ws1OpsTest.SetGroupShift_SingleCell_RefusesTurningRestOff`）。Kotlin 原本にも同じ穴があり、
  `magi7ichiro-fork` 3.484.0 で同時に修正。
  ② `EditView` の適切回数セルが `GroupShiftApt[g]` の行の存在を確認せず、`Validate` が許容する行数不足
  （空配列・旧形式）の state で `IndexOutOfRangeException`→ 行の存在も確認（読込時の G×K 正規化は
  保存ファイルの内容が変わるため採らず、読む側で守る＝エンジン側の既存の読み方と同じ）。
  ③ `android-sdk.yml` のビルド失敗ログ保存が `if: failure()` で、ビルドステップが `set +e` で成功扱いの
  ため一度も動いていなかった→ ステップ出力 `steps.build.outputs.code` で判定。
  レビューの「.NET SDK が無い」は誤り（`dotnet` 8.0.424 あり）。`MagiEngine.Tests` 全件と
  `MagiApp.ViewModels` のビルドをローカルで確認。
- **2026-09-04（第2弾・3件、全件実在→修正）**
  ① `windows-installer.yml` が `workflow_dispatch` の `version` 入力を PowerShell 本文へ式展開していた
  （引用符や改行で任意コマンド。後続ステップは署名証明書を扱う）→ 入力は `env:` で受け取り `X.Y.Z` だけ通す。
  ISCC への版も `steps.ver.outputs` の式展開をやめ環境変数→引数へ。
  ② 自動保存の**世代逆転**（`_saveCts.Cancel()` は始まった書き込みを止められず、古い自動保存が
  `SaveNow()` の後に完了すると古い状態へ戻る）→ main で採番した世代を `WriteAutosaveIfLatest` がロック下で
  比較し、古い世代を捨てる（`MagiViewModelPersistenceTest.StaleAutosaveGenerationNeverOverwritesANewerOne`）。
  Kotlin 原本も同じ穴＝`magi7ichiro-fork` 3.485.0（`SaveGate`）で同時修正。
  ③ 取込ファイルのサイズ上限が無かった（Android は 32MiB）→ `SettingsView.ReadImportBytesAsync` が
  サイズ属性で先に拒否し、ストリーム側でも読み切らずに中断。JSON／勤務表CSV／種類別CSV／名簿CSV の4入口
  すべてが通る。`IoReason` が上限超過の理由をそのまま表示。
- **2026-09-04（第3弾・総括12件）** 1〜6 は上記で対処済み。新規で実在した2件を修正:
  ⑦ Android Lint が CI で一度も走っていなかった（`abortOnError=false`/`checkReleaseBuilds=false` のため assemble では
  実行されず、lint レポートのアップロードは生成元の無い空振り）→ `android-sdk.yml` に `lintDebug` の報告専用ステップ
  （赤くはしない＝閾値は `build.gradle.kts` の lint ブロックで決める）。
  ⑫ `EndDate` と日数の矛盾が構造検証を通り抜けていた→ 読込時に `Ws1Ops.NormalizeEndDate`（StartDate＋日数−1）で
  揃え、補正したときは警告ログ（`Ws1OpsTest.NormalizeEndDate_*`）。Kotlin 原本も 3.486.0 で同時修正。
  ⑧〜⑪（`catch (Throwable)` で OOM も捕捉／`largeHeap`／リリース APK のデバッグ鍵／成果物の毎日全削除）は
  **記録された意図的判断**（マニフェスト・build.gradle.kts・cleanup-artifacts.yml のコメント参照）のため変更せず、
  判断材料として本体リポジトリの履歴に整理。
- **2026-09-04（第4弾・新規2件）** ① `AtomicFileWrite` が rename 失敗で直接書きへ落ちる前に `commitGuard`
  （所有権）を再確認（旧: 稀な経路で古い writer が target を書けた。`move` を注入点にしてテストで rename 失敗を再現）。
  ② `cleanup-artifacts.yml` は1件も消せなければ `core.setFailed`（旧: 警告だけで緑）。Actions の SHA 固定は
  更新運用とセットの方針事項のため記録のみ（署名・リリース系から先に固定する案）。Kotlin 原本は 3.487.0。
- **2026-09-04（第5弾・新規2件＋境界の一本化）** ① `MainWindow` の確認ダイアログ経由の終了で `SaveNow()` が呼ばれず
  （2回目の Closing は `_closeConfirmed` で即 return）、デバウンス待ちの編集が消えていた→ `Stop()` の直後に `SaveNow()`。
  ② 読めない `StartDate` を受理して `Problem.Dow0` が黙って日曜（0）へ落ちていた→ `Ws1Ops.StartDateError` を `Validate` の
  先頭で（`yyyy-MM-dd` 厳密）。③ `GroupShiftApt` の行不足は読む側（EditView／診断／修復）が個別に添字を守っていたが、
  境界を1か所に寄せて `LoadAsync` が検証後に `Ws1Ops.NormalizeGroupShiftApt`（G×K・空欄）で揃える。
  ④ 背景計算のボタン文言に「（ウィンドウを閉じると中断）」＝プロセス内 Task のみという設計判断を画面で明示。
  `Ws1OpsTest`／`MagiViewModelPersistenceTest` に回帰テスト。`skillIdx` の範囲外は `Ssk[i]==groupIdx` の比較で
  無害（未所属と同じ）＝変更なし。Kotlin 原本は 3.488.0。
- **2026-09-04（実機報告「個人の下限をゼロに出来ない」）** `StaffCellLimits` が `RangeLo == 0` を未設定扱いにして
  いたため、下限 0 を適用しても再表示が「なし」へ戻り、表も「〜0」になっていた（エンジンは lo=0 を保持）。
  `int.MinValue` のみ未設定に。回帰テスト追加。Kotlin 原本は 3.489.0。
- **2026-09-04（第6弾・新規2件）** ① **タブを一度離れると状態更新を受け取らない**（High・実在）: タブはキャッシュされ
  再利用されるのに、5画面ともコンストラクタで購読・Unloaded で解除だけ＝戻っても再購読されず、最適化の完了・停止・
  設定変更後も表示とボタンの活性が古いままだった。`UiSubscription`（MagiApp.ViewModels・WinUI 非依存・多重購読しない）を
  新設し、Loaded で `Attach()`（新規購読なら `Render()` で見えていなかった間の変化をまとめて描く）、Unloaded で `Detach()`。
  `UiSubscriptionTest` でタブA→B→A の再購読・多重購読なし・解除中は届かない、を固定。
  ② **締切に壁時計**（Medium・実在）: `EngineClock.NowMs()`（`Environment.TickCount64`＝単調）を新設し、エンジン内の
  締切・経過・停滞判定 11 箇所（HandleOptimize／RunPostOptimization／HF66／HF67／C1Beam／EliteIntegration／
  LateOperators／FixSuggester／CombinatorialRepair）とテストの `deadlineMs` 生成を統一。ログの実時刻（`MirrorLog.Ts`・
  `StartedAt`）・乱数シード・CSV の年・ViewModel の経過表示は壁時計のまま（相対値のみ／表示専用）。
  Kotlin 原本は 3.490.0（`EngineClock.nowMs()`＝`System.nanoTime()`）。

## スコープ外

`app/src/main/cpp/magi_native.cpp`（JNI経由のC++高速化ミラー）はこの移植の対象外
（Android/ARM上のJNIオーバーヘッド対策であり、Windows デスクトップでは純粋なマネージドC#で
十分な可能性が高い。ネイティブ層の要否はフェーズ5終盤の粗いタイミング計測後、証拠が出てから
プロファイラで検討する）。直下の `app/src/main/cpp/magi_native.cpp`・`tools/native/`・`app/src/test/resources/` は native-parity 専用の
Android の写しで、Android と同日に byte 一致で同期する（2026-09-25 の記録）。〔2026-12-26: Android 3.727.187 まで写した。C# の検査の写しと違えば `native-parity.yml` が止まる〕
