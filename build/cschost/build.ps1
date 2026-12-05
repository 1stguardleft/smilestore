# cschost.exe 재생성 스크립트 (개발 PC 전용 빌드 우회 래퍼)
# 배경은 build/cschost/CscHost.cs 주석과 src/Directory.Build.targets 참고.
# .NET Framework 4.x csc로 컴파일하면 CET 플래그 없는 네이티브 실행 파일이 만들어진다.
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw ".NET Framework csc.exe를 찾을 수 없습니다: $csc" }
& $csc /nologo /optimize+ /target:exe /out:"$here\cschost.exe" "$here\CscHost.cs"
if ($LASTEXITCODE -ne 0) { throw "컴파일 실패 (exit $LASTEXITCODE)" }
Write-Host "생성 완료: $here\cschost.exe"
