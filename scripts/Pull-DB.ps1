# Pull-DB.ps1
# 상대 PC의 FDB(임베디드 Firebird)를 가져와 이 PC의 DB를 교체합니다.
# 이 파일은 반드시 "UTF-8 (BOM)" 인코딩으로 저장해야 한글이 깨지지 않습니다.

# ================== 설정 (PC마다 수정) ==================
$AppProcessName = "PROGRAM"                       # 프로그램 실행 파일 이름 (.exe 빼고)
$LocalDb        = "C:\PROGRAM\DATA\DB.FDB"         # 이 PC의 FDB 경로
$RemoteDb       = "\\100.64.0.2\DATA\DB.FDB"       # 상대 PC의 공유 경로 (Tailscale IP 또는 기기 이름)
$BackupDir      = "C:\DB_Backup"                   # 교체 전 DB를 보관할 폴더
$KeepBackups    = 30                               # 보관할 백업 개수
# ========================================================

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Windows.Forms
$Title   = "DB 가져오기"
$LogFile = Join-Path $BackupDir "pull-db.log"
$DbName  = [IO.Path]::GetFileNameWithoutExtension($LocalDb)
$DbExt   = [IO.Path]::GetExtension($LocalDb)

function Log($msg) {
    $line = "{0}  {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $msg
    Write-Host $line
    Add-Content -Path $LogFile -Value $line -Encoding UTF8
}
function Ask($msg) {
    [System.Windows.Forms.MessageBox]::Show($msg, $Title, "YesNo", "Question") -eq "Yes"
}
function Fail($msg) {
    Log "중단: $msg"
    [System.Windows.Forms.MessageBox]::Show($msg, $Title, "OK", "Error") | Out-Null
    exit 1
}
function Test-Unlocked($path) {
    try { $s = [IO.File]::Open($path, 'Open', 'ReadWrite', 'None'); $s.Close(); return $true }
    catch { return $false }
}

New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
Log "===== 시작 ====="

# 1. 이 PC 상태 확인
if (Get-Process -Name $AppProcessName -ErrorAction SilentlyContinue) {
    Fail "이 PC에서 프로그램이 실행 중입니다.`n프로그램을 종료한 뒤 다시 실행하세요."
}
if ((Test-Path $LocalDb) -and -not (Test-Unlocked $LocalDb)) {
    Fail "이 PC의 DB 파일이 사용 중입니다.`n$LocalDb"
}

# 2. 상대 PC 접근 확인
if (-not (Test-Path $RemoteDb)) {
    Fail "상대 PC의 DB에 접근할 수 없습니다.`n$RemoteDb`n`n상대 PC 전원, Tailscale 연결, 폴더 공유 설정을 확인하세요."
}

# 3. 날짜 비교 후 확인
$remoteInfo = Get-Item $RemoteDb
$msg = "상대 PC DB : {0:yyyy-MM-dd HH:mm}  ({1:N1} MB)`n" -f $remoteInfo.LastWriteTime, ($remoteInfo.Length / 1MB)
if (Test-Path $LocalDb) {
    $localInfo = Get-Item $LocalDb
    $msg += "이 PC DB   : {0:yyyy-MM-dd HH:mm}  ({1:N1} MB)`n" -f $localInfo.LastWriteTime, ($localInfo.Length / 1MB)
    if ($localInfo.LastWriteTime -gt $remoteInfo.LastWriteTime) {
        $msg += "`n[주의] 이 PC의 DB가 더 최신입니다!`n덮어쓰면 이 PC에서 작업한 내용이 사라집니다.`n"
    }
}
$msg += "`n상대 PC의 DB로 이 PC의 DB를 교체할까요?`n(기존 DB는 백업 폴더에 보관됩니다)"
if (-not (Ask $msg)) { Log "사용자 취소"; exit 0 }

# 4. 복사 (복사하는 동안 상대 파일을 잠가 프로그램이 열지 못하게 함) + 해시 검증
$temp = "$LocalDb.incoming"
$src = $null; $dst = $null
try {
    try { $src = [IO.File]::Open($RemoteDb, 'Open', 'Read', 'Read') }
    catch { Fail "상대 PC에서 프로그램이 실행 중인 것 같습니다.`n상대 PC의 프로그램을 종료한 뒤 다시 실행하세요." }

    Log "복사 중: $RemoteDb"
    $dst = [IO.File]::Create($temp)
    $src.CopyTo($dst, 4MB)
    $dst.Close(); $dst = $null

    Log "검증 중..."
    $src.Position = 0
    $sha = [Security.Cryptography.SHA256]::Create()
    $remoteHash = [BitConverter]::ToString($sha.ComputeHash($src)) -replace '-', ''
}
finally {
    if ($dst) { $dst.Close() }
    if ($src) { $src.Close() }
}
$localHash = (Get-FileHash $temp -Algorithm SHA256).Hash
if ($remoteHash -ne $localHash) {
    Remove-Item $temp -Force
    Fail "복사본이 원본과 일치하지 않습니다. 다시 시도하세요."
}
Log "복사·검증 완료"

# 5. 기존 DB 백업 후 교체
if (Test-Path $LocalDb) {
    $bak = Join-Path $BackupDir ("{0}_{1:yyyyMMdd_HHmmss}{2}" -f $DbName, (Get-Date), $DbExt)
    Copy-Item $LocalDb $bak
    Log "기존 DB 백업: $bak"
}
Move-Item $temp $LocalDb -Force
(Get-Item $LocalDb).LastWriteTime = $remoteInfo.LastWriteTime   # 원본 수정 시각 유지
Log "교체 완료: $LocalDb"

# 6. 오래된 백업 정리
Get-ChildItem $BackupDir -File -Filter ("{0}_*{1}" -f $DbName, $DbExt) |
    Sort-Object LastWriteTime -Descending |
    Select-Object -Skip $KeepBackups |
    ForEach-Object { Remove-Item $_.FullName -Force; Log "오래된 백업 삭제: $($_.Name)" }

[System.Windows.Forms.MessageBox]::Show("DB 교체가 완료되었습니다.`n이제 프로그램을 실행해도 됩니다.", $Title, "OK", "Information") | Out-Null
Log "===== 끝 ====="
