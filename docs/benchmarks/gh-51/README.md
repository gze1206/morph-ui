# GH-51 측정 증거

`verifyGh51Registration(planBytes, freeze, start)`는 계획의 원본 바이트에서 SHA-256을 계산하고 전달받은 계획 ID, 고정 커밋의 계획 링크, PR 댓글 링크 및 UTC 등록·시작 순서가 서로 맞는지 검사한다. `freeze`에는 `planId`, `commit`, `planUrl`, `recordUrl`, `timestamp`를, `start`에는 `planId`와 `timestamp`를 전달한다. 계획 파일과 원시 표본을 만들거나 등록하는 기능은 아직 없다.

이 함수는 전달된 메타데이터의 형식과 일관성만 검사한다. GitHub의 댓글 원본, 실제 생성 시각과 고정 커밋의 파일 바이트를 가져오거나 진위를 확인하지 않으므로 검토자가 해당 원본과 비교해야 한다. 측정 계약의 나머지 사전 등록 항목과 실행 기록 검증도 후속 작업이다.

계획 ID는 고정 커밋의 blob 바이트로 계산한다. 이 디렉터리의 JSON 파일은 checkout에서도 LF를 유지한다. `verifyGh51Registration`은 기존 `verifyEvidence`보다 엄격한 UTC·링크 형식을 요구한다.

`gh51BlockOrder(groups, blockIndex)`는 두 군의 교대 또는 세 군의 여섯 순열을 반환한다. `blockIndex`는 무효 블록을 포함한 0부터의 시도 순번이다. 군의 첫 위치를 결정하는 `groups` 입력 순서와 전체 시도 순서를 측정 전에 계획에 등록한다. `gh51NextBlockOrder(groups, plan, validity)`는 유효성 배열의 길이로 다음 시도 순번을 계산하며 중단 뒤에는 순서를 반환하지 않는다. `gh51BlockProgress(plan, validity)`는 사전 판정된 유효 여부만 받아 목표 도달 시 `complete`, 최대 시도에서 부족하면 `defer`, 그 밖에는 `continue`를 반환하고 중단 뒤 추가 블록을 거부한다. 이 함수들은 실제 군 실행, 사전 등록된 제외 규칙의 판정, 예열·캐시 계열 격리 또는 실행 기록 보존을 수행하지 않는다. 두 군의 홀수 시도나 세 군의 미완성 순열 주기, 무효 블록 때문에 위치 균형이 깨질 수 있으므로 실제 순서와 유효 블록의 군별 위치 횟수를 결과에 기록한다.

`gh51EnvironmentGaps(record)`는 환경 항목마다 `{status: 'observed', value: '실제 값'}`, `{status: 'unobserved', reason: '사유'}`, `{status: 'not-applicable', reason: '사유'}` 중 하나를 요구하고 미관측 항목 이름을 반환한다. 값과 사유는 문자열이며 함께 쓸 수 없다. 본 측정의 `profiler`는 관측된 `not-attached`를 요구하고 `debugger`는 관측된 `attached` 또는 `not-attached`를 요구한다. `tools`에는 계측 도구와 버전을 기록한다. 필드 목록은 테스트와 함수에 있다. 이 함수는 환경을 수집하지 않고 값이나 해당 없음의 타당성도 검증하지 않는다. 미관측 항목이 측정·판정에 미치는 영향은 계획과 결과에서 별도로 검토한다. 커밋·군별 빌드와 해시, fixture·에셋 해시, 명령과 기타 계획 항목의 검증은 후속 작업이다.

`verifyGh51CleanSource(root, commit)`는 HEAD가 지정된 전체 커밋과 일치하고 Git status에서 추적 파일·스테이징·미추적 파일 및 하위 모듈 변경이 없는지 검사한다. 최상위 인덱스의 skip-worktree·assume-unchanged 표시는 거부한다. 하위 모듈 내부의 인덱스 표시는 별도로 확인해야 한다. Git 정규화 기준으로 비교하므로 작업 트리의 실제 줄바꿈 바이트가 blob과 달라도 통과할 수 있다. Git이 무시하는 파일의 내용과 검사 이후 변경은 확인하지 않는다. 빌드 입력과 출력·의존성의 해시 및 격리 여부는 별도로 확인해야 한다. 기존 `verifySource`는 일부 경로의 차이를 검사하며 GH-51의 전체 작업 트리 검사 대신 쓰지 않는다.

`verifyGh51FileHashes(root, manifest)`는 명시된 상대 경로와 SHA-256 목록을 순서대로 읽고 작업 트리의 실제 파일 바이트를 비교하며 첫 실패에서 중단한다. 줄바꿈을 정규화하지 않으므로 목록 작성과 검사 시 checkout 설정을 함께 기록한다. 상대 경로의 심볼릭 링크와 중복을 거부한다. Windows에서는 대소문자만 다른 경로를 중복으로 취급하지만 실제 추적 경로의 표기와 일치하는지 확인하지 않는다. macOS 파일 시스템의 대소문자·유니코드 정규화 차이는 처리하지 않는다. 이 함수는 목록이 필요한 입력과 군별 산출물을 모두 포함하는지, 빌드가 명시된 커밋에서 만들어졌는지 확인하지 않는다. 호출자는 검사 중과 이후 파일을 변경하지 않도록 격리하고, 검사와 파일 열기 사이의 변경 가능성을 별도로 통제한다.
