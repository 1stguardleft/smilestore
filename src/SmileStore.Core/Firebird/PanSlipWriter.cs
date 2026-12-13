using FirebirdSql.Data.FirebirdClient;
using FirebirdSql.Data.Services;
using SmileStore.Core.Course;
using SmileStore.Core.Logging;

namespace SmileStore.Core.Firebird;

/// <summary>넣은 전표 1장 (번호·품목 줄 번호 범위).</summary>
public sealed record PanSlipInserted(PanPlannedSlip Slip, long TopId, long FirstLineId, long LastLineId);

/// <summary>지울 전표 1장 : 넣을 때 기록한 값(지우기 전에 판매박사 전표가 그대로인지 맞춰 봄).</summary>
public sealed record PanSlipUndoTarget(long TopId, long StoreId, DateOnly Date, decimal Total, int LineCount);

/// <summary>판매박사 전표 넣기·지우기 실패 (쉬운 안내). 이때 판매박사 DB는 하나도 바뀌지 않음(한 번에 되돌림).</summary>
public sealed class PanSlipWriteException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 판매박사 판매 전표 넣기 (requirement 8.7 2단계, analysis 5.7). 판매박사 DB를 고치는 유일한 곳.
/// <list type="bullet">
/// <item>쓰기 트랜잭션 하나로 : 번호 잠그기 → 판매박사를 다시 읽어 계획을 다시 만들고 미리 보기와 같은지 확인 → 전표 머리·품목 줄 넣기
///       → 마지막 번호·거래처 미수·상품 현재고·마지막 출고일 고치기 → 한 번에 저장. 중간에 실패하면 아무것도 바뀌지 않음</item>
/// <item>DB에 트리거가 없어 판매박사 프로그램이 직접 고치던 값(번호·미수·재고)을 같이 고친다</item>
/// <item>한글은 CP949 바이트를 OCTETS로 넘긴다(KoreanText.Encode)</item>
/// </list>
/// 어느 DB에 쓸지(서버 접속 + 설정 허용)는 부르는 쪽(App)이 정한다.
/// </summary>
public sealed class PanSlipWriter
{
    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public PanSlipWriter(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    private static FbTransaction BeginWrite(FbConnection conn) =>
        conn.BeginTransaction(new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Write | FbTransactionBehavior.ReadCommitted
                                | FbTransactionBehavior.RecVersion | FbTransactionBehavior.Wait,
            WaitTimeout = TimeSpan.FromSeconds(10),   // 판매박사가 저장 중이면 10초까지 기다림
        });

