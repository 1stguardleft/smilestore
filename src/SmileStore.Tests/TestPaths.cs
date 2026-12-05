namespace SmileStore.Tests;

/// <summary>테스트에서 저장소 루트와 샘플 파일 경로를 찾는 도우미.</summary>
internal static class TestPaths
{
    public static string RepoRoot { get; } = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "plan.txt")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("저장소 루트(plan.txt 위치)를 찾지 못했습니다.");
    }

    public static string SamplePan =>
        Path.Combine(RepoRoot, "document", "일정산", "넣는곳", "판매박사_261130.xlsx");

    /// <summary>파트너포탈 직납 매입 매출 조회 › 점포별 실제 다운로드(2026-12-04 조회, 166점포).</summary>
    public static string SamplePortalStore =>
        Path.Combine(RepoRoot, "document", "파트너포탈", "직납매입매출_점포별_2026-12-04.xlsx");

    public static string SampleSev =>
        Path.Combine(RepoRoot, "document", "일정산", "넣는곳", "세븐일레븐_261130.xlsx");
}
