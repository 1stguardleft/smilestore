namespace SmileStore.Core.IO;

/// <summary>
/// 덮어쓸 파일이 엑셀 등 다른 프로그램에 열려 있는지 확인한다.
/// 열려 있으면 저장 단계에서 영어 오류가 나므로, 미리 확인해 쉬운 말로 안내하기 위함.
/// </summary>
public static class FileGuard
{
    /// <summary>파일이 있고 다른 프로그램이 쓰고 있어 덮어쓸 수 없으면 true.</summary>
    public static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>열려 있는 파일을 닫으라는 안내 문구.</summary>
    public static string OpenFileMessage(string path) =>
        $"‘{Path.GetFileName(path)}’ 파일이 엑셀에 열려 있어 새 결과로 바꿀 수 없습니다.\n\n" +
        "엑셀에서 이 파일을 닫은 뒤 다시 실행해 주세요.\n" +
        $"(위치 : {Path.GetDirectoryName(path)})";
}
