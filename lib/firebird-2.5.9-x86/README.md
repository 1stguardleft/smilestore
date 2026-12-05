# Firebird 2.5.9 Embedded (32비트, x86)

판매박사 DB(Firebird 2.5, Dialect 1, CP949)를 읽기 위한 Firebird Embedded 일체.
빌드하면 `SmileStore.App` 출력 폴더(exe 옆)에 폴더 구조 그대로 복사되고, `build\publish.ps1` 배포본에도 함께 들어간다
(`SmileStore.App.csproj`의 `FbEmbedDir` 항목). 이 폴더에 `fbembed.dll`이 없으면 빌드 경고가 난다.

## 출처

판매박사 Ace 설치 폴더(`C:\한국데이터베이스\판매박사_Ace`)에 들어 있는 Firebird 파일을 그대로 복사했다 (2026-12-05).

- 버전 : WI-V2.5.9.27139 (Firebird 2.5 마지막 릴리스), 32비트
- 판매박사가 실제로 DB를 열 때 쓰는 파일과 같으므로 호환 걱정이 없다.
- 그래서 이 프로그램도 32비트(win-x86)로 빌드한다. 64비트 프로그램은 32비트 dll을 불러올 수 없다.
- 제외한 것 : Firebird 설치 파일(`Firebird_25_Win32.exe`, `Firebird_25_Win64.exe`), `udf\`, 판매박사 자체 파일

## 파일 목록

```
fbembed.dll                  Embedded 엔진
firebird.msg  firebird.conf  메시지·설정(판매박사 것 그대로, 모두 기본값)
ib_util.dll
icudt30.dll  icuin30.dll  icuuc30.dll           문자셋(ICU)
msvcp80.dll  msvcr80.dll  Microsoft.VC80.CRT.manifest   VC++ 2005 런타임
intl\fbintl.dll  intl\fbintl.conf               한글(CP949) 문자셋에 필요
IDPLicense.txt  IPLicense.txt                   라이선스(재배포 시 함께 둠)
```

## 라이선스

Firebird는 IPL(InterBase Public License)·IDPL(Initial Developer's Public License)로 배포되며 재배포가 허용된다.
라이선스 파일을 이 폴더와 배포본에 함께 둔다.
