# GH-51 측정 증거

`verifyGh51Registration(planBytes, freeze, start)`는 계획의 원본 바이트에서 SHA-256을 계산하고 전달받은 계획 ID, 고정 커밋의 계획 링크, PR 댓글 링크 및 UTC 등록·시작 순서가 서로 맞는지 검사한다. `freeze`에는 `planId`, `commit`, `planUrl`, `recordUrl`, `timestamp`를, `start`에는 `planId`와 `timestamp`를 전달한다. 계획 파일과 원시 표본을 만들거나 등록하는 기능은 아직 없다.

이 함수는 전달된 메타데이터의 형식과 일관성만 검사한다. GitHub 원본과의 대조는 아래 `authenticateGh51Registration`이 맡는다. 측정 계약의 나머지 사전 등록 항목과 실행 기록 검증은 후속 작업이다.

`authenticateGh51Registration(planBytes, freeze, start)`(`tools/gh51-registration.mjs`)는 `verifyGh51Registration`을 통과한 등록을 `gh api`로 GitHub 원본과 대조한다.

- 고정 커밋의 계획 파일 blob 바이트는 SHA-256이 계획 ID와 같아야 한다.
- 기록 URL의 댓글은 같은 PR에 속해야 한다(`html_url`, `issue_url`, 댓글 ID).
- 댓글 작성자의 `author_association`은 `OWNER`, `MEMBER`, `COLLABORATOR` 중 하나여야 한다. 공개 저장소라 누구나 댓글을 쓸 수 있기 때문이다.
- 본문에는 64자 16진수 문자열과 GitHub blob 링크가 각각 정확히 하나 있어야 하고, 그 둘이 계획 ID와 계획 URL이어야 한다. 등록 댓글은 `계획 ID: <ID>` 한 줄과 `계획: <blob 링크>` 한 줄로 쓴다.
- 작성 시각(`created_at`)이 `freeze.timestamp`와 같고 수정 시각(`updated_at`)이 작성 시각과 같아야 한다. 수정된 댓글은 등록 뒤 본문이 바뀌었을 수 있어 거부한다.

결과의 `evidence`에는 다음이 들어간다.

- 계획·blob 해시
- 댓글 ID, 작성자와 `authorAssociation`, 시각, 본문 해시
- GitHub 응답 원문

`verifyGh51RegistrationEvidence(planBytes, freeze, start, evidence)`는 증거에 든 응답 원문으로 인증을 다시 하고, 결과가 증거와 정확히 같을 때만 통과한다. 그래서 일부 필드만 맞춘 증거나 인증 뒤에 고친 증거는 거부된다. 이 재확인은 증거 안의 일관성만 본다. 응답 원문까지 지어낸 증거는 막지 못하므로, 증거의 `authenticated: true`는 등록 댓글을 GitHub에서 다시 조회해 확인한다.

`gh` 인증과 네트워크가 필요하다. 확인하지 않는 것은 다음과 같다.

- GitHub 시각이 실제 시각과 맞는지
- 같은 초 안의 수정: `updated_at`은 초 단위라 작성 직후 같은 초에 고친 댓글은 구별하지 못한다. GraphQL의 `lastEditedAt`은 보지 않는다.
- 고정 커밋이 저장소 이력(main)에 들어 있는지: `contents?ref=`는 병합되지 않은 PR 커밋도 읽는다. 계획 ID가 바이트를 묶으므로 계획 내용은 바뀌지 않지만, 커밋이 저장소 이력에 남는지는 검토자가 확인한다.

계획 ID는 고정 커밋의 blob 바이트로 계산한다. 이 디렉터리의 JSON 파일은 checkout에서도 LF를 유지한다. `verifyGh51Registration`은 기존 `verifyEvidence`보다 엄격한 UTC·링크 형식을 요구한다.

`gh51BlockOrder(groups, blockIndex)`는 두 군의 교대 또는 세 군의 여섯 순열을 반환한다. `blockIndex`는 무효 블록을 포함한 0부터의 시도 순번이다. 군의 첫 위치를 결정하는 `groups` 입력 순서와 전체 시도 순서를 측정 전에 계획에 등록한다. `gh51NextBlockOrder(groups, plan, validity)`는 유효성 배열의 길이로 다음 시도 순번을 계산하며 중단 뒤에는 순서를 반환하지 않는다. `gh51BlockProgress(plan, validity)`는 사전 판정된 유효 여부만 받아 목표 도달 시 `complete`, 최대 시도에서 부족하면 `defer`, 그 밖에는 `continue`를 반환하고 중단 뒤 추가 블록을 거부한다. 이 함수들은 실제 군 실행, 사전 등록된 제외 규칙의 판정, 예열·캐시 계열 격리 또는 실행 기록 보존을 수행하지 않는다. 두 군의 홀수 시도나 세 군의 미완성 순열 주기, 무효 블록 때문에 위치 균형이 깨질 수 있으므로 실제 순서와 유효 블록의 군별 위치 횟수를 결과에 기록한다.

`gh51EnvironmentGaps(record)`는 환경 항목마다 `{status: 'observed', value: '실제 값'}`, `{status: 'unobserved', reason: '사유'}`, `{status: 'not-applicable', reason: '사유'}` 중 하나를 요구하고 미관측 항목 이름을 반환한다. 값과 사유는 문자열이며 함께 쓸 수 없다. 본 측정의 `profiler`는 관측된 `not-attached`를 요구하고 `debugger`는 관측된 `attached` 또는 `not-attached`를 요구한다. `tools`에는 계측 도구와 버전을 기록한다. 필드 목록은 테스트와 함수에 있다. 이 함수는 환경을 수집하지 않고 값이나 해당 없음의 타당성도 검증하지 않는다. 미관측 항목이 측정·판정에 미치는 영향은 계획과 결과에서 별도로 검토한다. 커밋·군별 빌드와 해시, fixture·에셋 해시, 명령과 기타 계획 항목의 검증은 후속 작업이다.

`verifyGh51CleanSource(root, commit)`는 HEAD가 지정된 전체 커밋과 일치하고 Git status에서 추적 파일·스테이징·미추적 파일 및 하위 모듈 변경이 없는지 검사한다. 최상위 인덱스의 skip-worktree·assume-unchanged 표시는 거부한다. 하위 모듈 내부의 인덱스 표시는 별도로 확인해야 한다. Git 정규화 기준으로 비교하므로 작업 트리의 실제 줄바꿈 바이트가 blob과 달라도 통과할 수 있다. Git이 무시하는 파일의 내용과 검사 이후 변경은 확인하지 않는다. 빌드 입력과 출력·의존성의 해시 및 격리 여부는 별도로 확인해야 한다. 기존 `verifySource`는 일부 경로의 차이를 검사하며 GH-51의 전체 작업 트리 검사 대신 쓰지 않는다.

`verifyGh51FileHashes(root, manifest)`는 명시된 상대 경로와 SHA-256 목록을 순서대로 읽고 작업 트리의 실제 파일 바이트를 비교하며 첫 실패에서 중단한다. 줄바꿈을 정규화하지 않으므로 목록 작성과 검사 시 checkout 설정을 함께 기록한다. 상대 경로의 심볼릭 링크와 중복을 거부한다. Windows에서는 대소문자만 다른 경로를 중복으로 취급하지만 실제 추적 경로의 표기와 일치하는지 확인하지 않는다. macOS 파일 시스템의 대소문자·유니코드 정규화 차이는 처리하지 않는다. 이 함수는 목록이 필요한 입력과 군별 산출물을 모두 포함하는지, 빌드가 명시된 커밋에서 만들어졌는지 확인하지 않는다. 호출자는 검사 중과 이후 파일을 변경하지 않도록 격리하고, 검사와 파일 열기 사이의 변경 가능성을 별도로 통제한다.

`gh51ArtifactSizes(root, manifest)`는 같은 바이트 스트림에서 해시와 바이트 수를 계산하고 예상 해시가 다르면 거부한다. 각 항목은 `kind`가 `stage`면 단계 이름인 `stage`를, `bundle`이면 단계 이름 없이 파일 경로와 예상 해시를 지정한다. 같은 파일은 동일한 해시로 단계와 번들 역할에 각각 한 번 등록할 수 있으며 같은 역할의 중복은 거부한다. 파일은 한 번 읽고 역할별 결과를 반환한다. 반환한 크기는 파일별 바이트 수이며 자동 합계나 압축 크기가 아니다. 어떤 파일이 전체 배포 번들을 구성하는지와 계측 구간·빌드 출처는 호출자가 기록하고 확인한다. 본 측정의 등록·실행이나 AC-1 전체 계측을 대신하지 않는다.

`runGh51ProbeBlock(groups, blockIndex, commands, options)`는 군별 실행 파일과 인자 배열을 셸 없이 순서대로 실행하고 프로브 표시, 종료 상태와 표준 출력·오류를 base64로 반환한다. 부모 프로세스의 환경 변수를 그대로 상속한다. 동기·비동기 시작 실패도 군별 상태로 기록한다. 시간 또는 스트림별 크기 상한에 도달하면 SIGTERM을 한 번 보내고 실패 상태를 기록한다. 출력 상한을 넘은 스트림은 잘리며 전체 원시 출력이 아니다. 프로세스 트리 전체 종료는 보장하지 않으며 신호를 무시하거나 자손이 파이프를 보유하면 반환이 지연될 수 있다. 이 함수는 명령의 출처나 사전 등록, 유효성·측정 지표·환경·원시 표본 보존을 검증하지 않는 연결 확인용 프로브다. 본 측정 실행에 사용하지 않는다.

