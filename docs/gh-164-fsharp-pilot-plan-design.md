# GH-164 — F# 예비 계획 생성 설계 초안

상태: 제안 A 진행. 운영자는 2026-12-16에 이 설계 방향과 Microsoft.Playwright 1.56.0을 선택했다. 이 문서는 기존 계열을 종료하거나 측정 계획을 등록하지 않는다. [ADR 0007](decisions/0007-measurement-js-retirement.md)은 새 F# 계열의 버전·환경·입력과 판정 기준을 실행 전에 등록하도록 요구한다. [승인된 단계 계획](gh-164-js-retirement-proposal.md)은 새 계열의 버전과 스키마를 별도로 설계하도록 한다.

## 제안 A: 독립된 새 계획 형식

F# 공개 명령은 `pilot-plan-create <요청.json> <새 계획.json>`을 받는다. 요청은 브라우저, 기존 페이지 수집기, Node와 JS Playwright 진입점의 로컬 경로, F# 계열 식별자, 예열 수와 시도 수를 담는다. 출력은 `schema: gh164-fsharp-pilot-v2`, 생성기 어셈블리 SHA-256, .NET 런타임, 소스 커밋, 수집기 실행 파일과 외부 파일 해시, 관측 환경, 군, 지표, 예열과 판정 규칙을 포함한다. 출력은 `CreateNew`로 쓴다. 입력 오류나 검증 실패는 파일을 만들지 않는다.

이 형식은 과거 JS 계획과 구별된다. 기존 JS 실행기는 새 필드를 해석한다고 가정하지 않는다. 단계 2의 F# 실행기는 새 스키마를 별도로 검사해야 한다. 테스트는 공통 군·지표·규칙을 실제 JS 계획과 비교한다. F# 생성기와 런타임 필드의 차이는 별도 기대값으로 검증한다.

### 필드 계약

다음은 새 형식의 수용 기준이다. 모든 객체는 표에 없는 필드를 거부한다. 파서는 루트를 포함한 모든 객체에서 원래 UTF-16 키가 중복되면 거부한다. 이스케이프와 리터럴이 같은 키도 중복이다. 숫자·문자열의 암묵 변환은 허용하지 않는다. 배열 순서는 의미가 있다.

| 객체·필드 | 필수 타입과 허용값 |
| --- | --- |
| 요청 `browserPath`, `collectorPath`, `nodePath`, `jsPlaywrightPath` | 비어 있지 않은 로컬 절대 경로 문자열. 일반 파일이어야 하고 링크는 거부한다. 로컬 경로는 개인정보를 포함할 수 있으므로 공개 계획이나 증거에 기록하지 않는다. |
| 요청 `seriesId`, `warmup`, `attempts` | `seriesId`는 `^fsharp-[A-Za-z0-9._-]{1,128}$` 형식이다. `warmup`은 60–1000, `attempts`는 1–4096이며 요청에서는 지수·소수점 없는 JSON 정수 토큰만 허용한다. |
| 계획 `schema`, `seriesId` | 새 생성기의 `schema`는 `gh164-fsharp-pilot-v2`다. 검증기는 기존 `gh164-fsharp-pilot-v1`도 유지한다. `seriesId`는 검증한 요청 값이다. |
| 계획 `generator` | 객체의 필수 필드는 `sha256`, `runtime`이다. `sha256`은 실행한 F# DLL의 소문자 64자리 SHA-256이다. `runtime`은 실제 .NET 버전 문자열이며 빈 문자열은 거부한다. |
| 계획 `source` | 객체의 필수 필드는 `commit`, `clean`이다. `commit`은 확인한 HEAD의 소문자 40자리 Git 커밋이다. `clean`은 `true`만 허용한다. |
| 계획 `browser`, `collector` | `browser`는 `revision` (`1194`), `platform` (`win32-x64` 또는 `linux-x64`), `sha256`, 실제 관측한 `version`을 가진다. 공개 계획에는 브라우저 경로를 기록하지 않으며 관측기는 로컬 경로와 해시를 별도로 검증한다. `collector`는 비개인 식별자 `id` (`measurement-collector-v1`)와 직접 읽은 바이트의 소문자 64자리 `sha256`을 가진다. 수집기 로컬 경로는 공개 계획에 기록하지 않고 별도 인자로 받아 링크 없는 절대 일반 파일과 해시를 검증한다. |
| 계획 `playwright` | 객체의 `package`는 `Microsoft.Playwright`, `version`은 `1.56.0` 문자열만 허용한다. |
| 계획 `node`, `jsPlaywright` | `node`는 `version`, `platform`, `sha256`, `jsPlaywright`는 `version`, `sha256`만 갖는다. 버전은 세 개의 숫자 성분, 플랫폼은 `win32-x64` 또는 `linux-x64`, 해시는 소문자 64자리 SHA-256이다. Node 해시는 실행 파일, JS 해시는 `playwright-core/index.mjs`의 바이트를 식별한다. Node 플랫폼은 브라우저 플랫폼과 같아야 한다. 경로는 기록하지 않는다. |
| 계획 `inputs` | 1–4096개 배열이다. 각 원소는 `path`, `sha256` 문자열만 갖는다. 경로는 비어 있지 않고 중복되지 않아야 한다. 해시는 직접 읽은 파일 바이트의 소문자 64자리 SHA-256이다. |
| 계획 `groups`, `metrics` | `groups`는 `pass-off`, `pass-on`, `manual-optimized` 순서의 문자열 배열이다. `metrics`는 `name`, `unit`, `direction`만 갖는 객체 배열이다. 세 항목의 이름은 `prepare-ms`, `first-draw-ms`, `frame-ms` 순서이며 단위는 `ms`, 방향은 `lower-is-better`다. |
| 계획 `cache`, `warmup`, `attempts`, `rules` | `cache`는 `warm`이다. 수치는 요청의 검증한 범위와 같다. `rules`는 기존 [웜 규칙](../tools/gh51-warm-pilot.mjs)의 `gh51WarmPilotPlanRules()`와 키·값·타입·배열 순서가 정확히 같은 객체다. |
| 계획 `environment` | 객체의 필수 필드는 `os`, `cpu`다. 실제로 관측한 운영체제 계열(`Windows`, `Linux`)과 프로세스 CPU 아키텍처를 기록한다. CPU 모델명은 관측하지 않는다. 두 값은 영문자·숫자·공백 및 `._(),+@:-`만 허용한다. |

