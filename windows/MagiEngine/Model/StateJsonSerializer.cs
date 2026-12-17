using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using static MagiEngine.Model.JsonHelpers;

namespace MagiEngine.Model;

/// <summary>
/// Parses / serializes the state JSON. Mirrors Kotlin's <c>StateParser.kt</c> field-for-field
/// (including the "reparse original text, mutate only the touched keys, keep everything else
/// verbatim" strategy for <see cref="ExportWithSchedule"/>/<see cref="ExportWithEdits"/>), so
/// JSON exported by the Android app round-trips through this C# port without conversion.
/// </summary>
public static class StateJsonSerializer
{
    /// <summary>Top-level keys the model owns; anything else is preserved verbatim in
    /// <see cref="MagiState.Extras"/> for lossless round-tripping.</summary>
    private static readonly HashSet<string> ModelledKeys = new()
    {
        "shifts", "groups", "staff", "groupShift", "groupShiftApt", "schedule", "wishes", "staffRange",
        "needDay1", "needDay2", "cons1", "cons2", "cons3", "cons3n", "cons3m", "cons3mn",
        "cons41", "cons42", "shiftColors", "startDate", "endDate", "use2Patterns",
        "skillGroups", "cons41s", "cons42s", "cons3w", "consGap", "consFreeDay", "consAllHands", "manualPins", "extWishes",
    };

    /// <summary>Keys derived from `schedule`/edits that must be dropped before re-emitting the
    /// original JSON with a new schedule/edits — stale caches would otherwise silently disagree
    /// with the new schedule (mirrors the Kotlin `exportWithSchedule`/`exportWithEdits` list).</summary>
    /// <summary>条件の配列。無ければ null、配列でなければ読み込みを止める（空として取り込むと条件が黙って消える）。</summary>
    private static JsonElement? ArrayOf(JsonElement o, string key, string? name = null)
    {
        if (!o.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Array) throw new ArgumentException($"{name ?? key} が配列ではありません（データが壊れています）");
        return v;
    }

    /// <summary>条件の表（キー→値）。無ければ null、オブジェクトでなければ読み込みを止める（空として取り込むと条件が黙って消える）。</summary>
    private static JsonElement? ObjOf(JsonElement o, string key)
    {
        if (!o.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Object) throw new ArgumentException($"{key} がオブジェクトではありません（データが壊れています）");
        return v;
    }

    /// <summary>整数の値。無い・null・空文字は <paramref name="def"/>。整数でない数（1.9）・数字でない文字・範囲外は丸めず読み込みを止める。</summary>
    private static int IntOf(JsonElement? v, int def, string name)
    {
        if (v is null) return def;
        var e = v.Value;
        if (e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return def;
        if (e.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(e.GetString())) return def;
        long? n = e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out var l) ? l
                : e.TryGetDouble(out var d) && d == Math.Floor(d) && !double.IsInfinity(d) && Math.Abs(d) < 9.2e18 ? (long)d : null,
            JsonValueKind.String => long.TryParse(e.GetString()!.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : null,
            _ => null,
        };
        if (n is null || n < int.MinValue || n > int.MaxValue)
            throw new ArgumentException($"{name} が整数ではありません（値 {e.GetRawText()}、データが壊れています）");
        return (int)n.Value;
    }

    /// <summary>needDay・shiftColors の表。値がオブジェクト・配列なら読み込みを止める。</summary>
    private static Dictionary<string, string> StrMapOf(JsonElement? obj, string name)
    {
        if (obj is not null)
            foreach (var prop in obj.Value.EnumerateObject())
                if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    throw new ArgumentException($"{name}[\"{prop.Name}\"] が値ではありません（データが壊れています）");
        return StrMap(obj);
    }

