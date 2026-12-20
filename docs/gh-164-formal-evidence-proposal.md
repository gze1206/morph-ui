# GH-164 정식 실행 증거와 유효성 재계산 제안

상태: **증거 스키마와 유효성 재계산 승인**. 운영자가 2026-12-17에 이 계약의 순수 구현을 승인했다. 열린 결정은 그대로 유지하며 측정과 승인 매핑 등록은 허용하지 않는다. `fsharpSeries`는 빈 상태를 유지한다. 아래 제한과 정규화는 기존 JS의 저장 형식이 아닌 승인된 새 계약이다. 기준은 `tools/gh51-formal.mjs`의 `classifyGh51FormalAttempt`, `tools/gh51-pilot.mjs`의 `collectorMismatch`와 `recheckGh51Fixed`, `tools/gh51-pilot-process.mjs`, `runtimes/threejs/gh51-browser-runner.mjs`다. `tests/measurement-host-formal-runner-differential.test.mjs`는 실제 JS의 중단과 재개 차이를 검증하지만 이 스키마나 수집기 전체의 등가성을 입증하지 않는다.

## 공통 계약

BOM 없는 UTF-8 JSON과 마지막 LF를 쓴다. 중복 키, 알 수 없는 키, 잘못된 UTF-8, 비유한 수, 허용 범위 밖 값을 거부한다. 아래 모든 키는 필수이며 null은 명시된 곳에만 허용한다. 식별자와 순서는 검증된 계획과 시작 마커에 정확히 일치해야 한다. `planId`와 `samplesSha256`은 소문자 16진수 64자, `runId`는 계획에 등록된 `formal-` ID, `cache`는 계획의 `cold` 또는 `warm`, `attempt`는 0 이상 9999 이하 정수다. `endedUtc`는 실제 UTC의 `YYYY-MM-DDTHH:mm:ss.fffZ`다. 예: 64자의 `a` 해시와 `formal-1`, `cold`, `0`, `2026-01-01T00:00:00.000Z`는 형식이 유효하다. 짧은 해시, 미등록 ID, `hot`, -1, 잘못된 날짜는 무효다. 유효한 형식이 기록과 계획의 일치까지 보증하지는 않는다.

표본 파일의 정확한 키는 `schema`, `planId`, `runId`, `cache`, `attempt`, `samples`이고 `schema`는 `gh164-formal-samples-v1`이다. 증거 파일의 정확한 키는 `schema`, `planId`, `runId`, `cache`, `attempt`, `endedUtc`, `samplesSha256`, `valid`, `stop`, `isolationMethod`, `isolationAfter`, `processes`, `fixedAfter`이고 `schema`는 `gh164-formal-attempt-evidence-v1`이다. `valid`는 불리언, `stop`은 null 또는 `cleanup-unconfirmed`, `fixed-input-changed`, `private-evidence`다. 예: `true`, null은 각각 유효한 형식이며 `"true"`, `"timeout"`은 무효다. 파일 해시는 LF를 포함한 표본 파일 바이트의 SHA-256이다.

`processes`는 시도 순열 순서의 정확히 세 객체다. 각 객체의 키와 형식은 다음과 같다. 괄호 안은 유효 예 / 무효 예다.

| 키 | 형식 및 의미 | 예 |
| --- | --- | --- |
| `group` | 계획 군 중 하나이며 순열 위치와 일치 | `pass-off` / `other` |
| `status` | `ok`, `exit-failed`, `spawn-error`, `timeout`, `output-limit`, `runner-spawn-error`, `runner-failed`, `runner-error`, `isolation-failed`, `isolation-unsupported`, `usage-error`, `controller-closed`, `ok-lingering`, `not-run` | `timeout` / `success` |
| `treeCleanup` | `confirmed`, `not-started`, `collector-exited`, `unverified` | `confirmed` / `unknown` |
| `collector` | 아래 객체 또는 null. `ok`이고 정리 확인 후에만 파싱을 시도하며 실패하면 null | null / `"invalid JSON"` |

필드 간 검증: status가 `ok`가 아니거나 아래 재계산의 정리 미확인에 해당하면 collector는 반드시 null이다. status가 `ok`이고 정리가 확인되면 파싱 또는 대상 검사가 실패했을 때만 null이며 성공하면 `targetMatch: true`인 객체다. 예를 들어 `timeout`과 collector 객체, `ok`와 `targetMatch: false` 객체는 형식 충돌이다. null의 원인은 status와 정리로 프로세스 실패를 구분하고, 둘이 정상인 경우 파싱 실패 또는 대상 불일치로 해석한다. 이 둘의 세부 원인은 저장하지 않는다. 원본이 없으므로 저장된 null이 실제 파싱 실패였는지는 독립 검증할 수 없다.

