#ifndef MAGI_HOST_TEST
#include <jni.h>
#endif
#include <algorithm>   // std::fill（weekly のシフト別バケット初期化）
#include <cstdint>
#include <cstdlib>
#include <cmath>
#include <cstring>
#include <random>
#include <vector>
#include <array>
#include <climits>

// [ネイティブ加速 Stage2] Evaluator.kt の忠実な C++ 移植（fullEvalParts 相当）。
// Kotlin 実装が常に「正」: 実行時に Kotlin Evaluator と同一盤面で hard/soft を照合し
// （V6FinalPort の NativeBridge ログ）、不一致ならネイティブ経路を使わない。
// Stage3 でこの評価器の上に SA チャンク（Δ評価＋受理）を載せる。
//
// 移植規約:
// - 添字・番兵は Kotlin と同一（rangeLo/Hi の未設定 = INT32_MIN/INT32_MAX、apt/wish 未設定 = -1）。
// - Java の Math.round(double) は最も近い整数（端数がちょうど 0.5 なら +∞ 側）。floor(x+0.5) は x+0.5 の丸めで 0.49999999999999994 を 1 にするので、jround() は端数で比べる。
// - c3RunMode=true 固定（Evaluator の既定と同じ。非forbidden 単一シフト連は run-deficit）。

// ===== TOC（自動生成: tools/native/gen_toc.py。コード改修時は再実行して更新） =====
//  L  130  fn     jround
//  L  132  struct C1r
//  L  133  struct C2r
//  L  134  struct C41r
//  L  135  struct C42r
//  L  141  fn     c42PairCount
//  L  144  struct C3r
//  L  145  struct C3wr
//  L  146  struct GapR
//  L  148  struct FreeDayR
//  L  150  struct AllHandsR
//  L  153  struct SoftW
//  L  156  struct FairMember
//  L  157  struct FairRate
//  L  158  struct FairBucket
//  L  160  struct MagiProblem
//  L  304  fn     consIndicesValidN
//  L  337  fn     weeklyDevOfBucket
//  L  350  fn     fairDevOfBucket
//  L  411  fn     fairDevFast
//  L  446  fn     rowDeficit
//  L  463  fn     rowDeficitBitsN
//  L  478  fn     c3MatchAt
//  L  482  fn     c3Covers
//  L  483  fn     c3WantFires
//  L  492  fn     c3CoverMask
//  L  499  fn     c3check
//  L  529  struct C1Acc
//  L  534  fn     c1CostN
//  L  548  fn     freeDayDeficitN
//  L  559  fn     allHandsDeficitN
//  L  574  fn     gapDeficitN
//  L  589  fn     fullEvalParts
//  L  815  const  SCORE_HARD_UNIT
//  L  818  const  ACCEPT_REJECT_DELTA
//  L  820  fn     fullEvalCombined
//  L  831  struct SaChunk
//  L 1251  fn     wishLockedN
//  L 1258  fn     lockToN
//  L 1264  fn     runSaChunk
//  L 1401  struct LahcState
//  L 1420  fn     runLahcChunk
//  L 1547  fn     collectRuleCellsScalar
//  L 1631  fn     collectRuleCellsBits
//  L 1708  fn     collectViolationCells
//  L 1734  struct GlsPenaltyN
//  L 1779  fn     glsAcceptN
//  L 1797  fn     rnInt
//  L 1805  fn     weeklyMarginalN
//  L 1825  fn     fairMarginalN
//  L 1843  fn     reservoirTieN
//  L 1857  fn     staffCountPenaltyAtN
//  L 1868  fn     randomAllowedCellN
//  L 1881  fn     destroyRepairDayAtN
//  L 1960  fn     destroyRepairStaffAtN
//  L 2019  fn     destroyRepairViolationsN
//  L 2070  struct Fix
//  L 2072  fn     findCovOFixN
//  L 2099  fn     findC2FixN
//  L 2116  fn     findRangeLowFixN
//  L 2140  fn     findRangeHighFixN
//  L 2171  fn     findC41FamFixN
//  L 2204  fn     findC3WantFixN
//  L 2234  fn     findAptFixN
//  L 2266  fn     findTargetedFixN
//  L 2291  fn     coverageShortageCostN
//  L 2299  fn     bestStaffForCoverageN
//  L 2314  fn     hf67HardRepairN
//  L 2400  fn     rouletteSelectN
//  L 2408  fn     thompsonSelectN
//  L 2422  fn     greatDelugeLevelN
//  L 2431  struct AlnsState
//  L 2474  fn     runAlnsChunk
//  L 2664  struct PolishState
//  L 2702  fn     polishAcceptN
//  L 2712  fn     runPolishChunk
//  L 2826  struct JavaLcgN
//  L 2840  struct MembraneCellN
//  L 2900  fn     readIntArray
//  L 2911  JNI    nativeAbiVersion
//  L 2917  JNI    nativeMembraneCreate
//  L 2930  JNI    nativeMembraneDestroy
//  L 2936  JNI    nativeMembraneRun
//  L 2951  JNI    nativeMembraneRead
//  L 2961  JNI    nativeAlnsCreate
//  L 2975  JNI    nativeAlnsDestroy
//  L 2981  JNI    nativeAlnsChunk
//  L 2995  JNI    nativeAlnsRead
//  L 3007  JNI    nativePolishCreate
//  L 3021  JNI    nativePolishDestroy
//  L 3027  JNI    nativePolishChunk
//  L 3040  JNI    nativePolishRead
//  L 3052  JNI    nativeLahcCreate
//  L 3065  JNI    nativeLahcDestroy
//  L 3071  JNI    nativeLahcChunk
//  L 3084  JNI    nativeLahcRead
//  L 3098  JNI    nativeSaChunk
//  L 3128  JNI    nativeCreateProblem
//  L 3358  JNI    nativeSetSoftWeights
//  L 3373  JNI    nativeDestroyProblem
//  L 3379  JNI    nativeFullEval
// ===== TOC end =====

namespace {

inline long long jround(double x) { double f = std::floor(x); return (long long)(x - f >= 0.5 ? f + 1 : f); }

struct C1r { int d1, si, d2; };
struct C2r { int si, c; };
struct C41r { int g, s, l, u; };
struct C42r { int g1, s1, g2, s2; };

// [3.318.0] c42/c42s の「同じ日に同時発生している禁止ペア」の数。Kotlin の `c42PairCount`
//   (Evaluator.kt) と同一の式。left(群g1のs1) と right(群g2のs2) が同じ集合になるのは
//   g1==g2 かつ s1==s2 のときだけで、そのとき素朴な積 n^2 は自己ペア n 件と順序重複を余分に
//   数える。異なる2人のペア数 C(n,2) が正しい。4面(checker/Evaluator/Delta/C++)で必ず同期する。
static inline long long c42PairCount(bool sameSet, long long n1, long long n2) {
    return sameSet ? n1 * (n1 - 1) / 2 : n1 * n2;
}
struct C3r { std::vector<int> seq; bool singleRun; };
struct C3wr { int wishK, prevK; };   // 希望で固定した wishK の前日に prevK を禁止（Kotlin C3w, HARD, 3.542.0）
struct GapR { int si, days; };       // シフトの間隔（Kotlin Gap / GapRule, SOFT, 3.727.109）
// 指定シフト以外の日（Kotlin FreeDay / FreeDayRule, SOFT, 3.727.146）。banned は K、wins は (開始日, 終了日, 必要日数) の並び。
struct FreeDayR { int g; std::vector<uint8_t> banned; std::vector<int> wins; };
// 全員がそろう日（Kotlin AllHands / AllHandsRule, SOFT, 3.727.156）。形は FreeDayR と同じ（banned 以外に就く日が出勤）。
struct AllHandsR { int g; std::vector<uint8_t> banned; std::vector<int> wins; };

// [#50] 採点の SOFT の重み（Kotlin ObjectiveWeights.Soft と同じ並び）。既定は今の重み、優先順位の方式は nativeSetSoftWeights で差し替える。
struct SoftW { long long c1 = 90, c2 = 4, c3 = 15, c3m = 6, c3mn = 25, c41 = 9, c42 = 9, c41s = 10, c42s = 10, covO = 10, low = 120, high = 50, apt = 4, fair = 5, weekly = 2, gap = 15, freeDay = 90, allHands = 50; };

// 公平化の偏差の表引き（fairDevFast 用）。1 人ぶんの定数と、回数 c ごとの達成率（ach と分子 num）。
struct FairMember { int x; bool pl, base, half; double scale; long long den; };
struct FairRate { double ach; long long num; };
struct FairBucket { std::vector<FairMember> m; std::vector<FairRate> rate; };   // rate は 人数×(T+2)

struct MagiProblem {
    int S = 0, T = 0, K = 0, G = 0, restIdx = 0, dow0 = 0;
    SoftW w;
    bool use2 = false;
    std::vector<int> sgrp, ssk;              // S
    std::vector<uint8_t> canDo;              // S*K
    std::vector<int> wish;                   // S*T (-1 = none)
    std::vector<int> pin;                    // S*T (-1 = none)。空＝手動固定なし（#41。採点は読まない）
    std::vector<int> need1, need2;           // K*T (-1 = none)
    std::vector<int> rangeLo, rangeHi, apt;  // S*K
    std::vector<C1r> cons1;
    std::vector<C2r> cons2;
    std::vector<C41r> cons41, cons41s;
    std::vector<C42r> cons42, cons42s;
    std::vector<C3r> cons3, cons3n, cons3m, cons3mn;
    std::vector<C3wr> cons3w;
    std::vector<GapR> consGap;
    std::vector<FreeDayR> consFreeDay;
    std::vector<AllHandsR> consAllHands;
    std::vector<uint8_t> c3wBan;             // S*T*K（cons3w が空なら空＝Kotlin Problem.c3wBan の null）。buildC3wBan で導出
    std::vector<uint8_t> extBan;             // S*T*K（拡張希望の禁止。空＝無し。採点（extWish, HARD）と盤面へ書く手の判定が読む）
    std::vector<uint8_t> capBan;             // S*T*K（日の上限 0 で置かないセル。空＝無し。盤面へ書く手の判定だけが読む＝採点は読まない）
    std::vector<std::vector<int>> bucket;    // G: 群の担当ONシフト
    std::vector<std::vector<int>> members;   // G: 群のメンバー（sgrp から導出）
    std::vector<uint8_t> bucketHas;          // G*K: 群 g がシフト k を担当できるか（fair 用）
    std::vector<std::vector<int>> staffForShift;  // K: シフト k を置ける職員（opBlockFill 用、allowed から導出）
    std::vector<std::vector<int>> allowed;        // S: 職員 i に置けるシフト（canDo かつ個人上限 0 でない。3.507.0）

