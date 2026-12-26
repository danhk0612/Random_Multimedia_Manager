# 아키텍처

## 현재 구현

- Windows x64에서 C# / .NET 10 / WPF를 사용한다. `RandomMultimediaManager.App`은 관리 창, `RandomMultimediaManager.Player`는 감상 창으로 시작한다.
- 두 WinExe는 같은 App 어셈블리, DB, 세션 조정자와 네이티브 런타임을 사용한다. Player는 별도 STA 진입점에서 App의 시작 모드를 지정한다. 게시할 때 Player 프로젝트가 두 실행 파일과 공용 의존성을 한 디렉터리에 모은다.
- RandomMultimediaManager.sln: 솔루션 진입점.
- T03: App/Data의 SQLite 직접 접근과 v1 초기화, Core 공통 모델 및 Core.Tests/Data.Tests가 있다. T06은 Core 순수 후보/세션 정책과 App/Sessions 조정자를 구현한다.
- T08: App/Media/Comic에 T07 `ComicArchive`를 사용하는 준비/활성 분리, 제한 페이지 캐시, SkiaSharp 렌더링과 WPF 만화 뷰어가 있다. T11 ViewingWindow가 기존 표시 콘텐츠와 준비 객체를 연결하고 진행을 저장한다.
- T09: App/Video에 LibVLC 영상 준비/활성/해제와 별도 WPF 검증 창이 있다. 승인된 계약과 검증 결과는 docs/VIDEO_ENGINE_VALIDATION.md를 따른다. T11 ViewingMedia 어댑터가 T06 조정자와 공통 화면을 연결하며 고정 영상 패널의 HWND를 준비부터 해제까지 유지한다.
- T15: AppLifecycle/TrayIcon이 메인 X 숨김·복원·일반 정상 종료를 조정한다. 감상 X는 기존 Leave다. 저장/삭제/해제 오류 시 종료를 차단하며 T16은 이 경계에 모든 창 숨김·앱 음소거·전역 키를 연결한다.
- T17: MainWindow에 분류별 라이브러리 진입과 ViewingWindow에서 여는 동일 브라우저 모달이 있다. 기존 snapshot/progress 데이터를 검색·필터·정보 표시하며, 선택된 항목은 기존 ViewingWindow Run/Navigate를 통해 수동 세션에 넣는다.

T02 계약에 사용자 승인된 VisitCommit 검증값을 보완하고 T03에서 net10.0 Core와 Core.Tests/Data.Tests를 추가했다. App→Core 단방향이며 SQLite/Windows/엔진 의존성은 App 내부에 둔다. 빈 Infrastructure나 역할별 인터페이스는 만들지 않는다.

## 유지할 기술 방향

| 영역 | 방향 | 도입 시점 |
|---|---|---|
| UI | WPF; 필요 화면부터 View/ViewModel 분리 | 각 UI Task |
| 데이터 | SQLite + Microsoft.Data.Sqlite 직접 SQL; user_version 순차 migration | T03 |
| 만화 | .NET ZIP, SkiaSharp 계열 | T07/T08 |
| 영상 | LibVLCSharp/libVLC | T09 |
| VSR | NVIDIA RTX Video SDK 가능성 검증 | T19 |

.NET 세대는 새 기반에 .NET 10을 선택했다. 패치 버전과 외부 패키지 버전은 도입 시 공식 지원/호환성을 확인하고 고정한다. 처음부터 DI, ORM, 별도 로깅 프레임워크, 범용 저장소 인터페이스, VSR 프레임 파이프라인을 만들지 않는다.

## 구현 시 책임 경계

아래는 역할 설계이며 지금 모두 클래스로 만들라는 지시가 아니다.

| 역할 | 소유하는 책임 | 직접 수행하지 않는 일 |
|---|---|---|
| UI/ViewModel | 분류 선택, 사용자 명령, 표시 | SQL·실제 파일 삭제·기록 확정 정책 |
| 감상 세션 조정 | 현재 항목, Pending, 이전/다음, 열기 성공/실패와 전환 | 영상 디코딩 |
| 랜덤/기록 정책 | 후보 필터, 기간 판정, 1회 기록 억제 | 창 표시·엔진 API |
| 데이터 접근 | SQLite 저장과 트랜잭션 | 삭제 성공 추정 |
| 파일/스캔 | 실제 존재 확인·스캔·삭제 결과 | 임의 감상 기록 생성 |
| 만화/영상 구현 | 리소스 열기·조작·해제, 결과 전달 | 각각 별도 랜덤/기록 정책 구현 |
| Windows 생명주기 | 트레이·키 등록·창/음소거 상태 조정 | 미확정 종료/복원 정책 선택 |

