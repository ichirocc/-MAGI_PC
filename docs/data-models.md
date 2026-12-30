# data-models.md — データモデル（項目名と型の正解）

> **このファイルの役割**：エンティティ定義・項目名・型の**唯一の正解**。AI が存在しないフィールドを創作するのを防ぐ。ここに無い項目は「存在しない」とみなす。
> **コード基準**：`app/src/main/java/com/magi/app/model/MagiState.kt`。Web 版の `state` オブジェクトと名前・意味が一致し、JSON が往復する。
> **最終更新**：2026-12-27（§4 UiState を実装と照合し、件数を 88 → **149** へ。3.643.0 以降の 67 項目を追加、無くなった 6 項目を削除）／2026-12-16（3.727.156: `consAllHands`／`AllHandsRow` を追加）／2026-12-08（3.727.146: `consFreeDay`／`FreeDayRow` を追加）／2026-10-13（不変の職員 ID — `Staff.id` を追加。読込で欠け・重複・0 以下に振り、保存で書く。CSV は変えない。§4 に `staffIds`）。
> 2026-09-25（画面層の精読 #2 — §4 UiState を `val` 宣言と再照合し、未記載だった 8 フィールド
> `fixSearched`/`stalledHardFamilies`/`alternativeApplied` と希望の試算 5 種を追加、件数を 80 → **88** へ訂正）。
> 2026-09-25（backlog#38 — `Staff.skillIdx` の既定を 0 → **-1（未所属）**、最初のスキル群を作るときは全員を -1 にしてから足す）。
> 2026-09-24（外部レビュー N1 — `shifts[].role` の保存を `"rest"`/`"none"` に、`""` は旧JSONと同じ扱い）。
> 2026-09-21（3.603.0 — `Shift.role: ShiftRole`追加。休の識別を記号一致から分離、詳細は§下記）。
> 2026-09-20（§4 UiState を実装と再照合し、3.394.0 以降に追加されて丸ごと未記載だった
> 9フィールド `checkRev`/`engineRan`/`keepScreenOn`/`runSummary`/`combineExhaustPairs`/`countChainPolish`/
> `aptFairSoftTolerance`/`lnsAdaptive`/`saveState` を追加、件数を 71 → **80** へ訂正）。
> 2026-08-18（3.394.0 — 3.393.0 で UiState から撤去した**結果スナップショット8種**
> （`resultSchedule` / `hasResultSnapshot` / result 専用マップ6種）を §4 から削除し、件数を 82 → 74 へ。
> 3.396.0 で `iters` / `itersPerSec`（反復数＝作り手の指標。操作画面から外し診断ログへ一本化）を削除し **72** へ。
> 3.390.0 で **§4 の UiState 一覧を全フィールドへ刷新**。旧記述は30フィールドが未記載で、
> `*Families` 3種・result 専用マップ・調整トグル4種・診断5種などが丸ごと落ちていた。
> 3.389.0 で §3 の2件を訂正（`schedule[i][j] < 0` ＝公休は誤り／`skillIdx = -1` は正規の値）。
> §1・§2 のフィールド表は実装と一致を再確認済み。全体像は [`sudo_model.md`](./sudo_model.md) 参照）

---

## 1. MagiState（ドメイン状態 ＝ JSON 入出力スキーマ）

`data class MagiState`。トップレベルのフィールド：

