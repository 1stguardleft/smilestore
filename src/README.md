# 스마일상회 사무 프로그램 (소스)

스마일 상회 사무 업무용 Windows 클라이언트. 1차 범위: **일정산 자동화**와 **판매박사 DB 가져오기**.
요구/분석/계획은 저장소 루트의 `requirement.txt` · `analysis.txt` · `plan.txt` 참고.

## 구성
- **SmileStore.Core** — UI 없는 업무 로직 (테스트 가능)
  - `Reconcile/` 대사 엔진 (modDailyClose.bas 이식, 입고일자 오입력 의심 참고는 제외)
  - `Excel/` 넣는곳 엑셀 읽기(ExcelInputReader), 결과 엑셀 쓰기(ResultExcelWriter, 기존 양식)
  - `Firebird/` 판매박사 DB(2.5 Embedded, Dialect=1, CP949) 읽기
  - `DbPull/` 메인 PC → 사무 PC DB 가져오기 (Pull-DB.ps1 이식, 진행률·취소)
  - `Storage/` SQLite(설정·결과·확인메모·가져오기 로그) + 날짜별 자동 백업
  - `Security/` 포탈 비밀번호 DPAPI 암호화
  - `Portal/` 세븐 자료 provider (수동 엑셀 경로 구현, 자동 다운로드는 포탈 구조 확인 후)
  - `DailyClose/` 일정산 전체 흐름 오케스트레이션
- **SmileStore.App** — WinForms UI (self-contained 단일 exe 배포)
- **SmileStore.Tests** — xUnit v3, 41개 테스트 (엔진 규칙·엑셀 파싱·가져오기·저장·전체 흐름)

## 빌드 / 테스트
```
# (개발 PC 최초 1회) 빌드 우회 래퍼 생성 — 아래 "CET 주의" 참고
powershell -ExecutionPolicy Bypass -File ..\build\cschost\build.ps1

dotnet build SmileStore.slnx
# 테스트 실행 (VSTest testhost 대신 muxer로 직접 실행)
dotnet exec SmileStore.Tests\bin\Debug\net10.0-windows\SmileStore.Tests.dll
```

## 배포
`..\build\publish.ps1` → `..\publish\스마일상회.exe`. 자세한 절차는 `..\docs\배포체크리스트.md`.

## CET 주의 (이 개발 PC 전용)
개발 PC는 Windows 10 20H2로 CET를 완전 지원하지 않아 .NET 10 SDK의 네이티브 컴파일러
호스트가 실행 즉시 죽는다. `build/cschost/cschost.exe` 래퍼 + `Directory.Build.targets`로
muxer(`dotnet exec csc.dll`) 경유 빌드하도록 우회한다. `Directory.Build.props`의
`CETCompat=false`로 산출물 exe도 개발 PC에서 실행되게 한다. 배포 대상 사무 PC는 Windows 11이라
무관. 근본 해결은 개발 PC Windows 업데이트.

## 진행 상태 (plan.txt 개발 단계)
- [x] 1 프로젝트 골격 (설정·로그·SQLite·백업·전역 예외·환경 구분)
- [x] 2 판매박사 DB 가져오기 (로컬 폴더 단위 테스트까지 / 실 PC는 현장)
- [x] 3 판매박사 DB 읽기 (구현·컴파일 / 실 DB 조회는 fbembed.dll 확보 후 현장)
- [x] 4 대사 엔진 (샘플 데이터로 규칙 검증)
- [x] 5 결과 화면·확인메모·결과 엑셀
- [~] 6 파트너포탈 : 수동 경로 구현 / 자동 다운로드는 포탈 화면 확인 후
- [~] 7 배포 : self-contained 단일 exe·체크리스트 완료 / 현장 테스트·사용설명서(캡처)는 현장
```