`isolationMethod`는 `windows-job` 또는 `process-tree`, `isolationAfter`는 `unchanged`, `changed`, `unverified`다. 예: `windows-job`, `unchanged`는 형식상 유효하고 `windows`, null은 무효다. `fixedAfter`는 null 또는 정확히 `source`, `inputs`, `external` 세 키의 객체다. 각각 `clean`/`dirty`, `unchanged`/`changed`, `unchanged`/`changed`만 허용한다. 예: `{"source":"clean","inputs":"unchanged","external":"unchanged"}`는 유효하고 `source: "unknown"` 또는 누락 키는 무효다. null은 재검사 부재를 나타낸다.

`collector` 객체의 정확한 키는 `targetMatch`, `warmupMatch`, `sourceMatch`, `browserMatch`, `replayPass`, `hasPixels`, `frameSha256`, `metrics`다. 앞의 여섯 값은 불리언이다. `targetMatch`는 JSON 객체 및 metrics 객체 파싱 성공과 group/engine/workload/stage 일치를 뜻한다. 이 조건을 만족하지 않으면 객체 대신 null을 쓴다. 나머지 Match는 각각 원본의 warmup과 계열, sourceCommit/sourceClean과 고정 커밋 및 true, browser와 고정 브라우저의 엄격한 일치 결과다. 고정 항목이 없는 계획에서는 sourceMatch와 browserMatch를 true로 정규화한다. `replayPass`, `hasPixels`는 원본이 정확히 true일 때만 true다. `frameSha256`은 소문자 16진수 64자 또는 null이며 원본이 이 형식이 아니면 null이다. 예: true와 64자의 `a`는 유효하고 `"true"`, `"abc"`는 무효다. `targetMatch`가 false인 객체는 무효다.

`metrics`는 계획의 metric 순서와 정확히 같은 배열이다. 각 객체는 `name`, `value`만 갖는다. `name`은 해당 계획의 이름, `value`는 원본이 유한하고 0 이상인 JSON 수일 때 그 수, 그 외 null이다. 예: `{"name":"frame-ms","value":0}`은 유효하고 미등록 이름, -1, 문자열 수는 무효다. null은 측정값 부재 또는 잘못된 값을 뜻하며 판정을 실패시킨다. 이 정규화는 잘못된 값의 원형을 복원하지 않는다.

`samples`는 순열의 군 순서, 각 군에서 계획 metric 순서대로 정확히 3 × metric 수 객체다. 각 객체는 `group`, `metric`, `status`, `value`만 갖는다. group과 metric은 해당 위치의 계획 값이다. status는 `ok`, `failed`, `missing`, `excluded`이고 value는 유한한 0 이상 수 또는 null이다. `ok`는 수, `failed`와 `missing`은 null, `excluded`는 수다. 예: `{"group":"pass-off","metric":"frame-ms","status":"ok","value":2}`는 형식상 유효하고 `ok`와 null 또는 중복 군·metric은 무효다. 이 예시는 해당 계획에 `frame-ms`가 등록되어 있고 `pass-off`가 그 배열 위치의 군이라는 전제다. 실제 status와 value는 아래 재계산 결과와도 일치해야 한다. 대상, 단위, 순서와 계열은 계획과 공통 식별자에서 복원한다.

제안 상한은 각 파일 1 MiB, 수집기 stdout과 stderr 각각 1 MiB, 계획 metric 64개, metric 이름 UTF-8 128바이트, runId UTF-8 128바이트다. JS의 프로세스 수집 상한은 스트림당 1 MiB다. 나머지 상한은 세 군과 최대 192 표본을 제한하기 위한 새 정책으로 실제 계획과의 호환성 확인 및 운영자 결정이 필요하다. 읽기 전에 바이트 상한을 적용하고 초과를 잘라 유효한 JSON으로 해석하지 않는다. 초과 수집 출력은 `output-limit`으로 기록한다. 경로, 임의 stdout/stderr, 환경 변수 값, 프로세스 ID, 오류 원문과 임의 수집기 문자열은 저장하지 않는다. 허용 키만 새 객체로 구성하고 공개 검사에 실패하면 기존 제안의 `private-evidence` 영구 중단 절차를 따른다.

