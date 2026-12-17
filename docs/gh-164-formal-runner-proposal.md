# GH-164 정식 실행기 세부 설계 제안

상태: **제안, 미승인**. 목적은 정식 실행기의 복구 계약과 구현 단위를 검토받는 것이다. [승인된 정식 스키마](gh-164-fsharp-formal-plan-design.md)와 [ADR 0005](decisions/0005-benchmark-process-isolation.md)를 전제로 한다. 이 문서는 실행, 승인 매핑 등록, 소비자 전환 또는 JS 삭제를 허용하지 않는다. 제안과 기존 JS의 차이는 구현 전에 운영자가 승인한다.

## 입력과 고정 명령

제안 CLI는 `formal-plan-run <plan> <freeze> <start> <run-id> <browser-dll> <browser> <collector> <node> <js-playwright> <output-dir> <max-attempts>`다. `freeze`와 `start`는 파일럿 등록 검증과 같은 공개 등록 증거다. `run-id`는 계획의 `formal.runs.ids`에 있어야 한다. `max-attempts`는 양의 정수이며 호출당 새로 시작할 시도 수의 상한이다. 모든 로컬 경로는 절대 경로다. 실행기는 출력 경로와 입력 경로의 링크 및 재분석 지점을 거부한다. 실행기는 계획의 정확한 파일 바이트를 SHA-256으로 다시 계산한다. 실행기는 GitHub 원본의 blob, 댓글, 작성자 권한과 등록 시각을 인증한다. 실행기는 빈 `fsharpSeries`에서 운영자가 별도 승인한 계획과 플랫폼의 DLL 해시를 찾지 못하면 거부한다. 테스트에서만 매핑과 GitHub 응답을 주입한다.

계획의 `inputs`는 저장소 루트 상대 경로와 SHA-256의 목록이다. 목록에는 수집기가 실제로 읽거나 실행하는 저장소 파일 전체가 필요하다. 후보 목록은 수집기 전이 의존성, workload별 fixture와 replay, HTML·JS·CSS 및 에셋, 측정 대상 artifact, 런타임 로더다. 수집기와 Node, JS Playwright 진입점, 브라우저 실행 파일, 두 DLL은 계획의 별도 출처 필드와 승인 매핑으로 검증한다. 실행기는 계획 생성 시 수집한 의존성 목록과 실행 전 독립적으로 산출한 목록의 경로 집합과 해시를 비교한다. 동적 요청이나 패키지 전이 파일을 정적으로 완전하게 열거할 수 없으면 실행을 거부한다. 의존성 산출 방법과 실제 workload별 파일 목록은 후속 구현 PR의 고정 fixture로 제시한다. 현재 목록은 허용을 뜻하지 않는다.

각 군의 제안 자식 명령은 인자 배열 `node [collector, browser, js-playwright, "-", group, workload, warmup]`이다. 셸은 사용하지 않는다. `group`, `workload`, `warmup`은 각각 등록한 군, `formal.target.workload`, 현재 계열의 `warmup`이다. 작업 디렉터리는 검증한 저장소 루트다. 수집기의 실제 인터페이스가 cache와 정식 workload의 요구를 표현하지 못하면 임의로 보완하지 않고 실행을 거부한다. 구현 PR은 수집기 계약과 모든 workload의 실제 경로를 입증해야 한다. `timeoutMs`는 각 자식 프로세스의 상한이다. 환경은 파일럿의 `ComSpec`, `HOMEDRIVE`, `HOMEPATH`, `LOGONSERVER`, `NUMBER_OF_PROCESSORS`, `OS`, `PATH`, `PATHEXT`, `SystemDrive`, `SystemRoot`, `TEMP`, `TMP`, `USERPROFILE`, `HOME`, `TMPDIR`, `LANG`, `DISPLAY`, `XAUTHORITY`만 상속한다. 실행기는 나머지 환경을 비운다. 경로나 환경 변수 값을 공개 증거에 쓰지 않는다.

## 증거 형식과 원자성