`writeGh51RawSamples(output, header, samples)`는 계획 ID와 실행 ID가 있는 헤더 및 표본 배열을 JSONL로 새 파일에 기록한다. 각 표본은 엔진·작업 부하·단계·군·블록·위치·전체 순서·캐시 계열·지표·단위·상태·값을 포함한다. 실패·누락·제외·해당 없음에는 사유가 필요하며 제외된 수치는 보존할 수 있다. 해당 없음은 지표 이름을 제한하지 않는다. 계획과 결과에서 적용 불가 사유를 검토하며 무효 교체의 CPU 시간은 기록하고 대응 프레임은 해당 없음으로 둔다. 기존 파일을 덮어쓰지 않고 16MiB를 넘는 단일 파일은 거부한다. 상한을 넘으면 동일 계획·실행 ID의 새 파일로 나누고 순서와 전체 파일 목록을 별도 증거에 남긴다. 분할 누락 검사는 제공하지 않는다. 이 함수는 입력 표본을 수집하거나 실제 사전 등록·시각·적합성·계획 순서·비교군 완전성을 검증하지 않는다. 입출력 오류 시 생성된 일부 파일은 오류로 남을 수 있으며 `fsync`를 수행하지 않아 전원 손실에 대한 내구성을 보장하지 않는다. Windows의 끊긴 출력 심볼릭 링크는 링크 대상을 새로 만들 수 있으므로 출력 경로를 별도로 확인한다.

`readGh51RawSamples(path, expected)`는 16MiB 이하의 원시 JSONL 파일 한 개를 읽으면서 바이트 해시를 검증하고 계획 ID·실행 ID 및 표본 형식을 확인한다. 기록기와 같은 바이트로 재직렬화한 결과가 원본과 다르면 중복 JSON 키, BOM, CRLF와 기타 형식 차이를 포함해 거부한다. 반환된 헤더와 표본을 짝별 계산에 전달할 수 있다. 행의 중복·기록 순서 전체, 예상 해시와 ID의 출처, 등록 시각, 분할 파일의 완전성 및 각 표본의 실제 실행 출처는 확인하지 않는다. 최종 파일의 심볼릭 링크는 거부하지만 상위 경로와 검사·열기 사이의 변경은 별도로 통제해야 한다.

`gh51PairedSummary(header, config, samples)`는 하나의 실행과 엔진·작업 부하·단계·캐시·지표·단위 범위에 대해 계획된 군과 시도 수를 받아 블록별 군 순서를 검사한다. 사전 등록된 비교군 중 기준·후보 외의 군을 포함해 한 군이라도 누락되거나 유효하지 않으면 그 블록을 모든 군 요약과 기준·후보 차이에서 제외한다. 같은 블록 집합으로 비교하며 제외 블록 수·군별 사유와 결측 편향 가능성을 결과에 남긴다. 이 규칙은 사전 등록 계획에도 명시한다. 남은 블록에서 각 군과 기준 대 후보의 쌍별 차이 p50·p95를 계산한다. 백분위는 정렬한 표본의 `ceil(p × n)`번째 값이다. `n`이 계획의 유효 목표보다 작으면 판정에 쓰지 않는다. 차이는 개선 방향이 양수가 되도록 계산하며 상대 차이나 채택 판정은 수행하지 않는다. 헤더가 실제 사전 등록에 속하는지와 다른 실행의 표본이 섞이지 않았는지는 호출자가 확인해야 한다. 원시 표본은 이 함수가 수정하지 않는다.

`verifyGh51Thresholds(comparison)`는 한 비교의 기준·후보, 대표 부하와 기준 지표, 감시 지표별 단위·방향·분모·잡음 경계와 산정 방법을 검사한다. 기준 지표는 최소 이득과 허용 퇴행 상한을, 감시 지표는 같은 대표 부하의 허용 퇴행 상한과 판정 통계량을 지정한다. 계약 비교의 기준 지표는 `p50` 판정 통계량도 지정한다. 분모가 `none`이면 임계값 단위는 지표 단위이고, `baseline` 또는 `candidate`이면 임계값 단위는 `%`이며 분모가 0일 때 보류하도록 지정한다. 잡음 경계의 단위도 임계값 단위와 같아야 한다. 차이는 개선 방향을 양수로 해석하며 감시 지표의 퇴행은 그 반대 방향이다. 이 함수는 각 계약 구간의 존재, 군·환경·표본 수, 수치의 타당성, 등록 시각이나 실제 성능 판정을 검증하지 않는다.

`gh51CandidateDecision(plan, runs)`는 전달받은 독립 실행별 짝별 요약과 절대 단위 임계값을 대조해 잠정 `adopt`, `defer`, `reject`를 계산한다. 기준 지표는 모든 실행의 p50 이득이 잡음과 최소 이득을 넘어야 하고, 감시 지표는 퇴행 방향 차이의 사전 지정 통계량을 상한과 비교한다. 각 실행의 표본 수가 목표에 못 미치면 보류하며 적합성 실패나 충분한 표본의 기준·감시 지표 상한 초과는 기각한다. 상한과 같은 퇴행은 기각하지 않는다. 계획은 영향받는 TFM·실제 호스트 런타임의 전체 목록을 선언하고, 이 함수는 전달된 실행이 있는 대상과 나머지를 결과에 나눈다. 다른 대상이 미측정이면 채택을 보류하고 그 대상을 `not-adopted`로 남긴다. 현재 한 호출은 한 대상만 대조하므로 여러 대상의 결과를 모아 최종 판정하는 기능은 없다. 실행별 원시 증거 참조와 SHA-256도 결과에 연결한다. 참조는 저장소의 `docs/benchmarks/gh-51/` JSONL 경로나 HTTPS 링크이며 분할 기록은 여러 참조로 나열한다. 중복 확인은 URL의 호스트 표기를 정규화하고 질의와 프래그먼트를 제외하므로 같은 경로의 서로 다른 질의도 중복으로 처리한다. 서로 다른 실행의 동일 SHA-256도 거부한다. 계약 경로 비교와 상대 임계값은 이 함수에서 보류한다. 영향 대상 목록의 완전성, 참조의 존재·불변성·해시 일치, TFM과 실제 호스트의 진위, 전달된 계획·요약·적합성 값의 출처, 사전 등록과 독립성은 인증하지 않으므로 반환값은 실제 성능 증거나 승인 판정이 아니다. 별도 검증 전까지 채택하지 않는다.

부수 비용 상한은 비교의 `sideCost`에 등록한다. 상한은 지표, 단위, 후보 군, 판정 통계량(p50 또는 p95), 절대 상한(`cap`)과 상한을 정한 방법(`method`)을 담는다. 판정에 쓸 계열(`cache`)을 적을 수 있고, 적지 않으면 판정하는 계열의 값을 쓴다. 후보 군에 해당하는 부수 비용이 없으면 `{status: "not-applicable", reason}`으로 그 사실을 적는다. 상한을 등록하면 각 실행이 후보 군의 요약(`sideCost`: 계획 ID, 실행 ID, 범위(engine·workload·stage·cache), 군, 지표, 단위, `stats`의 n·p50·p95)을 함께 내야 한다. 요약의 범위에서 cache는 상한이 적은 계열이다. 요약이 계획·실행·범위·상한과 맞지 않거나, n이 그 계열의 시도 수보다 크면 거부한다. 상한이 다른 계열을 적으면 판정 계획이 그 계열의 유효 목표와 최대 시도 수(`sideCostSeries`)를 함께 받고, n은 그 값과 대조한다.

- 판정 통계량이 상한을 넘는 실행이 하나라도 있으면 기각(`side-cost-exceeded`)한다. 다른 실행의 근거가 부족해도 기각한다. 상한과 같은 값은 기각하지 않는다.
- 요약이 없거나 n이 유효 목표에 못 미치면 보류(`side-cost-unmeasured`)한다. n이 부족하면 값이 상한을 크게 넘어도 기각하지 않고 보류한다.
- 상한이 없거나 해당 없음인 비교에 요약을 내면 거부한다.

`summarizeGh51Run({planBytes, runId, files})`(`tools/gh51-summary.mjs`)는 한 실행의 블록 파일로 AC-17의 일부(짝별 기술 통계: 유효 표본 수, `ceil(p × n)`번째 p50·p95, 쌍별 차이)를 계산한다. 사전 등록한 잡음·이득·퇴행 기준의 기록은 하지 않는다.

계획에는 다음을 둔다.

- `summary` 절: 계획한 시도 수(`attempts`)와 비교 목록(`comparisons`: `baseline`, `candidate`)
- 지표마다 방향(`metrics[].direction`: `lower-is-better` 또는 `higher-is-better`): 방향은 지표에 속하므로 비교에 두면 거부한다. 지표마다 개선이 양수가 되게 차이를 계산한다.

`files`의 각 항목은 블록 원시 파일(`path`, `sha256`)과 짝인 프로세스 증거(`processes`: `path`, `sha256`)다. 함수는 다음 순서로 동작한다.

- 계획 바이트의 SHA-256을 계획 ID로 계산한다.
- 원시 파일은 `readGh51RawSamples`로 해시와 계획 ID·실행 ID 헤더를 확인한다. 프로세스 증거는 해시와 계획 ID·실행 ID·블록 번호를 확인한다. 같은 경로나 같은 해시를 두 번 넘기면 거부한다.
- 프로세스 증거가 온전하지 않은 블록의 표본은 `block evidence: <사유>`로 제외한다. 온전하다는 것은 `processesComplete`가 true이고, `isolationAfter`가 `unchanged`이며, `fixed.after`가 모두 `clean`·`unchanged`이고, `registration.authenticated`가 true라는 뜻이다. 결과의 `blocks`에 블록별 사용 여부와 사유가 남는다.
- 계획의 지표와 비교마다 `gh51PairedSummary`를 계산해 `formal`에 넣는다.

