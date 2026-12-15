using System.Globalization;
using System.Text;
using SmileStore.Core.Firebird;
using SmileStore.Core.Portal;
using SmileStore.Core.Storage;

namespace SmileStore.App.Portal;

/// <summary>
/// 개발자 확인용 실행 모드 (plan 10-1) : 포탈 [입고 및 조정] 목록을 조회만 해서
/// 바코드로 짝지을 수 있는지(모든 행에 바코드, 바코드당 1행) 보고서로 남긴다. 포탈 자료는 바꾸지 않는다.
///
///   스마일상회.exe --portal-check 점포코드:점포명:yyyyMMdd [점포코드:점포명:yyyyMMdd ...]
///
/// 개발 모드(appsettings Environment=Development)에서만 동작. 보고서 : logs\portal\상품목록확인_yyyyMMdd_HHmmss.txt
/// 종료 코드 : 0 = 모두 바코드 짝짓기 가능, 1 = 문제 있는 목록 있음, 2 = 실행 실패
///
/// 입력 계획 미리 보기 (plan 10-2) : 판매박사 품목 + 판매박사 품목코드(바코드) + 포탈 목록으로 넣을 내용을 계산만 한다(저장 안 함).
///   스마일상회.exe --portal-preview 점포코드:yyyyMMdd [점포코드:yyyyMMdd ...]   (날짜 = 판매박사 출고일 = 포탈 입고일)
/// 보고서 : logs\portal\입력미리보기_yyyyMMdd_HHmmss.txt. 종료 코드 : 0 = 모두 넣을 수 있음, 1 = 못 넣는 건 있음, 2 = 실행 실패
///
/// 재고 확인 (발주서 재고 채우기, 2026-12-11) : 직납 재고 현황(이번 달, 수량)을 조회만 해서 상품별 기말재고와
/// 판매박사 품목코드(바코드)로 짝지어지는 상품코드를 보고서로 남긴다.
///   스마일상회.exe --portal-stock 점포코드:점포명 [점포코드:점포명 ...]
/// 보고서 : logs\portal\재고확인_yyyyMMdd_HHmmss.txt. 종료 코드 : 0 = 모두 조회됨, 1 = 조회 안 된 점포 있음, 2 = 실행 실패
/// </summary>
internal static class PortalWarhCheckCommand
{
    public const string Arg = "--portal-check";
    public const string PreviewArg = "--portal-preview";
    public const string StockArg = "--portal-stock";
    public const string CloseArg = "--portal-close";