    /// <summary>並びの pattern。無ければ空、配列でなければ読み込みを止める。</summary>
    private static List<string> PatternOf(JsonElement row, string name)
    {
        if (!row.TryGetProperty("pattern", out var v) || v.ValueKind == JsonValueKind.Null) return new List<string>();
        if (v.ValueKind != JsonValueKind.Array) throw new ArgumentException($"{name} の pattern が配列ではありません（データが壊れています）");
        return StrList(v).ToList();
    }

    private static readonly string[] DerivedKeysToDrop =
        { "violations", "needViolations", "countViolations", "lastResult", "lastPhase" };

    private const string RoleRest = "rest";
    private const string RoleNone = "none";

    public static MagiState Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var o = doc.RootElement;

        var explicitRole = false;
        var shiftsRaw = MapObjects(ArrayOf(o, "shifts"), "shifts", it =>
        {
            var r = OptString(it, "role");
            if (r == RoleRest || r == RoleNone) explicitRole = true;
            return new Shift(OptString(it, "name"), OptString(it, "kigou"), AsStr(Opt(it, "need1")), AsStr(Opt(it, "need2")),
                r == RoleRest ? ShiftRole.Rest : ShiftRole.None);
        });
        // [backlog#24] 旧JSON（roleフィールド無し）の後方互換: どのシフトにもRestが付与されていなければ、
        //   記号"休"のシフト(最初の1件)へ自動で付与する。移行後はroleが唯一の正（Kotlin StateParser.kt 同期）。
        // [外部レビュー N1] 明示の role（"rest"/"none"）が1つでもあれば付与しない＝休みOFFの保存が往復する。
        //   "" は付与する（非休を "" で書いていた既存の保存の互換。Android の CSV 取込のまま保存した原本は全シフト ""）。
        var shifts = shiftsRaw;
        if (!explicitRole)
        {
            var restPos = shiftsRaw.FindIndex(s => s.Kigou == "休");
            if (restPos >= 0)
                shifts = shiftsRaw.Select((s, idx) => idx == restPos ? s with { Role = ShiftRole.Rest } : s).ToList();
        }
        var groups = MapObjects(ArrayOf(o, "groups"), "groups", it =>
            new Group(OptString(it, "name"), OptString(it, "kigou")));
        var staffI = 0;
        var staff = StaffIds.WithStaffIds(MapObjects(ArrayOf(o, "staff"), "staff", it =>
        {
            var i = staffI++;
            return new Staff(OptString(it, "name"), IntOf(Opt(it, "groupIdx"), 0, $"staff[{i}].groupIdx"),
                IntOf(Opt(it, "skillIdx"), -1, $"staff[{i}].skillIdx"), IntOf(Opt(it, "id"), 0, $"staff[{i}].id"));
        }));
        var skillGroups = MapObjects(ArrayOf(o, "skillGroups"), "skillGroups", it =>
            new Group(OptString(it, "name"), OptString(it, "kigou")));
        var gsI = 0;
        var groupShift = MapArrays(ArrayOf(o, "groupShift"), "groupShift", row =>
        {
            var g = gsI++;
            return (IReadOnlyList<int>)row.EnumerateArray().Select((c, k) => IntOf(c, 0, $"groupShift[{g}][{k}]")).ToList();
        });
        var groupShiftApt = MapArrays(ArrayOf(o, "groupShiftApt"), "groupShiftApt", row =>
            (IReadOnlyList<string>)StrRow(row));
        var schI = 0;
        var schedule = MapArrays(ArrayOf(o, "schedule"), "schedule", row =>
        {
            // [監査A9, 移植元] null セルは 0(先頭シフト) でなく -1(未割当) に倒す（勝手な勤務化を防ぐ）。
            // 小数・文字・範囲外は丸めず読み込みを止める（1.9 を 1 にすると別の勤務として入る）。
            var i = schI++;
            return (IReadOnlyList<int>)row.EnumerateArray().Select((c, j) =>
            {
                var v = IntOf(c, -1, $"schedule[{i}][{j}]");
                if (v < -1 || v >= shifts.Count) throw new ArgumentException($"schedule[{i}][{j}] の勤務番号 {v} が範囲外です（データが壊れています）");
                return v;
            }).ToList();
        });