계획 생성기는 요청에 없는 실제 파일·환경 사실을 직접 수집한다. 알 수 없는 정보는 추측하지 않는다. 출력은 UTF-8 BOM 없는 JSON과 마지막 개행이다. 계획 ID는 그 정확한 바이트의 SHA-256이다. 누락·중복·형식 오류 또는 관측 실패는 종료 코드 1과 빈 stdout이다. 새 파일을 만들지 않는다.

`rules`의 정확한 키·타입·값은 다음과 같다. 숫자는 모두 JSON 숫자다. `guards` 원소는 표시된 두 키만 가진다.

```json
{"primary":"frame-ms","guards":[{"metric":"prepare-ms","statistic":"p50"},{"metric":"first-draw-ms","statistic":"p95"}],"validTarget":30,"floorMs":0.01,"gainShare":0.05,"guardShare":0.1,"warmupPolicy":60,"warmupShare":0.05,"trendShare":0.25,"trendFloorMs":0.01,"tailIterations":10,"sideCostCapMs":16.7,"maxAttemptsFloor":48,"attemptMargin":1.25}
```

## 관측과 등록 경계

### 위협 모델과 출처의 범위

Node 관측은 [브라우저 관측기의 승인된 로컬 개발 위협 모델](../tools/MeasurementBrowser/README.md)과 같은 범위다. 신뢰된 고정 실행 파일을 사용하며 OS 수준 격리는 제공하지 않는다. Node 바이너리의 해시 검사와 실행 사이에는 이론적으로 파일이 교체될 수 있다. Node 버전 관측 자식에서는 `NODE_`, `LD_`, `DYLD_` 환경 변수를 제거한다. JS Playwright 진입점은 생성 시 실행하지 않고 바이트만 해시한다.

`playwright-core/index.mjs`의 해시는 해당 진입점만 식별한다. 패키지 전체의 무결성을 증명하지 않으며 후속 실행기가 이 출처를 대조해도 패키지 전체의 동등성이 증명되는 것은 아니다.

계획 생성기는 현재 체크아웃의 커밋과 깨끗한 상태를 직접 확인한다. 계획 생성기는 입력·수집기·외부 파일을 직접 열어 SHA-256을 계산한다. 계획 생성기는 허용된 파일과 실제 경로의 개인정보 검사를 적용한다. 호출자가 제공한 `observed` 값이나 해시를 검증 없이 신뢰하지 않는다.

