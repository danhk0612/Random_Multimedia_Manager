# 개발 Task

## 현재 작업 — W0 Windows 기준선 (2026-12-21)

[Windows Codex 인계서](docs/WINDOWS_CODEX_RESTART.md)의 W0부터 수행한다. W1–W4는 감상 UI 전면 개편, B1은 재현 결함별 수정, P1은 성능 측정이다. 배포 검증은 독립적으로 진행한다. 이전 T18 지시문은 해당 검증의 참고용이며 최신 SHA와 산출물을 사용한다.

## 공급자 자료 문의 상태 — 2026-10-14

사용자가 공급자 자료 확인 진행을 승인했다. 공식 개발자 목록 안내 https://mailman.videolan.org/listinfo/vlc-devel 에서 수신처를 확인한 후 `vlc-devel@videolan.org`로 기술 문의를 발송했다. 제목: “Source/build materials for VideoLAN.LibVLC.Windows 3.0.23.1 / VLC 3.0.23-2 Windows binaries”. Gmail 발송 결과 SENT 확인이며 수신/목록 게시/담당자 응답이 확인된 것은 아니다. 중복 발송하거나 목록에 자동 가입하지 않는다.

문의 범위는 기존 VideoLAN source/build 초안의 exact release/contrib·patch/build 자료, JAR/Lua 대응 관계 및 지원 파일/Java 고지 위치다. 공개 저장소의 검토 요약과 native inventory를 연결했으며 라이선스 변경·대체 번들을 요청하지 않았다. 해당 항목은 답변 대기다. Microsoft/Desktop 및 Skia에 별도로 문의한 것은 아니며 그 적용 범위 검토는 계속 미완료다. 답변 수령 시 필요한 해당 항목만 검토한다. 공개 배포 보류는 유지한다.


## 당시 우선 상태 — PR #34 통합·외부 증거 및 클린 PC 대기

PR #34를 `6e048b9`로 main에 통합했다. NuGet 12개 차이는 signature-aware content hash와 whole-archive hash의 의미 차이로 해소됐고, runtime 2개 metadata의 비교 기준도 수정됐다. 패키징 helper/CI의 정상·변조 구분 코드를 검토했고 exact 입력 `e4500fcc1879dbe968d078aa76a00c4a2ba652f3`의 Windows T18 run `38489221298` 성공 및 이후 head `4e32ae8`까지 결과 문서 3개만 변경된 것을 확인했다. 이번 병합 검토에서 Windows 실행·artifact 다운로드를 독립 재수행한 것은 아니다.

JAR/Lua/지원 자료의 확보 자료 검사와 NuGet 해시 보완은 통합 완료다. 전체 대응 소스·라이선스 조건 검토 완료나 공개 배포 승인은 아니다. 기존 소스 조사/해시 보완을 다시 수행하는 Task를 만들지 않는다.

다음 진행:
- 접근 가능한 깨끗한 Windows x64 Desktop PC/VM이 있으면 TASKS.md의 병렬 검증 지시문을 수행한다. 현재 환경 확보·실행 결과는 미제공이다.
- 공급자 actual source/patch/build·selected graph 및 지원 파일 author/license·Desktop/Skia 적용 범위는 release-readiness README의 남은 항목과 기존 문의 초안을 따른다. VideoLAN 문의는 위와 같이 발송 완료·답변 대기이며 401/404 반복 조회를 하지 않는다.
- 공급자 증거를 확보하면 해당 미해결 항목만 재개한다. 자료 확보가 불가능해 배포 방식 변경을 검토해야 할 때는 영향과 선택지를 먼저 제시하며 번들을 임의 교체하지 않는다.
- MIT 유지, 공개 Release/tag·최종 사용자 배포 및 VSR은 보류한다. 기존 실물 미검증/실패 기록은 보존한다.


## PR #34 제출 당시 보완 — NuGet hash 원인 해소·Windows 검증 완료

PR #34 head `91865d6`의 검증 입력 `cff8956`에서 Windows CI `38396037357`가 success이며 이후 변경은 결과 문서 3개뿐임을 확인했다. 원격 exact SHA의 새 결과로 제출 전 로컬 검증과 구분됐다. JAR/Lua/지원 자료·고지 검사 결과는 보존한다. 아직 병합하지 않았다.

보완 전에는 NuGet 12개의 dependencies/lock hash와 동봉 .nupkg.sha512 차이가 원인 미확정이었다. Package-Windows.ps1은 assets의 lib.sha512를 기록하고 해당 lib.path 캐시의 .nupkg.sha512를 복사한다. 당시 자료만으로 변조나 단순 표현 차이를 단정하지 않았으며 provenance advisory만으로 종결하지 않았다. runtime 2개 값의 기존 일치는 복사 원본 자체를 metadata로 만든 자기 비교였으므로 독립 검증 근거로 삼지 않았다.

로컬 원인 재현: exact 원본 14개 raw SHA512/제공 고지가 이전 artifact와 일치하고 실제 SDK NuGet API·독립 restore로 signed content hash를 확인했다. 12개 차이는 signature-aware content/whole archive 의미 차이이며 runtime 2개는 기존 metadata 추출이 raw hash를 복사한 오류였다. 새 helper/패키징/CI에서 두 hash를 분리하고 actual mismatch 5개를 거부한다. 정확한 수정 SHA **e4500fcc1879dbe968d078aa76a00c4a2ba652f3**에서 Windows workflow 9개 모두 attempt 1 success다. T18 run **38489221298** / job **115610185694**, artifact **11861271580**를 실제 다운로드해 14개 warm/cold archive/content hash, manifest, 원문 license 27개·notice 36개·native/support 1,284개 보존과 Linux/Windows source ZIP 전체 byte 일치를 확인했다. 기존 sidecar 회귀 42개와 새 정상 2개/불일치 거부 5개, 반복 ZIP·셸/ZIP 의존성 회귀를 통과했다. NuGet 12개 차이는 해소됐고 runtime 2개 metadata만 비교 의미를 바로잡았다. 전체 대응 소스/고지 graph·공개 배포 및 실물 검증의 미완료는 유지한다. 상세 근거/검증은 T18_DISTRIBUTION_VALIDATION.md 및 release-readiness README를 따른다.

## 완료된 T18-D1 PR #34 보완 지시문 — main 통합

```text
최신 main/AI_WORKFLOW.md를 확인하고 기존 task/t18-d1-local-evidence에서
PR #34의 NuGet hash 불일치만 고성능 Work로 조사·보완해.

1. exact artifact의 패키지별 dependencies.sha512, 동봉 .nupkg.sha512,
   assets/lock contentHash 및 기존 추출 방법을 대조해.
   prefix/공백/인코딩 정규화와 signed archive/content hash 의미를
   실제 NuGet 구현·공식 근거와 함께 확인하고 값을 임의로 같게 만들지 마.
2. 필요한 exact package/version의 원본 nupkg 및 독립적인 복원 근거를
   사용해 실제 차이인지 비교 오류인지 재현해. 기존 캐시/증거를 지우지 마.
   기존 artifact의 추출 오류라면 원문과 수정된 결과를 구분해.
3. 비교 오류면 검사/자료 판정을 바로잡고, 실제 불일치면 원인과 영향 범위를
   확인해 패키징이 해당 불일치를 검출하도록 좁게 보완해.
   이번 검토로 scripts/Package-Windows.ps1 및 관련 검증/CI의
   필요한 최소 수정은 허용한다. 원인 증명 없이 raw SHA512만 강제 비교하지 마.
4. 정상 exact package와 실제 불일치 자료를 구분하는 의미 있는 회귀 검증,
   정확한 수정 SHA의 Windows CI 및 새 artifact 대조를 수행해.
   기존 42개 sidecar 검사와 JAR/Lua/고지 근거를 보존해.
5. CURRENT_STATE/TASKS/검증 문서와 관련 closure 판정을 갱신하고
   기존 PR #34에 제출해. 미확인 부분은 미확인으로 유지해.

완료 조건: 12개 차이의 원인·정상 비교 기준·패키지 provenance 범위가
재현 가능한 근거로 설명되고, 실제 불일치를 통과시키지 않아야 한다.
외부 자료가 부족하면 정확한 누락/재개 조건을 보고해.

제품/DB/API/SDK/엔진/번들 버전·MIT 변경, 공급자 연락,
직접 병합·Release/tag·최종 사용자 배포·VSR은 하지 마.
공개 저장소의 해당 작업 브랜치 push·PR 갱신·Windows CI 및
검토 artifact 생성은 승인된 범위다. 승인 거절 시 우회하지 마.
```


상태는 이 파일에서 관리한다. 아래 순서는 우선순위이며 선행 관계를 반드시 함께 확인한다. Sol 작업도 선행 계약이 확정되지 않았으면 시작하지 않는다. 각 Task는 아래에 명시한 목적·범위·완료 조건·금지 영역을 계약으로 사용한다.