크기는 마지막 LF를 포함한 직렬화된 파일의 전체 UTF-8 바이트로 측정한다. 이름과 ID 상한은 JSON 이스케이프 전 문자열의 UTF-8 바이트다. 이스케이프와 숫자 직렬화는 파일을 늘릴 수 있으므로 항목 수 상한만으로 1 MiB 이내를 보장하지 않는다. 직렬화 후 상한을 넘으면 자르거나 게시하지 않고 다음 시도를 시작하지 않는다. 이미 시작된 시도는 미완료로 보존하고 자동 재개를 거부한다. 정상 계획이라도 64개 metric 또는 이름·ID 상한에 걸릴 수 있으며, 기존 승인 스키마가 이를 거부한다고 주장하지 않는다. 실행 전 상한 검사와 초과 시 처리의 최종 정책은 열린 결정이다.

비공개 검사는 정규화 전에 메모리에 있는 수집기 stdout과 stderr 각각의 완전한 바이트를 대상으로 한다. UTF-8로 디코드할 수 없으면 검사 성공을 추정하지 않고 게시와 다음 시도를 보류한다. 제안 검사기는 `gh51PublicFindings`와 같이 원문 및 JSON 유니코드·퍼센트 디코딩 변형, 후보 base64의 UTF-8 및 가능한 UTF-16LE 디코딩을 검사하고 홈 디렉터리, 로컬 사용자명과 사용자 디렉터리 패턴을 찾는다. 이는 모든 비밀이나 경로를 탐지한다는 보장이 아니다. 정규화 후에도 게시할 파일 전체를 검사한다. 어느 검사에서든 탐지하면 원문, 탐지 문자열과 정규화 결과를 게시하지 않고 다음 군이나 시도를 시작하지 않는다. 정리 확인 후 `private-evidence` 중단 기록을 독점 게시하고 내구성을 확인한다. 게시 전 크래시 또는 불확실성은 미완료 시도로 남겨 자동 재개를 거부한다. 탐지와 정리 미확인이 동시에 일어나면 운영자가 2026-12-20에 정한 대로 한 사유를 고르지 않고 두 사유를 모두 기록한다. 원문은 게시하지 않는다. 기존 `gh164-formal-stop-v1`은 사유 하나만 담으므로 두 사유는 새 스키마 버전 `gh164-formal-stop-v3`의 `reasons` 배열에 담고, v1과 v2는 바꾸지 않는다. 형식은 [MeasurementHost README](../tools/MeasurementHost/README.md)에 적었다.

스트림이 1 MiB를 초과하면 잘린 접두부를 완전한 원본으로 검사하거나 공개하지 않는다. `output-limit`은 관측 사실이며 초과 부분에 비공개 정보가 없는지 알 수 없다. 초과 시 비공개 검사와 `output-limit`의 우선순위 및 영구 중단 여부는 열린 결정이다. 결정 전에는 원본과 부분 결과를 게시하지 않고 자동 재개나 다음 시도를 하지 않는다.

## 재계산

계획과 파일의 형식, ID, 순열, 해시를 먼저 검증한다. 실패는 `valid=false`인 정상 시도가 아니라 증거 충돌이며 재개를 거부한다. 각 군의 수집기 null은 파싱 실패 또는 대상 불일치를 나타낸다. 이후 다음 표를 모두 적용한다. `valid`는 모든 행이 통과할 때만 true다. 기록된 `valid`와 계산값이 다르면 충돌로 거부한다.

| 제안 규칙 | 재현하는 기존 JS |
| --- | --- |
| 각 status가 `ok`이고 정리 미확인이 아니다. 미확인은 `not-run` 또는 `unverified`, Windows Job에서 `confirmed`/`not-started` 이외, process-tree에서 `exit-failed`다. | `cleanupUnconfirmed`, `classifyGh51FormalAttempt`의 프로세스 분기. process-tree의 `collector-exited`는 자손 부재를 보장하지 않는다. |
| 각 collector가 있고 targetMatch와 warmupMatch가 true다. 고정 계획이면 sourceMatch와 browserMatch도 true다. | JSON/대상/metrics 검사, warmup 검사, `collectorMismatch` |
| 모든 collector의 replayPass와 hasPixels가 true이고 각 계획 metric 값이 null이 아니다. | replay, pixels, finite 및 non-negative 검사. metric 값의 군 간 비교는 하지 않는다. |
| 세 collector가 모두 있으면 frameSha256이 모두 같은 null 아닌 해시여야 한다. collector가 하나라도 없으면 별도 프레임 비교 실패를 추가하지 않는다. | `frames` 집합 검사 |
| isolationAfter는 `unchanged`다. 고정 계획이면 fixedAfter가 존재해야 한다. 계획의 고정 여부와 관계없이 fixedAfter가 존재하면 세 값이 각각 `clean`, `unchanged`, `unchanged`여야 한다. | 사후 격리 및 고정 입력 검사 |

