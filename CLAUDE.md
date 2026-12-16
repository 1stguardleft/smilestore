# CLAUDE.md

스마일상회 사무 업무 클라이언트(.NET 10 WinForms). 1차 범위: **일정산 자동화 + 판매박사 DB 가져오기 + 홈 달력·일정 관리 + 세븐 포탈 입고 입력**(2026-12-11 추가, `requirement.txt` 5.8).

## 작업 전 반드시 먼저 읽기 (최우선)

개발·수정·설계를 시작하기 전에 저장소 루트의 다음 세 문서를 **항상 먼저 읽고**, 내용에 맞게 작업한다.

- **`requirement.txt`** — 요구사항(무엇을 만들지, 기능·비기능 요구). 구현은 여기에 맞춘다.
- **`analysis.txt`** — 기존 시스템·업무 프로세스·데이터 분석(왜 이렇게 하는지, DB/엑셀/매크로 구조).
- **`plan.txt`** — 개발 계획(기술 스택, 7단계 개발 단계, 착수 전/진행 중 확인 사항).

세 문서가 서로 상충하면 멈추고 사용자에게 확인한다. 임의로 범위를 늘리지 않는다(1차 범위 밖은 "추후 검토").
대사 규칙은 `requirement.txt` 5장이 기준이다(2026-12-06 변경: 그달 1일부터 누적 대사, 금액 기준 행 단위 매칭).
자료 읽기 규칙(점포코드 분리·세븐 대상 판별·금액 합산·반올림)만 `document/일정산/modDailyClose.bas`를 따르고,
비교 방식은 매크로의 "하루치 점포×구분 합계 비교"가 아니라 요구사항 5.6을 따른다("입고일자 오입력 의심" 참고는 제외).

용어(요구사항 5.0): **출고일** = 판매박사 전표 날짜(= 판매일 = 배송일), **입고일** = 세븐 점주 입력 입고일자,
**정산일** = 실행하는 날(오늘), **기준 출고일** = 사용자가 고르는 정산 대상일(결과 관리 단위, 기본 어제, 전표 없는 날이면 마지막 전표 날로 바꿀지 물음. 2026-12-08 변경).

## 프로젝트 구조

- `src/SmileStore.slnx` — 솔루션(신형 slnx 형식). 모든 프로젝트 `net10.0-windows`.
  - `SmileStore.Core` — UI 없는 업무 로직(대사 엔진·엑셀 입출력·Firebird 읽기·DB 가져오기·SQLite·DPAPI·포탈 추상화). 테스트 대상.
  - `SmileStore.App` — WinForms UI. 셸(사이드바+콘텐츠) + Views + 공통 `AppStyle`. 포탈 자동화(Playwright)는 App.
  - `SmileStore.Tests` — xUnit v3.
- `document/` · `db/` — 업무 자료·판매박사 DB(대용량, git 제외). 샘플 엑셀로 엔진 검증.
- `scripts/Pull-DB.ps1` — 이식 원본(비상용으로 유지).
- `docs/배포체크리스트.md` — 배포 절차.

## 빌드 / 테스트

```
cd src
dotnet build SmileStore.slnx
# 테스트는 VSTest testhost 대신 muxer로 직접 실행
dotnet exec SmileStore.Tests/bin/Debug/net10.0-windows/SmileStore.Tests.dll
```
배포본: `build/publish.ps1` → `publish/스마일상회.exe`(self-contained 단일 exe).

## 개발 PC 빌드 우회 (중요)

이 개발 PC는 Windows 10 20H2로 CET를 완전 지원하지 않아, .NET 10 SDK의 네이티브 컴파일러
호스트(csc.exe 등)가 실행 즉시 "Your Windows doesn't fully support CET" 오류로 죽는다.
- `build/cschost/cschost.exe`(Framework csc로 빌드한 래퍼)가 컴파일러 호출을 `dotnet exec csc.dll`로 넘긴다.
- `src/Directory.Build.targets`가 래퍼를 쓰도록 설정, `src/Directory.Build.props`의 `CETCompat=false`로 산출물 exe도 실행 가능.
- 빌드 꼬이면 `dotnet build-server shutdown` + `-nodeReuse:false`.
- 시스템 SDK 바이너리는 수정하지 않는다(전역 영향·권한). 배포 대상 사무 PC는 Windows 11이라 무관.

## 데이터 출처 (일정산)

