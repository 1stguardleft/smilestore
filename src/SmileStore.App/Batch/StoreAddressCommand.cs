using System.Text;
using SmileStore.Core.Address;
using SmileStore.Core.Firebird;
using SmileStore.Core.Storage;

namespace SmileStore.App.Batch;

/// <summary>
/// 세븐 매장 주소 넣기 일괄 작업 (2026-12-16 사용자 요청 : 화면 버튼 없이 배치로).
/// 세븐일레븐 홈페이지 지점찾기의 주소를 판매박사 거래처 주소(GOGAEK.ADDR1·ADDR2)에 넣는다. 세븐 매장 모두를 홈페이지 주소로 맞춘다(사용자 결정).
///
///   스마일상회.exe --store-address                 미리 보기만 (판매박사 안 바꿈)
///   스마일상회.exe --store-address --apply         넣기
///   스마일상회.exe --store-address --apply --dev-file   개발 모드 전용 : 개발 db 폴더 판매박사 DB 파일에 넣기(2026-12-16 사용자 요청)
///
/// '확인 필요'(지금 주소와 동·도로 이름이 하나도 안 겹침, 대개 지번 ↔ 도로명 차이)도 무조건 홈페이지 주소로 넣는다
/// (2026-12-16 사용자 결정 : 홈페이지 도로명 주소 기준. 예전 --with-check 옵션은 없앰). 보고서에는 따로 표시한다.
///
/// 넣기 조건은 전표 넣기와 같음 : 판매박사 서버 접속(개발 모드는 설정 '시험 서버 접속') + 설정 '발주서에서 판매박사에 전표 넣기' 켜짐.
/// 비상(이 PC 자료)으로는 넣지 않는다(일괄 작업은 비상 창 없이, 서버에 못 붙으면 그만둠).
/// 같은 이름 지점이 여러 곳이거나 못 찾은 매장은 넣지 않고 보고서에 남긴다(판매박사에서 직접).
/// 넣기 직전에 판매박사 주소를 다시 읽어 미리 보기와 같을 때만 한 번에 넣고, 원래 주소는 프로그램 DB(pan_addr_update)에 남긴다.
///
/// 보고서 : logs\batch\매장주소_미리보기|넣기_yyyyMMdd_HHmmss.txt
/// 종료 코드 : 0 = 남은 것 없음, 1 = 넣지 않은 매장 있음(확인 필요·여러 곳·못 찾음), 2 = 실행 실패·넣기 조건 안 됨
/// </summary>
internal static class StoreAddressCommand
{
    public const string Arg = "--store-address";