    inline bool cd(int i, int k) const {
        if (i < 0 || i >= S || k < 0 || k >= K) return false;
        return canDo[(size_t)i * K + k] != 0;
    }
    // C1 を掛けるか: 担当可かつ個人上限 0 でない（休は上限 0 でも掛ける）。Kotlin Problem.c1Applies と同値（3.727.105）。
    inline bool c1On(int i, int k) const {
        if (!cd(i, k)) return false;
        const size_t idx = (size_t)i * K + k;
        return !(idx < rangeHi.size() && rangeHi[idx] == 0 && k != restIdx);
    }
    // [3.507.0] 候補生成用: 担当可かつ個人上限 0 でない（休は除外しない）。評価は cd のまま（Kotlin Problem.mayPlace と同値）。
    inline bool pl(int i, int k) const {
        if (!cd(i, k)) return false;
        const size_t idx = (size_t)i * K + k;
        if (idx < apt.size() && apt[idx] == 0 && k != restIdx) return false;   // 実効の目安 0（Kotlin Problem.placeableHas と同値）
        return !(idx < rangeHi.size() && rangeHi[idx] == 0 && k != restIdx);
    }
    // [3.542.0] セル (i,j) にシフト k を置くと「希望の前日に禁止」に当たるか（Kotlin Problem.c3wBanned と同値）。
    inline bool c3wBanned(int i, int j, int k) const {
        if (c3wBan.empty() || i < 0 || i >= S || j < 0 || j >= T || k < 0 || k >= K) return false;
        return c3wBan[((size_t)i * T + j) * K + k] != 0;
    }
    // 拡張希望の禁止だけ（Kotlin Problem.extWishBanned と同値）。採点の extWish が読む。
    inline bool extWishBanned(int i, int j, int k) const {
        if (extBan.empty() || i < 0 || i >= S || j < 0 || j >= T || k < 0 || k >= K) return false;
        return extBan[((size_t)i * T + j) * K + k] != 0;
    }
    // 日の上限 0 で置かないセルか（Kotlin Problem.dayCapBanned と同値。表は Kotlin が希望・逃げ先を見て作る）。
    inline bool capBanned(int i, int j, int k) const {
        if (capBan.empty() || i < 0 || i >= S || j < 0 || j >= T || k < 0 || k >= K) return false;
        return capBan[((size_t)i * T + j) * K + k] != 0;
    }
    // セル (i,j) に k を置く手を捨てるか（拡張希望の禁止・日の上限 0。Kotlin Problem.extBanned と同値）。旧値は問わない。
    inline bool extBanned(int i, int j, int k) const {
        return extWishBanned(i, j, k) || capBanned(i, j, k);
    }
    // 翌日が希望固定（実現可能な希望＝wishLockedN と同義）の X で、cons3w に (X→k) があれば ban。wish 確定後に呼ぶ。
    void buildC3wBan() {
        c3wBan.clear();
        if (cons3w.empty() || (int)wish.size() != S * T) return;
        c3wBan.assign((size_t)S * T * K, 0);
        for (int i = 0; i < S; i++) for (int j = 0; j + 1 < T; j++) {
            int w = wish[(size_t)i * T + j + 1];
            if (w < 0 || !cd(i, w)) continue;
            for (const auto& c : cons3w) if (c.wishK == w && c.prevK >= 0 && c.prevK < K) c3wBan[((size_t)i * T + j) * K + c.prevK] = 1;
        }
    }
    std::vector<FairBucket> fairTab;              // G*K。空＝表なし（fairDevFast は素の式を使う）
    // fairDevOfBucket と同じ式を回数 0〜T+1 について先に計算する。rangeLo/rangeHi/apt/members を変えたら作り直す。
    void buildFairTable() {
        fairTab.assign((size_t)G * K, {});
        const int C = T + 2;
        for (int g = 0; g < G; g++) for (int k = 0; k < K; k++) {
            if (!bucketHas[(size_t)g * K + k] || members[g].size() > 64) continue;
            FairBucket& b = fairTab[(size_t)g * K + k];
            b.rate.resize(members[g].size() * C);
            for (int x : members[g]) {
                const int lo = rangeLo[(size_t)x * K + k], hi = rangeHi[(size_t)x * K + k], t = apt[(size_t)x * K + k];
                const bool range = lo != INT32_MIN && hi != INT32_MAX;
                FairMember f{x, pl(x, k), range || t >= 0, range, 0.0, 1};
                if (range) { if (hi > lo) { f.scale = (hi - lo) / 2.0; f.den = (long long)hi - lo; } }
                else if (t > 0) { f.scale = (double)t; f.den = t; }
                FairRate* q = &b.rate[b.m.size() * C];
                for (int c = 0; c < C; c++) {
                    if (f.scale <= 0.0) { q[c] = {0.0, 0}; continue; }
                    if (range) {
                        const int e = c < lo ? lo : (c > hi ? hi : c);
                        q[c] = {(e - (lo + hi) / 2.0) / f.scale, 2LL * e - lo - hi};
                    } else q[c] = {(double)(c - t) / t, (long long)c - t};
                }
                b.m.push_back(f);
            }
        }
    }
    // 置けるシフト（allowed）と置ける職員（staffForShift）を bucket/rangeHi から作る。JNI 復号とホストハーネスで共用。
    void buildPlacementTables() {
        allowed.assign((size_t)S, {});
        staffForShift.assign((size_t)K, {});
        for (int i = 0; i < S; i++) {
            int g = sgrp[i];
            if (g < 0 || g >= G) continue;
            for (int k : bucket[g]) if (k >= 0 && k < K && pl(i, k)) { allowed[i].push_back(k); staffForShift[k].push_back(i); }
        }
    }
    // Problem.covUCell / covOCell と同式（per-cell OR/AND, #4b）。
    inline int covUCell(int k, int j, int got) const {
        int lo1 = need1[(size_t)k * T + j];
        int lo2 = use2 ? need2[(size_t)k * T + j] : -1;
        int u1 = lo1 >= 0 ? (lo1 - got > 0 ? lo1 - got : 0) : -1;
        int u2 = lo2 >= 0 ? (lo2 - got > 0 ? lo2 - got : 0) : -1;
        if (u1 >= 0 && u2 >= 0) return u1 < u2 ? u1 : u2;
        if (u1 >= 0) return u1;
        if (u2 >= 0) return u2;
        return 0;
    }
    inline int covOCell(int k, int j, int got) const {
        int lo1 = need1[(size_t)k * T + j];
        int lo2 = use2 ? need2[(size_t)k * T + j] : -1;
        int o1 = lo1 >= 0 ? (got - lo1 > 0 ? got - lo1 : 0) : -1;
        int o2 = lo2 >= 0 ? (got - lo2 > 0 ? got - lo2 : 0) : -1;
        if (o1 >= 0 && o2 >= 0) return o1 < o2 ? o1 : o2;
        if (o1 >= 0) return o1;
        if (o2 >= 0) return o2;
        return 0;
    }
};

// [3.409.23/監査G3] 群/日レンジ・ペア禁止の index 健全性。**ここで拒否しないと SaChunk のビット経路が
//   `grpMask[(size_t)c.g]`（負値→巨大 size_t）と `dayShiftMask[j*K + c.s]`（c.s>=K は隣日の行・j=T-1 で
//   末尾越え）を無検査で引く**。兄弟の `contribC3` は seq を [0,K) 検査してスカラーへ退避するのに、
//   c41/c42/c41s/c42s のビット経路だけ非対称だった。帰結はスコアのドリフト（番兵が status=1 で捕まえて
//   Kotlin 退化＝正しいが遅い）か SIGSEGV（番兵では捕捉不能・3.171.0 の監査#7 と同クラス）。
//   **群の上限は課さない**: buildGroupMasks が cons の参照群 id からもベクタ長を決めるので非負なら安全。
//   上限を課すと「職員数より多いスキル群」を持つ正当なデータを誤って拒否する。
//   JNI の外に置くのは、ホストの harness から直接叩けるようにするため（nativeCreateProblem は
//   MAGI_HOST_TEST では丸ごと除外されるので、中に書くとテストできない）。
static bool consIndicesValidN(const MagiProblem& p) {
    const int K = p.K;
    // [3.442.0/M4] cons1/cons2 も同じ入口で拒否する。3.409.23 は c41/c42 系だけを見ており
    //   **同じクラスの穴が cons1/cons2 に非対称に残っていた**:
    //   - `cons1.si` は `rowMask[i*K + c.si]`（SaChunk の bit 経路）・`staffForShift[c.si]`・
    //     `applyCell(i, j, c.si)` ＝ `ssn[i*K + c.si]` への**書込**の index に使われる
    //     ＝範囲外なら 3.171.0 の監査#7（sgrp）と同じヒープ破壊で、SIGSEGV は2層番兵で捕捉できない。
    //   - `cons2.si` は `findC2FixN` の `ssn[i*K + c.si]` と `cd(i, c.si)` の index。
    //   - `cons1.d1 <= 0` は bit 経路の `(1ULL << c.d1)` が**シフト量負＝UB**（d1>=64 側は 3.172.0 が
    //     別分岐で処理済み）。scalar 経路も `j <= T - d1` が T を超え、内側ループが回らないまま
    //     違反だけを数え続ける＝誤った評価になる。
    //   条件は Kotlin の `Problem` 構築（`d1>0 && si>=0 && d2>0` / `si>=0 && c>0`）と同じ意味論に揃える
    //   ＝正規経路では到達しないが、入口で一括拒否すればホットパスに分岐を足さずに閉じられる
    //   （3.409.23 と同じ理由・同じ契約＝0 返却で「native 不可 → Kotlin へ安全退化」）。
    //   cons3 系は seq を **比較にしか使わない**（`c3check` の `row[j]==first`・`rowDeficit`）ので対象外。
    //   bit 経路の `contribC3` は 3.174.0 が seq を範囲検査して scalar へ退避する。
    for (const auto& c : p.cons1)
        if (c.si < 0 || c.si >= K || c.d1 <= 0 || c.d2 <= 0) return false;
    for (const auto& c : p.cons2)
        if (c.si < 0 || c.si >= K || c.c <= 0) return false;
    for (const auto& c : p.cons3w)   // [3.542.0] prevK は c3wBan の index（Kotlin は shiftIdxOf>=0 の行だけ通す）
        if (c.wishK < 0 || c.wishK >= K || c.prevK < 0 || c.prevK >= K) return false;
    for (const auto* fam : {&p.cons41, &p.cons41s})
        for (const auto& c : *fam)
            if (c.g < 0 || c.s < 0 || c.s >= K) return false;
    for (const auto* fam : {&p.cons42, &p.cons42s})
        for (const auto& c : *fam)
            if (c.g1 < 0 || c.g2 < 0 || c.s1 < 0 || c.s1 >= K || c.s2 < 0 || c.s2 >= K) return false;
    return true;
}

// MirrorCore.weeklyDevOfBucket と同式。[3.526.0] 厳密目標(合計/7)からの偏差を7倍スケールの整数の
//   まま扱う（旧: round(平均)は合計が少ないと目標0に丸まり配置非依存の定数になる死角があった）。
inline long long weeklyDevOfBucket(const int wd[7]) {
    long long sum = 0;
    for (int w = 0; w < 7; w++) sum += wd[w];
    long long d = 0;
    for (int w = 0; w < 7; w++) d += std::llabs(7LL * wd[w] - sum);
    return d / 7;
}

// [3.541.0] 群g・シフトk の公平化(fair)偏差＝Kotlin `Problem.fairDevOfBucket`（MirrorCore.kt、達成率モード v2）と同式。
//   母集団＝pl(x,k) または回数>0。基準＝範囲(帯へクランプ・中心(lo+hi)/2・半幅(hi-lo)/2)、無ければ apt 目標 t（中心 t・幅 t）。
//   基準達成率＝幅を重みにした中央値（昇順に累積幅が総幅の半分以上に達する最初の人）。偏差＝jround(|達成率−基準|×幅)。
//   count(x) はテンプレート（contribFair の全走査・fairMarginalN の 1 手プレビューの両方から呼ぶ）。丸めは Kotlin Math.round と同じ jround。
template <typename CountFn>
inline long long fairDevOfBucket(const MagiProblem& p, int g, int k, CountFn count) {
    const auto& all = p.members[g];
    int mem[64]; int n = 0;
    for (int x : all) if (n < 64 && (p.pl(x, k) || count(x) > 0)) mem[n++] = x;
    if (n < 2) return 0;
    double ach[64], scale[64];
    long long num[64], den[64]; bool half[64];   // 達成率の分数（偏差の丸めを浮動小数の誤差なしに、Kotlin FairScratch と同じ）
    for (int idx = 0; idx < n; idx++) {
        int x = mem[idx];
        int lo = p.rangeLo[(size_t)x * p.K + k];
        int hi = p.rangeHi[(size_t)x * p.K + k];
        int c = count(x);
        if (lo != INT32_MIN && hi != INT32_MAX) {
            int e = c < lo ? lo : (c > hi ? hi : c);
            double s = hi > lo ? (hi - lo) / 2.0 : 0.0;
            scale[idx] = s; ach[idx] = s > 0.0 ? (e - (lo + hi) / 2.0) / s : 0.0;
            if (hi > lo) { num[idx] = 2LL * e - lo - hi; den[idx] = (long long)hi - lo; } else { num[idx] = 0; den[idx] = 1; }
            half[idx] = true;
        } else {
            int t = p.apt[(size_t)x * p.K + k];
            if (t < 0) {
                int sum = 0;
                for (int i2 = 0; i2 < n; i2++) sum += count(mem[i2]);
                long long tgt = jround((double)sum / n);
                long long d = 0, worst = 0;
                for (int i2 = 0; i2 < n; i2++) { const long long dx = std::llabs((long long)count(mem[i2]) - tgt); d += dx; if (dx > worst) worst = dx; }
                return d + worst;
            }
            scale[idx] = (double)t; ach[idx] = t > 0 ? (double)(c - t) / t : 0.0;
            if (t > 0) { num[idx] = (long long)c - t; den[idx] = t; } else { num[idx] = 0; den[idx] = 1; }
            half[idx] = false;
        }
    }
    double w = 0.0;
    for (int idx = 0; idx < n; idx++) w += scale[idx];
    if (w <= 0.0) return 0;
    int order[64];
    for (int idx = 0; idx < n; idx++) order[idx] = idx;
    // 昇順・同値は添字順（stable_sort と同じ並び。n は群の人数なので挿入整列で一時領域を取らない＝Kotlin と同じ手順）。
    for (int x = 1; x < n; x++) { int v = order[x]; int y = x - 1;
        while (y >= 0 && ach[order[y]] > ach[v]) { order[y + 1] = order[y]; y--; }
        order[y + 1] = v; }
    double acc = 0.0; int t = order[n - 1];
    for (int oi = 0; oi < n; oi++) { int idx = order[oi]; acc += scale[idx]; if (acc * 2 >= w) { t = idx; break; } }
    long long total = 0, worst = 0;
    for (int idx = 0; idx < n; idx++) {
        // round(|達成率−基準|×幅) を分数で（Kotlin fairDevCore と同式、3.727.107）。
        long long dx = 0;
        if (scale[idx] > 0.0) {
            const long long a = std::llabs(num[idx] * den[t] - num[t] * den[idx]);
            const long long b = half[idx] ? 2 * den[t] : den[t];
            dx = (2 * a + b) / (2 * b);
        }
        total += dx; if (dx > worst) worst = dx;
    }
    // [3.727.77] 偏差の和＋最大の偏差（Kotlin fairDevCore と同式）。
    return total + worst;
}

// fairDevOfBucket の表引き版（差分評価と修復の候補用）。値は常に同じ＝fullEvalParts は素の式のままなので、チャンク末尾の自己整合が照合する。
template <typename CountFn>
inline long long fairDevFast(const MagiProblem& p, int g, int k, CountFn count) {
    const size_t gk = (size_t)g * p.K + k;
    if (gk >= p.fairTab.size() || p.fairTab[gk].m.empty()) return fairDevOfBucket(p, g, k, count);
    const FairBucket& b = p.fairTab[gk];
    const int C = p.T + 2;
    const FairMember* mem[64]; FairRate rate[64]; int order[64];
    int n = 0;
    double w = 0.0;
    for (size_t e = 0; e < b.m.size(); e++) {
        const FairMember& f = b.m[e];
        const int c = count(f.x);
        if (!f.pl && c <= 0) continue;
        if (!f.base || c < 0 || c >= C) return fairDevOfBucket(p, g, k, count);
        mem[n] = &f; rate[n] = b.rate[e * C + c]; w += f.scale;
        int y = n - 1;
        while (y >= 0 && rate[order[y]].ach > rate[n].ach) { order[y + 1] = order[y]; y--; }
        order[y + 1] = n++;
    }
    if (n < 2 || w <= 0.0) return 0;
    double acc = 0.0; int t = order[n - 1];
    for (int oi = 0; oi < n; oi++) { acc += mem[order[oi]]->scale; if (acc * 2 >= w) { t = order[oi]; break; } }
    const long long numT = rate[t].num, denT = mem[t]->den;
    long long total = 0, worst = 0;
    for (int e = 0; e < n; e++) {
        if (mem[e]->scale <= 0.0) continue;
        const long long a = std::llabs(rate[e].num * denT - numT * mem[e]->den);
        const long long d = mem[e]->half ? 2 * denT : denT;
        if (2 * a < d) continue;   // 四捨五入で 0（割り算を省く）
        const long long dx = (2 * a + d) / (2 * d);
        total += dx; if (dx > worst) worst = dx;
    }
    return total + worst;
}

// C3Run.rowDeficit と同式（行走査で run の不足 L-r を加算）。
inline long long rowDeficit(const int* row, int T, int k, int L) {
    long long sub = 0;
    int r = 0;
    for (int j = 0; j <= T; j++) {
        bool on = j < T && row[j] == k;
        if (on) {
            r++;
        } else if (r > 0) {
            int d = L - r;
            if (d > 0) sub += d;
            r = 0;
        }
    }
    return sub;
}

// rowDeficit のビット版（Kotlin DeltaEvaluator.rowDeficitBits と同じ）: 日のビット集合 m の連（続く 1）ごとに長さ r<L なら L−r。
inline long long rowDeficitBitsN(uint64_t m, int L) {
    long long sub = 0;
    while (m != 0) {
        const int start = __builtin_ctzll(m);
        const uint64_t rest = ~(m >> start);
        const int len = rest == 0 ? 64 - start : __builtin_ctzll(rest);
        if (len < L) sub += L - len;
        const int end = start + len;
        m = end >= 64 ? 0 : (m & ~((1ULL << end) - 1ULL));
    }
    return sub;
}

// C3Run.matchAt / wantFires / coverMask と同式。推奨の並び（非forbidden 多シフト）は先頭が一致して全体が一致しない窓を数え、
//   同じ族で同じシフトから始まる並び（自分を含む）が完成した窓の中は数えない（3.727.102 / 3.727.177）。
static inline bool c3MatchAt(const int* row, int js, const std::vector<int>& seq) {
    for (size_t l = 0; l < seq.size(); l++) if (row[js + (int)l] != seq[l]) return false;
    return true;
}
static inline bool c3Covers(const C3r& q, int first) { return !q.seq.empty() && !q.singleRun && q.seq[0] == first; }
static inline bool c3WantFires(const int* row, int T, int js, int first, const std::vector<C3r>& list) {
    if (row[js] != first) return false;
    for (const auto& q : list) {
        if (!c3Covers(q, first)) continue;
        const int D = (int)q.seq.size();
        for (int l = 0; l < D; l++) { const int st = js - l; if (st >= 0 && st + D <= T && c3MatchAt(row, st, q.seq)) return false; }
    }
    return true;
}
static inline uint64_t c3CoverMask(uint64_t full, int D) {
    uint64_t covered = 0;
    for (int l = 0; l < D; l++) covered |= full << l;
    return covered;
}

// Evaluator.c3check と同式（forbidden=窓マッチ#fire / 非forbidden単一連=run-deficit）。
long long c3check(const MagiProblem& p, const int* a, const std::vector<C3r>& list, bool forbidden) {
    long long sub = 0;
    for (const auto& c : list) {
        const int D = (int)c.seq.size();
        if (D == 0) continue;
        const int first = c.seq[0];
        if (!forbidden && c.singleRun) {
            for (int i = 0; i < p.S; i++) sub += rowDeficit(a + (size_t)i * p.T, p.T, first, D);
            continue;
        }
        for (int i = 0; i < p.S; i++) {
            const int* row = a + (size_t)i * p.T;
            for (int j = 0; j <= p.T - D; j++) {
                const bool fire = forbidden ? c3MatchAt(row, j, c.seq) : c3WantFires(row, p.T, j, first, list);
                if (fire) sub += 1;
            }
        }
    }
    return sub;
}

// [3.524.0/backlog#6] fullEvalParts の breakdown 引数のスロット順。Kotlin MirrorKeys.all と
//   同じ族・同じ並びにすること（native-parity host harness がこの並びで名前付き比較する）。
static const char* const kBreakdownNames[24] = {
    "c1", "c2", "c3", "c3n", "c3m", "c3mn", "c41", "c42", "c41s", "c42s",
    "covU", "covO", "pref", "low", "high", "groupViol", "apt", "fair", "weekly", "c3w", "extWish", "gap", "freeDay", "allHands",
};
static constexpr int kBreakdownCount = 24;

// 期間の制約（Kotlin C1Cost と同式）: 窓を 1 日ずつ滑らせ、不足している窓が続くまとまりの「不足量の和」を 2 乗して足す。
struct C1Acc {
    long long run = 0, tot = 0;
    inline void add(int d) { if (d > 0) run += d; else { tot += run * run; run = 0; } }
    inline long long end() { tot += run * run; run = 0; return tot; }
};
inline long long c1CostN(const int* row, int T, int x, int d1, int d2) {
    if (d1 <= 0 || d1 > T) return 0;
    C1Acc acc;
    int z = 0;
    for (int l = 0; l < d1; l++) if (row[l] == x) z++;
    for (int j = 0; j <= T - d1; j++) {
        if (j > 0) { if (row[j - 1] == x) z--; if (row[j + d1 - 1] == x) z++; }
        acc.add(d2 - z);
    }
    return acc.end();
}

// シフトの間隔（Kotlin GapRule.deficit と同式）: かたまりの最後の日から次のかたまりの最初の日までの差が n 未満なら n − 差。
// 指定シフト以外の日（Kotlin FreeDayRule.deficit と同式）: 窓ごとに指定以外（空きセルも含む）の日が必要日数に足りない日数。
inline long long freeDayDeficitN(const int* row, int K, const FreeDayR& c) {
    long long sum = 0;
    for (size_t t = 0; t + 2 < c.wins.size(); t += 3) {
        int free = 0;
        for (int j = c.wins[t]; j <= c.wins[t + 1]; j++) { const int x = row[j]; if (x < 0 || x >= K || !c.banned[(size_t)x]) free++; }
        if (free < c.wins[t + 2]) sum += c.wins[t + 2] - free;
    }
    return sum;
}

// 全員がそろう日（Kotlin AllHandsRule.deficit と同式）: 窓ごとに、メンバー全員が banned 以外（空きは出勤でない）の日が必要日数に足りない日数。
inline long long allHandsDeficitN(const int* a, int T, int K, const std::vector<int>& members, const AllHandsR& c) {
    if (members.empty()) return 0;
    long long sum = 0;
    for (size_t t = 0; t + 2 < c.wins.size(); t += 3) {
        int ok = 0;
        for (int j = c.wins[t]; j <= c.wins[t + 1]; j++) {
            bool all = true;
            for (int i : members) { const int x = a[(size_t)i * T + j]; if (x < 0 || x >= K || c.banned[(size_t)x]) { all = false; break; } }
            if (all) ok++;
        }
        if (ok < c.wins[t + 2]) sum += c.wins[t + 2] - ok;
    }
    return sum;
}

inline long long gapDeficitN(const int* row, int T, int x, int n) {
    long long sum = 0;
    int lastEnd = -1, j = 0;
    while (j < T) {
        if (row[j] != x) { j++; continue; }
        if (lastEnd >= 0) { const int g = j - lastEnd; if (g < n) sum += n - g; }
        while (j < T && row[j] == x) j++;
        lastEnd = j - 1;
    }
    return sum;
}

// Evaluator.fullEvalParts の忠実移植。a は S*T の平坦配列。out[0]=hard1, out[1]=soft。
// [3.524.0/backlog#6] bd!=nullptr なら族別の生の違反量（重み適用前、kBreakdownNames順）も書く。
//   既存呼び出し（nullptr）の挙動・戻り値は不変。
void fullEvalParts(const MagiProblem& p, const int* a, long long out[2], long long* bd = nullptr) {
    const int S = p.S, T = p.T, K = p.K;
    long long hard1 = 0, soft = 0;
    if (bd) for (int i = 0; i < kBreakdownCount; i++) bd[i] = 0;

    // c1（canDo ガード＋不足が続くまとまりの不足量の和の 2 乗×重み90、3.727.111。重みの経緯はdocs/history/3.4xx.md）
    {
        long long raw = 0;
        for (const auto& c : p.cons1) {
            for (int i = 0; i < S; i++) {
                if (!p.c1On(i, c.si)) continue;
                raw += c1CostN(a + (size_t)i * T, T, c.si, c.d1, c.d2);
            }
        }
        soft += raw * p.w.c1; if (bd) bd[0] += raw;
    }

    // c2（canDo ガード）
    {
        long long raw = 0;
        for (const auto& c : p.cons2) {
            for (int i = 0; i < S; i++) {
                if (!p.cd(i, c.si)) continue;
                const int* row = a + (size_t)i * T;
                int z = 0;
                for (int j = 0; j < T; j++) if (row[j] == c.si) z++;
                raw += (z < c.c ? 1 : 0);
            }
        }
        soft += raw * p.w.c2; if (bd) bd[1] += raw;
    }

    // c41 / c42（通常群）
    {
        long long raw = 0;
        for (const auto& c : p.cons41) {
            for (int j = 0; j < T; j++) {
                int z = 0;
                for (int i = 0; i < S; i++) if (p.sgrp[i] == c.g && a[(size_t)i * T + j] == c.s) z++;
                raw += (z < c.l || c.u < z ? 1 : 0);
            }
        }
        soft += raw * p.w.c41; if (bd) bd[6] += raw;
    }
    {
        long long raw = 0;
        for (const auto& c : p.cons42) {
            for (int j = 0; j < T; j++) {
                long long n1 = 0, n2 = 0;
                for (int i = 0; i < S; i++) {
                    int v = a[(size_t)i * T + j];
                    if (p.sgrp[i] == c.g1 && v == c.s1) n1++;
                    if (p.sgrp[i] == c.g2 && v == c.s2) n2++;
                }
                raw += c42PairCount(c.g1 == c.g2 && c.s1 == c.s2, n1, n2);
            }
        }
        soft += raw * p.w.c42; if (bd) bd[7] += raw;
    }

    // c41s / c42s（スキル群）
    // [3.522.0] c41s/c42s 1→6。
    {
        long long raw = 0;
        for (const auto& c : p.cons41s) {
            for (int j = 0; j < T; j++) {
                int z = 0;
                for (int i = 0; i < S; i++) if (p.ssk[i] == c.g && a[(size_t)i * T + j] == c.s) z++;
                raw += (z < c.l || c.u < z ? 1 : 0);
            }
        }
        soft += raw * p.w.c41s; if (bd) bd[8] += raw;
    }
    {
        long long raw = 0;
        for (const auto& c : p.cons42s) {
            for (int j = 0; j < T; j++) {
                long long n1 = 0, n2 = 0;
                for (int i = 0; i < S; i++) {
                    int v = a[(size_t)i * T + j];
                    if (p.ssk[i] == c.g1 && v == c.s1) n1++;
                    if (p.ssk[i] == c.g2 && v == c.s2) n2++;
                }
                raw += c42PairCount(c.g1 == c.g2 && c.s1 == c.s2, n1, n2);
            }
        }
        soft += raw * p.w.c42s; if (bd) bd[9] += raw;
    }

    // c3 族（重み: c3=15 / c3n=HARD / c3m=6 / c3mn=25（2026-10-26 90→50、2026-10-30 50→25）。[3.522.0] 3/2/30→15/10/90、[3.556.0] c3m 10→6）
    { long long raw = c3check(p, a, p.cons3, false); soft += raw * p.w.c3; if (bd) bd[2] += raw; }
    { long long raw = c3check(p, a, p.cons3n, true); hard1 += raw; if (bd) bd[3] += raw; }
    { long long raw = c3check(p, a, p.cons3m, false); soft += raw * p.w.c3m; if (bd) bd[4] += raw; }
    { long long raw = c3check(p, a, p.cons3mn, true); soft += raw * p.w.c3mn; if (bd) bd[5] += raw; }

    // pref（実現可能な希望のみ）＋ [3.318.0] groupViol（担当できないシフトに就いているセル）。
    //   MirrorKeys.hard は元から4族（groupViol/c3n/covU/pref）なのに評価器だけ3族で、同じ盤面に
    //   対してチェッカーと評価器が違う hard を返していた。Kotlin Evaluator と同時に揃える。
    {
        long long rawPref = 0, rawGroupViol = 0;
        for (int i = 0; i < S; i++) {
            const int* row = a + (size_t)i * T;
            for (int j = 0; j < T; j++) {
                int w = p.wish[(size_t)i * T + j];
                if (w >= 0 && p.cd(i, w) && row[j] != w) rawPref++;
                int k = row[j];
                if (k >= 0 && k < K && !p.cd(i, k)) rawGroupViol++;
            }
        }
        hard1 += rawPref + rawGroupViol; if (bd) { bd[12] += rawPref; bd[15] += rawGroupViol; }
    }
    // [3.542.0] c3w（希望の前日に禁止, HARD）。Kotlin Evaluator と同じ静的表 c3wBan を引く。
    if (!p.c3wBan.empty()) {
        long long raw = 0;
        for (int i = 0; i < S; i++) { const int* row = a + (size_t)i * T; for (int j = 0; j < T; j++) if (p.c3wBanned(i, j, row[j])) raw++; }
        hard1 += raw; if (bd) bd[19] += raw;
    }
    // [3.653.0] extWish（拡張希望の違反, HARD）。Kotlin Evaluator と同じ静的な禁止表 extBan を引く。
    if (!p.extBan.empty()) {
        long long raw = 0;
        for (int i = 0; i < S; i++) { const int* row = a + (size_t)i * T; for (int j = 0; j < T; j++) if (p.extWishBanned(i, j, row[j])) raw++; }
        hard1 += raw; if (bd) bd[20] += raw;
    }
    // シフトの間隔（SOFT）。Kotlin Evaluator と同じく c1On（担当でき個人上限が 0 でない）の職員だけ。
    if (!p.consGap.empty()) {
        long long raw = 0;
        for (const auto& c : p.consGap) for (int i = 0; i < S; i++) if (p.c1On(i, c.si)) raw += gapDeficitN(a + (size_t)i * T, T, c.si, c.days);
        soft += raw * p.w.gap; if (bd) bd[21] += raw;
    }
    // 指定シフト以外の日（SOFT）。グループの全員。
    if (!p.consFreeDay.empty()) {
        long long raw = 0;
        for (const auto& c : p.consFreeDay) for (int i : p.members[(size_t)c.g]) raw += freeDayDeficitN(a + (size_t)i * T, K, c);
        soft += raw * p.w.freeDay; if (bd) bd[22] += raw;
    }
    // 全員がそろう日（SOFT）。グループの全員を日ごとに見る。
    if (!p.consAllHands.empty()) {
        long long raw = 0;
        for (const auto& c : p.consAllHands) raw += allHandsDeficitN(a, T, K, p.members[(size_t)c.g], c);
        soft += raw * p.w.allHands; if (bd) bd[23] += raw;
    }

    // 回数行列 ssn（range/apt/fair が共有）
    std::vector<int> ssn((size_t)S * K, 0);
    for (int i = 0; i < S; i++) {
        const int* row = a + (size_t)i * T;
        for (int j = 0; j < T; j++) {
            int k = row[j];
            if (k >= 0 && k < K) ssn[(size_t)i * K + k]++;
        }
    }

    // range low(120)/high(50) ＋ apt（L1偏差×4）。[3.522.0] low 90→120, apt 1→4。2026-10-30 high 25→50。
    {
        long long rawLow = 0, rawHigh = 0, rawApt = 0;
        for (int i = 0; i < S; i++) {
            for (int k = 0; k < K; k++) {
                int lo = p.rangeLo[(size_t)i * K + k];
                int hi = p.rangeHi[(size_t)i * K + k];
                int n = ssn[(size_t)i * K + k];
                if (lo != INT32_MIN && lo != 0 && n < lo && p.cd(i, k)) rawLow += (long long)(lo - n);
                if (hi != INT32_MAX && n > hi) rawHigh += (long long)(n - hi);
                int t = p.apt[(size_t)i * K + k];
                if (t >= 0) rawApt += std::llabs((long long)n - t);
            }
        }
        soft += rawLow * p.w.low + rawHigh * p.w.high + rawApt * p.w.apt;
        if (bd) { bd[13] += rawLow; bd[14] += rawHigh; bd[16] += rawApt; }
    }

    // [3.538.0] fair（群×担当ONシフト、`fairDevOfBucket`＝達成率モード or 従来のround(平均)方式）。[3.522.0] 重み1→2、[3.647.0] 2→5。
    {
        long long raw = 0;
        for (int g = 0; g < p.G; g++) {
            if (p.members[g].size() < 2) continue;
            for (int k : p.bucket[g]) raw += fairDevOfBucket(p, g, k, [&](int x) { return ssn[(size_t)x * K + k]; });
        }
        soft += raw * p.w.fair; if (bd) bd[17] += raw;
    }

    // weekly（職員×シフト×曜日、round(そのシフトの回数/7) からの L1 偏差）。[3.522.0] 重み1→2。
    // [3.345.0] 休を通常のシフト種として扱う＝勤務/休の二値でなくシフト別に均す（Kotlin と同式）。
    {
        long long raw = 0;
        std::vector<int> wdk((size_t)K * 7, 0);
        for (int i = 0; i < S; i++) {
            std::fill(wdk.begin(), wdk.end(), 0);
            const int* row = a + (size_t)i * T;
            for (int j = 0; j < T; j++) {
                int k = row[j];
                if (k >= 0 && k < K) wdk[(size_t)k * 7 + (p.dow0 + j) % 7]++;
            }
            for (int k = 0; k < K; k++) raw += weeklyDevOfBucket(&wdk[(size_t)k * 7]);
        }
        soft += raw * p.w.weekly; if (bd) bd[18] += raw;
    }

    // 被覆（covU=HARD / covO=SOFT, per-cell OR/AND）
    {
        long long covU = 0, rawCovO = 0;
        // Kotlin は j→k→i の三重ループだが、dsn[k] を日ごとに1回で数える（結果は同一・O(T*(S+K))）。
        std::vector<int> dsn(K, 0);
        for (int j = 0; j < T; j++) {
            for (int k = 0; k < K; k++) dsn[k] = 0;
            for (int i = 0; i < S; i++) {
                int k = a[(size_t)i * T + j];
                if (k >= 0 && k < K) dsn[k]++;
            }
            for (int k = 0; k < K; k++) {
                covU += p.covUCell(k, j, dsn[k]);
                // [3.522.0] covO 重み5→10。MirrorKeys.weights["covO"]・Evaluator.kt と同時に変更。
                rawCovO += p.covOCell(k, j, dsn[k]);
            }
        }
        hard1 += covU; soft += rawCovO * p.w.covO; if (bd) { bd[10] += covU; bd[11] += rawCovO; }
    }

    out[0] = hard1;
    out[1] = soft;
}

// [3.428.0/#93+#99] 辞書式パック score = hard * SCORE_HARD_UNIT + soft の HARD 桁単位。
//   Kotlin の `Evaluator.SCORE_HARD_UNIT` と**必ず同じ値**でなければならない（片方だけ変えると、
//   hard と soft の分解・SA の HARD ゲート・LAHC・GLS の比較が静かに壊れる）。旧: この値と
//   受理ゲートの `2 * SCORE_HARD_UNIT` が **12箇所以上に直書き**されていて、Kotlin 側だけ定数参照
//   （3.213.1 で 4 箇所を揃えたときに C++ は数値のまま残った）＝将来の変更で片側が取り残される。
static const long long SCORE_HARD_UNIT = 1000000000LL;
// 受理の早期ゲート。hard が1つでも動くと差分は必ず SCORE_HARD_UNIT 桁になるので、
// これを超える悪化はどの温度でも実質受理されない（Kotlin の acceptWorseScore/glsAccept と同式）。
static const long long ACCEPT_REJECT_DELTA = 2 * SCORE_HARD_UNIT;

inline long long fullEvalCombined(const MagiProblem& p, const int* a) {
    long long v[2];
    fullEvalParts(p, a, v);
    return v[0] * SCORE_HARD_UNIT + v[1];
}

// ============ [Stage3] SA チャンク: 差分評価つき冷却ラダーを C++ 内で完走 ============
// 設計: 1チャンク=1冷却ラダー（t0→tf, 温度毎 chain 反復 ≒ 数千反復・数ms）。
// スコアは「変更セルの影響スライスを before/after 再計算」する差分方式で維持し、
// チャンク末尾に fullEval と照合（自己整合検査）。不一致は status!=0 で Kotlin 側が破棄する。
// 乱数は mt19937_64（Kotlin と経路一致は狙わない。パリティはスコアと盤面で取る）。
struct SaChunk {
    const MagiProblem& p;
    const int S, T, K;
    // [レビュー#1 3.213.0] 辞書式パックの HARD 桁単位。[3.428.0] 直書きをやめ単一の定数から引く。
    const long long M = SCORE_HARD_UNIT;
    std::vector<int> a;    // S*T
    std::vector<int> ssn;  // S*K
    std::vector<int> dsn;  // T*K
    std::vector<int> wd;   // S*K*7 [3.345.0] 職員×シフト×曜日（休も1シフト）
    // [ビット化] c1窓 / c41-c42 の O(1) 評価用マスク（S,T<=64 のとき有効）。効果は deltaApply の contrib* 経由。
    //   fullEvalParts はスカラーのまま＝自己整合(status)がビット化 delta をチャンク毎に照合する基準。
    bool useBits;
    std::vector<uint64_t> rowMask;       // S*K : bit=日（staff i がシフト k を担当する日集合）
    std::vector<uint64_t> dayShiftMask;  // T*K : bit=職員（日 j にシフト k の職員集合）
    std::vector<uint64_t> grpMask;       // sgrp群id -> 職員bit集合（静的）
    std::vector<uint64_t> sskMask;       // skill群id -> 職員bit集合（静的）
    long long score = 0;   // hard*M(=1e9)+soft（combined）
    std::mt19937_64 rng;
    // deltaApply が旧/新シフトを含む規則だけを測るための索引（盤面非依存）。byK[k]＝k を参照する規則の添字、has[e*K+k]＝規則 e が k を参照するか。
    //   参照しない規則は (i,j) の old→nw 書換えで寄与が変わらない＝差分 0 なので、測らなくてもスコアは同じ。
    struct ShiftIndex { std::vector<std::vector<int>> byK; std::vector<uint8_t> has; };
    ShiftIndex ix3[4], ix1, ix41, ix42, ix41s, ix42s, ixGap, ixFree, ixAll;
    std::vector<std::vector<int>> c3Cov[4];   // 推奨の並びの規則ごと、同じシフトで始まる並びの添字（自分を含む。C3Run.coverRules）
    std::vector<uint8_t> c3SeqOk[4];   // 規則の並びが全部 [0,K) か（ビット経路の可否。盤面非依存なので 1 回だけ数える）
    // 規則ごとの現在の寄与（resetBoard が全件、deltaApply が書き換えた行・日の該当規則を更新）。変更前の値を測り直さないため。
    std::vector<long long> c1Cur, c3Cur[4], gapCur, freeCur;    // S*件数（職員 i・規則 e）
    std::vector<long long> allCur;   // 件数: 全員がそろう日の規則ごとの寄与（グループで決まる）
    std::vector<long long> d41Cur, d42Cur, d41sCur, d42sCur;  // T*件数（日 j・規則 e）
    std::vector<long long> fairCur;   // G*K: contribFair の現在値
    // 手 1 つぶんの取り消し記録（trail）。[beginMove] から [deltaApply] が書き換えた表の値と盤面のセルを覚え、
    //   [rollbackMove] は覚えた元の値を書き戻すだけで戻す（旧: 逆向きの deltaApply で全部測り直していた＝採らない手が 2 倍の計算）。
    //   表の値は盤面の関数なので、書き戻した状態は測り直した状態と同じ。
    std::vector<std::pair<long long*, long long>> trail;
    std::vector<std::array<int, 3>> cellTrail;
    long long scoreMark = 0;
    bool trailing = false;
    inline void remember(long long& slot) { if (trailing) trail.emplace_back(&slot, slot); }
    void beginMove() { trail.clear(); cellTrail.clear(); scoreMark = score; trailing = true; }
    void commitMove() { trailing = false; }
    void rollbackMove() {
        trailing = false;
        for (size_t x = trail.size(); x-- > 0;) *trail[x].first = trail[x].second;
        for (size_t x = cellTrail.size(); x-- > 0;) setCellRaw(cellTrail[x][0], cellTrail[x][1], cellTrail[x][2]);
        score = scoreMark;
        trail.clear(); cellTrail.clear();
    }