공통 명령 → 대상 숨김·음소거 준비 → 기존 방문의 진행/기록 저장 → 대상 활성화와 새 Pending 순서다. 준비/저장 실패 시 현재 방문과 cursor를 유지한다. 직렬 명령 처리와 세션/작업/방문 토큰으로 중복과 늦은 완료를 차단한다.
실제 파일 삭제와 SQLite는 하나의 원자적 작업이 아니다. T12는 durable 삭제 저널과 DB의 AppliedDeletion 멱등 표식으로 복구한다. 성공 불명은 격리하고 기록을 보존한다. 상세 상태표·스키마·메서드 계약은 docs/DATA_AND_RANDOM_POLICY.md가 단일 기준이다.

## 데이터 설계 경계

Category/Source, MediaItem의 즐겨찾기·제외·존재 상태, ViewHistory, PlaybackProgress, 현재 세션 순서를 분리한다.
T02 확정 계약은 docs/DATA_AND_RANDOM_POLICY.md에 있다. (CategoryId, PathKey) 유일성, 기본 7×24시간과 정확한 경계 허용, 방문별 Pending, 동일 경로 삭제의 모든 분류 정리가 기준이다. 저장 재시도 검증값은 VisitCommit에 분리하고 기록/진행/설정은 %LOCALAPPDATA%/RandomMultimediaManager/library.db에 저장한다. 세션/Seen/Pending은 메모리만이며 복원하지 않는다. 후순위 필드는 만들지 않는다.

## 미디어와 비동기

- T07 압축 열기와 T08 이미지 디코딩을 분리한다. 압축 `Opened`는 Ready가 아니며 복원 대상 시작 페이지가 실제 디코딩된 뒤에만 만화 준비가 성공한다.
- T08은 현재 페이지 기준 앞 1/뒤 2 페이지를 비동기 프리로드하고 디코딩 이미지 LRU 캐시를 256 MiB로 제한한다. 파일 전환/닫기 시 준비 작업을 취소하고 캐시 이미지·페이지 스트림·압축 소유권을 해제한다.
- T08 WPF 화면은 SkiaSharp 코어에서 오프스크린 BGRA 프레임을 고품질 샘플링으로 그린 뒤 WPF `BitmapSource`로 표시한다. 별도 SkiaSharp.Views.WPF/OpenTK 호환 계층은 사용하지 않는다.
- 파일 전환 시 이전 비동기 결과가 새 화면에 반영되지 않도록 준비 generation/취소와 소유권을 사용한다.
- LibVLC 리소스 수명은 영상 구현 내부에 둔다. 공통 상태에는 필요한 명령과 결과만 노출한다.
- WPF 영상 출력·전체화면·컨트롤 중첩·음소거·해제 후 파일 삭제 가능성은 T09 결과를 따른다.
- VSR 미지원/실패 시 일반 재생이 가능해야 한다. VSR용 렌더러 분리는 검증 결과 없이 선행 구현하지 않는다.

## 설치와 GitHub 업데이트

