using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Portal;

/// <summary>세븐일레븐 입고/반품 자료를 가져오는 방법(자동 다운로드 / 수동 파일).</summary>
public interface ISevenDataProvider
{
    /// <summary>입고일 from ~ to(포함)의 세븐 입고/반품 행을 돌려준다(요구사항 5.5).</summary>
    Task<IReadOnlyList<SevRow>> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default);
}

/// <summary>세븐 자료를 가져오는 중 사용자 안내용 예외.</summary>
public class SevenDataException : Exception
{
    public SevenDataException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>파트너포탈 로그인이 끊긴 것으로 보이는 응답(SSV가 아님, 보통 로그인 화면). 다시 로그인하면 될 수 있다.</summary>
public sealed class SevenSessionExpiredException : SevenDataException
{
    public SevenSessionExpiredException(string message, Exception? inner = null) : base(message, inner) { }
}
