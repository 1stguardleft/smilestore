namespace SmileStore.Core.Reconcile;

/// <summary>
/// 사람이 직접 연결한 두 건 : 판매박사 쪽 키와 세븐 쪽 키 (ReconcileRow.PanKey / SevKey).
/// Offset이면 "차이가 서로 지워지는 두 건"(2026-12-17) : 두 자리에 각 건의 대표 키(<see cref="ReconcileLinks.OffsetKey"/>).
/// </summary>
public sealed record ReconcileLink(string PanKey, string SevKey, bool Offset = false);

/// <summary>
/// 다른 날 건과 연결 (2026-12-16 사용자 요청) : 판매박사 14일 반품을 세븐에 15일 반품으로 넣은 것처럼
/// 날짜가 달라 짝이 안 된 두 건을 사람이 골라 "직접 연결(확인 완료)" 한 건으로 묶는다.
/// 같은 점포·같은 구분(입고/반품)의 짝 없는 판매박사 건과 짝 없는 세븐 건만 연결할 수 있다(금액은 달라도 됨).
/// 연결은 프로그램 DB(close_link)에 남겨 다음 정산에도 다시 적용한다.
/// 서로 지우기 (2026-12-17 사용자 요청) : 같은 점포의 입고 건과 반품 건의 차이가 서로 지워지는 경우도 연결할 수 있다.
///   예) 세븐 1일 반품을 점주가 10일 세븐 입고로 되돌림(둘 다 판매박사 없음),
///       같은 날 입고는 세븐이 22,270원 많고 반품은 세븐이 22,270원 많음(둘 다 금액 불일치 : 반품 품목을 입고에도 넣음).
///   대상 줄 : 확인 필요(금액 불일치·세븐 없음·판매박사 없음). 두 줄을 합치지 않고 둘 다 '연결함'으로 표시한다
///   (각 날짜에 그대로 보이고 합계도 맞음). close_link에는 두 건의 대표 키를 넣고 kind = '서로지움'(처음엔 '세븐끼리').
/// </summary>
public static class ReconcileLinks
{
    /// <summary>연결 후보를 찾는 앞뒤 날 수.</summary>
    public const int CandidateDays = 10;   // 2026-12-17 사용자 요청 : 7일 → 10일

    /// <summary>판매박사 쪽만 있는 짝 없는 건.</summary>
    public static bool IsPanOnly(ReconcileRow r) => r.Status == ReconcileStatus.세븐에없음 && r.PanDate is not null && r.SevDate is null;

    /// <summary>세븐 쪽만 있는 짝 없는 건.</summary>
    public static bool IsSevOnly(ReconcileRow r) => r.Status == ReconcileStatus.판매박사에없음 && r.SevDate is not null && r.PanDate is null;

    /// <summary>연결할 수 있는 건인지.</summary>
    public static bool CanLink(ReconcileRow r) => IsPanOnly(r) || IsSevOnly(r);

    /// <summary>서로 지우기 연결 줄의 참고 앞머리.</summary>
    public const string OffsetPrefix = "직접 연결함(서로 지움) · ";

    /// <summary>서로 지우기로 연결한 줄인지(두 줄이 각각 '연결함'). 처음 만든 세븐끼리 연결(판매박사 쪽 없음)도 포함.</summary>
    public static bool IsOffset(ReconcileRow r) =>
        r.Status == ReconcileStatus.연결함 && (r.Note.StartsWith(OffsetPrefix, StringComparison.Ordinal) || (r.PanDate is null && r.SevDate is not null));

    /// <summary>저장된 연결이 서로 지우기인지.</summary>
    public static bool IsOffsetLink(ReconcileLink l) => l.Offset || l.PanKey.Contains("|S|", StringComparison.Ordinal);

    /// <summary>서로 지우기 연결에 쓰는 이 건의 대표 키(판매박사 쪽, 없으면 세븐 쪽).</summary>
    public static string? OffsetKey(ReconcileRow r) => r.PanKey ?? r.SevKey;

    /// <summary>서로 지우기에 쓸 수 있는 줄 : 확인 필요(금액 불일치·세븐 없음·판매박사 없음)이고 날짜가 있음.</summary>
    public static bool CanOffsetRow(ReconcileRow r) => r.Status.NeedsCheck() && OffsetKey(r) is not null && r.Diff != 0;