    SaChunk(const MagiProblem& prob, const int* cur, uint64_t seed)
        : p(prob), S(prob.S), T(prob.T), K(prob.K),
          useBits(prob.S <= 64 && prob.T <= 64), rng(seed) {
        if (useBits) buildGroupMasks();
        buildShiftIndexes();
        resetBoard(cur);
    }

    void indexAdd(ShiftIndex& x, int e, int k) const {
        if (k < 0 || k >= K) return;
        uint8_t& h = x.has[(size_t)e * K + k];
        if (!h) { h = 1; x.byK[k].push_back(e); }
    }
    void indexInit(ShiftIndex& x, size_t n) const { x.byK.assign((size_t)K, {}); x.has.assign(n * K, 0); }
    void buildShiftIndexes() {
        const std::vector<C3r>* fams[4] = {&p.cons3, &p.cons3n, &p.cons3m, &p.cons3mn};
        for (int f = 0; f < 4; f++) {
            indexInit(ix3[f], fams[f]->size());
            c3SeqOk[f].assign(fams[f]->size(), 1);
            c3Cov[f].assign(fams[f]->size(), {});
            for (size_t e = 0; e < fams[f]->size(); e++) {
                const C3r& c = (*fams[f])[e];
                auto add = [&](const C3r& q) { for (int v : q.seq) { indexAdd(ix3[f], (int)e, v); if (v < 0 || v >= K) c3SeqOk[f][e] = 0; } };
                add(c);
                // 推奨の並びの件数は、同じシフトで始まる別の並びが完成したかにもよる＝その並びのシフトでも引く。
                if (!c3Forbidden(f) && !c.seq.empty() && !c.singleRun)
                    for (size_t q = 0; q < fams[f]->size(); q++) if (c3Covers((*fams[f])[q], c.seq[0])) { c3Cov[f][e].push_back((int)q); add((*fams[f])[q]); }
            }
        }
        indexInit(ix1, p.cons1.size());
        for (size_t e = 0; e < p.cons1.size(); e++) indexAdd(ix1, (int)e, p.cons1[e].si);
        indexInit(ixGap, p.consGap.size());
        for (size_t e = 0; e < p.consGap.size(); e++) indexAdd(ixGap, (int)e, p.consGap[e].si);
        // 指定シフト以外の日は指定シフトのどれかに出入りする手だけで変わる＝指定シフトごとに索引する。
        indexInit(ixFree, p.consFreeDay.size());
        for (size_t e = 0; e < p.consFreeDay.size(); e++) for (int k = 0; k < K; k++) if (p.consFreeDay[e].banned[(size_t)k]) indexAdd(ixFree, (int)e, k);
        indexInit(ixAll, p.consAllHands.size());
        for (size_t e = 0; e < p.consAllHands.size(); e++) for (int k = 0; k < K; k++) if (p.consAllHands[e].banned[(size_t)k]) indexAdd(ixAll, (int)e, k);
        indexInit(ix41, p.cons41.size());
        for (size_t e = 0; e < p.cons41.size(); e++) indexAdd(ix41, (int)e, p.cons41[e].s);
        indexInit(ix41s, p.cons41s.size());
        for (size_t e = 0; e < p.cons41s.size(); e++) indexAdd(ix41s, (int)e, p.cons41s[e].s);
        indexInit(ix42, p.cons42.size());
        for (size_t e = 0; e < p.cons42.size(); e++) { indexAdd(ix42, (int)e, p.cons42[e].s1); indexAdd(ix42, (int)e, p.cons42[e].s2); }
        indexInit(ix42s, p.cons42s.size());
        for (size_t e = 0; e < p.cons42s.size(); e++) { indexAdd(ix42s, (int)e, p.cons42s[e].s1); indexAdd(ix42s, (int)e, p.cons42s[e].s2); }
    }
    // old または nw を参照する規則の寄与の和（old != nw、どちらも [0,K)）。
    template <typename F> long long sumTouched(const ShiftIndex& x, int old, int nw, F f) const {
        long long v = 0;
        for (int e : x.byK[(size_t)old]) v += f(e);
        for (int e : x.byK[(size_t)nw]) if (!x.has[(size_t)e * K + old]) v += f(e);
        return v;
    }

    // 群→職員bit集合（静的・盤面非依存）。制約が参照する群idまで被覆してサイズ確保。
    void buildGroupMasks() {
        int maxG = p.G - 1, maxGs = 0;
        for (int i = 0; i < S; i++) { if (p.sgrp[i] > maxG) maxG = p.sgrp[i]; if (p.ssk[i] > maxGs) maxGs = p.ssk[i]; }
        for (const auto& c : p.cons41) if (c.g > maxG) maxG = c.g;
        for (const auto& c : p.cons42) { if (c.g1 > maxG) maxG = c.g1; if (c.g2 > maxG) maxG = c.g2; }
        for (const auto& c : p.cons41s) if (c.g > maxGs) maxGs = c.g;
        for (const auto& c : p.cons42s) { if (c.g1 > maxGs) maxGs = c.g1; if (c.g2 > maxGs) maxGs = c.g2; }
        grpMask.assign((size_t)(maxG < 0 ? 0 : maxG) + 1, 0ULL);
        sskMask.assign((size_t)(maxGs < 0 ? 0 : maxGs) + 1, 0ULL);
        for (int i = 0; i < S; i++) {
            if (p.sgrp[i] >= 0 && p.sgrp[i] < (int)grpMask.size()) grpMask[(size_t)p.sgrp[i]] |= (1ULL << i);
            if (p.ssk[i]  >= 0 && p.ssk[i]  < (int)sskMask.size()) sskMask[(size_t)p.ssk[i]]  |= (1ULL << i);
        }
    }

    // 盤面を差し替えて counts(ssn/dsn/wd)と score を再初期化（rng 系列は継続）。restart 境界用。
    void resetBoard(const int* cur) {
        a.assign(cur, cur + (size_t)S * T);
        ssn.assign((size_t)S * K, 0);
        dsn.assign((size_t)T * K, 0);
        wd.assign((size_t)S * K * 7, 0);
        if (useBits) { rowMask.assign((size_t)S * K, 0ULL); dayShiftMask.assign((size_t)T * K, 0ULL); }
        for (int i = 0; i < S; i++) {
            for (int j = 0; j < T; j++) {
                int k = a[(size_t)i * T + j];
                if (k >= 0 && k < K) { ssn[(size_t)i * K + k]++; dsn[(size_t)j * K + k]++;
                    if (useBits) { rowMask[(size_t)i * K + k] |= (1ULL << j); dayShiftMask[(size_t)j * K + k] |= (1ULL << i); } }
                if (k >= 0 && k < K) wd[((size_t)i * K + k) * 7 + (p.dow0 + j) % 7]++;
            }
        }
        fairCur.assign((size_t)p.G * K, 0);
        for (int g = 0; g < p.G; g++) for (int k = 0; k < K; k++) fairCur[(size_t)g * K + k] = contribFair(g, k);
        c1Cur.assign((size_t)S * p.cons1.size(), 0);
        gapCur.assign((size_t)S * p.consGap.size(), 0);
        freeCur.assign((size_t)S * p.consFreeDay.size(), 0);
        allCur.assign(p.consAllHands.size(), 0);
        for (int f = 0; f < 4; f++) c3Cur[f].assign((size_t)S * c3Fam(f).size(), 0);
        d41Cur.assign((size_t)T * p.cons41.size(), 0); d42Cur.assign((size_t)T * p.cons42.size(), 0);
        d41sCur.assign((size_t)T * p.cons41s.size(), 0); d42sCur.assign((size_t)T * p.cons42s.size(), 0);
        for (int i = 0; i < S; i++) rowContrib(i, -1, -1, true);
        for (int j = 0; j < T; j++) dayContrib(j, -1, -1, true);
        score = fullEvalCombined(p, a.data());
    }
    const std::vector<C3r>& c3Fam(int f) const { return f == 0 ? p.cons3 : f == 1 ? p.cons3n : f == 2 ? p.cons3m : p.cons3mn; }
    bool c3Forbidden(int f) const { return f == 1 || f == 3; }
    long long c3Weight(int f) const { return f == 0 ? p.w.c3 : f == 1 ? (long long)M : f == 2 ? p.w.c3m : p.w.c3mn; }
    // 行 i（c1・c3 族）／日 j（群規則）の規則の寄与。old<0 は全規則、そうでなければ old か nw を参照する規則だけ。
    //   fresh=false は表の値の和（変更前）、true は測り直して表へ書く（変更後）。
    template <typename F> long long visit(const ShiftIndex& x, size_t n, int old, int nw, F f) const {
        long long v = 0;
        if (old < 0) { for (size_t e = 0; e < n; e++) v += f((int)e); return v; }
        return sumTouched(x, old, nw, f);
    }
    long long rowContrib(int i, int old, int nw, bool fresh) {
        const size_t n1 = p.cons1.size();
        long long v = visit(ix1, n1, old, nw, [&](int e) {
            long long& c = c1Cur[(size_t)i * n1 + e];
            if (fresh) { remember(c); c = contribC1(i, p.cons1[(size_t)e]); }
            return c; });
        const size_t nGap = p.consGap.size();
        v += visit(ixGap, nGap, old, nw, [&](int e) {
            long long& c = gapCur[(size_t)i * nGap + e];
            if (fresh) { remember(c); const auto& g = p.consGap[(size_t)e];
                c = p.c1On(i, g.si) ? gapDeficitN(a.data() + (size_t)i * T, T, g.si, g.days) * p.w.gap : 0; }
            return c; });
        const size_t nFree = p.consFreeDay.size();
        v += visit(ixFree, nFree, old, nw, [&](int e) {
            long long& c = freeCur[(size_t)i * nFree + e];
            if (fresh) { remember(c); const auto& r = p.consFreeDay[(size_t)e];
                c = p.sgrp[(size_t)i] == r.g ? freeDayDeficitN(a.data() + (size_t)i * T, K, r) * p.w.freeDay : 0; }
            return c; });
        // 全員がそろう日は規則ごとの値（グループで決まる）。そのグループの職員の手のときだけ測り直す。
        const size_t nAll = p.consAllHands.size();
        v += visit(ixAll, nAll, old, nw, [&](int e) {
            long long& c = allCur[(size_t)e];
            const auto& r = p.consAllHands[(size_t)e];
            if (fresh && p.sgrp[(size_t)i] == r.g) { remember(c); c = allHandsDeficitN(a.data(), T, K, p.members[(size_t)r.g], r) * p.w.allHands; }
            return c; });
        for (int f = 0; f < 4; f++) {
            const auto& list = c3Fam(f); const size_t n = list.size();
            const bool fb = c3Forbidden(f); const long long w = c3Weight(f);
            auto& cache = c3Cur[f];
            v += visit(ix3[f], n, old, nw, [&](int e) {
                long long& c = cache[(size_t)i * n + e];
                if (fresh) { remember(c); c = contribC3(i, f, (size_t)e, fb, w); }
                return c; });
        }
        return v;
    }
    long long dayContrib(int j, int old, int nw, bool fresh) {
        auto fam41 = [&](const ShiftIndex& x, const std::vector<C41r>& list, std::vector<long long>& cache, bool skill) {
            const size_t n = list.size();
            return visit(x, n, old, nw, [&](int e) {
                long long& c = cache[(size_t)j * n + e];
                if (fresh) { remember(c); c = contribC41(j, list[(size_t)e], skill); }
                return c; });
        };
        auto fam42 = [&](const ShiftIndex& x, const std::vector<C42r>& list, std::vector<long long>& cache, bool skill) {
            const size_t n = list.size();
            return visit(x, n, old, nw, [&](int e) {
                long long& c = cache[(size_t)j * n + e];
                if (fresh) { remember(c); c = contribC42(j, list[(size_t)e], skill); }
                return c; });
        };
        return fam41(ix41, p.cons41, d41Cur, false) + fam42(ix42, p.cons42, d42Cur, false)
             + fam41(ix41s, p.cons41s, d41sCur, true) + fam42(ix42s, p.cons42s, d42sCur, true);
    }
    long long fairCached(int g, int k) const {
        return (g < 0 || g >= p.G || k < 0 || k >= K) ? 0 : fairCur[(size_t)g * K + k];
    }

    inline int nextInt(int bound) { return (int)(rng() % (uint64_t)bound); }
    inline double nextDouble() { return (double)(rng() >> 11) * 0x1.0p-53; }

    // ---- 影響スライスの寄与（combined: HARD族は ×1e6）----
    // [3.522.0] c1 重み30→50・c3mn重み30→90、2026-10-26 c1 50→90・c3mn 90→50。経緯はdocs/history/3.4xx.md。
    long long contribC1(int i, const C1r& c) const {
        if (!p.c1On(i, c.si)) return 0;
        if (useBits) {
            uint64_t rm = rowMask[(size_t)i * K + c.si];
            uint64_t wmask = (c.d1 >= 64) ? ~0ULL : ((1ULL << c.d1) - 1ULL);
            C1Acc acc;
            for (int j = 0; j <= T - c.d1; j++) acc.add(c.d2 - __builtin_popcountll((rm >> j) & wmask));
            return acc.end() * p.w.c1;
        }
        return c1CostN(a.data() + (size_t)i * T, T, c.si, c.d1, c.d2) * p.w.c1;
    }
    long long contribC2Row(int i) const {  // [3.522.0] c2 1→4
        long long v = 0;
        for (const auto& c : p.cons2) {
            if (!p.cd(i, c.si)) continue;
            long long z = ssn[(size_t)i * K + c.si];
            v += ((z < c.c ? 1 : 0)) * p.w.c2;
        }
        return v;
    }
    long long contribC3(int i, int f, size_t e, bool forbidden, long long w) const {
        const std::vector<C3r>& list = c3Fam(f);
        const C3r& c = list[e];
        const bool seqOk = c3SeqOk[f][e] != 0;
        long long v = 0;
        const int* row = a.data() + (size_t)i * T;
        const int D = (int)c.seq.size();
        if (D == 0) return 0;
        const int first = c.seq[0];
        // 非forbidden単一シフト連は run-deficit（連の長さ。ビット経路は連を ctz で数える＝rowDeficitBitsN）。
        if (!forbidden && c.singleRun) {
            if (useBits && seqOk) return rowDeficitBitsN(rowMask[(size_t)i * K + first], D) * w;
            return rowDeficit(row, T, first, D) * w;
        }
        // [ビット化] 窓マッチ（forbidden 完全一致 / 非forbidden 多シフト部分不一致）を popcount で。
        //   rowMask[i*K+k]=職員 i がシフト k を持つ日ビット集合（deltaApply が維持済＝新規マスク不要）。
        //   (rowMask[seq[l]] >> l) の bit j = (row[j+l]==seq[l])。AND で「窓開始 j に完全一致」の集合を得る。
        //   forbidden: fire=完全一致数（z==D-1）。非forbidden多シフト: fire=先頭が一致し c3CoverMask（完成した窓の中）に入らない日。
        //   マスク索引の安全のため seq が全て [0,K) のときのみ（範囲外は理論上到達不能だが scalar へ退避）。
        if (useBits && D <= T) {
            if (seqOk) {
                auto fullMask = [&](const std::vector<int>& q) {
                    uint64_t full = rowMask[(size_t)i * K + q[0]];
                    for (size_t l = 1; l < q.size(); l++) full &= (rowMask[(size_t)i * K + q[l]] >> l);
                    return full;
                };
                uint64_t range = (T - D + 1 >= 64) ? ~0ULL : ((1ULL << (T - D + 1)) - 1ULL);
                if (forbidden) return (long long)__builtin_popcountll(fullMask(c.seq) & range) * w;
                uint64_t covered = 0;
                for (int q : c3Cov[f][e]) covered |= c3CoverMask(fullMask(list[(size_t)q].seq), (int)list[(size_t)q].seq.size());
                return (long long)__builtin_popcountll(rowMask[(size_t)i * K + first] & ~covered & range) * w;
            }
        }
        for (int j = 0; j <= T - D; j++) {
            const bool fire = forbidden ? c3MatchAt(row, j, c.seq) : c3WantFires(row, T, j, first, list);
            if (fire) v += w;
        }
        return v;
    }
    // [3.318.0] このセルの HARD 寄与＝pref（実現可能な希望の未充足）＋ groupViol（担当できないシフト）。
    //   どちらもセル単位なので deltaApply の before/after で呼べば差分は自動的に正しい。
    //   旧名 contribPrefCell（pref だけ）から改名。
    long long contribCellHard(int i, int j) const {
        long long v = 0;
        int cur = a[(size_t)i * T + j];
        int w = p.wish[(size_t)i * T + j];
        if (w >= 0 && p.cd(i, w) && cur != w) v += (long long)M;
        if (cur >= 0 && cur < K && !p.cd(i, cur)) v += (long long)M;
        if (p.c3wBanned(i, j, cur)) v += (long long)M;   // [3.542.0] c3w もセル単位の HARD
        if (p.extWishBanned(i, j, cur)) v += (long long)M;   // [3.653.0] extWish も同じ
        return v;
    }
    long long contribRangeApt(int i, int k) const {
        // [実データ対応] k=-1(未割当セル=normalizeSchedule の正規化結果)や範囲外は寄与0。
        //   contribCov/contribFair と同じガード（旧: 無ガードで rangeLo[i*K-1] 等の範囲外読み）。
        if (k < 0 || k >= K) return 0;
        long long v = 0;
        int lo = p.rangeLo[(size_t)i * K + k];
        int hi = p.rangeHi[(size_t)i * K + k];
        int n = ssn[(size_t)i * K + k];
        if (lo != INT32_MIN && lo != 0 && n < lo && p.cd(i, k)) v += (long long)(lo - n) * p.w.low;
        if (hi != INT32_MAX && n > hi) v += (long long)(n - hi) * p.w.high;
        int t = p.apt[(size_t)i * K + k];
        if (t >= 0) v += std::llabs((long long)n - t) * p.w.apt;
        return v;
    }
    long long contribFair(int g, int k) const {  // [3.538.0] fairDevOfBucket＝達成率モード or 従来方式
        if (g < 0 || g >= p.G || k < 0 || k >= K) return 0;
        if (!p.bucketHas[(size_t)g * K + k]) return 0;
        if (p.members[g].size() < 2) return 0;
        return fairDevFast(p, g, k, [&](int x) { return ssn[(size_t)x * K + k]; }) * p.w.fair;
    }
    // [3.345.0] weekly は職員×シフト。deltaApply では old/nw の2バケットだけが動くので
    //   contribRangeApt/contribFair と同じく (i,old)+(i,nw) の形で before/after を取る。
    long long contribWeeklyK(int i, int k) const {  // [3.522.0] weekly 1→2
        if (k < 0 || k >= K) return 0;
        return weeklyDevOfBucket(&wd[((size_t)i * K + k) * 7]) * p.w.weekly;
    }
    // 群/日レンジ（skill=false: c41・sgrp、true: c41s・ssk）の日 j の寄与。
    long long contribC41(int j, const C41r& c, bool skill) const {
        int z = 0;
        if (useBits) {
            z = __builtin_popcountll(dayShiftMask[(size_t)j * K + c.s] & (skill ? sskMask : grpMask)[(size_t)c.g]);
        } else {
            const std::vector<int>& grp = skill ? p.ssk : p.sgrp;
            for (int i = 0; i < S; i++) if (grp[i] == c.g && a[(size_t)i * T + j] == c.s) z++;
        }
        return ((z < c.l || c.u < z ? 1 : 0)) * (skill ? p.w.c41s : p.w.c41);
    }
    // 群ペア禁止（skill=false: c42、true: c42s）の日 j の寄与。
    long long contribC42(int j, const C42r& c, bool skill) const {
        long long n1 = 0, n2 = 0;
        if (useBits) {
            const std::vector<uint64_t>& gm = skill ? sskMask : grpMask;
            const uint64_t* dm = &dayShiftMask[(size_t)j * K];
            n1 = __builtin_popcountll(dm[c.s1] & gm[(size_t)c.g1]);
            n2 = __builtin_popcountll(dm[c.s2] & gm[(size_t)c.g2]);
        } else {
            const std::vector<int>& grp = skill ? p.ssk : p.sgrp;
            for (int i = 0; i < S; i++) {
                int x = a[(size_t)i * T + j];
                if (grp[i] == c.g1 && x == c.s1) n1++;
                if (grp[i] == c.g2 && x == c.s2) n2++;
            }
        }
        return c42PairCount(c.g1 == c.g2 && c.s1 == c.s2, n1, n2) * (skill ? p.w.c42s : p.w.c42);
    }
    long long contribCov(int k, int j) const {
        if (k < 0 || k >= K) return 0;
        int got = dsn[(size_t)j * K + k];
        // [3.522.0] covO 重み5→10（fullEval と同時に変更）。
        return (long long)p.covUCell(k, j, got) * M + (long long)p.covOCell(k, j, got) * p.w.covO;
    }

    // セルの値と回数・ビット・曜日の数だけを書き換える（点数と規則の表は触らない）。deltaApply と rollbackMove が共有する。
    void setCellRaw(int i, int j, int nw) {
        const int old = a[(size_t)i * T + j];
        const bool oldIn = old >= 0 && old < K, newIn = nw >= 0 && nw < K;
        a[(size_t)i * T + j] = nw;
        if (oldIn) { ssn[(size_t)i * K + old]--; dsn[(size_t)j * K + old]--; }
        if (newIn) { ssn[(size_t)i * K + nw]++; dsn[(size_t)j * K + nw]++; }
        if (useBits) {
            uint64_t jb = 1ULL << j, ib = 1ULL << i;
            if (oldIn) { rowMask[(size_t)i * K + old] &= ~jb; dayShiftMask[(size_t)j * K + old] &= ~ib; }
            if (newIn) { rowMask[(size_t)i * K + nw] |= jb;  dayShiftMask[(size_t)j * K + nw] |= ib; }
        }
        // [3.345.0] weekly はシフト別＝old と nw の2バケットが動く（範囲外は該当側を触らない）。
        const size_t b = (size_t)(p.dow0 + j) % 7;
        if (oldIn) wd[((size_t)i * K + old) * 7 + b]--;
        if (newIn) wd[((size_t)i * K + nw) * 7 + b]++;
    }