예비 표본은 `excluded`이므로 `formal`에는 들어가지 않는다. 예비 계획이면 `pilotDescriptive`를 더하고 `forJudgment: false`로 표시한다. 여기서는 예비 사유(`pilot sample; not a registered formal measurement`)로 제외된 값만 값으로 읽고, 다른 사유로 제외된 값과 온전하지 않은 블록은 계속 제외한다. 이 값은 잡음 경계·예열·유효 목표를 정하는 참고용이며 판정에 쓰지 않는다.

`node tools/summarize-gh51-run.mjs <plan.json> <run-id> <manifest.json>`의 매니페스트는 위 `files` 배열이다. 기대 해시는 실행 때 남긴 값을 적는다. 이 함수는 등록 인증을 다시 하지 않는다(증거의 `registration.authenticated`만 본다). 빠진 블록은 `formal`에서 누락으로 제외되며, 임계값 판정(`gh51CandidateDecision`)은 하지 않는다.

## 새 F# 예비 계획 생성

기존 JS 계열의 실행 기록을 재현하는 절차는 아래에 유지한다. 새 계열의 계획은 `dotnet run --project tools/MeasurementHost -- pilot-plan-create <요청.json> <새 계획.json>`으로 생성한다. 먼저 `dotnet build tools/MeasurementHost`와 `dotnet build tools/MeasurementBrowser`를 실행하고 깨끗한 체크아웃을 준비한다. 요청 JSON에는 `browserPath`, `collectorPath`, `nodePath`, `jsPlaywrightPath`, `seriesId`, `warmup`, `attempts`를 넣는다. 경로는 실행 환경의 실제 파일을 가리키며 수집기는 이 체크아웃의 `runtimes/threejs/gh51-browser-runner.mjs`여야 한다. 출력 파일은 새 경로여야 한다. 자세한 입력과 제한은 [호스트 안내](../../../tools/MeasurementHost/README.md)를 따른다.

`warmup`은 60–1000, `attempts`는 1–4096의 정수여야 한다. 범위 밖 값, 소수, 문자열과 null은 거부한다. 기존 JS 계획 생성 함수도 웜 예열 수는 같은 범위의 정수로 검사하지만 `attempts`에는 이 제한을 적용하지 않는다. 기존 JS CLI의 인자 형식 검사는 별도다.

이 명령은 새 계열의 v2 계획을 만들며 기존 JS 계획과 바이트나 등록 계약이 같지 않다. 계획 생성은 실행 승인이나 등록이 아니다. `fsharpSeries`에는 실제 승인 항목이 없고 새 계열의 승인과 등록은 운영자 결정이 필요하다. 실제 정식 실행은 비활성 상태다. 실제 JS 생성기와 F# 생성기의 예열 정책 경계는 [차등 시험](../../../tests/gh-164-pilot-generation-differential.test.mjs)이 비교한다. 이 시험의 F# 입력은 주입된 관측값이며 실제 브라우저 관측이나 실행을 증명하지 않는다.

## 예비 블록 연결

`node tools/run-gh51-pilot.mjs <plan.json> <freeze.json> <pilot-run-id> <block-index> <new-output.jsonl>`은 예비 실행 전용이다. 계획 원본은 `kind: "pilot"`, `cache: "cold"`, `target: {"engine":"threejs","workload":"wrappers","stage":"display"}`, 세 `groups`, 각 군의 `commands`(`file`, `args`), `metrics`(`name`, `unit: "ms"`)와 `timeoutMs`를 포함한다. run ID는 `pilot-`로 시작한다. 명령은 현재 Node 실행 파일로 `runtimes/threejs/gh51-browser-runner.mjs <browser> <playwright-core index.mjs> - <group>`을 실행하며 브라우저와 Playwright 경로가 모든 군에서 같아야 한다. 수집기 출력의 대상·군도 계획과 대조한다. `-`는 파일 대신 JSON을 표준 출력으로 전달한다. `cold`는 새 프로세스·브라우저로 시작한다는 뜻이며 OS 파일 캐시 초기화를 보장하지 않는다.

계획 바이트와 전달받은 등록 메타데이터의 형식·시간 순서를 확인하고, `authenticateGh51Registration`으로 GitHub 원본을 대조한 뒤 시도 번호에 따른 세 군을 차례로 실행한다. 대조에 실패하면 어떤 군도 시작하지 않는다. 대조 결과는 증거 파일의 `registration`에 `authenticated: true`와 함께 남는다. `runGh51PilotBlock`은 넘겨받은 결과를 `verifyGh51RegistrationEvidence`로 다시 확인한 뒤에만 이렇게 기록한다. 직접 호출하며 대조 결과를 넘기지 않으면 `authenticated: false`가 남는다. 수집값은 모두 `excluded`와 예비 실행 사유로만 기록하고 프로세스 실패나 누락도 보존한다. `<new-output.jsonl>.processes.json`에는 군별 종료 상태와 제한된 표준 출력·오류를 남기며 두 출력은 기존 파일을 덮어쓰지 않는다. 한 블록의 프로세스가 모두 끝난 뒤에 기록하므로 중간에 실행기 자체가 중단되면 해당 블록이 남지 않을 수 있다.

계획의 `fixed` 절은 소스·입력·외부 파일·환경을 고정한다. 검사는 실행되는 코드(수집기, 예비 연결기, Job 래퍼)가 있는 저장소의 루트에서 한다. `run-gh51-pilot.mjs`를 실행하는 현재 디렉터리는 그 루트여야 하고, 아니면 거부한다. 군을 시작하기 전에 다음을 확인한다.

- `source.commit`: 그 저장소의 HEAD이고 작업 트리가 깨끗하다(`verifyGh51CleanSource`, 미추적 파일 포함).
- `inputs`: 저장소 기준 상대 경로와 SHA-256(`verifyGh51FileHashes`). 추적 파일은 깨끗한 소스 검사가 이미 커밋에 묶으므로, 이 목록은 측정에 쓰는 fixture·vendor 파일의 바이트를 계획과 증거에 함께 남기는 용도다.
- `external`: 명령이 실행하는 저장소 밖 파일의 절대 경로와 SHA-256. 모든 군의 node 실행 파일, 브라우저 실행 파일, Playwright `index.mjs`를 덮어야 한다.
- `environment`: `gh51EnvironmentGaps`의 환경 기록. 미관측 항목은 증거의 `fixed.environmentGaps`에 남는다. `os`(`<OS 종류> <릴리스> <아키텍처>`), `cpu`(첫 논리 CPU의 모델 이름), `runtime`(`node <버전>`), `browser`는 관측값이어야 한다. 앞의 셋은 실행 호스트에서 읽은 값(`gh51HostObservation`)과 같아야 한다. `executionMode`는 아래 노드 환경 처리를 뜻하는 관측값 `gh51CollectorExecutionMode`여야 한다.

각 군의 수집기는 자기 저장소의 `sourceCommit`·`sourceClean`과 브라우저 버전을 보고한다. 이 값이 고정 커밋·깨끗함·`environment.browser`와 다르면 그 군은 실패 표본이다. 군을 모두 실행한 뒤 소스·입력·외부 파일을 다시 확인해 `fixed.after`(`clean`/`dirty`, `unchanged`/`changed`)에 남기고, 하나라도 바뀌었으면 `processesComplete`를 `false`로 둔다. 증거의 `fixed.source.root`에는 저장소 루트의 절대 경로가 남는다. 출력 파일은 작업 트리 밖에 둔다. 작업 트리 안에 쓰면 다음 블록의 깨끗한 소스 확인이 실패한다. `run-gh51-pilot.mjs`는 `fixed` 절이 없는 계획을 거부한다. `runGh51PilotBlock`을 직접 호출할 때 `fixed` 절이 없으면 `fixed: {applied: false}`가 남는다(기본값 `requireFixed: false`).

확인하지 않는 것은 다음과 같다.

- 환경 기록의 나머지 값(GPU, 드라이버 등)이 실제와 같은지
- 입력 목록이 측정에 쓰이는 파일을 빠짐없이 포함하는지
- 빌드 산출물 크기(`gh51ArtifactSizes`): 예비 연결은 수집기 소스를 그대로 실행하며 번들을 만들지 않는다. 정식 실행 계획에서 다시 정한다.
- 외부 파일이 불러오는 다른 파일(브라우저의 DLL, Playwright의 다른 모듈): 브라우저는 실행 파일 해시와 수집기가 보고하는 버전으로만 식별한다. 정식 실행 계획에서는 Playwright 패키지 디렉터리 전체의 해시나 `package.json` 버전, 브라우저 설치 디렉터리의 버전 기록 가운데 무엇으로 묶을지 정한다.

환경 변수는 저장소 밖 코드를 수집기나 Job 보조기 안에서 실행하게 할 수 있다. 예를 들어 `NODE_OPTIONS`(`--import`, `--require`)와 `NODE_PATH`는 node에, `DOTNET_STARTUP_HOOKS`와 `CORECLR_*`(프로파일러)는 .NET 보조기에, `OPENSSL_CONF`는 node의 OpenSSL에 코드를 넣는다. 그래서 블록은 다음과 같이 환경을 다룬다(`gh51CollectorEnvironment`).