    /// <summary>서로 지울 수 있는 두 건인지 : 같은 점포, 한쪽은 입고·한쪽은 반품.</summary>
    public static bool CanOffset(ReconcileRow a, ReconcileRow b) =>
        CanOffsetRow(a) && CanOffsetRow(b) && a.StoreCode == b.StoreCode && a.Kind != b.Kind;

    /// <summary>[다른 날 건과 연결]을 시작할 수 있는 줄인지.</summary>
    public static bool CanStart(ReconcileRow r) => CanLink(r) || CanOffsetRow(r);

    /// <summary>row와 cand를 연결한 뒤 남는 차이(세븐 − 판매박사) = 두 줄 차이의 합(짝 없는 판매박사 건은 −금액, 세븐 건은 +금액).</summary>
    public static decimal RemainDiff(ReconcileRow row, ReconcileRow cand) => row.Diff + cand.Diff;

    /// <summary>후보 줄이 서로 지우기 후보인지(아니면 판매박사 ↔ 세븐 같은 구분 연결).</summary>
    public static bool IsOffsetCandidate(ReconcileRow row, ReconcileRow cand) => !(IsPairable(row, cand));

    private static bool IsPairable(ReconcileRow a, ReconcileRow b) =>
        a.StoreCode == b.StoreCode && a.Kind == b.Kind && ((IsPanOnly(a) && IsSevOnly(b)) || (IsSevOnly(a) && IsPanOnly(b)));

    /// <summary>
    /// 연결 후보 : 반대쪽 짝 없는 건 중 같은 점포·같은 구분, 날짜 앞뒤 10일 안(CandidateDays).
    /// 세븐 건이면 같은 점포의 짝 없는 세븐 건 중 반대 구분(반품 ↔ 입고)도 후보(세븐끼리 지우기, 2026-12-17).
    /// 연결 뒤 남는 차이가 작은 것 → 날짜가 가까운 것 순.
    /// </summary>
    public static List<ReconcileRow> Candidates(IEnumerable<ReconcileRow> rows, ReconcileRow row)
    {
        if (!CanStart(row)) return [];
        var day = (row.PanDate ?? row.SevDate)!.Value;
        return rows
            .Where(r => !ReferenceEquals(r, row) && OffsetKey(r) != OffsetKey(row)
                        && (IsPairable(row, r) || CanOffset(row, r)))
            .Select(r => (r, d: (r.PanDate ?? r.SevDate)!.Value, a: RemainDiff(row, r)))
            .Where(x => Math.Abs(x.d.DayNumber - day.DayNumber) <= CandidateDays)
            .OrderBy(x => Math.Abs(x.a))
            .ThenBy(x => Math.Abs(x.d.DayNumber - day.DayNumber))
            .ThenBy(x => x.d)
            .Select(x => x.r)
            .ToList();
    }

    /// <summary>짝 없는 판매박사 건과 짝 없는 세븐 건을 한 건으로 묶는다.</summary>
    public static ReconcileRow Combine(ReconcileRow pan, ReconcileRow sev)
    {
        if (!IsPanOnly(pan) || !IsSevOnly(sev) || pan.StoreCode != sev.StoreCode || pan.Kind != sev.Kind)
            throw new ArgumentException("같은 점포·같은 구분의 짝 없는 판매박사 건과 세븐 건만 연결할 수 있어요.");
        decimal pa = pan.PanAmount ?? 0m, sa = sev.SevAmount ?? 0m;
        var note = $"직접 연결함 · 출고 {pan.PanDate:M/d} → 입고 {sev.SevDate:M/d}" + (pa != sa ? $" · 금액 차이 {sa - pa:N0}원" : "");
        if (sev.Note.Length > 0) note += " / " + sev.Note;
        return new ReconcileRow
        {
            Status = ReconcileStatus.연결함,
            StoreCode = pan.StoreCode,
            StoreName = pan.StoreName.Length > 0 ? pan.StoreName : sev.StoreName,
            Kind = pan.Kind,
            PanDate = pan.PanDate,
            SevDate = sev.SevDate,
            PanAmount = pan.PanAmount,
            SevAmount = sev.SevAmount,
            Diff = sa - pa,
            Quantity = sev.Quantity,
            AdjustDate = sev.AdjustDate,
            Note = note,
            Memo = pan.Memo.Length > 0 ? pan.Memo : sev.Memo,
        };
    }

