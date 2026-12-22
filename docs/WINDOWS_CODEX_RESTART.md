# Windows Codex 인계 — 감상 흐름 재설계

2026-12-21 KST · 검토 대상 main c55a93668392ec10d1126de3a26c0a6d1a06fbe5. 제품 변경 전 정적 검토와 설계안이다. 최신 HEAD가 다르면 그 사이 코드와 계약부터 대조한다. 이전 대화 불필요. 첫 작업은 W0만.

## 판단과 근거

- **유지**: C#/.NET 10 WPF + SQLite, Core 정책과 App의 조정자, SkiaSharp, 개발용 LibVLCSharp. 목표는 Windows x64뿐이다. WPF 창 소유권·IME·전역 키·트레이·영상 표면과 SQLite 삭제 복구가 이미 연결돼 있다. WinUI 3는 창과 미디어 호스팅 재검증, 웹 셸은 네이티브 연동과 프로세스 통신이 늘어난다. 어느 쪽도 동봉 바이너리 증거 문제를 해결하지 않는다. 전환을 뒷받침할 현 구조로 해결할 수 없는 플랫폼 제약이나 성능 측정값이 현재 없다.
- **바꿀 경계**: MainWindow.xaml과 .cs:90–110은 선택 없는 랜덤 진입과 수동 ID만 구분한다. Viewing/ViewingWindow.xaml.cs:64–83,209는 감상 창에서 다시 분류를 읽어 별도 시작한다. 목록의 단일 SelectedCategory와 랜덤 다중 선택은 다른 상태다. 창·엔진을 교체하지 말고 시작 요청 전달과 명령 배치를 바꾼다. 기존 ShowDialog 동안의 스캔 배타권을 보존한다.
- **측정 후 판단**: App/Data/LibraryDatabase.Sessions.cs:GetSessionSnapshot은 gate 안에서 모든 분류별 소스·파일을 각각 읽고 전체 이력 MAX를 집계한다. Sessions/SessionCoordinator.cs:154–187과 ViewModels/LibraryBrowserViewModel.cs의 단일 분류 조회에서도 호출한다. Core/SessionPolicy.cs의 항목별 Sources.Any, 목록 필터 재계산도 별도 측정. 목록 가상화만으로 DB 읽기가 줄지는 않는다. 병목으로 확정하지 않는다.
- **정리 후보**: MainWindow.xaml.cs:20–87의 단독 만화 창 실행은 임시 로그에 예외 전문을 남기고 사용자에게 그대로 표시한다. 장애 증거를 보존한 뒤 진단 전용으로 축소하고 일반 오류 문구와 분리할 것. 공유 ComicViewerWindow 콘텐츠나 검증 창 자체를 삭제하지 않는다.
- **문서 충돌**: REQUIREMENTS R11/12는 초기 미확정 표현, R15는 네트워크 미검증 표현이 남았다. 실제 결정은 DECISIONS D13 이후 및 SHORTCUTS_AND_TRAY, 실제 검증 범위는 T15/16/18A 문서와 코드에서 확인. 모의/CI 통과를 실 NAS 성공으로 바꾸지 않는다. TASKS 하단의 과거 “현재” 지시는 새 작업 큐가 아니다.

## W0 · Windows 기준선 (Astra, 최우선)

최신 main을 별도 작업 트리에서 확인한다. 기존 변경이 있으면 덮어쓰지 않는다. 실제 사용 계정의 DB와 미디어 대신 격리된 Windows x64 테스트 계정/VM, 복제 가능한 샘플만 사용한다. 설치 경로를 바꿔도 %LOCALAPPDATA% 동명 데이터는 공유된다. 코드·락 파일·버전·배포물 변경 금지.

저장소 루트에서 PowerShell 7로 실행. 각 실패 시 중단하고 명령/오류/환경을 보고한다. global.json은 현재 10.0.401 rollForward disable. 미설치 시 해당 SDK를 준비하고 검증 재개, 임의 하향·롤포워드 금지. 테스트는 실행 프로젝트다.

~~~powershell
$ErrorActionPreference = 'Stop'
git status -sb
git remote -v
git log -1 --oneline
dotnet --list-sdks
function RunDotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet 실패: $args" }
}
$expected = (Get-Content global.json -Raw | ConvertFrom-Json).sdk.version
if ((dotnet --version) -ne $expected) { throw "SDK 확인: $expected" }
RunDotnet --info
RunDotnet restore RandomMultimediaManager.sln
RunDotnet build RandomMultimediaManager.sln -c Release --no-restore
foreach ($s in 'Scanner','Video','Subtitle','Viewing') {
    $p = "tests/RandomMultimediaManager.$s.Tests"
    RunDotnet restore $p
    RunDotnet build $p -c Release --no-restore
}
foreach ($s in 'Core','Data','Comic','Video','Subtitle','Viewing') {
    RunDotnet run --project "tests/RandomMultimediaManager.$s.Tests" -c Release --no-build
}
foreach ($case in 'basic','state','cancel','access','reparse','case','unc','t18a5','lifecycle','t18a6') {
    RunDotnet run --project tests/RandomMultimediaManager.Scanner.Tests -c Release --no-build -- $case
}
RunDotnet run --project src/RandomMultimediaManager.App -c Release --no-build
~~~