    // セル(i,j)を nw へ差分適用（影響スライスの before/after 再計算で score を維持）。
    // [実データ対応・重要] 盤面には -1（未割当）が正当に現れる: normalizeSchedule（MirrorCore）は
    //   範囲外セルを -1 に写像し、その盤面が各ネイティブランナー（SA/LAHC/ALNS/Polish は全て本構造体を
    //   共有）へ flatten されて届く。さらに undo バッファのリバートは旧値=-1 をそのまま復元する。
    //   旧実装は old/nw を無条件に ssn/dsn/rowMask/dayShiftMask へ索引し（-1 で範囲外書込＝カウント/
    //   ヒープ破壊。ホスト再現で free(): invalid pointer を確認）、wd の work 判定にも範囲ガードが
    //   無かった（Kotlin DeltaEvaluator は 3.92.0/3.95.1 で同一クラスをハードニング済み＝C++ ミラーの
    //   直し漏れ）。score がドリフトしチャンク末尾の自己整合で status=1 → 番兵発火 → Kotlin 退化
    //   （実機ログ「NativeBridge: SAチャンク整合性NG status=1」の根本原因）。resetBoard/fullEvalParts
    //   と同じ range ガードで対称化する。
    void deltaApply(int i, int j, int nw) {
        int old = a[(size_t)i * T + j];
        if (old == nw) return;
        const bool oldIn = old >= 0 && old < K;
        const bool newIn = nw >= 0 && nw < K;
        int g = p.sgrp[i];
        // 旧/新とも [0,K) なら、どちらかを参照する規則だけを測る（-1 を含む書換えは行・日の全規則を測る）。
        const int lo = (oldIn && newIn) ? old : -1;
        long long before = rowContrib(i, lo, nw, false) + dayContrib(j, lo, nw, false)
            + contribC2Row(i)
            + contribCellHard(i, j)
            + contribRangeApt(i, old) + contribRangeApt(i, nw)
            + fairCached(g, old) + fairCached(g, nw)
            + contribWeeklyK(i, old) + contribWeeklyK(i, nw)
            + contribCov(old, j) + contribCov(nw, j);
        if (trailing) cellTrail.push_back({i, j, old});
        setCellRaw(i, j, nw);
        const long long fairOld = contribFair(g, old), fairNw = contribFair(g, nw);
        if (g >= 0 && g < p.G) {
            if (oldIn) { remember(fairCur[(size_t)g * K + old]); fairCur[(size_t)g * K + old] = fairOld; }
            if (newIn) { remember(fairCur[(size_t)g * K + nw]); fairCur[(size_t)g * K + nw] = fairNw; }
        }
        long long after = rowContrib(i, lo, nw, true) + dayContrib(j, lo, nw, true)
            + contribC2Row(i)
            + contribCellHard(i, j)
            + contribRangeApt(i, old) + contribRangeApt(i, nw)
            + fairOld + fairNw
            + contribWeeklyK(i, old) + contribWeeklyK(i, nw)
            + contribCov(old, j) + contribCov(nw, j);
        score += after - before;
    }
};

// SA チャンク実行（SaOptimizer PhaseA の冷却ラダー1本ぶん、Kotlin と同じ4オペレータ＋Metropolis）。
// out: [status, curScore, bestScore, iters, improvedInChunk, tailIters]
// status: 0=OK / 1=cur整合性NG / 2=best整合性NG（いずれもKotlin側で破棄・退化）。
// [3.334.0] 実現可能な希望が入ったセルか（Kotlin `Problem.wishLocked` と同義）。
//   SA/LAHC の近傍と修復オペレータの両方から使うので、SA の手前で定義する。
// [#41] 手動固定も縛る（Kotlin `Problem.wishLocked`＝手動固定または実現可能な希望）。縛る値は lockToN。
inline bool wishLockedN(const MagiProblem& p, int i, int j) {
    const size_t idx = (size_t)i * p.T + j;
    if (!p.pin.empty() && p.pin[idx] >= 0) return true;
    int w = p.wish[idx];
    return w >= 0 && p.cd(i, w);
}
// [#41] 縛るセルの値＝手動固定の値、無ければ希望（Kotlin `Problem.lockTo`）。
inline int lockToN(const MagiProblem& p, int i, int j) {
    const size_t idx = (size_t)i * p.T + j;
    if (!p.pin.empty() && p.pin[idx] >= 0) return p.pin[idx];
    return p.wish[idx];
}

void runSaChunk(const MagiProblem& p, int* cur, int* best, long long bestScoreIn,
                uint64_t seed, double t0, double tf, double alpha, int chain, long long out[6]) {
    const int S = p.S, T = p.T;
    SaChunk st(p, cur, seed);
    long long curVal = st.score;
    std::vector<int> bestSol(best, best + (size_t)S * T);
    long long bestScore = bestScoreIn;
    bool improved = false;
    long long iters = 0, tail = 0;

    const int cap = T + S + 16;
    int bn = 0;
    bool banHit = false;   // 拡張希望の禁止を 1 セルでも置こうとした手は丸ごと捨てる
    auto applyCell = [&](int i, int j, int nw) {
        if (bn >= cap) return;
        if (p.extBanned(i, j, nw)) { banHit = true; return; }
        bn++;
        st.deltaApply(i, j, nw);
    };
    auto revert = [&]() {
        st.rollbackMove();
        bn = 0;
    };
    auto randShiftFor = [&](int i) -> int {
        const auto& b = p.allowed[i];
        return b.empty() ? st.a[(size_t)i * T] : b[st.nextInt((int)b.size())];
    };
    auto opSingle = [&]() {
        int i = st.nextInt(S), j = st.nextInt(T);
        for (int tries = 0; tries < 4 && wishLockedN(p, i, j); tries++) j = st.nextInt(T);
        if (wishLockedN(p, i, j)) return;
        const auto& b = p.allowed[i];
        if (b.empty()) return;
        applyCell(i, j, b[st.nextInt((int)b.size())]);
    };
    auto opSwapDays = [&]() {
        if (T < 2) return;
        int i = st.nextInt(S);
        int j1 = st.nextInt(T), j2 = st.nextInt(T);
        if (j1 == j2) j2 = (j2 + 1) % T;
        if (wishLockedN(p, i, j1) || wishLockedN(p, i, j2)) return;
        int o1 = st.a[(size_t)i * T + j1], o2 = st.a[(size_t)i * T + j2];
        if (o1 == o2) return;
        applyCell(i, j1, o2);
        applyCell(i, j2, o1);
    };
    auto opBlockFill = [&]() {
        if (p.cons1.empty()) { opSingle(); return; }
        const auto& c = p.cons1[st.nextInt((int)p.cons1.size())];
        const auto& pool = p.staffForShift[c.si];
        if (pool.empty()) { opSingle(); return; }
        int i = pool[st.nextInt((int)pool.size())];
        int maxStart = T - c.d1;
        if (maxStart < 0) { opSingle(); return; }
        int js = st.nextInt(maxStart + 1);
        // [3.341.0] 固定セルを飛ばして「部分的に埋まった窓」を作らない（Kotlin 側と同型）。
        for (int l = 0; l < c.d1; l++) if (wishLockedN(p, i, js + l)) return;
        for (int l = 0; l < c.d1; l++) applyCell(i, js + l, c.si);
    };
    auto opLns = [&]() {
        // [3.341.0] 破壊する集合を先に決め、固定セルが混ざっていたら手ごと見送る（部分適用しない）。
        switch (st.nextInt(3)) {
            case 0: { int i = st.nextInt(S); int cnt = 2 + st.nextInt(T < 7 ? T : 7);
                std::vector<int> js(cnt);
                for (int k = 0; k < cnt; k++) js[k] = st.nextInt(T);
                for (int k = 0; k < cnt; k++) if (wishLockedN(p, i, js[k])) return;
                for (int k = 0; k < cnt; k++) applyCell(i, js[k], randShiftFor(i)); break; }
            case 1: { int j = st.nextInt(T);
                for (int i = 0; i < S; i++) if (wishLockedN(p, i, j)) return;
                for (int i = 0; i < S; i++) applyCell(i, j, randShiftFor(i)); break; }
            default: { int cnt = 3 + st.nextInt(8);
                std::vector<int> ci(cnt), cj(cnt);
                for (int k = 0; k < cnt; k++) { ci[k] = st.nextInt(S); cj[k] = st.nextInt(T); }
                for (int k = 0; k < cnt; k++) if (wishLockedN(p, ci[k], cj[k])) return;
                for (int k = 0; k < cnt; k++) applyCell(ci[k], cj[k], randShiftFor(ci[k])); break; }
        }
    };
    const bool hasC1 = !p.cons1.empty();
    auto pickOperator = [&]() {
        int r = st.nextInt(100);
        if (r < 60) opSingle();
        else if (r < 80) opSwapDays();
        else if (r < 92) { if (hasC1) opBlockFill(); else opSingle(); }
        else opLns();
    };

    // 冷却ラダー（暴走ガード: パラメータ異常でも反復上限で必ず返る）。
    const long long maxIters = 200000;
    for (double t = t0; t >= tf && iters < maxIters; t *= alpha) {
        for (int ls = 0; ls < chain && iters < maxIters; ls++) {
            bn = 0; banHit = false;
            st.beginMove();
            pickOperator();
            if (banHit) { revert(); tail++; iters++; continue; }
            long long cand = st.score;
            long long dE = cand - curVal;
            if (dE <= 0 || std::exp(-(double)dE / t) > st.nextDouble()) {
                curVal = cand;
                if (cand < bestScore) {
                    bestScore = cand;
                    std::memcpy(bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                    improved = true;
                    tail = 0;
                } else tail++;
                bn = 0;
                st.commitMove();
            } else { revert(); tail++; }
            iters++;
        }
    }

    // 自己整合検査（差分スコア==フル再計算）。best 更新があれば best 側も検査。
    // [backlog#8] LAHC/ALNS/Polish と対称に curVal!=st.score（局所受理簿記==チャンク増分スコア）も検査。
    //   受理時 curVal=st.score・revert で st.score 復元のため通常は恒真＝挙動不変、不整合時のみ退化。
    long long full = fullEvalCombined(p, st.a.data());
    long long status = 0;
    if (full != curVal || curVal != st.score) status = 1;
    else if (improved && fullEvalCombined(p, bestSol.data()) != bestScore) status = 2;

    if (status == 0) {
        std::memcpy(cur, st.a.data(), sizeof(int) * (size_t)S * T);
        std::memcpy(best, bestSol.data(), sizeof(int) * (size_t)S * T);
    }
    out[0] = status;
    out[1] = curVal;
    out[2] = bestScore;
    out[3] = iters;
    out[4] = improved ? 1 : 0;
    out[5] = tail;
}

// ============================================================================
// [Stage11/第3期] SaOptimizer PhaseB（HARD ガード付き LAHC ソフト研磨）のチャンク。
// Kotlin SaOptimizer.runWorker PhaseB と同一: オペ=PhaseA と同じ4種(60/20/12/8)、
// 受理 candHard<=bestHard && (cand<=hist[bIt%L] || cand<=cur)、hist 更新 cur<hist→hist=cur、
// keep-best。状態(hist/bIt/bestHard)はチャンク跨ぎで保持。番兵1層目=チャンク末尾の自己整合。
// ============================================================================
struct LahcState {
    const MagiProblem& p;
    SaChunk st;                          // cur 盤面＋差分スコア維持
    std::vector<int> bestSol;
    long long bestScore;
    long long bestHard;                  // 到達済み HARD 水準（これを超える手は受理しない）
    std::vector<long long> hist;
    long long bIt = 0;

    LahcState(const MagiProblem& prob, const int* board, uint64_t seed, int lahcLen)
        : p(prob), st(prob, board, seed),
          bestSol(board, board + (size_t)prob.S * prob.T) {
        bestScore = st.score;
        bestHard = bestScore / SCORE_HARD_UNIT;
        hist.assign((size_t)(lahcLen < 1 ? 1 : lahcLen), st.score);   // Kotlin: LongArray(lahcLen){curVal}
    }
};

// 1チャンク＝iters 反復。out[5]: [status, curScore, bestScore, bestImproved, itersDone]。
void runLahcChunk(LahcState& s, int iters, long long out[5]) {
    const MagiProblem& p = s.p;
    const int S = p.S, T = p.T;
    auto& st = s.st;
    long long curVal = st.score;
    bool improved = false;

    // ---- runSaChunk と同一の undo バッファ＋4オペ（PhaseA/B 共通近傍）----
    const int cap = T + S + 16;
    int bn = 0;
    bool banHit = false;   // 拡張希望の禁止を 1 セルでも置こうとした手は丸ごと捨てる
    auto applyCell = [&](int i, int j, int nw) {
        if (bn >= cap) return;
        if (p.extBanned(i, j, nw)) { banHit = true; return; }
        bn++;
        st.deltaApply(i, j, nw);
    };
    auto revert = [&]() {
        st.rollbackMove();
        bn = 0;
    };
    auto randShiftFor = [&](int i) -> int {
        const auto& b = p.allowed[i];
        return b.empty() ? st.a[(size_t)i * T] : b[st.nextInt((int)b.size())];
    };
    auto opSingle = [&]() {
        int i = st.nextInt(S), j = st.nextInt(T);
        for (int tries = 0; tries < 4 && wishLockedN(p, i, j); tries++) j = st.nextInt(T);
        if (wishLockedN(p, i, j)) return;
        const auto& b = p.allowed[i];
        if (b.empty()) return;
        applyCell(i, j, b[st.nextInt((int)b.size())]);
    };
    auto opSwapDays = [&]() {
        if (T < 2) return;
        int i = st.nextInt(S);
        int j1 = st.nextInt(T), j2 = st.nextInt(T);
        if (j1 == j2) j2 = (j2 + 1) % T;
        if (wishLockedN(p, i, j1) || wishLockedN(p, i, j2)) return;
        int o1 = st.a[(size_t)i * T + j1], o2 = st.a[(size_t)i * T + j2];
        if (o1 == o2) return;
        applyCell(i, j1, o2);
        applyCell(i, j2, o1);
    };
    auto opBlockFill = [&]() {
        if (p.cons1.empty()) { opSingle(); return; }
        const auto& c = p.cons1[st.nextInt((int)p.cons1.size())];
        const auto& pool = p.staffForShift[c.si];
        if (pool.empty()) { opSingle(); return; }
        int i = pool[st.nextInt((int)pool.size())];
        int maxStart = T - c.d1;
        if (maxStart < 0) { opSingle(); return; }
        int js = st.nextInt(maxStart + 1);
        // [3.341.0] 固定セルを飛ばして「部分的に埋まった窓」を作らない（Kotlin 側と同型）。
        for (int l = 0; l < c.d1; l++) if (wishLockedN(p, i, js + l)) return;
        for (int l = 0; l < c.d1; l++) applyCell(i, js + l, c.si);
    };
    auto opLns = [&]() {
        // [3.341.0] 破壊する集合を先に決め、固定セルが混ざっていたら手ごと見送る（部分適用しない）。
        switch (st.nextInt(3)) {
            case 0: { int i = st.nextInt(S); int cnt = 2 + st.nextInt(T < 7 ? T : 7);
                std::vector<int> js(cnt);
                for (int k = 0; k < cnt; k++) js[k] = st.nextInt(T);
                for (int k = 0; k < cnt; k++) if (wishLockedN(p, i, js[k])) return;
                for (int k = 0; k < cnt; k++) applyCell(i, js[k], randShiftFor(i)); break; }
            case 1: { int j = st.nextInt(T);
                for (int i = 0; i < S; i++) if (wishLockedN(p, i, j)) return;
                for (int i = 0; i < S; i++) applyCell(i, j, randShiftFor(i)); break; }
            default: { int cnt = 3 + st.nextInt(8);
                std::vector<int> ci(cnt), cj(cnt);
                for (int k = 0; k < cnt; k++) { ci[k] = st.nextInt(S); cj[k] = st.nextInt(T); }
                for (int k = 0; k < cnt; k++) if (wishLockedN(p, ci[k], cj[k])) return;
                for (int k = 0; k < cnt; k++) applyCell(ci[k], cj[k], randShiftFor(ci[k])); break; }
        }
    };
    const bool hasC1 = !p.cons1.empty();
    auto pickOperator = [&]() {
        int r = st.nextInt(100);
        if (r < 60) opSingle();
        else if (r < 80) opSwapDays();
        else if (r < 92) { if (hasC1) opBlockFill(); else opSingle(); }
        else opLns();
    };

    const long long L = (long long)s.hist.size();
    for (int it = 0; it < iters; it++) {
        bn = 0; banHit = false;
        st.beginMove();
        pickOperator();
        long long cand = st.score;
        long long candHard = cand / SCORE_HARD_UNIT;
        long long v = s.hist[(size_t)(s.bIt % L)];
        if (!banHit && candHard <= s.bestHard && (cand <= v || cand <= curVal)) {
            curVal = cand;
            if (candHard < s.bestHard) s.bestHard = candHard;
            if (cand < s.bestScore) {
                s.bestScore = cand;
                std::memcpy(s.bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                improved = true;
            }
            bn = 0;
            st.commitMove();
        } else revert();
        size_t hi = (size_t)(s.bIt % L);
        if (curVal < s.hist[hi]) s.hist[hi] = curVal;
        s.bIt++;
    }

    // ---- 番兵1層目: チャンク末尾の自己整合検査（差分スコア==フル再計算）----
    long long full = fullEvalCombined(p, st.a.data());
    long long status = 0;
    if (full != curVal || curVal != st.score) status = 1;
    else if (improved && fullEvalCombined(p, s.bestSol.data()) != s.bestScore) status = 2;

    out[0] = status;
    out[1] = curVal;
    out[2] = s.bestScore;
    out[3] = improved ? 1 : 0;
    out[4] = iters;
}

// ============ [第2期 Stage5] 違反セル抽出 ＋ GLS ペナルティ ＋ 受理判定 ============
// ALNS チャンク(Stage8)の部品。violations セルは GLSキック/destroyRepairViolations の hint 用で
// スコアには不使用（正しさは番兵が担保・hint はチェッカーの mark 位置へ忠実に移植）。

// 規則の違反セル（c1・c42/c42s・c3×4）を markCell へ渡す。64 名・64 日を超える盤面用（下のビット版と同じセルを同じ順）。
template <typename Mark>
void collectRuleCellsScalar(const MagiProblem& p, const int* a, Mark markCell) {
    const int S = p.S, T = p.T;
    // c1: canDo ガード＋違反窓ランの先頭セル
    for (const auto& c : p.cons1) {
        for (int i = 0; i < S; i++) {
            if (!p.c1On(i, c.si)) continue;
            const int* row = a + (size_t)i * T;
            bool prevViol = false;
            for (int j = 0; j <= T - c.d1; j++) {
                int z = 0;
                for (int l = 0; l < c.d1; l++) if (row[j + l] == c.si) z++;
                bool viol = z < c.d2;
                if (viol && !prevViol) markCell(i, j);
                prevViol = viol;
            }
        }
    }
    // c42/c42s: 同日ペアの両セル
    auto pairCells = [&](const std::vector<C42r>& list, const std::vector<int>& grp) {
        for (const auto& c : list) {
            // [3.318.0] 同一集合(g1==g2 && s1==s2)は「異なる2人が同時に就いている」ときだけ違反。
            //   旧: anyL && anyR だと1人しか居なくても真になり、違反していないセルをヒントに出していた。
            const bool sameSet = (c.g1 == c.g2 && c.s1 == c.s2);
            for (int j = 0; j < T; j++) {
                int nL = 0, nR = 0;
                for (int i = 0; i < S; i++) {
                    int v = a[(size_t)i * T + j];
                    if (grp[i] == c.g1 && v == c.s1) nL++;
                    if (grp[i] == c.g2 && v == c.s2) nR++;
                }
                if (sameSet ? (nL >= 2) : (nL > 0 && nR > 0)) {
                    for (int i = 0; i < S; i++) {
                        int v = a[(size_t)i * T + j];
                        if ((grp[i] == c.g1 && v == c.s1) || (grp[i] == c.g2 && v == c.s2)) markCell(i, j);
                    }
                }
            }
        }
    };
    pairCells(p.cons42, p.sgrp);
    pairCells(p.cons42s, p.ssk);
    // c3×4: checkC3Family の mark 位置
    auto c3Cells = [&](const std::vector<C3r>& list, bool forbidden) {
        for (const auto& c : list) {
            const int D = (int)c.seq.size();
            if (D == 0 || D > T) continue;
            const int first = c.seq[0];
            if (!forbidden && c.singleRun) {
                for (int i = 0; i < S; i++) {
                    const int* row = a + (size_t)i * T;
                    int runStart = -1, r = 0;
                    for (int j = 0; j <= T; j++) {
                        bool on = j < T && row[j] == first;
                        if (on) { if (r == 0) runStart = j; r++; }
                        else if (r > 0) {
                            if (D - r > 0) markCell(i, runStart);
                            r = 0; runStart = -1;
                        }
                    }
                }
                continue;
            }
            for (int i = 0; i < S; i++) {
                const int* row = a + (size_t)i * T;
                for (int j = 0; j <= T - D; j++) {
                    {
                        const bool fire = forbidden ? c3MatchAt(row, j, c.seq) : c3WantFires(row, T, j, first, list);
                        if (fire) {
                            if (forbidden) { for (int l = 0; l < D; l++) markCell(i, j + l); }
                            else markCell(i, j);
                        }
                    }
                }
            }
        }
    };
    c3Cells(p.cons3, false);
    c3Cells(p.cons3n, true);
    c3Cells(p.cons3m, false);
    c3Cells(p.cons3mn, true);
}

// 上のビット版。セルを渡す順も同じ＝GLS の同点の決まり方と修復の抽選が変わらない（host_parity_bench が照合する）。
template <typename Mark>
void collectRuleCellsBits(const MagiProblem& p, const int* a, Mark markCell) {
    const int S = p.S, T = p.T, K = p.K;
    std::vector<uint64_t> rm((size_t)S * K, 0ULL), dm((size_t)T * K, 0ULL);   // 職員×シフトの日集合／日×シフトの職員集合
    for (int i = 0; i < S; i++) for (int j = 0; j < T; j++) {
        const int k = a[(size_t)i * T + j];
        if (k >= 0 && k < K) { rm[(size_t)i * K + k] |= 1ULL << j; dm[(size_t)j * K + k] |= 1ULL << i; }
    }
    auto low = [](int n) { return n >= 64 ? ~0ULL : (1ULL << n) - 1ULL; };
    auto inK = [&](int k) { return k >= 0 && k < K; };
    for (const auto& c : p.cons1) {
        const uint64_t win = low(c.d1);
        for (int i = 0; i < S; i++) {
            if (!p.c1On(i, c.si)) continue;
            const uint64_t m = inK(c.si) ? rm[(size_t)i * K + c.si] : 0ULL;
            bool prevViol = false;
            for (int j = 0; j <= T - c.d1; j++) {
                const bool viol = __builtin_popcountll((m >> j) & win) < c.d2;
                if (viol && !prevViol) markCell(i, j);
                prevViol = viol;
            }
        }
    }
    auto pairCells = [&](const std::vector<C42r>& list, const std::vector<int>& grp) {
        for (const auto& c : list) {
            if (!inK(c.s1) || !inK(c.s2)) continue;
            uint64_t g1 = 0, g2 = 0;
            for (int i = 0; i < S; i++) { if (grp[i] == c.g1) g1 |= 1ULL << i; if (grp[i] == c.g2) g2 |= 1ULL << i; }
            const bool sameSet = (c.g1 == c.g2 && c.s1 == c.s2);
            for (int j = 0; j < T; j++) {
                const uint64_t l = dm[(size_t)j * K + c.s1] & g1, r = dm[(size_t)j * K + c.s2] & g2;
                if (!(sameSet ? __builtin_popcountll(l) >= 2 : (l != 0 && r != 0))) continue;
                for (uint64_t m = l | r; m != 0; m &= m - 1) markCell(__builtin_ctzll(m), j);
            }
        }
    };
    pairCells(p.cons42, p.sgrp);
    pairCells(p.cons42s, p.ssk);
    // 並び seq が日 j から始まって完成する j の集合。盤面に現れないシフトを含む並びは空。
    auto fullMask = [&](int i, const std::vector<int>& seq) {
        uint64_t full = low(T);
        for (size_t l = 0; l < seq.size() && full != 0; l++) full &= inK(seq[l]) ? rm[(size_t)i * K + seq[l]] >> l : 0ULL;
        return full;
    };
    auto c3Cells = [&](const std::vector<C3r>& list, bool forbidden) {
        for (const auto& c : list) {
            const int D = (int)c.seq.size();
            if (D == 0 || D > T || !inK(c.seq[0])) continue;
            const int first = c.seq[0];
            for (int i = 0; i < S; i++) {
                uint64_t m = rm[(size_t)i * K + first];
                if (m == 0) continue;
                if (!forbidden && c.singleRun) {
                    for (uint64_t st = m & ~(m << 1); st != 0; st &= st - 1) {
                        const int j = __builtin_ctzll(st);
                        const uint64_t rest = ~(m >> j);
                        if ((rest == 0 ? 64 - j : __builtin_ctzll(rest)) < D) markCell(i, j);
                    }
                    continue;
                }
                if (forbidden) {
                    for (uint64_t f = fullMask(i, c.seq); f != 0; f &= f - 1) for (int l = 0; l < D; l++) markCell(i, __builtin_ctzll(f) + l);
                    continue;
                }
                for (const auto& q : list) if (c3Covers(q, first) && (int)q.seq.size() <= T) m &= ~c3CoverMask(fullMask(i, q.seq), (int)q.seq.size());
                for (m &= low(T - D + 1); m != 0; m &= m - 1) markCell(i, __builtin_ctzll(m));
            }
        }
    };
    c3Cells(p.cons3, false);
    c3Cells(p.cons3n, true);
    c3Cells(p.cons3m, false);
    c3Cells(p.cons3mn, true);
}

// UnifiedViolationChecker の violations マップ（セル着色）のキー集合と同じセルを列挙する。
// 対象8族: c1(違反窓ランの先頭)・c42/c42s(ペア両セル)・c3×4(単一連=run先頭/非forbidden窓=先頭/
// forbidden=パターン全セル)・pref・groupViol。countViolations/needViolations 系はループ内未使用のため対象外。
void collectViolationCells(const MagiProblem& p, const int* a, std::vector<int>& out) {
    const int S = p.S, T = p.T, K = p.K;
    out.clear();
    std::vector<uint8_t> seen((size_t)S * T, 0);
    auto markCell = [&](int i, int j) {
        if (i < 0 || i >= S || j < 0 || j >= T) return;
        size_t x = (size_t)i * T + j;
        if (!seen[x]) { seen[x] = 1; out.push_back((int)x); }
    };
    if (S <= 64 && T <= 64) collectRuleCellsBits(p, a, markCell);
    else collectRuleCellsScalar(p, a, markCell);
    // pref（実現可能な希望の未充足）と groupViol（担当外割当）
    for (int i = 0; i < S; i++) {
        const int* row = a + (size_t)i * T;
        for (int j = 0; j < T; j++) {
            int w = p.wish[(size_t)i * T + j];
            if (w >= 0 && p.cd(i, w) && row[j] != w) markCell(i, j);
            int k = row[j];
            if (k >= 0 && k < K && !p.cd(i, k)) markCell(i, j);
            if (p.c3wBanned(i, j, k)) markCell(i, j);
            if (p.extWishBanned(i, j, k)) markCell(i, j);
        }
    }
}

// GlsPenalty.kt の移植（疎HashMap→密配列。S*T*K は実データ規模で数千intと小さい）。
struct GlsPenaltyN {
    int S, T, K;
    double lambda = 200.0;
    std::vector<int> pen;   // S*T*K
    long long kicks = 0;
    GlsPenaltyN(int s, int t, int k) : S(s), T(t), K(k), pen((size_t)s * t * k, 0) {}
    inline int penaltyOf(int i, int j, int k) const { return pen[((size_t)i * T + j) * K + k]; }
    double augment(const int* a) const {
        long long sum = 0;
        for (int i = 0; i < S; i++) for (int j = 0; j < T; j++) {
            int k = a[(size_t)i * T + j];
            if (k >= 0 && k < K) sum += penaltyOf(i, j, k);
        }
        return lambda * (double)sum;
    }
    // V6SearchOperators.glsMoveAug と同式（変更セルだけの O(1) 差分）。
    inline double moveAug(int i, int j, int oldK, int nwK) const {
        return oldK == nwK ? 0.0 : lambda * (double)(penaltyOf(i, j, nwK) - penaltyOf(i, j, oldK));
    }
    // util = 1/(1+penalty) 最大の違反セル割当を penalty+1（severity は既定 1.0 のみ使用＝Kotlin 呼出と同じ）。
    bool penalizeWorst(const int* a, const std::vector<int>& cells) {
        long long bestKey = -1;
        double bestUtil = -1.0;
        for (int flat : cells) {
            int i = flat / T, j = flat % T;
            if (i < 0 || i >= S || j < 0 || j >= T) continue;
            int k = a[(size_t)i * T + j];
            if (k < 0 || k >= K) continue;
            double util = 1.0 / (1.0 + penaltyOf(i, j, k));
            if (util > bestUtil) { bestUtil = util; bestKey = ((long long)i * T + j) * K + k; }
        }
        if (bestKey < 0) return false;
        pen[(size_t)bestKey]++;
        kicks++;
        return true;
    }
    // [GLS aging] keepPercent% へ整数床で減衰（Kotlin decay と同算術）。戻り値=非ゼロ項目数。
    int decay(int keepPercent = 80) {
        int nonZero = 0;
        for (auto& v : pen) { v = v * keepPercent / 100; if (v > 0) nonZero++; }
        return nonZero;
    }
};

// V6SearchOperators.glsAccept と同式（AcceptMode: 0=SA, 1=GREAT_DELUGE, 2=LAM_ADAPTIVE）。
inline bool glsAcceptN(long long ns, long long curScore, double moveAug, double curAug,
                       int mode, double temp, double gdLevel, double u01) {
    // [3.213.0見落とし修正] M(=SCORE_HARD_UNIT)を1e6→1e9へ拡大した際にこの閾値だけ旧スケール
    //   (2*1e6)のまま残っていた。Kotlin側(V6SearchOperators.glsAccept)と同期し2*1e9へ。
    if (ns > curScore + ACCEPT_REJECT_DELTA) return false;
    if (mode == 1) {
        return ((double)ns + curAug + moveAug) <= gdLevel && (ns / SCORE_HARD_UNIT) <= (curScore / SCORE_HARD_UNIT);
    }
    double delta = (double)(ns - curScore) + moveAug;
    if (delta <= 0.0) return true;
    return u01 < std::exp(-(delta > 0.0 ? delta : 0.0) / (200.0 * temp + 1e-9));
}

// ============ [第2期 Stage6] soft-aware 修復3種 ＋ ターゲット修正8種 ============
// V6NativeOptimizer.destroyRepair* / V6SearchOperators.find*Fix の忠実移植。
// 盤面(平坦 a)と counts(ssn/dsn 相当)を引数に取り、Kotlin と同じ選択規則で動く
// （乱数系列は別物＝経路一致は狙わない。採否は呼び出し側の受理と番兵が担保）。

inline int rnInt(std::mt19937_64& rng, int bound) { return (int)(rng() % (uint64_t)bound); }
// staffCountPenaltyAt と同式（低90/高25/apt L1、n=回数）。
// [3.409.22] Kotlin `weeklyMarginalAt`/`fairMarginalAt`(3.267.0) と
//   `HypothesisDiversityPolicy.takeReservoirTie`(3.266.0) の C++ ミラー。
//   Kotlin の destroy-repair はこの3つを候補順位へ織り込むのに、C++ ミラーは
//   個人回数(low/high/apt)＋群レンジ(c41)だけで weekly/fair を一切見ておらず、
//   タイブレークも先頭固定だった＝**同じ operator がネイティブ加速の ON/OFF で別物**になっていた。
//   2層番兵はスコアの一致しか見ないためこの乖離を検出できない（候補生成は番兵の対象外）。
inline long long weeklyMarginalN(int* wdI, int K, int bucket, int oldK, int newK, long long weeklyW) {
    if (oldK == newK) return 0;
    long long acc = 0;
    if (oldK >= 0 && oldK < K) {
        int* b = &wdI[(size_t)oldK * 7];
        long long before = weeklyDevOfBucket(b);
        b[bucket]--; acc += weeklyDevOfBucket(b) - before; b[bucket]++;
    }
    if (newK >= 0 && newK < K) {
        int* b = &wdI[(size_t)newK * 7];
        long long before = weeklyDevOfBucket(b);
        b[bucket]++; acc += weeklyDevOfBucket(b) - before; b[bucket]--;
    }
    return acc * weeklyW;   // Kotlin weeklyMarginalAt と同じく重みを掛ける（旧: 重みなし）
}

// [3.538.0] counts(S*K) は一時的に書き換えて必ず戻す（Kotlin fairMarginalAt と同じ手）。fairDevOfBucket
// は合計でなく個々人の回数が要るため、旧実装が使っていたG*K群合計grpTotalは不要になった。
// beforeMemo（G*K、未計算は LLONG_MIN）: counts が変わらない間の「変える前の偏差」は (群,シフト) ごとに同じ＝候補を並べる間は
//   1 回だけ数える。counts を書き換えた呼び出し側は動いた (群,シフト) を LLONG_MIN へ戻す。
inline long long fairMarginalN(const MagiProblem& p, int i, int k, int delta, std::vector<int>& counts,
                               long long* beforeMemo = nullptr) {
    const int K = p.K;
    if (delta == 0 || k < 0 || k >= K) return 0;
    int g = p.sgrp[i];
    if (g < 0 || g >= p.G) return 0;
    if (!p.bucketHas[(size_t)g * K + k]) return 0;
    if (p.members[g].size() < 2) return 0;
    auto countAt = [&](int x) { return counts[(size_t)x * K + k]; };
    long long before;
    if (beforeMemo != nullptr && beforeMemo[(size_t)g * K + k] != LLONG_MIN) before = beforeMemo[(size_t)g * K + k];
    else { before = fairDevFast(p, g, k, countAt); if (beforeMemo != nullptr) beforeMemo[(size_t)g * K + k] = before; }
    counts[(size_t)i * K + k] += delta;
    long long after = fairDevFast(p, g, k, countAt);
    counts[(size_t)i * K + k] -= delta;
    return (after - before) * p.w.fair;   // Kotlin fairMarginalAt と同じく重みを掛ける（旧: 重みなしで候補の順位が Kotlin とずれていた）
}

inline bool reservoirTieN(int tieCount, std::mt19937_64& rng) {
    return tieCount > 0 && rnInt(rng, tieCount) == 0;
}

// [3.409.22] Kotlin `staffCountPenaltyAt`(V6NativeOptimizer.kt) のミラー。
//   low は**担当できるシフトだけ**（3.319.0）。同ファイルの評価器 `SaChunk::contribRangeApt` は
//   元から `p.cd(i,k)` ガードを持つのに、修復の marginal cost であるこの関数だけ欠けていた
//   ＝3.319.0 以前の Kotlin と同じ構図。担当外シフトに個人下限が設定されたデータで、
//   実在しない違反を重み90 で数える。
//   [3.409.23/敵対検証で訂正] ただし**現行の呼出3箇所ではこの項は選択を1つも変えない**（不活性）:
//   Day/Staff は候補ループの入口で `!p.cd(i,k) continue` 済み、Violations は `for (k : allowed)`＝
//   allowed が canDo そのもので、唯一 canDo 外を取り得る `dOld` は k に依存しない定数オフセットなので
//   argmin を動かせない（「動かさない」を表す 0 baseline との比較も存在しない）。よって価値は
//   **Kotlin ミラーとしての一貫性**＝将来 baseline 比較や k 依存項が入ったときに静かに壊れる罠を残さないこと。
inline long long staffCountPenaltyAtN(const MagiProblem& p, int i, int k, int n) {
    long long pen = 0;
    int lo = p.rangeLo[(size_t)i * p.K + k], hi = p.rangeHi[(size_t)i * p.K + k];
    // [3.522.0] low 90→120, apt 1→4。
    if (lo != INT32_MIN && lo != 0 && n < lo && p.cd(i, k)) pen += (long long)(lo - n) * p.w.low;
    if (hi != INT32_MAX && n > hi) pen += (long long)(n - hi) * p.w.high;
    int t = p.apt[(size_t)i * p.K + k];
    if (t >= 0) pen += std::llabs((long long)n - t) * p.w.apt;
    return pen;
}

void randomAllowedCellN(const MagiProblem& p, int* a, std::mt19937_64& rng) {
    if (p.S == 0 || p.T == 0) return;
    int i = rnInt(rng, p.S), j = rnInt(rng, p.T);
    if (wishLockedN(p, i, j)) return;
    const auto& allowed = p.allowed[i];
    if (allowed.empty()) return;
    int nw = allowed[rnInt(rng, (int)allowed.size())];
    if (!p.extBanned(i, j, nw)) a[(size_t)i * p.T + j] = nw;
}

// destroyRepairDayAt: 非希望セルを休へ destroy → 被覆不足(covUCell)を marginal soft
//   （個人 low/high/apt ＋ 群レンジ c41 ＋ weekly ＋ fair）最小の休職員で repair。
//   [3.409.22] 費用の族と covUCell 委譲・タイブレークを Kotlin destroyRepairDayAt と一致させた。
void destroyRepairDayAtN(const MagiProblem& p, int* a, int j, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K, rest = p.restIdx;
    if (T == 0 || rest < 0 || rest >= K) return;
    std::vector<int> cnt((size_t)S * K, 0);
    for (int i = 0; i < S; i++) for (int jj = 0; jj < T; jj++) {
        int k = a[(size_t)i * T + jj];
        if (k >= 0 && k < K) cnt[(size_t)i * K + k]++;
    }
    for (int i = 0; i < S; i++) {
        if (wishLockedN(p, i, j) || !p.pl(i, rest) || p.extBanned(i, j, rest)) continue;
        int old = a[(size_t)i * T + j];
        if (old != rest && old >= 0 && old < K) { a[(size_t)i * T + j] = rest; cnt[(size_t)i * K + old]--; cnt[(size_t)i * K + rest]++; }
    }
    std::vector<int> covJ(K, 0);
    for (int i = 0; i < S; i++) { int k = a[(size_t)i * T + j]; if (k >= 0 && k < K) covJ[k]++; }
    const bool hasC41 = !p.cons41.empty();
    std::vector<int> grpCnt(hasC41 ? (size_t)p.G * K : 0, 0);
    if (hasC41) for (int i = 0; i < S; i++) {
        int k = a[(size_t)i * T + j];
        if (k >= 0 && k < K) grpCnt[(size_t)p.sgrp[i] * K + k]++;
    }
    auto c41DayMarg = [&](int g, int k) -> long long {
        if (!hasC41) return 0;
        long long d = 0;
        for (const auto& c : p.cons41) {
            if (c.g != g || c.s != k) continue;
            int z = grpCnt[(size_t)g * K + k], z1 = z + 1;
            int before = (z < c.l ? c.l - z : 0) + (z > c.u ? z - c.u : 0);
            int after = (z1 < c.l ? c.l - z1 : 0) + (z1 > c.u ? z1 - c.u : 0);
            d += after - before;
        }
        return d;
    };
    // [3.409.22/Kotlin 3.267.0 のミラー] 職員別の曜日バケット(weekly)を destroy 後の盤面基準で一度だけ
    //   構築（c41 の grpCnt と同じ順序）。day j は固定なので bucket は共通。
    std::vector<int> wd((size_t)S * K * 7, 0);
    for (int i = 0; i < S; i++) for (int jj = 0; jj < T; jj++) {
        int k2 = a[(size_t)i * T + jj];
        if (k2 >= 0 && k2 < K) wd[((size_t)i * K + k2) * 7 + (size_t)((p.dow0 + jj) % 7)]++;
    }
    const int bucket = (p.dow0 + j) % 7;
    std::vector<long long> fairBefore((size_t)(p.G > 0 ? p.G : 0) * K, LLONG_MIN);
    for (int k = 0; k < K; k++) {
        if (k == rest) continue;
        // [3.409.22] 旧: `need1<=0 → continue` で **need2 単独定義の需要を丸ごと素通り**していた
        //   （need1 未設定は -1）。Kotlin 側は 3.379.0 で covUCell へ委譲済みで、この C++ ミラーだけ
        //   取り残されていた。source of truth（片方定義=その値・両方定義=不足の小さい方）へ委譲する。
        //   covUCell は max(0, lo-got) を返すので旧 `continue` は miss==0 に吸収される。
        int miss = p.covUCell(k, j, covJ[k]);
        while (miss > 0) {
            int bestI = -1, tied = 0;
            long long bestDelta = INT64_MAX;
            for (int i = 0; i < S; i++) {
                if (a[(size_t)i * T + j] != rest || wishLockedN(p, i, j) || !p.pl(i, k) || p.extBanned(i, j, k)) continue;
                long long delta = staffCountPenaltyAtN(p, i, k, cnt[(size_t)i * K + k] + 1)
                    - staffCountPenaltyAtN(p, i, k, cnt[(size_t)i * K + k]) + c41DayMarg(p.sgrp[i], k)
                    + weeklyMarginalN(&wd[((size_t)i * K) * 7], K, bucket, rest, k, p.w.weekly)
                    + fairMarginalN(p, i, rest, -1, cnt, fairBefore.data())
                    + fairMarginalN(p, i, k, 1, cnt, fairBefore.data());
                if (delta < bestDelta) { bestDelta = delta; bestI = i; tied = 1; }
                else if (delta == bestDelta) { tied++; if (reservoirTieN(tied, rng)) bestI = i; }
            }
            if (bestI < 0) break;
            a[(size_t)bestI * T + j] = k;
            cnt[(size_t)bestI * K + k]++; cnt[(size_t)bestI * K + rest]--;
            if (const int gb = p.sgrp[bestI]; gb >= 0 && gb < p.G) {
                fairBefore[(size_t)gb * K + k] = LLONG_MIN; fairBefore[(size_t)gb * K + rest] = LLONG_MIN;
            }
            covJ[k]++; miss--;
            if (hasC41) grpCnt[(size_t)p.sgrp[bestI] * K + k]++;
            wd[((size_t)bestI * K + rest) * 7 + (size_t)bucket]--;
            wd[((size_t)bestI * K + k) * 7 + (size_t)bucket]++;
        }
    }
}

// destroyRepairStaffAt: 職員 i の非希望セルを休へ → 各日の被覆穴(covUCell)を marginal soft
//   （個人 low/high/apt ＋ weekly ＋ fair）最小のシフトで repair（covO を作らない）。
//   [3.409.22] Kotlin destroyRepairStaffAt と費用の族・covUCell 委譲・タイブレークを一致させた。
void destroyRepairStaffAtN(const MagiProblem& p, int* a, int i, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K, rest = p.restIdx;
    const auto& allowed = p.allowed[i];
    if (allowed.empty() || rest < 0 || rest >= K || !p.pl(i, rest)) return;
    std::vector<int> cntI(K, 0);
    for (int jj = 0; jj < T; jj++) { int k = a[(size_t)i * T + jj]; if (k >= 0 && k < K) cntI[k]++; }
    for (int j = 0; j < T; j++) {
        if (wishLockedN(p, i, j) || p.extBanned(i, j, rest)) continue;
        int old = a[(size_t)i * T + j];
        if (old != rest && old >= 0 && old < K) { a[(size_t)i * T + j] = rest; cntI[old]--; cntI[rest]++; }
    }
    std::vector<int> cov((size_t)T * K, 0);
    for (int x = 0; x < S; x++) for (int j = 0; j < T; j++) {
        int k2 = a[(size_t)x * T + j];
        if (k2 >= 0 && k2 < K) cov[(size_t)j * K + k2]++;
    }
    // [3.409.22/Kotlin 3.267.0 のミラー] fair は群メンバー全員の各回数が要るので counts(S*K) を持つ
    //   （職員 i の行は cntI と同じ値を二重に持たず、下の更新で両方を同時に動かす）。weekly は職員 i のぶんだけ。
    std::vector<int> counts((size_t)S * K, 0);
    for (int x = 0; x < S; x++) for (int jj = 0; jj < T; jj++) {
        int k2 = a[(size_t)x * T + jj];
        if (k2 >= 0 && k2 < K) counts[(size_t)x * K + k2]++;
    }
    std::vector<int> wd((size_t)K * 7, 0);
    for (int jj = 0; jj < T; jj++) {
        int k2 = a[(size_t)i * T + jj];
        if (k2 >= 0 && k2 < K) wd[(size_t)k2 * 7 + (size_t)((p.dow0 + jj) % 7)]++;
    }
    for (int j = 0; j < T; j++) {
        if (wishLockedN(p, i, j) || a[(size_t)i * T + j] != rest) continue;
        const int bucket = (p.dow0 + j) % 7;
        int bestK = -1, tied = 0;
        long long bestDelta = INT64_MAX;
        long long fairRest = LLONG_MIN;   // 休を 1 つ減らす分は候補のシフトに依らない＝この日の候補で 1 回だけ数える
        for (int k = 0; k < K; k++) {
            if (k == rest || !p.pl(i, k) || p.extBanned(i, j, k)) continue;
            // [3.409.22] 同上（Kotlin destroyRepairStaffAt は 3.379.0 で covUCell へ委譲済み）。
            //   旧2条件（need<=0 / 充足済み）は「残る不足が無い」の1条件に畳まれる。
            if (p.covUCell(k, j, cov[(size_t)j * K + k]) <= 0) continue;
            long long delta = staffCountPenaltyAtN(p, i, k, cntI[k] + 1) - staffCountPenaltyAtN(p, i, k, cntI[k])
                + weeklyMarginalN(wd.data(), K, bucket, rest, k, p.w.weekly)
                + (fairRest != LLONG_MIN ? fairRest : (fairRest = fairMarginalN(p, i, rest, -1, counts)))
                + fairMarginalN(p, i, k, 1, counts);
            if (delta < bestDelta) { bestDelta = delta; bestK = k; tied = 1; }
            else if (delta == bestDelta) { tied++; if (reservoirTieN(tied, rng)) bestK = k; }
        }
        if (bestK >= 0) {
            a[(size_t)i * T + j] = bestK;
            cntI[bestK]++; cntI[rest]--;
            cov[(size_t)j * K + bestK]++; cov[(size_t)j * K + rest]--;
            counts[(size_t)i * K + bestK]++; counts[(size_t)i * K + rest]--;
            wd[(size_t)rest * 7 + (size_t)bucket]--; wd[(size_t)bestK * 7 + (size_t)bucket]++;
        }
    }
}

// destroyRepairViolations: 違反セル(hint)から最大8セルを marginal soft 最小の担当可シフトへ再割当。
// [3.409.22] 費用は 個人回数(low/high/apt) + weekly + fair、同点は reservoir 抽選＝Kotlin と同式。
//   counts は最初に 1 回だけ数え、書き換えたセルの分だけ直す。wd は選んだ職員の行だけなので毎回数える。
void destroyRepairViolationsN(const MagiProblem& p, int* a, const std::vector<int>& cells, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    if (cells.empty()) { randomAllowedCellN(p, a, rng); return; }
    int reps = (int)cells.size() < 8 ? (int)cells.size() : 8;
    std::vector<int> counts((size_t)S * K, 0);
    for (int s2 = 0; s2 < S; s2++) for (int jj = 0; jj < T; jj++) {
        int k2 = a[(size_t)s2 * T + jj];
        if (k2 >= 0 && k2 < K) counts[(size_t)s2 * K + k2]++;
    }
    std::vector<int> wd((size_t)K * 7, 0);
    for (int r = 0; r < reps; r++) {
        int flat = cells[rnInt(rng, (int)cells.size())];
        int i = flat / T, j = flat % T;
        if (i < 0 || i >= p.S || j < 0 || j >= T || wishLockedN(p, i, j)) continue;
        const auto& allowed = p.allowed[i];
        if (allowed.empty()) continue;
        const int* cntI = &counts[(size_t)i * K];
        std::fill(wd.begin(), wd.end(), 0);
        for (int jj = 0; jj < T; jj++) {
            int k2 = a[(size_t)i * T + jj];
            if (k2 >= 0 && k2 < K) wd[(size_t)k2 * 7 + (size_t)((p.dow0 + jj) % 7)]++;
        }
        const int bucket = (p.dow0 + j) % 7;
        int old = a[(size_t)i * T + j];
        int bestK = old;
        long long bestDelta = INT64_MAX;
        int tied = 0;
        // 元のシフトを 1 つ減らす分（個人回数・fair）は候補のシフトに依らない＝ループの外で 1 回だけ数える。
        const long long dOld = (old >= 0 && old < K)
            ? staffCountPenaltyAtN(p, i, old, cntI[old] - 1) - staffCountPenaltyAtN(p, i, old, cntI[old]) : 0;
        const long long fairOld = (old >= 0 && old < K) ? fairMarginalN(p, i, old, -1, counts) : 0;
        for (int k : allowed) {
            if (k == old || p.extBanned(i, j, k)) continue;
            long long dK = staffCountPenaltyAtN(p, i, k, cntI[k] + 1) - staffCountPenaltyAtN(p, i, k, cntI[k]);
            long long delta = dOld + dK
                + weeklyMarginalN(wd.data(), K, bucket, old, k, p.w.weekly)
                + fairOld
                + fairMarginalN(p, i, k, 1, counts);
            if (delta < bestDelta) { bestDelta = delta; bestK = k; tied = 1; }
            else if (delta == bestDelta) { tied++; if (reservoirTieN(tied, rng)) bestK = k; }
        }
        if (bestK != old) {
            a[(size_t)i * T + j] = bestK;
            if (old >= 0 && old < K) counts[(size_t)i * K + old]--;
            counts[(size_t)i * K + bestK]++;
        }
    }
}

// ── find*Fix 群: SaChunk の a/ssn/dsn を読み [i, j, newK] を返す（無ければ {-1}）。
// eval.at → a / countForStaff → ssn / countOnDay → dsn の対応で V6SearchOperators と同式。
struct Fix { int i = -1, j = -1, k = -1; bool ok() const { return i >= 0; } };

Fix findCovOFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    if (T == 0 || K == 0) return {};
    int j = rnInt(rng, T);
    int overK = -1, maxOver = 0;
    for (int k = 0; k < K; k++) {
        // [3.409.22] 旧: need1 未設定(-1)なら continue＝need2 単独で上限が定義されたセルの過剰を
        //   一度も検出できなかった。Kotlin findCovOFix は 3.369.0 で covOCell へ委譲済み。
        int over = p.covOCell(k, j, st.dsn[(size_t)j * K + k]);
        if (over > maxOver) { maxOver = over; overK = k; }
    }
    if (overK < 0) return {};
    int wCnt = 0;
    for (int i = 0; i < S; i++) if (st.a[(size_t)i * T + j] == overK && !wishLockedN(p, i, j)) wCnt++;
    if (wCnt == 0) return {};
    int pickW = rnInt(rng, wCnt), sel = 0;
    for (int ii = 0; ii < S; ii++) if (st.a[(size_t)ii * T + j] == overK && !wishLockedN(p, ii, j)) { if (pickW-- == 0) { sel = ii; break; } }
    int bestNw = -1, bestDef = INT32_MIN;
    for (int k = 0; k < K; k++) {
        if (k == overK || !p.pl(sel, k) || p.extBanned(sel, j, k)) continue;
        // [3.409.22] 移動先の不足推定も同様に covUCell へ（Kotlin findCovOFix と同式）。
        int def = p.covUCell(k, j, st.dsn[(size_t)j * K + k]);
        if (def > bestDef) { bestDef = def; bestNw = k; }
    }
    return bestNw >= 0 ? Fix{sel, j, bestNw} : Fix{};
}

Fix findC2FixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    if (p.cons2.empty()) return {};
    const auto& c = p.cons2[rnInt(rng, (int)p.cons2.size())];
    int dCnt = 0;
    for (int i = 0; i < S; i++) { if (!p.pl(i, c.si)) continue; if (st.ssn[(size_t)i * K + c.si] < c.c) dCnt++; }
    if (dCnt == 0) return {};
    int pickI = rnInt(rng, dCnt), stf = 0;
    for (int i = 0; i < S; i++) { if (!p.pl(i, c.si)) continue; if (st.ssn[(size_t)i * K + c.si] < c.c) { if (pickI-- == 0) { stf = i; break; } } }
    int dayCnt = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)stf * T + j] != c.si && !wishLockedN(p, stf, j) && !p.extBanned(stf, j, c.si)) dayCnt++;
    if (dayCnt == 0) return {};
    int pickJ = rnInt(rng, dayCnt), day = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)stf * T + j] != c.si && !wishLockedN(p, stf, j) && !p.extBanned(stf, j, c.si)) { if (pickJ-- == 0) { day = j; break; } }
    return Fix{stf, day, c.si};
}