| フィールド | 型 | 意味 |
|---|---|---|
| `startDate` / `endDate` | `String` | 期間の開始・終了日 |
| `shifts` | `List<Shift>` | シフト種別の一覧 |
| `groups` | `List<Group>` | ユニットグループ（担当可否・covU の単位） |
| `staff` | `List<Staff>` | 職員 |
| `use2Patterns` | `Boolean` | P2 被覆生成が有効か（P1 と **MIN=OR**） |
| `groupShift` | `List<List<Int>>` | 群×シフトの 0/1 マスク（その群が就けるシフト） |
| `groupShiftApt` | `List<List<String>>` | 群×シフトの「適切回数」目標（空＝未設定） |
| `schedule` | `List<List<Int>>` | 初期割当。`schedule[i][j]` = 職員 i・日 j のシフト index |
| `wishes` | `Map<String, Int>` | 希望シフト。キー `"i,j"` → シフト index |
| `staffRange` | `Map<String, Range>` | 個人×シフトの回数範囲。キー `"i,k"` → `{lo,hi}`（LimMin/LimMax） |
| `needDay1` / `needDay2` | `Map<String, String>` | 日別の必要数オーバーライド。キー `"k,j"` |
| `cons1` | `List<C1Row>` | 制約 C1（窓） |
| `cons2` | `List<C2Row>` | 制約 C2（個人合計） |
| `cons3` / `cons3n` / `cons3m` / `cons3mn` | `List<C3Row>` | C3 族（MUST / 禁止 / Want / Hate の連勤パターン） |
| `cons41` | `List<C41Row>` | 群レンジ |
| `cons42` | `List<C42Row>` | 群ペア（同日併存不可） |
| `skillGroups` | `List<Group>` = `[]` | スキルグループ（ユニットとは別の第2分類。担当可否には使わない） |
| `cons41s` / `cons42s` | `List<C41Row>` / `List<C42Row>` = `[]` | スキル群版の C41 / C42 |
| `consGap` | `List<GapRow>` = `[]` | シフトの間隔（3.727.109）。`shiftKigou` のかたまりどうしを `days` 日以上空ける（SOFT `gap`）。JSON キー無しは空（書き出しも行が無ければ省く）。CSV の種別は「シフト間隔」 |
| `consFreeDay` | `List<FreeDayRow>` = `[]` | 指定シフト以外の日（3.727.146）。期間ごとにグループの各職員を指定シフト以外に最低日数（SOFT `freeDay`）。JSON キー無しは空（書き出しも行が無ければ省く）。CSV の種別は「指定以外の日」（列: グループ記号・シフト記号を「・」でつないだもの・期間・日数） |
| `consAllHands` | `List<AllHandsRow>` = `[]` | 全員がそろう日（3.727.156）。期間ごとにグループの全員が同じ日に指定シフト以外へ就く日を N 日以上（SOFT `allHands`）。JSON キー無しは空（書き出しも行が無ければ省く）。CSV の種別は「全員そろう日」（列: グループ記号・出勤に数えないシフト記号を「・」でつないだもの・期間・日数） |
| `cons3w` | `List<C3wRow>` = `[]` | 希望の前日に禁止（3.542.0）。希望(`wishes`)で固定された `wishKigou` の前日セルが `prevKigou` なら違反（HARD `c3w`、c3n と同格）。JSON キー無しは空 |
| `manualPins` | `List<ManualPin>` = `[]` | 手動固定（backlog #41）。JSON は `[{"staff":i,"day":j,"shift":k}, …]`＝職員 i・日 j をシフト k に固定（1 セル 1 件、重なれば後の行）。最適化器は書き換えない。手の編集で値が追従。採点は読まない。JSON キー無しは空（古いデータはそのまま開く）。保存は構造・制約の編集がなくても常に今の固定を書く（元のファイルに無く今も無ければキーを足さない）。構造編集（職員・シフトの削除/並べ替え・期間の変更）で添字が追従し、消えたシフト・期間外は落とす |
| `shiftColors` | `Map<String, String>` = `{}` | 表示色の上書き。キー＝シフト記号 → `"#rrggbb"`（**表示のみ・エンジン無影響**。シフトの記号変更でキーを付け替え、シフト削除で取り除く）。特殊キー `"__vio__"` ＝違反色 |
| `extras` | `Map<String, Any?>` = `{}` | 未モデル化の項目を逐語保持（往復の無損失化） |

### 計算プロパティ（保持しない／導出）
`staffCount = staff.size` ／ `dayCount = schedule[0].size`（空なら0）／ `shiftCount = shifts.size` ／ `groupCount = groups.size` ／ `skillGroupCount = skillGroups.size`。

---

- `extWishes: List<ExtWish>`（任意・既定 空）: 拡張希望。`ExtWish(staff: Int, days: List<String /* yyyy-MM-dd */>, shifts: List<String /* 記号 */>)`。JSON は `"extWishes": [{"staff":0,"days":["2026-10-01"],"shifts":["夜"]}]`。空なら保存しない。

## 2. サブ型（フィールドと型）

