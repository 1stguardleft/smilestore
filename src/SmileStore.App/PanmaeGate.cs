using SmileStore.App.Forms;
using SmileStore.Core.Firebird;

namespace SmileStore.App;

/// <summary>
/// 작업을 시작할 때 판매박사 자료를 어디서 읽을지 정한다 (2026-12-15, requirement 5.3 · plan 3.2).
/// <list type="number">
/// <item>판매박사 서버에 짧게 접속해 본다(개발 모드에서 시험 서버를 켜지 않았으면 db 폴더 파일).</item>
/// <item>안 되면 이유를 보여 주고 비상 방법을 묻는다 : [메인 PC에서 가져오기] / [이 PC 자료로 계속] / [그만두기].
///       묻지 않고 비상으로 넘어가지 않는다.</item>
/// <item>판매박사·포탈에 쓰는 작업(<see cref="PanmaeNeed.Write"/>)은 비상을 고를 수 없다.</item>
/// </list>
/// 비상은 그 작업 동안만이다. 다음 작업은 다시 서버 접속부터.
/// </summary>
internal static class PanmaeGate
{
    /// <summary>
    /// 판매박사 읽기 설정을 정한다. null이면 그만둠(사용자에게 이미 알림). UI 스레드에서 부른다.
    /// </summary>
    /// <param name="work">로그·안내에 쓸 작업 이름 (예: "일정산", "발주서 출고 채우기")</param>
    public static async Task<PanmaeDbOptions?> AcquireAsync(AppHost host, IWin32Window owner, string work, PanmaeNeed need = PanmaeNeed.Read)
    {
        try
        {
            if (host.UsesDevFile)
            {
                var dev = host.CreateLocalOptions(emergency: false);
                host.Log.Info($"판매박사 자료 ({work}): 개발 모드 db 폴더 파일 {dev.SourceDbPath}");
                return dev;
            }

            var sv = host.PanmaeServerFromSettings();
            var failure = await Task.Run(() => PanmaeAccess.Probe(sv));
            if (failure is null)
            {
                host.Log.Info($"판매박사 서버 접속 확인 ({work}): {sv}");
                return AppHost.ServerOptions(sv);
            }

            // 원문 이유는 로그에만, 사무원에게는 쉬운 말 (UI 점검 2026-12-15)
            host.Log.Warn($"판매박사 서버 접속 실패 ({work}): {sv} - {failure.Reason} / {failure.Detail}");
            var reason = EasyReason(failure.Reason);
            if (need == PanmaeNeed.Write)
            {
                Ui.Warn(owner,
                    $"판매박사 서버에 연결하지 못했어요.\n\n{reason}\n\n" +
                    $"작업 : {work}\n" +
                    "이 작업은 이 PC의 (오래됐을 수 있는) 자료로는 하지 않아요. 서버에 연결될 때 다시 해 주세요.");
                return null;
            }
            return AskEmergency(host, owner, work, reason);
        }
        catch (PanmaeReadException ex)
        {
            host.Log.Warn($"판매박사 자료 정하기 실패 ({work}): {ex.Message.Replace('\n', ' ')}");
            Ui.Warn(owner, ex.Message);
            return null;
        }
    }

