using System.Security.Cryptography;
using System.Text;

namespace SmileStore.Core.Security;

/// <summary>
/// Windows DPAPI(CurrentUser 범위)로 비밀번호를 암호화/복호화한다.
/// 결과는 해당 사용자·해당 PC에서만 복호화할 수 있어 포탈 비밀번호 보관에 적합하다.
/// 비밀번호 평문은 문서·소스·git에 남기지 않는다.
/// </summary>
public static class SecretProtector
{
    // 복호화 시 암호문 변조를 검증하기 위한 추가 엔트로피.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SmileStore.Portal.v1");

    /// <summary>평문을 암호화해 Base64 문자열로 반환한다.</summary>
    public static string Protect(string plainText)
    {
        var data = Encoding.UTF8.GetBytes(plainText);
        var encrypted = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(encrypted);
    }

    /// <summary>Base64 암호문을 평문으로 복호화한다. 다른 PC/사용자에서는 실패한다.</summary>
    public static string Unprotect(string protectedBase64)
    {
        var encrypted = Convert.FromBase64String(protectedBase64);
        var data = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(data);
    }

    /// <summary>복호화를 시도하고 실패하면 null을 반환한다(비밀번호 재입력 안내용).</summary>
    public static string? TryUnprotect(string? protectedBase64)
    {
        if (string.IsNullOrEmpty(protectedBase64)) return null;
        try { return Unprotect(protectedBase64); }
        catch { return null; }
    }
}