    public static int Run(AppHost host, IReadOnlyList<string> args)
    {
        bool apply = args.Contains("--apply");
        bool devFile = args.Contains("--dev-file");
        var log = host.Log;
        var dir = Path.Combine(log.LogDirectory, "batch");
        Directory.CreateDirectory(dir);
        var reportPath = Path.Combine(dir, $"매장주소_{(apply ? "넣기" : "미리보기")}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        var sb = new StringBuilder();
        sb.AppendLine($"세븐 매장 주소 {(apply ? "넣기" : "미리 보기 (판매박사 안 바꿈)")} {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.Info($"========== 일괄 작업 : 세븐 매장 주소 {(apply ? "넣기" : "미리 보기")} ==========");

        int code;
        try
        {
            code = Task.Run(() => RunAsync(host, apply, devFile, sb)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log.Error("세븐 매장 주소 일괄 작업 실패", ex);
            sb.AppendLine().AppendLine("실패 : " + ex.Message);
            code = 2;
        }
        try { File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(true)); }
        catch (Exception ex) { log.Error("세븐 매장 주소 보고서 저장", ex); }
        log.Info($"세븐 매장 주소 일괄 작업 끝 (종료 코드 {code}) : {reportPath}");
        return code;
    }

    private static async Task<int> RunAsync(AppHost host, bool apply, bool devFile, StringBuilder sb)
    {
        var log = host.Log;

        // 1) 판매박사 : 서버(또는 개발 모드 db 파일). 비상 창 없음
        PanmaeDbOptions options;
        if (host.UsesDevFile) options = host.CreateLocalOptions(emergency: false);
        else
        {
            var sv = host.PanmaeServerFromSettings();
            var failure = await Task.Run(() => PanmaeAccess.Probe(sv));
            if (failure is not null)
            {
                log.Warn($"판매박사 서버 접속 실패 (매장 주소 일괄): {sv} - {failure.Reason} / {failure.Detail}");
                sb.AppendLine($"판매박사 서버에 접속하지 못해 그만둠 : {failure.Reason}");
                return 2;
            }
            options = AppHost.ServerOptions(sv);
        }
        // 개발 모드 + db 폴더 파일 + --dev-file 일 때만 그 파일에 넣을 수 있음 (운영 판매박사 DB와 무관한 복사본)
        bool devWrite = devFile && host.IsDevelopment && host.UsesDevFile;
        bool canWrite = devWrite || host.CanWritePanSlips(options);
        string? why = devWrite ? null
                      : devFile && !(host.IsDevelopment && host.UsesDevFile) ? "--dev-file은 개발 모드에서 db 폴더 파일을 읽을 때만 쓸 수 있어요."
                      : PanmaeAccess.WriteBlockReason(options)
                        ?? (!canWrite ? "설정 › 판매박사 서버 접속의 '발주서에서 판매박사에 전표 넣기'가 꺼져 있어요." : null);
        if (devWrite) sb.AppendLine("개발 모드 db 폴더 파일에 넣음 (--dev-file)");
        sb.AppendLine($"판매박사 : {options.Describe()} ({options.SourceDbPath})");
        sb.AppendLine($"넣기 : {(canWrite ? "가능" : $"안 됨 - {why}")}");
        if (apply && !canWrite)
        {
            sb.AppendLine("넣기 조건이 안 돼 미리 보기만 했어요.");
            log.Warn($"세븐 매장 주소 넣기 안 함: {why}");
        }

        var stores = (await Task.Run(() => new CourseSourceReader(options, log).ReadStoresOnly())).Where(s => s.IsSeven).ToList();

        // 2) 홈페이지 전체 지점 (검색어 없이 한 번에 받음 : 우리 매장 이름은 밖으로 보내지 않음)
        var branches = await SevenBranchSite.FetchAllAsync();
        log.Info($"세븐 홈페이지 지점찾기: {branches.Count}곳 받음");
        sb.AppendLine($"세븐 매장 {stores.Count}곳 · 홈페이지 지점 {branches.Count:N0}곳");
        if (branches.Count < 1000)
            throw new InvalidOperationException($"세븐 홈페이지에서 지점을 {branches.Count}곳만 읽었어요. 홈페이지 모양이 바뀌었을 수 있어요.");

        // 3) 짝짓기
        var rows = StoreAddressMatcher.Match(stores, branches);
        int Count(StoreAddressStatus s) => rows.Count(r => r.Status == s);
        sb.AppendLine($"바꿀 곳 {Count(StoreAddressStatus.Change)} · 확인 필요 {Count(StoreAddressStatus.Check)} · 같은 이름 여러 곳 {Count(StoreAddressStatus.Many)} · " +
                      $"못 찾음 {Count(StoreAddressStatus.NotFound)} · 이미 같음 {Count(StoreAddressStatus.Same)}");
        log.Info($"세븐 매장 주소 짝짓기: 바꿀 곳 {Count(StoreAddressStatus.Change)}, 확인 필요 {Count(StoreAddressStatus.Check)}, 여러 곳 {Count(StoreAddressStatus.Many)}, " +
                 $"못 찾음 {Count(StoreAddressStatus.NotFound)}, 같음 {Count(StoreAddressStatus.Same)}");

        var toApply = rows.Where(r => r.Pick is not null &&
                                      r.Status is StoreAddressStatus.Change or StoreAddressStatus.Check)
                          .Select(r =>
                          {
                              var (a1, a2) = StoreAddressMatcher.Split(r.Pick!.Address);
                              return new PanAddressChange(r.Store.Id, r.Store.FullName, r.Store.Addr1, r.Store.Addr2, a1, a2, r.Pick.Name);
                          })
                          .Where(c => c.NewAddr1 != c.OldAddr1.Trim() || c.NewAddr2 != c.OldAddr2.Trim())
                          .ToList();

        // 4) 보고서 : 넣을 곳 → 확인 필요 → 여러 곳 → 못 찾음
        var applyIds = toApply.Select(c => c.StoreId).ToHashSet();
        void Section(string title, IEnumerable<StoreAddressRow> list, bool withNew)
        {
            var l = list.ToList();
            if (l.Count == 0) return;
            sb.AppendLine().AppendLine($"[{title}] {l.Count}곳");
            foreach (var r in l.OrderBy(r => r.Store.Driver).ThenBy(r => r.Store.Name, StringComparer.CurrentCulture))
            {
                sb.AppendLine($"  {r.Store.FullName} ({r.Store.Driver}, 번호 {r.Store.Id})");
                sb.AppendLine($"      지금   : {(r.Store.Address.Length > 0 ? r.Store.Address : "(비어 있음)")}");
                if (withNew && r.Pick is { } p) sb.AppendLine($"      홈페이지 : {p.Address}  [{p.Name}]");
                if (r.Status == StoreAddressStatus.Many)
                    foreach (var c in r.Candidates) sb.AppendLine($"      후보   : {c.Name} : {c.Address}");
            }
        }
        Section(apply && canWrite ? "넣을 곳" : "넣을 곳 (미리 보기)", rows.Where(r => applyIds.Contains(r.Store.Id)), true);
        Section("그중 확인 필요였던 곳 : 지금 주소와 동·도로 이름이 안 겹침(대개 지번 ↔ 도로명), 홈페이지 주소로 넣음", rows.Where(r => r.Status == StoreAddressStatus.Check && applyIds.Contains(r.Store.Id)), true);
        Section("같은 이름 지점 여러 곳 : 넣지 않음 (판매박사에서 직접)", rows.Where(r => r.Status == StoreAddressStatus.Many), false);
        Section("홈페이지에서 못 찾음 : 넣지 않음 (판매박사에서 직접)", rows.Where(r => r.Status == StoreAddressStatus.NotFound), false);

        int left = rows.Count(r => r.Status is StoreAddressStatus.Many or StoreAddressStatus.NotFound);
        if (!apply || !canWrite)
            return apply ? 2 : left > 0 ? 1 : 0;

        // 5) 넣기
        sb.AppendLine();
        if (toApply.Count == 0)
        {
            sb.AppendLine("넣을 매장이 없어요.");
            return left > 0 ? 1 : 0;
        }
        var at = DateTime.Now;
        try
        {
            await Task.Run(() => new PanStoreAddressWriter(options, log).Update(toApply));
        }
        catch (PanAddressWriteException ex)
        {
            log.Warn($"세븐 매장 주소 넣기 실패: {ex.Message.Replace('\n', ' ')}");
            sb.AppendLine("넣지 못함 (판매박사는 바뀌지 않음) : " + ex.Message.Replace('\n', ' '));
            return 2;
        }
        sb.AppendLine($"판매박사에 {toApply.Count}곳 넣음 ({at:HH:mm:ss}).");
        try { new StoreAddressRepository(host.Db).Record(at, options.SourceDbPath, toApply, host.IsDevelopment); }
        catch (Exception ex)
        {
            log.Error("세븐 매장 주소 넣기 기록 저장", ex);
            sb.AppendLine("주의 : 원래 주소 기록을 프로그램 DB에 남기지 못했어요. 원래 주소는 이 보고서의 '지금' 줄에 있어요.");
        }
        return left > 0 ? 1 : 0;
    }
}