| 型 | フィールド | 備考 |
|---|---|---|
| `Shift` | `name: String`, `kigou: String`, `need1: String`, `need2: String`, `role: ShiftRole = None` | need1/need2 = P1/P2 の既定必要数（`""`/null＝要件なし）。`role`＝`ShiftRole{None,Rest}`（3.603.0、休の識別。詳細は下記） |
| `Group` | `name: String`, `kigou: String` | kigou＝制約で使う記号 |
| `Staff` | `name: String`, `groupIdx: Int`, `skillIdx: Int = -1`, `id: Int = 0` | **`id` は不変の職員 ID**（1 以上、2026-10-13 利用者決定）。並び替え・改名・同名でも同じ人を指す（相談の対象をこれで結ぶ）。JSON は `"staff": [{"id":1,"name":…}]`。読込（`StateParser.parse`）で、無い・重複（後に出た方）・0 以下の ID に、読み込み順に今の最大値＋1 から振る（古いデータは自動で付く）。保存はどの経路（全体保存・勤務表だけ・制約編集）でも `id` を書く。職員の追加は今の最大値＋1、並び替え・改名・削除・グループの付け替えでは保つ。名簿 CSV の取込で増えた職員も最大値＋1。CSV の列は変えない（ID は CSV に出さない）。`0`＝未採番（コード内で組み立てた値だけ。読込後は常に 1 以上）。groupIdx→ユニット群（担当可否/covU）、skillIdx→スキル群（C41s/C42s 専用）。**`skillIdx = -1` は「未所属」の正規の値で既定**（UI の「(なし)」・3.70.0。既定は backlog#38 で 0 → -1＝職員追加・名簿取込・`skillIdx` の無い JSON は -1、保存済みの明示の値はそのまま）。`ssk[i] == groupIdx(>=0)` が常に偽になるので cons41s/cons42s から安全に外れる。群削除時の再割当も `-1` へ寄せる（3.328.0）。スキル群が 0 件の状態で最初の 1 群を作るときは全員を `-1` にしてから足す（`Ws1Ops.addSkillGroup`、backlog#38） |

> **職員の照合（2026-10-22 ユーザー決定「推奨で」＝Q-06 案 A、M-07 は解決済みとして閉じる）**：JSON・相談・変更案・修正の焦点は `Staff.id` で照合する。CSV（勤務表の重ね合わせ・名簿）は ID 列を持たず氏名で照合し、同姓同名はスキップして報告する（誤って結ばない）。名簿 CSV で改名すると別の職員として追加されるので、改名は編集画面で行う。
| `Range` | `lo: String`, `hi: String` | 個人×シフトの下限/上限（LimMin/LimMax） |
| `C1Row` | `day1: String`, `shiftKigou: String`, `day2: String` | 「day1 日窓で shiftKigou を day2 回」 |
| `C2Row` | `shiftKigou: String`, `count: String` | 個人の shiftKigou 合計の目標 |
| `C3Row` | `pattern: List<String>` | 連勤の列パターン（記号の並び） |
| `C41Row` | `groupKigou: String`, `shiftKigou: String`, `l: String`, `u: String` | 群 X のシフト Y を1日に [l,u] 回 |
| `C42Row` | `g1Kigou: String`, `g2Kigou: String`, `s1Kigou: String`, `s2Kigou: String` | 群 g1 の s1 と 群 g2 の s2 が同日併存不可 |
| `GapRow` | `shiftKigou: String`, `days: String` | シフトの間隔の 1 行（日数は文字列のまま保存、`Problem` が 1 以上の整数だけ解決。画面は 3 以上で受け付ける） |
| `FreeDayRow` | `groupKigou: String`, `shifts: List<String>`, `period: String`, `min: String` | 指定シフト以外の日の 1 行（`period` は「毎週」「第N週」「D-D」「M/D-M/D」をカンマ区切り、日数は文字列のまま保存。`Problem` が解決し、読めない行は評価しない） |
| `AllHandsRow` | `groupKigou: String`, `shifts: List<String>`, `period: String`, `days: String` | 全員がそろう日の 1 行（`period` の書き方は `FreeDayRow` と同じ、`shifts` は出勤に数えないシフト、日数は文字列のまま保存。`Problem` が解決し、読めない行は評価しない） |
| `C3wRow` | `wishKigou: String`, `prevKigou: String` | 希望で固定した wishKigou の前日に prevKigou を置けない（3.542.0） |
| `ManualPin` | `staff: Int`, `day: Int`, `shift: Int` | 手動固定 1 件（backlog #41）。添字は `schedule` と同じ |