CI 대조: .github/workflows/t18a6-integration.yml 및 각 suite workflow. skip·권한 부족·오디오 장치 없음은 통과와 분리한다. 앱은 메인 X가 트레이이므로 명시적 종료 후 프로세스 소멸까지 본다.

1. 기존 화면을 빈 DB, 분류/스캔 후, 혼합 감상, 전체화면, 오류 복구 순으로 캡처. 개인 경로/실제 콘텐츠 제거. 분류 선택부터 첫 표시까지 조작 수와 시간 기록.
2. 샘플 ZIP/CBZ 한·두 쪽/스크롤·확대·이어보기, MP4와 AVI/AC3 소리·탐색·SRT/SMI 한글·음소거 복원 확인. 이전 CBZ 잠금 간헐 실패는 동일 입력 반복 및 닫은 직후 이름 변경으로 확인. AVI 무음은 동일 파일/장치에서 외부 음소거 도구 켬·끔, 앱 mute, OS 믹서, 트랙을 구분. 원인 추정으로 코덱 교체 금지.
3. 즐겨찾기/이번만 제외/영구 제외, 이전·다음·수동 열기, 종료 후 이력·위치 확인. 같은 파일 다른 분류 독립, 7일/0일·후보 소진, 저장 실패 재시도 중복 없음. 삭제는 폐기 가능한 로컬 사본만. 네트워크는 테스트 공유에서만 연결 해제·재연결·매핑 변경 격리 확인. 휴지통 불명 시 자동 영구 삭제 금지.
4. Ctrl+Shift+H 숨김·음소거 및 복원, Ctrl+Shift+Q 정상 종료, 키 충돌·트레이 부재 시 표시 유지, 모달·스캔 중 종료 확인. 같은 계정 2회 실행은 빈 테스트 DB에서만 관찰(등록 충돌/동시 접근 가능성, 삭제 조작 금지). 재현 전 단일 실행 강제 금지.
5. 완료: SHA/Windows 빌드/SDK/GPU·오디오/명령별 결과/재현 단계/미검증 사유/수정 우선순위와 전후 비교 기준을 남긴다. 실장비 제약은 별도 대기로 표시. CURRENT_STATE와 TASKS 상단만 갱신하고 W1 착수 가능 여부를 보고한다.

## UI 전면 개편 설계안

[UI-preview.html](UI-preview.html)을 로컬 브라우저로 연다. 서버·설치·외부 리소스가 없다. 예시 파일로 분류명 클릭과 체크 구분 → 혼합 랜덤 → 다음 파일 → 복귀를 비교한다. 미디어는 도형이며 설정·삭제·재생 조작 등은 설명용이다. 샘플 선택값과 필터, 모의 이력은 제품 정책이 아니다. HTML을 앱에 내장하지 않는다.

