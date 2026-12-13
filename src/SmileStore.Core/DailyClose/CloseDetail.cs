using System.Globalization;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Reconcile;
using SmileStore.Core.Storage;

namespace SmileStore.Core.DailyClose;

/// <summary>저장된 세븐 품목 (점포 × 입고일). Ok가 false면 받지 못함(Message).</summary>
public sealed record SevDayItems(string StoreCode, DateOnly WarhDate, bool Ok, string Message, DateTime FetchedAt, IReadOnlyList<WarhItem> Items);

/// <summary>저장된 판매박사 품목 + 받은 시각.</summary>
public sealed record PanDayItems(PanStoreDayItems Items, DateTime FetchedAt);

/// <summary>상세 창 한 줄 : 같은 세븐 상품(바코드)끼리 판매박사·세븐 수량·금액. 반품은 양수로 보여 준다.</summary>
public sealed record CloseDetailLine(string Name, string? Barcode, string PanNames,
                                     decimal? PanQty, decimal? PanAmount, int? SevQty, decimal? SevAmount, string Note)
{
    public decimal QtyDiff => (SevQty ?? 0) - (PanQty ?? 0);
    public decimal AmountDiff => (SevAmount ?? 0) - (PanAmount ?? 0);
    public bool Differs => QtyDiff != 0 || AmountDiff != 0;
}

/// <summary>상세 창에 보일 내용 전체.</summary>
public sealed record CloseDetailView(
    ReconcileRow Row,
    DateOnly? PanDate,
    DateOnly? SevDate,
    PanDayItems? Pan,
    SevDayItems? Sev,
    IReadOnlyList<CloseDetailLine> Lines,
    IReadOnlyList<string> Notes)
{
    public decimal PanTotal => Lines.Sum(l => l.PanAmount ?? 0);
    public decimal SevTotal => Lines.Sum(l => l.SevAmount ?? 0);
}

/// <summary>
/// 일정산 확인 필요 건의 품목 저장소 (2026-12-11, 결과 화면 상세 창).
/// 판매박사 : 점포 × 구분 × 출고일, 세븐 : 점포 × 입고일. 같은 키는 가장 최근 정산 때 받은 값으로 교체한다.
/// </summary>
public sealed class CloseDetailRepository
{
    private readonly SmileDatabase _db;

    public CloseDetailRepository(SmileDatabase db) => _db = db;

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string Code(string c) => ReconcileRules.CodeKey(c);