        var wishes = new Dictionary<string, int>();
        var wishesObj = ObjOf(o, "wishes");
        if (wishesObj is not null)
        {
            foreach (var prop in wishesObj.Value.EnumerateObject())
                wishes[prop.Name] = IntOf(prop.Value, -1, $"wishes[\"{prop.Name}\"]");
        }

        var staffRange = new Dictionary<string, Range>();
        var staffRangeObj = ObjOf(o, "staffRange");
        if (staffRangeObj is not null)
        {
            foreach (var prop in staffRangeObj.Value.EnumerateObject())
            {
                // 型の違う値を読み飛ばすと個人の上下限が黙って消える＝読み込みを止めてキーを示す。
                if (prop.Value.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException($"staffRange[\"{prop.Name}\"] がオブジェクトではありません（データが壊れています）");
                staffRange[prop.Name] = new Range(AsStr(Opt(prop.Value, "lo")), AsStr(Opt(prop.Value, "hi")));
            }
        }

        var needDay1 = StrMapOf(ObjOf(o, "needDay1"), "needDay1");
        var needDay2 = StrMapOf(ObjOf(o, "needDay2"), "needDay2");
        var shiftColors = StrMapOf(ObjOf(o, "shiftColors"), "shiftColors");

        var cons1 = MapObjects(ArrayOf(o, "cons1"), "cons1", it =>
            new C1Row(AsStr(Opt(it, "day1")), OptString(it, "shiftKigou"), AsStr(Opt(it, "day2"))));
        var cons2 = MapObjects(ArrayOf(o, "cons2"), "cons2", it =>
            new C2Row(OptString(it, "shiftKigou"), AsStr(Opt(it, "count"))));
        var cons3 = MapObjects(ArrayOf(o, "cons3"), "cons3", it => new C3Row(PatternOf(it, "cons3")));
        var cons3n = MapObjects(ArrayOf(o, "cons3n"), "cons3n", it => new C3Row(PatternOf(it, "cons3n")));
        var cons3m = MapObjects(ArrayOf(o, "cons3m"), "cons3m", it => new C3Row(PatternOf(it, "cons3m")));
        var cons3mn = MapObjects(ArrayOf(o, "cons3mn"), "cons3mn", it => new C3Row(PatternOf(it, "cons3mn")));
        var cons41 = MapObjects(ArrayOf(o, "cons41"), "cons41", it =>
            new C41Row(OptString(it, "groupKigou"), OptString(it, "shiftKigou"), AsStr(Opt(it, "l")), AsStr(Opt(it, "u"))));
        var cons42 = MapObjects(ArrayOf(o, "cons42"), "cons42", it =>
            new C42Row(OptString(it, "g1Kigou"), OptString(it, "g2Kigou"), OptString(it, "s1Kigou"), OptString(it, "s2Kigou")));
        var cons41s = MapObjects(ArrayOf(o, "cons41s"), "cons41s", it =>
            new C41Row(OptString(it, "groupKigou"), OptString(it, "shiftKigou"), AsStr(Opt(it, "l")), AsStr(Opt(it, "u"))));
        var cons42s = MapObjects(ArrayOf(o, "cons42s"), "cons42s", it =>
            new C42Row(OptString(it, "g1Kigou"), OptString(it, "g2Kigou"), OptString(it, "s1Kigou"), OptString(it, "s2Kigou")));
        var cons3w = MapObjects(ArrayOf(o, "cons3w"), "cons3w", it =>
            new C3wRow(OptString(it, "wishKigou"), OptString(it, "prevKigou")));
        var consGap = MapObjects(ArrayOf(o, "consGap"), "consGap", it =>
            new GapRow(OptString(it, "shiftKigou"), AsStr(Opt(it, "days"))));
        var fdI = 0;
        var consFreeDay = MapObjects(ArrayOf(o, "consFreeDay"), "consFreeDay", it =>
        {
            var n = fdI++;
            return new FreeDayRow(OptString(it, "groupKigou"), StrList(ArrayOf(it, "shifts", $"consFreeDay[{n}].shifts")).ToList(), OptString(it, "period"), AsStr(Opt(it, "min")));
        });
        var ahI = 0;
        var consAllHands = MapObjects(ArrayOf(o, "consAllHands"), "consAllHands", it =>
        {
            var n = ahI++;
            return new AllHandsRow(OptString(it, "groupKigou"), StrList(ArrayOf(it, "shifts", $"consAllHands[{n}].shifts")).ToList(), OptString(it, "period"), AsStr(Opt(it, "days")));
        });
        // [#41] 無いキー＝手動固定なし（古いデータはそのまま開く）。同じセルが重なれば後の行を採る。
        var pinMap = new Dictionary<(int, int), ManualPin>();
        var pinOrder = new List<(int, int)>();
        var pinI = 0;
        foreach (var m in MapObjects(ArrayOf(o, "manualPins"), "manualPins", it =>
                 {
                     var i = pinI++;
                     return new ManualPin(IntOf(Opt(it, "staff"), -1, $"manualPins[{i}].staff"), IntOf(Opt(it, "day"), -1, $"manualPins[{i}].day"),
                         IntOf(Opt(it, "shift"), -1, $"manualPins[{i}].shift"));
                 }))
        {
            if (m.Staff < 0 || m.Day < 0 || m.Shift < 0) continue;
            if (!pinMap.ContainsKey((m.Staff, m.Day))) pinOrder.Add((m.Staff, m.Day));
            pinMap[(m.Staff, m.Day)] = m;
        }
        var manualPins = pinOrder.Select(k => pinMap[k]).ToList();
        var extI = 0;
        var extWishes = MapObjects(ArrayOf(o, "extWishes"), "extWishes", it =>
        {
            var n = extI++;
            return new ExtWish(IntOf(Opt(it, "staff"), -1, $"extWishes[{n}].staff"),
                StrList(ArrayOf(it, "days", $"extWishes[{n}].days")), StrList(ArrayOf(it, "shifts", $"extWishes[{n}].shifts")));
        });

        // Keep unmodelled top-level keys verbatim for lossless export. Clone() detaches each
        // element from `doc`'s backing buffer so it stays valid after `doc` is disposed.
        var extras = new Dictionary<string, JsonElement>();
        foreach (var prop in o.EnumerateObject())
        {
            if (!ModelledKeys.Contains(prop.Name)) extras[prop.Name] = prop.Value.Clone();
        }

        return new MagiState(
            StartDate: OptString(o, "startDate", "2025-01-01"),
            EndDate: OptString(o, "endDate", ""),
            Shifts: shifts, Groups: groups, StaffList: staff,
            Use2Patterns: OptBoolean(o, "use2Patterns", false),
            GroupShift: groupShift, GroupShiftApt: groupShiftApt, Schedule: schedule,
            Wishes: wishes, StaffRange: staffRange,
            NeedDay1: needDay1, NeedDay2: needDay2,
            Cons1: cons1, Cons2: cons2,
            Cons3: cons3, Cons3n: cons3n, Cons3m: cons3m, Cons3mn: cons3mn,
            Cons41: cons41, Cons42: cons42,
            SkillGroups: skillGroups, Cons41s: cons41s, Cons42s: cons42s,
            ShiftColors: shiftColors,
            Extras: extras,
            Cons3w: cons3w,
            ManualPins: manualPins,
            ExtWishes: extWishes,
            ConsGap: consGap,
            ConsFreeDay: consFreeDay,
            ConsAllHands: consAllHands
        );
    }