- `App/Updates/ProductRelease.cs`의 태그·저장소·파일명과 버전 비교를 앱과 설치기가 공유한다. `GitHubUpdates`가 공개 Releases API의 최근 100건 중 현재보다 높은 정상 버전과 숫자형 preview를 찾는다. 같은 버전은 정식판을 우선하며 draft는 제외한다. 자산은 정해진 GitHub HTTPS 주소·크기·SHA-256으로 제한한다. 받은 뒤와 실행 직전에 확인한다.
- 설정은 DB 폴더의 `updates-on-start.txt`에 저장한다. `MainWindow.Updates`가 관리 창의 표시 상태·감상·작업·종료와 확인 작업의 수명을 연결한다. 늦은 응답은 무시한다. 실행한 설치기는 독립 프로세스다. 관리 앱이 먼저 종료되면 다음 확인 때 전용 임시 폴더에서 이름·해시·잠금을 확인한 잔여 파일만 회수한다.
- `scripts/Build-WindowsSetup.ps1`은 고정 SDK의 Roslyn과 Windows .NET Framework 4.8 참조로 설치 EXE를 만든다. 앱·플레이어·Core의 소스, 잠금 파일, 문서, 버전별 다운로드 명세를 포함한다. 설치기는 동의 후 SDK ZIP의 SHA-512와 NuGet 패키지 15개의 SHA-256·길이를 검증한다. 캐시 재사용 시에도 검증한다.
- 공식 SDK를 임시 경로에 풀고 검증한 로컬 패키지로 잠금 복원 후 Player를 win-x64 self-contained로 게시한다. 설치 폴더는 `%LOCALAPPDATA%\Programs\RandomMultimediaManager`이고 DB 폴더와 분리한다. 교체 직전에 같은 사용자·세션의 실행 요청 파이프를 선점한다. 기존 앱이 점유 중이면 사용자 종료 후 재시도한다. 교체 실패 시 이전 폴더를 돌려놓고, 이전 폴더의 내용이 바뀌었다면 보존한다.
- 설치기 검사는 `scripts/Verify-WindowsSetup.ps1`에서 실제 EXE를 참조해 임시 경로와 합성 데이터만 사용한다. Windows CI는 설치 직후 관리 창의 실제 실행·정상 종료도 확인한다. 공개하려면 main의 버전과 일치하는 주석 태그, 설치 검사, 자산 해시 재확인이 필요하다.

## 개발·검증 환경

Windows x64와 .NET 10 SDK에서 솔루션 빌드 및 앱 실행을 검증한다. 공개 배포는 자체 설치 EXE, 내부 검토는 별도의 의존성 포함 ZIP을 사용한다. 실제 지원할 Windows 버전은 T18에서 확정하며, 기존 Windows 10/11 가정만으로 모든 에디션 지원을 보장하지 않는다.

