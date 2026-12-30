# GH-164 정식 실행기 세부 설계 제안

상태: **부분 승인**. 순수 상태 기계에 한해 미완료 시도 자동 재개 거부와 신뢰 가능한 전역 잠금이 없을 때 새 반복 시작 거부를 운영자가 승인했다. 증거 스키마와 유효성 재계산의 순수 구현도 운영자가 2026-12-17에 승인했다. 그 밖의 설계와 실행은 미승인이다. 목적은 정식 실행기의 복구 계약과 구현 단위를 검토받는 것이다. [승인된 정식 스키마](gh-164-fsharp-formal-plan-design.md)와 [ADR 0005](decisions/0005-benchmark-process-isolation.md)를 전제로 한다. 이 문서는 실행, 승인 매핑 등록, 소비자 전환 또는 JS 삭제를 허용하지 않는다. 제안과 기존 JS의 차이는 구현 전에 운영자가 승인한다.

## 입력과 고정 명령

CLI는 `formal-run <plan> <freeze> <start> <run-id> [<max-attempts>]`와 `formal-resume <plan> <freeze> <start> <run-id> [<max-attempts>]`다(항목 192 결정 5 B안, 조정자 승인. 처음 제안한 `formal-plan-run`과 경로 인자는 이 형태로 바꿨다). `freeze`와 `start`는 파일럿 등록 검증과 같은 공개 등록 증거다. `run-id`는 계획의 `formal.runs.ids`에 있어야 한다. `max-attempts`는 1부터 10000까지의 정수이며 호출당 새로 시작할 시도 수의 상한이다. 없으면 계열의 `maxAttempts`다. 브라우저 DLL, 브라우저, 수집기, Node, JS Playwright, 원본 체크아웃과 출력 디렉터리(`outputRoot`, 아래의 `<output-dir>`)는 호출마다 받지 않고 관리자 소유 호스트 설정 파일에서 읽는다. 모든 로컬 경로는 절대 경로다. `formal-run-stop`은 만들지 않는다. 오류 대응과 단계 순서는 [측정 흐름의 남은 일 9 기록 배치 (명령줄, 단위 5b)](gh-164-measurement-flow.md#남은-일-9-기록-배치-명령줄-단위-5b)에 있다. 실행기는 출력 경로와 입력 경로의 링크 및 재분석 지점을 거부한다. 실행기는 계획의 정확한 파일 바이트를 SHA-256으로 다시 계산한다. 실행기는 GitHub 원본의 blob, 댓글, 작성자 권한과 등록 시각을 인증한다. 실행기는 빈 `fsharpSeries`에서 운영자가 별도 승인한 계획과 플랫폼의 DLL 해시를 찾지 못하면 거부한다. 테스트에서만 매핑과 GitHub 응답을 주입한다.

계획의 `inputs`는 저장소 루트 상대 경로와 SHA-256의 목록이다. 목록에는 수집기가 실제로 읽거나 실행하는 저장소 파일 전체가 필요하다. 후보 목록은 수집기 전이 의존성, workload별 fixture와 replay, HTML·JS·CSS 및 에셋, 측정 대상 artifact, 런타임 로더다. 수집기와 Node, JS Playwright 진입점, 브라우저 실행 파일, 두 DLL은 계획의 별도 출처 필드와 승인 매핑으로 검증한다. 실행기는 계획 생성 시 수집한 의존성 목록과 실행 전 독립적으로 산출한 목록의 경로 집합과 해시를 비교한다. 동적 요청이나 패키지 전이 파일을 정적으로 완전하게 열거할 수 없으면 실행을 거부한다. 의존성 산출 방법과 실제 workload별 파일 목록은 후속 구현 PR의 고정 fixture로 제시한다. 현재 목록은 허용을 뜻하지 않는다.

각 군의 제안 자식 명령은 인자 배열 `node [collector, browser, js-playwright, "-", group, workload, warmup]`이다. 셸은 사용하지 않는다. `group`, `workload`, `warmup`은 각각 등록한 군, `formal.target.workload`, 현재 계열의 `warmup`이다. 작업 디렉터리는 검증한 저장소 루트다. 수집기의 실제 인터페이스가 cache와 정식 workload의 요구를 표현하지 못하면 임의로 보완하지 않고 실행을 거부한다. 구현 PR은 수집기 계약과 모든 workload의 실제 경로를 입증해야 한다. `timeoutMs`는 각 자식 프로세스의 상한이다. 환경은 파일럿의 `ComSpec`, `HOMEDRIVE`, `HOMEPATH`, `LOGONSERVER`, `NUMBER_OF_PROCESSORS`, `OS`, `PATH`, `PATHEXT`, `SystemDrive`, `SystemRoot`, `TEMP`, `TMP`, `USERPROFILE`, `HOME`, `TMPDIR`, `LANG`, `DISPLAY`, `XAUTHORITY`만 상속한다. 실행기는 나머지 환경을 비운다. 경로나 환경 변수 값을 공개 증거에 쓰지 않는다.

## 증거 형식과 원자성

`<output-dir>/<run-id>/`는 한 반복에만 사용한다. 파일은 BOM 없는 UTF-8 JSON과 마지막 LF로 기록한다. SHA-256은 마지막 LF를 포함한 파일 바이트에 적용한다. `run.json`은 `schema`, `planId`, `runId`, `startedUtc`, `registration`을 가진다. `registration`은 공개 blob과 댓글의 불변 식별자와 해시만 가진다. `run.complete.json`은 `planId`, `runId`, `endedUtc`, `attempts`를 가진다. `attempts`는 계열·순번·증거 해시를 기록한다. `run.stopped.json`은 `planId`, `runId`, `reason`, `stoppedUtc`를 가진다. 허용 reason은 `cleanup-unconfirmed`, `fixed-input-changed`, `private-evidence`다.

시도 파일은 `<cache>/<zero-based-attempt>.start.json`, `.samples.json`, `.evidence.json`이다. 시작 마커는 `schema`, `planId`, `runId`, `cache`, `attempt`, `startedUtc`만 가진다. 표본 파일은 같은 식별자와 `samples` 배열을 가진다. 증거 파일은 같은 식별자, `endedUtc`, `samplesSha256`, `valid`, `stop`, `processes`, `fixedAfter`를 가진다. `stop`은 null 또는 영구 중단 reason이다. `processes`는 등록한 군 순서, 종료 상태, 시간 초과와 정리 확인을 기록한다. `fixedAfter`는 소스·입력·외부 실행 파일의 일치 여부만 기록한다. 각 객체의 허용 키는 구현 PR에서 완전히 열거한다. 실행기는 수집기 출력 전체를 복사하지 않는다. 실행기는 스키마의 허용 필드만 검증하고 새 객체로 재구성한다. 공개 경로 검사가 실패하면 영구 중단한다.

실행기는 각 파일의 바이트를 같은 디렉터리의 임시 파일에 독점 생성한다. 실행기는 임시 파일의 내용을 flush한 뒤 목적지에 덮어쓰기 없이 원자적으로 게시한다. 실행기는 운영체제가 지원하는 경우 디렉터리 메타데이터도 flush한다. 지원하지 않는 경우 전원 장애 내구성을 보장하지 않는 한계를 보고한다. 실행기는 시작 마커 게시 성공 전에 자식을 시작하지 않는다. 실행기는 표본 게시 후 증거를 게시한다. 파일이 이미 있거나 게시 결과가 불확실하면 덮어쓰지 않고 중단한다. 임시 파일은 증거가 아니다. 재개 시 임시 파일이나 정체불명의 파일이 있으면 수동 검토를 위해 중단한다. 동시 실행은 계획 단위의 독점 잠금으로 거부한다. 잠금 소유자의 종료를 확인할 수 없는 오래된 잠금은 자동 삭제하지 않는다.

재개 시 실행기는 등록, 승인, 출처와 계획 바이트를 다시 확인한다. 실행기는 모든 파일의 ID, 계열, 연속 순번과 해시를 재검증한다. 실행기는 원시 표본에서 유효성을 다시 계산한다. 마커만 남거나 표본이 증거 없이 남으면 미완료 시도로 보존하고 자동 재개를 거부한다. 정리 상태와 영구 중단 사유를 복원할 수 없기 때문이다. 원본을 자동으로 이동하거나 삭제하지 않는다. 증거만 남거나 해시·식별자·재계산 결과가 다르면 중단한다. 영구 중단 파일이 없더라도 증거의 `stop`이 있으면 영구 종료한다. 호출당 상한은 일시 정지다. 목표 유효 수나 최대 시도에 도달한 계열은 다시 실행하지 않는다.

예시: `warm/0.start.json`만 있으면 0번을 다시 측정하지 않고 실행 전체의 자동 재개를 거부한다. 예시: `warm/0.evidence.json`의 `samplesSha256`이 표본 파일의 실제 해시와 다르면 다음 시도를 시작하지 않는다. 예시: `run.stopped.json`이 없고 증거의 `stop`이 `cleanup-unconfirmed`이면 재개를 거부한다. 예시: 일시 정지 후 마커·표본·완성 증거가 모두 검증된 0번 시도는 1번부터 재개할 수 있다.

## 순서, 시간과 격리

실행기는 등록된 세 군의 여섯 순열을 사전순 인덱스가 아닌 등록 배열을 기준으로 생성한다. 시도 번호를 6으로 나눈 나머지로 순열을 선택한다. 각 계열은 독립된 순번을 사용한다. 실행기는 이전 반복의 종료부터 현재 시작까지 `minIntervalMinutes` 이상인지 확인한다. 이전 반복은 시작 시각 순으로 결정한다. 제외된 반복도 포함한다. 이전 반복의 종료 시각이 없으면 새 반복을 거부한다. 요약기는 기록된 모든 반복의 시작 순서를 기준으로 간격을 다시 검증한다. 예시: 이전 반복이 50분 실행된 후 10분 뒤 시작하면 간격은 10분이다. 최소 간격이 15분이면 거부한다. 정확히 15분이면 허용한다.

Windows 실행기는 ADR 0005의 Job 보조기로 자식을 격리하고 종료 확인을 받는다. Linux 실행기는 독립 프로세스 그룹을 만들고 시간 초과 시 그룹을 종료한다. 실행기는 종료 확인이 불가능하면 즉시 영구 중단한다. Job 밖 브로커가 만든 프로세스와 그룹을 이탈한 프로세스는 보장 범위 밖이다. Windows와 Linux의 실제 보장과 테스트 조건을 증거에 기록한다. 다른 플랫폼은 승인 매핑이 있더라도 격리 구현과 검증 전까지 거부한다. 실행기는 각 시도 후 계획, HEAD, 작업 트리, 입력 및 외부 파일을 다시 검증한다.

정식 CLI 경계의 오류는 `invalid-input`, `unapproved-implementation`, `registration-failed`, `provenance-failed`, `cleanup-unconfirmed`, `collector-timeout`, `collector-failed`, `evidence-conflict` 중 하나와 개행만 stderr에 쓴다. 실패 시 stdout은 비우고 종료 코드는 1이다. 오류 우선순위는 계획 형식, 승인 매핑, 등록, 출처, 증거 복구, 실행 순이다. 기존 명령의 진단과 바이트는 변경하지 않는다. 동일 단계의 오류 우선순위는 구현 PR에서 테스트로 고정한다.

## 구현 단위와 수용 기준

1. 순수 상태 기계 PR: 여섯 순열, 유효성, 중단·재개와 반복 간격을 구현한다. 실제 보관 JS와 순수 전이 및 결과를 차등 시험한다. 파일 및 프로세스 실행은 연결하지 않는다.
2. 플랫폼과 파일 연결 PR: 등록·승인·출처, 독점 파일 게시, Windows Job과 Linux 프로세스 그룹, 수집기를 연결한다. 실제 JS와 파일 순서·충돌·오류·재개 및 프로세스 부작용을 비교한다. Windows와 Linux에서 종료 및 자손 정리 시험을 수행한다.
3. 소비자 PR: 요약과 소비자 전환을 검증한다. JS 삭제는 파일별 전제를 검토하는 별도 PR에서 다룬다.

수용 기준: 각 PR은 유효·무효 입력, 중간 파일 충돌, 시간 초과, 종료 미확인, 경계 간격, 등록 실패와 변조를 자동 시험한다. 실제 플랫폼 시험은 OS, SDK, 브라우저 및 실행 조건을 기록한다. 실행하지 못한 시험은 이유를 기록한다. 실제 정식 측정은 공개 등록과 별도 구현 승인 이후에만 수행한다.

## ADR 0007 개정 초안

상태: **제안, 미승인**. 기존 [ADR 0007](decisions/0007-measurement-js-retirement.md)의 채택 상태와 결정은 이 초안으로 바뀌지 않는다.

제안 결정: 정식 v1 실행기는 본 문서의 시도 마커와 해시 연결 증거를 사용한다. 실행기는 영구 중단을 증거에서 복원한다. 실행기는 등록과 구현 승인을 별도로 검증한다. 실행기는 실제 JS와 차등 시험을 유지한다. Windows Job과 Linux 프로세스 그룹은 각각 검증한 범위만 보장한다. 실제 구현 승인 항목은 운영자가 별도로 등록한다.

대안: JS 파일 형식을 그대로 쓰면 호환성이 높지만 새 F# 출처와 증거의 의미를 별도로 정의해야 한다. 완성된 증거 없이 시도를 재측정하면 선택적 재측정 편향을 만들 수 있다. 제안은 시작 마커를 보존하며 미완료 시도의 자동 재개를 거부한다. 영향: 증거 형식과 파일 쓰기는 공개 계약이 된다. 계획과 증거의 변경은 새 버전과 등록 검토가 필요하다. 운영자는 제안의 고정 입력 완전성, 원자성 한계, 오류 코드와 JS 차이를 승인하거나 수정해야 한다.

## 수집기의 고정 입력 목록

다음 목록은 `runtimes/threejs/gh51-browser-runner.mjs`의 `artifactPaths`, `fixturePaths`, `replayPath`를 기준으로 한 제안이다. 수집기 자신은 `collector.sha256`으로 고정한다. 나머지 파일은 `inputs`에 정확한 저장소 상대 경로와 실제 바이트 SHA-256을 기록한다. 각 workload는 공통 목록과 자기 fixture 목록 및 replay를 사용한다. `inputs`의 순서는 공통 목록, 선택한 fixture 목록, replay 순서로 고정한다. 해시 예시는 실제 해시가 아니다.

공통 artifact 목록:

1. `runtimes/threejs/gh51-runner-support.mjs`
2. `runtimes/threejs/gh51-wrapper-group.js`
3. `runtimes/threejs/gh51-wrapper-compare.js`
4. `runtimes/threejs/gh51-wrapper-logical.js`
5. `runtimes/threejs/builder.js`
6. `runtimes/threejs/uil-loader.js`
7. `runtimes/threejs/binding-analysis.js`
8. `runtimes/threejs/bindings.js`
9. `runtimes/threejs/benchmark-manual.js`
10. `runtimes/threejs/vendor/three.module.min.js`
11. `runtimes/threejs/gh51-hud-group.js`
12. `runtimes/threejs/gh51-hud-compare.js`
13. `runtimes/threejs/gh51-group-checks.js`
14. `runtimes/threejs/benchmark-manual-hud.js`
15. `runtimes/threejs/gh51-inventory-group.js`
16. `runtimes/threejs/benchmark-manual-inventory.js`
17. `tools/phase2-benchmark.mjs`

| workload | fixture 목록 |
| --- | --- |
| `wrappers` | `tests/fixtures/phase2/wrappers.json` |
| `hud` | `tests/fixtures/uil-v1/hud.json`, `games/assets/ui/hero-portrait.png`, `games/assets/ui/health-bar.png`, `games/assets/ui/health-fill.png`, `games/assets/ui/gold.png`, `games/assets/ui/button.png`, `games/assets/ui/corner.png` |
| `inventory-24` | `tests/fixtures/inventory/24-6.json`, `games/assets/ui/panel-frame-small.png`, `games/assets/items/sword.png` |
| `inventory-100` | `tests/fixtures/inventory/100-10.json`, `games/assets/ui/panel-frame-small.png` |

모든 workload의 replay는 `tests/fixtures/phase2/replay.json`이다. `inventory-100`의 기존 수집기는 첫 replay에서 없는 아이콘 파일을 요청한다. 존재하지 않는 파일의 해시를 지어내지 않는다. 요청 실패의 의미와 동적 의존성 전체는 구현 전에 검증해야 한다. 목록은 기존 수집기의 명시적 해시 목록이며 전이 import, 패키지 전체, 동적 요청의 완전성을 보증하지 않는다. 실행기는 실제 의존성이 목록 밖에 있으면 거부한다. 실행 중 목록 밖 요청을 차단하는 방법과 패키지 전이 의존성의 완전한 고정 방법은 승인 전 미결 사항이다.

유효 예시: `wrappers`의 계획에 공통 17개, `tests/fixtures/phase2/wrappers.json`, replay의 실제 해시가 순서대로 있고 수집기의 별도 해시가 일치한다. 무효 예시: `hud` 계획에서 `games/assets/ui/gold.png`가 빠졌거나 해시가 실제 바이트와 다르다. 두 예시는 목록 계약만 설명하며 실행 승인이나 전이 의존성 완전성을 뜻하지 않는다.

## 계약별 판정 예시

- 명령과 승인: 등록된 `formal-1`과 일치하는 계획 해시 및 승인된 플랫폼 DLL 해시는 다음 검증 단계로 진행한다. 미등록 ID 또는 빈 승인 매핑은 `unapproved-implementation`이다.
- 시작 마커: 같은 `planId`, `runId`, `cache`, `attempt`의 마커가 증거보다 먼저 게시되면 유효하다. 표본의 순번이 마커와 다르면 무효다.
- 해시와 복구: 표본 바이트의 SHA-256이 증거의 `samplesSha256`과 같고 유효성을 다시 계산한 결과도 일치하면 다음 순번으로 재개할 수 있다. 해시가 다르거나 증거만 존재하면 재개를 거부한다.
- 게시 원자성: 빈 목적지에 임시 파일을 flush하고 덮어쓰기 없이 게시하면 유효하다. 목적지 파일이 이미 있거나 게시 성공 여부를 확인할 수 없으면 자식을 시작하거나 기존 증거를 덮어쓰지 않는다.
- 중단과 간격: 일시 정지 후 검증된 증거는 재개할 수 있다. 영구 중단 증거 또는 이전 반복 종료가 없는 기록은 새 시도를 금지한다. 최소 15분에서 정확히 15분은 유효하고 14분 59초는 무효다.
- 순수 상태 기계와 플랫폼 연결: 파일 I/O 없이 고정 입력으로 순열과 중단 상태를 산출하는 시험은 첫 PR에 속한다. 첫 PR에서 실제 브라우저를 실행하거나 두 번째 PR에서 격리 실패를 성공으로 처리하는 것은 범위를 벗어난다.
- 플랫폼 격리: Windows Job 또는 Linux 프로세스 그룹의 종료 확인이 성공하면 다음 군으로 진행할 수 있다. 시간 초과 뒤 종료 확인이 실패하면 영구 중단한다.
- ADR 개정: 운영자가 제안된 증거 형식과 격리 한계를 승인하고 승인 기록을 남기면 ADR 개정을 채택할 수 있다. 이 초안만으로 실제 매핑 등록이나 측정 실행을 승인하는 해석은 무효다.

## 검수 반영: 장애와 복구 계약

상태: **부분 승인**. 미완료 시도의 자동 재개 거부는 순수 상태 기계에 한해 승인됐다. 복구 절차와 영구 중단 판단 권한은 미결이다. 본 절과 앞 절이 충돌하면 본 절이 우선한다. 실행 중 크래시가 발생하면 다음 실행기는 살아 있는 자손이 없다는 사실이나 영구 중단 사유가 없다는 사실을 추정하지 않는다. 시작 마커가 있고 완성된 시도 증거가 없으면 해당 반복은 자동 재개하지 않는다. 별도의 정리 확인 또는 수동 복구 절차와 영구 중단 판단 권한은 **운영자 결정 대기**다. 수동으로 파일을 지우거나 이름을 바꾸어 복구하는 방법은 승인하지 않는다. 현재 설계는 안전을 위해 기존 JS보다 엄격히 거부한다. 차이는 승인 및 실제 JS 차등 시험이 필요하다.

영구 중단을 감지하면 실행기는 먼저 독점 생성한 `run.stopped.json`을 게시한다. 실행기는 게시와 내구성을 확인하기 전까지 다음 시도를 시작하지 않는다. 영구 중단 기록 게시 전 크래시는 미완료 시도로 남으며 자동 재개를 거부한다. 기록을 이미 게시했으면 완성 증거 유무와 관계없이 영구 중단한다. 기록과 완성 증거의 중단 사유가 다르면 충돌로 거부한다. 종료 미확인, 고정 입력 변경, 비공개 증거는 모두 같은 규칙을 따른다. 기존 JS의 `.orphaned` 이동은 제안에서 자동 수행하지 않는다. `.orphaned`가 이미 있거나 이동 중 충돌·크래시 흔적이 있으면 자동 재개를 거부한다.

각 시도에서 시작 마커는 정상 완료 후에도 남는다. 허용 조합은 시작 마커만, 시작 마커와 표본, 시작 마커와 표본과 완성 증거다. 앞의 두 조합은 미완료이며 자동 재개가 불가하다. 표본만, 증거만, 마커와 증거만 있는 조합은 모순이므로 거부한다. 완성 증거가 있는 순번은 0부터 빈틈없이 이어져야 한다. 영구 중단 파일과 완료 파일이 함께 존재하거나 완료 파일의 시도 목록과 실제 증거가 다르면 충돌로 거부한다. 재개 시험은 각 게시 전후 크래시, 정리 미확인 감지 후 기록 전 크래시, 표본 게시 후 기록 전 크래시, 임시 파일 잔존, `.orphaned` 이동 중 크래시와 두 번째 재개를 포함한다. 미완료 시도를 다음 순번으로 넘기는 구체적 수동 복구 형식은 운영자 결정 전 구현하지 않는다.

## 증거의 상세 계약과 미결 사항

모든 JSON 객체는 중복 키와 명시하지 않은 키를 거부한다. `schema` 값은 `gh164-formal-run-v1`, `gh164-formal-attempt-start-v1`, `gh164-formal-samples-v1`, `gh164-formal-attempt-evidence-v1`, `gh164-formal-complete-v1`, `gh164-formal-stop-v1`을 파일 역할에 따라 각각 사용한다. `planId`와 `samplesSha256`은 소문자 64자리 SHA-256 문자열이다. `runId`는 등록된 ID다. `cache`는 `cold` 또는 `warm`이다. `attempt`는 0 이상의 JSON 정수다. UTC 시각은 `YYYY-MM-DDTHH:mm:ss.fffZ` 형식이다. 각 파일에서 앞 절에 열거된 필드는 모두 필수다. 완료와 중단 파일에도 역할별 `schema`가 필수다. 각 파일은 BOM 없는 UTF-8과 마지막 LF를 포함한다. `samplesSha256`은 표본 파일의 정확한 바이트 전체를 해시한다.

`run.json`의 `registration`은 `{blobUrl,blobSha256,commentUrl,commentCreatedUtc}`만 가진다. URL은 공개 GitHub 원본의 정규 HTTPS URL이다. `blobSha256`은 계획 바이트의 SHA-256이다. `run.complete.json`의 `attempts`는 `{cache,attempt,evidenceSha256}` 객체 배열이다. `evidenceSha256`은 해당 증거 파일의 정확한 바이트 전체를 해시한다. 완료는 모든 계열이 목표에 도달했거나 최대 시도에 도달한 종결 상태를 뜻한다. 최대 시도로 목표를 채우지 못한 결과는 성공이 아니라 defer다. `run.stopped.json`의 `reason`은 앞 절의 세 영구 중단 코드 중 하나다.

시작 마커 유효 예시는 `{"schema":"gh164-formal-attempt-start-v1","planId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","runId":"formal-1","cache":"warm","attempt":0,"startedUtc":"2026-12-17T00:00:00.000Z"}`다. `attempt`가 문자열 `"0"`이거나 미등록 `runId`이면 무효다. 중단 파일 유효 예시는 `{"schema":"gh164-formal-stop-v1","planId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","runId":"formal-1","reason":"cleanup-unconfirmed","stoppedUtc":"2026-12-17T00:00:01.000Z"}`다. `reason`이 임의 오류 메시지이면 무효다. 예시 해시는 형식만 나타낸다.

`samples`, `processes`, `fixedAfter`의 하위 키와 타입, 크기 제한, 수집기 출력의 허용 값, `valid` 재계산은 [승인된 증거 계약](gh-164-formal-evidence-proposal.md)을 따른다. 순수 구현을 승인했으며 열린 결정이 남아 플랫폼 연결은 시작할 수 없다. 임의의 수집기 stdout·stderr, 메시지, 환경 값, 로컬 경로는 공개 증거에 복사하지 않는다. 크기 초과나 비공개 정보 발견 시 원시 출력을 공개하지 않는다. 비공개 정보 발견은 영구 중단이다. 초과와 비공개 정보의 우선순위 및 복구 정책은 미결이다. 시험은 허용 필드만 재구성하는 사례, 개인 경로가 든 출력, 임의 오류 메시지와 상한 초과를 포함한다.

## 반복의 직렬화와 게시 한계

제안은 하나의 계획 ID에 하나의 고정 출력 루트를 요구한다. 실행기는 계획 단위 잠금을 반복 검색, 이전 반복 종료 확인, 간격 검사와 새 시작 기록 게시 전체에 걸쳐 독점 보유한다. 실행기는 등록된 모든 `formal.runs.ids`의 반복 디렉터리를 같은 루트에서 찾는다. 종료 없는 이전 반복이나 동일한 시작 시각은 순서를 확정할 수 없어 거부한다. 기존 반복 재개는 원래 `startedUtc`를 보존한다. 새 반복을 시작하지 않으므로 간격을 새로 측정하지 않는다. 재개 전 모든 반복의 시각과 충돌은 재검증한다. 다른 출력 루트의 동일 계획 실행을 방지하는 신뢰 가능한 전역 잠금과 루트 등록 방법은 **운영자 결정 대기**다. 보장이 없으면 새 반복을 시작하지 않는다. 이 거부 규칙은 순수 상태 기계에 한해 승인됐다. 동시 시작 시험은 같은 계획의 두 ID와 두 출력 루트에서 경쟁 호출을 포함한다.

게시 구현은 같은 파일시스템에서 덮어쓰지 않는 원자 게시를 제공해야 한다. Linux 후보는 `renameat2(RENAME_NOREPLACE)`이고 Windows 후보는 목적지 교체를 허용하지 않는 동등한 원자적 이동이다. 구현은 대상 파일시스템에서 지원과 의미를 검증해야 한다. 지원하지 않거나 결과를 확인할 수 없으면 실행을 거부한다. 파일 flush 실패, 게시 실패, 디렉터리 flush 실패 또는 게시 결과 불확실 시 실행기는 후속 자식을 시작하지 않는다. 게시된 파일과 임시 파일은 보존하며 자동 재개를 거부한다. Windows의 디렉터리 flush 보장과 구체적 API는 **운영자 결정 및 플랫폼 실험 대기**다. 원자적 가시성과 전원 장애 내구성은 별도로 검증한다.

검사 전후 해시는 검사와 열기 사이의 교체 또는 실행 중 임시 교체를 막지 못한다. 링크 검사는 상위 경로와 열린 핸들 사이의 경쟁을 완전히 막지 못한다. Windows 파일럿의 자식 생성과 Job 할당 사이에도 경쟁 구간이 있다. 제안은 신뢰된 로컬 환경을 전제로 한다. 브로커 또는 그룹을 이탈한 자손도 격리의 보장 범위 밖이다. 시험 결과는 범위 밖 동작을 확인으로 표현하지 않는다.

## 실행 전 승인과 ADR 개정 범위

고정 입력 목록은 기존 수집기의 명시적 해시 목록이다. 실제 전이 import, 브라우저 요청, 패키지 의존성의 완전한 목록과 독립적 산출·차단 방법은 별도 제안과 운영자 승인이 필요하다. 수집기의 cache 의미와 네 workload의 정식 유효성·출력 지원도 별도로 입증해야 한다. 플랫폼 연결 PR은 두 계약이 확정되고 승인되기 전 착수하지 않는다. 미충족 workload는 실행 전에 거부한다. 시험은 누락된 fixture, 목록 밖 요청, 지원하지 않는 cache와 workload를 각각 거부한다.

ADR 0007 개정 초안은 현재 ADR의 정식 스키마 미승인 문구를 2026-12-17 스키마 승인 기록과 일치시키는 수정을 포함한다. 스키마 승인과 실행기 세부 설계·실제 매핑·측정 실행의 별도 승인은 구별한다. 기존 JS 유지, 실제 JS 차등 시험, 재현 경로와 파일별 삭제 전제는 그대로 유지한다. 본 문서는 ADR을 수정하거나 채택하지 않는다. `fsharpSeries`는 현재 빈 배열이며 본 PR은 매핑을 변경하지 않는다.

승인된 증거 스키마와 유효성 재계산 및 남은 결정은 [증거 계약](gh-164-formal-evidence-proposal.md)을 참조한다.

운영자가 단위별 진행과 실험 우선으로 승인한 플랫폼 연결 및 복구 설계는 [플랫폼 제안](gh-164-formal-platform-proposal.md)을 참조한다. 열린 결정과 실제 실행의 별도 승인 조건은 유지한다.