    public static int RunStock(AppHost host, IReadOnlyList<string> targets) => RunReport(host, "재고확인", "포탈 직납 재고 현황 확인 (조회만)", async sb =>
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var queries = targets.Select(a =>
        {
            var p = a.Split(':');
            if (p.Length != 2) throw new ArgumentException($"형식이 맞지 않습니다 : {a} (점포코드:점포명)");
            return StockQuery.ForToday(p[0].Trim(), p[1].Trim(), today);
        }).ToList();
        if (queries.Count == 0) throw new ArgumentException("확인할 점포코드:점포명을 하나 이상 넣어 주세요.");

        var repo = new ProductBarcodeRepository(host.Db);
        var (portal, fetchedAt) = repo.GetPortalItems();
        var codeToBarcode = portal.Values.Where(p => p.ItemCode is not null).GroupBy(p => p.ItemCode!).ToDictionary(g => g.Key, g => g.First().Barcode);
        // 바코드 = 판매박사 품목코드 (2026-12-12 변경)
        var (panProducts, _) = new PanmaeItemReader(host.CreateDefaultOptions(), host.Log).ReadProducts(today);
        var barcodeToPan = panProducts.Where(p => p.Barcode is not null).GroupBy(p => p.Barcode!).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(p => p.Name)));
        sb.AppendLine($"받아 둔 포탈 상품 목록 {portal.Count}개 ({fetchedAt}), 판매박사 품목코드(바코드) {barcodeToPan.Count}개");

        int bad = 0;
        await using var client = await PortalWarhClient.OpenAsync(host.Settings, host.Log);
        foreach (var q in queries)
        {
            sb.AppendLine();
            sb.AppendLine($"[{q.StoreCode} {q.StoreName}] {q.Year}-{q.Month:00}");
            try
            {
                var list = await client.Stock.RetrieveAsync(q);
                sb.AppendLine($"  {list.Items.Count}행 (기초 + 매입 - 판매 + 점입 - 점출 - 반품 + 조정 = 기말)");
                foreach (var i in list.Items)
                {
                    var calc = i.Basic + i.In - i.Sales + i.MoveIn - i.MoveOut - i.Return + i.Adjust;
                    var bc = i.ItemCode is not null && codeToBarcode.TryGetValue(i.ItemCode, out var b) ? b : null;
                    var pan = bc is not null && barcodeToPan.TryGetValue(bc, out var n) ? n : "(판매박사 상품 연결 없음)";
                    sb.AppendLine($"  {i.ItemCode} | {i.ItemName} | {i.Basic:0.##} + {i.In:0.##} - {i.Sales:0.##} + {i.MoveIn:0.##} - {i.MoveOut:0.##} - {i.Return:0.##} + {i.Adjust:0.##} = {i.End:0.##}" +
                                  (calc != i.End ? $" (계산 {calc:0.##} 다름)" : "") + $" | {bc ?? "바코드 모름"} | {pan}");
                }
            }
            catch (SevenDataException ex)
            {
                bad++;
                sb.AppendLine("  조회 실패 : " + ex.Message.Replace('\n', ' '));
            }
        }
        return bad == 0 ? 0 : 1;
    });

    /// <summary>--portal-close YYYYMM ... : 직납 마감 내역(PPOD0160) 일반상품·주류/의약품을 조회만 해서 적는다 (월정산 1단계 확인용).</summary>
    public static int RunClose(AppHost host, IReadOnlyList<string> months) => RunReport(host, "마감확인", "포탈 직납 마감 내역 확인 (조회만)", async sb =>
    {
        var ms = months.Select(m => DateOnly.TryParseExact(m.Trim() + "01", "yyyyMMdd", out var d) ? d
                                    : throw new ArgumentException($"형식이 맞지 않습니다 : {m} (YYYYMM)")).ToList();
        if (ms.Count == 0) throw new ArgumentException("확인할 정산월(YYYYMM)을 하나 이상 넣어 주세요.");
        int bad = 0;
        await using var client = await PortalWarhClient.OpenAsync(host.Settings, host.Log);
        foreach (var m in ms)
            foreach (var tab in new[] { CloseTab.General, CloseTab.Liquor })
            {
                sb.AppendLine();
                sb.AppendLine($"[{m:yyyy-MM} {(tab == CloseTab.General ? "일반상품" : "주류/의약품")}]");
                try
                {
                    var list = await client.Close.RetrieveAllAsync(m.Year, m.Month, tab);
                    sb.AppendLine($"  {list.Rows.Count}행 (전체 {list.TotalCount})");
                    foreach (var r in list.Rows)
                        sb.AppendLine($"  {r.CustCode} {r.StoreCode} {r.StoreName} | 과세 {r.TaxAmt:#,0} 면세 {r.FreeAmt:#,0} 영세 {r.ZeroAmt:#,0} | 외상매입금 {r.BuyAmt:#,0} 부가세 {r.VatAmt:#,0} " +
                                      $"합계 {r.SumAmt:#,0} 총합계 {r.TotalAmt:#,0} | 장려금 {r.Bonus:#,0} 물류비 {r.Logistics:#,0} 지원금 {r.SubsAmt:#,0} | 증빙일 {r.EvidenceDate} 마감일 {r.CloseDate} {r.PayCondition}");
                }
                catch (SevenDataException ex)
                {
                    bad++;
                    sb.AppendLine("  조회 실패 : " + ex.Message.Replace('\n', ' '));
                }
            }
        return bad == 0 ? 0 : 1;
    });

    public static int Run(AppHost host, IReadOnlyList<string> targets) => RunReport(host, "상품목록확인", "포탈 [입고 및 조정] 목록 확인 (조회만)", sb =>
    {
        var queries = targets.Select(Parse).ToList();
        if (queries.Count == 0) throw new ArgumentException("확인할 점포코드:점포명:yyyyMMdd를 하나 이상 넣어 주세요.");
        return RunAsync(host, queries, sb);
    });

    public static int RunPreview(AppHost host, IReadOnlyList<string> targets) => RunReport(host, "입력미리보기", "포탈 입고 입력 미리 보기 (계산만, 저장 안 함)", sb =>
    {
        var list = targets.Select(ParseStoreDay).ToList();
        if (list.Count == 0) throw new ArgumentException("미리 볼 점포코드:yyyyMMdd를 하나 이상 넣어 주세요.");
        return PreviewAsync(host, list, sb);
    });

    private static int RunReport(AppHost host, string fileName, string title, Func<StringBuilder, Task<int>> body)
    {
        var log = host.Log;
        if (!host.IsDevelopment)
        {
            log.Warn("포탈 확인·미리 보기 명령은 개발 모드에서만 실행합니다.");
            return 2;
        }

        var dir = Path.Combine(log.LogDirectory, "portal");
        Directory.CreateDirectory(dir);
        var reportPath = Path.Combine(dir, $"{fileName}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"{title} {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

        int code;
        try
        {
            code = Task.Run(() => body(sb)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.Error($"{title} 실패", ex);
            sb.AppendLine("실패 : " + ex.Message);
            code = 2;
        }
        File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(true));
        log.Info($"{title} 끝 (종료 코드 {code}) : {reportPath}");
        return code;
    }

    private static async Task<int> RunAsync(AppHost host, List<WarhQuery> queries, StringBuilder sb)
    {
        int bad = 0;
        await using var client = await PortalWarhClient.OpenAsync(host.Settings, host.Log);
        foreach (var q in queries)
        {
            sb.AppendLine();
            try
            {
                var list = await client.Api.RetrieveAsync(q);
                var r = WarhListCheck.Check(list);
                if (!r.BarcodeOk) bad++;
                sb.Append(WarhListCheck.Report(r, list));
                host.Log.Info($"포탈 목록 확인 {q.StoreCode} {q.WarhDate:yyyy-MM-dd}: {r.RowCount}행, 바코드 빈 행 {r.NoBarcode.Count}, " +
                              $"중복 바코드 {r.DupBarcode.Count}, 수량 있는 행 {r.NonZeroQty.Count}");
            }
            catch (SevenDataException ex)
            {
                bad++;
                sb.AppendLine($"[{q.StoreCode} {q.StoreName}] {q.WarhDate:yyyy-MM-dd} 실패 : {ex.Message}");
                host.Log.Warn($"포탈 목록 확인 {q.StoreCode} {q.WarhDate:yyyy-MM-dd} 실패: {ex.Message}");
            }
        }
        return bad == 0 ? 0 : 1;
    }

    private static async Task<int> PreviewAsync(AppHost host, List<(string Store, DateOnly Date)> targets, StringBuilder sb)
    {
        var reader = new PanmaeItemReader(host.CreateDefaultOptions(), host.Log);
        var barcodes = reader.ReadBarcodes();   // 판매박사 품목코드 (2026-12-12 변경)
        sb.AppendLine($"판매박사 품목코드(바코드) {barcodes.Count}개");
        var pans = targets.Select(t => reader.ReadStoreDay(t.Store, t.Date)).ToList();

        int bad = 0;
        await using var client = await PortalWarhClient.OpenAsync(host.Settings, host.Log);
        foreach (var pan in pans)
        {
            sb.AppendLine();
            try
            {
                var q = WarhQuery.ForDate(pan.StoreCode, pan.StoreName, pan.ShipDate, DateOnly.FromDateTime(DateTime.Today));
                var list = await client.Api.RetrieveAsync(q);
                var plan = WarhInputPlanner.Build(pan, barcodes, list);
                if (!plan.CanSave) bad++;
                sb.Append(plan.Describe());
                host.Log.Info($"입력 미리 보기 {pan.StoreCode} {pan.ShipDate:yyyy-MM-dd}: {(plan.CanSave ? "넣을 수 있음" : "못 넣음")}, " +
                              $"판매박사 {plan.PanTotal:N0}원 / 세븐 예상 {plan.PortalTotal:N0}원, 바뀌는 상품 {plan.Changes.Count}개");
            }
            catch (SevenDataException ex)
            {
                bad++;
                sb.AppendLine($"[{pan.StoreCode} {pan.StoreName}] {pan.ShipDate:yyyy-MM-dd} 실패 : {ex.Message}");
            }
        }
        return bad == 0 ? 0 : 1;
    }

    private static (string Store, DateOnly Date) ParseStoreDay(string arg)
    {
        var p = arg.Split(':');
        if (p.Length != 2 || !DateOnly.TryParseExact(p[1], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ArgumentException($"형식이 맞지 않습니다 : {arg} (점포코드:yyyyMMdd)");
        return (p[0].Trim(), d);
    }

    private static WarhQuery Parse(string arg)
    {
        var p = arg.Split(':');
        if (p.Length != 3 || !DateOnly.TryParseExact(p[2], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw new ArgumentException($"형식이 맞지 않습니다 : {arg} (점포코드:점포명:yyyyMMdd)");
        return WarhQuery.ForDate(p[0].Trim(), p[1].Trim(), d, DateOnly.FromDateTime(DateTime.Today));
    }
}
