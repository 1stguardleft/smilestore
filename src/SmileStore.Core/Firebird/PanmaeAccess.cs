namespace SmileStore.Core.Firebird;

/// <summary>작업이 판매박사 자료로 무엇을 하는지 : 읽기만 / 판매박사·포탈에 씀(비상 때 막음).</summary>
public enum PanmaeNeed
{
    Read,
    Write,
}

/// <summary>서버 접속 실패 : 사용자에게 보일 쉬운 이유와 로그용 원문.</summary>
public sealed record PanmaeProbeFailure(string Reason, string Detail);

/// <summary>
/// 판매박사 접속 규칙 (2026-12-15, requirement 5.3 · plan 3.2) : 서버 접속이 기본, 가져온 이 PC DB는 비상용.
/// 화면(비상 창)은 App이 맡고, 여기에는 판단만 둔다.
/// </summary>
public static class PanmaeAccess
{
    // Firebird 오류 번호 (gds codes)
    private const int IscNetworkError = 335544721;   // 서버에 연결 못 함
    private const int IscLogin = 335544472;          // 사용자·비밀번호 틀림
    private const int IscIoError = 335544344;        // DB 파일 열기 실패(경로)
    private const int IscUnavailable = 335544375;    // 서버 사용 불가

    /// <summary>
    /// 개발 모드에서 시험 서버 접속을 켜지 않았으면 db 폴더 파일을 쓴다. 운영은 항상 서버.
    /// </summary>
    public static bool UseDevFile(bool isDevelopment, bool devServerOn) => isDevelopment && !devServerOn;

    /// <summary>서버 설정이 비어 있으면 쉬운 이유, 아니면 null.</summary>
    public static string? ServerSetupProblem(PanmaeServer sv) =>
        string.IsNullOrWhiteSpace(sv.Host) || string.IsNullOrWhiteSpace(sv.Database)
            ? "설정에 판매박사 서버 주소나 DB 경로가 비어 있어요. (설정 › 판매박사 서버 접속)"
            : null;

    /// <summary>서버에 짧게 접속해 본다. 되면 null.</summary>
    public static PanmaeProbeFailure? Probe(PanmaeServer sv)
    {
        if (ServerSetupProblem(sv) is { } p) return new PanmaeProbeFailure(p, "서버 설정 비어 있음");
        return PanmaeConnection.Probe(new PanmaeDbOptions { SourceDbPath = sv.ToString(), Server = sv });
    }

    /// <summary>접속 오류를 사무원이 알아볼 이유로 바꾼다.</summary>
    public static string Describe(int? errorCode, string message)
    {
        var m = message ?? "";
        bool Has(string s) => m.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (errorCode == IscLogin || Has("user name and password") || Has("password"))
            return "판매박사 서버 사용자나 비밀번호가 맞지 않아요. (설정 › 판매박사 서버 접속)";
        if (errorCode == IscIoError || Has("I/O error") || Has("CreateFile") || Has("No such file"))
            return "판매박사 서버에 DB 파일이 없어요. 설정의 DB 경로(서버 PC 기준)를 확인해 주세요.";
        if (Has("timeout") || Has("timed out") || Has("시간 제한"))
            return "판매박사 서버가 응답하지 않아요. 메인 PC가 켜져 있는지, 인터넷(Tailscale)이 연결돼 있는지 확인해 주세요.";
        if (errorCode is IscNetworkError or IscUnavailable || Has("network request") || Has("connection") || Has("refused") || Has("host"))
            return "판매박사 서버에 연결하지 못했어요. 메인 PC가 켜져 있는지, Tailscale이 연결돼 있는지, Firebird 서버가 실행 중인지 확인해 주세요.";
        return "판매박사 서버에 접속하지 못했어요. 메인 PC와 설정을 확인해 주세요.";
    }

    /// <summary>
    /// 판매박사·포탈에 쓰는 작업을 막는 이유(비상·개발용 파일). 쓸 수 있으면 null.
    /// </summary>
    public static string? WriteBlockReason(PanmaeDbOptions opt) =>
        opt.CanWrite ? null
        : opt.Emergency ? "판매박사 서버에 접속하지 못해 이 PC의 (오래됐을 수 있는) 자료로 읽었어요. 서버에 접속될 때 다시 해 주세요."
        : "판매박사 서버가 아닌 이 PC 파일을 읽고 있어 넣을 수 없어요. (개발 모드는 설정에서 시험 서버 접속을 켜 주세요)";
}