`<output-dir>/<run-id>/`는 한 반복에만 사용한다. 파일은 BOM 없는 UTF-8 JSON과 마지막 LF로 기록한다. SHA-256은 마지막 LF를 포함한 파일 바이트에 적용한다. `run.json`은 `schema`, `planId`, `runId`, `startedUtc`, `registration`을 가진다. `registration`은 공개 blob과 댓글의 불변 식별자와 해시만 가진다. `run.complete.json`은 `planId`, `runId`, `endedUtc`, `attempts`를 가진다. `attempts`는 계열·순번·증거 해시를 기록한다. `run.stopped.json`은 `planId`, `runId`, `reason`, `stoppedUtc`를 가진다. 허용 reason은 `cleanup-unconfirmed`, `fixed-input-changed`, `private-evidence`다.

시도 파일은 `<cache>/<zero-based-attempt>.start.json`, `.samples.json`, `.evidence.json`이다. 시작 마커는 `schema`, `planId`, `runId`, `cache`, `attempt`, `startedUtc`만 가진다. 표본 파일은 같은 식별자와 `samples` 배열을 가진다. 증거 파일은 같은 식별자, `endedUtc`, `samplesSha256`, `valid`, `stop`, `processes`, `fixedAfter`를 가진다. `stop`은 null 또는 영구 중단 reason이다. `processes`는 등록한 군 순서, 종료 상태, 시간 초과와 정리 확인을 기록한다. `fixedAfter`는 소스·입력·외부 실행 파일의 일치 여부만 기록한다. 각 객체의 허용 키는 구현 PR에서 완전히 열거한다. 실행기는 수집기 출력 전체를 복사하지 않는다. 실행기는 스키마의 허용 필드만 검증하고 새 객체로 재구성한다. 공개 경로 검사가 실패하면 영구 중단한다.

실행기는 각 파일의 바이트를 같은 디렉터리의 임시 파일에 독점 생성한다. 실행기는 임시 파일의 내용을 flush한 뒤 목적지에 덮어쓰기 없이 원자적으로 게시한다. 실행기는 운영체제가 지원하는 경우 디렉터리 메타데이터도 flush한다. 지원하지 않는 경우 전원 장애 내구성을 보장하지 않는 한계를 보고한다. 실행기는 시작 마커 게시 성공 전에 자식을 시작하지 않는다. 실행기는 표본 게시 후 증거를 게시한다. 파일이 이미 있거나 게시 결과가 불확실하면 덮어쓰지 않고 중단한다. 임시 파일은 증거가 아니다. 재개 시 임시 파일이나 정체불명의 파일이 있으면 수동 검토를 위해 중단한다. 동시 실행은 반복 디렉터리의 독점 잠금으로 거부한다. 잠금 소유자의 종료를 확인할 수 없는 오래된 잠금은 자동 삭제하지 않는다.

재개 시 실행기는 등록, 승인, 출처와 계획 바이트를 다시 확인한다. 실행기는 모든 파일의 ID, 계열, 연속 순번과 해시를 재검증한다. 실행기는 원시 표본에서 유효성을 다시 계산한다. 마커만 남으면 그 순번을 중단된 무효 시도로 보존한다. 표본만 남으면 기존 JS와 같이 원본을 `.orphaned`로 보존한다. `.orphaned` 충돌 또는 부분 파일의 출처를 확인할 수 없으면 중단한다. 증거만 남거나 해시·식별자·재계산 결과가 다르면 중단한다. 영구 중단 파일이 없더라도 증거의 `stop`이 있으면 영구 종료한다. 호출당 상한은 일시 정지다. 목표 유효 수나 최대 시도에 도달한 계열은 다시 실행하지 않는다.

예시: `warm/0.start.json`만 있으면 0번을 다시 측정하지 않는다. 복구 후 1번부터 시작한다. 예시: `warm/0.evidence.json`의 `samplesSha256`이 표본 파일의 실제 해시와 다르면 다음 시도를 시작하지 않는다. 예시: `run.stopped.json`이 없고 증거의 `stop`이 `cleanup-unconfirmed`이면 재개를 거부한다. 예시: 일시 정지 후 검증된 0번 증거만 있으면 1번부터 시작할 수 있다.

## 순서, 시간과 격리

실행기는 등록된 세 군의 여섯 순열을 사전순 인덱스가 아닌 등록 배열을 기준으로 생성한다. 시도 번호를 6으로 나눈 나머지로 순열을 선택한다. 각 계열은 독립된 순번을 사용한다. 실행기는 이전 반복의 종료부터 현재 시작까지 `minIntervalMinutes` 이상인지 확인한다. 이전 반복은 시작 시각 순으로 결정한다. 제외된 반복도 포함한다. 이전 반복의 종료 시각이 없으면 새 반복을 거부한다. 요약기는 기록된 모든 반복의 시작 순서를 기준으로 간격을 다시 검증한다. 예시: 이전 반복이 50분 실행된 후 10분 뒤 시작하면 간격은 10분이다. 최소 간격이 15분이면 거부한다. 정확히 15분이면 허용한다.