Fix findRangeLowFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    int cCnt = 0;
    for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) {
        int lo = p.rangeLo[(size_t)i * K + k];
        if (lo == INT32_MIN || !p.pl(i, k)) continue;
        if (st.ssn[(size_t)i * K + k] < lo) cCnt++;
    }
    if (cCnt == 0) return {};
    int pickC = rnInt(rng, cCnt), rlI = 0, rlK = 0;
    bool done = false;
    for (int i = 0; i < S && !done; i++) for (int k = 0; k < K && !done; k++) {
        int lo = p.rangeLo[(size_t)i * K + k];
        if (lo == INT32_MIN || !p.pl(i, k)) continue;
        if (st.ssn[(size_t)i * K + k] < lo) { if (pickC-- == 0) { rlI = i; rlK = k; done = true; } }
    }
    int dayCnt = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)rlI * T + j] != rlK && !wishLockedN(p, rlI, j) && !p.extBanned(rlI, j, rlK)) dayCnt++;
    if (dayCnt == 0) return {};
    int pickJ = rnInt(rng, dayCnt), day = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)rlI * T + j] != rlK && !wishLockedN(p, rlI, j) && !p.extBanned(rlI, j, rlK)) { if (pickJ-- == 0) { day = j; break; } }
    return Fix{rlI, day, rlK};
}