    /// <summary>비상 창. 가져오기에 실패하면 이유를 덧붙여 다시 묻는다.</summary>
    private static PanmaeDbOptions? AskEmergency(AppHost host, IWin32Window owner, string work, string reason)
    {
        string? pullError = null;
        bool pullCanceled = false;
        while (true)
        {
            var localPath = host.ResolvePanmaeDbPath();
            bool hasLocal = !string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath);
            bool canPull = !host.IsDevelopment;   // 개발 PC는 메인 PC와 연결돼 있지 않음
            var time = host.LocalDataTime();

            // 첫 줄은 질문(굵게, Ui.Choose), 나머지는 설명
            var msg = "판매박사 자료를 어디서 읽을까요?\n" +
                      $"{reason}\n\n" +
                      $"작업 : {work}\n\n" +
                      (pullCanceled ? "메인 PC에서 가져오기를 그만뒀어요.\n\n"
                       : pullError is null ? "" : $"메인 PC에서 가져오지도 못했어요.\n{FirstLines(pullError)}\n\n") +
                      "비상으로 이 PC에 있는 판매박사 자료를 쓸 수 있어요.\n" +
                      (hasLocal
                          ? $"이 PC 자료 : {time:M월 d일 HH:mm} 기준 (메인 PC보다 오래됐을 수 있어요)"
                          : "이 PC에는 판매박사 자료가 없어요.");

            // 메인 PC에서 가져오기가 최신 자료라 권장(초록), 이 PC 자료는 보통(흰색). [그만두기]는 맨 오른쪽·처음 포커스
            var buttons = new List<(Ui.Choice Choice, string Key)>();
            if (canPull) buttons.Add((new Ui.Choice("메인 PC에서 가져오기 (권장)", Ui.ChoiceKind.Recommended), "pull"));
            if (hasLocal) buttons.Add((new Ui.Choice("이 PC 자료로 계속"), "local"));
            int pick = Ui.Choose(owner, "판매박사 서버 연결 안 됨", msg, "그만두기", buttons.Select(b => b.Choice).ToArray());
            var key = pick < 0 ? "stop" : buttons[pick].Key;

            switch (key)
            {
                case "pull":
                    host.Log.Info($"비상 ({work}): 메인 PC에서 판매박사 DB 가져오기");
                    using (var f = new DbPullForm(host))
                    {
                        f.ShowDialog(owner);
                        if (!f.Succeeded)
                        {
                            // 사용자가 그만둔 것은 실패가 아님 : "그만뒀어요"로 알리고 다시 묻는다
                            pullCanceled = f.Canceled;
                            pullError = f.Canceled ? null : f.ErrorMessage ?? "알 수 없는 이유로 가져오지 못했어요.";
                            if (f.Canceled) host.Log.Info($"비상 가져오기 그만둠 ({work})");
                            else host.Log.Warn($"비상 가져오기 실패 ({work}): {pullError!.Replace('\n', ' ')}");
                            continue;
                        }
                    }
                    return Local(host, work, "가져온 뒤 이 PC DB");
                case "local":
                    return Local(host, work, "이 PC DB로 계속");
                default:
                    host.Log.Info($"비상 ({work}): 사용자가 그만둠");
                    return null;
            }
        }
    }

    private static PanmaeDbOptions Local(AppHost host, string work, string how)
    {
        var opt = host.CreateLocalOptions(emergency: true);
        host.Log.Warn($"비상 ({work}): {how} - {opt.SourceDbPath} (자료 기준 {opt.DataTime:yyyy-MM-dd HH:mm})");
        return opt;
    }

    /// <summary>
    /// 접속 실패 이유(PanmaeAccess.Describe)를 사무원이 알아볼 쉬운 말로 줄인다. "DB"·"Firebird" 같은 말은 빼고, 모르면 한 줄.
    /// </summary>
    private static string EasyReason(string reason)
    {
        bool Has(string s) => reason.Contains(s, StringComparison.Ordinal);
        if (Has("비어 있어요")) return "설정에 판매박사 서버 주소가 비어 있어요. 설정에서 먼저 입력해 주세요.";
        if (Has("비밀번호")) return "판매박사 서버 접속 정보가 맞지 않아요. 설정을 확인해야 해요.";
        if (Has("파일이 없어요")) return "판매박사 서버에서 자료를 찾지 못했어요. 설정을 확인해야 해요.";
        if (Has("응답하지")) return "판매박사 서버가 응답하지 않아요. 메인 PC가 켜져 있는지, 인터넷이 연결돼 있는지 확인해 주세요.";
        if (Has("연결하지 못했어요")) return "메인 PC가 켜져 있는지, 인터넷이 연결돼 있는지 확인해 주세요.";
        return "서버에 연결하지 못했어요.";
    }

    private static string FirstLines(string text) =>
        string.Join("\n", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(2));
}
