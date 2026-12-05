using System.Text.Json;

namespace SmileStore.Core.Configuration;

/// <summary>appsettings.json을 읽어 <see cref="AppConfig"/>로 변환한다. 파일이 없으면 기본값(운영).</summary>
public static class AppConfigLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    /// <summary>지정한 경로의 appsettings.json을 읽는다. 없으면 기본값을 반환한다.</summary>
    public static AppConfig Load(string path)
    {
        if (!File.Exists(path))
            return new AppConfig();

        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return new AppConfig();
            return JsonSerializer.Deserialize<AppConfig>(json, Options) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"설정 파일을 읽지 못했습니다: {path}\n{ex.Message}", ex);
        }
    }

    /// <summary>프로그램 실행 폴더의 appsettings.json을 읽는다.</summary>
    public static AppConfig LoadDefault(string baseDirectory)
        => Load(Path.Combine(baseDirectory, "appsettings.json"));
}
