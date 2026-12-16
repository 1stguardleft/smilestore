using FirebirdSql.Data.FirebirdClient;
using SmileStore.Core.Logging;

namespace SmileStore.Core.Firebird;

/// <summary>판매박사 거래처 주소 1곳 바꾸기 : 미리 보기 때의 주소(Old) → 새 주소(New).</summary>
public sealed record PanAddressChange(long StoreId, string StoreName, string OldAddr1, string OldAddr2, string NewAddr1, string NewAddr2, string Source);

/// <summary>주소 넣기 실패 (쉬운 안내). 이때 판매박사 DB는 하나도 바뀌지 않음(한 번에 되돌림).</summary>
public sealed class PanAddressWriteException(string message, Exception? inner = null, bool changed = false) : Exception(message, inner)
{
    /// <summary>미리 보기 뒤 판매박사 주소가 바뀌어 넣지 않은 경우.</summary>
    public bool Changed { get; } = changed;
}

/// <summary>
/// 판매박사 거래처 주소(GOGAEK.ADDR1·ADDR2) 고치기 (2026-12-16 사용자 요청 : 세븐 홈페이지 주소로 맞춤).
/// 전표 넣기(PanSlipWriter)와 함께 판매박사 DB를 고치는 곳. 주소 두 칸만 고치고 다른 칸(우편번호·연락처 등)은 그대로 둔다.
/// <list type="bullet">
/// <item>쓰기 트랜잭션 하나로 : 고칠 매장의 지금 주소를 다시 읽어 미리 보기와 같은지 확인 → 주소 고치기 → 한 번에 저장.
///       하나라도 다르면(그사이 판매박사에서 고침) 아무것도 바꾸지 않는다</item>
/// <item>GOGAEK에 트리거가 없고, 판매박사 수정 기록 칸(DATA_EDIT_*)도 쓰이지 않아(모두 비어 있음, 2026-12-16 복사본) 주소 칸만 고친다</item>
/// <item>한글은 CP949 바이트를 OCTETS로 넘긴다(KoreanText.Encode). 빈 주소2는 NULL(판매박사도 빈 칸을 거의 NULL로 둠)</item>
/// </list>
/// 어느 DB에 쓸지(서버 접속 + 설정 허용)는 부르는 쪽(App)이 정한다.
/// </summary>
public sealed class PanStoreAddressWriter
{
    private readonly PanmaeDbOptions _opt;
    private readonly AppLog? _log;

    public PanStoreAddressWriter(PanmaeDbOptions options, AppLog? log = null)
    {
        _opt = options;
        _log = log;
    }

    public void Update(IReadOnlyList<PanAddressChange> changes)
    {
        var src = _opt.Check();
        if (changes.Count == 0) return;
        _log?.Info($"판매박사 매장 주소 넣기 접속: {src.FullName} {changes.Count}곳");
        try
        {
            using var conn = new FbConnection(PanmaeConnection.BuildConnectionString(_opt));
            conn.Open();
            using var tx = conn.BeginTransaction(new FbTransactionOptions
            {
                TransactionBehavior = FbTransactionBehavior.Write | FbTransactionBehavior.ReadCommitted
                                    | FbTransactionBehavior.RecVersion | FbTransactionBehavior.Wait,
                WaitTimeout = TimeSpan.FromSeconds(10),   // 판매박사가 저장 중이면 10초까지 기다림
            });

            // 1) 지금 주소가 미리 보기와 같은지
            var differ = new List<string>();
            foreach (var c in changes)
            {
                var now = ReadAddress(conn, tx, c.StoreId);
                if (now is null) differ.Add($"{c.StoreName}({c.StoreId}) : 거래처 없음");
                else if (Norm(now.Value.A1) != Norm(c.OldAddr1) || Norm(now.Value.A2) != Norm(c.OldAddr2))
                    differ.Add($"{c.StoreName}({c.StoreId}) : 미리 보기 \"{c.OldAddr1} {c.OldAddr2}\" / 지금 \"{now.Value.A1} {now.Value.A2}\"");
            }
            if (differ.Count > 0)
            {
                tx.Rollback();
                _log?.Warn($"판매박사 매장 주소 넣기 안 함: 미리 보기 뒤 주소가 바뀐 매장 {differ.Count}곳\n    " + string.Join("\n    ", differ));
                throw new PanAddressWriteException(
                    $"미리 보기를 연 뒤 판매박사에서 주소가 바뀐 매장이 {differ.Count}곳 있어 하나도 넣지 않았어요.\n창을 닫고 다시 열어 주세요.", changed: true);
            }

            // 2) 고치기
            foreach (var c in changes)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                var a2 = c.NewAddr2.Trim().Length == 0 ? "NULL" : "CAST(@a2 AS VARCHAR(100) CHARACTER SET OCTETS)";
                cmd.CommandText = $"UPDATE GOGAEK SET ADDR1 = CAST(@a1 AS VARCHAR(100) CHARACTER SET OCTETS), ADDR2 = {a2} WHERE GOGAEKCOUNT = @id";
                cmd.Parameters.Add("@a1", FbDbType.Binary).Value = KoreanText.Encode(c.NewAddr1.Trim(), 100);
                if (c.NewAddr2.Trim().Length > 0) cmd.Parameters.Add("@a2", FbDbType.Binary).Value = KoreanText.Encode(c.NewAddr2.Trim(), 100);
                cmd.Parameters.Add("@id", FbDbType.Integer).Value = c.StoreId;
                int n = cmd.ExecuteNonQuery();
                if (n != 1)
                {
                    tx.Rollback();
                    throw new PanAddressWriteException($"판매박사 거래처 {c.StoreName}의 주소를 고치지 못해 하나도 넣지 않았어요 (고친 줄 {n}).");
                }
            }
            tx.Commit();
            foreach (var c in changes)
                _log?.Info($"  주소 {c.StoreName}({c.StoreId}): \"{c.OldAddr1} | {c.OldAddr2}\" → \"{c.NewAddr1} | {c.NewAddr2}\"");
            _log?.Info($"판매박사 매장 주소 넣기 끝: {changes.Count}곳");
        }
        catch (FbException ex)
        {
            _log?.Error($"판매박사 매장 주소 넣기 실패: {src.FullName}", ex);
            throw new PanAddressWriteException(
                "판매박사에 주소를 넣지 못했어요. 바뀐 것은 없어요.\n" +
                (ex.Message.Contains("lock", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("deadlock", StringComparison.OrdinalIgnoreCase)
                    ? "판매박사에서 거래처를 고치는 중일 수 있어요. 잠시 뒤 다시 해 주세요."
                    : "잠시 뒤 다시 해 보고, 계속되면 개발자에게 알려 주세요 (문제 기록에 남겨 두었어요)."), ex);
        }
    }

    private static string Norm(string s) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static (string A1, string A2)? ReadAddress(FbConnection conn, FbTransaction tx, long id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT CAST(ADDR1 AS VARCHAR(100) CHARACTER SET OCTETS), CAST(ADDR2 AS VARCHAR(100) CHARACTER SET OCTETS)
              FROM GOGAEK WHERE GOGAEKCOUNT = @id
            """;
        cmd.Parameters.Add("@id", FbDbType.Integer).Value = id;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (KoreanText.Decode(r.GetValue(0)).Trim(), KoreanText.Decode(r.GetValue(1)).Trim());
    }
}