- 실행기 환경에 `NODE_OPTIONS`나 `NODE_PATH`가 있으면 군을 시작하지 않는다. 이 변수는 실행기 자신에게도 이미 적용됐기 때문이다.
- 군과 보조기는 허용 목록(`gh51CollectorAllowedVariables`)의 변수만 받는다. 목록은 `ComSpec`, `HOMEDRIVE`, `HOMEPATH`, `LOGONSERVER`, `NUMBER_OF_PROCESSORS`, `OS`, `PATH`, `PATHEXT`, `PROCESSOR_ARCHITECTURE`, `SystemDrive`, `SystemRoot`, `TEMP`, `TMP`, `TMPDIR`, `USERDOMAIN`, `USERNAME`, `USERPROFILE`, `windir`이다. 이름은 대소문자를 가리지 않는다. Windows Job 경로와 프로세스 그룹 경로가 같다.
- 사용자 위치 변수 여섯 개(`HOMEDRIVE`, `HOMEPATH`, `LOGONSERVER`, `USERDOMAIN`, `USERNAME`, `USERPROFILE`)는 Windows의 libuv가 node가 시작하는 모든 프로세스에 더한다. 빼도 다시 생기므로 목록에 두고 기록한다.
- 고정 계획의 `environment.executionMode`는 이 목록을 적은 `gh51CollectorExecutionMode`여야 한다.
- 증거의 `node`에는 넘긴 변수 이름(`passed`), 지운 변수 이름(`removed`), 실행기의 노드 옵션(`execArgv`)을 남긴다. 값은 남기지 않는다. 수집기는 `spawn`으로 따로 시작하므로 실행기의 노드 옵션을 물려받지 않는다.
- `run-gh51-pilot.mjs`는 노드 옵션이 있으면 시작하지 않는다. 함수를 직접 부를 때는 거부하지 않고 기록만 한다. 시험 실행기가 자기 옵션을 넘기기 때문이다. 이때 `processesComplete`는 노드 옵션과 무관하므로, 직접 호출한 증거는 `node.execArgv`가 비었는지 따로 확인한다.

허용 목록의 `PATH`와 사용자 프로필 아래의 설정 파일(예: 전역 Git 설정)은 확인하지 않는다. `PATH`의 디렉터리에서 DLL이 읽힐 수 있으므로 등록 실행에서는 중립 디렉터리를 맨 앞에 둔다.

저장소가 공개이므로 계획, 블록 증거, 요약은 로컬 사용자 이름과 홈 경로를 담으면 안 된다. `gh51PublicFindings`(`tools/gh51-public.mjs`)는 다음을 찾는다.

- 홈 디렉터리: 원문, JSON 이스케이프, `/` 구분자 표기
- 사용자 이름: 경로 조각으로 쓰인 경우와, 4자 이상이면 단어로 쓰인 경우(`<이름>-work`, `<이름>-PC`)
- 사용자별 디렉터리: Windows 드라이브의 `Users` 아래, Linux의 `home` 아래, macOS의 `Users` 아래 경로

검사 전에 JSON 유니코드 이스케이프(`\u005c`)와 퍼센트 인코딩(`%5C`)을 풀어 함께 본다. 필드 이름과 상관없이 base64로 읽히는 16자 이상의 문자열 값을 풀어 UTF-8과 UTF-16LE로 다시 검사한다. JSON 이스케이프 줄바꿈이 든 값도 포함한다.

다음 세 곳이 이 검사를 자동으로 한다. 오류 문구는 찾은 종류와 개수만 적고 경로는 적지 않는다.

- 생성기(`buildGh51PilotPlan`): 비공개 경로가 있으면 계획을 만들지 않는다.
- 블록(`publicCheck: true`, `run-gh51-pilot.mjs`는 늘 켠다): 증거와 표본을 쓰기 직전에 검사하고, 찾으면 아무 파일도 쓰지 않는다. 증거에는 `publicCheck`가 남는다.
- 요약 CLI: 찾으면 출력하지 않는다.

`run-gh51-pilot.mjs`는 Windows에서 `TEMP`·`TMP`가 사용자 프로필 밖일 때만 시작한다. Edge와 Playwright가 임시 프로필을 여기에 만들고, 그 경로가 오류 출력에 섞이기 때문이다. 사용자 이름이 없는 경로(`/root`, macOS의 `/private/var/folders/…`)와 그 밖의 인코딩은 찾지 못한다. 그래서 커밋 전에는 `dotnet run --project tools/MeasurementHost -- public-check-files <파일>...`로 다시 검사하고 내용을 확인한다.

Windows에서는 군마다 아래의 Job 격리 보조기(`runGh51PilotJobBlock`)로 실행한다. 다음 군은 앞 군의 Job이 비었음을 확인한 뒤에 시작한다. 보조기가 배출을 확인하지 못한 경우(`unverified`)에만 뒤 군을 실행하지 않는다. 배출이 확인된 실패·타임아웃 뒤에는 남은 프로세스가 없으므로 블록을 계속한다. 첫 군을 시작하기 전에 모든 군의 명령을 보조기 규칙으로 검사한다. 증거 파일의 `isolation`에는 다음을 남긴다.

- 방식(`windows-job`)
- 보조기 dll, `runtimeconfig.json`, `deps.json`, 보조기 소스(`Program.cs`, csproj), 래퍼(`tools/gh51-job-process.mjs`)의 SHA-256
- PATH에서 찾은 `dotnet` 호스트의 경로와 `dotnet --info`의 호스트 버전·커밋

블록이 끝나면 같은 기록을 다시 계산해 `isolationAfter`(`unchanged`, `changed`, `unverified`)에 남긴다. `unchanged`가 아니면 블록을 완료로 보지 않는다(`processesComplete: false`). dll은 추적하지 않는 빌드 산출물이므로, 소스 해시가 저장소 커밋의 파일과 같은지는 검토자가 확인한다. 보조기가 빌드되지 않았으면 빌드 명령을 알리는 오류로 블록을 시작하지 않는다. 군별 기록에는 Job 소속(`childInJob`), 배출 확인, 프로세스 수를 남긴다. 후손을 종료한 군(`ok-lingering`)은 실패 표본이다. POSIX에서는 `isolation.method`가 `process-tree`이고, 타임아웃이나 출력 상한에서 별도 프로세스 그룹 종료를 시도한다. 이때 종료가 확인되지 않거나 프로세스가 실패하고 트리 상태를 확인할 수 없으면 뒤 군을 실행하지 않는다. 종료 상태와 확인 실패 사유는 프로세스 기록에 남긴다. 종료가 확인되지 않은 경우 다음 블록을 실행하기 전에 잔존 프로세스를 별도로 확인한다. 예비 블록의 `blockValid`는 항상 false이므로 정식 목표에 산입하지 않는다. 정상 종료는 수집기가 브라우저를 닫은 뒤 종료한다는 계약에 의존한다.

고정 환경 값 밖의 실제 호스트 상태, 적합성, 워밍업, 유효 표본 목표와 반복 중단은 이 연결에서 확인하지 않는다. 정식 실행기, 대상 준비와 AC-17 결과 연결이 필요하다. 이 예비 실행은 본 측정·성능 주장·채택 판단의 증거가 아니다.

## 예비 실행 등록 절차

등록한 예비 실행은 다음 순서로 한다. 저장소가 공개이므로 계획·증거·문서 어디에도 로컬 사용자 이름이나 홈 경로가 남으면 안 된다. 그래서 실행에 쓰는 파일은 모두 사용자 프로필 밖의 중립 디렉터리(예: `C:\gh51`)에 둔다.

| 경로 | 내용 |
| --- | --- |
| `C:\gh51\src` | 고정할 커밋의 깨끗한 checkout. Job 보조기도 여기서 빌드한다. |
| `C:\gh51\node\node.exe` | 명령이 실행할 node 사본 |
| `C:\gh51\playwright-core` | Playwright core 패키지 사본 |
| `C:\gh51\dotnet` | 보조기를 실행할 .NET 호스트와 런타임 사본. PATH 맨 앞에 둔다. |
| `C:\gh51\out\<run-id>` | 블록 출력. 작업 트리 밖이다. |
| `C:\gh51\tmp` | 실행기의 `TEMP`·`TMP`. 브라우저 임시 프로필이 여기에 생긴다. |

브라우저는 설치 위치(`C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe`)를 그대로 쓴다.

1. 등록 인증, 고정 절, 요약이 main에 들어간 뒤 main HEAD를 P로 둔다. `C:\gh51\src`를 P로 맞춘다.
2. `C:\gh51\src`에서 `C:\gh51\node\node.exe tools/make-gh51-pilot-plan.mjs <node> <브라우저> <playwright index.mjs> <작업 트리 밖 계획 파일>`로 계획을 만든다. 생성기는 깨끗한 HEAD, 입력·외부 파일 해시, node·브라우저·Playwright 버전, 호스트 OS·CPU를 기록하고 비공개 경로가 있으면 실패한다.
3. 계획 파일을 P의 자식 커밋 C(`docs/benchmarks/gh-51/pilot-<날짜>.json`)로 새 브랜치에 올리고 PR을 연다. 계획은 자기 커밋 해시를 담을 수 없으므로 소스는 P, 등록 blob은 C다.
4. 그 PR에 `계획 ID: <ID>` 한 줄과 `계획: <C의 blob 링크>` 한 줄로 댓글을 단다. 댓글은 저장소 권한이 있는 계정(`author_association`이 `OWNER`·`MEMBER`·`COLLABORATOR`)으로 단다. 봇이나 다른 계정의 댓글은 인증에서 거부된다. 댓글의 `created_at`으로 `freeze.json`(`planId`, `commit: C`, `planUrl`, `recordUrl`, `timestamp`)을 만든다. 이 단계와 다음 단계는 코디네이터에게 알린 뒤에 한다.
5. `TEMP`·`TMP`를 `C:\gh51\tmp`로, PATH 맨 앞을 `C:\gh51\dotnet`으로 둔 셸의 `C:\gh51\src`에서 블록 0~5를 차례로 `node tools/run-gh51-pilot.mjs <계획> <freeze.json> pilot-<id> <블록> C:\gh51\out\<run-id>\block-<블록>.jsonl`로 실행한다. 블록마다 군을 시작하기 전에 등록을 인증하고, 소스·입력·외부 파일·환경을 확인한다.
6. `tools/summarize-gh51-run.mjs`로 요약한다. 블록 파일·프로세스 증거·요약을 `dotnet run --project tools/MeasurementHost -- public-check-files <파일>...`로 검사한 뒤 같은 PR에 증거로 커밋한다. 검사에 걸리면 커밋하지 않는다.

