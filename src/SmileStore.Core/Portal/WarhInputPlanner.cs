using System.Text;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.Core.Portal;

/// <summary>
/// 미리 보기 한 줄 = 포탈 상품 1개(같은 바코드의 판매박사 상품은 합침) 또는 넣을 수 없는 판매박사 상품 1개.
/// Problem이 있으면 이 건은 넣지 않는다.
/// </summary>
public sealed record WarhInputLine(
    string? Barcode,
    IReadOnlyList<string> PanNames,
    decimal PanQty,
    decimal PanAmount,
    WarhItem? Portal,
    int NewQty,
    string? Problem)
{
    public int OldQty => Portal?.WarhQty ?? 0;
    /// <summary>세븐 원가 단가로 계산한 금액(포탈 단가가 없으면 null).</summary>
    public long? PortalAmount => Portal?.CostPrice is { } c ? (long)c * NewQty : null;
}

/// <summary>실제로 포탈에 보낼 변경 1건(10-3 저장에서 사용).</summary>
public sealed record WarhChange(int RowIndex, string Barcode, string? ItemCode, string? ItemName, int OldQty, int NewQty);

/// <summary>
/// 한 점포 × 출고일 입고 건의 포탈 입력 계획(미리 보기) (requirement 5.8).
/// Blockers가 하나라도 있으면 저장하지 않는다(일부만 넣지 않음). Warnings는 알리기만 한다.
/// </summary>
public sealed record WarhInputPlan(
    PanStoreDayItems Pan,
    WarhList Portal,
    IReadOnlyList<WarhInputLine> Lines,
    IReadOnlyList<WarhItem> AlreadyEntered,   // 입고·조정이 이미 들어간 상품(반품만 있는 상품은 빼고)
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings)
{
    public bool CanSave => Blockers.Count == 0;

    /// <summary>판매박사 금액(전표 합계 = 일정산 판매박사 금액).</summary>
    public long PanTotal => (long)Math.Round(Pan.SlipTotal, MidpointRounding.AwayFromZero);

    /// <summary>넣을 수량 × 세븐 원가 단가 합계(= 넣은 뒤 일정산 세븐 금액 예상).</summary>
    public long PortalTotal => Lines.Where(l => l.Problem is null).Sum(l => l.PortalAmount ?? 0);

    public IReadOnlyList<WarhChange> Changes =>
        CanSave
            ? Lines.Where(l => l.Portal is not null && l.NewQty != l.OldQty)
                   .Select(l => new WarhChange(l.Portal!.RowIndex, l.Barcode!, l.Portal.ItemCode, l.Portal.ItemName, l.OldQty, l.NewQty))
                   .ToList()
            : [];

    /// <summary>로그·개발자 확인용 글.</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[{Pan.StoreCode} {Pan.StoreName}] 출고일 {Pan.ShipDate:yyyy-MM-dd} → 포탈 입고일 {Portal.Query.WarhDate:yyyy-MM-dd}");
        sb.AppendLine($"  판매박사 입고 전표 {Pan.SlipCount}장 {PanTotal:N0}원 / 넣은 뒤 세븐 예상 {PortalTotal:N0}원 / " +
                      (CanSave ? $"넣을 수 있음 (바뀌는 상품 {Changes.Count}개)" : "넣을 수 없음"));
        foreach (var b in Blockers) sb.AppendLine("  [못 넣음] " + b);
        foreach (var w in Warnings) sb.AppendLine("  [주의] " + w);
        sb.AppendLine("  판매박사 상품 | 바코드 | 포탈 상품 | 지금 → 넣을 수량 | 세븐 단가 금액 | 판매박사 금액 | 문제");
        foreach (var l in Lines)
            sb.AppendLine($"  {string.Join(" + ", l.PanNames)} | {l.Barcode} | {l.Portal?.ItemName} | {l.OldQty} → {l.NewQty} | " +
                          $"{l.PortalAmount:N0} | {l.PanAmount:N0} | {l.Problem}");
        return sb.ToString();
    }
}

/// <summary>판매박사 품목 + 바코드 표(판매박사 품목코드) + 포탈 목록 → 입력 계획 (requirement 5.8, plan 3.7). UI 없음.</summary>
public static class WarhInputPlanner
{
    public static WarhInputPlan Build(PanStoreDayItems pan, IReadOnlyDictionary<long, string> barcodes, WarhList portal)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        var lines = new List<WarhInputLine>();

        if (SevenWarhApi.NormalizeStore(pan.StoreCode) != SevenWarhApi.NormalizeStore(portal.Query.StoreCode)
            || pan.ShipDate != portal.Query.WarhDate)
            blockers.Add($"판매박사 건({pan.StoreCode} {pan.ShipDate:M/d})과 포탈 목록({portal.Query.StoreCode} {portal.Query.WarhDate:M/d})이 다릅니다.");
        if (pan.Lines.Count == 0)
            blockers.Add("판매박사에 이 날 입고 전표 품목이 없습니다.");

        // 1) 판매박사 상품별로 합친다 (상품 번호가 없으면 이름으로)
        var products = pan.Lines
            .GroupBy(l => l.ProductId is { } id ? $"#{id}" : "이름:" + l.Name)
            .Select(g => new
            {
                Id = g.First().ProductId,
                Name = g.Select(x => x.Name).FirstOrDefault(n => n.Length > 0) ?? "(이름 없음)",
                Qty = g.Sum(x => x.Qty),
                Amount = g.Sum(x => x.Amount),
                HasNegative = g.Any(x => x.Qty < 0),
            })
            .ToList();