    /// <summary>직접 연결한 건을 다시 두 건(짝 없는 판매박사 건, 짝 없는 세븐 건)으로 나눈다.</summary>
    public static (ReconcileRow Pan, ReconcileRow Sev) Split(ReconcileRow linked)
    {
        if (linked.Status != ReconcileStatus.연결함) throw new ArgumentException("직접 연결한 건이 아니에요.");
        var pan = new ReconcileRow
        {
            Status = ReconcileStatus.세븐에없음, StoreCode = linked.StoreCode, StoreName = linked.StoreName, Kind = linked.Kind,
            PanDate = linked.PanDate, PanAmount = linked.PanAmount, Diff = -(linked.PanAmount ?? 0m),
        };
        var sevNote = linked.Note;
        int cut = sevNote.IndexOf(" / ", StringComparison.Ordinal);
        sevNote = cut >= 0 ? sevNote[(cut + 3)..] : "";
        var sev = new ReconcileRow
        {
            Status = ReconcileStatus.판매박사에없음, StoreCode = linked.StoreCode, StoreName = linked.StoreName, Kind = linked.Kind,
            SevDate = linked.SevDate, SevAmount = linked.SevAmount, Diff = linked.SevAmount ?? 0m,
            Quantity = linked.Quantity, AdjustDate = linked.AdjustDate, Note = sevNote,
        };
        return (pan, sev);
    }

    /// <summary>서로 지우기 : 두 줄을 각각 '연결함'으로(합치지 않음). 참고에 상대 건과 차이 합계를 적는다.</summary>
    public static (ReconcileRow A, ReconcileRow B) Offset(ReconcileRow a, ReconcileRow b)
    {
        if (!CanOffset(a, b))
            throw new ArgumentException("같은 점포의 확인 필요 입고 건과 반품 건만 서로 지울 수 있어요.");
        decimal sum = a.Diff + b.Diff;
        return (OffsetRow(a, b, sum), OffsetRow(b, a, sum));
    }

    /// <summary>한 건을 짧게 : "세븐 12/10 입고 11,690원", "판매박사 12/3 반품 −5,000원", "12/2 입고 차이 +22,270원".</summary>
    public static string Describe(ReconcileRow r)
    {
        if (r.PanDate is not null && r.SevDate is not null)
            return $"{r.PanDate:M/d} {r.Kind} 차이 {r.Diff:+#,0;-#,0;0}원";
        return r.PanDate is not null ? $"판매박사 {r.PanDate:M/d} {r.Kind} {r.PanAmount:N0}원" : $"세븐 {r.SevDate:M/d} {r.Kind} {r.SevAmount:N0}원";
    }

    private static ReconcileRow OffsetRow(ReconcileRow me, ReconcileRow other, decimal sum)
    {
        var note = $"{OffsetPrefix}{Describe(other)}과 서로 지움 · 차이 합계 {sum:N0}원";
        if (me.Note.Length > 0) note += " / " + me.Note;
        return new ReconcileRow
        {
            Status = ReconcileStatus.연결함, StoreCode = me.StoreCode, StoreName = me.StoreName, Kind = me.Kind,
            PanDate = me.PanDate, SevDate = me.SevDate, PanAmount = me.PanAmount, SevAmount = me.SevAmount,
            Diff = me.Diff, Quantity = me.Quantity, AdjustDate = me.AdjustDate, Note = note, Memo = me.Memo,
        };
    }

