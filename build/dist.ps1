# 사무 PC 배포 zip 만들기 : dist\스마일상회_yyyyMMdd.zip (안에 스마일상회\ 폴더 하나)
# 사용법 : powershell -ExecutionPolicy Bypass -File build\dist.ps1
#
# 운영 모드 단일 exe(publish.ps1과 같은 설정)를 임시 폴더에 만들고 바로 zip으로 묶는다.
# publish 폴더는 건드리지 않으므로 publish의 개발 모드 프로그램이 켜져 있어도 된다.
# zip에 넣는 것 : 스마일상회.exe, Firebird 2.5 Embedded 일체(fbembed.dll, intl\ 등), .playwright\
# 넣지 않는 것  : appsettings.json(개발용), *.pdb, data\ logs\ 넣는곳\ 완료\ temp\
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$proj = Join-Path $root "src\SmileStore.App\SmileStore.App.csproj"
$dist = Join-Path $root "dist"
# 조립 폴더는 저장소 안(build\.dist-stage, git 제외) : 개발 PC C: 공간이 모자라 임시 폴더에서 실패함 (2026-12-16)
$stage = Join-Path $root "build\.dist-stage"
$app = Join-Path $stage "스마일상회"
$zip = Join-Path $dist ("스마일상회_" + (Get-Date -Format "yyyyMMdd") + ".zip")

$env:DOTNET_CETCompat = "0"
dotnet build-server shutdown | Out-Null

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $app | Out-Null

dotnet publish $proj -c Release -r win-x86 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o $app -nodeReuse:false
if ($LASTEXITCODE -ne 0) { Write-Host "배포본 생성 실패" -ForegroundColor Red; exit 1 }

# 개발용·디버그 파일 빼기
Get-ChildItem $app -Filter *.pdb | Remove-Item -Force
$settings = Join-Path $app "appsettings.json"
if (Test-Path $settings) { Remove-Item -Force $settings }

# 꼭 있어야 하는 파일 확인
$need = @("스마일상회.exe", "fbembed.dll", "intl\fbintl.dll", "icuuc30.dll", "msvcr80.dll", ".playwright\node\win32_x64\node.exe")
$missing = $need | Where-Object { -not (Test-Path (Join-Path $app $_)) }
if ($missing) {
  Write-Host ("배포본에 다음 파일이 없습니다: " + ($missing -join ", ")) -ForegroundColor Red
  Write-Host "(스마일상회.exe가 없으면 이 PC의 백신이 지웠을 수 있습니다. 백신 기록을 확인하세요.)"
  exit 1
}

# zip (이름은 UTF-8로 저장되어 한글 폴더·파일 이름이 그대로 풀림)
New-Item -ItemType Directory -Force $dist | Out-Null
if (Test-Path $zip) { Remove-Item -Force $zip }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
Remove-Item -Recurse -Force $stage

$size = [Math]::Round((Get-Item $zip).Length / 1MB, 1)
Write-Host ""
Write-Host "사무 PC 배포 zip 생성 완료: $zip ($size MB)"
Write-Host "사무 PC에서 : 프로그램을 닫고 data\smilestore.db를 백업한 뒤, zip 안 스마일상회.exe(바뀐 경우 Firebird·.playwright도)만 덮어쓰기"