- **메인**: 좌측 분류 목록에서 이름은 목록 탐색, 체크는 랜덤 대상. 중앙은 현재 분류의 검색·필터·가상화된 파일 표, 선택 상세와 탐색기/수동 열기는 별도 동작. 하단에 선택 분류 수와 유일한 강조 버튼 ‘랜덤 감상’. 목록 필터가 랜덤에 영향 없음을 명시. 0개면 비활성, 첫 사용은 분류 추가 → 폴더 등록 → 스캔 안내. 검색 결과 없음/스캔 중/연결 불가/최근 감상으로 후보 없음은 원인 확인 가능한 범위에서 구분하고 제외 기간을 자동 완화하지 않는다.
- **관리**: 기존 편집기는 분류 관리로, 검증 도구는 보조 메뉴로. 감상 설정은 감상 전과 도중 모두 접근. 복구 미해결 시에는 메뉴 안에만 두지 않고 상단 안내와 복구 명령을 노출. 폴더 연결 끊김을 파일 삭제처럼 보이지 않게 한다.
- **감상**: 밝은 라이브러리에서 어두운 중성 배경으로 이동. 파일명·즐겨찾기·이번 감상 기록 제외와 분리된 삭제 확인, 하단에 파일 이전/다음과 매체별 페이지 또는 재생 조작. 영구 랜덤 제외는 별도 명령, 적용 상태 명시. 세션 중 분류 재선택과 수동 열기 유지. 준비 취소/저장 재시도·복귀를 해당 상태에서 즉시 노출. 네이티브 영상 영역 위에 일반 WPF 요소를 겹치는 방식에 의존하지 않는다.
- **표현**: WPF 기본 창 테두리와 시스템 글꼴, 본문 14 DIP, 행 36–40, 간격 4/8/16/24, 강조색 #07665A 한 곳, 얇은 구분선. 반복 카드·마케팅 문구·장식 그라데이션 대신 파일명과 조작에 집중. 명령에는 한글 이름·키보드 포커스·AutomationProperties.Name 제공. 고대비에서는 시스템 색 우선. 긴 경로 전체 확인 수단 유지. 창 최소 크기/1366×768/대화면, 100·125·150·200%에서 잘림과 한국어 IME, 키 반복·모달 충돌 확인. 좁으면 부차 명령만 더 보기로 이동.
- **참고**: [Impeccable 원문](https://github.com/pbakaus/impeccable/blob/main/skill/SKILL.src.md)의 작업 화면 절제와 실제 크기 검토, [WPF Gallery](https://github.com/microsoft/WPF-Samples)의 네이티브 컨트롤 예, [Windows 명령 모음](https://learn.microsoft.com/windows/apps/develop/ui/controls/command-bar)의 우선순위 원칙만 적용. 외부 스킬 실행·코드 복사·WinUI 패키지 추가는 필요 없다.

## W0 이후 작업 계약 (각 행 독립 PR)

|순서 / 담당 / 선행|범위와 완료 판정|건드리지 않을 것|
|---|---|---|
|B1 Astra 분류 → 좁은 수정은 Sol / W0|재현된 데이터 손상·숨김 노출·잠금·무음 순으로 개별 재현 테스트 → 원인 최소 수정 → 같은 환경 재검증. 중대 결함은 W1 전 해결. 재현 실패 시 로그와 조건만 남김|추측성 정책 변경, 일괄 엔진 교체|
|W1 Astra / W0 및 차단 결함 해소|MainWindow → ViewingWindow로 수동 ID 또는 선택 분류 ID 사본 중 하나만 전달. Loaded 설정 성공 후 활성 분류 재검증, 한 번만 기존 StartRandomAsync 호출. 중복 클릭·숨김·종료·스캔 대기·무효 선택·실패 시 중복 Pending/자동 재시작 없음. 수동 열기 회귀 포함|DB, 랜덤 가중치·이력, 모달 수명|
|W2 Sol / W1 계약 고정|메인·분류 편집·목록·공통 리소스. 빈 상태와 선택/체크 구분, 혼합 한 번 시작, 상세·필터·소스 관리·복구 접근 및 키보드 검증|감상 조정자, 스캔 방식, 새 설정 저장|
|W3 Astra / W1, W2 공통 스타일 확정|감상 창·설정·오류 상태 배치. 보조 창 소유권과 숨김/복원, 전체화면, 저장 실패·삭제 복구 검증. 이후 만화/영상별 도구 배치만 각각 Sol 가능|코덱·자막 판정, 키 매핑, 삭제/기록 의미|
|P1 Astra / W0와 별도 환경에서 병렬|합성 1천/1만/10만 항목에서 조회·필터·다음 준비를 DB/후보 계산/실파일 열기로 나누어 동일 환경 30회 중앙값·p95·메모리 기록. 병목일 때만 분류 제한 조회나 소스 인덱싱을 별도 제안. 기존 후보 집합·제외·격리 동등성 확인|스키마 변경, 임의 샘플링, 벤치마크용 제품 코드|
|W4 Astra / 변경 통합 후|W0 전후 비교, 전체 CI 및 T11–18A 시나리오, 실 NAS·매핑/RaiDrive·직접 UNC 결과 각각 기록. 아래 클린 검증 재실행. 실패/미검증 구분|Release/tag, 증거 없는 완료 선언|

## 배포는 독립 경로

10월 14일 VideoLAN 문의는 12월 21일 사용자 기준 무회신이다. 거절로 간주하거나 재발송하지 않는다. 자체 MIT와 번들 조건은 별도다. [잔여 증거](../packaging/release-readiness/README.md)에서 공급자별 정확한 소스/패치/빌드, 지원 파일·Desktop/Skia 고지, 교체 가능성 등 미해결 항목만 갱신한다. PR #34 해시 문제 재조사 불필요.

- **D-검증 / W0와 병렬**: 깨끗한 동일 SHA에서 .github/workflows/t18-packaging.yml 순서로 검토 ZIP·source sidecar와 검증 결과를 새로 만든다. SDK·runtime 고정값 변경은 별도 검토. [T18 검증 절차](T18_DISTRIBUTION_VALIDATION.md)와 TASKS의 클린 PC 항목을 사용하되 옛 artifact·해시를 새 산출물에 대입하지 않는다. 생성 PC와 별도로 SDK·VLC 미설치 Windows x64에서 ZIP 해시, 시작·감상·종료·재시작, 로그와 누락 DLL을 기록. 사내/개인 검증 한정.
- **D-대안 / Astra 검토 제안**: 현재 번들을 개발 기준으로 유지하면서 사용자 설치 x64 libVLC 연결안을 먼저 비교한다. 제품 전환 전 별도 실험에서 네이티브 파일 미동봉 확인, 신뢰할 설치 위치·버전·플러그인 탐색, 미설치·버전 불일치 시 안내, 자막·오디오·숨김/해제와 깨끗한 PC 재현성 평가. 설치 부담이 늘고 나머지 의존성 검토는 남는다. 엔진 교체는 이 경로가 실패했을 때 비용 비교 후 결정. 새 빌드 방식 채택·공개 배포는 별도 결정이다. RTX VSR은 보류.