    public void SavePan(IEnumerable<PanStoreDayItems> days, DateTime fetchedAt)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var d in days)
        {
            var key = new object[] { Code(d.StoreCode), d.Kind.ToString(), D(d.ShipDate) };
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM close_pan_line   WHERE store_code = $s AND kind = $k AND ship_date = $d;
                    DELETE FROM close_pan_detail WHERE store_code = $s AND kind = $k AND ship_date = $d;
                    """;
                Key(del, key);
                del.ExecuteNonQuery();
            }
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO close_pan_detail (store_code, kind, ship_date, store_name, slip_count, slip_total, fetched_at)
                    VALUES ($s, $k, $d, $n, $c, $t, $f)
                    """;
                Key(ins, key);
                ins.Parameters.AddWithValue("$n", d.StoreName);
                ins.Parameters.AddWithValue("$c", d.SlipCount);
                ins.Parameters.AddWithValue("$t", (long)Math.Round(d.SlipTotal, MidpointRounding.AwayFromZero));
                ins.Parameters.AddWithValue("$f", fetchedAt.ToString("yyyy-MM-dd HH:mm:ss"));
                ins.ExecuteNonQuery();
            }
            for (int i = 0; i < d.Lines.Count; i++)
            {
                var l = d.Lines[i];
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO close_pan_line (store_code, kind, ship_date, line_no, slip_id, product_id, name, qty, unit_price, amount)
                    VALUES ($s, $k, $d, $i, $sl, $p, $n, $q, $u, $a)
                    """;
                Key(ins, key);
                ins.Parameters.AddWithValue("$i", i);
                ins.Parameters.AddWithValue("$sl", l.SlipId);
                ins.Parameters.AddWithValue("$p", (object?)l.ProductId ?? DBNull.Value);
                ins.Parameters.AddWithValue("$n", l.Name);
                ins.Parameters.AddWithValue("$q", (double)l.Qty);
                ins.Parameters.AddWithValue("$u", (double)l.UnitPrice);
                ins.Parameters.AddWithValue("$a", (double)l.Amount);
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    /// <summary>세븐 품목 저장. 입고·조정·반품이 있는 행만 남긴다(목록은 수량 0인 상품까지 69행쯤 옴).</summary>
    public void SaveSev(IEnumerable<SevDayItems> days)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var d in days)
        {
            var key = new object[] { Code(d.StoreCode), D(d.WarhDate) };
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM close_sev_line   WHERE store_code = $s AND warh_date = $k;
                    DELETE FROM close_sev_detail WHERE store_code = $s AND warh_date = $k;
                    """;
                del.Parameters.AddWithValue("$s", key[0]);
                del.Parameters.AddWithValue("$k", key[1]);
                del.ExecuteNonQuery();
            }
            using (var ins = conn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO close_sev_detail (store_code, warh_date, ok, message, fetched_at) VALUES ($s, $k, $o, $m, $f)";
                ins.Parameters.AddWithValue("$s", key[0]);
                ins.Parameters.AddWithValue("$k", key[1]);
                ins.Parameters.AddWithValue("$o", d.Ok ? 1 : 0);
                ins.Parameters.AddWithValue("$m", d.Message);
                ins.Parameters.AddWithValue("$f", d.FetchedAt.ToString("yyyy-MM-dd HH:mm:ss"));
                ins.ExecuteNonQuery();
            }
            int no = 0;
            foreach (var it in d.Items.Where(i => i.HasAnyEntry))
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO close_sev_line (store_code, warh_date, line_no, barcode, item_code, item_name, warh_qty, djs_qty, rt_qty, status, cost_price, slip_no)
                    VALUES ($s, $k, $i, $b, $c, $n, $w, $j, $r, $st, $p, $sn)
                    """;
                ins.Parameters.AddWithValue("$s", key[0]);
                ins.Parameters.AddWithValue("$k", key[1]);
                ins.Parameters.AddWithValue("$i", no++);
                ins.Parameters.AddWithValue("$b", (object?)it.Barcode ?? DBNull.Value);
                ins.Parameters.AddWithValue("$c", (object?)it.ItemCode ?? DBNull.Value);
                ins.Parameters.AddWithValue("$n", (object?)it.ItemName ?? DBNull.Value);
                ins.Parameters.AddWithValue("$w", it.WarhQty);
                ins.Parameters.AddWithValue("$j", it.DjsQty);
                ins.Parameters.AddWithValue("$r", it.RtQty);
                ins.Parameters.AddWithValue("$st", it.Status);
                ins.Parameters.AddWithValue("$p", (object?)it.CostPrice ?? DBNull.Value);
                ins.Parameters.AddWithValue("$sn", it.SlipNo);
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    public PanDayItems? GetPan(string storeCode, TradeKind kind, DateOnly shipDate)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT store_name, slip_count, slip_total, fetched_at FROM close_pan_detail WHERE store_code = $s AND kind = $k AND ship_date = $d";
        Key(cmd, [Code(storeCode), kind.ToString(), D(shipDate)]);
        string name; int count; long total; DateTime at;
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return null;
            name = r.IsDBNull(0) ? "" : r.GetString(0);
            count = r.GetInt32(1);
            total = r.GetInt64(2);
            at = DateTime.Parse(r.GetString(3), CultureInfo.InvariantCulture);
        }
        var lines = new List<PanSlipLine>();
        using (var q = conn.CreateCommand())
        {
            q.CommandText = """
                SELECT slip_id, product_id, name, qty, unit_price, amount FROM close_pan_line
                 WHERE store_code = $s AND kind = $k AND ship_date = $d ORDER BY line_no
                """;
            Key(q, [Code(storeCode), kind.ToString(), D(shipDate)]);
            using var r = q.ExecuteReader();
            while (r.Read())
                lines.Add(new PanSlipLine(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2),
                                          (decimal)r.GetDouble(3), (decimal)r.GetDouble(4), (decimal)r.GetDouble(5)));
        }
        return new PanDayItems(new PanStoreDayItems(Code(storeCode), name, shipDate, count, total, lines) { Kind = kind }, at);
    }

    public SevDayItems? GetSev(string storeCode, DateOnly warhDate)
    {
        using var conn = _db.OpenConnection();
        bool ok; string msg; DateTime at;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT ok, message, fetched_at FROM close_sev_detail WHERE store_code = $s AND warh_date = $k";
            cmd.Parameters.AddWithValue("$s", Code(storeCode));
            cmd.Parameters.AddWithValue("$k", D(warhDate));
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            ok = r.GetInt32(0) != 0;
            msg = r.IsDBNull(1) ? "" : r.GetString(1);
            at = DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture);
        }
        var items = new List<WarhItem>();
        using (var q = conn.CreateCommand())
        {
            q.CommandText = """
                SELECT line_no, barcode, item_code, item_name, warh_qty, djs_qty, rt_qty, status, cost_price, slip_no FROM close_sev_line
                 WHERE store_code = $s AND warh_date = $k ORDER BY line_no
                """;
            q.Parameters.AddWithValue("$s", Code(storeCode));
            q.Parameters.AddWithValue("$k", D(warhDate));
            using var r = q.ExecuteReader();
            while (r.Read())
                items.Add(new WarhItem(r.GetInt32(0), S(r, 1), S(r, 2), S(r, 3), r.GetInt32(4), r.IsDBNull(8) ? null : r.GetInt32(8), null)
                {
                    DjsQty = r.GetInt32(5), RtQty = r.GetInt32(6), Status = r.GetString(7), SlipNo = r.GetString(9),
                });
        }
        return new SevDayItems(Code(storeCode), warhDate, ok, msg, at, items);

        static string? S(Microsoft.Data.Sqlite.SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static void Key(Microsoft.Data.Sqlite.SqliteCommand cmd, object[] key)
    {
        cmd.Parameters.AddWithValue("$s", key[0]);
        cmd.Parameters.AddWithValue("$k", key[1]);
        if (key.Length > 2) cmd.Parameters.AddWithValue("$d", key[2]);
    }
}

/// <summary>상세 창 만들기 규칙.</summary>
public static class CloseDetailBuilder
{
    /// <summary>
    /// 일정산 때 품목을 받을 대상 : 확인 필요 건마다 판매박사(점포·구분·출고일), 세븐(점포·입고일).
    /// 세븐 입고 이력 미존재 건은 출고일을 입고일로 보고 세븐 목록도 받는다(그날 포탈이 비어 있었는지 남김).
    /// </summary>
    public static (List<(string StoreCode, TradeKind Kind, DateOnly Date)> Pan, List<(string StoreCode, string StoreName, DateOnly Date)> Sev)
        Targets(IEnumerable<ReconcileRow> rows)
    {
        var check = rows.Where(r => r.Status.NeedsCheck()).ToList();
        var pan = check.Where(r => r.PanDate is not null)
                       .Select(r => (ReconcileRules.CodeKey(r.StoreCode), r.Kind, r.PanDate!.Value)).Distinct().ToList();
        // 포탈 조회에는 원래 점포코드를 쓰고(앞자리 0 포함), 같은 점포는 앞자리 0을 뺀 키로 묶는다
        var sev = check.Select(r => (Raw: r.StoreCode.Trim(), Code: ReconcileRules.CodeKey(r.StoreCode), r.StoreName, Date: r.SevDate ?? r.PanDate))
                       .Where(x => x.Date is not null)
                       .GroupBy(x => (x.Code, x.Date!.Value))
                       .Select(g => (g.First().Raw, g.First().StoreName, g.Key.Value)).ToList();
        return (pan, sev);
    }

    /// <summary>바코드(없으면 상품코드)별 세븐 수량.</summary>
    public sealed record SevCount(string Key, WarhItem First, int Warh, int Base, int Return, bool Adjusted, int Slips);

    /// <summary>
    /// 포탈 목록을 상품별로 센다. 같은 상품 행이 입고 전표 × 반품 건 수만큼 되풀이되므로
    /// 입고량 = 입고 전표(slipNo)마다 첫 행의 입고량 합, 반품 = 첫 입고 전표 묶음 행들의 반품수량 합.
    /// (2026-12-11 명동역점 12/2 : 바나나 전표 2장 × 반품 1건, 혼합세트 전표 2장 × 반품 2건 → 결과 입고 318,220·반품 44,540과 같음)
    /// </summary>
    public static IReadOnlyList<SevCount> CountByBarcode(IEnumerable<WarhItem> items) =>
        items.Where(i => i.HasAnyEntry)
             .GroupBy(i => i.Barcode ?? $"S:{i.ItemCode}")
             .Select(g =>
             {
                 var bySlip = g.GroupBy(i => i.SlipNo).ToList();
                 int warh = bySlip.Sum(s => s.First().WarhQty), bas = bySlip.Sum(s => s.First().BaseQty);
                 int rt = bySlip[0].Sum(i => i.RtQty);
                 return new SevCount(g.Key, g.First(), warh, bas, rt, bySlip.Any(s => s.First().Status == "2"), bySlip.Count);
             })
             .ToList();

    /// <summary>
    /// 판매박사 품목과 세븐 품목을 바코드로 짝지어 한 줄씩. 입고 건은 세븐 입고량(반품 빼기 전), 반품 건은 세븐 반품수량.
    /// 반품은 판매박사·세븐 모두 양수로 보여 준다. 바코드가 없는 판매박사 상품은 따로 한 줄.
    /// </summary>
    public static CloseDetailView Build(ReconcileRow row, PanDayItems? pan, SevDayItems? sev, IReadOnlyDictionary<long, string> barcodes)
    {
        bool isReturn = row.Kind == TradeKind.반품;
        var notes = new List<string>();
        var groups = new Dictionary<string, (string Name, string? Barcode, List<string> PanNames, decimal Qty, decimal Amount, int? SevQty, decimal? SevAmount, List<string> Note)>();

        if (pan is not null)
        {
            foreach (var g in pan.Items.Lines.GroupBy(l => l.ProductId))
            {
                var name = g.First().Name;
                string? bc = g.Key is { } id && barcodes.TryGetValue(id, out var b) ? b : null;
                var key = bc ?? $"P:{g.Key}:{name}";
                decimal qty = g.Sum(l => l.Qty), amt = g.Sum(l => l.Amount);
                if (isReturn) { qty = Math.Abs(qty); amt = Math.Abs(amt); }
                if (groups.TryGetValue(key, out var cur))
                {
                    cur.PanNames.Add(name);
                    groups[key] = cur with { Qty = cur.Qty + qty, Amount = cur.Amount + amt };
                }
                else
                {
                    var note = new List<string>();
                    if (bc is null) note.Add(g.Key is null ? "판매박사 상품 번호 없음" : "바코드 미등록");
                    groups[key] = (name, bc, [name], qty, amt, null, null, note);
                }
            }
        }

        if (sev is { Ok: true })
        {
            foreach (var c0 in CountByBarcode(sev.Items))
            {
                var it = c0.First;
                int q = isReturn ? c0.Return : c0.Base;
                if (q == 0 && !groups.ContainsKey(c0.Key)) continue;
                decimal? amt = it.CostPrice is { } c ? (decimal)q * c : null;
                var key = c0.Key;
                var note = new List<string>();
                if (!isReturn && c0.Adjusted) note.Add($"점주 조정 (입고 {c0.Warh} → 조정 {c0.Base})");
                if (!isReturn && c0.Return != 0) note.Add($"같은 날 반품 {c0.Return}");
                if (groups.TryGetValue(key, out var cur))
                    groups[key] = cur with { Name = it.ItemName ?? cur.Name, SevQty = (cur.SevQty ?? 0) + q, SevAmount = (cur.SevAmount ?? 0) + (amt ?? 0), Note = [.. cur.Note, .. note] };
                else
                    groups[key] = (it.ItemName ?? it.ItemCode ?? "", it.Barcode, [], 0, 0, q, amt, note);
            }
        }

        var lines = groups.Values.Select(g => new CloseDetailLine(
                g.Name, g.Barcode, string.Join(" + ", g.PanNames),
                g.PanNames.Count > 0 ? g.Qty : null, g.PanNames.Count > 0 ? g.Amount : null,
                sev is { Ok: true } ? g.SevQty ?? 0 : null, sev is { Ok: true } ? g.SevAmount ?? 0 : null,
                string.Join(", ", g.Note)))
            .OrderByDescending(l => l.Differs).ThenBy(l => l.Name, StringComparer.CurrentCulture).ToList();

        DateOnly? sevDate = row.SevDate ?? row.PanDate;
        if (pan is null && row.PanDate is not null) notes.Add("판매박사 품목을 저장하지 않은 건이에요. (품목 저장 전 정산했거나 저장에 실패)");
        if (sev is null && sevDate is not null) notes.Add("세븐 품목을 저장하지 않은 건이에요. (품목 저장 전 정산했거나 받기 전)");
        if (sev is { Ok: false }) notes.Add($"세븐 품목을 받지 못했어요 : {sev.Message}");
        if (row.SevDate is null && row.PanDate is not null && sev is { Ok: true })
            notes.Add($"세븐 입고 이력이 없는 건이라 출고일({row.PanDate:M/d})의 포탈 목록을 보여 줘요.");
        if (pan is not null && row.PanAmount is { } pa && Math.Abs(pan.Items.SlipTotal) != Math.Abs(pa))
            notes.Add($"판매박사 품목 합계({Math.Abs(pan.Items.SlipTotal):N0}원)가 결과 표({Math.Abs(pa):N0}원)와 달라요. 정산 뒤 전표가 바뀌었을 수 있어요.");
        if (lines.Any(l => l.Note.Contains("바코드 미등록")))
            notes.Add("바코드가 없는 판매박사 상품은 세븐 상품과 짝짓지 못해요. 판매박사 상품의 품목코드 칸에 세븐 바코드를 넣어 주세요.");
        var view = new CloseDetailView(row, row.PanDate, sevDate, pan, sev, lines, notes);
        if (sev is { Ok: true } && row.SevAmount is { } sa && Math.Abs(sa) != view.SevTotal)
            notes.Add($"세븐 품목 합계({view.SevTotal:N0}원)가 결과 표({Math.Abs(sa):N0}원)와 달라요. 정산 뒤 포탈 자료가 바뀌었거나 원가가 없는 상품이 있을 수 있어요.");
        return view;
    }
}