        // 2) 상품마다 바코드 확인. 문제 없는 것은 바코드로 묶는다
        var ok = new List<(string Barcode, string Name, decimal Qty, decimal Amount)>();
        foreach (var p in products)
        {
            string? problem = null;
            string? barcode = p.Id is { } id ? barcodes.GetValueOrDefault(id) : null;
            if (p.HasNegative) problem = "수량이 음수인 줄이 있어요";
            else if (p.Qty <= 0) problem = "수량이 0 이하예요";
            else if (p.Qty != decimal.Truncate(p.Qty)) problem = "수량이 정수가 아니에요";
            else if (p.Id is null) problem = "판매박사 상품 번호가 없어요";
            else if (barcode is null) problem = "판매박사 품목코드(바코드)가 비어 있어요";
            else if (!ProductBarcodeRepository.IsValid(barcode)) problem = "바코드가 13자리 숫자가 아니에요";

            if (problem is null) ok.Add((barcode!, p.Name, p.Qty, p.Amount));
            else lines.Add(new WarhInputLine(barcode, [p.Name], p.Qty, p.Amount, null, 0, problem));
        }

        // 3) 바코드별로 포탈 행을 찾는다 (정확히 1행일 때만)
        foreach (var g in ok.GroupBy(x => x.Barcode))
        {
            var names = g.Select(x => x.Name).ToList();
            var qty = g.Sum(x => x.Qty);
            var amount = g.Sum(x => x.Amount);
            var rows = portal.Items.Where(i => i.Barcode == g.Key).ToList();
            if (rows.Count == 0)
                lines.Add(new WarhInputLine(g.Key, names, qty, amount, null, 0, "포탈 상품 목록에 이 바코드가 없어요"));
            else if (rows.Count > 1)
                lines.Add(new WarhInputLine(g.Key, names, qty, amount, null, 0, $"포탈 상품 목록에 이 바코드가 {rows.Count}개 있어요"));
            else if (rows[0].CostPrice is null)
                lines.Add(new WarhInputLine(g.Key, names, qty, amount, rows[0], (int)qty, "포탈에 이 상품 단가가 없어요"));
            else
                lines.Add(new WarhInputLine(g.Key, names, qty, amount, rows[0], (int)qty, null));
        }

        var bad = lines.Where(l => l.Problem is not null).ToList();
        if (bad.Count > 0)
            blockers.Add($"넣을 수 없는 상품이 {bad.Count}개 있어요 : " +
                         string.Join(", ", bad.Select(l => $"{string.Join("+", l.PanNames)}({l.Problem})")));

        // 4) 포탈에 이미 입고·조정이 들어간 상품이 있으면 사람이 확인 (점주 일부 입력·다른 날짜 짝 가능성).
        //    조정이 들어간 상품(상태 2)은 입고수량을 바꿔도 최종수량이 바뀌지 않으므로 더더욱 넣으면 안 됨.
        //    반품만 있는 상품은 막지 않고 알린다(반품은 입고와 별개 기록, 2026-12-13 사용자 결정)
        var entered = portal.Items.Where(i => i.HasInOrAdjust).ToList();
        if (entered.Count > 0)
            blockers.Add("포탈에 이 날 이미 입고·조정이 들어간 상품이 있어요 : " +
                         string.Join(", ", entered.Select(i => $"{i.ItemName} 입고 {i.WarhQty}" +
                             (i.DjsQty != 0 || i.Status == "2" ? $" 조정 {i.DjsQty}" : "") + (i.RtQty != 0 ? $" 반품 {i.RtQty}" : "") +
                             $" → 최종 {i.FinalQty}개")));
        var returnsOnly = portal.Items.Where(i => i.RtQty != 0 && !i.HasInOrAdjust).ToList();
        if (returnsOnly.Count > 0)
            warnings.Add("이 날 포탈에 반품이 있어요(입고는 없음) : " +
                         string.Join(", ", returnsOnly.Select(i => $"{i.ItemName} 반품 {i.RtQty}")) +
                         ". 반품은 그대로 두고 입고만 넣어요. 넣은 뒤 포탈 화면에서 반품이 그대로인지 확인해 주세요.");

        // 5) 금액 확인 (막지는 않음)
        var panLineSum = pan.Lines.Sum(l => l.Amount);
        if (Math.Round(panLineSum) != Math.Round(pan.SlipTotal))
            warnings.Add($"판매박사 전표 금액({pan.SlipTotal:N0}원)과 품목 금액 합계({panLineSum:N0}원)가 다릅니다.");
        var plan = new WarhInputPlan(pan, portal,
            lines.OrderBy(l => l.Problem is null).ThenBy(l => string.Join("", l.PanNames), StringComparer.CurrentCulture).ToList(),
            entered, blockers, warnings);
        if (bad.Count == 0 && plan.PortalTotal != plan.PanTotal)
            warnings.Add($"세븐 단가로 계산한 금액({plan.PortalTotal:N0}원)이 판매박사 금액({plan.PanTotal:N0}원)과 달라요. " +
                         "단가가 달라 다음 정산에서 금액 불일치가 될 수 있어요.");
        foreach (var l in lines.Where(l => l.Problem is null && l.PortalAmount is { } a && a != (long)Math.Round(l.PanAmount)))
            warnings.Add($"{string.Join("+", l.PanNames)} : 세븐 단가 {l.Portal!.CostPrice:N0}원 × {l.NewQty} = {l.PortalAmount:N0}원, 판매박사 {l.PanAmount:N0}원");
        return plan;
    }
}