## 예열 예비 실행

예열 예비 실행은 같은 절차에 세 가지가 다르다. 산정 규칙과 설계 근거는 [예열 예비 실행과 판정 값 후보 산정 규칙](warm-pilot-candidates.md)에 있다.

블록 실행용 `C:\gh51\dotnet`은 런타임 사본이므로 SDK가 없다. 별도로 사용자 프로필 밖의 `C:\gh51\sdk`에 저장소 `global.json`이 지정한 .NET SDK 11.0.100을 준비한다(버전 자동 롤포워드는 꺼져 있다). 블록 실행이 끝난 뒤 요약용 셸의 PATH 맨 앞에 `C:\gh51\sdk`를 두고 `C:\gh51\src`에서 `dotnet --version`이 `11.0.100`인지 확인한다. 이 셸에서 `dotnet build tools/MeasurementHost/MeasurementHost.fsproj`를 실행하고 아래 `dotnet run --no-build`에도 같은 SDK의 `dotnet`을 사용한다. 블록을 다시 실행할 때는 5단계처럼 런타임 사본 `C:\gh51\dotnet`을 PATH 맨 앞에 둔다. 파일·개인정보 경로의 명시적 거부 범위와 실패 출력은 [MeasurementHost 설명](../../../tools/MeasurementHost/README.md)을 따른다. 출처 검사는 계획 커밋의 JS 요약 파일과 현재 파일을 비교하고, 별도 승인 매핑에서 이 계획과 실행 중인 F# DLL 해시를 확인한다. F#은 원계획의 구현이 아닌 사후 승인된 별도 재현이다.

- 2단계에서 생성기에 `--warmup <n> --attempts <k>`를 함께 준다. 계획은 `cache: "warm"`, `warmup`과 요약 규칙(`rules`)을 담고, 군마다 명령 인자 끝에 작업량(`wrappers`)과 예열 횟수가 붙는다. 둘 중 하나만 주면 생성기가 거부한다. 블록 실행기는 warm 계획에서 예열 횟수가 1~1000이고 명령이 그 값을 담는지 확인하며, cold 계획에 예열 횟수가 있으면 거부한다.
- 5단계의 블록은 0부터 `k − 1`까지다. 수집기는 같은 페이지에서 예열을 n번 한 뒤 다음 측정을 기록하고, 예열마다 지표를 `warmupTrace`에 남긴다. 표본의 `cache`는 `warm`이다.
- 6단계에서 `dotnet run --no-build --project tools/MeasurementHost/MeasurementHost.fsproj -- warm-pilot <계획> <run-id> <manifest.json>`으로 예열 횟수(정책 값 60, 규칙에 정책 값이 없는 이전 계획은 탐색한 후보), 그 반복의 잡음 경계·최소 이득·회귀 상한·p95 민감도·부수 비용, 꼬리 수렴 진단, 비교용 cold 계열(반복 0)과 마지막 반복의 같은 값, 최대 시도 후보를 낸다. manifest는 `summarize-gh51-run.mjs`와 같은 형식이다. 도구는 두 파일의 해시, 증거의 계획·실행·블록, 계획의 모든 블록을 대조한다. 계획의 `rules`가 코드의 규칙과 다르거나, 작업 트리가 깨끗하지 않거나, 요약 코드가 계획의 소스 커밋과 다르면 거부한다. 그래서 요약은 `C:\gh51\src` 같은 깨끗한 checkout에서 돌린다. 출력에 비공개 경로가 있으면 출력하지 않는다. 쓸 수 있는 블록의 조건은 [산정 규칙 문서](warm-pilot-candidates.md)에 있다.

## 정식 실행기

`runGh51FormalRun`(`tools/gh51-formal.mjs`)은 등록된 정식 계획(`kind: "formal"`)으로 한 번의 독립 실행을 하거나 이어 간다. CLI는 `tools/run-gh51-formal.mjs <계획> <freeze.json> formal-<id> <출력 디렉터리> [지금 시작할 시도 수]`다. 예비 실행과 같은 고정 절, 등록 인증, 허용 목록 환경, 공개 경로 검사, Windows Job 격리를 쓴다. CLI는 고정 절을 요구하고 공개 경로 검사를 켠다. 노드 옵션이 있거나, 임시 디렉터리가 사용자 홈 안이면 시작하지 않는다(Windows는 `TEMP`·`TMP`가 있어야 하고, 그 밖에서는 `TMPDIR`이 있으면 검사한다).

계획에는 예비 계획의 대상·군·명령·고정 절에 더해 다음을 등록한다(`verifyGh51FormalPlan`).

- `metrics`: 이름, 단위(`ms`), 방향(`lower-is-better`·`higher-is-better`)
- `timeoutMs`: 군 하나의 시간 제한(1–120000). 브라우저 기동과 (예열 + 1)회 측정을 덮어야 한다. 수집기 안의 마감은 120초로 고정이다. 예열이 큰 계획은 예비 실행에서 관찰한 시간으로 정한다.
- `series`: 계열별 `cache`(`cold`·`warm`), `warmup`(cold는 0, warm은 1–1000), `validTarget`, `maxAttempts`(10000 이하). 계열은 등록 순서대로 실행한다. 한 계열의 예열 수는 세 군에 같게 적용한다. 군마다 예열을 다르게 두면 군 사이의 차이에 예열 차이가 섞이기 때문이다.
- `validity`: 유효성 규칙 이름. 지금은 `gh51-formal-v1`만 있다.
- `runs`: 독립 실행 수(2 이상), 실행 사이 최소 간격(분), 실행 ID 목록(`ids`, `formal-`로 시작하고 수만큼 서로 다르게). 실행기는 등록되지 않은 실행 ID를 거부한다.
- `comparisons`: `verifyGh51Thresholds` 형식의 판정 기준. 기준 지표·감시 지표는 `metrics`에 등록된 이름·단위·방향과 같아야 하고, 기준 지표의 작업 부하는 대상과 같아야 한다.
- `rationale`: 예열 수와 p95 표본 수를 정한 근거. 예비 실행 증거(`pilot`: `ref`·`sha256` 목록, 하나 이상), 예열 근거(`warmup`), p95 표본 수 민감도 근거(`p95`)를 적는다.
- `decision`: 실행이 측정하는 대상(`target`: TFM·호스트 런타임), 변경이 영향을 주는 대상 전체(`affectedTargets`, 측정 대상 포함), 판정할 계열(`series`)
- `conformance`: 실행 전에 확인한 적합성 상태(`passed`·`failed`·`unverified`)와 증거(`ref`·`sha256`). `passed`는 증거가 있어야 한다.

한 계열의 시도 k는 군 세 개를 `gh51BlockOrder(groups, k)`의 순열 순서로 한 번씩 실행한다. 시도가 끝날 때마다 유효 여부 목록으로 `gh51BlockProgress`를 계산한다. `complete`(유효 목표 도달)나 `defer`(최대 시도까지 유효 목표 미달)가 되면 그 계열을 멈추고 다음 계열로 간다. 유효 판정은 측정값의 크기를 비교하지 않는다. 값이 유한하고 0 이상인지만 본다. 그래서 값을 보기 전에 멈춘다.

`gh51-formal-v1`에서 시도는 다음을 모두 만족할 때만 유효하다.

- 모든 군의 프로세스가 `ok`로 끝났고 정리가 확인되었다. Windows에서는 Job이 비었음을 보조기가 확인한다(`treeCleanup: confirmed`). 그 밖의 플랫폼에서는 수집기의 정상 종료만 확인하고(`collector-exited`), 남은 자손 프로세스는 확인하지 않는다.
- 모든 수집기 출력이 계획의 대상과 자기 군을 말하고, 계열의 예열 수(`warmup`)를 보고한다.
- 고정 절이 있으면 모든 수집기가 고정 커밋·깨끗함·브라우저를 보고한다.
- 모든 수집기가 `replayPass: true`, `hasPixels: true`를 보고하고, 군 세 개의 `frameSha256`이 같다.
- 등록된 모든 지표가 0 이상의 유한한 수다.
- 군을 실행한 뒤 격리 기록이 같고, 고정 절이 있으면 소스·입력·외부 파일도 같다.

유효한 시도의 표본은 `ok`다. 무효한 시도에서 실패한 군의 표본은 `failed`(값 없음)이고, 결과를 낸 나머지 군의 표본은 값을 남긴 채 `excluded`(사유 `attempt invalid: …`)다. 실행하지 않은 군과 중단된 시도의 군은 측정 실패가 아니라 누락이므로 `missing`(값 없음)이다. 증거의 `invalidReasons`에 이유를 모두 남긴다.

다음 경우에는 그 시도를 무효로 기록하고 실행 전체를 멈춘다.

- 어떤 군의 정리를 확인하지 못했다([ADR 0005](../../decisions/0005-benchmark-process-isolation.md)). Windows에서는 Job 배출을 확인하지 못한 경우이고, 그 밖에서는 정리를 확인하지 못했거나 수집기가 실패로 끝난 경우다. 남았을 수 있는 프로세스 옆에서 다음 시도를 실행하지 않기 위해서다.
- 고정 소스·입력·외부 파일이 바뀌었다.
- 군을 실행한 뒤 증거나 표본에 로컬 사용자 이름·홈 경로가 있다. 이때는 프로세스 기록과 값을 버리고, `invalidReasons`에 `public check failed`와 검출 종류만 남긴다.