    /// <summary>
    /// Re-emit the state with <paramref name="newSchedule"/> substituted. Reparses the
    /// original text (as a mutable node tree) so every field — including ones this app
    /// does not model — is preserved exactly, then overwrites only "schedule".
    /// </summary>
    public static string ExportWithSchedule(string originalJson, int[][] newSchedule, IReadOnlyList<ManualPin>? manualPins = null, IReadOnlyList<Staff>? staff = null)
    {
        var o = JsonNode.Parse(originalJson)!.AsObject();
        if (staff is not null) PutStaffIds(o, staff);
        foreach (var k in DerivedKeysToDrop) o.Remove(k);
        o["schedule"] = IntGridNode(newSchedule);
        // 手動固定は構造・制約の編集フラグを立てずに付け外しできる＝元のファイルの値でなく今の値を書く（元に無く今も無ければキーを足さない）。
        if (manualPins is not null && (manualPins.Count > 0 || o.ContainsKey("manualPins")))
            o["manualPins"] = ManualPinsNode(manualPins);
        return o.ToJsonString(PrettyOptions);
    }

    /// <summary>保存経路の選択（ExportJson の本体）。構造編集＝全体を書き出す／制約編集＝制約を上書き／それ以外＝元のファイルへ勤務表と手動固定だけ。</summary>
    public static string? ExportCurrent(string? originalJson, MagiState? state, int[][] schedule, bool structureEdited, bool constraintsEdited)
    {
        if (structureEdited && state is not null) return Serialize(state, schedule);
        if (originalJson is null) return null;
        return constraintsEdited && state is not null
            ? ExportWithEdits(originalJson, state, schedule)
            : ExportWithSchedule(originalJson, schedule, state?.ManualPins ?? Array.Empty<ManualPin>(), state?.StaffList);
    }