| ID | 목적 | 담당 | 상태 | 선행 |
|---|---|---|---|---|
| T00 | 초기 기반 정리 | Astra | 완료 | 없음 |
| T01 | Windows 빌드 및 셸 실행 확인 | Sol | 완료 (사용자 확인) | T00 |
| T02 | 데이터와 감상 세션 계약 설계 | Astra | 계약 완료 | T00; D01/D02 확정·위임 정책 적용, T01과 설계 병렬 가능 |
| T03 | SQLite 저장 기반 | Astra | 완료 (main 통합) | T01 완료 및 T02 계약 확정 |
| T04 | 분류와 소스 폴더 UI | Sol | 완료 (사용자 Windows UI 확인, PR #9 main 통합 완료) | T03 |
| T05 | 라이브러리 최초 및 수동 스캔 | Sol | 완료 (Windows 자동 검증 + 사용자 UI 확인, PR #12 main 통합 완료) | T03/T04 |
| T06 | 랜덤 및 Pending 세션 핵심 | Astra | 구현·Windows 자동 검증 완료 (PR #13 main 통합 완료) | T02/T03/T05; D01 |
| T07 | ZIP/CBZ 페이지 읽기 | Sol | 완료 (PR #6 main 통합 완료) | T01/T02/T03 |
| T08 | 만화 표시와 조작 | Sol | 완료 (자동+사용자 Windows 수동 검증, PR #10 main 통합 완료) | T07; D06; T02 계약 |
| T09 | LibVLC 영상 기반 검증 및 통합 | Astra | 완료 (잔여 검증 승인 생략, PR #8 main 통합 완료) | T01/T02/T03 |
| T10 | 외부 SRT/SMI 자막 | Sol | 완료 (사용자 확인, 일부 수동 검증 승인 생략, PR #11) | T09; D07 자막 결정 |
| T11 | 공통 감상 UI와 진행 위치 연결 | Astra | 완료 — 기본 동작 사용자 확인, 어려운 수동 검사 생략·미검증 (PR #14 main 통합 완료) | T06/T08/T09; T02 이어보기 계약 |
| T12 | 삭제와 세션 상태 처리 | Astra | 완료 (PR #16 main 통합 완료, 잔여 수동 검증은 기본 완성 후 실사용으로 이관) | T11; D05 |
| T13 | 일반 단축키와 전체화면 UX | Sol | 구현·Windows 자동 검증 완료 (PR #20 main 통합), 수동 미검증 | T11/T12; 로컬 키 배정 확정, T17 통합 기준 |
| T14 | 프로그램 생명주기 정책과 상태 설계 | Astra | 설계 완료 (PR #15 main 통합) | T11; D03/D04 |
| T15 | 트레이 및 창 동작 | Astra | 구현·Windows 자동 검증 완료 (PR #17 main 통합, 사용자 Windows 확인 대기) | T14; T12 통합 경계 대조 완료 |
| T16 | 빠른 숨김·음소거·종료 | Astra | 구현·Windows 자동 검증 완료 (PR #18 main 통합), 수동 미검증 | T14/T15 |
| T17 | 최소 라이브러리 탐색 및 파일 정보 | Sol | 구현·Windows 자동 검증 완료 (PR #19 main 통합 완료) | T11; T02 수동 방문 계약 |
| T18A | 변경 감지와 경로 상태 갱신 | Astra | T18A-1~5 PR #23~27 main 통합 완료; T18A-6 PR #28 반복 스캔 검사 보완 확인·main 통합 완료 (e850a64) | T05/T12; T02 식별 계약 |
| T18 | Windows 배포 및 통합 검증 | Astra | PR #29~#34 main 통합 / 자체 MIT·확보 자료 검사·NuGet 해시 보완 완료 / 외부 증거·클린 PC 대기, 공개 배포 보류 | T10~T13/T15~T17/T18A; D08 |
| T19 | RTX VSR 기술 검증 | Astra | 후순위 | T09/T18; D09 착수 결정 |

## 당시 우선 상태 — T18-D1 PR #34 제출·Windows 검증 완료

PR #33을 `79ec9f2`로 main에 통합했다. 검증 입력 `e27c80d`의 Windows CI `38350407460` / job `115141274710` 최초 성공과 이후 결과 문서 3개만 변경된 것을 확인했다. 42개 무결성 회귀·source/runtime ZIP 반복 byte·셸 정상 종료/재시작·ZIP 의존성 회귀가 통과했다. 병합 검토에서는 native/closure inventory의 1,285개 고유 path/hash 일치를 직접 대조했다. Windows 실행과 실제 artifact 다운로드는 이 검토에서 독립 재수행하지 않았다.

자체 코드 MIT, 10개 확보 archive 및 원문 고지는 main에 반영됐다. 전체 대응 소스·license graph·LGPL 교체·클린 PC 완료나 공개 배포 승인은 아니다. S01 공급자 release trace 401/만료 artifact 404는 외부 자료 대기로 분리하고 반복 조회하지 않는다.

PR **#34**를 main 대상으로 제출했다. Git CLI 인증 부재 때문에 연결된 GitHub 기능으로 로컬 f69b20b의 11개 blob·전체 tree SHA와 동일한 내용을 원격 **cff8956**으로 제출했으며 author/commit metadata에 따른 SHA 차이를 구분했다. 정확한 원격 SHA의 Windows T18 run **38396037357** / job **115291371488**, attempt 1 최초 성공. 42개 무결성 회귀·source/runtime repeat byte·셸 정상 종료/재시작 2회·전체 ZIP 의존성 회귀 통과. 실제 artifact **11812502022**의 manifest/원문 고지 27개/제3자 native 1,284개 및 source ZIP Linux/Windows 전체 byte 일치를 대조했다. 이전 승인 차단은 해소됐으며 검증 입력 이후 결과 커밋은 문서 3개만 변경한다.

현재 `task/t18-d1-local-evidence`에서 main 2a395f3의 문서 정리를 유지하고 JAR 6개·Lua 108개/source 36개·지원 180개/제공 notice 36개를 대조했다. 내부 목록/header·provided notice 보존 부분만 완료이며 actual source/patch·selected graph·지원 자료 author/license 및 Desktop/Skia 고지 scope는 외부 증거 대기다. 검사/고지는 기존 JSON/CSV/README에 통합했다. 영향 검증·PR 결과는 docs/T18_DISTRIBUTION_VALIDATION.md의 local-evidence 절을 따른다. 다음은 해당 PR 검토이며 새 Task·공개 배포로 진행하지 않는다.

이 Task의 계약은 다음과 같다: 고성능 Work의 **T18-D1 확보 패키지 잔여 검사**다. S02/S03/N02/N03 중 현재 exact artifact와 확보 원문으로 확인 가능한 범위만 수행한다. 실제 공급자 연락·native 빌드·번들 교체는 승인된 작업이 아니다. 기존 실패/실물 미검증과 공개 배포 보류를 유지한다.

## 수행한 작업 지시문 — T18-D1 확보 패키지 잔여 검사 (PR #34 검토 대기)

```text
Random_Multimedia_Manager 최신 main/AI_WORKFLOW.md와 기준 문서를 읽고
task/t18-d1-local-evidence 브랜치에서 이번 범위만 고성능 Work로 수행해.
PR #33은 79ec9f2로 통합됐다. release-readiness README의
S01~S03/N01~N03/G01을 현재 잔여 계약으로 사용해.

목적: 확보한 exact 패키지·원문으로 닫을 수 있는 항목을 완료하고,
공급자 자료가 없이는 확인 불가한 항목을 분리한다.

- 기존 artifact/hash·소스 archive를 재사용해 libbluray JAR의 class/resource/
  manifest/내부 고지 목록과 확보 source/build rules를 대조한다(S02).
- Lua bytecode의 판독 가능한 header/version과 기존 36개 source/build rule을
  대조한다(S03). byte 동일 재빌드나 실제 적용 patch를 근거 없이 주장하지 마.
- 이미 hash가 대응된 지원 파일과 NuGet/runtime/Skia 제공 고지의 적용 범위를
  확인해 필요한 원문 고지를 보완하고 확인된 범위/남은 범위를 기록한다(N02/N03).
- 위 작업에서 S01 selected linked graph 없이는 판정 불가하면 해당 의존성을
  정확히 남겨. 401/404 조회와 포괄적 조사·전체 소스 수집을 반복하지 마.
- 결과를 기존 source-closure 자료/고지에 통합하고 영향 검증 후 PR로 제출해.
  신규 파일을 무조건 늘리지 말고 기존 표와 검증 문서를 갱신해.

완료 조건: 검사한 exact 파일/근거와 해소된 ID 범위, 외부 증거 없이는
해소할 수 없는 잔여가 명확하고 자료/패키징 변경의 무결성과 CI가 확인돼야 해.
수행 불가능한 검사를 통과로 처리하지 마. 전체 완료를 억지로 만들지 마.

자체 MIT·제품·DB/API·SDK/엔진/번들·기존 정책은 변경하지 마.
native 자체 빌드·대체 번들·plugin 제거·자동 다운로드 기능을 추가하지 마.
공급자 문의 초안은 이미 있으므로 반복 작성하거나 실제 발송하지 마.
completeCorrespondingSource/publicReleaseApproved를 근거 없이 true로 바꾸지 마.
직접 병합·공개 Release/tag·VSR 착수는 하지 마.
```

클린 Windows PC 점검은 위 검사와 독립적으로 병렬 가능하다. 기존 T18 점검표와 exact 검토 ZIP을 사용하고 사전 SDK/runtime/VLC 설치 여부를 기록한다. 공급자 증거 요청은 별도 발송 승인 전 대기한다.

## 병렬 작업 지시문 — T18 클린 Windows 검토 ZIP 검사

```text
최신 main/AI_WORKFLOW.md와 docs/T18_DISTRIBUTION_VALIDATION.md의
“깨끗한 사용자 PC 재개 조건”을 읽고 기존 검토 ZIP만 검사해.
T18-D1 확보 패키지 잔여 검사와 별개이며 제품 구현 작업이 아니다.

선행 조건: SDK/.NET Desktop Runtime/VLC가 사전 설치되지 않은
지원 대상 Windows x64 Desktop PC 또는 폐기 가능한 VM 접근.
기존 사용자 설치를 제거하지 마. 새 계정만으로 클린 PC라고 판단하지 마.
환경 접근이 없으면 환경 확보 대기로 보고하고 통과로 기록하지 마.

PR #34 보완 검증 run 38489221298 / artifact 11861271580의
runtime ZIP을 기준으로 사용해. ZIP SHA256:
2ad513bc071b24861e2b2d3cfef645473c64b9fb3c370240ac046354d8178a83
다른 ZIP이면 해당 SHA·manifest·검증 입력을 별도로 식별해.
artifact가 만료되거나 접근 불가하면 임의 다운로드 파일로 대체하지 마.

OS 에디션/빌드·아키텍처·사전 설치 상태·ZIP hash를 기록하고,
기존 점검표의 실행/종료/재시작·기본 감상·실패 보존·삭제·숨김/복원·
업데이트 후 데이터 보존을 테스트 복사본으로만 확인해.
가능한 실제 loaded runtime/native 경로와 오프라인 실행 결과도 기록해.
미실행·실패·통과를 구분하고 NAS/RaiDrive 호환성까지 통과로 확대하지 마.

완료 조건: 환경/정확한 패키지와 각 검사 결과·재현 절차를 보고.
공유 CURRENT_STATE.md/TASKS.md를 다른 Work와 동시에 편집하지 말고
검사 결과를 통합 검토에 넘겨. 제품/패키지/라이선스 변경,
공급자 연락, 직접 병합, 공개 Release/tag, VSR은 진행하지 마.
```

## 완료된 작업 지시문 — T18-D1 잔여 대응 소스·배포 조건 확인 (PR #33 통합)

```text
Random_Multimedia_Manager의 최신 main/AI_WORKFLOW.md와 기준 문서를 확인해.
PR #32는 5159714로 통합됐다. task/t18-d1-source-closure에서
T18-D1의 남은 대응 소스·배포 조건만 고성능 Work로 진행해.

자체 소스 MIT 적용과 무결성 검사 보완은 완료됐다. 이를 반복하지 마.
release-readiness README, contrib-acquisition.json, source-inputs.json,
기존 source sidecar와 native inventory를 재사용해 다음을 수행해.

1. 공개 배포를 실제로 막는 항목을 바이너리/구성요소별로 좁혀.
   필수 고지·대응 소스/빌드 지시와 단순 미확보 provenance 정보를 구분해.
   recipe 존재·문자열 부재를 실제 링크/라이선스 적합성 증거로 삼지 마.
2. 현재 exact native 번들의 공식 빌드/배포 자료와 기존 소스에서
   linked contrib 버전·적용 patch·조건을 확인하고 필요한 누락 자료를 확보해.
   pthreads 404는 공식 대체 경로와 기존 checksum으로 확인해.
   이미 확보한 자료를 반복 수집하거나 버전이 다른 소스로 대체하지 마.
3. 입증된 범위의 바이너리→소스/패치/고지 대응을 기존 자료에 통합하고
   source sidecar를 갱신해. 전체 license graph의 양립 여부를 근거로 정리해.
   MIT 자체 소스와 결합 배포 조건은 구분하고 제3자 권리를 재부여하지 마.
4. 외부 자료 없이는 닫을 수 없는 항목은 정확한 파일·질문·필요 증거·
   확인한 공식 경로와 실패 결과를 명시해. 공급자 문의 초안은 준비할 수 있으나
   실제 메시지는 보내지 마. 같은 조사를 끝없이 반복하지 마.
5. 변경 영향에 맞게 무결성/재현/고지 포함과 필요한 Windows CI를 검증하고,
   CURRENT_STATE/TASKS/T18 검증 문서 및 기존 배포 자료를 갱신해 PR로 제출해.
   completeCorrespondingSource/publicReleaseApproved는 근거 없이 true로 바꾸지 마.

완료 조건:
남은 필수 항목의 대응 자료 확보 여부·검증 근거와
외부 증거가 꼭 필요한 잔여/재개 조건이 명확해야 한다.
필요 자료를 모두 확보하면 검증된 source 묶음과 고지를 준비하되 공개 배포는 별도다.

제품·DB/API·감상/삭제/종료·SDK/엔진/번들을 변경하지 마.
새 자체 native 빌드·대체 번들 전환·플러그인 제거는 진행하지 마.
기존 성공/실패/실물 미검증을 유지해.
직접 병합·공개 Release/tag·VSR 착수는 하지 마.
```

기존 검토 ZIP의 클린 Windows PC 점검은 독립적으로 병렬 가능하다. 사전 SDK/runtime/VLC 설치 여부·정확한 ZIP을 기록하고 공유 상태 문서는 동시에 편집하지 않는다.

### 0fc0c82 검토 당시 보완 요구와 재현 근거

PR #32 head `0fc0c82340cd983310498ae5081285f193c931bd`를 검토했다. 자체 코드·작성 문서 MIT 적용, 제3자/전체 ZIP 조건 분리, 불완전한 검토용 source sidecar의 상태 표시는 보존한다. 검증 입력 `450cbb4`의 Windows T18 run `38337573828`은 success이며 이후 변경은 결과 문서 3개뿐이다. 아직 main에 병합하지 않았다.

보완 전 병합 차단 근거: `scripts/Package-SourceSidecar.py`의 build/verify 무결성 검사가 `assert`에 의존한다. Python `-O` 또는 `PYTHONOPTIMIZE`에서는 검사가 제거된다. PR head의 스크립트와 합성 ZIP으로 payload를 변조해 재현한 결과, 일반 실행은 exit 1/AssertionError였지만 `python -O ... --verify`는 exit 0과 PASS를 출력했다. 기존 CI의 성공은 이 실패 경로를 검증한 결과가 아니다.

위 요구에 따른 기존 PR #32의 좁은 보완을 수행했다. 라이선스 위임은 유효하며 사용자 재승인 대기로 바꾸지 않는다. 전체 대응 소스·license graph·클린 PC 미완료 및 기존 실물/잠금 실패 이력은 유지한다.

## 완료된 T18-D1 PR #32 보완 지시문

```text
Random_Multimedia_Manager 최신 main/AI_WORKFLOW.md와 PR #32를 확인하고
기존 task/t18-d1-license-source 브랜치에서 아래 문제만 보완해.

Package-SourceSidecar.py의 build/verify에 있는 무결성·상태·Git blob 검사를
최적화 시 제거되는 assert 대신 명시적인 조건 검사와 실패 예외로 바꿔.
오류는 비정상 종료해야 하며 실패한 검증에서 PASS를 출력하지 않아야 해.
기존 검사 의미·검토용 incomplete/publicReleaseApproved false 상태를 유지해.

일반 Python, python -O, PYTHONOPTIMIZE=1 각각에서
정상 합성 ZIP은 성공하고 payload/hash 불일치·entry 누락/중복·
잘못된 상태·application LICENSE 불일치는 실패하는 회귀를 추가해.
source-input archive의 크기/SHA256/제공된 SHA512 불일치도
최적화 여부와 무관하게 build 단계에서 거부되는지 검증해.
실제 저장소 소스 archive를 손상시키지 말고 임시 fixture를 사용해.
변경 전 최적화 모드의 거짓 PASS 재현과 변경 후 결과를 구분해 기록해.

관련 Python 회귀를 T18 CI에 연결하고 필요한 paths 필터만 보완해.
정확한 수정 SHA에서 source/runtime ZIP 재현·LICENSE/고지 포함·
기존 Windows 패키징 회귀를 확인해 기존 PR을 갱신해.
새 CI와 artifact/해시는 이전 450cbb4 결과와 구분해.
CURRENT_STATE/TASKS/T18 검증 문서에서 이전 성공/줄바꿈 보완,
남은 대응 소스·라이선스 조건·실물 미검증을 보존해.
최신 main의 보완 지시와 기존 PR 결과 문서를 손실 없이 통합해.

제품·DB/API·SDK/엔진/번들·라이선스 선택을 변경하지 마.
새 기능/범용 검증 프레임워크·소스 대량 수집은 추가하지 마.
직접 병합·공개 Release/tag·다음 Task/VSR 착수는 하지 마.
```

### 이전 PR #32 검증 결과 (현재 보완 지시는 위 절)

PR #32의 구현·패키징 검증 SHA는 **450cbb4fe2e73fb7f622c0b08a80a8c9e3342239**다. T18 Windows [run 38337573828](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/38337573828), job 115101033114 최초 성공 및 artifact 11785329450의 실제 ZIP·manifest·LICENSE/원문 licenses 17개·소스 묶음을 재대조했다. 동일 SHA source sidecar는 Linux/Windows 전체 byte 일치다. 최초 aade32d의 CI 성공/소스 tar 줄바꿈 차이와 보완 경위는 [T18 검증 문서](docs/T18_DISTRIBUTION_VALIDATION.md)에 보존한다.

자체 MIT 적용·검토 자료와 패키징 검증 인계는 준비됐지만 전체 대응 소스/graph 양립·공개 배포는 미완료다. 8개 archives/116 contrib recipes와 전체 native 1,285행/956 plugin target 후보를 제공하되 actual build provenance로 표시하지 않는다. 기존 실물/수동 미검증·comic.cbz 잠금 원인 미확정·종료 상한은 유지한다. 다음은 PR #32 검토 및 명시된 누락/재개 조건 확인이며 T18-D2~D5·VSR을 연속 착수하지 않는다. 직접 병합·공개 Release/tag는 없다. 이후 결과 문서는 검증 입력을 변경하지 않는다.

## 기존 작업 계약 — T18-D1 라이선스 적용·소스 제공 준비 (현재 우선 보완은 위 지시문)

```text
Random_Multimedia_Manager의 최신 main과 AI_WORKFLOW.md를 확인하고
docs/DECISIONS.md의 “T18 라이선스 선택 위임 (2026-10-12)”을 따라
T18-D1을 고성능 Work로 수행해. 브랜치는 task/t18-d1-license-source를 사용해.

PR #31의 비교안과 packaging/release-readiness 자료, 실제 의존성 graph,
T18_DISTRIBUTION_VALIDATION.md를 기준으로 기존 자료를 재사용해.

사용자는 MIT 우선, 불가능하면 적절한 오픈소스 라이선스 선택·적용을 위임했다.
현재 번들을 유지하면서 앱 자체 소스의 MIT 적용 가능성과 결합 배포 조건을
구분해 검토해. MIT 소스와 제3자/결합 배포물의 조건이 서로 다를 수 있음을
반영하고, 전체 ZIP이 MIT라고 표시하지 마.
MIT가 적합하지 않으면 graph와 원문에 근거해 다른 오픈소스 라이선스를
선택·적용해. GPL 버전/only/or-later는 추정하지 마.
이 위임 범위의 선택을 다시 사용자 승인 대기로 되돌리지 마.

권리 확인과 선택 근거를 기존 문서에 기록하고 LICENSE, README,
사용자 배포 안내/제3자 고지 및 패키징 포함을 필요한 범위에서 갱신해.
제3자·기여 코드의 권리를 임의 재부여하지 말고 확인 불가 사항은 구분해.
현 바이너리별 필요한 contrib 소스·patches·빌드 지시·고지의 대응을 채우고,
재현 가능한 source sidecar와 manifest/해시·제공 절차를 준비해.
일반 upstream 링크나 일부 archive만으로 전체 대응 소스 완료를 선언하지 마.
모든 의존성에 GPL 소스 제공 요건을 일괄 적용하지 마.

완료 조건:
선택한 라이선스와 적용 범위/근거, 실제 고지·필요 소스 제공물,
남은 차단 항목이 저장소에서 분명하고 영향 검증 결과가 기록돼야 한다.
패키징 변경 시 정확한 SHA의 Windows CI와 실제 ZIP 내 LICENSE/고지 포함,
원문 byte/manifest·소스 묶음 무결성을 검증해.
CURRENT_STATE/TASKS와 관련 기준 문서를 갱신해 검토 PR로 제출해.
원문/빌드 정보 확보 불가 시 확인한 범위와 정확한 누락·재개 조건을 남겨.

제품 기능·DB/API·감상/삭제/종료 정책·SDK/엔진/번들은 변경하지 마.
MIT를 유지하려는 이유로 엔진 교체·직접 native 빌드·플러그인 제거를 하지 마.
클린 PC/NAS/RaiDrive/AVI·기존 수동 미검증과 comic.cbz 잠금 원인 미확정을 유지해.
직접 병합·공개 Release/tag·T19 VSR 착수는 하지 마.
```

클린 Windows PC 점검은 독립적으로 병렬 가능하다. 공유 상태 문서는 동시에 편집하지 않고 결과를 인계한다.

## T00 — 초기 기반 정리

- 목적: 기준 문서와 최소 WPF 셸 준비.
- 담당/상태: Astra / 완료.
- 선행: 없음.
- 범위/수정 영역: 루트 문서, docs, App, 솔루션.
- 완료 조건/검증: 요구사항/미확정 분리, 소스 참조 정합성 확인. 빌드 검증은 T01로 명시.
- 수정하지 말아야 할 영역: 제품 기능·DB·엔진 구현.

## T01 — Windows 빌드 및 셸 실행 확인

- 목적: 빈 셸의 실제 개발 가능 상태 확인.
- 담당/상태: Sol / 완료 (사용자 Windows 검증 확인).
- 선행: T00.
- 범위/수정 영역: 솔루션/App의 빌드 관련 부분, README, CURRENT_STATE, TASKS.
- 완료 조건/검증: Windows x64/.NET 10에서 restore·Release build 성공, 빈 창 실행·닫기 확인, 오류 시 기반 파일만 최소 수정.
- 현재 검증: .NET 10 SDK 설치 및 최신 main 검증 안내 후 사용자가 restore·Release build·빈 창 실행·X 종료에 “문제 없음”으로 확인했다. 에이전트 직접 실행은 아니며 상세 SDK/로컬 HEAD/성공 로그는 미제공. CURRENT_STATE.md의 근거를 따른다.
- 수정하지 말아야 할 영역: DB·패키지 추가·UI 기능·설계/제품 정책.

## T02 — 데이터와 감상 세션 계약 설계

- 목적: 랜덤·기록·파일 상태의 구현 기준 확정.
- 담당/상태: Astra / 계약 완료 및 main 통합.
- 선행: T00; D01/D02 확정·위임 정책 적용. T01 완료를 설계 착수 조건으로 요구하지 않음.
- 범위/수정 영역: ARCHITECTURE, DATA_AND_RANDOM_POLICY, DECISIONS, TASKS, CURRENT_STATE 및 계약 영향을 받은 상세 문서.
- 완료 조건/검증: 동일 파일/다중 분류 의미, 기간 경계, 이전/다음·열기 실패·삭제/DB 실패 상태표, 설정 저장 및 SQL 스키마/마이그레이션, 공통 계약과 Core 분리 필요성 문서화; 미결정 범위는 차단.
- 수정하지 말아야 할 영역: 제품 코드/솔루션/패키지 변경, T14의 트레이·전역 키·종료 상세 설계.

## T03 — SQLite 저장 기반

- 목적: 승인된 데이터 계약을 저장 가능하게 구현.
- 담당/상태: Astra / 완료 (PR #4 main 통합).
- 선행: T01 완료 및 T02 계약 확정.
- 범위/수정 영역: App 내부 SQLite 직접 접근·v1 모델/마이그레이션·설정 저장·CommitVisit/삭제 정리 트랜잭션, 실제 Core 및 테스트 프로젝트.
- 완료 조건/검증: 새 DB 초기화·재실행·트랜잭션 실패/롤백 및 이력/진행/존재 분리 검증; 확정 패키지 버전 기록; DATA_AND_RANDOM_POLICY §8의 T03 제약·멱등성·migration 사례 통과. 삭제 OS/저널 구현은 T12에 남김.
- 실제 검증: Windows x64/.NET SDK 10.0.400에서 복원·Release 빌드(경고/오류 0), Core 20개·SQLite 13개 시나리오 및 빈 창 실행/닫기/재실행 성공. CURRENT_STATE의 실행 링크 참조.
- 승인 보완: 동일 VisitId payload 검증을 위한 VisitCommit 검증값 테이블을 사용자 승인으로 v1에 추가. 나머지 T02 정책 유지.
- 수정하지 말아야 할 영역: 승인 보완 외 스키마 의미 재결정·뷰어·트레이.

## T04 — 분류와 소스 폴더 UI

- 목적: 분류와 다중 소스 폴더 편집.
- 담당/상태: Sol / 완료 (PR #9 main 통합 완료).
- 선행: T03.
- 범위/수정 영역: 분류 화면/ViewModel 및 확정 데이터 API 연결.
- 완료 조건/검증: 분류 생성/수정·타입·소스 폴더/하위 포함 저장 후 재시작 확인; 중복/타입 변경은 T02 정책 준수.
- 자동 검증: Windows Server 2025 x64/.NET SDK 10.0.400 Actions 실행 34174712538에서 restore·Release build 경고 0/오류 0, Core 20개·기존 SQLite 13개·T04 3개 시나리오, 앱 창 실행/닫기 2회 통과. 재시작 영속성, 중복 소스 옵션 비덮어쓰기, 중첩 허용, 소스 제거 시 항목/기록 보존, 빈/항목 존재 분류 타입 변경, 저장 실패 rollback을 확인했다.
- 사용자 Windows UI 검증: 2026-09-09 제공된 절차에 따라 분류 생성·이름/활성/Comic·Video 타입 편집, 여러 소스 추가·수정·제거, 소스 활성/하위 폴더 포함, 중복 소스 기존 옵션 보존, 중첩 소스 허용, 저장 후 앱 재시작 영속성을 실제 입력/클릭으로 확인했고 사용자가 “모두 정상”으로 보고했다. 항목이 존재하는 분류의 타입 변경 제한은 위 자동 시나리오 결과를 함께 사용한다. T09의 잔여 검증 생략 승인은 T04에 적용하지 않았다.
- 잔여 검증에서 새 T04 문제는 발견되지 않아 제품 코드는 추가 수정하지 않았다.
- 수정하지 말아야 할 영역: DB 스키마·랜덤·미디어 엔진.

## T05 — 라이브러리 최초 및 수동 스캔

- 목적: 실제 파일을 인덱스에 반영.
- 담당/상태: Sol / 완료 (PR #12 main 통합 완료).
- 선행: T03/T04.
- 범위/수정 영역: 활성 소스 최초/수동 스캔, 진행·취소 최소 UI, 확정 데이터 API 연결.
- 구현: docs/DECISIONS.md의 Comic `.zip/.cbz`, Video `.mp4/.mkv/.avi/.webm/.mov/.wmv/.m4v/.ts`만 마지막 확장자 대소문자 무시로 수집한다. 하위 포함·중첩 소스 중복 방지·정규화 Path/PathKey·분류별 상태 분리를 유지하고 기존 `ApplyObservedItems`로 성공 관찰 결과와 확정 Missing만 원자 반영한다. 접근 거부·오프라인·취소·부분 실패, 비활성/제거 소스, reparse/대소문자 구분 미지원 범위는 물리 부재로 추정하지 않는다.
- 자동 검증: PR #12 헤드 `2b84ece3a57971167735dddcbc4ebbb27a92ceda`에서 Windows Actions `T05 library scan verification` 실행 34351854763 성공. 최초/재스캔, 중첩/하위 포함, 대문자·비대상/자막·이중 확장자 필터, 다중 분류, 확정 Missing, 소스 비활성/제거, 이동/재등장/내용 교체, 취소, 접근 거부, 부분 실패, reparse, Windows case-sensitive directory 거부를 테스트용 파일·DB로 검증했다. 같은 헤드의 T03 저장 회귀 34351854659 및 T09 영상 회귀 34351854664도 성공했다.
- 사용자 Windows UI 검증: 분류/테스트 소스 구성, 수동 스캔 실행·완료, 소스 활성 OFF 시 기존 상태 유지 등 실제 조작 가능한 항목을 통과했다. 현재 T05 UI에는 파일 목록/Missing 표시가 없어 재시작 후 개별 인덱스·Missing을 화면으로 직접 확인하는 항목은 사용자 수동 검증 불가였고 자동 DB 검증을 근거로 한다. 테스트 데이터가 작아 취소 버튼은 너무 빨리 완료되어 수동 재현하지 못했으며 취소 시 DB 미반영은 Windows 자동 시나리오로 검증했다.
- 병합 검토 보완: 없는 소스 루트를 Missing으로 확정하기 전에 드라이브부터 기존 상위 경로의 reparse/대소문자 구분 여부를 검사한다. 미지원 상위 경로 아래 없는 소스는 상태를 보존하며 정상 경로의 실제 부재는 Missing으로 반영한다. 코드 `50e68dc9f2fe2de6697e7abf91c625976807befc`의 회귀 사례를 포함한 [T05 Windows 검증 34354089140](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/34354089140), [T03 저장 회귀 34354089195](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/34354089195), [T09 영상 회귀 34354089151](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/34354089151)가 성공했다. 기존 사용자 수동 검증과 미재현 범위는 유지한다.
- 사용자 요청에 따라 위 자동 검증과 수동 확인을 합쳐 T05 완료 처리한다. 파일 목록 UI는 T17 범위이며 T05에 추가하지 않는다.
- 수정하지 말아야 할 영역: 자동 감지·재식별 알고리즘 확대·DB 정책·파일 삭제·만화/영상/자막·트레이 기능.

## T06 — 랜덤 및 Pending 세션 핵심

- 목적: 일관된 랜덤 선택과 1회 기록 처리.
- 담당/상태: Astra / 구현·Windows 자동 검증 완료 (PR #13 main 통합 완료).
- 선행: T02/T03/T05; D01.
- 범위/수정 영역: 랜덤/세션/기록 서비스와 정책 테스트.
- 완료 조건/검증: 최근 기간 경계·혼합 분류·영구 제외·세션 중복·Back/Forward·후보 소진·이번 제외·열기 실패·삭제 성공/실패를 테스트; 과거 이력 보존; §8 T06의 Busy/늦은 결과/저장 실패/한도 사례 통과.
- 실제 검증: 코드 `381b9c4`의 Windows x64/.NET SDK 10.0.401 Actions 34423475169 성공. Release 빌드 경고 0/오류 0, Core 후보/방문/한도와 SQLite 연결 T06 10개 시나리오 및 Core/Data/T04/스캔 회귀 통과. 사용자 수동 확인이나 실제 공통 감상 화면 검증은 아니며 T11 연결은 미구현이다.
- 구현/API: Core `CandidatePolicy`/`SessionPath`, App `SessionCoordinator`, SQLite snapshot/VisitCommit 읽기 확인. DATA_AND_RANDOM_POLICY.md의 T06 구현 절에 T11 소유권·실패 처리·실행 방법을 인계한다.
- 수정하지 말아야 할 영역: 뷰어 렌더링·미확정 기간 완화·생명주기 정책.

## T07 — ZIP/CBZ 페이지 읽기

- 목적: 만화 페이지를 필요한 만큼 읽기.
- 담당/상태: Sol / 완료 (PR #6 main 통합 완료).
- 선행: T01 완료/T02 계약 통합/T03 공유 모델.
- 범위/수정 영역: 압축 엔트리·페이지 공급 구현 및 자연 정렬 테스트.
- 완료 조건/검증: 1/2/10 및 내부 폴더 정렬, 빈/손상 압축 결과, 페이지 스트림 해제, 전체 추출 없이 현재 페이지 읽기.
- 실제 구현/검증: .NET `ZipArchive`로 ZIP/CBZ의 이미지 엔트리를 내부 경로 포함 자연 정렬하고 0-based 페이지별 스트림을 필요 시 제공한다. 빈 압축·이미지 없음·손상·지원하지 않는 암호화·취소를 구분하며, 페이지/압축 Dispose와 취소 후 파일 잠금 해제를 Windows x64/.NET SDK 10.0.400에서 검증했다. T07 workflow 34174996255 및 같은 헤드의 T03 회귀 workflow 34174996314가 성공했다. 압축 Opened는 감상 Ready가 아니며 시작 페이지 디코딩은 T08에 남긴다.
- 수정하지 말아야 할 영역: 렌더링·세션·추가 압축 포맷.

## T08 — 만화 표시와 조작

- 목적: 자체 만화 감상 화면 완성.
- 담당/상태: Sol / 완료 (PR #10 구현·Windows 자동 검증·사용자 Windows 수동 검증 완료, main 통합 완료).
- 선행: T07; D06; T02 계약.
- 범위/수정 영역: 만화 View/ViewModel·SkiaSharp 렌더링.
- 완료 조건/검증: 페이지/두 페이지/세로 스크롤·읽기 방향·확대/맞춤·고품질 리샘플링을 실파일 확인; 인접 캐시 제한 및 파일 전환 후 리소스 해제 검증.
- 실제 구현/자동 검증: T07 `ComicArchive` 위에 시작 페이지 디코딩 후 Ready인 준비/활성 분리, 한/두 페이지·세로 연속, LTR/RTL, 원본/창/폭/높이 맞춤·10~800% Custom 확대·팬, SkiaSharp 4.151.2 Mitchell cubic 렌더링, 앞 1/뒤 2 프리로드와 256 MiB LRU를 구현했다. 비 seek ZIP 엔트리는 한 페이지 단위 MemoryStream으로 완전히 복사한 뒤 디코딩하고 동일 ZipArchive 엔트리 읽기는 직렬화한다. WPF 출력은 WriteableBitmap/픽셀 버퍼를 재사용하고 리사이즈는 40ms 디바운스한다. Windows Server 2025 x64/.NET SDK 10.0.401 Actions 실행 34320005257에서 restore·Release build 경고 0/오류 0, 시작 페이지 Ready, 손상 이미지 실패/잠금 해제, 진행 복원, LTR/RTL, 취소 시 기존 활성 보존, 17×2048² 큰 압축의 캐시 퇴출, 종료 잠금 해제 및 기존 T07 24개 회귀가 통과했다. 자동 검사에서 발견한 pre-cancel `TaskCanceledException` 노출은 `Cancelled` 결과로 수정 후 재검증했다.
- 실제 사용자 Windows 검증: 만화 뷰어 진입, 실 ZIP/CBZ 전체 표시, 한/두/세로 모드, 맞춤 변경, 리사이즈 체감 성능, 후반 페이지 진행을 확인했다. 수동 검증 중 창 초기 선택 이벤트 NRE, 비 seek 스트림 부분 디코딩, 진단 I/O/연속 렌더 지연, 프리로드 동시 ZIP 읽기로 인한 후반 페이지 부분 디코딩을 발견해 T08 범위에서 수정했고 최종 확인에서 추가 문제 없음으로 확인했다. 별도 DPI 재검증은 하지 않았으나 사용자 환경은 DPI 1.5였으며 파일 잠금 해제는 자동 검증 근거를 유지한다.
- 최신 헤드 `694aaa85d4f1a9503a7982f452c5174504036136`에서 T07 comic archive verification `34346329699`, T09 video native verification `34346329821`, T03 storage verification `34346329702`가 모두 성공했다.
- D06: 기본 한 페이지·LTR·창 맞춤·Ctrl+휠 확대·일반 휠 이동/세로 스크롤·왼쪽 드래그 팬·Mitchell 고품질·앞1/뒤2/256 MiB LRU로 docs/DECISIONS.md에 확정.
- 수정하지 말아야 할 영역: AI 확대·랜덤/기록 정책·영상.

## T09 — LibVLC 영상 기반 검증 및 통합

- 목적: 영상 엔진 수명과 공통 계약을 검증.
- 담당/상태: Astra / 완료 (사용자 승인으로 잔여 수동 검증 생략, PR #8 main 통합 완료).
- 선행: T01 완료/T02 계약 통합/T03 공유 모델.
- 범위/수정 영역: 영상 엔진 구현·WPF 호스트·필요 패키지.
- 원래 완료 검증 범위: Windows MP4/MKV, 기본 조작·트랙·HW, 중첩 UI·전체화면·해제 후 파일 잠금 및 네이티브 버전.
- 실제 자동 검증: 844d8a0 Windows 영상/저장 회귀 통과. 사용자 실파일 MP4/MKV 각 3회 프로브 정상 완료, 장치 있는 경로·준비 실패·취소·토큰·끝 복원·해제·복사본 이동/삭제 통과.
- 실제 사용자 확인: 장치 없음/재연결, 끝 복원/재생, 전체화면/중첩, 일반·소프트웨어 재생/실제 HW, 자동 테스트 응답 없음 해소.
- 완료 승인: 사용자가 “나머지 부분은 패스하고 T09 마무리 해”로 남은 수동 검증을 생략했다. 누출/재생 중 현재 보존·실패 시 UI·전체 조작/내장 트랙·반복/준비 중 종료·별도 DPI·HW 실패 fallback은 미검증으로 남기며 통과로 표기하지 않는다.
- 장치 부재 영상 전용과 끝 위치 완료 상태 복원은 승인된 T02 예외다. PR #8 main 통합으로 T09 자체의 T10/T11 선행 차단을 해제했다. 다른 선행 Task/결정은 유지한다.
- 수정하지 말아야 할 영역: VSR·임의 엔진 교체·트레이. T10/다른 Task로 진행하지 않는다.
- 상세 결과와 인계: docs/VIDEO_ENGINE_VALIDATION.md. 다른 Task 상태/결과는 변경하지 않는다.

## T10 — 외부 SRT/SMI 자막

- 목적: 한글 외부 자막 표시.
- 담당/상태: Sol / 완료 (PR #11, 사용자 Windows 확인; 수동 검증 2·3·5 승인 생략).
- 선행: T09; D07 자막 결정.
- 범위/수정 영역: 영상 자막 연결 및 관련 UI.
- 완료 조건/검증: UTF-8 SRT·한글 SMI의 인코딩/싱크 실파일 검증; 수동 로드 및 확정된 자동 선택 확인; 자막 실패와 영상 실패 구분.
- 구현: D07 기본값에 따라 같은 폴더의 정확 기본 이름 또는 점 접미사 SRT/SMI를 검색하고 `정확 SRT → 정확 SMI → 접미사 SRT → 접미사 SMI` 순으로 첫 후보를 자동 선택한다. UTF-8 SRT, UTF-8/CP949(EUC-KR 호환 범위) SMI를 지원하고 CP949/EUC-KR SMI는 영상 수명에 묶인 UTF-8 임시 SMI로 변환한다. 기존 활성 MediaPlayer에 자막을 추가하며 영상 Media/MediaPlayer/디코더를 재생성하지 않는다. 수동 로드·후보 선택·자막 끄기를 검증 UI에 연결했다.
- 실제 자동 검증: Actions 34319687933, Windows Server 2025 10.0.26100 / .NET SDK 10.0.401. 솔루션 Release 빌드 경고 0/오류 0. 자막 없음·복수 후보/우선순위·UTF-8 SRT·한글 CP949/EUC-KR SMI 변환·SYNC 마크업 보존·잘못된 SRT 인코딩 실패 분리·LibVLC 트랙 로드/선택/끄기·pause/Visit 유지·임시 파일/원본 핸들 해제·다음 영상 잔류 방지 통과. 같은 코드의 T03 저장/셸 회귀 34319687867 및 T09 네이티브 회귀 34319687871도 성공했다.
- 실제 사용자 확인: 한글 자막 재생, 자막 변경/선택, 자막 끄기 등 확인 가능한 UI 동작 정상.
- 완료 승인: 수동 검증 2(UTF-8 SRT 한글 표시와 타임코드), 3(CP949/EUC-KR SMI 한글 표시와 `<SYNC>` 시점), 5(손상/잘못된 인코딩 자막 실패 후 현재 영상 유지)는 사용자 환경에서 테스트 불가하여 사용자가 생략하고 T10 완료를 승인했다. 해당 항목은 미검증이며 통과로 표기하지 않는다.
- 수정하지 말아야 할 영역: ASS 등 추가 형식·엔진 교체·기록 정책.

## T11 — 공통 감상 UI와 진행 위치 연결

- 목적: 랜덤 선택부터 만화/영상 전환까지 연결.
- 담당/상태: Astra / 완료 — 기본 동작 사용자 확인, 어려운 수동 검사 생략·미검증 (PR #14 main 통합 완료).
- 구현·검증 절차: docs/T11_VIEWING_VALIDATION.md. 자동 결과와 수동 결과를 구분하며 완료/통합 전 후속 Task는 착수하지 않는다.
- 선행: T06/T08/T09; T02 이어보기 계약.
- 범위/수정 영역: 공통 감상 호스트·진행 저장·즐겨찾기/제외 UI.
- 완료 조건/검증: 만화→영상→이전/다음, 이번 제외→다음에서 과거 기록 보존, 즐겨찾기/영구 제외 의미, 페이지/재생 위치의 독립 저장 검증.
- 수정하지 말아야 할 영역: 삭제 구현·트레이·데이터 정책 임의 변경.

- 사용자 AVI/AC3 무음: AVI AVFormat 수정(`5dc6cab`)과 Windows 자동 검사 통과 유지. 실제 제품 Windows 세션 음소거 확인 후 사용자가 비활성 창 자동 음소거 프로그램 사용을 알렸으며 2026-09-19 조사를 보류했다. 영상별 차이/실제 소리 해결은 미확정. 기본 동작 확인 및 수동 생략 범위는 아래 최종 검증 정리를 따른다.

- 다음 전환 지연 보완(`5519fb6`): 준비 안내를 전환 전에 표시하고, 이미 시작 위치가 디코딩된 경우 pause/위치 재확인 후 중복 0초 seek를 생략한다. Windows T11/T09/T03/T07/T10 통과, 사용자는 업데이트 후 다음 전환 대기 시간·준비 안내에 문제 없음을 확인했다. 다른 T11 수동 항목은 기존 상태를 유지한다.


## T11 최종 검증 정리 (2026-09-19)

사용자는 ‘테스트 하기 힘들거나 불가한 부분 제외하고 기본적인 작동은 확인했어’라고 보고했다. 기본 동작은 사용자 확인 완료로, 어렵거나 불가능한 추가 수동 검사는 사용자 보고에 따라 생략·미검증으로 남기고 T11 구현/검증을 마무리한다. 항목별 결과가 별도로 제공되지 않았으므로 이전 수동 표 전체를 통과로 바꾸지 않는다. 준비 실패/취소·누출 등 개별 미확인 항목에는 기존 자동 검사 근거만 적용한다. AVI 무음 조사는 보류이며 해결로 표기하지 않는다. 다음 전환 지연 보완은 별도 사용자 정상 확인을 유지한다.

Windows 자동 검증 근거는 코드 `5519fb6225da8e4193f2f358894aa4ade8a7fe55`의 T11 `35417802799`, T09 `35417802748`, T03 `35417802743`, T07 `35417802827`, T10 `35417802745` 성공이다. 이번 변경은 검증 상태 문서만 갱신한다. PR #14 main 통합 완료. 후속 작업은 최신 main을 기준으로 한다.

## T12 — 삭제와 세션 상태 처리

- 목적: 실제 파일 제거와 DB/기록 상태 일치.
- 담당/상태: Astra / 완료 (PR #16 main 통합 완료, 잔여 수동 검증은 기본 완성 후 실사용으로 이관).
- 선행: T11; D05.
- 범위/수정 영역: 삭제 확인 UI·파일 작업·세션 연동.
- 완료 조건/검증: 휴지통/영구삭제/취소, 파일 잠금·권한 실패, 삭제 성공 후 DB 실패 복구, 새 기록 억제와 이전/다음 검증; 테스트용 파일만 사용; §5 저널/격리/성공 불명 확인 절차와 §8 T12 실패 지점별 재시작 검증.
- 수정하지 말아야 할 영역: 기존 사용자 미디어를 테스트로 삭제·삭제 기본값 임의 선택.

- 완료 승인(2026-09-21): 사용자 지시에 따라 남은 수동 테스트는 기본 완성 후 실사용 중 진행하도록 분리하고 T12를 완료 처리한다. 자동 검증 통과 근거는 유지하고 수동 미검증은 통과로 바꾸지 않는다. PR 병합과 후속 Task 착수는 별도다.
- 구현/API·복구 경계·자동/수동 절차: docs/T12_DELETION_VALIDATION.md. T14 PR #15 변경은 별도 보존하며 직접 병합하지 않는다.

## T13 — 일반 단축키와 전체화면 UX

- 목적: 감상 중 키보드 접근과 전체화면 컨트롤 연결.
- 담당/상태: Sol / 구현·Windows 자동 검증 완료 (PR #20 main 통합), 수동 미검증.
- 선행: T11/T12; docs/SHORTCUTS_AND_TRAY.md의 T13 로컬 키 배정 확정.
- 범위/수정 영역: 공통/만화/영상 입력 및 화면 컨트롤.
- 완료 조건/검증: 페이지·탐색·볼륨·즐겨찾기·삭제·이전/다음·전체화면에서 명령 일관성, 입력 필드 충돌·컨트롤 숨김 확인.
- 구현: 활성 공통 감상 창에서 확정된 로컬 키를 기존 UI 명령 경로로 연결했다. 입력 컨트롤/IME/모달·Busy·disabled/quarantine 게이트, 키 자동 반복, 기존 만화 표시 모드/확대와 영상 재생·탐색·볼륨 범위를 보존한다. 전체화면은 borderless/maximized이며 3초 유휴 후 컨트롤을 숨기고 마우스/키 활동으로 다시 보인다. Esc 일반 상태는 창 닫기·앱 종료·숨김을 하지 않으며 T16 PrivacyWindows 숨김/복원 뒤 전체화면 상태를 보존한다.
- 실제 Windows 자동 검증: 코드 `2e633372211839cc55abc7e60178ab3f443c1d97`, Windows Server 2025 10.0.26100 x64 / .NET SDK 10.0.401. T11 전체 viewing workflow와 T03/T07/T09 회귀가 성공했다. T13 시나리오는 favorites/history repeat, comic page/zoom/fit, TextBox/ComboBox/ListBox/Slider/IME, modal/Busy/SaveFailed, fullscreen 공통·만화·영상 컨트롤 자동 숨김/복원, privacy hide/restore/Esc, Space/seek/volume/mute, Delete quarantine/반복/취소/테스트 복사본 1회 삭제를 검사했다. 상세 실행 링크·재시도 이력 및 수동 미검증 범위는 docs/T13_VIEWING_SHORTCUTS_VALIDATION.md.
- PR: [#20 T13 일반 감상 단축키와 전체화면 UX](https://github.com/danhk0612/Random_Multimedia_Manager/pull/20). main 통합 완료 (`d7504b4`).
- 수정하지 말아야 할 영역: 전역 키·종료/숨김·기록 정책.

## T14 — 프로그램 생명주기 정책과 상태 설계

- 목적: 종료·숨김·복원·트레이의 공통 정책 확정.
- 담당/상태: Astra / 설계 완료, PR #15 main 통합.
- 선행: T11; D03/D04.
- 범위/수정 영역: SHORTCUTS_AND_TRAY, ARCHITECTURE, DECISIONS, TASKS.
- 완료 조건/검증: 완료. docs/SHORTCUTS_AND_TRAY.md에 기본 창/트레이·Ctrl+Shift+H·Quick Hide·정상 종료 순서, SaveFailed/CommitUnknown/해제 실패, Opening/Active/DB/T12 상태표와 T15/T16 구현·Windows 검증 경계를 확정했다. T12 통합 경계 대조 완료. docs/SHORTCUTS_AND_TRAY.md §6을 따른다.
- 수정하지 말아야 할 영역: 기존 감상/기록 의미 변경·미승인 기능·생명주기 기능 일괄 구현.

## T15 — 트레이 및 창 동작

- 목적: 확정된 트레이/창 생명주기 구현.
- 담당/상태: Astra / 구현·Windows 자동 검증 완료 (PR #17 main 통합), 사용자 Windows 확인 대기.
- 선행: T14 통합 및 T12 통합 경계 대조 완료.
- 범위/수정 영역: Windows 트레이·창 관리·기존 저장 경계를 지키는 최소 정상 종료 연결. 상세 단계 경계는 docs/SHORTCUTS_AND_TRAY.md §7.
- 완료 조건/검증: 시작/최소화/닫기/복원·메뉴·종료·중복 요청을 확정 정책대로 Windows 확인.
- 구현/API·자동 검증과 잔여 수동 확인: docs/T15_LIFECYCLE_VALIDATION.md. DB/삭제 계약·T16 범위는 보존한다.
- 수정하지 말아야 할 영역: 전역 키·Quick Hide·빠른 종료 전체 구현(T16), DB 스키마/삭제 계약/기록 의미 변경, Windows 자동 시작 등록·미확정 메뉴 추가.

## T16 — 빠른 숨김·음소거·종료

- 목적: 빠른 프로그램 수준 동작 구현.
- 담당/상태: Astra / 구현·병합 전 복원 수단 보완 및 Windows 자동 검증 완료 (PR #18 main 통합), 사용자 수동 미검증.
- 선행: T14/T15.
- 범위/수정 영역: 키 등록·모든 창 상태·미디어·종료 조정.
- 완료 조건/검증: 전체화면/다중 창/기존 pause·mute/등록 실패/숨김 중 창 생성/반복 입력/DB 작업 중 종료를 확정 상태표대로 검증.
- 병합 전 보완: 실제 복원 키+트레이 동시 가용 시만 숨김, 미충족 시 화면/mute 유지 일반 정상 종료, 독립 초기화와 숨김/종료 차단·재시도 중 복원 키 유지, 최종 해제 순서 및 복합 실패 회귀를 적용한다.
- 구현·검증·남은 사용자 확인: docs/T16_QUICK_ACTIONS_VALIDATION.md. 기존 T15 수동 미검증을 통과로 변경하지 않는다. PR #18 main 통합으로 T17 착수 기준을 충족했다.
- 수정하지 말아야 할 영역: 별도 강제 Kill 등 미승인 종료 방식.

## T17 — 최소 라이브러리 탐색 및 파일 정보

- 목적: 분류별 파일 탐색과 정리 보조.
- 담당/상태: Sol / 구현·Windows 자동 검증 완료, PR #19 main 통합 완료.
- 선행: T11; T02 수동 방문 계약. T12/T15/T16 통합된 최신 main을 사용한다.
- 범위/수정 영역: 라이브러리 화면·파일 정보·탐색기 연결.
- 완료 조건/검증: 파일명 검색·즐겨찾기/제외/감상 필터·수동 열기·정보/경로 열기 검증; 메인 랜덤 흐름 유지.
- 수정하지 말아야 할 영역: 고급 태그·통계·기록 초기화·DB 변경.
- `task/t17-library-browser` / PR #19는 T16 PR #18 통합 후 최신 main에서 시작했다. 기존 snapshot/progress API와 ViewingWindow의 Run/Navigate/SessionCoordinator 수동 열기를 재사용하며 DB 스키마·공통 세션 계약·저장/세션/삭제/숨김/종료 의미는 변경하지 않았다.
- Windows x64 10.0.26100 / .NET SDK 10.0.401 Release 검증 커밋 `5d4a33d84ae44fa5a134fc886097ed5b631e1295`: [T11 WPF/세션·만화/영상/자막 통합 36397417863](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/36397417863), [T03 저장·시작/종료 36397417840](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/36397417840), [T06 세션 36397417902](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/36397417902), [T09 영상 36397417777](https://github.com/danhk0612/Random_Multimedia_Manager/actions/runs/36397417777) 모두 성공했다. Release 빌드 경고 0·오류 0.
- 자동 검증은 분류/검색/즐겨찾기·랜덤 제외·감상/미감상·Missing·정보·진행 위치, 저장 상태 무변경, 한글/공백 Explorer 인수와 인덱스 후 파일 제거 차단, 최근 감상·제외·비활성 분류 수동 열기, 정상 방문 저장·Forward 보존·동일 ItemId no-op, 종료 중 열린 라이브러리 모달까지 다룬다. Explorer UI의 실제 프로세스/창 표시와 사람의 Windows UI 조작은 미검증이다. T15/T16 등 과거 수동 미검증은 유지한다.
- 구현·검증·남은 사용자 확인: docs/T17_LIBRARY_BROWSER_VALIDATION.md. PR #19 main 통합 완료. 사용자 수동 미검증은 유지한다.

## T18A — 변경 감지와 경로 상태 갱신

- 목적: 외부 파일 변경과 라이브러리 정합성 유지.
- 담당/상태: Astra / PR #21 main 통합 완료 (`7fb2ad4`), 네트워크 설계 PR #22 main 통합 (`2959391`), D10~D12/D14~D16 승인 완료. T18A-1 경로·저장 기반 구현·Windows 자동 검증 완료(PR #23, main 통합 완료); T18A-2 PR #24 구현·보완·Windows 자동 재검증 완료/main 통합 완료; T18A-3 PR #25 구현·성능 보완·Windows 검증 완료/main 통합 완료; T18A-4 PR #26 구현·보완 검증 완료/main 통합 완료, T18A-5 PR #27 구현·Windows 자동 검증 및 문서 복원 확인, main 통합 완료 (0629106); T18A-6 PR #28 자동 검증/실물 점검표 인계 및 반복 스캔 검사 보완 확인·main 통합 완료 (e850a64).
- 선행: T05/T12; T02 식별 계약.
- 범위/수정 영역: 변경 감지·스캔·경로 추가/Missing 갱신(이동 상태 승계 없음).
- 완료 조건/검증: 추가/삭제/이름변경·이벤트 중복/누락 뒤 재스캔, 잘못된 기록 병합 방지, 시작 검증 옵션 확인.
- 수정하지 말아야 할 영역: 미승인 fingerprint/자동 병합·데이터 의미 변경.

## T18 — Windows 배포 및 통합 검증

- 목적: 재현 가능한 초기 제품 배포.
- 담당/상태: Astra / PR #29 검토 패키지 및 SDK/CI 보완 확인·main 통합 완료 (09eb08f). 최초 SHA `2599f48`의 CI 6개 및 보완 SHA `61a98bb`의 CI 9개 최종 success(통합 attempt 1 실패/2 성공 보존). 공개 배포·라이선스·native 소스 제공·깨끗한 PC 확인은 대기; 결과는 docs/T18_DISTRIBUTION_VALIDATION.md. `task/t18-release-readiness`에서 가능한 제3자 자료/부분 소스·고지 정리 완료·PR #30 main 통합 완료 (951d7cd). 보완 SHA `2b9ad56`의 T18 CI `38195206459` 최초 성공 및 ZIP license 원문 11개 byte 일치 확인. 실제 GPL FFmpeg 증거로 공개 배포 차단 유지; full contrib 소스/조건·앱 라이선스·깨끗한 PC 미완료.
- 선행: T10~T13/T15~T17/T18A; D08.
- 범위/수정 영역: 패키징·배포 안내·통합 검증.
- 완료 조건/검증: 깨끗한 Windows에서 실행, 네이티브 파일 포함/재배포 조건 확인, 전체 랜덤→감상→정리 흐름·파일 실패·DB 재시작 검증, 미구현/제약 명시.
- 수정하지 말아야 할 영역: 업데이트 서버·백업 기능·범위 확대.

### 완료된 작업 지시문 — T18 배포 방식 선택안 검토 (PR #31 통합)

```text
Random_Multimedia_Manager의 T18 배포 방식 선택안만 고성능 Work로 검토해.
최신 main의 AI_WORKFLOW.md, PROJECT.md, REQUIREMENTS.md, ARCHITECTURE.md,
CURRENT_STATE.md, TASKS.md, docs/DECISIONS.md의 D08,
docs/T18_DISTRIBUTION_VALIDATION.md와 packaging/release-readiness/README.md를 읽어.
PR #30은 951d7cd로 통합됐다. task/t18-distribution-options 브랜치에서 시작해.

목적:
사용자가 앱 라이선스와 배포 경로를 선택할 수 있는 구체적인 비교안을 완성한다.
기존 자료 수집을 반복하거나 T18 전체 완료/공개 가능을 선언하지 않는다.

범위:
1. 현재 번들 유지, 검증된 LGPL native 번들 확보, 외부 libVLC 설치/연결의
   세 경로를 비교한다. 최신 공식 원문과 실제 후보 artifact의 버전·출처·해시,
   플러그인/링크된 코드 근거를 구별한다. 이름이나 NuGet LGPL metadata만으로 판정하지 않는다.
2. 각 경로의 고지/대응 소스 잔여, 사용자 설치 부담, 오프라인 실행,
   현 LibVLCSharp 호환성, 코덱·SRT/SMI·하드웨어 디코딩 회귀,
   앱 라이선스 선택과의 관계, 유지보수 비용 및 수정 파일 범위를 정리한다.
   외부 연결이 모든 라이선스 문제를 자동 해소한다고 단정하지 않는다.
3. 현재 코드의 native 탐색/초기화/패키징 경계를 읽고 변경 영향을 근거로 적는다.
   후보가 없거나 확인 불가하면 미확인으로 남긴다. 새 번들 제작/교체·기능 구현은 하지 않는다.
4. 근거가 가장 충분한 추천 경로 한 개와 대안, 사용자에게 필요한 최소 결정 질문을 만든다.
   법적 의무, 보수적인 내부 검토 기준, 단순 미확보 빌드 정보를 구분한다.
   모든 의존성에 같은 소스 제공 요건을 임의 적용하지 않는다.
5. 기존 release-readiness/README.md에 비교안을 통합하고 CURRENT_STATE/TASKS를 갱신한다.
   후속 구현이 필요하면 목적·범위·완료 조건·금지 영역·선행 사용자 결정을 작성한다.
   결과는 검토 PR로 제출한다.

완료 조건:
세 경로의 근거/제약/실제 변경 영향, 추천과 미확정 사항,
사용자 선택 이후 실행할 작업이 저장소만으로 이해된다.

금지:
앱 LICENSE/권리 부여를 임의 확정하지 않는다.
제품·DB/API·감상/삭제/종료 정책·SDK/의존성 버전·번들을 변경하지 않는다.
대량 소스 재수집이나 자체 native 빌드에 착수하지 않는다.
기존 comic.cbz 잠금 원인 미확정, NAS/RaiDrive·원격 휴지통·AVI와
깨끗한 Windows PC 미검증 상태를 보존한다.
직접 병합·공개 Release/tag·T19 VSR 착수는 하지 않는다.
```

깨끗한 Windows x64 PC/VM 점검은 위 문서 검토와 병렬 가능하다. 기존 T18 점검표와 정확한 검토 artifact를 사용하고, 사전 SDK/runtime/VLC 설치 여부를 확인한다. 설치 제거를 요구하지 않으며 단순 새 계정은 깨끗한 PC의 근거가 아니다. 같은 상태 문서를 동시에 편집하지 말고 결과를 인계한다.

### T18 잔여 자료 정리 결과 — 공개 배포 차단 유지

- 기준 main `163f88f`, 검토 artifact `11703665480` / 코드 SHA `61a98bb5f51a0aa997ab37429e00cee3be18a4cf`를 재다운로드·전체 manifest 검증했다. 원문·부분 소스 archive 4개와 exact native/지원 파일·plugin hash, 재현/제공 절차는 [packaging/release-readiness/README.md](packaging/release-readiness/README.md)를 따른다. 이전 artifact/검증/실패 이력은 보존한다.
- **추가 차단 근거:** 실제 LGPL metadata 번들의 avcodec/swscale 6개 파일에서 GPL FFmpeg 증거를 확인했다. 앱 자체 라이선스 사용자 선택, GPL 조건을 충족하는 배포 방식 또는 검증된 LGPL native 번들 전환의 별도 검토가 필요하다. 임의 앱 LICENSE·엔진/번들 교체는 하지 않았다.
- source revision/ID·checksum이 일치한 자료와 full corresponding source를 구별한다. contrib 전체/patch/build provenance/per-file 고지·source sidecar는 미완료다. 선택 전에 가능한 제3자 자료 정리는 완료했으며 공개 가능 상태로 승격하지 않는다.
- 깨끗한 Windows PC는 접근 없어 기존 점검표 미검증. comic.cbz 잠금 원인 미확정·동일 SHA 재실행 이력, NAS/RaiDrive·원격 휴지통 차단·AVI·기존 수동 미검증·정상 종료 상한 없음 유지. 직접 병합·Release/tag·T19는 금지한다.

## T19 — RTX VSR 기술 검증

- 목적: 일반 플레이어를 유지하며 VSR 실현 가능성 판단.
- 담당/상태: Astra / 후순위.
- 선행: T09/T18; D09 착수 결정.
- 범위/수정 영역: 별도 검증 코드와 검증 결과 문서.
- 완료 조건/검증: 공식 SDK/GPU/드라이버 조건, 현재 출력 결합 가능성·성능/복사비용·색/HDR·일반 재생 복귀 검증; 통합 여부와 별도 구현 Task 제안.
- 수정하지 말아야 할 영역: 초기 엔진 선제 교체·검증 없이 VSR 지원 표기.

## T18A 구현 인계 — T18A-1~6 main 통합 완료

모든 작업은 최신 main의 AI_WORKFLOW 및 DATA_AND_RANDOM_POLICY T18A 전체와 해당 절을 읽는다. D10~D12/D14~D16이 결정되고 이 보완 설계 PR이 main에 통합되었는지 먼저 확인한다. 미충족이면 코드 변경 없이 차단을 보고한다. 아래 순서에 따라 **지정된 하나의 Task만** 진행하고 문서/검증 결과·PR까지 제출하며 직접 병합/다음 Task 착수는 하지 않는다. 완료 문서는 CURRENT_STATE/TASKS의 실제 영향 범위만 갱신한다.

| ID | 담당 | 선행 (main 통합 기준) | 목적·수정 영역 | 완료 조건 | 금지 범위 |
|---|---|---|---|---|---|
| T18A-1 (완료, PR #23 main 통합 완료) | Astra | 보완 설계 통합·정책 결정 | 공통 경로/바인딩·소스 정책 값과 v2 migration/API, v1/v2 저널 읽기 계약; Core, Data, 경로 검증, Journal | N01~N03 저장/정규화/호환, 기존 키·ID·기록 보존. 실제 API/저널 필드를 문서화 | 자동 갱신 실행·원격 삭제 활성화·미디어 엔진 변경 |
| T18A-2 (PR #24 보완·자동 재검증 완료/main 통합 완료) | Astra | 1 | 소스 단위 관찰/증거·단일 scan admission·watcher/예약·IO 등록/drain; Scanning/MainWindow/AppLifecycle | N04~N05/N09~N11 조정자 범위, 감상 중 반영 0·부재 오판 방지·DB 해제 후 접근 0 | 삭제 결과/후보 정책·UI 전체 개편 |
| T18A-3 (PR #25 완료, main 통합 7437e9d) | Astra | 1, 2 | 별칭/광역 격리·원격 결과 분류·recycle capability·저널/대상별 원자 정리; Deletion/Data/SessionCoordinator.Deletion | N07~N09, v1 복구/재매핑/중복 정리, OS 재삭제 0·임의 영구삭제 0 | 추정 별칭 기록 삭제·정상 종료 우회 |
| T18A-4 (PR #26 완료, main 통합 863c86d) | Astra | 1, 2, 3 | 승인된 일시 후보 억제·바인딩 확인, ZIP/영상/자막 지연 IO와 기존 세션/해제 연결 | N06/N09~N12 감상 범위, 한 명령 한 후보·기존 Pending·Ready 보호 | 재생 엔진 교체·본문 선다운로드·새 캐시/클라우드 API |
| T18A-5 (완료, PR #27 main 통합 0629106) | Sol (공통 계약 변경 시 Astra 회송) | 1~4 | UNC/소스 정책 UI, 마지막 관찰/접근 상태, DB 목록·Explorer 비동기 연결; CategoryEditor/LibraryBrowser/Views | N01/N04/N12 UI, 저장 실패 원복·필터/선택 유지·닫힌 창 갱신 없음 | DB/세션/삭제 의미·원격 로그인·UI 전체 재설계 |
| T18A-6 (PR #28 자동 검증/실물 인계 및 반복 스캔 검사 보완 확인·main 통합 완료 (e850a64)) | Astra | 1~5 | Windows 통합·실물 검증 및 지원 한계 인계; 영향 tests/검증 문서 | N01~N12 및 영향 회귀 결과를 오류 주입/실물별 구분. 미실시 항목 명시 | T18 배포·VSR·무관한 수정 |

각 Task는 위 수정 영역 외 파일 변경이 필요하면 공통 계약 영향부터 검토한다. 1에서 저널 구조만 준비하고 원격 삭제는 3의 안전 경계가 완성될 때까지 활성화하지 않는다. 2의 런타임 옵션은 승인값을 API로 검증하며 사용자 설정 UI는 5에서 연결한다. D13 완료 표시는 6 검토 이후 실제 검증한 환경 범위에 한한다.

### 병렬 가능 여부

기본 제품 구현 순서는 **1 → 2 → 3 → 4 → 5 → 6**이다. 번호만 다른 작업을 별도 브랜치에서 동시에 시작하지 않는다. 1은 Core/Data/경로/저널 계약을 확정하므로 제품 작업과 병렬 불가다. 2는 MainWindow/AppLifecycle admission, 3·4는 SessionCoordinator/ViewingWindow 소유권, 5는 같은 UI 진입점을 공유하므로 현재 분해에서는 직렬화한다.

병렬 가능한 범위는 1의 API/fixture 계약 통합 후 **NAS/RaiDrive 테스트 환경 준비·테스트 복사본/시나리오 준비·문서 검토**뿐이다. 해당 작업은 제품 파일/공유 tests entry point/상태 문서를 동시에 수정하지 않는다. 실제 통합 검증은 6에서 한다. 구현 중 API/파일 소유권을 더 세분화해 독립성이 증명되면 Astra가 TASKS를 먼저 갱신하고 병렬 구현을 재배정한다. 이는 이번 설계 작업에서 별도 에이전트 실행을 요구하지 않는다.

후속 시작 시에는 위 공통 절차와 해당 행의 선행/범위/완료/금지 항목 전체를 작업 계약으로 사용한다. 브랜치는 `task/t18a-2-scan-lifecycle`, `task/t18a-3-network-deletion`, `task/t18a-4-network-viewing`, `task/t18a-5-source-ui`, `task/t18a-6-integration`이다. 담당·선행이 바뀌면 구현 전에 이 표를 먼저 재검토한다.

### T18A-2 결과와 후속 기준

검증 코드 `093a3fc`의 Windows Release 및 T03/T05/T06/T09/T11 영향 CI 5개가 통과했다. PR #24는 실제 연결 근거, 소스별 스캔/로컬 watcher/예약, revision·generation 반영 검증, 감상 창 전체 수명 및 편집/복구 배타 제어, Closing 실제 IO drain을 구현한다. API는 DATA_AND_RANDOM_POLICY §7, 오류 주입·실파일·실제 NAS/RaiDrive 미검증은 docs/T18A_2_SCAN_LIFECYCLE_VALIDATION.md를 따른다. T18A-2 결과 당시 원격 삭제/v2 복구(T18A-3), 감상 후보/지연 IO(T18A-4), UNC·정책 UI(T18A-5), 실물 통합(T18A-6)은 미착수였으며 최신 삭제 상태는 아래 PR #25 절을 따른다. PR #24 main 통합을 완료했으며 최신 후속 작업은 위 새 작업 시작 지시문을 따른다.

### T18A-1 결과와 후속 기준

`task/t18a-1-path-storage`에서 경로·바인딩/정책·v2 migration·v1/v2 저널 계약을 구현했다. PR #23의 검증 코드 `af4bd6e`는 N01~N03 및 Windows Release/영향 CI 5개가 모두 통과했다. 실제 NAS/RaiDrive는 미검증이다. 실제 API는 DATA_AND_RANDOM_POLICY T18A §7, 자동/실물 구분은 docs/T18A_1_PATH_STORAGE_VALIDATION.md를 따른다. v2 저널 실행/복구는 T18A-3까지 차단하며 자동 검사/UNC UI는 활성화하지 않는다. PR #23은 `08adddc`로 main 통합 완료했다. T18A-3/4도 통합됐으며 다음은 위 지시문의 T18A-5다.


## T18A-2 통합 결과와 다음 작업

PR #24를 `d2848f5`로 main에 통합했다. 종료 drain·probe 합류·진행 콜백·요청별 취소·watcher backoff의 다섯 보완을 검토했다. 검증 코드 `ac2a4d6`의 Windows CI 5개 성공, 이후 `d3c11bc`까지 문서 4개만 변경됨을 확인했다. T11 최초 파일 선택창 복원 실패와 코드 변경 없는 1회 재실행 통과는 docs/T18A_2_SCAN_LIFECYCLE_VALIDATION.md에 보존한다. 실제 NAS/RaiDrive·사용자 로그오프는 미검증이다.

T18A-2 통합 당시 다음은 고성능 Work의 T18A-3(원격 삭제·별칭/광역 격리·v2 복구)이며 TASKS.md의 새 작업 시작 지시문을 따른다. T18A 전체 완료나 배포 완료가 아니다. 제품 구현은 기존 선행 순서대로 진행하며 테스트 환경/복사본 준비만 병렬 가능하다.

### T18A-3 결과와 후속 기준

검증 코드 `7ab2448`의 Windows Release(경고 0·오류 0), N07~N09 새 시나리오 10개와 영향 CI 5개가 통과했다. PR #25는 검증된 별칭 대상/v2 저널·원격/불명 격리·원자 DB 정리·v1/v2 복구와 삭제 IO drain을 연결한다. 원격 휴지통의 기본 판정은 실제 backend 근거 부재로 Unknown/실행 차단이며 임의 영구삭제 전환은 없다. N07~N09/영향 회귀의 근거와 실물 미검증은 docs/T18A_3_NETWORK_DELETION_VALIDATION.md, API는 DATA_AND_RANDOM_POLICY T18A §7을 따른다. 최초 작업 계약과 보완 이력은 Git 및 검증 문서에서 확인한다.

PR #25를 `7437e9d`로 main에 통합했다. 항목별/소스별 반복 SQL을 제거하고 판정 단위 스냅샷을 재사용하며 실제 열기/반영 검사는 유지한 것을 확인했다. 최종 코드·테스트 `f4f3b29`의 Windows CI 5개와 대량 회귀 통과를 확인했고 `04e6408`까지 후속 변경은 문서 4개뿐이다. 상세 조회 수·초기 실패/수정·실물 미검증은 docs/T18A_3_NETWORK_DELETION_VALIDATION.md를 따른다.

해당 단계 이후 T18A-5도 통합됐다. 현재 다음 작업은 위 T18A-6 지시문이며, 배포는 T18A-6 이후 T18에서 진행한다. 공유 세션/IO/생명주기 때문에 제품 구현은 병렬 진행하지 않는다. 테스트 복사본·실제 NAS/RaiDrive 환경 및 검증 시나리오 준비만 독립적으로 병렬 가능하다.

## T18A-4 통합 결과와 다음 작업

PR #26을 `863c86d`로 main에 통합했다. 준비 후 재확인 실패 억제와 동일 완료 위치 비동기 seek의 두 보완, 수정 전 재현 검사 및 `ccb982a`의 Windows 영향 CI 7개 성공을 확인했다. `1813d67`까지 후속 변경은 문서 3개뿐이다. 상세 검사·실패 이력·실물 미검증은 docs/T18A_4_NETWORK_VIEWING_VALIDATION.md를 따른다.

T18A-5 PR #27까지 통합됐다. 다음은 고성능 Work의 T18A-6이며 T18 배포는 결과 검토 후 진행한다. 제품 구현은 순차 진행하고 실물 테스트 환경/복사본 준비만 병렬 가능하다.


## T18A-6 통합 검증 결과 — PR #28

최신 main `7066137`에서 `task/t18a-6-integration`으로 작업했다. 제품 코드·DB·정책은 변경하지 않고 N01~N12의 기존 증거/정확한 SHA/환경/잔여 실물을 대조했다. 기존 전체 영향 suite를 정확한 head에서 실행하는 Windows CI와 N12 본문 잠금 기반 UI→바인딩→정책→색인 회귀를 추가했다. 코드·테스트/CI SHA `4bd5f57f983118a10607894d8a9e04841fd60a3c`의 Windows x64/.NET 10 Release 경고 0·오류 0, T03/05/06/07/09/10/11 영향 suite·N12 직접 검사·셸 시작/종료 2회 및 기본 T03/T05가 최초 실행 통과했다. 정확한 근거와 지원 한계는 [T18A_6_INTEGRATION_VALIDATION.md](docs/T18A_6_INTEGRATION_VALIDATION.md)를 단일 기준으로 한다. 자동 검증/인계와 반복 스캔 검사 보완 확인·main 통합 완료 (e850a64)다.

실제 NAS/RaiDrive·Explorer·사용자 DB/로그오프·원격 휴지통/단절/캐시는 미실시이며 backend/version과 N01~N12 재현 절차/기대 결과를 사용자 실사용 점검표로 남겼다. 기존 수동 미검증/승인 생략·T11 재실행 이력·AVI 조사 보류는 유지한다. PR #28 검토·병합을 완료했으며 위 T18 지시문에 따라 패키지 준비를 시작할 수 있다.