멈춘 사실은 그 시도의 증거(`stop`)와 `run.stopped.json`(사유·계열·시도·UTC)에 남는다. 증거를 쓴 뒤 멈춤 파일을 쓰기 전에 호출이 끊기면, 다음 호출이 증거의 `stop`을 읽고 멈춤 파일을 다시 쓴다(`restoredFromEvidence: true`). 이 파일이 있으면 같은 실행을 다시 호출해도 새 시도를 시작하지 않고, 남은 계열을 `stopped`로 반환한다. 바뀐 파일을 되돌려도 마찬가지다. 그 실행은 판정에 쓰지 않고, 새 실행 ID로 다시 한다.

격리 조사, Job 명령 검증, 격리 기록의 공개 경로 검사는 시작 표식을 쓰기 전에 한다. 보조기가 빌드되지 않았거나 경로가 공개 검사에 걸리면 시도를 쓰지 않고 실패한다.

예열 계열(`warm`)의 수집기는 같은 브라우저 페이지에서 군의 측정 함수를 `warmup`번 실행하고 그 결과는 버린 뒤, 그다음 한 번을 기록한다. 측정 함수는 매번 렌더러와 장면을 새로 만든다. 따라서 예열의 효과가 미치는 범위는 같은 프로세스의 JavaScript JIT, 모듈, 브라우저 쪽 캐시(셰이더 프로그램 캐시, 메모리·HTTP 캐시의 `replay.json`과 이미지, 이미지 디코드 캐시)다. 픽스처 문서는 `no-store`로 읽으므로 매번 다시 받는다. 예열 계열의 `prepare-ms`에는 캐시된 이미지 로드가 들어간다. 렌더러 객체 재사용은 포함하지 않는다. 차가운 계열(`cold`)은 군마다 새 Node·브라우저 프로세스(새 임시 프로필)에서 한 번 측정한다. 프로세스와 엔진 캐시는 프로세스를 새로 띄우는 것으로 초기화하며, OS 파일 캐시는 초기화하지 않는다. 두 계열의 표본은 `cache` 값으로 나뉘며 합치지 않는다. 두 계열 모두 블록 번호가 0부터 시작하므로, 요약은 `cache`로 먼저 나눈다.

출력 디렉터리에는 다음 파일이 생긴다.

- `run.json`: 실행 ID, 시작(계획 ID·UTC), 등록 인증, 고정 확인, 환경 기록
- 시도마다 다음 세 파일
  - `<계열>-<k>.started.json`: 시작 표식. 시도 번호, 계열, 예열 수, 순열 순서, UTC
  - `<계열>-<k>.jsonl`: 원시 표본
  - `<계열>-<k>.jsonl.processes.json`: 증거. 유효 여부와 이유, 격리 기록, 고정 재확인, 수집기별 준비 상태(`collectors`: `measurementReady`·`unverified`), 시도의 준비 여부(`readiness`: 방법, 준비 여부, 비교 결과, 남은 미검증 항목), 프로세스 기록, 끝난 시각(`endedAt`)
- `run.stopped.json`: 실행을 멈춘 경우에만
- `run.lock`: 호출이 진행 중인 동안만

한 출력 디렉터리에서는 한 번에 한 호출만 실행한다. 호출은 시작할 때 `run.lock`을 배타적으로 만들고, 끝나면(실패해도) 지운다. 잠금이 있으면 다른 호출은 아무것도 쓰지 않고 실패한다. 오류 메시지에는 잠금의 PID와 시작 시각, 그 PID의 프로세스가 이 호스트에서 실행 중인지가 나온다. PID는 다시 쓰일 수 있으므로 이 정보만으로 지우지 않는다. 프로세스가 강제로 끝나 잠금이 남았다면, 운영자가 그 호출이 끝났는지 확인한 뒤 지운다. 첫 호출이 `run.json`을 쓰는 사이에 다른 호출이 잠금을 얻으면, 그 호출은 실행 시작을 새로 정하지 않고 실패한다.

CLI의 마지막 인자로 이번 호출에서 시작할 시도 수를 정하면, 그 수만큼 실행하고 멈춘다. 같은 명령을 다시 실행하면 이어 간다. 이어 갈 때는 `run.json`의 시작 시각을 그대로 쓴다. 이미 쓴 시도는 증거의 계열·시도 번호와 표본 머리글의 계획·실행 ID가 이 실행의 것인지 확인한 뒤 `blockValid`를 읽는다. 맞지 않으면 실패한다. 결과가 없는 시도는 `interrupted: true`인 무효 시도로 기록하고 다시 실행하지 않는다. 결과가 없는 시도는 두 가지다.

- 시작 표식만 있다.
- 표본만 있고 증거가 없다. 표본은 `<계열>-<k>.jsonl.orphaned`로 옮겨 보관한다.

증거는 임시 이름으로 쓴 뒤 이름을 바꾸므로, 읽을 수 있는 증거 파일은 완전한 파일이다. 중단 시도와 공개 검사로 기록을 버린 시도의 `endedAt`은 그 사실을 기록한 호출의 시각이다. 실제로 끝난 시각보다 늦으므로, 실행 간격 판정에서는 간격을 짧게 보는 쪽(보수적)이 된다. 다른 계획이나 다른 실행 ID로는 이어 갈 수 없다.

독립 실행은 등록된 실행 ID(`runs.ids`)마다 출력 디렉터리를 달리해 한 번씩 한다. 실행 사이 간격(`runs.minIntervalMinutes`)은 실행기가 강제하지 않고 판정 단계에서 확인한다(아래 "정식 요약과 판정"). 요약이 실행을 쓸 수 없다고(`usable: false`) 표시하는 조건은 그 절에 있으며, 판정은 그 실행을 세지 않는다.

함수를 직접 부를 때의 기본값(등록 인증 없음, 고정 절 선택, 공개 검사 꺼짐)은 시험을 위한 것이다.

확인하지 않는 것은 다음과 같다.

- `gh51-formal-v1` 밖의 적합성(논리 노드, 에셋·폴백, 포커스): 수집기가 `unverified`로 보고하는 항목이다. 증거의 `collectors`에 남기지만 유효 판정에는 쓰지 않는다.
- 군 사이의 시간 간격과 호스트 부하
- 이어 가기 전후의 호스트 상태 변화: 고정 절 확인은 호출마다 다시 하지만, 고정 값 밖의 상태는 보지 않는다.
- Windows가 아닌 플랫폼에서 정상 종료한 수집기가 남긴 자손 프로세스

## 정식 요약과 판정

`tools/gh51-formal-summary.mjs`가 정식 실행의 요약(AC-17)과 후보 판정(AC-18)을 맡는다. CLI는 `tools/summarize-gh51-formal.mjs <계획> <동결 기록> <실행 디렉터리>...`다. 동결 기록은 등록 때 쓴 JSON(계획 ID, 커밋, UTC 시각, 계획·기록 URL)이다. 실행 디렉터리는 저장소 경로(`docs/benchmarks/gh-51/...`)로 주고, 결과는 실행별 요약과 판정을 JSON으로 출력한다. 출력에 로컬 사용자 이름이나 홈 경로가 있으면 출력하지 않고 실패한다.

`summarizeGh51FormalRun`은 실행 디렉터리 하나를 요약한다.

- `run.json`의 계획 ID가 계획 바이트의 SHA-256과 다르거나, 실행 ID가 `runs.ids`에 없으면 거부한다.
- 계열마다 시도 파일(`<계열>-<k>.jsonl`)과 증거(`.processes.json`)를 짝으로 읽는다. 다음 경우에는 거부한다.
  - 둘 중 하나가 없다.
  - 증거의 계열·시도·예열 수·순열 순서·유효성 규칙이 맞지 않는다.
  - 유효 시도에 `ok`가 아닌 표본이 있거나, 무효 시도에 `ok` 표본이 있다.
  - 증거의 처리 기록(`processRecords`, 격리, 격리 재확인, 고정 파일 재확인)에 `gh51-formal-v1`을 다시 적용한 결과가 기록된 유효성, 무효 사유, 수집기 준비 상태, 시도의 준비 여부, 멈춤 사유, 표본과 다르다. 증거와 표본을 함께 고쳐도 처리 기록과 맞지 않으면 거부된다.
  - 중단 시도(`interrupted`)나 공개 검사로 기록을 버린 시도(`withheld`)가 처리 기록을 갖거나, 유효하거나, 값이 있는 표본을 갖는다.
- 계열별로 유효 시도 수, ceil(p×n) 방식의 p50·p95, 짝 차이를 `gh51PairedSummary`로 낸다. 등록된 비교마다 기준 지표는 그 방향으로, 감시 지표는 방향을 뒤집어(낮을수록 좋은 지표는 후보 − 기준) 요약한다. 등록 기준(`criteria`)도 함께 남긴다.
- 파일 목록(`files`)에 `run.json`, 있으면 `run.stopped.json`, 시도 파일과 증거의 저장소 경로와 SHA-256을 남긴다. 시작 표식(`.started.json`)과 잠금은 넣지 않는다.
- 실행의 끝(`end`)은 증거의 `endedAt` 가운데 가장 늦은 시각이다.
- 다음 경우에는 `usable: false`이고 `problems`에 이유를 남긴다.
  - 등록 인증이 없다(`registration.authenticated`가 `true`가 아니다).
  - 등록 증거가 확인되지 않는다. `run.json`에 남은 GitHub 응답 원문으로 주어진 동결 기록의 등록을 다시 확인한다. 동결 기록이 다른 계획을 가리키거나 실행 시작보다 늦어도 여기에 해당한다. 플래그만으로는 인증된 것으로 보지 않는다.
  - 계획에 고정 절이 없다.
  - 고정 절이 적용되지 않았거나 공개 경로 검사가 꺼졌다.
  - `run.stopped.json`이 있다.
  - `run.lock`이 있다(호출이 실행 중이거나 잠금을 지우지 못하고 끝났다).
  - 끝나지 않은 계열이 있다.
  - 결과 없이 시작 표식만 남은 시도가 있다.
  - 끝 시각(`endedAt`)이 없는 시도가 있다.
  - 다시 계산한 준비 여부(`readiness.ready`)가 `true`가 아닌 유효 시도가 있다. wrappers는 시도의 세 출력에 대한 `compareWrapperGroups`가 `pass`여야 하고, 다른 작업은 모든 수집기의 `measurementReady`가 `true`여야 한다(아래 "Three.js wrappers 적합성 항목"). 준비되기 전에는 채택 판정이 나오지 않는다.

