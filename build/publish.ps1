# 운영 배포본 생성 : self-contained 단일 exe (.NET 런타임 별도 설치 불필요)
# 사용법 : powershell -ExecutionPolicy Bypass -File build\publish.ps1
#
# 결과물 : publish\스마일상회.exe + Firebird 2.5 Embedded 일체(fbembed.dll, intl\ 등, exe 옆)
# 참고   : 32비트(win-x86) 빌드. 판매박사와 같은 32비트 Firebird 파일이
#          lib\firebird-2.5.9-x86\ 에서 자동으로 함께 복사된다(plan 3.2).
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $root "src\SmileStore.App\SmileStore.App.csproj"
$out  = Join-Path $root "publish"

# 개발 PC 빌드 우회 래퍼가 있으면 사용(없으면 기본 동작)
$wrapper = Join-Path $root "build\cschost\cschost.exe"
if (-not (Test-Path $wrapper)) {
  Write-Host "cschost.exe 없음 → build\cschost\build.ps1 로 먼저 생성 권장(개발 PC)"
}

$env:DOTNET_CETCompat = "0"
dotnet build-server shutdown | Out-Null

# 실행 중이면 exe를 덮어쓸 수 없으므로 먼저 확인
if (Get-Process -Name "스마일상회" -ErrorAction SilentlyContinue) {
  Write-Host "스마일상회 프로그램이 실행 중입니다. 닫은 뒤 다시 실행하세요." -ForegroundColor Red
  exit 1
}

# 예전 배포(WSL 등)에서 남은 Playwright 구동 파일을 지우고 새로 넣는다(설정·로그 폴더는 그대로 둠)
# 예전 배포본에 남은 개발용 appsettings.json(Development)을 지운다 → 운영 모드로 실행되게
$devSettings = Join-Path $out "appsettings.json"
if (Test-Path $devSettings) { Remove-Item -Force $devSettings; Write-Host "예전 appsettings.json(개발용) 삭제" }

$pwDir = Join-Path $out ".playwright"
if (Test-Path $pwDir) { Remove-Item -Recurse -Force $pwDir }

dotnet publish $proj -c Release -r win-x86 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o $out -nodeReuse:false
if ($LASTEXITCODE -ne 0) {
  Write-Host ""
  Write-Host "배포본 생성 실패. 스마일상회 프로그램이 켜져 있으면 닫고 다시 실행하세요." -ForegroundColor Red
  exit 1
}

if (-not (Test-Path (Join-Path $out ".playwright\node\win32_x64\node.exe"))) {
  Write-Warning "배포본에 Playwright 구동 파일(.playwright\node\win32_x64\node.exe)이 없습니다 → 포탈 자동 다운로드가 동작하지 않습니다."
}
if (Test-Path (Join-Path $out "appsettings.json")) {
  Write-Warning "배포본에 appsettings.json 이 있습니다 → 개발 모드로 실행될 수 있으니 지우고 배포하세요."
}
foreach ($f in @("fbembed.dll", "intl\fbintl.dll", "icuuc30.dll", "msvcr80.dll")) {
  if (-not (Test-Path (Join-Path $out $f))) {
    Write-Warning "배포본에 $f 가 없습니다 → lib\firebird-2.5.9-x86\README.md 를 보고 Firebird 파일을 넣은 뒤 다시 실행하세요."
  }
}

Write-Host ""
Write-Host "배포본 생성 완료: $out"
Write-Host "다음을 확인하세요(배포 체크리스트):"
Write-Host "  1) appsettings.json 의 Environment 값이 Production 인지 (또는 파일 미포함)"
Write-Host "  2) exe 옆에 fbembed.dll · intl\ 폴더가 함께 있는지 (위 경고가 없으면 정상)"
Write-Host "  3) 바탕화면 바로가기 생성, 사무 PC 설정(경로·백업·포탈) 입력"