    /// <summary>元のファイルの職員へ読込時に振った ID を書く（構造を編集していない経路＝並びと人数は元のまま。食い違えば触らない）。</summary>
    private static void PutStaffIds(JsonObject o, IReadOnlyList<Staff> staff)
    {
        if (o["staff"] is not JsonArray arr || arr.Count != staff.Count) return;
        for (var i = 0; i < staff.Count; i++)
            if (arr[i] is JsonObject so && staff[i].Id > 0) so["id"] = staff[i].Id;
    }

    private static JsonArray ExtWishesNode(IReadOnlyList<ExtWish> ws) =>
        ConsArr(ws, it => new JsonObject { ["staff"] = it.Staff, ["days"] = new JsonArray(it.Days.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()), ["shifts"] = new JsonArray(it.Shifts.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()) });

    private static JsonArray ManualPinsNode(IEnumerable<ManualPin> pins) =>
        ConsArr(pins.ToList(), it => new JsonObject { ["staff"] = it.Staff, ["day"] = it.Day, ["shift"] = it.Shift });

    /// <summary>
    /// Like <see cref="ExportWithSchedule"/> but also overwrites the 10 constraint arrays
    /// from <paramref name="state"/> (used after ws3-5 constraint editing). All other
    /// top-level fields — including groupShiftApt and any unmodelled keys — are preserved
    /// via the original-JSON round-trip.
    /// </summary>
    public static string ExportWithEdits(string originalJson, MagiState state, int[][] newSchedule)
    {
        var o = JsonNode.Parse(originalJson)!.AsObject();
        foreach (var k in DerivedKeysToDrop) o.Remove(k);
        PutStaffIds(o, state.StaffList);
        o["schedule"] = IntGridNode(newSchedule);
        o["cons1"] = ConsArr(state.Cons1, it => Obj(("day1", it.Day1), ("shiftKigou", it.ShiftKigou), ("day2", it.Day2)));
        o["cons2"] = ConsArr(state.Cons2, it => Obj(("shiftKigou", it.ShiftKigou), ("count", it.Count)));
        o["cons3"] = ConsArr(state.Cons3, PatternObj);
        o["cons3n"] = ConsArr(state.Cons3n, PatternObj);
        o["cons3m"] = ConsArr(state.Cons3m, PatternObj);
        o["cons3mn"] = ConsArr(state.Cons3mn, PatternObj);
        o["cons41"] = ConsArr(state.Cons41, it => Obj(("groupKigou", it.GroupKigou), ("shiftKigou", it.ShiftKigou), ("l", it.L), ("u", it.U)));
        o["cons42"] = ConsArr(state.Cons42, it => Obj(("g1Kigou", it.G1Kigou), ("g2Kigou", it.G2Kigou), ("s1Kigou", it.S1Kigou), ("s2Kigou", it.S2Kigou)));
        // [監査A1, 移植元] スキル制約も書き出す（従来は旧8族のみで、cons41s/42s の追加・削除・変更が
        //   このエクスポート経路(constraintsEditedのみ)から無言で欠落していた）。
        o["cons41s"] = ConsArr(state.Cons41s, it => Obj(("groupKigou", it.GroupKigou), ("shiftKigou", it.ShiftKigou), ("l", it.L), ("u", it.U)));
        o["cons42s"] = ConsArr(state.Cons42s, it => Obj(("g1Kigou", it.G1Kigou), ("g2Kigou", it.G2Kigou), ("s1Kigou", it.S1Kigou), ("s2Kigou", it.S2Kigou)));
        o["cons3w"] = ConsArr(state.Cons3w ?? Array.Empty<C3wRow>(), it => Obj(("wishKigou", it.WishKigou), ("prevKigou", it.PrevKigou)));
        if ((state.ConsGap?.Count ?? 0) > 0 || o.ContainsKey("consGap")) o["consGap"] = ConsArr(state.ConsGap ?? Array.Empty<GapRow>(), it => Obj(("shiftKigou", it.ShiftKigou), ("days", it.Days)));
        if ((state.ConsFreeDay?.Count ?? 0) > 0 || o.ContainsKey("consFreeDay")) o["consFreeDay"] = ConsArr(state.ConsFreeDay ?? Array.Empty<FreeDayRow>(), it => new JsonObject { ["groupKigou"] = it.GroupKigou, ["shifts"] = new JsonArray(it.Shifts.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()), ["period"] = it.Period, ["min"] = it.Min });
        if ((state.ConsAllHands?.Count ?? 0) > 0 || o.ContainsKey("consAllHands")) o["consAllHands"] = ConsArr(state.ConsAllHands ?? Array.Empty<AllHandsRow>(), it => new JsonObject { ["groupKigou"] = it.GroupKigou, ["shifts"] = new JsonArray(it.Shifts.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()), ["period"] = it.Period, ["days"] = it.Days });
        o["manualPins"] = ManualPinsNode(state.ManualPins ?? Array.Empty<ManualPin>());
        if ((state.ExtWishes?.Count ?? 0) > 0 || o.ContainsKey("extWishes")) o["extWishes"] = ExtWishesNode(state.ExtWishes ?? Array.Empty<ExtWish>());
        return o.ToJsonString(PrettyOptions);
    }

