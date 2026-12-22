# Random Multimedia Manager

Windows에서 ZIP·CBZ 만화와 영상을 한곳에 정리하고 감상하는 앱입니다. 파일을 직접 열거나 여러 분류를 체크해 만화와 영상을 섞어서 무작위로 감상할 수 있습니다.

**v0.1.0-preview.1은 소스 전용 프리릴리스입니다.** GitHub의 Source code ZIP에는 실행 파일이 없습니다. Windows x64에서 아래 안내에 따라 빌드하세요.

![단편 만화 목록에서 노을빛 등대를 선택하고 랜덤 감상용 분류 세 개를 체크한 라이브러리](docs/screenshots/library.png)

## 첫 감상 시작하기

1. **분류 관리**에서 만화 또는 영상 분류를 만듭니다. 해당 분류에 소스 폴더를 등록하고 **수동 스캔**을 실행합니다.
2. **직접 고르려면** 왼쪽 분류 이름을 누른 후 파일을 선택하고 **감상 열기**를 누릅니다. 파일명 검색과 즐겨찾기·감상 기록·랜덤 포함 여부 필터는 목록에만 적용됩니다.
3. **무작위로 보려면** 왼쪽에서 원하는 분류를 체크하고 **랜덤 감상**을 누릅니다. 목록을 보고 있는 분류와 체크한 분류는 달라도 됩니다. 뽑기에서 뺄 파일은 **랜덤 제외**로 설정하세요.

## 감상과 기록

![예제 만화 노을빛 등대의 4쪽을 연 감상 화면과 페이지 및 파일 이동 버튼](docs/screenshots/viewing.png)

두 화면은 예제 라이브러리와 직접 만든 이미지를 사용해 실제 WPF 앱에서 캡처했습니다.

- **만화**는 한 페이지·두 페이지 보기와 읽기 방향을 선택할 수 있습니다. `Ctrl`을 누르고 휠을 돌려 확대하고 드래그해 이동합니다.
- **영상**은 libVLC로 재생하며 외부 자막을 지원합니다. `Space`로 재생과 일시정지를 전환합니다.
- **이번 감상 기록 제외**를 선택하면 이번 감상을 기록하지 않습니다. 이전 기록은 그대로 남습니다.
- **삭제**는 원본 파일에 영향을 줍니다. 확인창에서 대상 경로와 휴지통·영구 삭제 여부를 확인하세요.

메인 창의 **X**는 기본적으로 앱을 트레이에 숨깁니다. `Ctrl+Shift+H`는 모든 창을 숨기거나 복원합니다. 숨기는 동안 영상은 음소거되며 재생은 계속됩니다. 완전히 종료하려면 **종료** 또는 `Ctrl+Shift+Q`를 사용하세요. [단축키와 트레이 동작 자세히 보기](docs/SHORTCUTS_AND_TRAY.md)

## 소스에서 실행하기

Windows x64에 [global.json](global.json)이 지정한 **.NET SDK 10.0.401**을 설치합니다. 소스 압축을 풀고 `RandomMultimediaManager.sln`이 있는 폴더에서 PowerShell로 실행합니다.

```powershell
dotnet --version
dotnet restore RandomMultimediaManager.sln
dotnet build RandomMultimediaManager.sln -c Release --no-restore
dotnet run --project src/RandomMultimediaManager.App -c Release --no-build
```

같은 Windows 계정에서는 실행 폴더가 달라도 `%LOCALAPPDATA%\RandomMultimediaManager\library.db`와 같은 폴더의 `delete-journal`을 공유합니다. 기존 데이터를 분리해 시험하려면 별도 Windows 계정과 복사한 미디어를 사용하세요.

## 검증과 개발 문서

Windows에서 Release 빌드와 7개 테스트 프로젝트를 검증했습니다. 테스트는 실행형이며 아래 명령으로 저장과 만화 처리를 먼저 확인할 수 있습니다. Scanner 10개 시나리오를 포함한 전체 실행 방법과 결과는 [현재 상태](CURRENT_STATE.md)에 있습니다.

```powershell
dotnet run --project tests/RandomMultimediaManager.Core.Tests -c Release --no-build
dotnet run --project tests/RandomMultimediaManager.Data.Tests -c Release --no-build
dotnet run --project tests/RandomMultimediaManager.Comic.Tests -c Release --no-build
```

실사용 검증에는 장시간 연속 감상, 고배율 화면·한글 입력, 실제 자막 동기와 음성 출력, 네트워크 공유 재연결, SDK·VLC 미설치 PC 확인이 남아 있습니다.

[프로젝트](PROJECT.md) · [요구사항](REQUIREMENTS.md) · [아키텍처](ARCHITECTURE.md) · [남은 작업](TASKS.md) · [개발 절차](AI_WORKFLOW.md) · [결정 기록](docs/DECISIONS.md)

## 라이선스와 Windows 패키지

자체 코드와 문서에는 [MIT 라이선스](LICENSE)가 적용됩니다. 검토용 Windows ZIP에는 GPL FFmpeg 등 [제3자 구성 요소](packaging/THIRD_PARTY_NOTICES.md)가 포함되며 각 구성 요소의 라이선스가 적용됩니다. 대응 소스와 고지 자료 검토가 남아 있어 Windows 실행 패키지의 공개 배포는 보류 중입니다.

[검토용 ZIP 사용 안내](packaging/USER_GUIDE.md) · [패키지 검증](docs/T18_DISTRIBUTION_VALIDATION.md) · [소스 제공 준비 현황](packaging/release-readiness/README.md)