Fix findRangeHighFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    int cCnt = 0;
    for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) {
        int hi = p.rangeHi[(size_t)i * K + k];
        if (hi == INT32_MAX) continue;
        if (st.ssn[(size_t)i * K + k] > hi) cCnt++;
    }
    if (cCnt == 0) return {};
    int pickC = rnInt(rng, cCnt), rhI = 0, rhK = 0;
    bool done = false;
    for (int i = 0; i < S && !done; i++) for (int k = 0; k < K && !done; k++) {
        int hi = p.rangeHi[(size_t)i * K + k];
        if (hi == INT32_MAX) continue;
        if (st.ssn[(size_t)i * K + k] > hi) { if (pickC-- == 0) { rhI = i; rhK = k; done = true; } }
    }
    int dayCnt = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)rhI * T + j] == rhK && !wishLockedN(p, rhI, j)) dayCnt++;
    if (dayCnt == 0) return {};
    int pickJ = rnInt(rng, dayCnt), day = 0;
    for (int j = 0; j < T; j++) if (st.a[(size_t)rhI * T + j] == rhK && !wishLockedN(p, rhI, j)) { if (pickJ-- == 0) { day = j; break; } }
    const auto& allowed = p.allowed[rhI];
    int oCnt = 0;
    for (int ak : allowed) if (ak != rhK && !p.extBanned(rhI, day, ak)) oCnt++;
    if (oCnt == 0) return {};
    int pickK = rnInt(rng, oCnt), nwK = 0;
    for (int ak : allowed) if (ak != rhK && !p.extBanned(rhI, day, ak)) { if (pickK-- == 0) { nwK = ak; break; } }
    return Fix{rhI, day, nwK};
}

// c41/c41s（群/スキル群の日次レンジ）: 超過なら群内の1人を別シフトへ、不足なら群内の1人を対象シフトへ。
Fix findC41FamFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng,
                   const std::vector<C41r>& cons, const std::vector<int>& grp) {
    const int S = p.S, T = p.T;
    if (cons.empty() || T == 0) return {};
    const auto& c = cons[rnInt(rng, (int)cons.size())];
    int j = rnInt(rng, T);
    int cnt = 0;
    for (int i = 0; i < S; i++) if (grp[i] == c.g && st.a[(size_t)i * T + j] == c.s) cnt++;
    if (cnt > c.u) {
        int wCnt = 0;
        for (int i = 0; i < S; i++) if (grp[i] == c.g && st.a[(size_t)i * T + j] == c.s && !wishLockedN(p, i, j)) wCnt++;
        if (wCnt == 0) return {};
        int pickW = rnInt(rng, wCnt), ci = 0;
        for (int i = 0; i < S; i++) if (grp[i] == c.g && st.a[(size_t)i * T + j] == c.s && !wishLockedN(p, i, j)) { if (pickW-- == 0) { ci = i; break; } }
        const auto& allowed = p.allowed[ci];
        int oCnt = 0;
        for (int ak : allowed) if (ak != c.s && !p.extBanned(ci, j, ak)) oCnt++;
        if (oCnt == 0) return {};
        int pickK = rnInt(rng, oCnt), nwK = 0;
        for (int ak : allowed) if (ak != c.s && !p.extBanned(ci, j, ak)) { if (pickK-- == 0) { nwK = ak; break; } }
        return Fix{ci, j, nwK};
    }
    if (cnt < c.l) {
        int aCnt = 0;
        for (int i = 0; i < S; i++) if (grp[i] == c.g && st.a[(size_t)i * T + j] != c.s && !wishLockedN(p, i, j) && p.pl(i, c.s) && !p.extBanned(i, j, c.s)) aCnt++;
        if (aCnt == 0) return {};
        int pickA = rnInt(rng, aCnt), ai = 0;
        for (int i = 0; i < S; i++) if (grp[i] == c.g && st.a[(size_t)i * T + j] != c.s && !wishLockedN(p, i, j) && p.pl(i, c.s) && !p.extBanned(i, j, c.s)) { if (pickA-- == 0) { ai = i; break; } }
        return Fix{ai, j, c.s};
    }
    return {};
}

Fix findC3WantFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T;
    const std::vector<C3r>* list;
    if (!p.cons3.empty() && !p.cons3m.empty()) list = (rng() & 1) ? &p.cons3 : &p.cons3m;
    else if (!p.cons3.empty()) list = &p.cons3;
    else if (!p.cons3m.empty()) list = &p.cons3m;
    else return {};
    const auto& c = (*list)[rnInt(rng, (int)list->size())];
    const int D = (int)c.seq.size();
    if (D < 2 || D > T) return {};
    int iStart = rnInt(rng, S);
    for (int di = 0; di < S; di++) {
        int i = (iStart + di) % S;
        const int* row = st.a.data() + (size_t)i * T;
        for (int j = 0; j <= T - D; j++) {
            if (row[j] == c.seq[0]) {
                int miss = 0, missL = -1;
                for (int l = 1; l < D; l++) {
                    if (row[j + l] != c.seq[l]) { miss++; if (miss > 1) break; missL = l; }
                }
                if (miss == 1 && missL >= 0) {
                    int ml = j + missL;
                    if (!wishLockedN(p, i, ml) && p.pl(i, c.seq[missL]) && !p.extBanned(i, ml, c.seq[missL])) return Fix{i, ml, c.seq[missL]};
                }
            }
        }
    }
    return {};
}

Fix findAptFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    if (S == 0 || T == 0) return {};
    std::vector<int> order(S);
    for (int i = 0; i < S; i++) order[i] = i;
    for (int i = S - 1; i >= 1; i--) { int j = rnInt(rng, i + 1); std::swap(order[i], order[j]); }
    for (int i : order) {
        const auto& allowed = p.allowed[i];
        if (allowed.empty()) continue;
        int kOver = -1, kUnder = -1;
        for (int k = 0; k < K; k++) {
            int tg = p.apt[(size_t)i * K + k];
            if (tg < 0) continue;
            int n = st.ssn[(size_t)i * K + k];
            if (kOver < 0 && n > tg) kOver = k;
            if (kUnder < 0 && n < tg) {
                bool can = false;
                for (int ak : allowed) if (ak == k) { can = true; break; }
                if (can) kUnder = k;
            }
        }
        if (kOver < 0 || kUnder < 0 || kOver == kUnder) continue;
        int dayStart = rnInt(rng, T);
        for (int d = 0; d < T; d++) {
            int j = (dayStart + d) % T;
            if (!wishLockedN(p, i, j) && st.a[(size_t)i * T + j] == kOver && !p.extBanned(i, j, kUnder)) return Fix{i, j, kUnder};
        }
    }
    return {};
}

// findTargetedFix: 8種を一様シャッフル順に試し最初の手を返す（Kotlin と同順序集合）。
Fix findTargetedFixN(const MagiProblem& p, const SaChunk& st, std::mt19937_64& rng) {
    int order[8] = {0, 1, 2, 3, 4, 5, 6, 7};
    for (int i = 7; i >= 1; i--) { int j = rnInt(rng, i + 1); std::swap(order[i], order[j]); }
    for (int idx : order) {
        Fix f;
        switch (idx) {
            case 0: f = findCovOFixN(p, st, rng); break;
            case 1: f = findC2FixN(p, st, rng); break;
            case 2: f = findRangeLowFixN(p, st, rng); break;
            case 3: f = findC41FamFixN(p, st, rng, p.cons41, p.sgrp); break;
            case 4: f = findRangeHighFixN(p, st, rng); break;
            case 5: f = findC41FamFixN(p, st, rng, p.cons41s, p.ssk); break;
            case 6: f = findC3WantFixN(p, st, rng); break;
            default: f = findAptFixN(p, st, rng); break;
        }
        if (f.ok()) return f;
    }
    return {};
}

// ============ [第2期 Stage7] hf67HardRepair 移植 ============
// hf66DataHardening（範囲外/担当外/個人上限0→埋めシフト）→ 実現可能希望の適用 → 被覆不足の3周充填 →
// range下限充填、の合成（V6NativeOptimizer.hf67HardRepair と同順・同式）。in-place 変異。

// coverageShortageCost: セル(j,k) から1人引き抜くと per-cell 実需要(U)の不足が増えるなら 50。
inline int coverageShortageCostN(const MagiProblem& p, const int* a, int j, int k) {
    if (k < 0 || k >= p.K) return 0;
    int cov = 0;
    for (int i = 0; i < p.S; i++) if (a[(size_t)i * p.T + j] == k) cov++;
    return p.covUCell(k, j, cov - 1) > p.covUCell(k, j, cov) ? 50 : 0;
}

// bestStaffForCoverage: (j,k) の被覆に入れる職員を「上限超過500＋現回数×3＋引き抜き不足コスト」最小で選ぶ。
inline int bestStaffForCoverageN(const MagiProblem& p, const int* a, const std::vector<int>& counts, int j, int k) {
    int bestI = -1, bestScore = INT32_MAX;
    for (int i = 0; i < p.S; i++) {
        if (!p.pl(i, k) || p.extBanned(i, j, k)) continue;
        if (wishLockedN(p, i, j) && lockToN(p, i, j) != k) continue;
        int old = a[(size_t)i * p.T + j];
        if (old == k) continue;
        int hi = p.rangeHi[(size_t)i * p.K + k];
        int over = (hi != INT32_MAX && counts[(size_t)i * p.K + k] >= hi) ? 500 : 0;
        int score = over + counts[(size_t)i * p.K + k] * 3 + coverageShortageCostN(p, a, j, old);
        if (score < bestScore) { bestScore = score; bestI = i; }
    }
    return bestI;
}

int hf67HardRepairN(const MagiProblem& p, int* a, std::mt19937_64& rng) {
    const int S = p.S, T = p.T, K = p.K;
    int changed = 0;
    // hf66DataHardening: 範囲外・担当外・個人上限 0 のセルを埋めシフトへ（Kotlin HardRepairCore.hf66DataHardening と同規則）。
    //   埋めシフト＝fillShiftIndex（休が置けるなら休、無ければ先頭の置けるシフト、空なら休）。
    const int rest = p.restIdx;
    for (int i = 0; i < S; i++) {
        const auto& allowed = p.allowed[i];
        int fallback = rest;
        if (rest < 0 || std::find(allowed.begin(), allowed.end(), rest) == allowed.end())
            fallback = allowed.empty() ? (rest >= 0 ? rest : 0) : allowed[0];
        for (int j = 0; j < T; j++) {
            if (!p.pin.empty() && p.pin[(size_t)i * T + j] >= 0) { a[(size_t)i * T + j] = p.pin[(size_t)i * T + j]; continue; }   // [#41] 手動固定が勝つ
            int k = a[(size_t)i * T + j];
            bool capped = k >= 0 && k < K && !p.pl(i, k) && !(wishLockedN(p, i, j) && lockToN(p, i, j) == k);
            if (k < 0 || k >= K || !p.cd(i, k) || capped) {
                // 希望固定セルは希望へ戻す。拡張希望でその日に埋めシフトが禁止なら、置けるシフトのうち禁止でない先頭（全部禁止なら埋めシフトのまま）。
                int fb = fallback;
                if (wishLockedN(p, i, j)) fb = lockToN(p, i, j);
                else if (p.extBanned(i, j, fb)) for (int ak : allowed) if (!p.extBanned(i, j, ak)) { fb = ak; break; }
                a[(size_t)i * T + j] = fb;
            }
        }
    }
    // 実現可能な希望を適用（不可能希望は強制しない=Sanityの領分。手動固定は希望より強い）。
    for (int i = 0; i < S; i++) for (int j = 0; j < T; j++) {
        if (!wishLockedN(p, i, j)) continue;
        int w = lockToN(p, i, j);
        if (a[(size_t)i * T + j] != w) { a[(size_t)i * T + j] = w; changed++; }
    }
    // 被覆不足の充填 ×3周（counts は周の頭で再計算・周内は Kotlin と同じく据え置き）。
    for (int rep = 0; rep < 3; rep++) {
        std::vector<int> cov((size_t)T * K, 0), counts((size_t)S * K, 0);
        for (int i = 0; i < S; i++) for (int j = 0; j < T; j++) {
            int k = a[(size_t)i * T + j];
            if (k >= 0 && k < K) { cov[(size_t)j * K + k]++; counts[(size_t)i * K + k]++; }
        }
        for (int j = 0; j < T; j++) for (int k = 0; k < K; k++) {
            int miss = p.covUCell(k, j, cov[(size_t)j * K + k]);
            while (miss > 0) {
                int i = bestStaffForCoverageN(p, a, counts, j, k);
                if (i < 0) break;
                int old = a[(size_t)i * T + j];
                if (old == k) break;
                a[(size_t)i * T + j] = k;
                cov[(size_t)j * K + k]++;
                if (old >= 0 && old < K) cov[(size_t)j * K + old]--;
                changed++; miss--;
            }
        }
    }
    // range 下限の充填（希望ロックは触らない・引き抜き不足コスト＋乱数タイブレーク最小の日）。
    std::vector<int> counts((size_t)S * K, 0);
    for (int i = 0; i < S; i++) for (int j = 0; j < T; j++) {
        int k = a[(size_t)i * T + j];
        if (k >= 0 && k < K) counts[(size_t)i * K + k]++;
    }
    for (int i = 0; i < S; i++) for (int k = 0; k < K; k++) {
        int lo = p.rangeLo[(size_t)i * K + k];
        if (lo == INT32_MIN || !p.pl(i, k)) continue;
        int need = lo - counts[(size_t)i * K + k];
        int guard = 0;
        while (need > 0 && guard++ < T) {
            int bestJ = -1, bestScore = INT32_MAX;
            for (int jj = 0; jj < T; jj++) {
                if (wishLockedN(p, i, jj) || a[(size_t)i * T + jj] == k || p.extBanned(i, jj, k)) continue;
                int score = coverageShortageCostN(p, a, jj, a[(size_t)i * T + jj]) + rnInt(rng, 3);
                if (score < bestScore) { bestScore = score; bestJ = jj; }
            }
            if (bestJ < 0) break;
            int old = a[(size_t)i * T + bestJ];
            a[(size_t)i * T + bestJ] = k;
            if (old >= 0 && old < K) counts[(size_t)i * K + old]--;
            counts[(size_t)i * K + k]++;
            changed++; need--;
        }
    }
    return changed;
}

// ============ [第2期 Stage8] ALNS チャンク統合 ============
// runAlns の反復ループ（V6NativeOptimizer 404-597）を 1チャンク=N反復で C++ 内完走する。
// Kotlin 保持: restart境界(perturb+hf67入口)・時間/キャンセル・進捗/liveBest・2層番兵。
// 状態は AlnsState がチャンクを跨いで保持（GLS・適応重み・Lam温度・best・停滞カウンタ）。
// 温度/GD水位の frac はチャンク単位で固定（200反復≒ms級のため clock 粒度の意味差は無視できる）。

int rouletteSelectN(const double* w, int n, std::mt19937_64& rng) {
    double sum = 0.0;
    for (int i = 0; i < n; i++) sum += w[i];
    if (sum <= 0.0) return rnInt(rng, n);
    double r = ((double)(rng() >> 11) * 0x1.0p-53) * sum;
    for (int i = 0; i < n; i++) { r -= w[i]; if (r <= 0.0) return i; }
    return n - 1;
}
int thompsonSelectN(const double* w, int n, long long iter, std::mt19937_64& rng) {
    double sigma = 0.5 / std::sqrt(1.0 + (double)iter / 500.0);
    int bestOp = 0;
    double bestSample = -1e300;
    for (int k = 0; k < n; k++) {
        double u1 = (double)(rng() >> 11) * 0x1.0p-53;
        if (u1 < 1e-9) u1 = 1e-9;
        double u2 = (double)(rng() >> 11) * 0x1.0p-53;
        double g = std::sqrt(-2.0 * std::log(u1)) * std::cos(2.0 * 3.14159265358979323846 * u2);
        double s = w[k] + g * sigma;
        if (s > bestSample) { bestSample = s; bestOp = k; }
    }
    return bestOp;
}
inline double greatDelugeLevelN(double initial, double best, double frac) {
    if (frac < 0.0) frac = 0.0;
    if (frac > 1.0) frac = 1.0;
    return best + (initial - best) * frac;
}

constexpr long long GLS_TRIGGER_N = 200;
constexpr int GLS_DECAY_EVERY_N = 256;

struct AlnsState {
    const MagiProblem& p;
    SaChunk st;                  // cur 盤面＋counts＋生スコア（差分維持）
    GlsPenaltyN gls;
    double curAug = 0.0;
    std::vector<int> bestSol;
    long long bestScore;
    double opW[7] = {1, 1, 1, 1, 1, 1, 1};
    double opScore[7] = {0, 0, 0, 0, 0, 0, 0};
    int opCnt[7] = {0, 0, 0, 0, 0, 0, 0};
    int sinceUpdate = 0;
    double lamTemp, lamAcc = 0.44;
    double gdInitial;
    long long itersRestart = 0, itersSinceImprove = 0;
    int acceptMode;              // 0=SA, 1=GD, 2=LAM
    int opSelectMode;            // 0=roulette, 1=thompson
    double explore;
    std::vector<int> vioCells;
    std::vector<int> scratch, diffFlat, diffOld;

    AlnsState(const MagiProblem& prob, const int* cur, uint64_t seed, int accept, int opSel, double expl)
        : p(prob), st(prob, cur, seed), gls(prob.S, prob.T, prob.K),
          bestSol(cur, cur + (size_t)prob.S * prob.T),
          acceptMode(accept), opSelectMode(opSel), explore(expl) {
        bestScore = st.score;
        gdInitial = (double)st.score;
        lamTemp = expl > 1.0 ? expl : 1.0;
        scratch.resize((size_t)prob.S * prob.T);
        diffFlat.resize((size_t)prob.S * prob.T);
        diffOld.resize((size_t)prob.S * prob.T);
    }

    void lamUpdate(bool accepted, double frac) {
        lamAcc = 0.97 * lamAcc + 0.03 * (accepted ? 1.0 : 0.0);
        double target = frac > 0.85 ? 0.44 : (frac > 0.15 ? 0.44 * (frac - 0.15) / 0.70 : 0.0);
        lamTemp *= (lamAcc > target) ? 0.998 : 1.002;
        if (lamTemp < 0.03) lamTemp = 0.03;
        if (lamTemp > 4.0) lamTemp = 4.0;
    }
};