- 판매박사 전표 = 메인 PC 판매박사 **DB**(Firebird 2.5, Dialect=1, CP949)를 **서버 접속으로 바로 읽음**(2026-12-15, 아래 "판매박사 접속"). 비상·개발용 파일 읽기엔 Firebird 2.5 Embedded 필요 → `lib\firebird-2.5.9-x86\`(판매박사 설치본에서 복사한 32비트 일체, git 포함)이 빌드·배포 때 exe 옆에 자동 복사됨. 그래서 App은 **32비트(win-x86)** 빌드.
- 세븐 입고/반품 = 코리아세븐 **파트너포탈** 자동 다운로드(헤드리스 Edge). 넥사크로 화면이라 컴포넌트 이름으로 조작:
  직납 입고 내역 조정(PPOD0140) › 첫 번째 [조회] 탭, 입고일 = 그달 1일 ~ 정산일(오늘, 그달 말일 넘지 않음).
  엑셀 모양은 기존 세븐 엑셀(`analysis.txt` 4.3)과 같음. 화면 구조는 `analysis.txt` 4.6. 이 화면엔 저장·수정 버튼이 있으니 자료 받기는 조회·엑셀 받기만 하고 화면 버튼은 누르지 않는다.
- 세븐 포탈 입고 입력(2026-12-11, `requirement.txt` 5.8 · API는 `analysis.txt` 4.7): 포탈 데이터를 **바꾸는 유일한 기능**.
  [입고 및 조정] 탭 조회·저장 API(`retrieveTab2List`/`saveTab2`)를 직접 부른다. 대상은 "세븐 입고 이력 미존재" 중 **입고만**(반품 제외),
  판매박사 품목 수량을 **바코드**(itemBarc)로 포탈 행과 짝지음. 바코드는 판매박사 상품의 **품목코드(JAEPUMCODE)**에서 읽음(2026-12-12, 사용자가 메인 PC 판매박사에 입력, 프로그램 DB에 따로 저장하지 않음). 미리 보기 → 사용자 확인 후에만 저장, 일괄 자동 저장 금지,
  포탈에 이미 입고·조정이 있으면 넣지 않음(반품만 있으면 경고만 하고 넣음, 넣은 뒤 반품수량이 바뀌면 알림. 반품은 매입구분으로 따로 잡히는 별개 기록, 2026-12-13). 화면은 일정산 상세 창 [포탈에 입고 넣기](2026-12-13), 개발 모드에서도 저장함(2026-12-13 사용자 결정, 경고 표시). 참고 코드 `document/파트너포탈/API/`(Ssv.cs·PortalClient.cs)는 고칠 점이 있음(4.7).
- 발주서 재고 채우기(2026-12-11, `requirement.txt` 8.6 · API는 `analysis.txt` 4.8): 직납 재고 현황(PPOD0130) **조회만**. 기말재고를 바코드 → 포탈 상품코드로 짝지어 넣음, 직접 적은 재고는 덮어쓰지 않음.
  기존 직납 매입 매출 조회(PPOD0125) › 점포별 탭은 입고일자 열이 없어 사용 중단(`analysis.txt` 4.6).
- 월정산 1단계(2026-12-11, `analysis.txt` 4.9): 직납 마감 내역(PPOD0160) **조회만** 해서 월정산 수행 화면에 보여 줌. 정산 계산은 업무 정의 후.
- 판매박사 전표 넣기(2026-12-13, `requirement.txt` 8.7 · 구조는 `analysis.txt` 5.7): 발주서 출고·반품 → 판매박사 판매 전표. 판매박사 DB를 **고치는 유일한 기능**이 될 예정.
  2단계 넣기(2026-12-13 사용자 결정) : **서버 접속 중(비상 아님) + 설정 '전표 넣기' 켜짐일 때만** `PanSlipWriter`로 넣음(다시 읽어 미리 보기와 같을 때만 한 트랜잭션, 넣은 전표 `pan_slip_insert`·시도 `pan_slip_attempt`, 미리 보기 창 [전송 이력 보기]. 넣기 전 백업은 2026-12-13에 뺌 : 너무 큼). 지우기는 판매박사에서 직접(2026-12-13), 지운 매장은 다시 넣을 수 있음(두 번 넣기 판단은 판매박사 DB 실제 전표로).
  지금은 메인 PC에 만든 **시험용 복사본**을 서버 DB 경로로 두고 검증 중. 실제 DB에 넣는 것은 사용자가 판매박사 화면으로 확인한 뒤.
- 세븐 매장 주소 넣기(2026-12-16, `requirement.txt` 8.2 · `analysis.txt` 7.2): 판매박사 DB를 고치는 **두 번째** 기능(거래처 주소1·2만).
  일괄 작업 `스마일상회.exe --store-address [--apply]`(`Batch/StoreAddressCommand`)과 화면 관리 › 매장 주소(`Views/StoreAddressView`, 자동으로 안 되는 매장은 [직접 고치기], 2026-12-16). 세븐 홈페이지 지점찾기 주소를
  이름으로 짝지어 넣음. 넣기 조건은 전표 넣기와 같음, 원래 주소는 `pan_addr_update`. 주소는 `PanStore.Address`로 읽음.
- 통계(2026-12-16, `requirement.txt` 10 · `plan.txt` 7): 왼쪽 메뉴 "통계" 묶음, 종합 대시보드(최근 24개월)·매장 순위(전체 기간 매장×달, 주요 매장 년·월별 추이)·매장 흐름(해마다 새로 시작·거래 멈춤, 매장 순위와 같은 자료)·기사·코스(최근 12주 전표 기사·요일, 프로그램 코스 순서 노선도). 판매박사 판매 전표 **읽기만**(`SalesStatsReader`),
  화면은 WebView2 + `SmileStore.App/Stats/web/*.html`(틀 `Views/StatsWebView.cs`)(Tabler 디자인·ECharts 그래프·지도 exe에 넣음, 인터넷 안 씀). 지역은 거래처 주소1·2에서 시·도/시·군·구(`RegionKey`).
- 자동이 안 될 때만 "넣는곳 엑셀" 대체(plan 3.3). 엑셀 직접 넣기를 기본 경로로 만들지 않는다.
  2026-12-06 사용자 요청으로 일정산 화면의 "자동으로 안 될 때 · 자료 직접 넣기" 링크는 없앰(읽기 코드는 남김). 오류 안내에 엑셀 직접 넣기를 권하지 않는다.
- 판매박사 접속(2026-12-15 변경, `requirement.txt` 5.3 · `plan.txt` 3.2·11단계): **서버 접속이 기본**. 모든 화면은 작업 시작 때 `PanmaeGate.AcquireAsync`로
  판매박사 Firebird 서버(Tailscale 주소, `PanmaeDbOptions.Server`, 관리 코드 클라이언트라 fbclient 불필요)에 짧게 접속해 보고 읽는다. 읽기 전용 원칙은 같음.
  접속하지 못하면 **비상 창**에서 묻는다 : [메인 PC에서 가져오기](`DbPullForm`, 예전 가져오기) / [이 PC 자료로 계속] / [그만두기]. 묻지 않고 비상으로 넘어가지 않음, 비상은 그 작업 동안만.
  비상(`PanmaeDbOptions.Emergency`)일 때 포탈 입고 넣기·판매박사 전표 넣기는 막음(`PanmaeNeed.Write`), 일정산은 결과에 비상 표시(`close_run.panmae_emergency`).
  창을 열 때 조용히 읽는 곳(상세 창 바코드, 품목 이름)은 `CreateDefaultOptions`(비상 창 없음). 예전 "일정산 때마다 무조건 가져오기"·"못 가져오면 이 PC DB로 정산" 옵션은 없앰.
  운영 전환 조건(실제 판매박사 서버 방식·3050 접속·Firebird 실행 중 가져오기 차단 확인)은 `plan.txt` 11-3에서 현장 확인.
- 개발 모드(appsettings.json `Environment=Development`)는 db 폴더 파일을 쓴다(메인 PC 연결·가져오기 없음). 설정의 "시험 서버 접속"(개발 모드에서만 보임, 키 `panmae_conn_mode`)을 켜면 시험 서버에 접속.

## 규칙

- 사용자는 컴퓨터 활용 능력이 높지 않은 사무원 1명. UI는 단순·큰 글씨·쉬운 한글, 오류가 나도 죽지 않게(작업 단위 예외 처리 + 쉬운 안내 + logs 기록).
- 비밀번호·개인정보·실거래 데이터는 문서·소스·git에 남기지 않는다.
- 커밋/푸시는 사용자가 요청할 때만.
- 한글은 소스 문자열에 직접 쓰고, Windows 경로는 슬래시가 아닌 역슬래시 주의(셸은 bash지만 Windows 환경).
