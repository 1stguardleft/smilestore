// CscHost - C# 컴파일러 실행 래퍼 (.NET Framework 4.x 대상으로 빌드)
// -----------------------------------------------------------------------------
// 배경: 이 개발 PC는 Windows 10 20H2(19042)로 CET(Control-flow Enforcement)를
//       완전히 지원하지 않는다. .NET 10 SDK의 네이티브 컴파일러 호스트
//       (csc.exe / VBCSCompiler.exe)는 CET 플래그가 PE 헤더에 박혀 있어
//       실행 즉시 "Your Windows doesn't fully support CET" 치명적 오류로 죽는다.
//       반면 muxer 경유(`dotnet exec csc.dll`)는 정상 동작한다.
// 역할: MSBuild Csc 태스크가 이 exe를 컴파일러로 호출하면, 받은 인자를 그대로
//       `dotnet exec "<csc.dll>"` 뒤에 붙여 실행하고 종료 코드를 그대로 돌려준다.
//       stdout/stderr는 상속시켜 MSBuild가 컴파일러 진단을 그대로 받게 한다.
// 이 래퍼는 개발 PC 전용 빌드 우회책이며, 운영 배포 산출물과는 무관하다.
using System;
using System.Diagnostics;

internal static class CscHost
{
    private static int Main()
    {
        // 실행할 Roslyn csc.dll 경로 (MSBuild가 CscEnvironment로 전달).
        string cscDll = Environment.GetEnvironmentVariable("ROSLYN_CSC_DLL");
        if (string.IsNullOrEmpty(cscDll))
        {
            Console.Error.WriteLine("CscHost: ROSLYN_CSC_DLL 환경 변수가 설정되지 않았습니다.");
            return 1;
        }

        // dotnet 호스트 경로 (없으면 PATH의 dotnet 사용).
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(host)) host = "dotnet";

        // 원본 명령줄에서 이 실행 파일 토큰을 떼어내고 나머지(컴파일러 인자)를 그대로 전달.
        string rest = StripFirstToken(Environment.CommandLine);

        var psi = new ProcessStartInfo
        {
            FileName = host,
            Arguments = "exec \"" + cscDll + "\" " + rest,
            UseShellExecute = false,
            // 리디렉션하지 않고 상속 → 자식(csc) 출력이 MSBuild 파이프로 그대로 전달됨.
        };

        try
        {
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("CscHost: 컴파일러 실행 실패: " + ex.Message);
            return 1;
        }
    }

    // "\"C:\\path with space\\cschost.exe\" 나머지" → "나머지"
    private static string StripFirstToken(string commandLine)
    {
        if (string.IsNullOrEmpty(commandLine)) return "";
        int i = 0;
        if (commandLine[0] == '"')
        {
            i = commandLine.IndexOf('"', 1);
            i = (i < 0) ? commandLine.Length : i + 1;
        }
        else
        {
            i = commandLine.IndexOf(' ');
            if (i < 0) i = commandLine.Length;
        }
        return commandLine.Substring(i).TrimStart();
    }
}