`decideGh51FormalCandidates`는 실행 요약 여러 개로 판정한다.

- 다른 계획의 요약, 같은 실행 ID의 중복, `runs.ids`에 없는 실행은 거부한다. 등록된 실행 가운데 요약이 오지 않은 실행은 `missingRuns`에 남는다.
- 실행을 시작 시각 순서로 센다. 간격은 바로 앞에 시작한 실행의 끝(`end`)에서 다음 실행의 시작까지다. 앞 실행을 셌는지와 관계없이 그 실행의 끝에서 잰다. 쓸 수 없는 실행도 같은 호스트에서 돌았으므로, 다음 실행이 그 영향에서 벗어났는지는 그 실행의 끝을 기준으로 본다. 다음 실행은 세지 않고 `excludedRuns`에 이유와 함께 남긴다.
  - `usable`이 아닌 실행
  - 앞 실행에 끝 시각이 없는 실행
  - 간격이 `runs.minIntervalMinutes`보다 짧은 실행
- `decision.series`의 계열마다, 등록된 비교마다 `gh51CandidateDecision`으로 판정한다. 적합성은 계획에 등록된 상태를 쓴다(`passed` → 통과, `failed` → 거부, `unverified` → 보류).
- 센 실행이 `runs.count`보다 적거나(빠진 실행 포함), 유효 시도가 `validTarget`보다 적으면 보류(`insufficient-evidence`)다.
- 정식 계획은 모든 비교에 부수 비용을 적어야 한다(AC-11). MorphUI 후보(수작업 군이 아닌 군)는 `read-parse-ms`(단위 ms) 상한을 등록하고, 입력을 읽지 않는 수작업 군은 해당 없음으로 적는다. MorphUI 후보의 상한은 등록 규칙과 같아야 한다. 통계량은 p50, 상한은 16.7 ms(`gh51WarmPilotRules.sideCostCapMs`), 계열은 cold이고, 계획에 cold 계열이 있어야 한다. 그래서 예비 실행이나 정식 실행의 값을 본 뒤 상한이나 통계량을 바꿀 수 없다. 실행 요약은 cold 계열의 유효 시도에서 후보 군 수집기 출력의 `read-ms + parse-ms`(둘 다 유한한 0 이상일 때)를 모아, 그 비교의 모든 계열 행의 `sideCost`에 같은 값을 남긴다. 판정은 이 값을 위 규칙대로 상한과 대조한다. 부수 비용은 입력을 읽고 해석하는 첫 표시 비용이다([three.js 런타임 README](../../../runtimes/threejs/README.md)). 예열 뒤에는 JIT와 네트워크 스택이 이미 데워져 있어 이 비용을 작게 잡는다. 그래서 warm 계열을 판정할 때도 부수 비용만은 첫 표시에 해당하는 cold 계열 값으로 판정하고, 기준 지표와 감시 지표는 그 계열(warm) 값으로 판정한다. cold 계열은 기준 지표와 감시 지표로는 판정하지 않고 보고만 한다는 결정은 그대로다. 부수 비용은 군 사이 차이가 아니라 후보 군 한 군의 절대 상한이므로, cold 값의 잡음은 상한을 넘었는지에만 쓰인다. 준비된 래퍼 시도에서는 MorphUI 수집기가 이 두 값을 반드시 내므로(`inputCost` 검사), 등록된 유효성 규칙(`gh51-formal-v1`)과 원시 표본 형식은 바꾸지 않는다.
- 적합성 근거 파일(`conformance.evidence`)은 계획 검사에서 경로와 해시 형식만 본다. 판정은 그 파일을 읽거나 해시를 확인하지 않는다.
- 결과의 `files`에 센 실행마다 모든 파일(`run.json`, 시도 파일, 증거)과 해시를 남긴다.

판정 함수는 받은 요약을 그대로 믿는다. 판정에 쓰는 요약은 공개된 실행 파일로 `summarizeGh51FormalRun`을 다시 실행해 얻는다.

## Three.js wrappers 적합성 항목

wrappers 세 군의 AC-9 비교(`compareWrapperGroups`)는 항목마다 검사 값을 낸다. `true`는 확인해서 통과했다는 뜻이고, `false`는 실패다. `null`은 어느 군도 기록하지 않아 확인하지 않았다는 뜻이다. 이때 모든 군이 그 항목을 `unverified`에 남겨야 하며, 남기지 않으면 실패다. 일부 군만 기록해도 실패다. 비교는 모든 검사가 `true`이고 남은 미검증 항목이 없을 때만 `pass`다. 실패가 없어도 `null`이나 미검증 항목이 있으면 `defer`다.

- 그려지는 노드: ID, 그리기 순서, 클립을 적용한 좌표, 가시성, 색, 불투명도(초기와 숨김 뒤). 세 군이 같아야 한다.
- 그려지지 않는 래퍼(`wrappers`)
  - pass-off와 pass-on은 문서의 모든 UIL 노드를 ID로 조회해 부모, 그리기 순서, 좌표, 클립, 가시성, 불투명도를 남긴다. 두 군의 기록이 같아야 한다.
  - pass-on이 접은 래퍼는 조회할 때 투명 메시로 만들어진다(GH-10). 그래서 조회는 재생과 숨김 스냅숏이 끝난 뒤, 모든 시간 구간 밖에서 한다. 측정한 장면은 조회로 바뀌지 않는다. 초기 상태의 조회는 같은 군을 새로 만든 트리(그리지 않음)에서 한다.
  - 조회는 모든 노드가 루트의 직계 자식이라고 가정한다. 아니면 수집기가 실패하고, 그 시도는 무효가 된다.
  - 래퍼 식별, 형제 순서, 좌표·클립(`non-drawn-wrapper-identity`, `non-drawn-wrapper-sibling-order`, `non-drawn-wrapper-geometry-and-clip`)은 두 군의 기록을 비교해야 확인된다. 한 수집기는 이 세 항목을 확인할 수 없으므로 모든 군이 `unverified`에 남긴다. 비교의 `wrappers` 검사가 통과해야만 비교 결과의 `unverified`에서 세 항목이 빠진다.
- 수작업 군의 래퍼 조회: 수작업 경로는 그려지는 버튼만 만들고 UIL 조회를 제공하지 않는다. 이는 미지원 기능으로 기록한다(`featureDifferences: [{feature: "non-drawn-wrapper-lookup", status: "unsupported"}]`, AC-6). 조회 구조가 없으니 수작업 군은 그만큼 비용이 덜 든다. 이는 수작업 군의 제외 비용([phase2-benchmark.md](../../phase2-benchmark.md))에 해당한다. 수작업 군은 그려지는 노드, 이벤트, 화면으로 비교한다. 조회 코드를 더하면 측정 대상이 바뀌므로 수작업 경로에는 더하지 않는다. MorphUI 군에 이 기능 차이가 있으면 실패다.
- 에셋·폴백: wrappers fixture는 이미지를 참조하지 않는다. 수집기는 문서에서 이미지 참조(`style.image`, `bind.image`)를 찾아 `assets.references`에 남긴다. 참조가 없으면 `notApplicable["asset-fallback"]`에 사유를 적고, 있으면 `asset-fallback`을 `unverified`에 남긴다.
- 포커스(`focus`): 수집기는 트리를 장면에 직접 설치하며 `mountUil`의 입력·포커스 연결을 쓰지 않는다. 그래서 측정 경로에서는 해당 없음이며, 모든 군이 `notApplicable.focus`에 사유를 적는다. MorphUI 포커스 동작은 런타임 계약 시험(GH-10 AC-2, `mountUil`)이 확인한다.
- 호스트 포커스 통과(`hostFocus`)
  - 실행기는 wrappers 군이면 측정 전에 페이지에 호스트 버튼 두 개와 그 사이의 빈 칸을 만든다. 수집기는 측정 뒤 자기 캔버스를 그 칸에 넣는다.
  - 실행기는 앞 버튼에서 Tab을 눌러 뒤 버튼으로, Shift+Tab을 눌러 앞 버튼으로 가는지 기록한다. 실패하면 `{error: "probe-failed"}`를 남긴다. 브라우저 오류 메시지는 로컬 경로를 담을 수 있어 남기지 않는다.
  - 이 확인은 캔버스가 호스트 페이지의 Tab 순서에 끼어들지 않는다는 것만 보여 준다. MorphUI 포커스 의미는 확인하지 않으며, 수집기의 `unverified`와 `measurementReady`도 바꾸지 않는다.
  - 실행기 없이 수집기만 부르면 이 검사는 `null`이고 비교는 `defer`다.

수집기의 `measurementReady`는 그 수집기 혼자 확인할 수 없는 항목이 없을 때만 `true`다. wrappers 수집기는 래퍼 세 항목 때문에 항상 `false`다. 정식 실행에서는 시도의 준비 여부(`readiness`)를 따로 판정한다. wrappers는 시도의 세 출력으로 `compareWrapperGroups`를 실행해 `pass`여야 하고, 다른 작업은 모든 수집기의 `measurementReady`가 `true`여야 한다. 정식 요약은 준비되지 않은 유효 시도가 있는 실행을 쓰지 않는다(위 "정식 요약과 판정").