    /// <summary>서로 지우기로 연결한 줄을 원래 확인 필요 건으로 되돌린다(양쪽 있음 → 금액 불일치, 한쪽만 → 그쪽 없음).</summary>
    public static ReconcileRow RevertOffset(ReconcileRow linked)
    {
        if (!IsOffset(linked)) throw new ArgumentException("서로 지우기로 연결한 건이 아니에요.");
        var note = linked.Note;
        int cut = note.IndexOf(" / ", StringComparison.Ordinal);
        note = cut >= 0 ? note[(cut + 3)..] : "";
        var status = linked.PanDate is not null && linked.SevDate is not null ? ReconcileStatus.금액다름
                   : linked.PanDate is not null ? ReconcileStatus.세븐에없음 : ReconcileStatus.판매박사에없음;
        return new ReconcileRow
        {
            Status = status, StoreCode = linked.StoreCode, StoreName = linked.StoreName, Kind = linked.Kind,
            PanDate = linked.PanDate, SevDate = linked.SevDate, PanAmount = linked.PanAmount, SevAmount = linked.SevAmount,
            Diff = linked.Diff, Quantity = linked.Quantity, AdjustDate = linked.AdjustDate, Note = note,
        };
    }

    /// <summary>
    /// 키(점포|구분|P·S|날짜)로 그 쪽만 가리키는 빈 줄(확인 완료 풀기용 : 키 하나만 풀어도 그 줄은 확인 전이 됨). 형식이 다르면 null.
    /// </summary>
    public static ReconcileRow? RowFromKey(string key)
    {
        var p = key.Split('|');
        if (p.Length != 4 || p[2] is not ("S" or "P") || !Enum.TryParse<TradeKind>(p[1], out var kind)
            || !DateOnly.TryParseExact(p[3], "yyyy-MM-dd", out var d)) return null;
        return new ReconcileRow
        {
            Status = p[2] == "S" ? ReconcileStatus.판매박사에없음 : ReconcileStatus.세븐에없음, StoreCode = p[0], StoreName = "", Kind = kind,
            SevDate = p[2] == "S" ? d : null, PanDate = p[2] == "P" ? d : null,
        };
    }

    /// <summary>
    /// 저장된 결과에 이미 묶여 있는 줄('연결함')을 원래 짝 없는 건으로 되돌린다. 그 뒤 <see cref="Apply"/>로 지금 연결을 다시 건다
    /// (정산 뒤에 연결을 풀었으면 바로 풀린 모습으로 보이게, 2026-12-17).
    /// </summary>
    public static List<ReconcileRow> Unapply(IEnumerable<ReconcileRow> rows)
    {
        var list = new List<ReconcileRow>();
        foreach (var r in rows)
        {
            if (r.Status != ReconcileStatus.연결함) { list.Add(r); continue; }
            if (IsOffset(r)) { list.Add(RevertOffset(r)); continue; }
            if (r.PanDate is null || r.SevDate is null) { list.Add(r); continue; }
            var (pan, sev) = Split(r);
            list.Add(pan);
            list.Add(sev);
        }
        return list;
    }

    /// <summary>
    /// 저장된 연결을 결과 줄에 적용 : 두 키가 모두 짝 없는 건으로 남아 있으면 한 건으로 묶는다.
    /// (자동으로 다른 건과 짝이 맞았으면 그 연결은 쓰지 않는다.) 줄 순서는 묶인 줄을 판매박사 쪽 자리에 둔다.
    /// </summary>
    public static List<ReconcileRow> Apply(IReadOnlyList<ReconcileRow> rows, IEnumerable<ReconcileLink> links)
    {
        var list = rows.ToList();
        foreach (var link in links)
        {
            if (IsOffsetLink(link))
            {
                int ai = list.FindIndex(r => CanOffsetRow(r) && OffsetKey(r) == link.PanKey);
                int bi = list.FindIndex(r => CanOffsetRow(r) && OffsetKey(r) == link.SevKey);
                if (ai < 0 || bi < 0 || !CanOffset(list[ai], list[bi])) continue;
                (list[ai], list[bi]) = Offset(list[ai], list[bi]);
                continue;
            }
            int pi = list.FindIndex(r => IsPanOnly(r) && r.PanKey == link.PanKey);
            int si = list.FindIndex(r => IsSevOnly(r) && r.SevKey == link.SevKey);
            if (pi < 0 || si < 0) continue;
            var combined = Combine(list[pi], list[si]);
            list[pi] = combined;
            list.RemoveAt(si);
        }
        return list;
    }
}
