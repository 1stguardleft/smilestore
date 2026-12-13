namespace SmileStore.Core.Course;

/// <summary>발주서 한 매장 칸 (requirement 8.5).</summary>
/// <param name="Name">발주서 표시 이름</param>
/// <param name="Contact">연락처 줄 (판매박사 전화·휴대폰)</param>
public sealed record OrderSheetStore(string Name, string Contact)
{
    /// <summary>품목 순서(Items)대로 재고 칸에 찍을 값. 비어 있으면 빈 칸(손으로 적음).</summary>
    public IReadOnlyList<string> Stock { get; init; } = [];

    /// <summary>품목 순서(Items)대로 출고 칸에 찍을 값.</summary>
    public IReadOnlyList<string> Out { get; init; } = [];

    /// <summary>품목 순서(Items)대로 반품 칸에 찍을 값 (2026-12-13, 발주서 화면처럼 반품 열을 따로 둠).</summary>
    public IReadOnlyList<string> Return { get; init; } = [];

    /// <summary>메모 칸에 찍을 글 (매장 메모. 반품은 2026-12-13부터 반품 열에).</summary>
    public string Memo { get; init; } = "";

    public string StockAt(int i) => i < Stock.Count ? Stock[i] : "";
    public string OutAt(int i) => i < Out.Count ? Out[i] : "";
    public string ReturnAt(int i) => i < Return.Count ? Return[i] : "";

    /// <summary>k번째 수량 열(1 = 재고, 2 = 출고, 3 = 반품)의 i번째 품목 값.</summary>
    public string QtyAt(int k, int i) => k switch { 1 => StockAt(i), 2 => ReturnAt(i), 3 => OutAt(i), _ => "" };   // 재고·반품·출고 순 (2026-12-13)
}

/// <summary>
/// 코스 1개의 발주서 (배송기사 × 요일, 그 날짜). 재고·출고·메모는 발주서 작성 화면에서 채운 값을 찍는다(2026-12-11, 비어 있으면 빈 칸).
/// 엑셀(OrderSheetExcelWriter)과 바로 인쇄(App OrderSheetRenderer)가 같은 배치(OrderSheetLayout)를 쓴다.
/// </summary>
public sealed record OrderSheet(string Driver, DayOfWeek Day, DateOnly Date,
                                IReadOnlyList<OrderSheetStore> Stores, IReadOnlyList<string> Items)
{
    /// <summary>코스 이름 (예 : "홍길동 월요일 코스").</summary>
    public string Title => $"{Driver} {DayText.Short(Day)}요일 코스";

    /// <summary>날짜 칸 (예 : "2026년 12월 9일 수요일").</summary>
    public string DateText => $"{Date.Year}년 {Date.Month}월 {Date.Day}일 {DayText.Short(Date.DayOfWeek)}요일";

    /// <summary>쪽마다 들어갈 매장 (1쪽 최대 18곳, 매장이 없어도 빈 쪽 1개).</summary>
    public IReadOnlyList<IReadOnlyList<OrderSheetStore>> Pages =>
        Stores.Count == 0 ? [Array.Empty<OrderSheetStore>()]
            : Stores.Chunk(OrderSheetLayout.StoresPerPage).Select(c => (IReadOnlyList<OrderSheetStore>)c).ToList();

    /// <summary>블록마다 품목 행 수 (최소 16행, 남는 행은 손으로 적는 빈 칸).</summary>
    public int ItemRows => Math.Max(OrderSheetLayout.MinItemRows, Items.Count);
}

/// <summary>
/// 기존 발주서(document/김광수월요일코스.xlsx, analysis 7.1) 배치. 높이는 포인트(pt).
/// 1쪽 = 제목 줄 + 블록 3개, 블록 = 매장 6곳 × 4열(품목·재고·출고·반품, 반품 열은 2026-12-13 추가).
/// 블록 행 : 매장 이름 → 연락처 → "품목/재고/출고/반품" → 품목 행들 → 메모 2행(병합).
/// </summary>
public static class OrderSheetLayout
{
    public const int StoresPerRow = 6;
    public const int BlocksPerPage = 3;
    public const int StoresPerPage = StoresPerRow * BlocksPerPage;
    public const int MinItemRows = 16;
    /// <summary>매장 칸 1개의 열 수 (품목·재고·출고·반품).</summary>
    public const int ColumnsPerStore = 4;
    public const int Columns = StoresPerRow * ColumnsPerStore;

    /// <summary>머리글 (발주서 화면과 같은 순서).</summary>
    public static readonly string[] Heads = ["품목", "재고", "반품", "출고"];

    /// <summary>
    /// 엑셀 열 너비(글자 수). 기존 양식은 매장 칸 3열 모두 11.04(합 33.12)였고, 품목 이름이 작게 찍혀
    /// 품목 열을 넓혔음(2026-12-08). 반품 열을 더하면서(2026-12-13) 매장 칸 전체 너비는 그대로 두고 수량 열 3개로 나눔.
    /// </summary>
    public const double ItemColumnWidth = 13.2, QtyColumnWidth = 6.64;

    /// <summary>매장 칸 안 k번째 열(0 = 품목, 1 = 재고, 2 = 출고, 3 = 반품)의 엑셀 너비.</summary>
    public static double ColumnWidth(int k) => k == 0 ? ItemColumnWidth : QtyColumnWidth;

    /// <summary>엑셀 열 너비(글자 수) → 포인트 (맑은 고딕 11 기준 글자당 7픽셀 + 여백 5픽셀, 96dpi).</summary>
    public static double WidthToPoints(double chars) => Math.Truncate(chars * 7 + 5) * 0.75;

    public const double TitleHeight = 45;
    public const double StoreNameHeight = 40.5;
    public const double ContactHeight = 27.95;
    public const double HeaderHeight = 27.95;
    public const double ItemHeight = 27.95;
    public const double Memo1Height = 27.95;
    public const double Memo2Height = 10.5;

    public const string FontName = "맑은 고딕";
    public const double TitleFont = 22;
    public const double DateFont = 18;
    public const double StoreNameFont = 18;
    public const double ContactFont = 16;   // 볼드 (2026-12-13 : 12 → 16, 칸 높이 27.95pt 안. 넓이를 넘으면 줄여서 맞춤)
    public const double MemoFont = 12;
    public const double HeaderFont = 16;
    public const double ItemFont = 14;

    /// <summary>매장 이름 칸 채우기 (기존 양식 : 테마 강조5 + 밝게 60% ≈ 연한 파랑).</summary>
    public const string StoreFillHex = "#B4C6E7";

    /// <summary>A4 여백(인치), 기존 양식과 같음.</summary>
    public const double MarginLeft = 0.23, MarginRight = 0.21, MarginTop = 0.51, MarginBottom = 0.3;

    /// <summary>블록 1개의 행 수.</summary>
    public static int BlockRows(int itemRows) => 3 + itemRows + 2;

    /// <summary>블록 1개의 높이(pt).</summary>
    public static double BlockHeight(int itemRows) =>
        StoreNameHeight + ContactHeight + HeaderHeight + ItemHeight * itemRows + Memo1Height + Memo2Height;

    /// <summary>1쪽 전체 높이(pt).</summary>
    public static double PageHeight(int itemRows) => TitleHeight + BlockHeight(itemRows) * BlocksPerPage;
}