- [Microsoft .NET Windows 설치 및 지원표](https://learn.microsoft.com/en-us/dotnet/core/install/windows)
- [Microsoft WPF 개요](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)

Windows 지원표와 [설치 환경 요구사항](https://learn.microsoft.com/en-us/dotnet/framework/get-started/system-requirements)을 2026-12-27에 다시 확인했다.

## T11 공통 감상 호스트

`App/Viewing`는 T06 정책을 사용한다. 감상 창은 소유자 없는 최상위 창으로 열고 `Closed`가 발생해야 스캔 잠금을 해제한다. 관리 창의 숨김·최소화는 감상을 중지하지 않는다. 진행 중 스캔 완료 후 진입하며 감상 중 메인 스캔/편집을 차단하여 최종 방문 저장 이후에 스캔을 반영한다. Dispatcher의 Busy admission은 checkpoint와 탐색을 직렬화하며 진행 중 만화 페이지 작업을 최종 캡처 전에 기다린다. 저장 실패는 기존 FrozenCommit/재시도/rollback 복귀 API를 사용한다. 수동 검증 대기 및 실제 검증 근거는 CURRENT_STATE와 docs/T11_VIEWING_VALIDATION.md를 따른다.


## T14 Windows 생명주기 계약

T14 상세 기준은 docs/SHORTCUTS_AND_TRAY.md다. 앱 수준 생명주기는 Visible/Hidden/Closing/ExitBlocked/Exited 의미를 가지며 감상 세션의 Opening/Active/SaveFailed 및 T12 삭제 상태를 덮어쓰지 않는다.

Quick Hide는 모든 앱 창을 숨기고 활성 영상에 앱 mute를 적용하지만 pause하거나 감상 기록을 확정하지 않는다. 복원 시 앱이 Hide 때문에 바꾼 mute와 창 표시 상태만 되돌리며 외부 프로그램의 음소거 상태를 추정 복원하지 않는다.

T16 빠른 정상 종료는 표시 숨김+앱 mute → 신규 명령 차단 → 준비 취소/진행 중 작업 경계 대기 → 기존 Pending의 정상 Leave 저장 → 미디어 해제 → DB/전역 키/트레이 정리 → WPF 종료 순서다. SaveFailed/CommitUnknown/해제 실패는 강제 종료하지 않고 ExitBlocked로 남겨 트레이 복원 후 기존 복구 UI를 사용한다.

T12와의 병렬 경계는 삭제 계약을 변경하지 않는다. T12 통합 경계 대조를 완료했다. docs/SHORTCUTS_AND_TRAY.md §6의 현재 Pending 격리·삭제 명령 대기·Succeeded 정리·해제 소유권 규칙을 따라 T15부터 진행한다.

## T15 구현 연결

`ViewingWindow.RequestCloseAsync`는 UI 명령과 SessionCoordinator 실행 작업을 기다린 뒤 Leave 결과와 해제 오류를 확인한다. AppLifecycle은 스캔/삭제 복구·보조 창의 비동기 해제까지 기다린 후 [LibVLC 수명 유지용 인스턴스](docs/VIDEO_ENGINE_VALIDATION.md) → DB → 트레이 → WPF 순서로 종료한다. 저장 실패와 현재 경로 Unknown, 전역 손상 격리, 미완료 성공 삭제는 ExitBlocked로 보존한다. T15 일반 종료에는 즉시 숨김·음소거 단계가 없다. 최소 기본값만 제공하며 옵션 저장/UI와 전역 키는 이번에 추가하지 않는다. 검증/제약은 docs/T15_LIFECYCLE_VALIDATION.md를 따른다.

## T16 구현 연결

`PrivacyWindows`가 UI 스레드의 WPF/네이티브 모달 HWND 표시와 복원 집합을 관리한다. WPF `Hide`로 모달 루프를 종료하지 않는다. `GlobalHotKeys`는 H/Q 전역 키를 개별 등록·해제한다. `PreparedVideo`는 앱 mute 의도를 보존하면서 별도의 비공개 출력 제한을 적용하여 늦은 Ready와 삭제 실패 재열기도 보호한다. DB/세션/삭제 계약은 바꾸지 않는다. T16은 일반 명시적 앱 종료에도 먼저 숨김+음소거를 적용하고 T15의 ExitBlocked 자동 Restore를 제거한다. 실제 검증과 제한은 docs/T16_QUICK_ACTIONS_VALIDATION.md를 따른다.

## T17 구현 연결

`LibraryBrowserViewModel`은 `LibraryDatabase.GetLibraryItems`에서 선택한 분류의 모든 항목과 항목별 최신 감상 시각을 단일 SQL 문의 읽기 스냅샷으로 가져온다. 진행 위치는 선택한 항목에 대해 별도 조회한다. 랜덤 시작과 새 후보 조회는 DB 분류 순서를 유지하며 선택 분류의 소스·항목·최신 감상 시각을 한 읽기 트랜잭션에서 가져온다. 전체 분류를 선택하면 기존 전체 조회를 사용한다.

수동 열기는 `GetSessionItem`으로 ID 한 건을 읽는다. 이전·앞으로 이동에서는 `SessionPath.FindNeighbor`가 선택 분류와 무관하게 경로 순서대로 삭제 슬롯을 건너뛴다. `GetSessionNeighbor`는 이동할 항목을 찾을 때까지 ID로 조회하고 같은 읽기 트랜잭션에서 확인한 누락 ID만 재사용한다. Forward가 소진되면 같은 스냅샷으로 새 랜덤 후보 자료를 읽는다. 미디어 준비 전에 트랜잭션을 닫으며 격리·접근 검사와 삭제 복구용 전체 조회를 유지한다.

라이브러리의 파일명 검색, 즐겨찾기/랜덤 제외/감상 상태 필터는 조회 조건일 뿐 영속 상태를 바꾸지 않으며, 디스크 재스캔이나 미디어 디코딩을 시작하지 않는다. 파일 정보는 기존 인덱스·방문·진행 데이터만 사용한다. Explorer 위치 열기는 한글/공백 경로를 단일 `/select,<path>` 인수로 전달하고, 현재 경로 부재가 확인되면 실행하지 않는다.

메인 라이브러리에서 연 항목과 ViewingWindow 안에서 연 항목 모두 기존 `Run`/`Navigate` 및 `SessionCoordinator.OpenManualAsync` 경계를 통과한다. 기존 same-ItemId no-op, Forward 보존, 정상 Leave 기록, 최근 감상·제외된 항목 수동 진입 정책을 그대로 따른다. 라이브러리 비동기 읽기는 창 닫기/빠른 종료에서 대기하고 닫힌 화면의 늦은 갱신을 막는다. 데이터 스키마·공통 모델/세션·저장/삭제/숨김/종료 계약은 변경하지 않는다. 자동/수동 검증 경계는 docs/T17_LIBRARY_BROWSER_VALIDATION.md를 따른다.

## 폴더로 감상 시작하기 (U1~U4)

- `MainWindow.Folders`에서 라이브러리·폴더 선택·탐색기 요청을 받는다. 폴더 끌어놓기는 등록 양식만 채운다. `FolderSetupView`가 경로, 분류, 종류와 재귀 설정을 받고 `RegisterFolder`가 새 분류와 소스를 한 트랜잭션에 넣는다. 등록 후에는 소스 ID로 스캔만 재시도한다. 저장 형식은 유지한다.
- `ReadFolderScope`는 활성 소스의 루트와 하위 폴더 포함 여부로 요청 경로가 등록된 분류를 정한다. 후보는 해당 소스 범위와 폴더 경계가 일치하는 항목으로 제한한다. `SessionPath.RandomFolder`는 새 후보를 뽑을 때마다 적용된다. 수동으로 연 파일과 이전·다음 경로는 유지한다. 후보가 없을 때 자동으로 범위를 넓히지 않는다.
- `ExplorerMenu`는 명시적 동의 후 HKCU의 폴더, 폴더 배경 및 스캐너 지원 확장자에만 등록한다. 파일별 명령은 `ExtendedSubCommandsKey`로 공유한다. 모든 대상의 표식과 하위 구성을 먼저 검사하고 실패하면 역순 복구한다.
- `FolderLaunch`는 DB를 열기 전에 계정·세션별 명명된 파이프를 연다. 기존의 빈 요청과 폴더 경로는 유지한다. 확장 요청은 경로에 쓸 수 없는 NUL, 명령 바이트, 단일 UTF-8 경로로 구분한다. 두 EXE 모두 먼저 시작한 프로세스 하나가 DB·트레이·전역 키를 소유한다. 두 번째 실행은 명령 수락 여부를 받고 종료한다. 수락 이후의 스캔·감상 결과는 해당 창에서 확인한다.
- `MainWindow.Launch`가 등록된 소스와 정규화한 파일 경로를 확인한다. 여러 분류가 일치하면 사용자 선택이 필요하다. 새 등록은 승인 후, 누락된 색인은 명시적 스캔 후 같은 항목으로 이어진다. 외부 요청으로 플래그를 바꿀 때는 연결 대상, 파일 크기와 수정 시각 및 삭제 격리 상태를 다시 확인한다.
- 파일 요청과 폴더 조회·등록은 종료 시 실제 완료를 기다린다. 감상 도중 관리 창에서 검색과 필터는 유지하고 편집·스캔과 새 세션은 막는다. 단독 재생 종료 시 관리 창을 연 적이 없으면 전체 종료를 사용한다. 저장 실패 후 재시도·복원도 같은 종료 경로를 따른다.
- `SchemaV3.sql`은 항목별 기간 제외 만료 시각만 추가한다. 감상 기록과 재생 위치는 독립적이다. 후보 조회는 같은 읽기 트랜잭션에서 선택 범위의 만료값을 얻고 새 추첨 시점에 적용한다.
- 파일명·즐겨찾기·최근 감상·랜덤 제외로 정렬한다. 분류 표시용 단일 쿼리는 세션용 ID 정렬을 생략한다. 백그라운드에서 행을 만들고 정렬한 뒤 한 번에 반영한다. 일반 즐겨찾기·영구 제외는 해당 행만 바꾸고, 새로고침과 겹치면 다시 읽는다. 기간 제외는 필터 밖의 행까지 포함해 다음 만료 시각에 갱신한다. 선택과 진행 위치는 파일 ID로 유지한다.

## T18A 네트워크·변경 감지 설계 (T18A-1~2 통합·T18A-3 PR #25 구현)

상세 기준은 [DATA_AND_RANDOM_POLICY.md의 T18A 절](docs/DATA_AND_RANDOM_POLICY.md#t18a-변경-감지-설계--t18a-13-구현-후속-연결-대기)이다. D13은 로컬·매핑/RaiDrive·UNC 지원 목표이며 현재 코드의 지원 완료를 뜻하지 않는다.

앱 소유 단일 조정자가 소스별 갱신 요청과 편집·감상·삭제·종료 admission을 연결한다. 경로 문자열 정규화, 연결 대상 바인딩, 일시 가용성, 항목 PathKey를 분리한다. 감상 창 전체 수명 동안 스캔 반영을 보류하며 지연 IO가 끝나기 전에 DB를 해제하지 않는다. 매핑/UNC는 별도 항목으로 유지하고 삭제 시 검증된 별칭만 캡처·정리한다. 불명 영향 범위는 보수 격리한다.

T18A-1은 Core의 IO 없는 WindowsPath/StorageObservation/BindingVerification과 Data의 v2 migration·루트 바인딩·소스 정책 저장 API를 구현한다. v1 스키마/기존 항목 상태는 보존한다. 삭제 저널은 v1/v2 읽기 계약을 제공한다. T18A-1 당시 v2 실행/복구 차단은 아래 T18A-3의 대상별 정리·격리 연결로 대체했다. 상세 API와 단계 경계는 DATA_AND_RANDOM_POLICY T18A §7을 따른다. D10~D12/D14~D16 승인(2026-10-04)과 PR #22 통합 완료에 따라 T18A-1 계약/저장 → T18A-2 조정자 → T18A-3 삭제 → T18A-4 감상 → T18A-5 UI → T18A-6 통합 검증 순으로 진행한다. 공유 코드 충돌과 병렬 가능 범위는 TASKS.md를 따른다.

T18A-2에서 `MainWindow.Scans`가 단일 `ScanCoordinator`를 소유한다. `WindowsStorageProbe`와 `LibraryScanner.CollectAsync`의 실제 worker를 추적하고, 연결 근거/revision/generation 검증 뒤 DB에 소스별로 반영한다. 원격 Manual은 자동 열거하지 않는다. 로컬 watcher는 dirty 요청만 전달한다. 감상 창 전체 수명과 편집/복구는 `EnterExclusiveAsync` lease로 스캔 적용과 충돌하지 않게 한다. `CloseAsync`는 신규 admission을 닫고 취소 요청 후 실제 worker를 기다린다. MainWindow의 기존 읽기/감상/복구 drain 다음 DB를 해제한다. `ViewingWindow.BeginApplicationClosing`은 임시 창 닫기 요청과 구별되는 앱 종료 차단이며 기존 저장 재시도/복구를 보존한다. 원격 삭제·별칭 정리와 감상 후보/엔진 IO는 후속 연결 대상이다.

## T18A-3 삭제 연결 (PR #25)

삭제 서비스는 감상 창 전체의 scan exclusive lease와 기존 SessionCoordinator 명령 소유권을 사용한다. OS 바인딩 근거 수집은 worker에서, 검증된 별칭의 대상 캡처/격리는 DB 경계에서 수행한다. 새 v2 Prepared 이전 OS 호출은 없으며 v1/v2 복구는 저장된 집합의 DB 정리만 수행한다. 원격/Unknown 광역 격리와 대상별 원자 ApplyDeletion/AppliedDeletion은 데이터 계약 T18A §5/7을 따른다. Closing의 실제 삭제 IO drain과 실패 복귀 바인딩 확인을 연결하며 기존 Pending/숨김·복원 정책은 유지한다. 실제 원격 backend의 휴지통은 미검증으로 Unknown/차단하고 영구삭제로 자동 전환하지 않는다. 감상 후보/미디어 IO·설정 UI·배포는 후속 Task다.

## T18A-4 감상 연결 (PR #26 재검토 대기)

감상 창은 기존 scan exclusive lease 안에서 `ViewingAccess`를 소유해 소스 접근과 루트 바인딩을 확인한다. 세션의 일시 열기 실패는 DB/Seen과 분리하며, ZIP 페이지 및 영상 Play/seek/자막 작업은 실제 완료/해제까지 소유한다. HWND와 상태 변경은 Dispatcher에 유지하고 파일/native IO는 worker로 보낸다. 실제 API와 제한은 DATA_AND_RANDOM_POLICY T18A §7, Windows 자동 검증과 실물 미검증은 T18A_4_NETWORK_VIEWING_VALIDATION.md를 따른다. 설정 UI/배포는 후속 Task다.