Windows 실행기는 ADR 0005의 Job 보조기로 자식을 격리하고 종료 확인을 받는다. Linux 실행기는 독립 프로세스 그룹을 만들고 시간 초과 시 그룹을 종료한다. 실행기는 종료 확인이 불가능하면 즉시 영구 중단한다. Job 밖 브로커가 만든 프로세스와 그룹을 이탈한 프로세스는 보장 범위 밖이다. Windows와 Linux의 실제 보장과 테스트 조건을 증거에 기록한다. 다른 플랫폼은 승인 매핑이 있더라도 격리 구현과 검증 전까지 거부한다. 실행기는 각 시도 후 계획, HEAD, 작업 트리, 입력 및 외부 파일을 다시 검증한다.

정식 CLI 경계의 오류는 `invalid-input`, `unapproved-implementation`, `registration-failed`, `provenance-failed`, `cleanup-unconfirmed`, `collector-timeout`, `collector-failed`, `evidence-conflict` 중 하나와 개행만 stderr에 쓴다. 실패 시 stdout은 비우고 종료 코드는 1이다. 오류 우선순위는 계획 형식, 승인 매핑, 등록, 출처, 증거 복구, 실행 순이다. 기존 명령의 진단과 바이트는 변경하지 않는다. 동일 단계의 오류 우선순위는 구현 PR에서 테스트로 고정한다.

## 구현 단위와 수용 기준

1. 순수 상태 기계 PR: 여섯 순열, 유효성, 중단·재개와 반복 간격을 구현한다. 실제 보관 JS와 정상·오류·부작용을 차등 시험한다. 파일 및 프로세스 실행은 연결하지 않는다.
2. 플랫폼과 파일 연결 PR: 등록·승인·출처, 독점 파일 게시, Windows Job과 Linux 프로세스 그룹, 수집기를 연결한다. 실제 JS와 파일 순서·오류·재개를 비교한다. Windows와 Linux에서 종료 및 자손 정리 시험을 수행한다.
3. 소비자 PR: 요약과 소비자 전환을 검증한다. JS 삭제는 파일별 전제를 검토하는 별도 PR에서 다룬다.

수용 기준: 각 PR은 유효·무효 입력, 중간 파일 충돌, 시간 초과, 종료 미확인, 경계 간격, 등록 실패와 변조를 자동 시험한다. 실제 플랫폼 시험은 OS, SDK, 브라우저 및 실행 조건을 기록한다. 실행하지 못한 시험은 이유를 기록한다. 실제 정식 측정은 공개 등록과 별도 구현 승인 이후에만 수행한다.

## ADR 0007 개정 초안

상태: **제안, 미승인**. 기존 [ADR 0007](decisions/0007-measurement-js-retirement.md)의 채택 상태와 결정은 이 초안으로 바뀌지 않는다.

제안 결정: 정식 v1 실행기는 본 문서의 시도 마커와 해시 연결 증거를 사용한다. 실행기는 영구 중단을 증거에서 복원한다. 실행기는 등록과 구현 승인을 별도로 검증한다. 실행기는 실제 JS와 차등 시험을 유지한다. Windows Job과 Linux 프로세스 그룹은 각각 검증한 범위만 보장한다. 실제 구현 승인 항목은 운영자가 별도로 등록한다.

대안: JS 파일 형식을 그대로 쓰면 호환성이 높지만 새 F# 출처와 증거의 의미를 별도로 정의해야 한다. 완성된 증거 없이 시도를 재측정하면 선택적 재측정 편향을 만들 수 있다. 제안은 시작 마커를 보존하고 다음 순번부터 재개한다. 영향: 증거 형식과 파일 쓰기는 공개 계약이 된다. 계획과 증거의 변경은 새 버전과 등록 검토가 필요하다. 운영자는 제안의 고정 입력 완전성, 원자성 한계, 오류 코드와 JS 차이를 승인하거나 수정해야 한다.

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