// 1チャンク＝iters 反復。戻り out[6]: [status, curScore, bestScore, bestImproved, itersDone, kicks]。
// status: 0=OK / 1=cur整合性NG / 2=best整合性NG（Kotlin側が破棄・NativeGate退化）。
void runAlnsChunk(AlnsState& s, int iters, double frac, long long out[6]) {
    const MagiProblem& p = s.p;
    const int S = p.S, T = p.T, K = p.K;
    auto& st = s.st;
    auto& rng = st.rng;
    long long curScore = st.score;
    bool bestImproved = false;

    // 違反セル hint はチャンク頭で更新（Kotlin の 200反復周期 curReport 更新に対応）。
    collectViolationCells(p, st.a.data(), s.vioCells);

    for (int it = 0; it < iters; it++) {
        int op = s.opSelectMode == 1 ? thompsonSelectN(s.opW, 7, s.itersRestart, rng)
                                     : rouletteSelectN(s.opW, 7, rng);
        long long globalHard = s.bestScore / SCORE_HARD_UNIT;
        long long curHard = curScore / SCORE_HARD_UNIT;
        double softFocusProb = globalHard == 0 ? 0.30 : 0.15;
        if (curHard <= globalHard && st.nextDouble() < softFocusProb) op = 5;
        double temp = s.acceptMode == 2 ? s.lamTemp
                      : (frac * s.explore > 0.03 ? frac * s.explore : 0.03);
        double gdLevel = s.acceptMode == 1 ? greatDelugeLevelN(s.gdInitial, (double)s.bestScore, frac) : 0.0;
        double reward = 0.2;
        bool armed = false;         // opScore/opCnt を更新するか（Kotlin: op0-2=常時 / op3-6=moved時のみ）

        st.beginMove();
        if (op >= 3 && op <= 6) {
            bool moved = false;
            long long ns = curScore;
            double moveAug = 0.0;
            if (op == 3 && S > 0 && T >= 2) {           // swapWithinStaff
                int i = rnInt(rng, S);
                int ja = rnInt(rng, T), jb = rnInt(rng, T);
                if (ja == jb) jb = (jb + 1) % T;
                if (!wishLockedN(p, i, ja) && !wishLockedN(p, i, jb)) {
                    int ka = st.a[(size_t)i * T + ja], kb = st.a[(size_t)i * T + jb];
                    if (ka != kb && !p.extBanned(i, ja, kb) && !p.extBanned(i, jb, ka)) {
                        st.deltaApply(i, ja, kb); st.deltaApply(i, jb, ka);
                        moveAug = s.gls.moveAug(i, ja, ka, kb) + s.gls.moveAug(i, jb, kb, ka);
                        ns = st.score; moved = true;
                    }
                }
            } else if (op == 4 && S > 0 && T > 0) {     // randomAllowedCell
                int i = rnInt(rng, S), j = rnInt(rng, T);
                if (!wishLockedN(p, i, j)) {
                    const auto& allowed = p.allowed[i];
                    if (!allowed.empty()) {
                        int oldK = st.a[(size_t)i * T + j];
                        int nw = allowed[rnInt(rng, (int)allowed.size())];
                        if (nw != oldK && !p.extBanned(i, j, nw)) {
                            st.deltaApply(i, j, nw);
                            moveAug = s.gls.moveAug(i, j, oldK, nw);
                            ns = st.score; moved = true;
                        }
                    }
                }
            } else if (op == 5) {                        // targeted single-cell repair
                Fix fix = findTargetedFixN(p, st, rng);
                if (fix.ok()) {
                    int oldK = st.a[(size_t)fix.i * T + fix.j];
                    if (fix.k != oldK && !p.extBanned(fix.i, fix.j, fix.k)) {
                        st.deltaApply(fix.i, fix.j, fix.k);
                        moveAug = s.gls.moveAug(fix.i, fix.j, oldK, fix.k);
                        ns = st.score; moved = true;
                    }
                }
            } else if (op == 6 && S >= 2 && T > 0) {     // swapTwoStaffSameDay
                int j = rnInt(rng, T);
                int i1 = rnInt(rng, S), i2 = rnInt(rng, S);
                if (i2 == i1) i2 = (i2 + 1) % S;
                if (!wishLockedN(p, i1, j) && !wishLockedN(p, i2, j)) {
                    int k1 = st.a[(size_t)i1 * T + j], k2 = st.a[(size_t)i2 * T + j];
                    if (k1 != k2 && p.pl(i1, k2) && p.pl(i2, k1) && !p.extBanned(i1, j, k2) && !p.extBanned(i2, j, k1)) {
                        st.deltaApply(i1, j, k2); st.deltaApply(i2, j, k1);
                        moveAug = s.gls.moveAug(i1, j, k1, k2) + s.gls.moveAug(i2, j, k2, k1);
                        ns = st.score; moved = true;
                    }
                }
            }
            if (moved) {
                bool improvedCur = ns < curScore;
                bool accepted = improvedCur ||
                    glsAcceptN(ns, curScore, moveAug, s.curAug, s.acceptMode, temp, gdLevel, st.nextDouble());
                if (s.acceptMode == 2) s.lamUpdate(accepted, frac);
                if (accepted) {
                    curScore = ns;
                    s.curAug += moveAug;
                    if (ns < s.bestScore) {
                        std::memcpy(s.bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                        s.bestScore = ns;
                        s.itersSinceImprove = 0;
                        bestImproved = true;
                        reward = 4.0;
                    } else reward = improvedCur ? 2.0 : 1.0;
                } else st.rollbackMove();
                armed = true;
            }
        } else {
            // ── copy系(op0-2): scratch へ修復を適用し、差分だけ deltaApply ──
            std::memcpy(s.scratch.data(), st.a.data(), sizeof(int) * (size_t)S * T);
            switch (op) {
                case 0: if (T > 0) destroyRepairDayAtN(p, s.scratch.data(), rnInt(rng, T), rng); break;
                case 1: if (S > 0) destroyRepairStaffAtN(p, s.scratch.data(), rnInt(rng, S), rng); break;
                default: destroyRepairViolationsN(p, s.scratch.data(), s.vioCells, rng); break;
            }
            if (s.itersRestart % 7 == 0 && curHard > 0) hf67HardRepairN(p, s.scratch.data(), rng);
            int nDiffs = 0;
            bool banHit = false;   // 修復が拡張希望の禁止を置いた候補は丸ごと捨てる（修復器側でも避けている＝多重防御）
            for (int f = 0; f < S * T; f++) {
                if (st.a[(size_t)f] != s.scratch[(size_t)f]) {
                    s.diffFlat[nDiffs] = f;
                    s.diffOld[nDiffs] = st.a[(size_t)f];
                    if (p.extBanned(f / T, f % T, s.scratch[(size_t)f])) banHit = true;
                    nDiffs++;
                }
            }
            // 捨てた候補は受理も学習（curAug・reward・lamUpdate）もしない（Kotlin の extBad と同じ）。
            if (banHit) nDiffs = 0;
            double moveAug = 0.0;
            for (int d = 0; d < nDiffs; d++) {
                int f = s.diffFlat[d];
                moveAug += s.gls.moveAug(f / T, f % T, s.diffOld[d], s.scratch[(size_t)f]);
                st.deltaApply(f / T, f % T, s.scratch[(size_t)f]);
            }
            long long ns = st.score;
            bool improvedCur = ns < curScore;
            bool accepted = !banHit && (improvedCur ||
                glsAcceptN(ns, curScore, moveAug, s.curAug, s.acceptMode, temp, gdLevel, st.nextDouble()));
            if (s.acceptMode == 2 && !banHit) s.lamUpdate(accepted, frac);
            if (accepted) {
                curScore = ns;
                s.curAug += moveAug;
                if (ns < s.bestScore) {
                    std::memcpy(s.bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                    s.bestScore = ns;
                    s.itersSinceImprove = 0;
                    bestImproved = true;
                    reward = 4.0;
                } else reward = improvedCur ? 2.0 : 1.0;
            } else st.rollbackMove();
            armed = true;
        }
        st.commitMove();
        if (armed) { s.opScore[op] += reward; s.opCnt[op]++; }

        // GLS キック（停滞 GLS_TRIGGER 超・50反復毎）＋ 256キック毎の減衰。
        if (s.itersSinceImprove > GLS_TRIGGER_N && s.itersRestart % 50 == 0) {
            collectViolationCells(p, st.a.data(), s.vioCells);
            if (s.gls.penalizeWorst(st.a.data(), s.vioCells)) {
                s.curAug += s.gls.lambda;
                if (s.gls.kicks % GLS_DECAY_EVERY_N == 0) { s.gls.decay(); s.curAug = s.gls.augment(st.a.data()); }
            }
        }
        // 適応重みの更新（64反復毎・反応係数0.2・下限0.05）。
        if (++s.sinceUpdate >= 64) {
            for (int k = 0; k < 7; k++) {
                if (s.opCnt[k] > 0) {
                    s.opW[k] = 0.8 * s.opW[k] + 0.2 * (s.opScore[k] / s.opCnt[k]);
                    if (s.opW[k] < 0.05) s.opW[k] = 0.05;
                }
                s.opScore[k] = 0.0; s.opCnt[k] = 0;
            }
            s.sinceUpdate = 0;
        }
        s.itersRestart++;
        s.itersSinceImprove++;
        if (bestImproved && s.itersSinceImprove == 1) { /* 直前反復で更新済み＝カウンタは0起点 */ }
    }

    // ---- 番兵1層目: チャンク末尾の自己整合検査（差分スコア==フル再計算）----
    long long full = fullEvalCombined(p, st.a.data());
    long long status = 0;
    if (full != curScore || curScore != st.score) status = 1;
    else if (bestImproved && fullEvalCombined(p, s.bestSol.data()) != s.bestScore) status = 2;

    out[0] = status;
    out[1] = curScore;
    out[2] = s.bestScore;
    out[3] = bestImproved ? 1 : 0;
    out[4] = iters;
    out[5] = s.gls.kicks;
}

// ============================================================================
// [Stage10/第3期] hf80PostPolish（最終研磨）の C++ チャンク。
// Kotlin SearchPolish.hf80PostPolish と同一のオペ構成(11-way: 0=単一セル/
// 1=行内2日swap/2=同日2者swap/3..8=targetedFix/9-10=copy系DR+hard時hf67)・
// 同一受理(best-hard ゲート＋SA temp0.15固定)・keep-best。GLS/適応重みは無し
// (Kotlin 側に無いため)。番兵1層目=チャンク末尾の自己整合（差分スコア==フル再計算）。
// 2層目は Kotlin 側（best 改善チャンクの盤面を Evaluator.fullEval で Long== 照合）。
// ============================================================================
struct PolishState {
    const MagiProblem& p;
    SaChunk st;                         // cur 盤面＋差分スコア維持
    std::vector<int> bestSol;
    long long bestScore;
    std::vector<int> vioCells;          // 修復 hint（best 盤面の違反セル=Kotlin の bestReport.violations 相当）
    std::vector<int> scratch, diffFlat, diffOld;
    std::vector<int> pinRoom;           // S*K: 下限＝上限の回数固定が入力の盤面で目標から離れている数（固定でなければ -1）。空＝番なし（Kotlin の PinGuard）

    void keepPins() {
        pinRoom.assign((size_t)p.S * p.K, -1);
        for (size_t x = 0; x < pinRoom.size(); x++)
            if (p.rangeLo[x] == p.rangeHi[x] && p.rangeLo[x] != INT32_MIN && p.rangeHi[x] != INT32_MAX) pinRoom[x] = std::abs(st.ssn[x] - p.rangeLo[x]);
    }
    // いまの手（beginMove から）で動いた人の固定が、どれも目標から遠ざかっていないか
    bool pinsHold() const {
        if (pinRoom.empty()) return true;
        for (const auto& c : st.cellTrail)
            for (size_t x = (size_t)c[0] * p.K, e = x + p.K; x < e; x++)
                if (pinRoom[x] >= 0 && std::abs(st.ssn[x] - p.rangeLo[x]) > pinRoom[x]) return false;
        return true;
    }

    PolishState(const MagiProblem& prob, const int* cur, uint64_t seed)
        : p(prob), st(prob, cur, seed),
          bestSol(cur, cur + (size_t)prob.S * prob.T) {
        bestScore = st.score;
        scratch.resize((size_t)prob.S * prob.T);
        diffFlat.resize((size_t)prob.S * prob.T);
        diffOld.resize((size_t)prob.S * prob.T);
        // [全体計算の最小化] hint は best 盤面基準で、best 改善時にのみ変わる。生成時に1回収集し、
        // 以後は runPolishChunk 内の best 改善時のみ更新（旧: 毎チャンク頭の全面スキャン＝冗長）。
        collectViolationCells(p, bestSol.data(), vioCells);
    }
};

// V6SearchOperators.acceptWorseScore(temp=0.15) と同式: hard +2 超は却下、
// Δ<=0 受理、それ以外 exp(-Δ/(200*0.15)) = exp(-Δ/30)。
inline bool polishAcceptN(long long ns, long long cur, double u01) {
    // [3.213.0見落とし修正] Kotlin側(acceptWorseScore)と同じく2*SCORE_HARD_UNIT(=2e9)へ同期。
    if (ns > cur + ACCEPT_REJECT_DELTA) return false;
    long long d = ns - cur;
    if (d <= 0) return true;
    return u01 < std::exp(-(double)d / 30.0);
}

// 1チャンク＝iters 反復。out[5]: [status, curScore, bestScore, bestImproved, itersDone]。
// status: 0=OK / 1=cur整合性NG / 2=best整合性NG（Kotlin 側が破棄・NativeGate 退化）。
void runPolishChunk(PolishState& s, int iters, long long out[5]) {
    const MagiProblem& p = s.p;
    const int S = p.S, T = p.T;
    auto& st = s.st;
    auto& rng = st.rng;
    long long curScore = st.score;
    bool bestImproved = false;
    // hint(vioCells) は PolishState 生成時＋best 改善時に更新済み（Kotlin の bestReport 相当＝同源・同鮮度）。

    for (int it = 0; it < iters; it++) {
        long long curHard = curScore / SCORE_HARD_UNIT;
        long long bestHard = s.bestScore / SCORE_HARD_UNIT;
        int op = rnInt(rng, 11);
        st.beginMove();
        if (op <= 8) {
            // ── 単一/2セルの直接評価オペ（3..8 は targetedFix の6スロット＝Kotlin と同比率）──
            bool moved = false;
            if (op == 0 && S > 0 && T > 0) {            // random allowed single cell
                int i = rnInt(rng, S), j = rnInt(rng, T);
                if (!wishLockedN(p, i, j)) {
                    const auto& allowed = p.allowed[i];   // 置けるシフト（個人上限0を除く）＝Kotlin の allowedShiftsForStaff と同じ
                    if (!allowed.empty()) {
                        int oldK = st.a[(size_t)i * T + j];
                        int nw = allowed[rnInt(rng, (int)allowed.size())];
                        if (nw != oldK && !p.extBanned(i, j, nw)) { st.deltaApply(i, j, nw); moved = true; }
                    }
                }
            } else if (op == 1 && S > 0 && T >= 2) {    // swap two days within one staff row
                int i = rnInt(rng, S);
                int ja = rnInt(rng, T), jb = rnInt(rng, T);
                if (ja == jb) jb = (jb + 1) % T;
                if (!wishLockedN(p, i, ja) && !wishLockedN(p, i, jb)) {
                    int ka = st.a[(size_t)i * T + ja], kb = st.a[(size_t)i * T + jb];
                    if (ka != kb && !p.extBanned(i, ja, kb) && !p.extBanned(i, jb, ka)) {
                        st.deltaApply(i, ja, kb); st.deltaApply(i, jb, ka);
                        moved = true;
                    }
                }
            } else if (op == 2 && S >= 2 && T > 0) {    // swap two staff on same day (coverage-neutral)
                int j = rnInt(rng, T);
                int i1 = rnInt(rng, S), i2 = rnInt(rng, S);
                if (i2 == i1) i2 = (i2 + 1) % S;
                if (!wishLockedN(p, i1, j) && !wishLockedN(p, i2, j)) {
                    int k1 = st.a[(size_t)i1 * T + j], k2 = st.a[(size_t)i2 * T + j];
                    if (k1 != k2 && p.pl(i1, k2) && p.pl(i2, k1) && !p.extBanned(i1, j, k2) && !p.extBanned(i2, j, k1)) {
                        st.deltaApply(i1, j, k2); st.deltaApply(i2, j, k1);
                        moved = true;
                    }
                }
            } else if (op >= 3) {                        // targeted single-cell fix
                Fix fix = findTargetedFixN(p, st, rng);
                if (fix.ok()) {
                    int oldK = st.a[(size_t)fix.i * T + fix.j];
                    if (fix.k != oldK && !p.extBanned(fix.i, fix.j, fix.k)) { st.deltaApply(fix.i, fix.j, fix.k); moved = true; }
                }
            }
            if (moved) {
                long long ns = st.score;
                if (s.pinsHold() && ns / SCORE_HARD_UNIT <= bestHard && (ns < curScore || polishAcceptN(ns, curScore, st.nextDouble()))) {
                    curScore = ns;
                    if (ns < s.bestScore) {
                        std::memcpy(s.bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                        s.bestScore = ns; bestImproved = true;
                        collectViolationCells(p, st.a.data(), s.vioCells);   // hint を新 best で更新（Kotlin の bestReport 更新と同鮮度）
                    }
                } else st.rollbackMove();
            }
        } else {
            // ── copy系 op9-10: violations 50% / day 50%、hard>0 なら hf67（Kotlin と同一条件）──
            std::memcpy(s.scratch.data(), st.a.data(), sizeof(int) * (size_t)S * T);
            if (rnInt(rng, 2) == 0) destroyRepairViolationsN(p, s.scratch.data(), s.vioCells, rng);
            else if (T > 0) destroyRepairDayAtN(p, s.scratch.data(), rnInt(rng, T), rng);
            if (curHard > 0) hf67HardRepairN(p, s.scratch.data(), rng);
            int nDiffs = 0;
            bool banHit = false;
            for (int f = 0; f < S * T; f++) {
                if (st.a[(size_t)f] != s.scratch[(size_t)f]) {
                    s.diffFlat[nDiffs] = f; s.diffOld[nDiffs] = st.a[(size_t)f]; nDiffs++;
                    if (p.extBanned(f / T, f % T, s.scratch[(size_t)f])) banHit = true;
                }
            }
            if (banHit) nDiffs = 0;
            for (int d = 0; d < nDiffs; d++) { int f = s.diffFlat[d]; st.deltaApply(f / T, f % T, s.scratch[(size_t)f]); }
            long long ns = st.score;
            if (s.pinsHold() && ns / SCORE_HARD_UNIT <= bestHard && (ns < curScore || polishAcceptN(ns, curScore, st.nextDouble()))) {
                curScore = ns;
                if (ns < s.bestScore) {
                    std::memcpy(s.bestSol.data(), st.a.data(), sizeof(int) * (size_t)S * T);
                    s.bestScore = ns; bestImproved = true;
                    collectViolationCells(p, st.a.data(), s.vioCells);
                }
            } else st.rollbackMove();
        }
        st.commitMove();
    }

    // ---- 番兵1層目: チャンク末尾の自己整合検査（差分スコア==フル再計算）----
    long long full = fullEvalCombined(p, st.a.data());
    long long status = 0;
    if (full != curScore || curScore != st.score) status = 1;
    else if (bestImproved && fullEvalCombined(p, s.bestSol.data()) != s.bestScore) status = 2;

    out[0] = status;
    out[1] = curScore;
    out[2] = s.bestScore;
    out[3] = bestImproved ? 1 : 0;
    out[4] = iters;
}

// ============================================================================
// 膜の細胞 LNS（Kotlin `MembraneCellLns.solveCell` の焼きなましを同じ手順で。docs/delta_cpp_unification.md 付録 C）。
// 乱数は java.util.Random と同じ 48 ビット線形合同法（Kotlin `JavaLcg` と同じ列）。手・受理・最良の写し方は Kotlin と同じ順で、
// 同じ種なら同じ盤面を返す（`runner_hash`・`MembraneNativeParityTest` で照合）。外側（細胞の選び方・チェッカーでの採否）は Kotlin。
// ============================================================================
struct JavaLcgN {
    uint64_t s;   // 内部状態（下位 48 ビット）
    static constexpr uint64_t MUL = 0x5DEECE66DULL, ADD = 0xBULL, MASK = (1ULL << 48) - 1;
    int next(int bits) { s = (s * MUL + ADD) & MASK; return (int)(uint32_t)(s >> (48 - bits)); }
    int nextInt(int bound) {
        int r = next(31);
        const int m = bound - 1;
        if ((bound & m) == 0) return (int)(((int64_t)bound * (int64_t)r) >> 31);
        for (int u = r; (int32_t)((uint32_t)u - (uint32_t)(r = u % bound) + (uint32_t)m) < 0; u = next(31)) {}
        return r;
    }
    double nextDouble() { return (double)(((int64_t)next(26) << 27) + next(27)) * 0x1.0p-53; }
};

struct MembraneCellN {
    const MagiProblem& p;
    SaChunk st;
    std::vector<int> cell, freeI, freeJ, best;
    JavaLcgN rng;
    double temp, cool;
    long long cur, bestScore;
    bool hasBest = false;
    MembraneCellN(const MagiProblem& prob, const int* board, const int* cellIdx, int n, uint64_t rngState, double tempStart, double coolRate)
        : p(prob), st(prob, board, 1), cell(cellIdx, cellIdx + n), rng{rngState & JavaLcgN::MASK}, temp(tempStart), cool(coolRate) {
        for (int i : cell) for (int j = 0; j < p.T; j++) if (!wishLockedN(p, i, j)) { freeI.push_back(i); freeJ.push_back(j); }
        cur = bestScore = st.score;
    }
    bool mayPlaceAt(int i, int j, int k) const { return p.pl(i, k) && !p.extBanned(i, j, k); }
    bool accept(long long delta) {
        if (delta <= 0) return true;
        if (delta >= SCORE_HARD_UNIT) return false;   // 必須が増える手は取らない
        return rng.nextDouble() < std::exp((double)(-delta) / temp);
    }
    // iters 反復を回す（Kotlin の 1 反復と同じ順で乱数を引く）。
    void run(int iters) {
        const int T = p.T, K = p.K, n = (int)cell.size(), nf = (int)freeI.size();
        for (int it = 0; it < iters; it++) {
            temp *= cool;
            if (rng.nextInt(4) != 0) {
                const int j = rng.nextInt(T);
                const int a = cell[(size_t)rng.nextInt(n)], b = cell[(size_t)rng.nextInt(n)];
                if (a == b || wishLockedN(p, a, j) || wishLockedN(p, b, j)) continue;
                const int ka = st.a[(size_t)a * T + j], kb = st.a[(size_t)b * T + j];
                if (ka == kb || !mayPlaceAt(a, j, kb) || !mayPlaceAt(b, j, ka)) continue;
                st.beginMove();
                st.deltaApply(a, j, kb); st.deltaApply(b, j, ka);
                if (accept(st.score - cur)) { st.commitMove(); cur = st.score; }
                else { st.rollbackMove(); cur = st.score; }
            } else {
                const int f = rng.nextInt(nf);
                const int i = freeI[(size_t)f], j = freeJ[(size_t)f];
                const int k = rng.nextInt(K), old = st.a[(size_t)i * T + j];
                if (k == old || !mayPlaceAt(i, j, k)) continue;
                st.beginMove();
                st.deltaApply(i, j, k);
                if (accept(st.score - cur)) { st.commitMove(); cur = st.score; }
                else { st.rollbackMove(); cur = st.score; }
            }
            if (cur < bestScore) {
                bestScore = cur;
                if (!hasBest) { best = st.a; hasBest = true; }
                else for (int i : cell) std::memcpy(&best[(size_t)i * T], &st.a[(size_t)i * T], sizeof(int) * (size_t)T);
            }
        }
    }
    // 1 段目の番兵: いまの盤面と最良の差分の点数が全体評価と同じか。
    bool consistent() const {
        if (fullEvalCombined(p, st.a.data()) != cur || cur != st.score) return false;
        return !hasBest || fullEvalCombined(p, best.data()) == bestScore;
    }
};

// ---- JNI 平坦データの読み取りヘルパ ----
#ifndef MAGI_HOST_TEST
std::vector<int> readIntArray(JNIEnv* env, jintArray arr) {
    jsize n = env->GetArrayLength(arr);
    std::vector<int> v((size_t)n);
    if (n > 0) env->GetIntArrayRegion(arr, 0, n, reinterpret_cast<jint*>(v.data()));
    return v;
}
#endif

}  // namespace

#ifndef MAGI_HOST_TEST
extern "C" JNIEXPORT jint JNICALL
Java_com_magi_app_v6_NativeBridge_nativeAbiVersion(JNIEnv*, jclass) {
    return 16;   // 16＝局所研磨の回数の固定の番（nativePolishCreate の keepPins）。15＝全員がそろう日（cons 末尾の [nAh,(g,nx,x*,nw,(a,b,req)*)*]・族別の量が 24）。14＝指定シフト以外の日（cons 末尾の [nFd,(g,nx,x*,nw,(a,b,req)*)*]・族別の量が 23）。13＝シフトの間隔（cons 末尾の [nGap,(si,days)*]・族別の量が 22）。12＝日の上限 0 で置かないセル（cons 末尾の [nCap,(i,j,k)*]）。11＝膜の細胞 LNS（nativeMembrane*）。10＝nativeFullEval が族別の量も返す（MAGI-003）
}

// 膜の細胞 LNS の 1 細胞ぶん（Kotlin MembraneCellLns.solveCell）。cell＝細胞の職員、rngState＝JavaLcg の内部状態。0=失敗。
extern "C" JNIEXPORT jlong JNICALL
Java_com_magi_app_v6_NativeBridge_nativeMembraneCreate(
    JNIEnv* env, jclass, jlong problemHandle, jintArray boardArr, jintArray cellArr, jlong rngState, jdouble tempStart, jdouble cool) {
    auto* p = reinterpret_cast<MagiProblem*>(problemHandle);
    if (p == nullptr) return 0;
    std::vector<int> board = readIntArray(env, boardArr), cell = readIntArray(env, cellArr);
    if ((int)board.size() != p->S * p->T || cell.empty()) return 0;
    for (int i : cell) if (i < 0 || i >= p->S) return 0;
    auto* m = new MembraneCellN(*p, board.data(), cell.data(), (int)cell.size(), (uint64_t)rngState, tempStart, cool);
    if (m->freeI.size() < 2) { delete m; return 0; }
    return reinterpret_cast<jlong>(m);
}

extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeMembraneDestroy(JNIEnv*, jclass, jlong handle) {
    delete reinterpret_cast<MembraneCellN*>(handle);
}

// iters 反復。戻り値 long[5]=[status(0=整合/1=不整合/3=引数), rngState, cur, bestScore, hasBest]。check=1 で末尾に 1 段目の番兵。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativeMembraneRun(JNIEnv* env, jclass, jlong handle, jint iters, jint check) {
    jlongArray outArr = env->NewLongArray(5);
    jlong jv[5] = {3, 0, -1, -1, 0};
    auto* m = reinterpret_cast<MembraneCellN*>(handle);
    if (m != nullptr && iters >= 0) {
        m->run((int)iters);
        jv[0] = (check != 0 && !m->consistent()) ? 1 : 0;
        jv[1] = (jlong)m->rng.s; jv[2] = (jlong)m->cur; jv[3] = (jlong)m->bestScore; jv[4] = m->hasBest ? 1 : 0;
    }
    env->SetLongArrayRegion(outArr, 0, 5, jv);
    return outArr;
}

// 最良の盤面（S*T）。最良が無ければ false。
extern "C" JNIEXPORT jboolean JNICALL
Java_com_magi_app_v6_NativeBridge_nativeMembraneRead(JNIEnv* env, jclass, jlong handle, jintArray outArr) {
    auto* m = reinterpret_cast<MembraneCellN*>(handle);
    if (m == nullptr || !m->hasBest || env->GetArrayLength(outArr) != (jsize)m->best.size()) return JNI_FALSE;
    env->SetIntArrayRegion(outArr, 0, (jsize)m->best.size(), reinterpret_cast<const jint*>(m->best.data()));
    return JNI_TRUE;
}

// [Stage8] ALNS チャンク状態の生成。problem ハンドル＋初期盤面 cur から AlnsState を作る。
// accept: 0=SA 1=GreatDeluge 2=LamAdaptive / opSel: 0=roulette 1=thompson。0=失敗。
extern "C" JNIEXPORT jlong JNICALL
Java_com_magi_app_v6_NativeBridge_nativeAlnsCreate(
    JNIEnv* env, jclass, jlong problemHandle, jintArray curArr,
    jlong seed, jint accept, jint opSel, jdouble explore) {
    auto* p = reinterpret_cast<MagiProblem*>(problemHandle);
    if (p == nullptr) return 0;
    jsize n = env->GetArrayLength(curArr);
    if (n != p->S * p->T) return 0;
    std::vector<int> cur((size_t)n);
    env->GetIntArrayRegion(curArr, 0, n, reinterpret_cast<jint*>(cur.data()));
    auto* s = new AlnsState(*p, cur.data(), (uint64_t)seed, (int)accept, (int)opSel, (double)explore);
    return reinterpret_cast<jlong>(s);
}

extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeAlnsDestroy(JNIEnv*, jclass, jlong handle) {
    delete reinterpret_cast<AlnsState*>(handle);
}

// [Stage8] 1チャンク実行。戻り値 long[6]=[status, curScore, bestScore, bestImproved, iters, kicks]。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativeAlnsChunk(
    JNIEnv* env, jclass, jlong handle, jint iters, jdouble frac) {
    jlongArray outArr = env->NewLongArray(6);
    long long out[6] = {3, -1, -1, 0, 0, 0};
    auto* s = reinterpret_cast<AlnsState*>(handle);
    if (s != nullptr && iters > 0) runAlnsChunk(*s, (int)iters, (double)frac, out);
    jlong jv[6];
    for (int x = 0; x < 6; x++) jv[x] = (jlong)out[x];
    env->SetLongArrayRegion(outArr, 0, 6, jv);
    return outArr;
}

// [Stage8] best/cur 盤面の読み出し（which: 0=best, 1=cur）。S*T の配列へ書き込む。
extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeAlnsRead(
    JNIEnv* env, jclass, jlong handle, jint which, jintArray outArr) {
    auto* s = reinterpret_cast<AlnsState*>(handle);
    if (s == nullptr) return;
    jsize n = env->GetArrayLength(outArr);
    if (n != s->p.S * s->p.T) return;
    const int* src = which == 0 ? s->bestSol.data() : s->st.a.data();
    env->SetIntArrayRegion(outArr, 0, n, reinterpret_cast<const jint*>(src));
}