확인하지 않은 것은 다음과 같다.

- 실행기 호스트 포커스 확인을 실제 Edge에서 실행한 결과: 단위 시험은 가짜 브라우저를 쓴다. 예열 포함 예비 실행에서 처음 확인한다.
- 준비 판정의 기록(AC-23): 근거와 시각을 정식 계획 등록 전에 기록한다.
- 래퍼 조회를 재생 뒤로 옮긴 영향은 브라우저 시험(`renderer.browser-test.js`)으로만 확인했다. node 시험은 수집기를 실행하지 않는다.

## Windows Job 격리 실행

[ADR 0005](../../decisions/0005-benchmark-process-isolation.md)에 따라 `tools/gh51-job-runner`는 명령 하나를 전용 Windows Job에서 실행한다. `tools/gh51-job-process.mjs`의 `runGh51Isolated(gh51JobRunnerPath, {file, args}, {cwd, timeoutMs, maxBytes})`가 이 보조기를 호출한다. 보조기는 `dotnet build tools/gh51-job-runner -c Release`로 빌드하고 PATH의 `dotnet`으로 `Gh51JobRunner.dll`을 실행한다. 따라서 PATH의 `dotnet`에 .NET 11 런타임이 있어야 한다. 프레임워크 의존 apphost(`Gh51JobRunner.exe`)는 런타임을 `DOTNET_ROOT`나 기본 설치 위치에서 찾는다. 이 호스트에서는 기본 위치에 11.0 런타임이 없어 실행되지 않았기 때문에 쓰지 않는다. Native AOT는 네이티브 링커 도구가 필요해 택하지 않았다. 저장소 내부 측정 도구이며 공개 API가 아니다. 시험은 `tools/gh51-job-build.mjs`의 `buildGh51JobRunner()`로 빌드한다. 이 함수는 `obj/build.lock`을 배타적으로 만들어 동시에 실행되는 시험 파일의 빌드를 직렬화한다(10분보다 오래된 잠금은 버린다). `tools/verify.mjs`는 예비 블록 시험을 SDK가 있거나 Windows가 아닐 때만 'GH-51 pilot block' 단계로 실행하고, SDK가 없는 Windows에서는 SKIP으로 기록한다.

실행 파일은 드라이브 문자로 시작하는 경로(`C:\…`)의 `.exe` 파일만 받으며, 응용 프로그램 이름으로 직접 넘기므로 검색 경로를 쓰지 않는다. 배치 파일(`.bat`·`.cmd`)은 `cmd.exe`가 실행하는데, `cmd.exe`는 인자 인용 규칙이 달라 인자가 명령으로 해석될 수 있다. Windows는 실행 방식을 정하기 전에 경로를 정규화한다(끝의 점·공백, `.`·`..` 요소, `/` 구분자). 그래서 `e.bat\.`처럼 문자열 확장자 검사를 피하는 경로도 배치 파일로 실행된다. 래퍼와 보조기는 이미 정규화된 경로(구분자는 `\`뿐이고, 빈 요소, `.`·`..` 요소, 점·공백으로 끝나는 요소가 없는 경로)만 받고, 확장자는 `.exe`만 허용한다. 점으로 끝나는 이름의 디렉터리를 거치는 경로도 이 규칙에 따라 거부한다. 드라이브 문자만 보므로 네트워크 드라이브나 `subst` 드라이브에 연결된 문자도 받는다. 이런 드라이브는 로컬 디스크가 아닐 수 있으므로 정식 실행 계획에서 실행 파일 위치를 고정한다. `.exe` 이름의 하드 링크나 심볼릭 링크가 배치 파일을 가리켜도 Windows는 이를 배치 파일로 실행하지 않고 실행 파일 오류로 끝낸다(시험으로 확인). 드라이브 뒤의 `:`(대체 데이터 스트림 표기), `\\?\`·UNC 경로, 제어 문자도 거부한다(`Invalid job command`, `usage-error`). 검사는 문자열만 보며, 8.3 짧은 이름(`RUNNER~1`)은 정상 경로로 받는다. 짧은 이름의 확장자도 `.exe`여야 한다. 보조기는 검사한 문자열을 그대로 `CreateProcessW`에 넘긴다. `cmd.exe`나 PowerShell 같은 해석기를 실행 파일로 직접 지정하면 인자가 명령으로 해석될 수 있으며, 이때 인자의 안전성은 호출자 책임이다. 보조기는 알 수 없는 옵션, 짝이 없는 토큰, 범위를 벗어난 값(`--timeout-ms` 1–600000, `--max-bytes` 1–16777216)도 `usage-error`로 거부한다.

보조기는 Job에 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`만 설정하고 breakaway를 허용하지 않는다. 자식은 `PROC_THREAD_ATTRIBUTE_JOB_LIST`로 생성 시점에 Job에 넣고, 생성 직후 `IsProcessInJob`으로 소속을 확인한다. 소속이 확인되지 않으면 자식을 종료하고 `isolation-failed`를 반환한다. 상속 핸들은 `PROC_THREAD_ATTRIBUTE_HANDLE_LIST`로 표준 입력(NUL)과 두 출력 파이프에 한정한다. 실행 중에는 25ms마다 조회한 Job의 프로세스 ID를 `processes` 사건으로 내보내고, 끝나면 `result` 한 줄을 낸다. 조회 사이에 시작하고 끝난 프로세스는 ID 목록에 없을 수 있다. 결과의 `totalProcesses`(Job 회계 정보의 누적 수)와 `processIds` 길이를 비교하면 누락 여부를 알 수 있다. 프로토콜 버전은 1이다.

- 정상 종료: 루트가 끝난 뒤 최대 2초 동안 Job이 스스로 비기를 기다린다. 그 뒤에도 남은 프로세스는 `lingeringTerminated`로 세고 Job을 종료한다. 이때 종료 코드가 0이어도 상태는 `ok`가 아니라 `ok-lingering`이다. 수집기가 연 프로세스를 닫고 끝난다는 계약을 어긴 군이므로 정식 실행기는 이 군을 유효 표본으로 보지 않는다. 루트가 끝난 직후 콘솔 호스트가 잠깐 남는 경우가 있어 유예를 둔다.
- 시간 상한(`timeout`), 출력 상한(`output-limit`, 스트림별 `maxBytes`에서 자름), 제어 파이프 닫힘(`controller-closed`)이면 Job 전체를 종료한다.
- 모든 경우에 Job 회계 정보의 `ActiveProcesses`가 10초 안에 0이 되면 `treeCleanup: confirmed`, 아니면 `unverified`다. `confirmed`는 Job에 속한 프로세스가 모두 끝났다는 뜻일 뿐이다. 자식이 WMI, 서비스, COM 서버, 작업 스케줄러처럼 다른 프로세스를 거쳐 만든 프로세스는 Job 밖에 있어 확인 대상이 아니다. 검수에서 WMI로 만든 프로세스가 `confirmed` 뒤에도 살아 있는 것을 확인했다. 브라우저 업데이트나 충돌 보고처럼 브로커를 거쳐 뜨는 프로세스가 여기에 해당할 수 있다. 정식 실행기에서 군 사이에 이름·명령줄 기반 잔존 확인을 보조로 둘지는 후속 결정이다.
- 자식을 만든 뒤 보조기 내부 조회가 실패하면 Job 종료와 배출 확인을 시도하고 `runner-error`를 반환한다. `treeCleanup`은 배출이 확인되면 `confirmed`, 아니면 `unverified`이며 `not-started`로 쓰지 않는다. 루트가 Job 밖에 있으면(`isolation-failed`) 루트를 종료하지만 후손을 셀 수 없어 `unverified`다.
- 보조기 자체가 죽으면 마지막 Job 핸들이 닫혀 Windows가 Job의 프로세스를 종료한다. 이때 결과 줄이 없으므로 Node 래퍼는 `runner-failed`와 `treeCleanup: unverified`를 반환한다. Node 래퍼의 감시 상한은 `timeoutMs`에 30초를 더한 값이다.
- 실행 파일을 찾지 못하면 `spawn-error`와 Win32 오류 코드를 반환하고 `treeCleanup`은 `not-started`다.

2026-12-11 설계 검증에서 확인한 사항은 다음과 같다.

- Windows 11 Pro 10.0.26300에서 보조기 자신이 이미 상위 Job 안에 있었다(`runnerInJob: true`). 중첩 Job 생성과 자식 소속 지정은 성공했다. Windows 10 미만에서는 시작하지 않고 `isolation-unsupported`를 반환한다.
- Edge 158 headless를 띄우는 Three.js 래퍼 수집기를 보조기로 실행했다. 정상 종료에서는 21개, 2.5초 타임아웃에서는 17개 프로세스가 Job에 들어갔고, 두 경우 모두 Job이 0으로 비었다. 별도로 명령줄을 조회한 결과 실행 뒤 headless Edge는 남지 않았다. 이 조회는 Job 배출 확인과 다른 보조 확인이다. Chromium 샌드박스의 자체 Job과도 충돌하지 않았다.
- 제어 프로세스를 강제 종료한 시험에서 실행 중이던 headless Edge 8개와 수집기가 모두 종료됐다.

정책·백신에 의한 실행 차단, 다른 Windows 버전과 상위 Job 제한, 출력 상한 외의 자원 제한은 확인하지 않았다. 예비 블록은 Windows에서 이 보조기를 쓰고 보조기 dll·래퍼 해시를 기록한다. POSIX의 프로세스 그룹 방식(`runGh51PilotTreeBlock`)은 바꾸지 않았다. 이 보조기는 프로세스 정리만 맡으며 측정값의 타당성을 보장하지 않는다.