    /// <summary>
    /// Full serialization of a <see cref="MagiState"/> (used after ws1 initial-setup edits that
    /// change dimensions, where the original-JSON round-trip is no longer valid). Writes every
    /// modelled field plus any <see cref="MagiState.Extras"/> verbatim, using the exact key
    /// names <see cref="Parse"/> reads, so serialize -&gt; parse round-trips. <paramref name="schedule"/>
    /// overrides state.Schedule (the working table).
    /// </summary>
    public static string Serialize(MagiState state, int[][] schedule)
    {
        var o = new JsonObject
        {
            ["startDate"] = state.StartDate,
            ["endDate"] = state.EndDate,
            ["use2Patterns"] = state.Use2Patterns,
            ["shifts"] = ConsArr(state.Shifts, it => Obj(("name", it.Name), ("kigou", it.Kigou), ("need1", it.Need1), ("need2", it.Need2),
                ("role", it.Role == ShiftRole.Rest ? RoleRest : RoleNone))),
            ["groups"] = ConsArr(state.Groups, it => Obj(("name", it.Name), ("kigou", it.Kigou))),
        };

        var staffArr = new JsonArray();
        foreach (var s in state.StaffList)
        {
            var so = new JsonObject();
            if (s.Id > 0) so["id"] = s.Id;
            so["name"] = s.Name; so["groupIdx"] = s.GroupIdx; so["skillIdx"] = s.SkillIdx;
            staffArr.Add(so);
        }
        o["staff"] = staffArr;

        o["skillGroups"] = ConsArr(state.SkillGroups, it => Obj(("name", it.Name), ("kigou", it.Kigou)));
        o["groupShift"] = IntGridNode(state.GroupShift);
        o["groupShiftApt"] = StrGridNode(state.GroupShiftApt);
        o["schedule"] = IntGridNode(schedule);

        var wishesNode = new JsonObject();
        foreach (var (k, v) in state.Wishes) wishesNode[k] = v;
        o["wishes"] = wishesNode;

        var srNode = new JsonObject();
        foreach (var (k, v) in state.StaffRange) srNode[k] = new JsonObject { ["lo"] = v.Lo, ["hi"] = v.Hi };
        o["staffRange"] = srNode;

        o["needDay1"] = StrKeyMapNode(state.NeedDay1);
        o["needDay2"] = StrKeyMapNode(state.NeedDay2);
        o["shiftColors"] = StrKeyMapNode(state.ShiftColors);

        o["cons1"] = ConsArr(state.Cons1, it => Obj(("day1", it.Day1), ("shiftKigou", it.ShiftKigou), ("day2", it.Day2)));
        o["cons2"] = ConsArr(state.Cons2, it => Obj(("shiftKigou", it.ShiftKigou), ("count", it.Count)));
        o["cons3"] = ConsArr(state.Cons3, PatternObj);
        o["cons3n"] = ConsArr(state.Cons3n, PatternObj);
        o["cons3m"] = ConsArr(state.Cons3m, PatternObj);
        o["cons3mn"] = ConsArr(state.Cons3mn, PatternObj);
        o["cons41"] = ConsArr(state.Cons41, it => Obj(("groupKigou", it.GroupKigou), ("shiftKigou", it.ShiftKigou), ("l", it.L), ("u", it.U)));
        o["cons42"] = ConsArr(state.Cons42, it => Obj(("g1Kigou", it.G1Kigou), ("g2Kigou", it.G2Kigou), ("s1Kigou", it.S1Kigou), ("s2Kigou", it.S2Kigou)));
        o["cons41s"] = ConsArr(state.Cons41s, it => Obj(("groupKigou", it.GroupKigou), ("shiftKigou", it.ShiftKigou), ("l", it.L), ("u", it.U)));
        o["cons42s"] = ConsArr(state.Cons42s, it => Obj(("g1Kigou", it.G1Kigou), ("g2Kigou", it.G2Kigou), ("s1Kigou", it.S1Kigou), ("s2Kigou", it.S2Kigou)));
        o["cons3w"] = ConsArr(state.Cons3w ?? Array.Empty<C3wRow>(), it => Obj(("wishKigou", it.WishKigou), ("prevKigou", it.PrevKigou)));
        if ((state.ConsGap?.Count ?? 0) > 0) o["consGap"] = ConsArr(state.ConsGap!, it => Obj(("shiftKigou", it.ShiftKigou), ("days", it.Days)));
        if ((state.ConsFreeDay?.Count ?? 0) > 0) o["consFreeDay"] = ConsArr(state.ConsFreeDay ?? Array.Empty<FreeDayRow>(), it => new JsonObject { ["groupKigou"] = it.GroupKigou, ["shifts"] = new JsonArray(it.Shifts.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()), ["period"] = it.Period, ["min"] = it.Min });
        if ((state.ConsAllHands?.Count ?? 0) > 0) o["consAllHands"] = ConsArr(state.ConsAllHands ?? Array.Empty<AllHandsRow>(), it => new JsonObject { ["groupKigou"] = it.GroupKigou, ["shifts"] = new JsonArray(it.Shifts.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()), ["period"] = it.Period, ["days"] = it.Days });
        o["manualPins"] = ConsArr(state.ManualPins ?? Array.Empty<ManualPin>(), it => new JsonObject { ["staff"] = it.Staff, ["day"] = it.Day, ["shift"] = it.Shift });
        if ((state.ExtWishes?.Count ?? 0) > 0) o["extWishes"] = ExtWishesNode(state.ExtWishes!);

        // 古い評価情報（違反の印・前回の結果）は勤務表と食い違うので、全体保存でも書き戻さない（他の保存経路と同じ）。
        foreach (var (k, v) in state.Extras)
        {
            if (!o.ContainsKey(k) && Array.IndexOf(DerivedKeysToDrop, k) < 0) o[k] = JsonNode.Parse(v.GetRawText());
        }

        return o.ToJsonString(PrettyOptions);
    }