// [Stage10] Polish チャンク状態の生成（problemHandle＋初期盤面）。0=失敗。
extern "C" JNIEXPORT jlong JNICALL
Java_com_magi_app_v6_NativeBridge_nativePolishCreate(
    JNIEnv* env, jclass, jlong problemHandle, jintArray curArr, jlong seed, jboolean keepPins) {
    auto* p = reinterpret_cast<MagiProblem*>(problemHandle);
    if (p == nullptr) return 0;
    jsize n = env->GetArrayLength(curArr);
    if (n != p->S * p->T) return 0;
    std::vector<int> cur((size_t)n);
    env->GetIntArrayRegion(curArr, 0, n, reinterpret_cast<jint*>(cur.data()));
    auto* s = new PolishState(*p, cur.data(), (uint64_t)seed);
    if (keepPins) s->keepPins();
    return reinterpret_cast<jlong>(s);
}

extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativePolishDestroy(JNIEnv*, jclass, jlong handle) {
    delete reinterpret_cast<PolishState*>(handle);
}

// [Stage10] 1チャンク実行。戻り値 long[5]=[status, curScore, bestScore, bestImproved, iters]。status!=0 で退化。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativePolishChunk(JNIEnv* env, jclass, jlong handle, jint iters) {
    jlongArray outArr = env->NewLongArray(5);
    long long out[5] = {3, -1, -1, 0, 0};
    auto* s = reinterpret_cast<PolishState*>(handle);
    if (s != nullptr && iters > 0) runPolishChunk(*s, (int)iters, out);
    jlong jv[5];
    for (int x = 0; x < 5; x++) jv[x] = (jlong)out[x];
    env->SetLongArrayRegion(outArr, 0, 5, jv);
    return outArr;
}

// [Stage10] best/cur 盤面の読み出し（which: 0=best, 1=cur）。S*T の配列へ書き込む。
extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativePolishRead(
    JNIEnv* env, jclass, jlong handle, jint which, jintArray outArr) {
    auto* s = reinterpret_cast<PolishState*>(handle);
    if (s == nullptr) return;
    jsize n = env->GetArrayLength(outArr);
    if (n != s->p.S * s->p.T) return;
    const int* src = which == 0 ? s->bestSol.data() : s->st.a.data();
    env->SetIntArrayRegion(outArr, 0, n, reinterpret_cast<const jint*>(src));
}

// [Stage11] LAHC チャンク状態の生成（problemHandle＋PhaseB 入口の best 盤面＋lahcLen）。0=失敗。
extern "C" JNIEXPORT jlong JNICALL
Java_com_magi_app_v6_NativeBridge_nativeLahcCreate(
    JNIEnv* env, jclass, jlong problemHandle, jintArray boardArr, jlong seed, jint lahcLen) {
    auto* p = reinterpret_cast<MagiProblem*>(problemHandle);
    if (p == nullptr || lahcLen < 1) return 0;
    jsize n = env->GetArrayLength(boardArr);
    if (n != p->S * p->T) return 0;
    std::vector<int> board((size_t)n);
    env->GetIntArrayRegion(boardArr, 0, n, reinterpret_cast<jint*>(board.data()));
    auto* s = new LahcState(*p, board.data(), (uint64_t)seed, (int)lahcLen);
    return reinterpret_cast<jlong>(s);
}

extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeLahcDestroy(JNIEnv*, jclass, jlong handle) {
    delete reinterpret_cast<LahcState*>(handle);
}

// [Stage11] 1チャンク実行。戻り値 long[5]=[status, curScore, bestScore, bestImproved, iters]。status!=0 で退化。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativeLahcChunk(JNIEnv* env, jclass, jlong handle, jint iters) {
    jlongArray outArr = env->NewLongArray(5);
    long long out[5] = {3, -1, -1, 0, 0};
    auto* s = reinterpret_cast<LahcState*>(handle);
    if (s != nullptr && iters > 0) runLahcChunk(*s, (int)iters, out);
    jlong jv[5];
    for (int x = 0; x < 5; x++) jv[x] = (jlong)out[x];
    env->SetLongArrayRegion(outArr, 0, 5, jv);
    return outArr;
}

// [Stage11] best/cur 盤面の読み出し（which: 0=best, 1=cur）。
extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeLahcRead(
    JNIEnv* env, jclass, jlong handle, jint which, jintArray outArr) {
    auto* s = reinterpret_cast<LahcState*>(handle);
    if (s == nullptr) return;
    jsize n = env->GetArrayLength(outArr);
    if (n != s->p.S * s->p.T) return;
    const int* src = which == 0 ? s->bestSol.data() : s->st.a.data();
    env->SetIntArrayRegion(outArr, 0, n, reinterpret_cast<const jint*>(src));
}

// [Stage3] SA チャンク（SaOptimizer PhaseA の冷却ラダー1本）。cur/best は S*T の平坦配列で、
// status==0 のときのみ書き戻される（in/out）。戻り値 long[6] = [status, curScore, bestScore,
// iters, improvedInChunk, tailIters]。パラメータ異常は status=3。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativeSaChunk(
    JNIEnv* env, jclass, jlong handle, jintArray curArr, jintArray bestArr,
    jlong bestScoreIn, jlong seed, jdouble t0, jdouble tf, jdouble alpha, jint chain) {
    jlongArray outArr = env->NewLongArray(6);
    long long out[6] = {3, -1, -1, 0, 0, 0};
    auto* p = reinterpret_cast<MagiProblem*>(handle);
    if (p != nullptr && t0 > 0 && tf > 0 && tf <= t0 && alpha > 0 && alpha < 1 && chain >= 1) {
        jsize n1 = env->GetArrayLength(curArr);
        jsize n2 = env->GetArrayLength(bestArr);
        if (n1 == p->S * p->T && n2 == n1) {
            std::vector<int> cur((size_t)n1), best((size_t)n1);
            env->GetIntArrayRegion(curArr, 0, n1, reinterpret_cast<jint*>(cur.data()));
            env->GetIntArrayRegion(bestArr, 0, n1, reinterpret_cast<jint*>(best.data()));
            runSaChunk(*p, cur.data(), best.data(), (long long)bestScoreIn,
                       (uint64_t)seed, (double)t0, (double)tf, (double)alpha, (int)chain, out);
            if (out[0] == 0) {
                env->SetIntArrayRegion(curArr, 0, n1, reinterpret_cast<jint*>(cur.data()));
                env->SetIntArrayRegion(bestArr, 0, n1, reinterpret_cast<jint*>(best.data()));
            }
        }
    }
    jlong jv[6];
    for (int x = 0; x < 6; x++) jv[x] = (jlong)out[x];
    env->SetLongArrayRegion(outArr, 0, 6, jv);
    return outArr;
}

// Problem の平坦化データからネイティブ側の MagiProblem を構築してハンドル(jlong)を返す。
// 配列レイアウトは NativeEval.kt の flatten と厳密に一致させること。
extern "C" JNIEXPORT jlong JNICALL
Java_com_magi_app_v6_NativeBridge_nativeCreateProblem(
    JNIEnv* env, jclass,
    jintArray metaArr, jintArray staffArr, jintArray canDoArr, jintArray wishArr,
    jintArray needsArr, jintArray rangesArr, jintArray consArr, jintArray c3Arr,
    jintArray bucketArr) {
    auto meta = readIntArray(env, metaArr);
    if (meta.size() < 7) return 0;
    auto* p = new MagiProblem();
    p->S = meta[0]; p->T = meta[1]; p->K = meta[2]; p->G = meta[3];
    p->restIdx = meta[4]; p->dow0 = meta[5]; p->use2 = meta[6] != 0;
    // [backlog #12(a)・実験段階] 旧レイアウト(7要素)との互換のため、8要素目が無ければ既定false。
    // meta[7] は旧 quantitativeRangeEval（P2d で撤去）。ABI を保つため受け取って読まない。
    const int S = p->S, T = p->T, K = p->K, G = p->G;
    // dow0 は曜日の添字（wd[...+(dow0+j)%7] へ書く）。Kotlin は常に 0..6 を渡す＝外れたら拒否して Kotlin へ退化。
    if (S <= 0 || T <= 0 || K <= 0 || G < 0 || p->dow0 < 0 || p->dow0 > 6) { delete p; return 0; }

    auto staff = readIntArray(env, staffArr);          // sgrp(S) + ssk(S)
    auto canDo = readIntArray(env, canDoArr);          // S*K (0/1)
    auto wish = readIntArray(env, wishArr);            // S*T
    auto needs = readIntArray(env, needsArr);          // need1(K*T) + need2(K*T)
    auto ranges = readIntArray(env, rangesArr);        // lo(S*K) + hi(S*K) + apt(S*K)
    auto cons = readIntArray(env, consArr);
    auto c3 = readIntArray(env, c3Arr);
    auto bucket = readIntArray(env, bucketArr);        // per g: len, shifts...
    if ((int)staff.size() != 2 * S || (int)canDo.size() != S * K || (int)wish.size() != S * T ||
        (int)needs.size() != 2 * K * T || (int)ranges.size() != 3 * S * K) { delete p; return 0; }

    p->sgrp.assign(staff.begin(), staff.begin() + S);
    // [監査#7 安全retreat] 探索オペレータ約13箇所が p.bucket[p.sgrp[i]] / grpCnt[sgrp[i]*K+k] を
    // sgrp範囲未検証で使う。Kotlin側は不正indexで例外→runCatchingにより安全に Kotlin パスへ退化するが、
    // C++ は UB（bucket=範囲外読み・grpCnt=範囲外書込=ヒープ破壊）でSIGSEGVがrunCatchingに捕まらず
    // プロセスクラッシュし得る。正規のエディタ/取込では groupIdx は常に [0,G) のはずだが、construction
    // 時点で一括検証し、外れていればハンドル生成自体を拒否（0=native不可）してKotlinへ安全退化させる。
    for (int i = 0; i < S; i++) {
        if (p->sgrp[i] < 0 || p->sgrp[i] >= G) { delete p; return 0; }
    }
    p->ssk.assign(staff.begin() + S, staff.end());
    // [3.311.0] ssk も同じ理由で検証する。sskMask は ssk の最大値からサイズを決めるため
    // （buildGroupMasks の maxGs）、外部JSON由来の巨大な skillIdx がそのまま届くと巨大確保に
    // なり得る。未所属の -1 は正規の値（3.70.0「(なし)」）なので許可し、正の値だけ上限を課す。
    // 上限は「スキル群の実数」ではなく制約が参照しうる範囲＝職員数と同じ保守的な上限で十分
    // （実運用の群数は職員数を超えない）。外れていればハンドル生成を拒否＝Kotlinへ安全退化。
    for (int i = 0; i < S; i++) {
        if (p->ssk[i] < -1 || p->ssk[i] > S) { delete p; return 0; }
    }
    p->canDo.resize((size_t)S * K);
    for (int x = 0; x < S * K; x++) p->canDo[x] = canDo[x] != 0 ? 1 : 0;
    p->wish = std::move(wish);
    p->need1.assign(needs.begin(), needs.begin() + (size_t)K * T);
    p->need2.assign(needs.begin() + (size_t)K * T, needs.end());
    p->rangeLo.assign(ranges.begin(), ranges.begin() + (size_t)S * K);
    p->rangeHi.assign(ranges.begin() + (size_t)S * K, ranges.begin() + 2 * (size_t)S * K);
    p->apt.assign(ranges.begin() + 2 * (size_t)S * K, ranges.end());

    // cons レイアウト: [n1,(d1,si,d2)*] [n2,(si,c)*] [n41,(g,s,l,u)*] [n42,(g1,s1,g2,s2)*]
    //                  [n41s,(g,s,l,u)*] [n42s,(g1,s1,g2,s2)*] [n3w,(wishK,prevK)*] [nPin,(i,j,k)*] [nBan,(i,j,k)*] [nCap,(i,j,k)*]（nCap は ABI 12、省略可）
    // [3.284.0/外部レビュー=JNI hardening] 可変長領域(cons/c3/bucket)を checked cursor で検証する。
    //   旧: count/len 未検証で、負の len が (size_t) 変換で巨大 reserve → C++例外が JNI 境界を越えて
    //   プロセスクラッシュ、巨大 count が 0 埋めの大量 push で異常確保になり得た（正規の Kotlin
    //   serializer(NativeEval.flatten) 経路では発生しないが、破損入力・将来の呼出し追加への防御）。
    //   違反時はハンドル生成を拒否（0=native不可→Kotlinへ安全退化＝sgrp検証(監査#7)と同じ確立済みの契約）。
    size_t idx = 0;
    bool parseOk = true;
    auto next = [&]() -> int {
        if (idx < cons.size()) return cons[idx++];
        parseOk = false; return 0;
    };
    // count 読取: 非負かつ「残り要素数 >= count×行幅」を要求（積の overflow は除算形で回避）。
    auto takeCount = [&](int rowWidth) -> int {
        if (idx >= cons.size()) { parseOk = false; return 0; }
        int n = cons[idx++];
        if (n < 0 || (size_t)n > (cons.size() - idx) / (size_t)rowWidth) { parseOk = false; return 0; }
        return n;
    };
    int n1 = takeCount(3);
    for (int r = 0; r < n1; r++) { C1r c{next(), next(), next()}; p->cons1.push_back(c); }
    int n2 = takeCount(2);
    for (int r = 0; r < n2; r++) { C2r c{next(), next()}; p->cons2.push_back(c); }
    int n41 = takeCount(4);
    for (int r = 0; r < n41; r++) { C41r c{next(), next(), next(), next()}; p->cons41.push_back(c); }
    int n42 = takeCount(4);
    for (int r = 0; r < n42; r++) { C42r c{next(), next(), next(), next()}; p->cons42.push_back(c); }
    int n41s = takeCount(4);
    for (int r = 0; r < n41s; r++) { C41r c{next(), next(), next(), next()}; p->cons41s.push_back(c); }
    int n42s = takeCount(4);
    for (int r = 0; r < n42s; r++) { C42r c{next(), next(), next(), next()}; p->cons42s.push_back(c); }
    int n3w = takeCount(2);
    for (int r = 0; r < n3w; r++) { C3wr c{next(), next()}; p->cons3w.push_back(c); }
    // [#41] 手動固定 [nPin,(i,j,k)*]。範囲外はハンドル生成ごと拒否（Kotlin へ安全退化）。
    int nPin = takeCount(3);
    for (int r = 0; r < nPin && parseOk; r++) {
        int pi = next(), pj = next(), pk = next();
        if (pi < 0 || pi >= S || pj < 0 || pj >= T || pk < 0 || pk >= K) { parseOk = false; break; }
        if (p->pin.empty()) p->pin.assign((size_t)S * T, -1);
        p->pin[(size_t)pi * T + pj] = pk;
    }
    // 拡張希望の禁止 [nBan,(i,j,k)*]（ABI 8）。範囲外はハンドル生成ごと拒否（Kotlin へ安全退化）。
    int nBan = takeCount(3);
    for (int r = 0; r < nBan && parseOk; r++) {
        int bi = next(), bj = next(), bk = next();
        if (bi < 0 || bi >= S || bj < 0 || bj >= T || bk < 0 || bk >= K) { parseOk = false; break; }
        if (p->extBan.empty()) p->extBan.assign((size_t)S * T * K, 0);
        p->extBan[((size_t)bi * T + bj) * K + bk] = 1;
    }
    // 日の上限 0 で置かないセル [nCap,(i,j,k)*]（ABI 12）。無い入力（旧形式のツール）は空のまま。
    if (parseOk && idx < cons.size()) {
        int nCap = takeCount(3);
        for (int r = 0; r < nCap && parseOk; r++) {
            int ci = next(), cj = next(), ck = next();
            if (ci < 0 || ci >= S || cj < 0 || cj >= T || ck < 0 || ck >= K) { parseOk = false; break; }
            if (p->capBan.empty()) p->capBan.assign((size_t)S * T * K, 0);
            p->capBan[((size_t)ci * T + cj) * K + ck] = 1;
        }
    }
    // シフトの間隔 [nGap,(si,days)*]（ABI 13）。nCap の後ろ。無い入力（旧形式のツール）は空のまま。
    if (parseOk && idx < cons.size()) {
        int nGap = takeCount(2);
        for (int r = 0; r < nGap && parseOk; r++) {
            GapR g{next(), next()};
            if (g.si < 0 || g.si >= K || g.days <= 0) { parseOk = false; break; }
            p->consGap.push_back(g);
        }
    }
    // 指定シフト以外の日 [nFd,(g, nx, x*, nw, (a,b,req)*)*]（ABI 14）。nGap の後ろ。無い入力は空のまま。
    if (parseOk && idx < cons.size()) {
        int nFd = takeCount(3);
        for (int r = 0; r < nFd && parseOk; r++) {
            FreeDayR f; f.g = next(); f.banned.assign((size_t)K, 0);
            if (f.g < 0 || f.g >= G) { parseOk = false; break; }
            int nx = takeCount(1);
            for (int q = 0; q < nx && parseOk; q++) { int x = next(); if (x < 0 || x >= K) { parseOk = false; break; } f.banned[(size_t)x] = 1; }
            int nw = takeCount(3);
            for (int q = 0; q < nw && parseOk; q++) {
                int wa = next(), wb = next(), req = next();
                if (wa < 0 || wb < wa || wb >= T || req < 0) { parseOk = false; break; }
                f.wins.push_back(wa); f.wins.push_back(wb); f.wins.push_back(req);
            }
            if (parseOk) p->consFreeDay.push_back(std::move(f));
        }
    }
    // 全員がそろう日 [nAh,(g, nx, x*, nw, (a,b,req)*)*]（ABI 15）。nFd の後ろ。無い入力は空のまま。
    if (parseOk && idx < cons.size()) {
        int nAh = takeCount(3);
        for (int r = 0; r < nAh && parseOk; r++) {
            AllHandsR f; f.g = next(); f.banned.assign((size_t)K, 0);
            if (f.g < 0 || f.g >= G) { parseOk = false; break; }
            int nx = takeCount(1);
            for (int q = 0; q < nx && parseOk; q++) { int x = next(); if (x < 0 || x >= K) { parseOk = false; break; } f.banned[(size_t)x] = 1; }
            int nw = takeCount(3);
            for (int q = 0; q < nw && parseOk; q++) {
                int wa = next(), wb = next(), req = next();
                if (wa < 0 || wb < wa || wb >= T || req < 0) { parseOk = false; break; }
                f.wins.push_back(wa); f.wins.push_back(wb); f.wins.push_back(req);
            }
            if (parseOk) p->consAllHands.push_back(std::move(f));
        }
    }
    if (!parseOk) { delete p; return 0; }
    // [3.409.23/監査G3] 群 index が負・シフト index が範囲外の制約行はハンドル生成ごと拒否する
    //   （0=native 不可→Kotlin へ安全退化＝sgrp/ssk 検証と同じ確立済みの契約）。判定は
    //   `consIndicesValidN`（JNI の外＝ホスト harness から直接叩ける場所）に置いてある。
    if (!consIndicesValidN(*p)) { delete p; return 0; }

    // c3 レイアウト: 4族順(c3, c3n, c3m, c3mn) に [count, (len, seq...)*count]
    size_t ci = 0;
    bool c3Ok = true;
    auto cnext = [&]() -> int {
        if (ci < c3.size()) return c3[ci++];
        c3Ok = false; return 0;
    };
    std::vector<C3r>* fams[4] = {&p->cons3, &p->cons3n, &p->cons3m, &p->cons3mn};
    for (auto* fam : fams) {
        if (ci >= c3.size()) { c3Ok = false; break; }
        int cnt = c3[ci++];
        // 各行は最低1要素(len)を持つため count は残り要素数を超えられない。
        if (cnt < 0 || (size_t)cnt > c3.size() - ci) { c3Ok = false; break; }
        for (int r = 0; r < cnt && c3Ok; r++) {
            if (ci >= c3.size()) { c3Ok = false; break; }
            int len = c3[ci++];
            if (len < 0 || (size_t)len > c3.size() - ci) { c3Ok = false; break; }
            C3r row;
            row.seq.reserve((size_t)len);
            for (int l = 0; l < len; l++) row.seq.push_back(cnext());
            row.singleRun = !row.seq.empty();
            for (size_t l = 1; l < row.seq.size(); l++) if (row.seq[l] != row.seq[0]) { row.singleRun = false; break; }
            fam->push_back(std::move(row));
        }
        if (!c3Ok) break;
    }
    if (!c3Ok) { delete p; return 0; }

    // bucket レイアウト: per g: [len, shifts...]。members は sgrp から導出。
    p->bucket.resize((size_t)G);
    size_t bi = 0;
    bool bOk = true;
    auto bnext = [&]() -> int {
        if (bi < bucket.size()) return bucket[bi++];
        bOk = false; return 0;
    };
    for (int g = 0; g < G; g++) {
        if (bi >= bucket.size()) { bOk = false; break; }
        int len = bucket[bi++];
        if (len < 0 || (size_t)len > bucket.size() - bi) { bOk = false; break; }
        p->bucket[g].reserve((size_t)len);
        for (int l = 0; l < len; l++) {
            const int k = bnext();
            if (k < 0 || k >= K) { bOk = false; break; }   // 評価器が k で S*K・K*T の表を引く
            p->bucket[g].push_back(k);
        }
        if (!bOk) break;
    }
    if (!bOk) { delete p; return 0; }
    p->members.resize((size_t)G);
    for (int i = 0; i < S; i++) {
        int g = p->sgrp[i];
        if (g >= 0 && g < G) p->members[g].push_back(i);
    }
    // fair の O(1) 判定用と opBlockFill 用の導出テーブル。
    p->bucketHas.assign((size_t)G * K, 0);
    for (int g = 0; g < G; g++) for (int k : p->bucket[g]) if (k >= 0 && k < K) p->bucketHas[(size_t)g * K + k] = 1;
    // [3.507.0] 置けるシフト（bucket から個人上限 0 を除く）。候補生成はこちら、評価は canDo/bucket のまま。
    p->buildFairTable();
    p->buildPlacementTables();
    p->buildC3wBan();

    return reinterpret_cast<jlong>(p);
}

// [#50] 採点の SOFT の重みを差し替える（Kotlin ObjectiveWeights.Soft.toLongArray の並び。15 個未満なら何もしない）。
extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeSetSoftWeights(JNIEnv* env, jclass, jlong handle, jlongArray arr) {
    auto* p = reinterpret_cast<MagiProblem*>(handle);
    if (p == nullptr || arr == nullptr || env->GetArrayLength(arr) < 15) return;
    const jsize n = env->GetArrayLength(arr);
    jlong v[19] = {0};
    env->GetLongArrayRegion(arr, 0, n < 19 ? n : 19, v);
    SoftW& w = p->w;
    w.c1 = v[0]; w.c2 = v[1]; w.c3 = v[2]; w.c3m = v[3]; w.c3mn = v[4]; w.c41 = v[5]; w.c42 = v[6]; w.c41s = v[7]; w.c42s = v[8];
    w.covO = v[9]; w.low = v[10]; w.high = v[11]; w.apt = v[12]; w.fair = v[13]; w.weekly = v[14];
    if (n >= 17) w.gap = v[16];   // v[15] は covU（SOFT の重みではないので読まない）
    if (n >= 18) w.freeDay = v[17];
    if (n >= 19) w.allHands = v[18];
}

extern "C" JNIEXPORT void JNICALL
Java_com_magi_app_v6_NativeBridge_nativeDestroyProblem(JNIEnv*, jclass, jlong handle) {
    delete reinterpret_cast<MagiProblem*>(handle);
}

// フル評価。schedule は S*T の平坦配列。戻り値 long[2] = {hard1, soft}（Evaluator.fullEvalParts と同値）。
extern "C" JNIEXPORT jlongArray JNICALL
Java_com_magi_app_v6_NativeBridge_nativeFullEval(JNIEnv* env, jclass, jlong handle, jintArray schedArr) {
    // [MAGI-003] 戻り値＝[hard1, soft, 族別の生の量 24（kBreakdownNames 順）]。実行時の照合が合計だけでなく族ごとにも比べる（ABI 10）。
    auto* p = reinterpret_cast<MagiProblem*>(handle);
    jlongArray out = env->NewLongArray(2 + kBreakdownCount);
    long long v[2] = {-1, -1};
    long long bd[kBreakdownCount] = {0};
    if (p != nullptr) {
        jsize n = env->GetArrayLength(schedArr);
        if (n == p->S * p->T) {
            std::vector<int> a((size_t)n);
            env->GetIntArrayRegion(schedArr, 0, n, reinterpret_cast<jint*>(a.data()));
            fullEvalParts(*p, a.data(), v, bd);
        }
    }
    jlong jv[2 + kBreakdownCount];
    jv[0] = (jlong)v[0]; jv[1] = (jlong)v[1];
    for (int f = 0; f < kBreakdownCount; f++) jv[2 + f] = (jlong)bd[f];
    env->SetLongArrayRegion(out, 0, 2 + kBreakdownCount, jv);
    return out;
}

// CP-SAT（OR-Tools）の JNI。ビルドに OR-Tools が渡されたときだけ（CMakeLists の MAGI_ORTOOLS_PREFIX）。
#ifdef MAGI_WITH_CPSAT
#include "magi_cpsat_jni.inc"
#endif
#endif  // MAGI_HOST_TEST
