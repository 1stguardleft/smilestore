using SmileStore.Core.Excel;
using SmileStore.Core.Reconcile;

namespace SmileStore.Core.Portal;

/// <summary>
/// 사용자가 파트너포탈에서 직접 내려받아 넣는곳에 둔 세븐 엑셀을 읽는 수동 경로.
/// 포탈 화면이 바뀌어 자동화가 실패할 때를 대비한 안전한 대체 수단(plan 3.3).
/// </summary>
public sealed class ManualSevenProvider : ISevenDataProvider
{
    private readonly IReadOnlyList<string> _filePaths;

    /// <summary>읽을 세븐 엑셀 파일 경로들(여러 개면 합쳐서 읽음).</summary>
    public ManualSevenProvider(IEnumerable<string> filePaths)
        => _filePaths = filePaths.ToList();

    public Task<IReadOnlyList<SevRow>> GetAsync(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if (_filePaths.Count == 0)
            throw new SevenDataException(
                "세븐일레븐 자료 파일이 없습니다.\n파트너포탈에서 내려받은 엑셀을 넣어 주세요.");

        var all = new List<SevRow>();
        foreach (var path in _filePaths)
        {
            switch (ExcelInputReader.Detect(path))
            {
                case InputKind.Sev:
                    all.AddRange(ExcelInputReader.ReadSev(path).Where(r => r.Date >= from && r.Date <= to));
                    break;
                case InputKind.SevStore:
                    // 점포별 엑셀(직납 매입 매출 조회)은 입고일자 열이 없어 누적 대사에 쓸 수 없다
                    throw new SevenDataException(
                        $"'{Path.GetFileName(path)}'은(는) 입고일자가 없는 점포별 엑셀입니다.\n" +
                        "파트너포탈 [직납 입고 내역 조정] › [조회] 탭에서 내려받은 엑셀을 넣어 주세요.");
                default:
                    throw new SevenDataException(
                        $"세븐일레븐 자료 형식이 아닌 파일이 있습니다.\n{Path.GetFileName(path)}");
            }
        }
        return Task.FromResult<IReadOnlyList<SevRow>>(all);
    }
}