    // ---- node-building helpers (mirror Kotlin's private consArr/obj/patternObj/intGrid/...) ----

    // TypeInfoResolver must be set explicitly: JsonNode.ToJsonString(options) writes boxed
    // primitives (int values added via JsonArray.Add(int)) through a reflection-based path
    // that .NET 8 refuses to run against a JsonSerializerOptions with no resolver configured
    // ("must specify a TypeInfoResolver setting before being marked as read-only").
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private static JsonArray ConsArr<T>(IReadOnlyList<T> list, Func<T, JsonObject> f)
    {
        var a = new JsonArray();
        foreach (var e in list) a.Add(f(e));
        return a;
    }

    private static JsonObject Obj(params (string Key, string Value)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs) o[k] = v;
        return o;
    }

    private static JsonObject PatternObj(C3Row row)
    {
        var p = new JsonArray();
        foreach (var s in row.Pattern) p.Add(s);
        return new JsonObject { ["pattern"] = p };
    }

    private static JsonArray IntGridNode(IReadOnlyList<IReadOnlyList<int>> grid)
    {
        var a = new JsonArray();
        foreach (var row in grid)
        {
            var r = new JsonArray();
            foreach (var v in row) r.Add(v);
            a.Add(r);
        }
        return a;
    }

    private static JsonArray IntGridNode(int[][] grid)
    {
        var a = new JsonArray();
        foreach (var row in grid)
        {
            var r = new JsonArray();
            foreach (var v in row) r.Add(v);
            a.Add(r);
        }
        return a;
    }

    private static JsonArray StrGridNode(IReadOnlyList<IReadOnlyList<string>> grid)
    {
        var a = new JsonArray();
        foreach (var row in grid)
        {
            var r = new JsonArray();
            foreach (var v in row) r.Add(v);
            a.Add(r);
        }
        return a;
    }

    private static JsonObject StrKeyMapNode(IReadOnlyDictionary<string, string> m)
    {
        var o = new JsonObject();
        foreach (var (k, v) in m) o[k] = v;
        return o;
    }

    // ---- row parsing helpers ----

    private static List<int> IntRow(JsonElement row, int @default)
    {
        var result = new List<int>(row.GetArrayLength());
        foreach (var item in row.EnumerateArray()) result.Add(OptIntAt(item, @default));
        return result;
    }

    private static List<string> StrRow(JsonElement row)
    {
        var result = new List<string>(row.GetArrayLength());
        foreach (var item in row.EnumerateArray()) result.Add(AsStr(item));
        return result;
    }
}
