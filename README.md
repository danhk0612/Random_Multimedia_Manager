# Random Multimedia Manager

Windows에서 ZIP·CBZ 만화와 영상을 한곳에 정리하고 감상하는 앱입니다. 파일을 직접 열거나 여러 분류를 체크해 만화와 영상을 섞어서 무작위로 감상할 수 있습니다.

**관리와 감상을 따로 열 수 있습니다.** 관리용 `RandomMultimediaManager.App.exe`에서 분류를 정리하고, 재생용 `RandomMultimediaManager.Player.exe`에서 분류를 골라 시작합니다. 관리 창의 X를 눌러도 재생은 계속됩니다.

**[Windows x64 설치 파일 받기](https://github.com/danhk0612/Random_Multimedia_Manager/releases/download/v0.1.0-preview.3/RandomMultimediaManager-Setup-win-x64.exe)** · [v0.1.0-preview.3 변경 내용과 SHA-256](https://github.com/danhk0612/Random_Multimedia_Manager/releases/tag/v0.1.0-preview.3)

## 설치와 업데이트

1. Windows 11 x64에서 `RandomMultimediaManager-Setup-win-x64.exe`를 엽니다. 첫 설치에는 인터넷과 여유 공간 5 GB가 필요합니다. 코드 서명이 없는 프리릴리스이므로 다운로드 출처와 릴리스의 SHA-256을 확인하세요.
2. **구성 요소와 이용 조건 보기**를 확인하고 **동의하고 설치**를 누릅니다. 설치기가 Microsoft와 NuGet.org에서 약 647 MB를 받아 검증한 후 이 PC에서 앱을 만듭니다. 별도 SDK나 VLC 설치, 관리자 권한은 필요 없습니다. 업데이트 때 다시 받을 양을 줄이려면 **새로 받은 파일 보관**을 선택하세요.
3. **관리 프로그램 열기**를 선택한 채로 **마침**을 누릅니다. 다음부터는 시작 메뉴의 **Random Multimedia Manager** 또는 **Random Multimedia Player**로 엽니다.

> **이전 버전을 사용했다면** 관리 창의 **종료**로 트레이까지 완전히 종료하고 `%LOCALAPPDATA%\RandomMultimediaManager` 폴더 전체를 먼저 백업하세요. 앱 첫 실행 때 기존 분류·설정·기록을 유지하며 DB를 v3로 변경합니다. preview.2까지의 앱에서는 v3 DB를 열 수 없습니다.

관리 창의 **도구 → 업데이트 확인…**에서 새 버전의 변경 내용을 보고 **설치 파일 받기 → 설치 프로그램 실행**을 선택합니다. 기존 관리 창에서 **종료**를 누르고 설치 창에서 업데이트에 동의합니다. **시작할 때 업데이트 확인**은 기본으로 꺼져 있습니다. 켜도 설치 파일은 사용자가 선택해야 받습니다.

<details>
<summary>설치 화면 보기</summary>

![예시 계정의 설치 경로와 다운로드 용량, 이용 조건 및 동의 버튼이 표시된 Windows 설치 창](docs/screenshots/setup.png)

</details>

![단편 만화 목록에서 노을빛 등대를 선택하고 랜덤 감상용 분류 세 개를 체크한 라이브러리](docs/screenshots/library.png)

## 첫 감상 시작하기

1. **폴더 추가…**를 누르거나 라이브러리에 폴더 하나를 끌어다 놓습니다. 만화 또는 영상을 고르고 분류 이름과 하위 폴더 설정을 확인한 뒤 **등록하고 스캔**을 누릅니다. 이미 만든 분류에 폴더를 더 연결할 수도 있습니다.
2. **직접 고르려면** 왼쪽 분류 이름을 누르고 파일을 더블클릭하거나 `Enter`를 누릅니다. `Ctrl+F`로 파일명을 검색하고 열 제목을 눌러 정렬합니다. **초기화**는 검색과 필터를 함께 해제합니다.
3. **무작위로 보려면** **이 분류만 랜덤**을 누르거나, 섞어 볼 분류를 체크한 뒤 하단의 **랜덤 감상**을 누릅니다. 왼쪽에서 이름을 눌러 목록을 바꿔도 체크한 분류는 유지됩니다. 검색·정렬·필터는 랜덤 대상에 영향을 주지 않습니다. **분류 관리**에서 저장된 분류를 선택하고 **이 분류만 랜덤**을 눌러도 됩니다.

![만화 폴더를 선택하고 분류 이름과 하위 폴더 설정을 확인하는 등록 화면](docs/screenshots/folder-setup.png)

## 폴더에서 바로 시작하기

- **파일 목록**에서 파일을 우클릭하거나 `Shift+F10` 또는 **더보기**를 누릅니다. **이 폴더에서 랜덤 감상**은 현재 분류에서 그 파일이 있는 폴더로 범위를 좁힙니다. 같은 메뉴에서 즐겨찾기와 랜덤 제외도 바꿀 수 있습니다.
- **앱에서 폴더를 고르려면** **도구 → 폴더에서 랜덤 감상…**을 사용합니다.
- **탐색기에서 시작하려면** **도구 → 탐색기 우클릭 메뉴…**에서 추가를 승인합니다. 폴더나 폴더 안 빈 곳을 우클릭해 **이 폴더에서 랜덤 감상** 또는 **이 폴더 추가**를 선택합니다. Windows 11에서는 **더 많은 옵션 표시** 안에 있을 수 있습니다. 현재 계정에만 등록되며, 같은 메뉴에서 해제할 수 있습니다. 앱을 옮기거나 지우기 전에 해제하세요.

- **탐색기의 미디어 파일**을 우클릭하고 **Random Multimedia Manager**를 엽니다. 이 파일 감상, 이 폴더에서 랜덤 감상, 라이브러리에서 보기, 이 폴더 추가, 즐겨찾기, 기간 제외, 영구 랜덤 제외를 사용할 수 있습니다. 파일이 여러 분류에 속하면 파일별 동작을 적용할 분류부터 선택합니다.

활성 분류에 연결된 폴더는 기존 스캔 결과로 바로 시작합니다. 여러 분류에 연결했다면 분류별 기록과 제외 설정을 따릅니다. 연결되지 않은 폴더는 **등록하고 랜덤 감상**을 눌러야 분류에 저장하고 스캔합니다. 확인 전에 돌아가면 아무것도 등록되지 않습니다. 등록 후 스캔을 취소해도 연결은 유지되므로 다시 스캔할 수 있습니다.

최근 감상했거나 제외한 파일뿐이라면 다른 폴더로 넘어가지 않습니다. 새로 넣은 파일이 보이지 않으면 **분류 관리 → 수동 스캔**을 실행하세요.

## 감상과 기록

![예제 만화 노을빛 등대의 4쪽을 연 감상 화면과 페이지 및 파일 이동 버튼](docs/screenshots/viewing.png)

화면은 예제 라이브러리와 직접 만든 이미지를 사용해 실제 WPF 창의 내용을 캡처했습니다.

- **만화**는 한 페이지·두 페이지 보기와 읽기 방향을 선택할 수 있습니다. `Ctrl`을 누르고 휠을 돌려 확대하고 드래그해 이동합니다.
- **영상**은 libVLC로 재생하며 외부 자막을 지원합니다. `Space`로 재생과 일시정지를 전환합니다.
- **다른 파일 열기…**는 감상 도중 라이브러리에서 파일을 고릅니다. **목록으로 돌아가기**는 현재 감상을 마칩니다.
- **이번 감상 기록 제외**는 현재 방문만 기록하지 않습니다. 이전 기록은 유지됩니다.
- **기간 제외**는 파일을 열지 않아도 해당 분류의 새 랜덤 후보에서 뺍니다. **감상 설정 → 최근 감상 제외**에서 일수(기본 7일)를 저장하세요. 적용 시점부터 24시간 단위로 계산하고, 나중에 설정을 바꿔도 지정한 만료 시각은 유지됩니다. 0일로 저장하면 새 기간 제외와 최근 감상 필터를 끕니다. 이미 지정한 기간 제외는 직접 해제할 수 있습니다.
- **영구 랜덤 제외**는 직접 해제할 때까지 유지됩니다. 기간 제외와 독립적입니다. 두 경우 모두 직접 열거나 이전 감상으로 돌아갈 수 있습니다.
- **삭제**는 원본 파일에 영향을 줍니다. 확인창에서 대상 경로와 휴지통·영구 삭제 여부를 확인하세요.

같은 Windows 계정·세션에서는 먼저 실행한 앱이 DB와 재생을 담당합니다. 다른 실행 파일을 열면 해당 창을 표시합니다. 감상 중에는 관리 창에서 목록을 검색할 수 있습니다. 폴더 추가·분류 편집·스캔·다른 감상 시작은 현재 감상을 마친 뒤 가능합니다. 모두 숨김 중에는 먼저 복원하세요.

관리 창의 **X**는 기본적으로 관리 창만 트레이에 숨깁니다. 재생 창의 **X**는 감상을 마치며, 재생 창만 단독으로 실행했다면 앱도 종료합니다. `Ctrl+Shift+H`는 모든 창을 숨기거나 복원합니다. 숨기는 동안 영상은 음소거되며 재생은 계속됩니다. 완전히 종료하려면 **종료** 또는 `Ctrl+Shift+Q`를 사용하세요. [단축키와 트레이 동작 자세히 보기](docs/SHORTCUTS_AND_TRAY.md)

## 소스에서 실행하기

Windows x64에 [global.json](global.json)이 지정한 **.NET SDK 10.0.401**을 설치합니다. 소스 압축을 풀고 `RandomMultimediaManager.sln`이 있는 폴더에서 PowerShell로 실행합니다.

```powershell
dotnet --version
dotnet restore RandomMultimediaManager.sln
dotnet build RandomMultimediaManager.sln -c Release --no-restore
# 관리
dotnet run --project src/RandomMultimediaManager.App -c Release --no-build

# 감상
dotnet run --project src/RandomMultimediaManager.Player -c Release --no-build
```

탐색기 연결까지 확인하려면 `src/RandomMultimediaManager.Player/bin/Release/net10.0-windows`의 두 실행 파일이 함께 있는 폴더에서 실행하세요. Player에 지원 파일의 절대 경로 하나를 넘겨도 됩니다.

같은 Windows 계정에서는 실행 폴더가 달라도 `%LOCALAPPDATA%\RandomMultimediaManager\library.db`와 같은 폴더의 `delete-journal`을 공유합니다. 기존 데이터를 분리해 시험하려면 별도 Windows 계정과 복사한 미디어를 사용하세요.

## 검증과 개발 문서

Windows에서 Release 빌드와 7개 테스트 프로젝트를 실행했습니다. 테스트는 실행형이며 아래 명령으로 저장과 만화 처리를 먼저 확인할 수 있습니다. Scanner 10개 시나리오를 포함한 전체 실행 방법과 결과는 [현재 상태](CURRENT_STATE.md)에 있습니다.

```powershell
dotnet run --project tests/RandomMultimediaManager.Core.Tests -c Release --no-build
dotnet run --project tests/RandomMultimediaManager.Data.Tests -c Release --no-build
dotnet run --project tests/RandomMultimediaManager.Comic.Tests -c Release --no-build
```

실사용 검증에는 장시간 연속 감상, 고배율 화면·한글 입력, 실제 자막 동기와 음성 출력, 탐색기 메뉴 등록·실행·해제, 트레이 아이콘 표시, 네트워크 공유 재연결, SDK·VLC 미설치 PC 확인이 남아 있습니다.

[프로젝트](PROJECT.md) · [요구사항](REQUIREMENTS.md) · [아키텍처](ARCHITECTURE.md) · [남은 작업](TASKS.md) · [개발 절차](AI_WORKFLOW.md) · [결정 기록](docs/DECISIONS.md)

## 라이선스와 Windows 패키지

자체 코드와 문서에는 [MIT 라이선스](LICENSE)가 적용됩니다. 검토용 Windows ZIP에는 GPL FFmpeg 등 [제3자 구성 요소](packaging/THIRD_PARTY_NOTICES.md)가 포함되며 각 구성 요소의 라이선스가 적용됩니다. 대응 소스와 고지 자료 검토가 남아 있어 검토용 ZIP은 릴리스에 올리지 않습니다. 공개 설치기에는 프로젝트 소스와 설치에 필요한 정보가 들어 있으며, 제3자 바이너리는 설치할 때 공식 배포처에서 받습니다.

[설치·업데이트·제거 안내](packaging/USER_GUIDE.md) · [패키지 검증](docs/T18_DISTRIBUTION_VALIDATION.md) · [소스 제공 준비 현황](packaging/release-readiness/README.md)