표본 재계산은 각 군에 대해 순서대로 적용한다. `not-run`이면 모든 metric은 `missing`/null, 그 외 status가 `ok`가 아니거나 정리 미확인이면 `failed`/null이다. collector가 null이거나 해당 collector의 warmup, 고정 일치, replay, pixels, 어느 하나의 metric이 실패해도 그 군의 모든 metric은 `failed`/null이다. 나머지 군은 전체 valid가 false이면 `excluded`와 원래 metric 값, true이면 `ok`와 원래 값을 쓴다. 계산 배열과 저장 배열이 정확히 다르면 충돌이다. 예: 한 군의 metric이 null이면 그 군 전체는 failed이고 다른 정상 군은 excluded다. 서로 다른 프레임만 있으면 세 군 모두 excluded다.

정리 미확인이 하나라도 있으면 stop은 `cleanup-unconfirmed`, 그렇지 않고 fixedAfter가 존재하며 어느 값이라도 정상 값과 다르면 `fixed-input-changed`, 그 외 null이다. fixedAfter가 없으면 고정 계획의 valid는 false지만 이 규칙만으로 fixed-input-changed stop은 아니다. 예를 들어 고정 항목이 없는 계획에서도 `{"source":"dirty","inputs":"unchanged","external":"unchanged"}`이면 valid는 false이고 stop은 `fixed-input-changed`다. 비공개 증거 감지의 `private-evidence`는 별도 게시 전 검사에서 발생한다. 이 경우 원본 수집 데이터를 공개하지 않으며 일반 완성 증거 재계산에 사용할 수 없다. 상세 게시 형식은 아래 결정 전까지 실행을 막는다. 측정 준비 상태와 wrappers의 `compareWrapperGroups`는 JS에서 valid와 별도이며 이 스키마만으로 재현되지 않는다. 따라서 이 제안의 valid를 측정 사용 가능 판정으로 취급하지 않는다.

## 열린 결정과 검증

- 운영자는 이 형식, 정규화로 잃는 원본 정보, 크기 상한과 legacy보다 엄격한 입력 거부를 승인했다. 기존 승인 스키마에서 유효하지만 새 상한에 걸리는 계획을 실행 전에 거부할지, 직렬화 후 초과 시 어떤 복구를 허용할지 결정해야 한다. 계획 이름과 실제 모든 수집기 출력을 대조해 상한 및 허용 상태의 완전성을 시험한다.
- 초과 stdout/stderr의 비공개 정보 판정과 `output-limit`의 우선순위 및 UTF-8 디코딩 실패 처리의 최종 정책을 결정해야 한다. 탐지와 정리 미확인의 동시 발생은 두 사유를 모두 기록하기로 정했다(2026-12-20). 고정 입력 재검사가 실패한 시도에서 원본 출력의 비공개 경로를 이미 찾았을 때도 지금은 기록 없이 보류한다. 고정 입력 사유를 정할 수 없어서 기록할 사유를 다 알 수 없기 때문이며, 이 조합도 같은 결정에 포함된다. NUL 바이트나 BOM이 있는 원본(UTF-16 출력 포함)도 지금은 검사하지 못한 출력으로 보류한다. 탐지 방법의 누락 가능성과 필요한 추가 비밀 검사도 결정해야 한다.
- 측정 준비 및 wrappers 비교에 필요한 비공개 안전 증거의 정확한 스키마와 재계산, `private-evidence` 게시 형식을 결정해야 한다. 이 항목이 해결되기 전 소비자 전환은 금지한다.
- 미완료 시도 수동 복구와 영구 중단 판단 권한, 전역 잠금과 출력 루트 등록은 별도 운영자 결정이다.
- Windows 디렉터리 flush와 덮어쓰기 없는 원자 게시 API 및 전원 장애 내구성은 플랫폼 실험이 필요하다. Linux 격리의 실제 보장 범위도 시험해야 한다.
- 구현 전에 실제 JS와 정상·잘못된 JSON·각 필드 실패·정리 실패·프레임 불일치·고정 입력 변경을 차등 시험하고, 값과 유효성뿐 아니라 표본 및 중단 결과를 비교한다. 기존 차등 시험은 순수 상태 전이 중심이며 이 시험의 대체물이 아니다.

운영자가 단위별 진행과 실험 우선으로 승인한 플랫폼 연결 및 복구 설계는 [플랫폼 제안](gh-164-formal-platform-proposal.md)을 참조한다. 열린 결정과 실제 실행의 별도 승인 조건은 유지한다.