> 数値項目（need1/need2/count/lo/hi/l/u 等）は**文字列**で保持する（空欄＝未設定を表現するため）。利用時に整数へ解釈する。

---

## 3. キー規約（Map のキー文字列）

| 用途 | キー形式 | 例 |
|---|---|---|
| セル系（職員×日） | `"i,j"` | `wishes`, `violationCells` |
| 回数系（職員×シフト） | `"i,k"` | `staffRange`, `countViolations` |
| 被覆系（シフト×日） | `"k,j"` | `needDay1/2`, `needViolations` |

**`schedule[i][j]` は必ず有効なシフト index**（0..K-1）。希望が反映済みか＝ `wishes["i,j"] == schedule[i][j]`。

> **[3.389.0 訂正]** 旧記述「`schedule[i][j] < 0` ＝ 公休（未割当）」は**誤り**だった。
> 「休」は**通常のシフト index**であって負値ではない。負値は `MirrorCore.normalizeSchedule` が**範囲外セルへ
> 付けるセンチネル `-1`**で、意味は「公休」ではなく**「不正な値」**（行が短い場合は `0` で埋める）。
> `Problem.initialAssignment` は範囲外の `k` を `restIdx`（既定シフト解決）へ倒す（3.410.0/P-01）。
> **[3.662.0]** 読み込み（`StateParser`）は、整数でない値（`1.9` を `1` に丸めない）・数字でない文字・範囲外（`-1` 未満または `K` 以上）の
> 勤務番号を項目名つきで拒否する（`null`・空文字は `-1`）。`wishes`・`staffRange`・`needDay1/2`・`shiftColors` が表でない、`staff`・`schedule`・`manualPins`・
> `extWishes` 等が配列でない、職員の番号・手動固定の番号が整数でない場合も同じ（空として読んで条件が黙って消えるのを防ぐ）。
> **[3.603.0 更新/backlog#24]** 休の解決は記号 `kigou == "休"` の字面一致ではなく、`Shift.role ==
> ShiftRole.Rest` の付与先（`fun restShiftIndex(state): Int?`）。どのシフトにも付与が無ければ **`null`**
> （旧: `?: 0` で無言に先頭シフトへフォールバックしていたが、休の削除・改名で別シフトが誤って「休」と
> 解釈されHARD違反が実データで激増する実害があったため撤去。詳細は `docs/history/3.4xx.md` 3.603.0節）。
> `Problem.restIdx` も同型で `Int?`。保存は `"rest"`/`"none"`（外部レビュー N1＝休みOFFの往復）。明示の role が1つも無い JSON
> （旧JSON・非休を `""` で書いていた保存）だけ、読込時に記号"休"のシフトへ自動付与する後方互換パスが `StateParser` にある。
> 「休は特殊な OFF ではなく通常のシフト種の一つ」は 3.345.0 で全面的に徹底された前提で、weekly も
> シフト別に均すので休を特別扱いしない。**編集規則も同じ**（3.416.0）＝休シフトの削除・改名は他シフトと
> 同一経路（削除セルは削除後一覧の既定シフトへ・改名は制約参照が追従）。

---

## 4. UiState（画面表示用の派生状態）

`data class UiState`（`ui/MagiUiState.kt`）。MagiState と `ViolationReport` から ViewModel が生成する**表示専用**の
状態。**全149フィールド**（下記は全数。2026-12-27 に `MagiUiState.kt` の `val` 宣言と機械照合）。項目ごとの意味は `MagiUiState.kt` のコメントが正。

**読込/履歴**（3）：`loaded`, `canUndo`, `canRedo`

**規模**（5）：`staff`, `days`, `shifts`, `groups`, `use2`

**最適化の状態**（23）：`running`, `hasResult`, `initHard`/`initSoft`(Long), `bestHard`/`bestSoft`(Long),
`totalViolations`, `weightedScore`(Double), `elapsedMs`, `checkRev`（表示中の検査結果の世代・3.502.0）,
`engineRan`（エンジンがこの盤面に対して一度でも走ったか・3.475.0）,
`keepScreenOn`（画面消灯防止の可否・3.568.0）, `runSummary`（直近の最適化の前後比較1行・3.509.4。盤面が変わる操作・元に戻す・読込で消える）,
`runDelta`・`initBreakdown`（作成前の違反の数と、前後の差）, `keptPrevious`・`preDraftNotice`（作成前の勤務表のほうが良かった）,
`ranBeforeEdit`（作ったあとに手を入れたか）, `relaxedBoard`（設定を緩めて手順を当てた盤面か）, `stateKey`（設定の世代）,
`draftStage`・`draftConfirm`（下書きづくり）, `bgRunning`（閉じている間の作成が走っている）

**計算の設定**（19）：`workers`(既定=コア数を1..8でクランプ), `budgetSec`(=300), `v6Algorithm`(=AUTO),
`softPolish`(=true), `nativeAccel`(=true), `nativeParity`(=true), `searchStrength`（ふつう／じっくり。じっくりが 4 つの調整フラグを ON にする）,
`objectiveMethod`（直す順番。既定は優先順位）, `aptFairToleranceUnguarded`, `ejectionChain`・`ejectionChainScope`・`ejectionChainSeconds`・`ejectionPipelineHardLeg`（玉突き）,
`membraneCellLns`, `seesawRelink`, `floorShortStall`, `normalStallFraction`, `wishConflictFloorMode`, `equalizing`（回数をそろえる組み直しの実行中）
（意味と見直しの条件は [`algorithm_portfolio.md`](./algorithm_portfolio.md)。軽い設定は保存しない）

**違反の内訳と場所**（12）— **3つのキー空間**を混ぜないこと（§3 参照）：

| フィールド | 型 | 意味 |
|---|---|---|
| `breakdown` | `Map<String,Int>` | 24族の件数（キー = `MirrorKeys.all`） |
| `violationCells` | `"i,j"→"vio-xxx"` | セル系。**最重1クラスのみ** |
| `countViolations` | `"i,k"→"vio-xxx"` | 回数系。**最重1クラスのみ** |
| `needViolations` | `"k,j"→"vio-xxx"` | 被覆系。**最重1クラスのみ** |
| `violationCellFamilies` | `"i,j"→List` | セルの**全**違反クラス（重み降順）。3.111.0 |
| `countFamilies` | `"i,k"→List` | 回数キーの全クラス。3.353.0 |
| `needFamilies` | `"k,j"→List` | 被覆キーの全クラス。3.370.0 |
| `c1Shortages` | `List<C1Shortage>` | 期間の制約の不足の窓（帯と「変えられる日」の印） |
| `zeroCapCells`／`zeroAllowCells` | `Set`／`Map` | 個人の上限 0 のシフトが入ったセル／上限 0 の日に残したセルと理由 |
| `display` | `DisplaySnapshot?` | 印と一文の写し（検査結果の反映で作り直す） |
| `distLocations` | `"weekly"→[[i,dev]]` / `"fair"→[[i,k,dev]]` | セル位置を持たない2族の偏り箇所（内訳パネル専用） |

> `*Families` の3つは「重い違反（low 90 / covU 8000 等）が同じキーの軽い違反を隠す」問題への対処。
> 先頭要素は対応する単一クラスマップと常に一致する。内訳→場所タップと E7 フィルタはこちらを読む。

**表示素材**（17）：`schedule`, `liveSchedule`(計算中の最良盤面), `wishes`(`"i,j"→shiftIdx`),
`staffNames`, `staffIds`（`staffNames` と同じ並びの `Staff.id`＝相談の対象を ID で引く）, `staffGroupSymbols`, `shiftSymbols`, `shiftColorHex`, `shiftTextHex`,
`violationColorHex`（必須違反・空＝テーマ error / `shiftColors["__vio__"]` 由来）,
`violationSoftColorHex`（要調整・`__vioSoft__` 由来）, `violationFamilyColorHex`（族別の個別色・`__vioFam_<fam>__` 由来）,
`reviewMemos`（見直し候補メモ・セッション内のみ）, `consults`（相談中・セッション内のみ）,
`manualPins`（手動固定のセル）, `extBanned`（拡張希望で禁止のシフト）, `csvSavedAt`（勤務表 CSV に保存した時刻）

**編集/再構成**（10）：`constraintsEdited`, `structureEdited`, `editRev`, `prevBackupAvailable`,
`saveState`（自動保存の状態・3.529.0）, `saveFailDialog`（保存の失敗の知らせ）,
`extWishResult`（拡張希望の登録の結果）, `monthMovePrompt`（対象の月を移す前の確認）,
`csvImportPrompt`・`csvImportPartial`（勤務表 CSV を反映する前の確認）

> `editRev` は構造編集ごとに単調増加する。`structureEdited` は Boolean なので既に true だと `copy` が同値になり
> StateFlow が emit せず、`currentSchedule == null` のときは `refreshCheck` も早期 return するため、
> 編集画面が再構成されず「+/- で数字が変わらない」実機バグを生んでいた（3.185.0/3.189.0）。
> `editRev` があると必ず distinct な UiState になる。

**誘導/診断**（41）：`satisfaction`(%), `copilotHint`, `polishExhausted`, `impossibleWishCount`,
`settingIssues`, `fixSuggestions`, `fixSearching`, `fixFocusName`,
`fixSearched`（盤面全体の 1 手探索を今の盤面で終えたか＝未探索と「探して 0 件」を分ける）,
`stalledHardFamilies`（直近の実行で長く改善せず採用盤面にも残った必須族・盤面を変えたら空）, `alternatives`,
`alternativeApplied`（いま盤面に適用している他の案の添字・-1＝なし）,
`coverageDiag`(covU/covO の原因診断), `forbiddenDiag`(禁止連続の壁・3.280.0),
`c1Plateau`(窓の要件が直せなかった理由・3.322.0), `observedPinBlockedAttempts` と `pinTargets`
（回数固定が却下した候補の**計測できた下限**と対象・3.326.0。3.727.170 から上限 0 の日の救済が断った手も数える）,
`fixDoneKey`／`fixFailedKey`／`fixCancelledKey`／`fixEmptyRepeatKey`／`fixTimedOut`（直し方の探索の終わり方。鍵は `FixFocus.key`）,
`fixTiers`・`fixOutcome`・`appliedFix`・`chainPreview`（案の段・当てた結果・当てる前の一覧）, `topFixResolved`・`fixResolvedUnion`（案が解消する必須違反）,
`sameResult`・`stopSummary`・`boundSummary`・`hardCauses`・`wishAdvice`（相談する希望の例）・`hardWishConflict`（どう終わったか・下限・必須違反の原因）,
`preRunCheck`・`preRunRepeatHint`（作る前の確認）, `alternativesWorse`・`alternativeLines`（他の案のカード）,
`agentAuto`・`agentRunning`・`agentRecord`・`agentCue`（作成のあとの代行）

**希望の試算（S5）**（5）：`lockedWishKeys`（希望で固定したセルのキー＝試算できる希望）,
`wishSelfConflicts`（希望どうしの衝突）, `wishTrialRev`（試算が終わるたびに進む）, `wishTrialBusy`（試算中の行 `"i,j"`・null＝なし）,
`wishCancelOutcome`（直近の「希望を外して再作成する」の結果）

**休の上限・設定を緩める試算**（5）：`restCapRev`, `restCapBusy`, `relaxFlow`, `relaxRev`, `relaxSearching`（S6 は 3.620.0 から新しくは出していない）

**中断**（2）：`interruptedRun`, `interruptedInfo`

**その他**（7）：`v6`(`V6PortReport?`), `message`, `opNotice`（「元に戻す」付きの通知）, `messageIsError`(Snackbar を失敗色にするか), `opLog`(操作ログ), `logs`(診断ログ), `startDate`

> **各グループに件数を書いてあるのは機械照合できるようにするため。** 合計 3+5+23+19+12+17+10+41+5+5+2+7 = **149** で
> `MagiUiState.kt` の `val` 宣言数と一致する。グループ本文の名前を数えて宣言側と突き合わせれば、
> **フィールドが増減したのにここを直し忘れた**ことが件数のずれとして出る（実際、本文を書いた直後の照合で
> 4グループとも数字が間違っていた）。件数を落とすと照合は無意味になるので、更新のたびに数字も直すこと。

---

## 5. 創作禁止の原則
- 上の表に**無いフィールド・カラムは存在しない**。推測で項目名を作らない。
- 名前は Web 版 `state` と一致する。改名・別名を勝手に導入しない。
- 改修で項目が増減したら**このファイルを即更新**する（data-models と business-logic は最も stale 化しやすい）。

関連：制約の判定・重みは [`business-logic.md`](./business-logic.md)、モジュール地図は [`architecture.md`](./architecture.md)。