    /// <summary>
    /// 전표를 넣는다. shown = 사용자가 확인한 미리 보기, replan = 새로 읽은 판매박사 자료로 계획을 다시 만드는 함수.
    /// 다시 만든 계획이 미리 보기와 다르면 넣지 않는다(PanSlipWriteException).
    /// </summary>
    public IReadOnlyList<PanSlipInserted> Insert(PanSlipPlan shown, Func<PanSlipContext, PanSlipPlan> replan,
                                                 IReadOnlyCollection<long> storeIds, IReadOnlyCollection<long> productIds, DateOnly today,
                                                 string memo)
    {
        var src = _opt.Check();
        var toInsert = shown.ToInsert.ToList();
        if (toInsert.Count == 0) { _log?.Info("판매박사 전표 넣기: 넣을 전표 없음"); return []; }
        _log?.Info($"판매박사 전표 넣기 접속: {src.FullName} {shown.Date:yyyy-MM-dd} {toInsert.Count}장 {toInsert.Sum(s => s.Total):N0}원 (거래처 {storeIds.Count}곳, 상품 {productIds.Count}개), 메모 \"{memo}\"");
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = BeginWrite(conn);

            // 1) 번호 잠그기 : 이 트랜잭션이 끝날 때까지 다른 곳이 번호를 못 바꿈
            Exec(conn, tx, "UPDATE MAX_TABLE_DB SET MAX_COUNT = MAX_COUNT WHERE TRIM(TABLE_NAME) IN ('PANMAETOP', 'PANMAE')");

            // 2) 지금 판매박사로 계획을 다시 만들어 미리 보기와 비교
            var ctx = PanSlipReader.ReadContext(conn, tx, shown.Date, storeIds, productIds);
            _log?.Info($"판매박사 전표 넣기: 번호 잠금, 다시 읽음 - 그날 기존 전표 {ctx.Existing.Count}장, 마지막 번호 전표 {ctx.MaxTop} 품목 {ctx.MaxLine}");
            var fresh = replan(ctx);
            if (fresh.Signature() != shown.Signature())
            {
                tx.Rollback();
                _log?.Warn("판매박사 전표 넣기 안 함: 미리 보기 뒤 판매박사 자료가 바뀜\n[미리 보기]\n" + shown.Signature() + "\n[지금]\n" + fresh.Signature());
                throw new PanSlipWriteException(
                    "미리 보기를 연 뒤 판매박사 자료가 바뀌어 넣지 않았어요.\n" +
                    "(다른 곳에서 전표를 넣었거나 거래처 미수·상품이 바뀜)\n\n미리 보기를 닫고 다시 열어 확인한 뒤 넣어 주세요.");
            }

            _log?.Info("판매박사 전표 넣기: 다시 읽은 자료가 미리 보기와 같음 → 넣기 시작");

            // 3) 넣기 (코스 순서 = 미리 보기 순서)
            var done = new List<PanSlipInserted>();
            long lastTop = ctx.MaxTop, lastLine = ctx.MaxLine;
            foreach (var s in fresh.ToInsert)
            {
                InsertHeader(conn, tx, s, shown.Date, memo);
                foreach (var l in s.Lines) InsertLine(conn, tx, s, l, shown.Date);
                Exec(conn, tx, "UPDATE GOGAEK SET TOTALMISUPAY = COALESCE(TOTALMISUPAY, 0) + @t WHERE GOGAEKCOUNT = @id",
                     ("@t", (double)s.Total), ("@id", s.StoreId));
                foreach (var l in s.Lines)
                {
                    if (l.Qty > 0)
                        Exec(conn, tx, "UPDATE JAEPUM SET HEUNJAEGO = COALESCE(HEUNJAEGO, 0) - @q, JAE_CHULGO_DATE = @d WHERE JAEPUMCOUNT = @id",
                             ("@q", (double)l.Qty), ("@d", today.ToDateTime(TimeOnly.MinValue)), ("@id", l.ProductId));
                    else
                        Exec(conn, tx, "UPDATE JAEPUM SET HEUNJAEGO = COALESCE(HEUNJAEGO, 0) - @q WHERE JAEPUMCOUNT = @id",
                             ("@q", (double)l.Qty), ("@id", l.ProductId));
                }
                _log?.Info($"  전표 {s.ExpectedId}: {s.StoreName}({s.StoreId}) {s.Kind} {s.Total:N0}원 줄 {s.Lines.Count}개 · 미수 {s.BalanceBefore:N0}→{s.BalanceAfter:N0}");
                lastTop = Math.Max(lastTop, s.ExpectedId);
                lastLine = Math.Max(lastLine, s.Lines.Max(l => l.ExpectedId));
                done.Add(new PanSlipInserted(s, s.ExpectedId, s.Lines.Min(l => l.ExpectedId), s.Lines.Max(l => l.ExpectedId)));
            }

            // 4) 마지막 번호
            Exec(conn, tx, "UPDATE MAX_TABLE_DB SET MAX_COUNT = @v WHERE TRIM(TABLE_NAME) = 'PANMAETOP'", ("@v", lastTop));
            Exec(conn, tx, "UPDATE MAX_TABLE_DB SET MAX_COUNT = @v WHERE TRIM(TABLE_NAME) = 'PANMAE'", ("@v", lastLine));
            _log?.Info($"판매박사 전표 넣기: 마지막 번호 전표 {ctx.MaxTop}→{lastTop}, 품목 {ctx.MaxLine}→{lastLine} · 커밋");
            tx.Commit();
            _log?.Info($"판매박사 전표 넣음: {src.FullName} {shown.Date:yyyy-MM-dd} {done.Count}장 " +
                       string.Join(", ", done.Select(d => $"{d.TopId}({d.Slip.StoreName} {d.Slip.Kind} {d.Slip.Total:N0}원, 줄 {d.FirstLineId}~{d.LastLineId})")));
            return done;
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 전표 넣기 실패: {src.FullName}", ex);
            throw new PanSlipWriteException(FailText("넣지", ex), ex);
        }
    }

    /// <summary>
    /// 이 프로그램이 넣은 전표를 지운다(되돌리기). 전표가 넣을 때와 같은지(거래처·날짜·금액·줄 수) 먼저 확인하고,
    /// 하나라도 다르면(판매박사에서 고친 경우) 아무것도 지우지 않는다. 미수·현재고도 되돌린다.
    /// 마지막 번호(MAX_TABLE_DB)와 마지막 출고일은 그대로 둔다(판매박사도 지운 번호는 비워 둠).
    /// </summary>
    public int Undo(IReadOnlyList<PanSlipUndoTarget> targets)
    {
        var src = _opt.Check();
        if (targets.Count == 0) return 0;
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = BeginWrite(conn);
            int removed = 0;
            foreach (var t in targets)
            {
                long? store = null; DateTime? date = null; decimal pay = 0;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT GOGAEKCOUNT, PANMAEDATE, PANMAEPAY FROM PANMAETOP WHERE JAEPUMPANMAETOPCOUNT = @id WITH LOCK";
                    cmd.Parameters.Add("@id", FbDbType.Integer).Value = t.TopId;
                    using var r = cmd.ExecuteReader();
                    if (r.Read())
                    {
                        store = r.IsDBNull(0) ? null : Convert.ToInt64(r.GetValue(0));
                        date = r.IsDBNull(1) ? null : Convert.ToDateTime(r.GetValue(1));
                        pay = r.IsDBNull(2) ? 0 : Convert.ToDecimal(r.GetValue(2));
                    }
                }
                if (store is null)
                {
                    _log?.Info($"판매박사 전표 지우기: 번호 {t.TopId}는 이미 없음(판매박사에서 지운 것으로 봄)");
                    continue;
                }
                var lines = new List<(long Product, decimal Qty)>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT JAEPUMCOUNT, SURANG FROM PANMAE WHERE JAEPUMPANMAETOPCOUNT = @id";
                    cmd.Parameters.Add("@id", FbDbType.Integer).Value = t.TopId;
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                        lines.Add((r.IsDBNull(0) ? 0 : Convert.ToInt64(r.GetValue(0)), r.IsDBNull(1) ? 0 : Convert.ToDecimal(r.GetValue(1))));
                }
                if (store != t.StoreId || date?.Date != t.Date.ToDateTime(TimeOnly.MinValue) || pay != t.Total || lines.Count != t.LineCount)
                {
                    tx.Rollback();
                    throw new PanSlipWriteException(
                        $"판매박사 전표 {t.TopId}번이 넣을 때와 달라졌어요(판매박사에서 고친 것 같아요).\n" +
                        "그래서 하나도 지우지 않았어요. 판매박사에서 직접 확인해 주세요.");
                }
                Exec(conn, tx, "DELETE FROM PANMAE WHERE JAEPUMPANMAETOPCOUNT = @id", ("@id", t.TopId));
                Exec(conn, tx, "DELETE FROM PANMAETOP WHERE JAEPUMPANMAETOPCOUNT = @id", ("@id", t.TopId));
                Exec(conn, tx, "UPDATE GOGAEK SET TOTALMISUPAY = COALESCE(TOTALMISUPAY, 0) - @t WHERE GOGAEKCOUNT = @id",
                     ("@t", (double)pay), ("@id", t.StoreId));
                foreach (var (product, qty) in lines)
                    Exec(conn, tx, "UPDATE JAEPUM SET HEUNJAEGO = COALESCE(HEUNJAEGO, 0) + @q WHERE JAEPUMCOUNT = @id",
                         ("@q", (double)qty), ("@id", product));
                removed++;
            }
            tx.Commit();
            _log?.Info($"판매박사 전표 지움: {src.FullName} {removed}장 ({string.Join(", ", targets.Select(t => t.TopId))})");
            return removed;
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 전표 지우기 실패: {src.FullName}", ex);
            throw new PanSlipWriteException(FailText("지우지", ex), ex);
        }
    }

    /// <summary>
    /// 넣기 전 백업 (서버 방식만) : Firebird 서비스로 서버 PC의 DB 폴더에 백업 파일(.fbk)을 만든다. 판매박사를 켜 둔 채 해도 됨.
    /// 돌려주는 값 = 서버 PC 기준 백업 파일 경로.
    /// </summary>
    public string BackupOnServer(DateTime at)
    {
        if (_opt.Server is not { } sv) throw new PanSlipWriteException("백업은 판매박사 서버 접속일 때만 할 수 있어요.");
        var dir = Path.GetDirectoryName(sv.Database);
        if (string.IsNullOrWhiteSpace(dir))
            throw new PanSlipWriteException("서버 DB 경로에 폴더가 없어 백업 위치를 정하지 못했어요.\n설정의 'DB 경로 (서버 PC 기준)'에 전체 경로를 적어 주세요.");
        var file = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(sv.Database)}_before_slip_{at:yyyyMMdd_HHmmss}.fbk");
        try
        {
            var backup = new FbBackup(PanmaeConnection.BuildConnectionString(_opt));
            backup.BackupFiles.Add(new FbBackupFile(file));
            backup.Execute();
            _log?.Info($"판매박사 DB 백업(넣기 전): {sv.Host} {file}");
            return file;
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 DB 백업 실패: {sv.Host} {file}", ex);
            throw new PanSlipWriteException($"넣기 전 판매박사 DB 백업을 하지 못했어요.\n({file})\n\n오류 : {ex.Message}", ex);
        }
    }

    private string FailText(string verb, FbException ex)
    {
        bool locked = ex.Message.Contains("lock", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase);
        return locked
            ? $"판매박사에서 지금 저장하는 중이라 전표를 {verb} 못했어요.\n판매박사 저장이 끝난 뒤 다시 해 주세요. (판매박사 DB는 바뀌지 않았어요)\n\n오류 : {ex.Message}"
            : $"판매박사 전표를 {verb} 못했어요. 판매박사 DB는 바뀌지 않았어요.\n{_opt.OpenFailHint}\n\n오류 : {ex.Message}";
    }

    // ---- 칸 값 (analysis 5.7 + 2026-12-13 표 구조 확인) ----

    private static void InsertHeader(FbConnection conn, FbTransaction tx, PanPlannedSlip s, DateOnly date, string memo)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO PANMAETOP (JAEPUMPANMAETOPCOUNT, GOGAEKCOUNT, PANMAEDATE, PANMAENAME, PANMAEPAY, MISUPAY,
                GITAPAY1, GITAPAY2, GITAPAY3, GITAPAY4, TOPGITAS3, TOPGITAN1, TOPGITAN2, TOPGITAN3, T28N1, T32LOGI,
                HAISA, HAPPAY_1, DC_COUNT, JUNPU_GUBUN, GOGAEK_NAME, DAMDANG_NAME, GOGUBUN, LOGIN_NAME, TOP_MAESAEGE_CHECK,
                TITLE_HANGUL_PAY, H_COUNT, GITANAME2)
            VALUES (@id, @store, @date, CAST(@name AS VARCHAR(40) CHARACTER SET OCTETS), @pay, @pay,
                0, 0, 0, @pay, CAST(@vat AS VARCHAR(150) CHARACTER SET OCTETS), 0, @pay, @before, @after, CAST(@logi AS VARCHAR(8) CHARACTER SET OCTETS),
                1, 0, @qty, CAST(@gubun AS VARCHAR(20) CHARACTER SET OCTETS), CAST(@gname AS VARCHAR(50) CHARACTER SET OCTETS),
                CAST(@driver AS VARCHAR(30) CHARACTER SET OCTETS), CAST(@gogubun AS VARCHAR(30) CHARACTER SET OCTETS),
                CAST(@login AS VARCHAR(40) CHARACTER SET OCTETS), CAST(@msg AS VARCHAR(10) CHARACTER SET OCTETS),
                CAST(@hangul AS VARCHAR(50) CHARACTER SET OCTETS), 1, CAST(@memo AS VARCHAR(40) CHARACTER SET OCTETS))
            """;
        Num(cmd, "@id", s.ExpectedId, FbDbType.Integer);
        Num(cmd, "@store", s.StoreId, FbDbType.Integer);
        cmd.Parameters.Add("@date", FbDbType.TimeStamp).Value = date.ToDateTime(TimeOnly.MinValue);
        Text(cmd, "@name", SlipName(s), 40);
        Num(cmd, "@pay", (double)s.Total);
        Text(cmd, "@vat", PanSlipPlanner.TopVat, 150);
        Num(cmd, "@before", (double)s.BalanceBefore);
        Num(cmd, "@after", (double)s.BalanceAfter);
        Text(cmd, "@logi", PanSlipPlanner.T32Logi, 8);   // NULL = 거래명세서 인쇄 안 함
        Num(cmd, "@qty", (double)s.TotalQty);
        Text(cmd, "@gubun", PanSlipPlanner.JunpuGubun, 20);
        Text(cmd, "@gname", s.StoreName, 50);
        Text(cmd, "@driver", s.Driver, 30);
        Text(cmd, "@gogubun", s.Gubun, 30);
        Text(cmd, "@login", PanSlipPlanner.LoginName, 40);
        Text(cmd, "@msg", PanSlipPlanner.MessageCheck, 10);
        Text(cmd, "@hangul", s.HangulAmount, 50);
        Text(cmd, "@memo", memo, 40);   // 전표 메모 "자동입력 …" (40바이트 넘으면 글자 단위로 자름)
        cmd.ExecuteNonQuery();
    }

    private static void InsertLine(FbConnection conn, FbTransaction tx, PanPlannedSlip s, PanPlannedLine l, DateOnly date)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO PANMAE (JAEPUMPANMAECOUNT, JAEPUMPANMAETOPCOUNT, PANMAEDATE, JAEPUMNAME, GUGAEK, SURANG, DANGA,
                GONG_PAT, VAT_PAT, PANMAEPAY, VAT_GUBUN, JAEPUMCOUNT, DANWI, GITANAME2, GITAPAY1, GITAPAY2, GITAPAY3, GITAPAY4,
                TOPGITAS2, PANMAE_NO, BOX_DANWI, BOX_JAEGO, GOGAEK_NAME, DAMDANG_NAME, LOGIN_NAME, GOGAEK_GUBUN, H_COUNT, SB_HAP_PAY)
            VALUES (@id, @top, @date, CAST(@name AS VARCHAR(40) CHARACTER SET OCTETS), CAST(@gugaek AS VARCHAR(40) CHARACTER SET OCTETS), @qty, @price,
                @amt, 0, @amt, CAST(@vat AS VARCHAR(10) CHARACTER SET OCTETS), @product, CAST(@unit AS VARCHAR(40) CHARACTER SET OCTETS),
                CAST(@kind AS VARCHAR(40) CHARACTER SET OCTETS), @store, 0, @price, @amt,
                CAST(@cat AS VARCHAR(150) CHARACTER SET OCTETS), @no, 0, 0, CAST(@gname AS VARCHAR(50) CHARACTER SET OCTETS),
                CAST(@driver AS VARCHAR(30) CHARACTER SET OCTETS), CAST(@login AS VARCHAR(40) CHARACTER SET OCTETS),
                CAST(@gogubun AS VARCHAR(30) CHARACTER SET OCTETS), 1, @amt)
            """;
        Num(cmd, "@id", l.ExpectedId, FbDbType.Integer);
        Num(cmd, "@top", s.ExpectedId, FbDbType.Integer);
        cmd.Parameters.Add("@date", FbDbType.TimeStamp).Value = date.ToDateTime(TimeOnly.MinValue);
        Text(cmd, "@name", l.ProductName, 40);
        Text(cmd, "@gugaek", l.Consumer, 40);
        Num(cmd, "@qty", (double)l.Qty);
        Num(cmd, "@price", (double)l.Price);
        Num(cmd, "@amt", (double)l.Amount);
        Text(cmd, "@vat", PanSlipPlanner.VatKind, 10);
        Num(cmd, "@product", (double)l.ProductId);
        Text(cmd, "@unit", l.Unit, 40);
        Text(cmd, "@kind", PanSlipPlanner.LineKind, 40);
        Num(cmd, "@store", (double)s.StoreId);   // 품목 줄 GITAPAY1 = 거래처 번호(2026-12-13 확인, 2000줄 모두)
        Text(cmd, "@cat", l.Category.Length == 0 ? null : l.Category, 150);
        Num(cmd, "@no", (double)l.No);
        Text(cmd, "@gname", s.StoreName, 50);
        Text(cmd, "@driver", s.Driver, 30);
        Text(cmd, "@login", PanSlipPlanner.LoginName, 40);
        Text(cmd, "@gogubun", s.Gubun, 30);
        cmd.ExecuteNonQuery();
    }

    /// <summary>전표 이름 (40바이트 칸) : 길면 상품 이름을 줄여 " 외 N건"이 남게 한다.</summary>
    public static string SlipName(PanPlannedSlip s)
    {
        if (s.Lines.Count == 0) return "";
        var suffix = s.Lines.Count > 1 ? $" 외 {s.Lines.Count - 1}건" : "";
        var first = s.Lines[0].ProductName;
        int room = 40 - KoreanText.ByteCount(suffix);
        if (KoreanText.ByteCount(first) > room)
            first = KoreanText.Decode(KoreanText.Encode(first, room));
        return first + suffix;
    }

    private static void Text(FbCommand cmd, string name, string? value, int maxBytes) =>
        cmd.Parameters.Add(name, FbDbType.Binary).Value = value is null ? DBNull.Value : KoreanText.Encode(value, maxBytes);

    private static void Num(FbCommand cmd, string name, object value, FbDbType type = FbDbType.Double) =>
        cmd.Parameters.Add(name, type).Value = value;

    private static void Exec(FbConnection conn, FbTransaction tx, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in ps)
            cmd.Parameters.Add(n, v switch { long => FbDbType.Integer, DateTime => FbDbType.TimeStamp, _ => FbDbType.Double }).Value = v;
        cmd.ExecuteNonQuery();
    }
}