기존 JS 생성기는 Playwright로 브라우저를 실행해 버전을 읽는다. 별도 [F# 브라우저 관측기](../tools/MeasurementBrowser/README.md)는 고정된 Playwright for .NET으로 같은 브라우저를 실행하고 버전과 파일 해시를 수집한다. 이 관측기는 아직 계획을 생성하거나 실행을 승인하지 않는다.

운영자는 2026-12-16에 제안 A와 Playwright for .NET 사용을 지시했다. [NuGet 버전 목록](https://api.nuget.org/v3-flatcontainer/microsoft.playwright/index.json)에는 1.56.1이 없고 1.56 계열에는 1.56.0만 있다. 목록의 다음 안정 버전은 1.57.0이다. Playwright JS [1.56.1](https://raw.githubusercontent.com/microsoft/playwright/v1.56.1/packages/playwright-core/browsers.json)의 Chromium revision은 1194이고 [1.57.0](https://raw.githubusercontent.com/microsoft/playwright/v1.57.0/packages/playwright-core/browsers.json)은 1200이다. 운영자는 Chromium revision이 일치하는 Microsoft.Playwright 1.56.0을 선택했다.

[.NET 1.56.0 NuGet 패키지](https://api.nuget.org/v3-flatcontainer/microsoft.playwright/1.56.0/microsoft.playwright.1.56.0.nupkg)의 `.playwright/package/browsers.json`도 Chromium revision 1194와 버전 141.0.7390.37을 명시한다. HTTP 범위 요청으로 패키지의 해당 파일을 확인했다. .NET 패키지는 JS 패키지보다 한 패치 낮다. 실제 브라우저 바이너리와 동작의 동등성은 별도로 확인한다.

[Microsoft.Playwright 1.56.0](https://www.nuget.org/packages/Microsoft.Playwright/1.56.0)과 전이 의존성 Microsoft.Bcl.AsyncInterfaces 6.0.0의 라이선스는 MIT다. MIT의 저작권·라이선스 문구 유지 조건은 저장소의 Apache-2.0 또는 Caffeineware 배포와 양립할 수 있다. [기여 지침](../CONTRIBUTING.md)은 제3자 코드의 출처와 라이선스를 PR에 기록하도록 한다.

계획 파일의 SHA-256은 계획 ID다. 기존 절차대로 공개 PR에 계획 blob을 올린다. 권한 있는 계정이 고정 댓글을 남긴다. F# 검증기는 댓글·blob·시각·작성자 권한을 확인한다. 현재 `offline-plan`은 고정 입력의 해시와 시각만 확인하므로 GitHub 인증을 대신하지 않는다.

### 등록 검증과 실행 승인

등록 입력 `freeze`는 `planId`, `commit`, `planUrl`, `recordUrl`, `timestamp` 문자열만 가진다. `start`는 `planId`, `timestamp` 문자열만 가진다. 두 객체도 중복·미상 필드와 누락을 거부한다. `planId`는 소문자 64자리 SHA-256이다. `commit`은 소문자 40자리 Git 커밋이다. 두 `planId`는 입력 계획의 정확한 바이트 SHA-256과 같아야 한다.

`planUrl`은 `https://github.com/gze1206/morph-ui/blob/<commit>/docs/benchmarks/gh-51/<이름>.json` 형식이다. 이름은 ASCII 영숫자·점·밑줄·하이픈만 허용한다. 사용자 정보·쿼리·프래그먼트는 거부한다. `recordUrl`은 `https://github.com/gze1206/morph-ui/pull/<양의 정수>#issuecomment-<양의 정수>` 형식이다. 두 시각은 유효한 UTC `YYYY-MM-DDTHH:mm:ssZ` 또는 밀리초 3자리를 포함한 형식이다. 등록 시각은 시작 시각보다 반드시 앞서야 한다.

검증기는 GitHub REST에서 지정 커밋과 경로의 파일을 조회한다. 응답의 타입·경로·base64 인코딩을 확인한다. 디코딩한 blob의 SHA-256이 계획 바이트와 같아야 한다. 검증기는 지정 댓글을 조회한다. 댓글 ID, HTML URL과 PR issue URL이 `recordUrl`과 같아야 한다. 작성자의 association은 `OWNER`, `MEMBER`, `COLLABORATOR` 중 하나여야 한다. 댓글 전체에서 연속된 16진수 64자리 이상의 문자열은 정확히 하나여야 하며 그 값은 계획 ID와 같아야 한다. 댓글 전체의 GitHub blob 링크도 정확히 하나여야 하며 그 값은 계획 blob URL과 같아야 한다. 댓글 생성 시각은 `freeze.timestamp`와 같고 수정 시각은 생성 시각과 같아야 한다. 이 조건은 [기존 인증 구현](../tools/gh51-registration.mjs)과 [기존 메타데이터 검증](../tools/phase2-benchmark.mjs)을 기준으로 한다.

계획의 모든 문자열에서 절대 경로를 거부하고 입력 경로는 저장소 상대 경로만 허용한다. 등록 경계에서 기존 공개 검사기로 사용자·홈 경로도 거부한다. 증거로 반환할 GitHub 댓글 및 파일 응답 전체에도 같은 검사를 적용하며 개인 경로가 있으면 빈 stdout으로 거부한다. 조회 실패, 응답 JSON 오류, 권한 부족, 미등록, 다른 blob, 다른 PR·댓글, 중복 ID·링크, 같은 댓글에 다른 ID나 다른 blob 링크가 함께 있는 경우, 댓글 수정, 잘못된 날짜와 사후 등록은 모두 실패로 처리한다. 검증기는 실패 시 실행을 허용하지 않는다. 원본 응답은 출력하지 않고 검증한 계획 SHA-256, blob·댓글 URL, 커밋, 등록 시각과 작성자 권한만 증거에 남긴다. 재검증할 때는 해당 URL에서 원본을 다시 조회한다. 계획 문자열의 퍼센트 인코딩 바이트 시퀀스는 거부한다. 새 스키마 검증과 GitHub 원본 인증이 구현되고 이 실패 사례가 통과하기 전까지 새 계획은 실행 승인할 수 없다. `offline-plan`의 메타데이터 검사는 실행 승인으로 취급하지 않는다.

기존 계획의 F# 재현에는 별도의 [승인 매핑](../tools/measurement-host-approvals.json)이 적용된다. 매핑은 계획 SHA-256, 원래 JS 커밋과 플랫폼별 F# DLL SHA-256을 결합한다. 새 계열은 같은 파일의 별도 `fsharpSeries` 배열에 계획 SHA-256(`planId`), F# 소스 커밋(`sourceCommit`), 플랫폼별 `measurementHost`와 `measurementBrowser` DLL SHA-256을 기록한다. v2 매핑 항목은 계획과 같은 `node`, `jsPlaywright` 객체도 갖고 각 필드가 일치해야 한다. 매핑 객체는 미상 필드를 거부한다. 후속 실행기는 실제 Node와 JS Playwright 출처를 실행 전에 대조한다. 새 계열의 공개 등록은 기존 계약을 대체하거나 우회하지 않는다. 현재 실제 새 계열 승인 항목은 없다. 플랫폼별 CI 산출물의 해시를 검토한 운영자의 커밋 또는 PR 승인 후 등록한다.

`pilot-series-check`는 저장소 HEAD에 커밋된 매핑, 두 DLL 해시와 깨끗한 F# 소스 출처를 확인하고 공개 등록과 실제 브라우저 관측을 검사한다. 로컬 브라우저와 수집기 경로는 별도 CLI 인자로 전달하며 계획 또는 결과 증거에 포함하지 않는다. 관측한 바이너리 해시·버전과 실행 플랫폼을 계획 식별자와 비교한다. 등록되지 않은 계획은 `unapproved-implementation`으로 거부한다. 이 검사는 입력 파일 전부의 재검증, 실행기 격리 또는 실행 승인을 대신하지 않는다. 공개 생성기는 깨끗한 체크아웃과 생성기 DLL 해시를 기록하지만 그 DLL이 해당 커밋에서 빌드되었음을 증명하지 않는다.

v1 항목은 `{"planId":"<계획 SHA-256>","sourceCommit":"<F# 소스 커밋>","platforms":{"win32-x64":{"measurementHost":"<DLL SHA-256>","measurementBrowser":"<DLL SHA-256>"}}}` 형태다. `linux-x64`도 같은 두 해시 필드를 사용한다. 플랫폼이나 해시가 없거나 계획 ID가 중복되면 거부한다. v2 항목은 여기에 계획과 같은 `node`와 `jsPlaywright` 객체를 추가한다. 예시는 형식 설명이며 승인 항목이 아니다.

기존 Verify 작업은 플랫폼별 MeasurementHost DLL 해시를 기록한다. Chromium 작업은 Linux MeasurementBrowser DLL 해시를 기록한다. Windows MeasurementBrowser 해시는 아직 CI에서 수집하지 않으며 Windows 항목을 승인하기 전에 해당 플랫폼의 신뢰할 수 있는 CI 산출물을 별도로 확보해야 한다.

### 후속 CI 범위와 비용

현재 CI의 기존 Windows·Ubuntu Verify와 공개 Playground 작업은 유지한다. 후속 구현은 Microsoft.Playwright 1.56.0의 NuGet 복원을 계획 생성기 빌드가 필요한 작업에 한정한다. 실제 브라우저 설치와 실행은 그 통합 시험이 필요한 별도 작업에 한정한다. 고정 입력·등록 실패·파일 검사는 브라우저 없이 실행한다. 필수 상태 검사를 우회하는 경로 필터는 사용하지 않는다.

NuGet 서버가 보고한 패키지 크기는 196,457,090바이트다. 다운로드 시간, 압축 해제, 캐시 적중률과 브라우저 설치·시험 시간은 아직 측정하지 않았다. 후속 PR은 Windows와 Ubuntu에서 첫 실행과 캐시 적중 실행의 복원·설치·시험 시간을 각각 기록한다. 브라우저 설치 용량과 GitHub Actions 청구 시간도 기록한다. 현재 추가 시간과 비용의 수치는 미측정이며 추정하지 않는다.

## 기존 JS와의 비교 및 삭제 전제

- 순수 계획 규칙은 고정 입력에서 실제 보관 JS와 F#의 공통 필드 바이트를 비교한다.
- 파일·등록·공개 경로·실제 브라우저의 성공과 실패는 부작용과 종료 코드를 포함해 비교한다.
- 구분된 새 스키마, .NET 런타임과 검증한 파일 해시는 의도된 차이로 기록한다.
- 기존 JS 생성기와 실제 JS 차등 기준은 유지한다. 기존 계열 종료는 승인되었으며 파일별 삭제 전제는 계속 적용한다.
- [삭제 전제 표](gh-164-js-retirement-proposal.md#삭제-전제-표)는 새 CLI·인증·원본 재현과 실제 소비자 전환이 검증되기 전에는 미충족이다.

## 미확정 항목

운영자는 제안 A와 Microsoft.Playwright 1.56.0을 선택했다. 단계 2 실행기의 상세 연결과 등록 인증의 공개 인터페이스는 구현·검증이 필요하다. 기존 JS 계획은 변경하지 않는다.

`pilot-plan-run`은 예비 계획 v2의 승인과 출처를 검사한 뒤 수집기를 실행하고 허용된 지표만 증거로 작성한다. Windows에서는 Job을 만든 후 프로세스 시작 직후 할당한다. 시작과 할당 사이에 자식이 먼저 생성될 수 있는 경쟁 구간은 수용된 로컬 개발 위협 모델의 한계다. Linux에서는 별도 프로세스 그룹을 만들어 정리한다. 정리를 확인하지 못하거나 시간 제한을 넘으면 실패한다. 실제 승인 매핑은 비어 있으며 시험은 주입한 매핑과 가짜 수집기를 사용한다.

명령은 `dotnet MeasurementHost.dll pilot-plan-run <plan> <freeze> <start> <browser-dll> <browser> <collector> <node> <playwright-entry> <output>`이다. 성공은 종료 코드 0이고 새 증거 파일을 만든다. 실패는 종료 코드 1과 빈 표준 출력을 사용하며 미승인은 `unapproved-implementation`, 정리 실패는 `cleanup-unconfirmed`, 수집 시간 초과는 `collector-timeout`이다. 경로는 실행 인자에만 쓰고 증거에 기록하지 않는다. 현재 승인 스키마는 Windows x64와 Linux x64에 한정된다.

이 예비 계획은 정식 계획이 아니다. 정식 실행기 대체를 검토할 때는 `target`, `series`, `runs`, `comparisons`, `validity`, `conformance`의 사전 등록과 그 명세를 별도로 결정해야 한다. 기존 정식 측정 계약은 유지한다.
