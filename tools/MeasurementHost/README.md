# 측정 기본 연산

## 앵커 기록 시험 형식

6a의 `AnchorRecord.fs`는 결정 기록 한 종류의 버전 1 정규 JSON 바이트와 P-256 ECDSA SHA-256 서명 검증을 시험한다. 정규 바이트는 `"version":1` 다음에 `"kind":"decision"`을 담는다. 판독은 다시 직렬화한 바이트가 원본과 같을 때만 성공하므로 다른 종류나 종류가 없는 기록은 거부된다.

서명 입력은 고정 도메인 접두사 `morph-ui.gh-164.anchor-record.v1`과 NUL 바이트 하나를 정규 바이트 앞에 붙인 것이다. 접두사 없이 만든 서명이나 다른 도메인으로 만든 서명은 거부된다. 받는 서명 형식은 하나다. 서명은 64바이트 IEEE P1363 `r||s`이며 `s`는 P-256 위수 `n`의 절반 이하여야 한다. 같은 서명의 `(r, n-s)` 형태, DER 형식과 다른 길이는 거부된다. 낮은 S 규칙은 같은 `(r, s)` 쌍의 표현을 하나로 정할 뿐이며, 무작위 ECDSA라 한 기록에 유효한 낮은 S 서명은 여럿일 수 있다. 시험 키 서명 함수 `sign`은 항상 이 낮은 S 형식을 만든다. 검증자는 호출자가 제공한 키 식별자와 기록의 식별자를 비교한다. 기본 검증은 항상 거부한다. 테스트 키는 실행 중 생성하며 저장하지 않는다.

6b-1은 저장 증명과 체크포인트의 정규 바이트 및 시험 키 서명을 추가한다. 저장 증명은 호스트와 작업, 수신 확인 해시, 로그 순번과 이전 해시, 결정 순번, 직전 증명 해시, 서비스 세대와 키 식별자를 담는다. 체크포인트는 로그 순번, 머리 SHA-256과 관찰자 키 식별자를 담는다. 두 종류는 각각 `storage-proof`, `checkpoint` kind와 같은 서명 도메인 및 낮은 S 형식을 쓴다.

6b-2는 나머지 기록 다섯 종류를 같은 도메인, 버전 1과 낮은 S 형식으로 추가한다. 키 등록(`key-registration`)은 등록할 키 식별자, 역할, 공개 키, 로그 순번과 이전 해시를 담는다. 역할은 `recovery-root`, `host`, `service`, `observer`, `approver`, `installer` 여섯 가지이고, 공개 키는 플랫폼이 P-256 점으로 가져올 수 있는 소문자 16진수 비압축 점이어야 한다. 키 폐기(`key-revocation`)는 폐기할 키 식별자, 사유(`rotation`, `compromise`, `loss`), 로그 순번과 이전 해시를 담는다. 계획 접수(`plan-receipt`)는 승인 행위, `recoveryId`, 계획 해시, 로그 순번과 이전 해시, 관찰자 시각(유닉스 밀리초, UTC)을 담는다. 행위는 `restore-plan`, `restore-completion`, `fence-release`, `guard-removal` 네 가지다. 계획 승인(`plan-approval`)은 같은 행위와 `recoveryId`, 계획 해시, 접수 항목의 순번과 해시를 담는다. 승인 항목의 로그 순번과 관찰자 시각은 관찰자가 항목을 쓸 때 더하며 8번 단위에서 정한다. 앵커 상태(`anchor-state`)는 호스트와 설치 식별자, 앵커 값 `(generation, sequence, hash)`를 담는다. 모든 종류에서 `keyId`는 서명 키다. 대기 시간, 접수와 승인의 일치, 역할별 키 분리는 판정하지 않는다.

`AnchorProtocol.fs`의 메모리 대역도 같은 형식을 쓴다. 응답 해시는 F# `%A` 출력 대신 `anchor-response` 정규 바이트의 SHA-256이다. 수신 확인 해시는 서명 대상 필드(`anchor-receipt`)와 서명을 함께 담은 `anchor-receipt-envelope` 정규 바이트 앞에 서명과 같은 도메인 접두사를 붙인 입력의 SHA-256이다. 따라서 완료 증거는 저장된 수신 확인 하나에만 묶이며, 서명만 다른 사본의 증거는 거부된다. 수신 확인, 완료 증거(`completion-evidence`), 복원 권한(`recovery-authorization`)의 서명은 고정 문자열 키의 HMAC 대신 역할별 P-256 시험 키의 낮은 S 서명을 소문자 16진수로 적은 것이다. 시험 키는 프로세스마다 새로 만들고, 같은 키와 같은 바이트에는 처음 만든 서명을 다시 쓴다. 대문자 16진수, 다른 키의 서명과 위조 문자열은 거부된다. 오프라인 복원 해제 승인은 6b-2 당시 정리 장벽 복원 대역과 같은 HMAC를 썼고, 단위 14 두 번째 PR에서 신뢰 사슬의 가드 제거 승인으로 바꿨다(아래 단위 14 문단).

키 신뢰는 6a에 없다. 6a의 검증자는 호출자가 건넨 키와 키 식별자를 그대로 쓰며 그 키가 등록됐는지, 폐기됐는지, 역할에 맞는지 판단하지 않는다. 6b는 키 등록·폐기 기록의 바이트와 서명 형식만 정하고, 그 기록으로 키 유효성을 판정하고 집행하는 일은 [앵커 신뢰 계약](../../docs/gh-164-anchor-trust-contract.md)의 12번 단위로 `KeyTrust.fs`가 맡는다. 실행기와 실제 앵커에 연결하지 않으며 정식 실행과 `fsharpSeries` 등록은 비활성이다.

6a의 red 커밋 중 처음 여덟 개는 본문에 실패 출력을 줄여 적었다. 이력을 다시 쓰지 않고 [앵커 결정 기록 red 증거](../../docs/gh-164-anchor-record-red-evidence.md)에 각 커밋을 다시 빌드해 얻은 실제 실패 출력을 남겼다.

## Windows Job 격리 경계

`WindowsJobBoundary.fs`는 명시적으로 생성하는 Windows Job 경계다. 경계는 `MeasurementHost.WindowsJob` DLL을 사용한다. 경계는 자식을 일시 정지 상태로 생성한다. Windows는 생성 시 자식을 Job에 배정한다. Job은 `KILL_ON_JOB_CLOSE`를 사용한다. 경계는 표준 입출력 핸들만 상속한다. 경계는 지정한 환경 목록을 자식에게 전달한다. 경계는 Job의 활성 프로세스 수가 0일 때만 정리 완료를 반환한다. 시작 중 실패는 `IsolationLost`를 반환한다.

시작 중 생성된 자식의 종료나 Job 범위 비움을 확인하지 못하면 경계는 프로세스와 Job 핸들을 보존한다. `JobChild.PendingProcessIds()`는 미확인 프로세스 ID를 반환한다. `JobChild.RetryPendingCleanup(pid)`는 종료와 범위 비움을 다시 확인한 뒤 핸들을 해제한다. 미확인 상태가 남으면 같은 프로세스의 새 시작은 거부한다. 보존 상태는 실행기 프로세스의 메모리에만 있으므로 프로세스 종료 뒤에는 보존되지 않는다. 실행 간 복구와 시작 요청의 외부 직렬화는 실제 활성화의 선행 조건이다.

동일 계정의 자식이 시험용으로 전달받은 Job 핸들 값을 복제한 사실을 확인했다. [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)는 조건과 운영자의 위험 수용 결정을 기록한다. 기본 격리 경계는 계속 모든 시작을 거부한다. 정식 실행기는 실제 경계를 사용하지 않는다. `fsharpSeries`는 비어 있다. 활성화 전 승인 범위에는 별도 `MeasurementHost.WindowsJob.dll`도 포함해야 한다.

`FileRootRegistry.fs`는 Windows 출력 루트의 파일 등록부다. 등록부는 순번 0의 초기 기록과 앵커 기준 해시를 대조한다. 이후 레코드는 순번, 이전 해시, 계획과 실행 식별자, 정규 경로, 볼륨·파일 식별자, 상위 식별자 및 등록 시각을 담는다. 각 레코드는 정규 JSON 바이트의 SHA-256으로 다음 레코드와 앵커에 연결한다. 등록부는 예상하지 않은 파일, 사슬 오류와 앵커 불일치를 거부한다.

등록부는 Windows에서 각 경로 구성 요소를 열린 핸들로 관측한다. 등록부는 재분석 지점과 최종 경로 별칭을 거부한다. 등록부는 등록할 때 빈 디렉터리와 중복·중첩 루트를 검사한다. 등록부는 기록을 읽을 때 루트 식별자를 다시 확인한다. 등록부는 게시와 앵커 확인이 끝날 때까지 관측 핸들을 유지한다. `WithRoot`는 계획·실행·경로가 등록과 일치하면 핸들을 유지한 채 호출자가 제공한 함수를 실행한다. 반환한 목록은 핸들 보호가 끝난 관측 결과이며 실행 허가가 아니다.

등록부는 앵커 작업 전에 세대 표식과 작업 표식을 게시한다. 작업 결과가 불확실하면 등록부는 작업 표식을 보존한다. 앵커는 작업 세대와 준비 요청을 보존해야 한다. 다른 프로세스 세대는 기존 작업 이력을 거부한다. 같은 프로세스의 새 인스턴스는 확인된 사슬을 다시 읽을 수 있다. 복구 절차는 구현하지 않았다.

실제 팩터리는 `FilePublication.Publish`를 사용한다. 호출자는 절대 저장소 루트를 팩터리에 제공한다. 등록부는 상대 출력 경로를 저장소 루트에서 해석한다. 기본 앵커는 모든 요청을 거부한다. 검증된 출력 디렉터리 내용 보호 제공자는 아직 없다. 기본 팩터리는 동작하는 앵커가 있어도 내용 보호 리스가 없으므로 등록을 거부한다. 등록부는 전역 잠금과 등록부 디렉터리 및 상위 경로의 접근 보호를 호출자에게 요구한다. Windows 경로 관측은 호스트 자격이나 접근 제어 정책의 증거가 아니다.

등록 성공과 프로세스 강제 종료 테스트는 아무 동작도 하지 않는 내용 보호 리스와 테스트 앵커를 주입한다. 테스트는 다른 쓰기의 배제를 입증하지 않는다. Windows 프로세스 강제 종료 테스트는 다섯 게시 지점의 상태와 재시작 후 거부를 확인했다. Linux 루트 관측, 전원 장애 시 내구성과 실제 보호 앵커의 동작은 측정하지 않았다. 정식 실행 연결과 `fsharpSeries` 등록은 비활성이다.

파일 장벽 원장은 순번별 불변 기록을 앵커 인터페이스와 대조한다. 첫 앵커 요청 전에 프로세스 세대 표식을 무교체 게시하고, 이전 세대의 표식이나 앵커 작업 이력이 있으면 재시작을 거부한다. 세대 표식은 자동 삭제하지 않으며 승인된 복구는 아직 구현하지 않았다. 앵커 서비스는 작업 ID와 세대를 보존하고 준비한 요청과 확인을 조건부로 대조해야 한다. 앵커 서비스, 경로 신뢰와 프로세스 간 독점 잠금은 별도 선행 조건이며 기본 앵커와 정식 실행은 거부한다. 파일 형식은 현재 구조 시험의 바이트 형식에 기반하며 실제 서비스 연결 전에 호환성을 검증해야 한다.

세대 표식은 `.barrier-generation-` 뒤에 32자리 세대 ID를 붙인 파일이며 내용은 `01` 바이트다. 파일 게시가 내구성을 확인한 다음에만 앵커 준비를 요청한다. 표식의 삭제나 이전 디렉터리 복원에 대한 방어는 신뢰 앵커의 작업 이력과 보호된 경로에 의존한다. 실제 서비스의 결정 로그, 수신 확인 증명과 승인된 복구는 이 단위에서 구현하거나 측정하지 않았다.

현재 각 원장 인스턴스는 새 세대 ID를 만든다. 따라서 같은 프로세스에서 새 인스턴스를 만들어도 이전 인스턴스의 작업이 있으면 재시작처럼 거부한다.

남은 일 11: 원장과 루트 등록부의 `Close()`는 정상으로 끝난 실행의 세대를 닫는다. 저장소가 막히지 않았고(확인되지 않은 쓰기는 모두 저장소를 막는다) 새로 읽은 사슬이 앵커 머리와 맞을 때만, 무교체 게시로 `<표식>.closed` 파일에 ASCII 한 줄 `gh164-generation-closed-v1 <barrier|registry> <세대> <순번> <해시>`와 줄바꿈을 쓴다. 세대는 그 세대의 GUID(소문자 32자리)다. 쓴 것이 없는 저장소는 표식이 없으므로 아무것도 쓰지 않고 닫는다. 닫은 뒤에는 그 저장소가 읽거나 쓰지 않고, 등록부의 프로세스 세대도 다시 쓰지 않는다. 나중 세대는 이전 세대 표식마다 정규 형식의 닫는 파일이 있고, 그 파일이 표식 이름과 같은 세대를 적고, 그 머리가 사슬 안의 기록일 때만 사슬을 받는다. 닫는 파일과 장벽 표식은 16 KiB까지만 읽는다. 닫는 파일이 없는 표식(강제 종료, 실패, 닫기 실패), 표식이 없는 닫는 파일, 바뀐 표식이나 닫는 파일, 정규 형식이 아닌 표식 이름은 지금처럼 거부하며 승인된 오프라인 복구가 필요하다. 시험 대역 앵커는 소유 세대를 프로세스를 넘어 보존하므로, 그 대역 아래의 이전 거부 시험은 그대로다. 닫는 파일은 로컬 표식이므로, 이는 로컬 수신 표식을 재시작 증거로 보지 않는 플랫폼 제안의 규칙을 정상 종료한 세대에 한해 완화한 것이다. 운영자가 이 설계를 승인했다. 닫는 파일에는 서명이 없어서, 관리 디렉터리에 쓸 수 있는 행위자는 강제 종료된 세대의 닫는 파일을 만들 수 있다. 그 행위자는 이미 표식도 지울 수 있다. 남는 방어는 앵커 머리 비교와 장벽 `active` 검사다. 근거와 남은 위험은 [측정 흐름](../../docs/gh-164-measurement-flow.md#남은-일-11-기록-배치)에 적었다.

장벽 파일 이름은 20자리 십진 순번 뒤에 `.record`를 붙인다. 내용은 기존 구조 검증의 바이트 형식이다. 순번은 리틀 엔디언 64비트 정수이며 문자열은 UTF-8 바이트 수를 .NET `BinaryWriter`의 7비트 길이로 접두한다. 이전 해시 뒤 이벤트 태그 0은 초기 기록, 1은 active, 2는 resolved를 뜻하고 나머지 필드는 `CleanupBarrier.recordHash`의 순서와 같다. 사슬 해시는 이 파일의 정확한 바이트에 대한 SHA-256이다. 비정규 바이트, 예상하지 않은 이름과 남은 게시 의도 파일은 검사를 거부한다.

저장소 루트에서 `dotnet run --project tools/MeasurementHost -- compare --fixtures tests/fixtures/measurement-host`를 실행한다. 비교기는 PATH에서 현재 디렉터리를 제외한 절대 경로의 Node 실행 파일을 찾는다. 비교기는 각 fixture의 표준 출력, 표준 오류와 종료 코드를 비교한다. 바이트가 다르면 필드와 첫 차이의 바이트 오프셋을 표시한다. 공통 오류 분류는 `invalid-json`, `invalid-input`, `invalid-operation`이다.

JSON을 표준 입력으로 받는 명령은 최대 8 MiB(8,388,608바이트)를 받는다. 이 크기를 넘으면 `invalid-input`과 종료 코드 1을 반환한다. 기존에는 표준 입력 크기 제한이 없었고 JS가 더 큰 입력을 수용할 수 있으므로 이 제한은 허용 입력의 변경이다. `sha256`의 원시 바이트 입력에는 이 JSON 제한을 적용하지 않는다.

`stringify`는 UTF-8 BOM을 거부한다. 잘못된 UTF-8은 Node의 UTF-8 디코딩처럼 대체 문자로 바꾼다. JSON 객체와 배열은 루트 컨테이너부터 최대 256개까지 중첩할 수 있다. 그 안의 스칼라는 허용하며 257번째 컨테이너는 비어 있어도 `depth-limit` 오류와 종료 코드 1을 반환한다. Node가 더 깊은 입력을 처리할 수 있으므로 이 제한의 입력은 동등하다고 주장하지 않는다.

`fixture-hash`는 `paths` 문자열 배열과 `files` 객체를 입력으로 받는다. 각 경로는 `files`에 있는 64자리 소문자 SHA-256을 가리킨다. 원래 배열 길이가 1이면 파일 해시를 반환한다. 그 밖에는 경로별 해시 객체의 JSON 바이트를 해시한다. 중복 경로도 원래 배열 길이에 포함한다. `percentiles`는 숫자 배열만 받는다. 잘못된 입력은 `invalid-input`을 반환한다.

이 도구는 고정 입력을 비교한다. 기존 브라우저 실행기 전체의 동등성은 증명하지 않는다.

fixture 경로는 단독 UTF-16 서로게이트가 없는 올바른 유니코드 문자열이어야 한다. 경로에 단독 서로게이트가 있으면 두 구현의 결과가 다를 수 있다. 입력 JSON의 구문 깊이가 8192를 넘으면 F#의 오류 분류가 JavaScript와 다를 수 있다. 알 수 없는 연산에 큰 표준 입력을 전달하면 파이프 종료를 비교 오류로 보고할 수 있다.

## raw JSONL

`dotnet run --project tools/MeasurementHost -- jsonl-write <new-output>`은 표준 입력에서 `header`와 `samples`를 담은 JSON 객체를 읽는다. 명령은 검증된 레코드를 UTF-8 JSONL로 쓴다. 출력 파일이 이미 존재하면 덮어쓰지 않는다.

`dotnet run --project tools/MeasurementHost -- jsonl-read <input>`은 표준 입력에서 `planId`, `runId`, `sha256`을 담은 JSON 객체를 읽는다. 명령은 파일 해시, 헤더, 표본 형식과 정규 바이트를 확인한다. 성공하면 `header`와 `samples`를 담은 JSON을 표준 출력으로 낸다. 두 명령은 raw JSONL 16 MiB 제한을 따른다.

정규 JSONL은 헤더와 표본마다 한 줄을 사용한다. 각 줄은 LF로 끝나며 마지막 줄도 LF로 끝난다. 읽기는 엄격한 UTF-8과 기존 JS 재직렬화 바이트를 요구한다. 등록 증거나 실행 출처의 진위는 두 명령이 검증하지 않는다.

읽기 오류는 `invalid-raw-file`(일반 파일이 아님), `raw-too-large`, `raw-hash-mismatch`, `raw-invalid-jsonl`, `raw-header-mismatch`, `raw-invalid-sample`, `raw-invalid-header`, `raw-noncanonical`로 구분한다. 이미 존재하는 출력은 `raw-output-exists`로 보고한다. Unix는 최종 경로의 링크 여부를 열기 전후에 검사하고 비차단으로 열린 파일의 종류를 확인한다. 검사와 열기 사이에 경로가 교체되는 경합은 남는다. Windows는 경로 속성과 열린 핸들의 종류를 확인한다. 어느 플랫폼에서도 읽기는 16 MiB를 넘지 않도록 제한한다. 열린 파일의 종류를 확인할 수 없는 플랫폼은 `unsupported-raw-platform`으로 거부한다. macOS의 파일 확인은 아직 실기 검증하지 않았다.

`block-problems`는 블록 증거의 제외 사유 배열을 출력한다. 입력 JSON의 최대 깊이는 루트부터 256이며 넘으면 `depth-limit`으로 거부한다. 이보다 깊은 입력은 JS와 동등하다고 주장하지 않는다.

`warm-block-status`는 계획된 블록마다 사용 가능 여부와 제외 사유를 출력한다. 전체 웜 통계와 보고서는 계산하지 않는다. 입력 JSON의 깊이가 루트부터 256을 넘으면 `depth-limit`으로 거부한다. 블록 수, 워밍업 수와 정책은 32비트 양의 정수만 지원하며 초과하면 `invalid-input`으로 거부한다. 그룹과 지표 이름이 문자열이 아니어도 `invalid-input`으로 거부한다. JS가 프로토타입 체인이나 배열·문자열의 색인과 속성을 조회하는 입력은 동등성 범위 밖이다. 오류 문구의 JS 동등성은 주장하지 않는다.

`warm-comparison`은 단일 비교의 주 지표와 가드 통계를 출력한다. 표준 입력 JSON은 문자열 `baseline`, `candidate`와 `rules`, `primary`, `guards`를 담는다. `rules`에는 문자열 `primary`, 양의 유한 수 `validTarget`, 음수가 아닌 유한 수 `floorMs`, `gainShare`, `guardShare`와 `guards` 배열이 필요하다. 각 규칙 가드는 문자열 `metric`과 `p50` 또는 `p95`인 `statistic`을 담는다. 입력 `primary`와 각 `guards` 항목은 `baseline`과 `candidate` 숫자 배열을 담는다. 모든 배열은 길이가 같고 비어 있지 않으며 값이 유한하고 음수가 아니어야 한다. 입력 가드와 규칙 가드는 개수와 순서가 일치해야 한다.

입력 깊이가 루트부터 256을 넘으면 `depth-limit`, 지원하지 않는 입력은 `invalid-input`으로 거부한다. 오류 문구의 JS 동등성은 주장하지 않는다. 계산 결과가 넘쳐 비유한 수가 되면 JS JSON 출력처럼 `null`을 쓴다. `warm-comparison`은 블록 수집, 워밍업 정착 판정, 부대 비용과 전체 보고서 조립을 수행하지 않는다.

`warm-settle`은 표준 입력 JSON의 `plan`과 `blocks`에서 워밍업 반복의 백분위수, 꼬리 안정성과 정착 후보를 계산한다. `plan.summary.attempts`와 `plan.warmup`은 각각 1–4096이며 `warm-block-status`의 입력 제한도 따른다. `plan.rules.tailIterations`는 양의 32비트 정수이고 `floorMs`, `warmupShare`, `trendShare`, `trendFloorMs`는 음수가 아닌 유한 수다. `trendFloorMs`가 없거나 null이면 0으로 본다. 제한 밖 입력은 `invalid-input`, JSON 깊이 256 초과는 `depth-limit`으로 거부한다. 전체 보고서와 부대 비용은 계산하지 않는다.

`warm-report`는 `plan`과 `blocks`에서 웜 예비 요약 객체를 조립해 표준 출력에 쓴다. `warm-block-status`, `warm-settle`, `warm-comparison`의 입력 제한을 따르며 `validTarget`은 양의 유한 수이고, `attemptMargin`, `maxAttemptsFloor`, `sideCostCapMs`는 음수가 아닌 유한 수여야 한다. 깊이 256 초과는 `depth-limit`, 범위 밖 입력은 `invalid-input`으로 거부한다. 파일 해시·출처와 공개 경로 확인, 들여쓴 CLI 출력 및 파일 작성은 [후속 이슈 #174](https://github.com/gze1206/morph-ui/issues/174)에서 다룬다.

`paired-summary`는 표준 입력의 `header`, `config`, `samples`로 고정 실행의 짝 비교 요약을 출력한다. 두세 그룹의 순서와 표본 상태를 검사하고 블록 단위 제외 이유와 백분위수를 기록한다. JSON 깊이가 256을 넘으면 `depth-limit`, 잘못된 입력은 `invalid-input`으로 거부한다. `header.planId`는 64자리 소문자 해시 문자열이어야 하며 JS가 문자열로 변환해 수용하는 배열 등은 거부한다. 오류 문구의 동일성은 요구하지 않는다. 실행 출처·등록 검증과 전체 예비 보고서 조립은 수행하지 않는다.

`formal-progress`는 표준 입력의 `plan.validTarget`, `plan.maxAttempts`와 불리언 `validity` 배열로 계열 진행 상태를 출력한다. 목표와 최대 시도는 양의 안전 정수이고 최대 시도는 목표 이상이어야 한다. JSON 깊이 256 초과는 `depth-limit`, 잘못된 입력이나 중단 후 기록은 `invalid-input`으로 거부한다. 파일 증거 검사와 전체 정식 보고서는 수행하지 않는다.

`formal-series`는 정식 계획 검증과 시도 증거·표본의 일치 및 재계산을 마친 `header`, `plan`, `series`, `validity`, `samples`에서 정식 계열의 상태와 주 지표·가드 비교 필드를 조립한다. 입력과 출력 JSON 깊이는 각각 256까지다. 기존 진행·짝 비교 명령의 제한을 따르며 깊이 초과는 `depth-limit`, 잘못된 입력은 `invalid-input`으로 거부한다. 실행 기록·파일 해시·등록·공개 경로 확인, 부대 비용과 전체 정식 보고서 조립은 수행하지 않는다.

`formal-report`는 검증된 정식 계획과 파일·등록·공개 경로 정보가 담긴 `header`, `plan`, `seriesData`, `context`에서 정식 요약을 조립한다. 각 일반 시도의 전체 `evidence`와 표본을 받아 프로세스 상태, 유효성·사유·중단, 표본, collector와 래퍼 또는 비래퍼 readiness를 독립 재계산해 기록과 비교한다. 유효하지만 준비되지 않은 시도에 관한 `context.problems`도 재계산해 확인한다. 중단·보류 시도는 빈 프로세스 기록과 실패·누락 표본을 검증하며 블록 안 표본 순서를 허용한다. 일반 시도는 계획의 그룹·지표 순서대로 표본이 있어야 한다.

지원 범위 밖 입력은 JS가 수용하더라도 `invalid-input`으로 거부한다. 객체가 아닌 `plan.fixed`, 누락되거나 숫자가 아닌 `series.warmup`, 정상 상태의 잘못된 collector 출력, 숫자 배열·URL-safe·패딩 없는 base64, BOM 또는 깊이 256을 넘는 collector 출력과 비문자열 `unverified` 항목, 래퍼 비교 중 JS가 포착하는 예외가 여기에 포함된다. 전체 입력은 8 MiB까지, 입력과 출력 JSON 깊이는 256까지이며 최상위 입력의 깊이 초과는 `depth-limit`이다. `context`의 나머지 문제·시작·종료·파일 목록 및 정식 계획은 사전에 검증된 값으로 취급한다. 명령은 파일 해시·출처·등록·공개 경로 확인, 파일 교체 경합 방지나 CLI 파일 작성을 수행하지 않는다(#174).

`pilot-report`는 사전에 파일 해시와 원시 JSONL, 프로세스 증거를 검증한 `header`, `plan`, `files`, `blocks`에서 예비 요약 객체를 조립한다. `blocks`는 `files`와 같은 순서의 `evidence`와 `samples`를 담으며 블록 번호는 중복할 수 없다. `header.planId`, `header.runId`, `plan.kind`, `plan.cache`, 지표의 `name`·`unit`·`direction`과 각 파일·프로세스의 `path`·`sha256`은 문자열이어야 하고 기존 짝 비교 명령의 입력 제한을 따른다. 표본의 정규 JSONL SHA-256을 해당 파일 해시와 대조한다. Windows 경로 중복 검사에는 .NET 불변 소문자 변환을 사용하므로 일부 유니코드에서 JS의 소문자 변환과 결과가 다를 수 있다. 입력과 출력 JSON 깊이는 각각 256까지다. 이 범위 밖 입력은 JS가 수용하더라도 거부할 수 있다. 파일을 읽거나 파일 자체와 프로세스 증거의 해시·출처·등록을 검증하지 않으며 공개 경로 검사와 CLI 출력도 수행하지 않는다.

`offline-plan`은 표준 입력의 `planBase64`, `freeze`, `start`로 계획 바이트의 SHA-256, 고정 커밋·계획 URL·기록 URL과 UTC 시각 순서를 검증하고 계획 JSON을 출력한다. `planBase64`는 표준 base64 문자열이며 공백은 무시한다. 등록 필드는 문자열이어야 한다. URL은 소문자 `https://github.com`을 포함한 정규 저장소 경로만 받으며 UTC 연도는 0001–9999다. JS가 정규화해 수용하는 다른 URL·형식과 연도 0000은 거부할 수 있다. 입력과 디코드된 계획의 JSON 깊이는 각각 256까지이며 초과하면 `depth-limit`으로 거부한다. 계획 바이트가 잘못된 JSON이거나 BOM으로 시작하면 `invalid-json`과 종료 코드 1을 반환한다. 이 명령은 GitHub 댓글·blob 응답이나 작성자 권한을 인증하지 않는다.

`warm-format`은 입력 JSON을 JS와 같은 두 칸 들여쓰기로 렌더링하는 내부 연산이다. JSON 깊이는 256까지며 초과하면 `depth-limit`과 종료 코드 1을 반환한다. 이 단독 명령은 출처와 개인정보 경로를 검사하지 않는다. `warm-pilot`은 별도로 출처와 공개 경로를 확인한 후 같은 형식의 결과를 출력한다.

`warm-rules`는 입력 JSON이 현재 웜 CLI 등록 규칙과 같은지 검사한다. 객체 속성 순서는 무시하고 배열 순서와 값의 형식은 구분한다. 일치하면 `true`와 개행을 출력하며 불일치는 `invalid-input`, 깊이 256 초과는 `depth-limit`으로 종료 코드 1을 반환한다. 이 검사는 계획 출처, 파일과 공개 경로를 인증하지 않는다.

`warm-assemble`은 이미 검증된 `plan`, `blocks`, `summarizer`를 입력받아 웜 규칙을 확인하고 들여쓴 요약을 조립한다. 파일·출처·개인정보 경로를 검증하지 않으며 공개 CLI가 아니다. 입력·출력 JSON 깊이가 256을 넘으면 `depth-limit`으로 거부한다. 나머지 입력 제한은 `warm-report`와 `warm-rules`를 따른다.

`warm-files`는 표준 입력의 `planBase64`(계획 파일의 원본 바이트), 문자열 `runId`, `files` 목록으로 원시 블록과 프로세스 증거의 해시·계획·실행 ID를 확인하고 블록별 문제와 수집기 출력을 만든다. 실제 JS 블록 리더와 보관 파일 및 순서·오류 변형을 비교한다. 각 파일은 최대 16 MiB인 일반 파일이어야 하며 링크와 특수 파일은 거부한다. stdin은 8 MiB, JSON 컨테이너 깊이는 256으로 제한한다. JS와 달리 그룹과 실행 ID는 문자열이어야 하고 프로세스 레코드는 배열·null·누락이어야 하며, `stdoutBase64`가 바이트 배열 또는 Buffer 객체인 경우 명시적으로 거부한다. 이 명령은 Git 출처·개인정보 공개 경로를 검사하지 않으며 공개 CLI가 아니다.

Windows에서는 JS와 .NET의 유니코드 소문자 변환 차이로 중복 경로를 놓치지 않도록 정규화된 원시·증거 경로에 비ASCII 대소문자 구분 문자, 유니코드 조합 문자 또는 유효한 서로게이트 쌍이 있으면 파일을 읽기 전에 `invalid-input`으로 거부한다. 정규화에는 현재 작업 디렉터리도 포함된다. 이는 JS가 수용하는 일부 경로도 거부하는 제한이다. 대소문자 구분이 없는 한글 등과 단독 서로게이트는 이 제한에 걸리지 않는다.

`public-check-files <파일>...`는 현재 디렉터리의 상위에서 저장소 루트를 찾고 그 안의 파일을 검사한다. 발견 출력은 저장소 기준 상대 경로만 사용한다. 저장소 밖 경로와 개인정보가 포함된 상대 경로, 제어 문자와 줄 구분자가 포함된 경로는 거부한다. 경로 범위 검사는 정규화된 경로를 기준으로 하며 상위 디렉터리 링크가 가리키는 실제 위치를 보장하지 않는다. 파일은 각각 최대 16 MiB이며 일반 파일만 허용한다. 개인정보가 ASCII가 아니거나 입력에 지원하지 않는 U+0130이 있으면 거부한다. 지원 입력의 발견 건수와 종료 상태는 실제 JS CLI와 비교한다. 절대 경로 표시와 파일 읽기 오류, 지원 제한의 오류 문구는 JS와 다르다. 기존 JS CLI는 과거 재현과 차등 비교를 위해 유지한다. `node tests/gh-164-public-files-mutations.mjs`는 임시 복사본에서 경로·검출·종료·크기·Unicode 거부를 변이해 차등 시험이 각각 실패하는지 확인한다.

`public-check`는 표준 입력의 문자열 `text`와 `privacy` 객체의 `home`, `user`를 사용해 원문·유니코드 이스케이프·퍼센트 인코딩·Base64 내부의 비공개 경로를 검사하고 경로를 노출하지 않는 `{safe: boolean}`을 출력한다. JS와 달리 개인정보 `home`과 `user`는 ASCII만 지원하며, 원문 또는 디코딩된 변형에 U+0130이 있으면 JS와 .NET의 소문자 변환 차이로 `invalid-input`을 반환한다. stdin은 8 MiB와 깊이 256으로 제한된다. 이 명령 자체는 파일을 읽지 않으며 전달받은 텍스트만 검사한다.

`warm-pilot <plan.json> <run-id> <manifest.json>`은 계획의 등록 규칙, Git 출처, 파일 해시·프로세스 증거, 웜 요약과 공개 경로를 순서대로 검사한 후 JS 웜 요약 CLI와 같은 들여쓴 JSON을 표준 출력에 쓴다. 실패 시 요약은 출력하지 않는다. 상대 입력 경로는 현재 작업 디렉터리를 기준으로 하며, 출처 저장소는 실행 중인 호스트 어셈블리의 상위 디렉터리에서 `tools/MeasurementHost/MeasurementHost.fsproj`를 찾아 정한다. 찾을 수 없으면 거부한다. 계획·매니페스트와 각 증거 파일에는 일반 파일 및 16 MiB 제한이 적용되며 링크·특수 파일은 거부한다. 웜 파일과 공개 경로 검사에 적힌 그룹·레코드 형식, 유니코드 및 깊이 제한도 적용된다. 저장소의 예열 요약 사용자 지침은 이 명령을 사용하며, JS CLI는 비교 기준과 과거 출처 확인을 위해 보존한다. 저장소 밖 사용자의 전환 여부는 확인하지 않았다.

공개 CLI는 깨끗한 체크아웃에 커밋된 `tools/measurement-host-approvals.json`에서 계획 바이트의 SHA-256, 원래 JS 커밋, 실행 플랫폼과 현재 호스트 DLL의 SHA-256을 대조한다. 항목이 없거나 F# 해시가 미승인·불일치이면 종료 코드 1, 빈 표준 출력과 `unapproved-implementation` 오류를 반환한다. 기존 두 보관 계획은 원래 JS 커밋만 등록되어 있으므로 F# 요약은 승인 전까지 거부된다. 플랫폼 키는 `win32-x64`, `linux-x64`처럼 OS 이름과 .NET 프로세스 아키텍처의 소문자를 쓴다. 플랫폼별 CI의 `Record MeasurementHost DLL SHA-256` 단계 로그와 그 빌드·커밋의 근거를 검토한 뒤 운영자의 커밋 또는 PR 승인으로 해당 해시를 추가한다. 해시 등록은 사후 승인된 F# 재현을 뜻하며 원계획이 F#을 등록했다는 뜻이 아니다.

계획의 형식과 규칙을 읽고 Git HEAD의 매핑을 확인한 뒤 원본 코드·작업 트리를 검사한다. 미등록 또는 미승인 계획과 원본 코드 변경이 함께 있으면 `unapproved-implementation`이 우선이며, 승인된 계획에서 원본 코드가 변경됐으면 `invalid-input`으로 거부한다.

검증 실패 출력은 JS와 바이트가 다르다. JS는 예외 메시지와 경로·스택을 stderr에 쓰지만, 호스트는 경로를 반복하지 않고 고정 오류 코드 한 줄을 stderr에 쓰며 종료 코드 1과 빈 stdout을 반환한다. 인수 오류는 `invalid-operation`, 중복·규칙·출처·해시·공개 경로 거부는 `invalid-input`, 누락 또는 지원하지 않는 파일은 `invalid-raw-file`, 일부 파일 열기 오류는 `raw-io-error`, 잘못된 JSON은 `invalid-json`, 깊이 초과는 `depth-limit`, 파일 크기 초과는 `raw-too-large`를 사용한다. 그 밖의 예외도 `invalid-input`으로 정규화한다. 파일과 입력 형식에 적용되는 위의 명시적 제한은 JS보다 먼저 거부할 수 있다. 지원 범위에서는 계획·규칙과 Git 출처를 확인한 뒤 파일 목록 전체의 중복을 검사하고, 파일 읽기와 해시·증거·요약·공개 경로를 순서대로 검사한다. 회귀 시험은 JS stderr에서 첫 `Error:`, `SyntaxError:` 또는 `TypeError:` 메시지의 안정적인 접두부만 비교해 경로와 Node 버전별 스택을 제외하고, 호스트 stderr는 개행을 포함한 전체 바이트를 비교한다.

현재 출처 검증은 계획 커밋의 JS 요약 파일에 의존한다. 저장소 위치 확인은 F# 프로젝트 파일을 사용한다. 이 파일을 삭제하면 기존 계획의 출처 검증이 실패하므로, 소비자 전환과 함께 과거 계획의 출처 계약을 대체·검증하기 전에는 JS 파일을 삭제할 수 없다.

`historical-source <git-저장소>`는 표준 입력 JSON의 `planBase64`와 `archived`를 검증하는 독립 오프라인 검사다. `planBase64`는 원래 계획 바이트의 표준 base64이며 `archived`는 위 다섯 JS 경로를 키로, 원본 파일 바이트의 표준 base64를 값으로 담는다. 명령은 계획 바이트의 SHA-256과 계획의 원본 커밋이 현재 HEAD에 커밋된 승인 매핑의 유일한 항목과 일치하는지 확인한다. 그 커밋의 Git blob 바이트와 각 보관 파일을 직접 비교하고 일치하면 계획 ID, 원본 커밋과 파일별 SHA-256을 출력한다. Git 객체가 없는 얕은 복제와 일치하지 않는 보관물은 거부한다. 현재 보관 스냅샷 `ec20b5d`는 일부 과거 계획의 원본과 다르므로 그 계획의 다섯 파일에 대한 증거로 사용할 수 없다. 이 검사는 DLL 승인이나 공개 등록을 증명하지 않고, 기존 실행 경로의 승인·출처 검사를 대체하거나 JS 삭제를 승인하지 않는다.

`warm-source <root>`는 표준 입력의 `planCommit`에 대해 Git의 HEAD, 인덱스 플래그, 작업 트리와 계획 커밋의 요약 코드 일치를 검증하고 `{commit, planCommit}`을 출력한다. 환경의 `GIT_` 변수는 자식 Git에 전달하지 않는다. Git 명령의 표준 출력과 표준 오류의 바이트 합계가 1 MiB를 넘으면 자식 프로세스를 종료하고 `invalid-input`으로 거부하며, JS와 같이 별도 실행 시간 제한은 없다. 이 단독 명령은 실행 시점의 Git 상태만 다루며 파일 해시와 공개 경로를 검사하지 않는다. `warm-pilot`은 이 검증을 호출하고 나머지 검사를 이어서 수행한다. 표준 입력은 8 MiB와 깊이 256으로 제한된다.

`block-evidence`는 표준 입력의 `evidenceBase64`, `sha256`, `planId`, `runId`로 프로세스 증거 바이트의 해시, 계획·실행 식별자와 안전한 정수 블록 번호를 확인하고 JSON을 출력한다. 네 필드는 문자열이며 base64 공백은 무시한다. 입력 또는 증거 JSON 깊이 256 초과는 `depth-limit`으로 거부한다. 파일 읽기·Git 출처·공개 경로 검증과 등록 진위 확인은 수행하지 않는다.

`block-evidence-file <path>`는 표준 입력의 `sha256`, `planId`, `runId`로 지정 파일의 바이트를 읽어 `block-evidence`와 같은 검증을 한다. 일반 파일만 받으며 최대 16 MiB다. 파일 종류와 링크 검사는 JSONL 읽기의 플랫폼 제한과 경로 교체 경합을 공유한다. JS가 받는 링크·특수 파일과 크기 초과 파일은 거부하며 Git 출처와 등록 진위 및 공개 경로는 확인하지 않는다.

`evidence-pair <raw-path> <evidence-path>`는 표준 입력의 `planId`, `runId`, `rawSha256`, `evidenceSha256`으로 원시 JSONL과 프로세스 증거를 각각 검증하고 모든 표본의 블록 번호가 증거와 일치하는지 확인한다. 파일 종류·크기와 JSON 깊이 제한은 기존 읽기 명령을 따른다. 이 명령은 Git 출처와 등록 진위, 공개 경로를 검증하지 않는다.

`formal-collector-fixed`는 입력의 `fixed.source`, `fixed.environment.browser`와 `data`가 객체일 때 JS 수집기 고정 출처·브라우저 비교 결과를 출력한다. 입력 깊이 256 초과는 `depth-limit`으로 거부한다. 이는 전체 시도 재계산이나 래퍼 비교가 아니므로 별도의 전체 시도 검증이 필요하다.

`formal-collector-reasons`는 고정 계획과 대상 식별자가 이미 확인된 수집기 데이터에서 워밍업, 고정 출처, 재생·픽셀, 지표 값의 제외 사유를 계산한다. `fixed`·`data.metrics`는 객체, `warmup`은 숫자, `metrics`는 문자열 배열이어야 한다. 입력 깊이 256 초과는 `depth-limit`으로 거부한다. 프로세스 상태·프레임·격리·래퍼 비교와 전체 시도 검증은 포함하지 않는다. JSON 속성 조회는 단독 서로게이트를 포함한 UTF-16 키를 비교하고 중복 키의 마지막 값을 사용한다.

`formal-process-state`는 `record`와 `isolation` 객체에서 프로세스 상태·정리 확인에 따른 예비 분류를 출력한다. `kind`가 `ok`여도 수집기 출력이 유효하다는 뜻은 아니다. 입력 깊이 256 초과는 `depth-limit`으로 거부한다. 출력 디코딩·대상·프레임·격리·래퍼 비교와 전체 시도 검증은 포함하지 않는다.

`formal-environment-state`는 `fixed`, `fixedAfter`, `isolationAfter`와 사전에 계산한 불리언 `cleanupUnconfirmed`로 정식 시도의 격리·고정 파일 제외 사유와 중단 사유를 출력한다. 누락된 선택 필드는 JS처럼 처리하며 중단 사유는 프로세스 정리 미확인, 고정 파일 변경 순으로 우선한다. `cleanupUnconfirmed`가 불리언이 아니면 `invalid-input`, 컨테이너 깊이가 256을 넘으면 `depth-limit`으로 거부한다. 이 단독 명령은 파일을 직접 확인하거나 전체 시도·래퍼 비교를 수행하지 않는다.

`formal-attempt-validity`는 `plan`, `series`, `attempt`, `processRecords`, `isolation`과 선택적인 `isolationAfter`, `fixedAfter`로 세 그룹의 프로세스 상태, 수집기 사유, 프레임과 환경을 결합해 `blockValid`, `invalidReasons`, `stop`을 출력한다. 정식 그룹 `pass-off`, `pass-on`, `manual-optimized`와 객체인 `plan.fixed`가 필요하고, 예상 순서와 다른 기록은 `invalid-input`이다. 검증된 `plan.target`, `plan.groups`, `plan.metrics`, 객체인 `plan.fixed`, 숫자인 `series.warmup`, 안전한 정수 `attempt`, `processRecords`, `isolation`이 필요하다. JS가 분류할 수 있는 `plan.fixed` 누락·null이나 `series.warmup` 누락·비숫자도 `invalid-input`으로 명시적으로 거부한다. 수집기 출력의 필수 대상 필드나 stdout이 없거나 일치하지 않는 경우에도 JS처럼 제외 사유로 집계하지 않고 거부한다. JS가 허용하는 배열·URL-safe·패딩 없는 base64나 잘못된 출력 등 이 호스트의 수집기 디코딩 범위 밖 입력은 불일치를 조용히 집계하지 않고 `invalid-input` 또는 `depth-limit`으로 거부한다. 비래퍼 readiness 정렬에서 JS가 문자열 변환 예외를 내는 입력은 `invalid-input`으로 거부한다. 이 단독 명령은 표본·collector·readiness·래퍼 그룹 비교를 수행하지 않으며 전체 시도 검증을 대체하지 않는다.

`formal-attempt-samples`는 같은 입력으로 정식 시도의 표본 배열을 재계산한다. `formal-attempt-validity`의 입력 제한을 따르며 문자열 `series.cache`와 각 지표의 문자열 `unit`이 추가로 필요하다. JS가 수용할 수 있는 해당 필드의 누락이나 비문자열도 `invalid-input`으로 거부한다. 이 단독 명령은 collector·readiness·래퍼 그룹 비교를 수행하지 않는다.

`formal-attempt-collectors`는 `formal-attempt-validity`와 같은 입력에서 각 그룹의 `measurementReady`와 `unverified` 배열을 JS와 같은 collector 배열로 반환한다. `formal-attempt-readiness`는 같은 입력의 비래퍼 워크로드에 대해 collector 기반 readiness를 반환한다. 이 readiness 명령은 JS가 수용할 수 있는 `unverified` 배열의 비문자열 항목과 래퍼 워크로드를 `invalid-input`으로 명시적으로 거부한다. 두 단독 명령은 기존 8 MiB 표준 입력 제한과 256개 컨테이너 깊이 제한을 따르며 파일 출처 검증을 수행하지 않는다.

`formal-frame-mismatch`는 세 그룹의 이미 검증·디코딩된 수집기 객체 또는 디코딩 실패를 뜻하는 `null`을 `outputs` 배열로 받는다. 세 객체가 모두 존재할 때 프레임 해시가 동일한 64자리 소문자 SHA-256이 아니면 `true`, 하나라도 `null`이면 비교를 수행하지 않고 `false`를 출력한다. 배열 길이나 항목 형식이 다르면 `invalid-input`, 입력 JSON의 컨테이너 깊이가 256을 넘으면 `depth-limit`으로 거부한다. 출력 디코딩, 수집기 유효성·래퍼 비교와 정식 보고서에서의 재검증은 수행하지 않는다.

`formal-collector-decode`는 수집기 프로세스의 `stdoutBase64`를 디코딩해 JSON 객체의 그룹·엔진·workload·stage와 지표 객체를 확인한다. 표준 패딩 base64 문자열만 지원하며 JS가 수용하는 숫자 배열·URL-safe·패딩 없는 입력 등은 `invalid-input`으로 거부한다. 입력과 출력 JSON 깊이 256 초과는 `depth-limit`으로 거부한다. 이 단독 명령은 프로세스 상태·유효성·래퍼 비교와 전체 시도 검증을 수행하지 않는다.

`wrapper-provenance`는 `records` 배열의 세 그룹 출처와 해시를 비교한다. 그룹은 pass-off, pass-on, manual-optimized가 정확히 한 번씩이어야 하며 잘못된 구조는 `invalid-input`으로 거부한다. 기준 `sourceCommit`이 `{"toString":null}`인 경우처럼 JS 정규식 문자열 변환에서 예외가 발생하는 입력도 `invalid-input`으로 거부한다. 이 명령은 래퍼 전체 비교나 formal-report 검증을 수행하지 않는다. 표준 입력은 8 MiB와 컨테이너 깊이 256으로 제한된다.

`wrapper-input-cost`는 정확히 한 번씩 등장하는 세 그룹의 read-ms·parse-ms 조건과 prepare-with-input-ms 요약을 계산한다. 잘못된 그룹 구조는 `invalid-input`으로 거부하며 8 MiB 표준 입력과 256 컨테이너 깊이 제한을 따른다. 이 명령은 이미 파싱된 세 collector 객체만 받으므로 프로세스 상태, 정리 미확인, collector 출력 오류의 우선순위와 JS 분류기가 래퍼 비교를 실행했는지를 직접 판정할 수 없다. 래퍼 전체 비교나 formal-report 검증도 수행하지 않는다.

`wrapper-observations`는 이미 파싱된 세 그룹의 frame, events, hidden, replay, intervals, logical 검사만 계산한다. 잘못된 그룹 구조와 이 검사들에서 JS가 예외를 내는 입력은 `invalid-input`으로 거부한다. 다른 검사에서 먼저 발생하는 예외와 프로세스 실패·정리 중단 우선순위는 이 부분 명령으로 검증할 수 없다. 표준 입력은 8 MiB, 깊이는 컨테이너 256개로 제한되며 래퍼 전체 비교, verdict 및 formal-report 검증은 수행하지 않는다. formal-report 통합 시험은 프로세스 상태와 그룹 순서 조합을 실제 JS 분류기와 호스트 경로로 비교한다.

`wrapper-applicability`는 파싱된 세 그룹의 focus, hostFocus, assets 검사 결과만 계산한다. 잘못된 그룹과 이 검사에서 발생하는 JS 예외는 `invalid-input`으로 거부한다. 다른 검사에서 먼저 발생하는 예외, verdict, 프로세스 상태와 formal-report 검증은 이 부분 명령에서 수행하지 않으며 formal-report 통합 시험은 상태×순서별 JS 분류기와 호스트 결과를 비교한다. 표준 입력은 8 MiB, 깊이는 컨테이너 256개로 제한된다.

`wrapper-identity`는 파싱된 세 그룹의 비표시 래퍼 identity·sibling order·geometry·clip 검사 결과만 계산한다. 잘못된 그룹과 이 검사에서 발생하는 JS 예외는 `invalid-input`으로 거부한다. 다른 검사에서 먼저 발생하는 예외, verdict, 프로세스 상태와 formal-report 검증은 이 부분 명령에서 수행하지 않으며 formal-report 통합 시험은 상태×순서별 JS 분류기와 호스트 결과를 비교한다. 표준 입력은 8 MiB, 깊이는 컨테이너 256개로 제한된다.

`tools/verify.mjs`의 Measurement host evidence 묶음은 테스트 파일 작업자를 최대 4개로 실행하고 묶음 전체를 360초로 제한한다. 이 4개는 작업자가 실행하는 모든 자식 프로세스의 총수 제한이 아니며, 개별 시험의 자식 프로세스 시간 제한은 별도로 적용된다.

자동 초기화 대역은 최초 상태 증명, 부트스트랩 잠금 인계와 두 초기 사슬의 앵커 확인을 연결한다. 거부 또는 중단은 승인된 오프라인 복원을 요구하며 자동 복구하지 않는다. 이 대역은 신원, 접근 제어 또는 내구성을 입증하지 않으며 정식 실행을 활성화하지 않는다.

예약 소유자의 중단은 관찰자 대역이 전달하는 시험 입력이다. 대역은 소유자가 보유한 잠금을 해제하기 전에 복원 필요 상태를 기록하고 앵커 사용을 막는다. 예약을 얻지 못한 경쟁자의 종료는 살아 있는 소유자에게 영향을 주지 않는다. 실제 프로세스 종료 감지와 관찰자 증거는 구현하지 않았다.

Windows에서 `tests/MeasurementHost.Tests/auto-init-mutations.ps1`을 실행하면 임시 복사본에서 유실 검사, 초기 등록부 검사와 중단된 예약 검사, 복원 권한·증거·펜스 검사 및 운영자 중단 기록의 권한·형식·무교체 게시 검사를 변이한다. `-OnlyAbortMutation all`은 운영자 중단 변이만 실행한다. 각 변이는 행동 시험의 단언 실패로 검출되어야 한다. 비CI Windows에서 `tests/MeasurementHost.Tests/auto-init-mutations.ps1 -OnlyJobMutation all`은 복제 관측을 포함한 모든 Job 변이를 실행한다. 기본 실행은 복제 관측 변이를 건너뛴다.

`wrapper-verdict`는 검사 객체와 파싱된 레코드의 미확인 항목에서 verdict를 계산한다. 레코드는 객체여야 하고 `unverified`는 누락·null·문자열 또는 문자열 배열이어야 하며 `cleared`는 누락 또는 문자열 배열이어야 한다. JS가 수용할 수 있는 비문자열 항목과 다른 입력 형태는 `invalid-input`으로 명시적으로 거부한다. 이 부분 명령은 래퍼 검사 계산, 프로세스 상태 또는 formal-report 검증을 수행하지 않으며 표준 입력 8 MiB와 컨테이너 깊이 256 제한을 따른다.
# F# pilot plan schema

`pilot-plan-validate` reads a `gh164-fsharp-pilot-v1` or `gh164-fsharp-pilot-v2` JSON plan from standard input. A valid schema produces `true` followed by a newline; malformed JSON, duplicate or unknown keys, missing fields, and invalid values produce exit code 1, empty stdout and `invalid-input` on stderr. Input is limited to 8 MiB and 256 nesting levels. This is an offline structural check: it neither reads the named files nor observes a browser, authenticates registration, or approves a run. Existing approval mapping checks are unchanged.

`pilot-registration` reads `planBase64`, `freeze`, and `start` from standard input and fetches the named public GitHub comment and blob directly from `https://api.github.com` without credentials. It rejects private and absolute paths throughout the plan using the public-path checker and path validation, and checks the plan schema, hash, timestamps, writer association, comment identity and contents, then emits only the verified plan ID, plan and record URLs, commit, registration time and author association as JSON evidence. Raw GitHub responses are not emitted; re-verification requires fetching them again. Percent-encoded byte sequences in plan strings are rejected. Redirects and any pagination Link header are rejected. Response bodies are limited to 16 MiB per lookup, each lookup has a 30-second timeout, and truncated or unframed HTTP/1 responses are rejected. Rate-limited or inaccessible records fail closed. Failure returns exit code 1, empty stdout and `invalid-input`. This verifies registration only; it does not approve an execution or replace the existing approval mapping. `pilot-registration-fixture` injects responses for tests and never establishes GitHub authenticity or authorizes execution.

`pilot-series-check <plan.json> <freeze.json> <start.json> <absolute-MeasurementBrowser.dll> <absolute-local-browser-path> <absolute-local-collector-path>` is launched with `dotnet` from a MeasurementHost build inside a source checkout. It first validates the new schema and reads the approval map from that clean checkout's committed HEAD. A separate `fsharpSeries` entry must match the plan SHA-256, plan source commit, platform and exact current MeasurementHost and MeasurementBrowser DLL hashes. Missing or mismatched approval returns exit code 1, empty stdout and `unapproved-implementation`. The command then authenticates public registration and invokes the approved browser component, requiring its observed version and binary hash and the current platform to match the plan. The browser path is passed only to the local observer; the collector path is checked locally for links, regular-file reading, and the hash committed in the plan. Neither path is included in the plan or evidence; the observer retains its trusted-path and executable hash checks. Its evidence records the plan ID, checked source commits, platform, DLL hashes, verified registration fields and observation. For v2, the approval entry also contains exact copies of the plan’s `node` and `jsPlaywright` fields. This check does not observe those local executables; a future runner must compare them before execution. The current committed map has no new-series approvals. This check does not create a plan, verify the actual generator, recheck all inputs, or approve execution. Like the browser component, it assumes a trusted local checkout and does not prevent temporary replacement of a DLL between its hash check and execution. `pilot-series-fixture` is test-only and accepts injected evidence; it cannot authorize a run.

새 예비 계열 생성 절차는 [측정 증거 안내](../../docs/benchmarks/gh-51/README.md#새-f-예비-계획-생성)에 있다. 실제 JS 계획 생성기와 F# 주입식 생성기의 공통 웜 정책 경계는 `tests/gh-164-pilot-generation-differential.test.mjs`에서 비교한다. 이 시험은 실제 브라우저 관측이나 승인 증거가 아니다. 기존 JS 계열 계획과 F# v2 계획은 서로 다른 계약이다.

`pilot-plan-create`의 `warmup`은 60–1000, `attempts`는 1–4096의 정수다. 범위 밖 값, 소수, 문자열과 null은 거부한다. 기존 JS 계획 생성 함수는 웜 `warmup`에 같은 정수 범위를 적용하지만 `attempts`에 이 제한을 적용하지 않는다. `node tests/gh-164-pilot-generation-mutations.mjs`는 차등 시험의 프로세스 오류, 신호, 종료 코드, 표준 출력과 오류 출력 검사를 각각 변이해 탐지하는지 확인한다.

`pilot-plan-create <request.json> <new-plan.json>` reads exactly `browserPath`, `collectorPath`, `nodePath`, `jsPlaywrightPath`, `seriesId`, `warmup` and `attempts`. Paths are local only; the collector must be the current checkout's `runtimes/threejs/gh51-browser-runner.mjs`, and the browser observer is the Debug build of MeasurementBrowser in that checkout. Build both projects first. The command checks clean Git source before and after observation, hashes the current host, collector and fixed fixture inputs, and checks the browser via the existing trusted local observer. The v2 plan records the Node version, platform and binary SHA-256 and the playwright-core version and index.mjs SHA-256. Local paths are not included. The plan records OS family and process CPU architecture, not CPU model. A successful run writes a new UTF-8 file without BOM and with a final newline, emits no stdout, and does not register or approve a plan. Existing files are not overwritten. The generated host DLL hash identifies the running binary but does not prove that binary was built from the checked commit. `pilot-plan-create-fixture` is test-only: its injected facts do not establish source, browser or approval authenticity.

`formal-plan-validate`는 표준 입력의 `gh164-fsharp-formal-v1` 스키마와 공개 경로를 검증한다. 유효하면 `true`를 출력하며 등록이나 실행 승인을 뜻하지 않는다. `formal-plan-create <request.json> <new-plan.json>`은 예비 v2 생성기와 같은 로컬 출처를 관측한다. 요청에는 `formal`, 저장소 상대 경로 배열 `inputPaths`, `browserPath`, `collectorPath`, `nodePath`, `jsPlaywrightPath`가 필요하다. 모든 측정 입력을 빠짐없이 지정할 책임은 계획 작성자에게 있으며 실행기의 고정 입력은 아직 확정되지 않았다. 결과는 BOM 없는 UTF-8과 마지막 개행으로 새 파일에 기록하고 개인 경로를 포함하지 않는다. 기존 파일은 덮어쓰지 않으며 공개 등록과 구현 승인은 별도다. `formal-plan-create-fixture`의 주입 출처는 테스트 전용이다.

`formal-run <plan> <freeze> <start> <run-id> [<max-attempts>]`와 `formal-resume`(같은 인자)은 정식 실행과 재개 명령이다(항목 192 결정 5). `GH164_FORMAL_RUN=1`이고 CI가 아닌 호스트에서만 무엇이든 읽는다. 로컬 경로는 고정 위치의 호스트 설정 파일에서 읽는다. 실행 루트는 `<outputRoot>\<run id>`다. 설정 경로와 실행 루트는 드라이브 루트부터 이름을 바꿀 수 없게 잡은 채로 쓴다. 승인 매핑은 호스트가 든 체크아웃의 Git HEAD에서 읽고, 브라우저 DLL 해시는 `browserDllPath` 파일로 계산한다. 등록 인증과 실행 전 고정 입력 검사를 거친 뒤에만 `FormalCommand.execute`나 `resume`을 부른다. 의존성은 거부 기본값이고 `fsharpSeries`는 비어 있으므로 실제 정식 실행은 일어나지 않는다. 계열이 둘인 계획은 운영자 결정 전까지 거부한다. 성공은 종료 코드 0과 빈 표준 출력이다. 실패하면 `invalid-input`, `unapproved-implementation`, `registration-failed`, `provenance-failed`, `cleanup-unconfirmed`, `collector-timeout`, `collector-failed`, `evidence-conflict` 중 하나와 개행을 표준 오류에 쓰고 1로 끝난다. 단계와 대응표는 [남은 일 9 기록 배치 (명령줄, 단위 5b)](../../docs/gh-164-measurement-flow.md#남은-일-9-기록-배치-명령줄-단위-5b)에 있다.

정식 공개 생성기의 실제 브라우저 통합 시험은 `GH164_BROWSER`에 신뢰된 Chromium 실행 파일 경로를 지정하고 `tests/gh-164-fsharp-formal-schema.test.mjs`를 실행한다. `GH164_BASE_DLL`에 이전 MeasurementHost DLL을 지정하면 예비 생성의 성공 출력과 실패 진단을 이전 버전과 비교한다. 두 변수 없이 실행하는 일반 검증에서는 브라우저 통합 시험을 건너뛴다.

`FormalRunner.fs`는 파일 및 프로세스 연결 없이 이미 판정된 유효성과 검증 결과를 받아 순열, 시도 조합, 중단, 시도 상한과 반복 간격을 계산한다. `recover`의 일치 여부는 호출자가 검증한 추상 입력이며 실제 파일이나 해시를 검증하지 않는다. 원시 증거에 기반한 유효성 재계산과 증거 필드 형식은 운영자 결정 대기다. 전역 잠금 보장이 없으면 새 반복을 거부한다.

`FormalLock.fs`의 정식 잠금 획득(`acquireFormal`)은 단위 15의 호스트 자격 원천이 이 호스트를 자격 있다고 판정할 때만 OS 잠금을 잡고, 잡은 뒤 다시 판정해 거짓이면 핸들을 놓는다. 기본 원천은 거부하며 실행기에는 연결하지 않았다. 보호된 앵커 확인은 이 계층이 하지 않는다. 내부 시험용 조합은 주입된 정책을 잠금 획득 전후에 확인하고, 잠금을 보유한 상태에서 앵커를 확인하며, 확인 실패나 예외 시 핸들을 닫는다. 주입된 검사는 실제 접근 제어, 경로와 파일 식별자, 파일 시스템 허용 목록 또는 앵커의 신뢰성을 증명하지 않는다. 이 계층은 파일을 생성하거나 flush하지 않는다.

호스트 자격 판정(`HostQualification.qualified`)은 승인자가 서명한 `host-evidence` 기록이 범위 버전 `gh164-host-scope-v2`의 다섯 플래그를 모두 주장하고, 각 플래그의 필수 증거와 선행 단위 통과 기록이 모두 `passed`이고, 신뢰 사슬의 `host-qualification` 항목이 같은 키 ID로 그 기록의 해시를 승인했고, 승인자 키가 현재 신뢰 머리까지 폐기되지 않았고, 폐기 펜스가 없고, 현재 호스트의 관측(OS 빌드, 파일 시스템, 볼륨, 저장 장치, 런타임, 관리 경로, ACL, 서비스와 관찰자 버전, 호스트 설정 파일 바이트의 SHA-256, 측정 호스트 어셈블리의 SHA-256)이 기록과 모두 같을 때만 참이다. 기록은 원본 커밋과 항목별 TRX 시험 실행 ID도 담는다. 호스트 설정 파일(`host-settings.json`, 스키마 `gh164-host-settings-v1`)은 고정 위치 `%ProgramData%\morph-ui\gh164\host-settings.json`에 두는 관리자 소유 설정이다. 관리 디렉터리, 서명된 기록 파일 경로, 서비스와 관찰자 버전, 측정 호스트 키 인증서의 지문(40자 대문자 16진수)을 담는다. 서비스 주소는 사설 IP 리터럴(IPv4 RFC 1918, IPv6 fc00::/7, 정규 표기)과 포트, TLS 서버 이름, 개인 인증 기관 인증서의 SHA-256, 서비스 인증서 공개 키의 SHA-256으로 적는다. 관찰자는 읽기 URL(제공자가 정해지지 않아 지금은 빈 값, 앞뒤 공백, 제어 문자, 2048자 초과만 거부한다)과 읽기 TLS를 고정할 인증 기관 인증서의 SHA-256으로 적는다. 정식 실행의 로컬 경로(결정 5: 원본 체크아웃, 출력 루트, Node, 수집기, 브라우저, 브라우저 DLL, JS Playwright 진입점)도 로컬 완전 경로로 적는다. 출력 루트, 원본, 관리 디렉터리는 서로를 품지 않고, 기록 파일은 출력 루트 밖에, 실행 파일과 라이브러리는 출력 루트와 관리 디렉터리 밖에 있어야 한다. 실행 파일은 실행 디렉터리를 품지도 않아야 하고, 모든 경로는 제어·서식 문자와 공백으로 끝나는 이름을 거부한다. 판독은 경로 문자열만 본다. 8.3 짧은 이름 같은 다른 표기의 겹침은 `FormalLock.formalPathsApart`가 디렉터리 식별자로 판정하며, `formal-run`·`formal-resume`이 경로를 잡은 채로 부른다. `readHostSettings`는 설정 파일을 품는 출력 루트도 거부한다. 판독은 접속하지 않는다. 경로는 아래의 `formal-run`·`formal-resume`만 쓴다. 설정 파일과 기록 파일은 관리 디렉터리 밖에 있어야 하며, 이 조건은 파일 식별자로 판정한다. 배포 조건(관리자가 `morph-ui`·`gh164`를 만들고 상속을 끊은 보호 DACL을 건다)은 측정 흐름 문서에 있다. 예:

```json
{
  "schema": "gh164-host-settings-v1",
  "managementDirectory": "D:\\gh164\\management",
  "hostEvidence": "C:\\ProgramData\\morph-ui\\gh164\\host-evidence.json",
  "serviceVersion": "service-1",
  "observerVersion": "observer-1",
  "hostKeyThumbprint": "0123456789ABCDEF0123456789ABCDEF01234567",
  "serviceAddress": "192.168.10.20",
  "servicePort": "8443",
  "serviceServerName": "anchor.home.arpa",
  "serviceCaSha256": "0123abcd0123abcd0123abcd0123abcd0123abcd0123abcd0123abcd0123abcd",
  "serviceKeySha256": "4567ef894567ef894567ef894567ef894567ef894567ef894567ef894567ef89",
  "observerReadUrl": "https://observer.example/gh164/log/",
  "observerReadCaSha256": "fedc9876fedc9876fedc9876fedc9876fedc9876fedc9876fedc9876fedc9876",
  "sourceRoot": "D:\\gh164\\source",
  "outputRoot": "E:\\gh164\\runs",
  "nodePath": "C:\\Program Files\\nodejs\\node.exe",
  "collectorPath": "D:\\gh164\\source\\runtimes\\threejs\\gh51-browser-runner.mjs",
  "browserPath": "C:\\gh164\\browser\\chrome-headless-shell.exe",
  "browserDllPath": "C:\\gh164\\host\\MeasurementBrowser.dll",
  "playwrightPath": "C:\\gh164\\playwright\\index.mjs"
}
```

`host-observe [<host-settings.json>]`은 설정 파일(인자가 없으면 고정 위치)을 관리자 소유 설정으로 읽고, 그 관리 디렉터리의 Windows 관측과 설정 해시를 출력한다. `host-evidence-sign <key.pem> <key id> <record.json>`은 `test-` 키 ID와 `GH164_HOST_EVIDENCE_TEST_SIGNING=1`에서만 서명하는 시험 도구이며, 기록 옆 디렉터리의 TRX 파일마다 SHA-256과 `TestRun` ID를 다시 읽어 항목과 맞을 때만 서명하고(`resultsMatch`), 기록 서명과 함께 신뢰 사슬에 넣을 승인 바이트와 그 서명을 출력한다. 신뢰 사슬에는 기록 해시, 호스트·설치 ID, 범위 버전, 키 ID만 남고 호스트 필드는 로컬 기록 파일에만 남는다. `tests/MeasurementHost.Tests/host-qualification.ps1`은 `GH164_HOST_QUALIFICATION=1`에서만 섹션 8의 실험과 선행 단위 시험을 실행해 서명 전 기록을 만든다. `FileQualificationSource(settingsPath, trust)`는 설정 파일과 그 파일이 가리키는 기록 파일을 관리자 소유 설정으로만 읽는다(`readAdministratorFile`). 파일과 그 디렉터리는 Administrators나 SYSTEM 소유이고 그 둘만 바꿀 수 있어야 하며, 드라이브 루트부터 파일까지 재분석 지점이 없어야 하고, 내용은 검사한 핸들에서 읽는다. `observeWindows`도 관리 디렉터리의 조상에 재분석 지점이 있으면 관측하지 않는다. 배치와 남은 증거는 [측정 흐름의 단위 15 기록 배치](../../docs/gh-164-measurement-flow.md#단위-15-기록-배치), [남은 일 13·14 기록 배치](../../docs/gh-164-measurement-flow.md#남은-일-1314-기록-배치), [남은 일 9 기록 배치 (호스트 설정 파일)](../../docs/gh-164-measurement-flow.md#남은-일-9-기록-배치-호스트-설정-파일)에 있다. `HostKey.openMachine <runner SID> <thumbprint>`은 설정된 실행기 SID가 지금 프로세스 계정일 때만 시도한다. 그 지문의 인증서를 `LocalMachine\My`에서 읽기 전용으로 찾고 다음 조건을 모두 만족할 때만 연다. 인증서는 유효 기간 안이고 클라이언트 인증 용도를 가진다. 키는 내보낼 수 없는 ECDSA P-256 키다(TPM 공급자. 소프트웨어 KSP는 TPM이 없거나 P-256을 지원하지 않을 때만). 키 소유자는 Administrators나 SYSTEM이다. Administrators·SYSTEM·실행기 말고는 키를 쓸 수 없다. 실행기 항목은 읽기·실행 권한만 주고 쓰기·삭제·DACL·소유자 변경 권한을 주지 않는다. 결과 `HostKey`는 가진 쪽이 해제한다. 키를 만들거나 ACL을 바꾸지 않으며 정식 실행에는 아직 연결하지 않았다. 규칙은 [남은 일 9 기록 배치 (호스트 키)](../../docs/gh-164-measurement-flow.md#남은-일-9-기록-배치-호스트-키)에 있다.

완료 파일의 주장은 `validateRunCompletion`으로 등록된 모든 계열의 종결과 완료 목록 일치를 함께 검사한다. 영구 중단 기록이 있으면 마지막 미완료 시도를 보존한 상태로 중단 사유를 반환할 수 있으며 모순된 파일 조합과 중단 사유는 거부한다.

정식 게시 경로는 검증된 호스트·파일 시스템·접근 제어 정책이 없어 거부한다. 내부 플랫폼 게시 실험은 같은 디렉터리의 독점 임시 파일, 파일 flush, 무교체 이동과 디렉터리 flush를 사용하며 정식 실행에 연결하지 않는다. Windows NTFS와 WSL tmpfs의 기존 관측은 전원 장애 내구성과 다른 파일 시스템의 지원을 입증하지 않는다. 임시 파일이나 게시 후 flush 실패는 자동 복구하지 않는다.

앵커 프로토콜 대역은 준비, CAS 결정, 수신 확인, 완료 및 최종 응답을 메모리에서 모형화한다. 프로세스가 재시작하면 승인된 복원 기록으로 해소하지 않은 이전 작업은 완료된 작업을 포함하여 모두 미해결이다. 이 대역은 실제 독립 관찰자, 서명, 합의, 내구성 저장 또는 복원을 구현하지 않으며 정식 실행을 승인하지 않는다. 실제 앵커 제공자는 모든 연산을 계속 거부한다.


앵커 시험 대역은 시험용 발급자의 서명을 사용해 수신 확인과 관찰자 증거의 작업 ID·해시·발급자를 검증한다. 저장 스냅샷에서 대역 객체를 다시 만들며 미확인 작업을 거부한다. 이 서명과 스냅샷은 실제 키 보안이나 내구성의 증거가 아니다.
완료 대역은 검증한 관찰자 증거를 완료 기록과 함께 보존한다. 저장 전 실패와 저장 후 응답 유실은 별도로 주입하며, 두 경우 모두 자동 진행을 거부한다.
서비스 스냅샷은 응답이 실행기에 도달했는지 기록하지 않는다. 실행기의 불확실성과 전달 관찰은 프로세스 메모리에만 두며 재시작 후에는 어느 쪽도 자동 진행하지 않는다.

복원 펜스가 활성화된 앵커 시험 대역은 이미 준비된 지연 CAS와 그 결정·확인 단계도 거부한다. 펜스는 기존 결정과 기록을 보존한다. 복원 시험 대역은 서로 다른 시험용 운영자·승인자, 서비스와 관찰자의 서명 스냅샷, 증거 바이트와 해시, 전후 앵커, 등록부와 장벽 사슬, 만료 및 철회 입력을 검사한다. 승인된 계획에 따라 기존 active를 보존하고 resolved를 추가하며, 부분 초기화의 기준 레코드와 일반 잠금 생성도 모형화한다. 완료 기록 뒤 신뢰 사슬의 가드 제거 승인과 가드 제거·부모 디렉터리 확인 입력이 필요하다. 백업은 해시만 후보로 보존하며 자동 적용하지 않는다. 복원 이력이 있는 앵커를 재구성하면 복원 기록, 해제 증거와 사슬을 검증하기 전까지 새 CAS를 거부한다. 검증 전에 오프라인 복원을 끝내고 해제해도 이 차단은 풀리지 않는다. 복원 머리를 바꾸지 않는 적용은 거부한다. 재시작하거나 검증을 무효화해도 이력이 있으면 다시 검증해야 차단이 풀린다. 앵커 대역은 현재 상태에 대해 복원 이력과 해제 증거를 직접 검증하며 최초 상태 대역은 검증 뒤 별도 인계도 요구한다. 복원 중 중단된 상태에서 새 승인으로 이어서 적용하는 절차는 이 대역에 없으며 펜스를 유지한다. 시험용 camel-case JSON 직렬화와 계획 승인·스냅샷 증명의 HMAC은 영구 기록 형식이나 실제 신원·서명·내구성의 증거가 아니다. 프로세스 종료, 격리 범위, 파일 식별자, 접근 제어와 잠금 보유는 주입된 시험 관측값이며 실제 환경에서 검증하지 않았다. 운영자 중단은 아래 `OperatorAbort.fs` 대역으로 따로 모형화한다.

`OperatorAbort.fs`는 운영자 결정에 따라 중단 기록을 새 스키마 `gh164-formal-stop-v2`와 사유 `operator-abort`로 정의한다. 기존 `gh164-formal-attempt-evidence-v1`의 세 중단 사유와 판독기는 바꾸지 않으며, v1 판독기는 `operator-abort`를 계속 거부한다. 별도의 `gh164-formal-stop-v1` 기록은 존재한 적이 없다. v2의 이전 판은 `gh164-formal-attempt-evidence-v1` 안의 `stop` 필드다. 기록은 계획·실행·호스트·설치 신원, 운영자와 다른 승인자, 승인 참조, 증거 바이트의 SHA-256, 요청·만료 시각과 시험용 승인 서명을 담는다. 판독기는 64 KiB 이하의 입력만 해독하며 정확한 키 순서와 문자열 값, 정확한 스키마와 사유, BOM 없는 UTF-8, 마지막 개행과 정규 바이트만 허용한다. 실행 ID는 `formal-`로 시작하고 `/`와 `\`를 포함하지 않아야 하며, 만료 시각은 요청 시각보다 뒤여야 한다. 알 수 없는 버전, 누락되거나 빈 승인 참조, 형식이 틀리거나 증거와 다른 해시, 추가·중복 필드는 거부한다. 메모리 중단 대역은 시험용 운영자, 고정된 시험용 승인자, 서명, 유효 기간, 호스트 신원과 증거 해시를 확인한다. 중단은 게시 전에 먼저 실행을 멈추고, 게시 잠금 아래에서 실행별 기록을 무교체로 한 번만 게시한다. 같은 실행의 동시 중단은 하나만 성공한다. 게시 실패와 응답 유실도 실행 재개를 막는다. 게시 전 실패 뒤 재시작에서도 재개를 막는 동작은 스냅샷의 `Stopped`가 보존된다는 가정에 기댄다. 실제 구현에서는 이 중단 의도를 게시 전에 내구성 있게 기록해야 하며 이 부분은 측정하지 않았다. 게시된 기록만 남고 `Stopped`가 비어 있어도 그 실행은 거부한다. 읽을 수 없거나 다른 실행 이름에 놓인 기록은 모든 실행을 막는다. 중단과 자식 종료 관찰(PID 부재 포함)은 정리 장벽, 앵커와 복원 펜스를 바꾸지 않는다. `childExited` 인자는 의도적으로 어떤 동작에도 쓰이지 않는다. 장벽이 이미 해소된 뒤의 중단은 해소된 사슬을 그대로 두고 중단된 실행만 막는다. 이때 다른 실행의 새 자식은 장벽에 `active` 기록이 없으므로 허용된다. 중단 당시 살아 있는 자식을 막는 일은 그 자식의 `active` 기록이 맡으며, 이 대역은 자식 시작 때 `active`를 게시하는 경로를 모형화하지 않는다. 새 자식은 중단되지 않은 실행에서 기존 복원 검증이 통과할 때만 시작할 수 있으며, 복원과 해제를 마쳐도 중단된 실행은 다시 시작하지 않는다. 이 대역의 신원, 서명과 프로세스 종료는 주입된 값이다. 무교체 게시의 원자성은 메모리 잠금으로만 모형화했으며, 원자성과 내구성 모두 실제 저장소에서 측정하지 않았다. 정식 실행과 `fsharpSeries` 등록은 비활성이다.

`CollectionAdapter.fs`는 플랫폼 연결 제안의 네 번째 단위인 격리 경계와 수집 어댑터의 계약이다. 어댑터는 한 시도의 세 군을 계획 순열 순서대로 실행하고 군마다 증거의 `processes` 항목과 같은 어휘로 `status`와 `treeCleanup`을 기록한다. 자식 명령은 `node [collector, browser, js-playwright, "-", group, workload, warmup]` 인자 배열이다. 환경은 파일럿 허용 목록의 18개 변수 중 값이 있는 것만 넘기고 나머지는 비운다. 첫 자식을 시작하기 전에 모든 입력을 검사한다. 경로는 절대 경로여야 하고 NUL을 포함할 수 없으며, 시간 상한은 1~120000 ms이고 군은 서로 다른 세 개여야 한다. stdout과 stderr는 동시에 읽고 각각 1 MiB를 넘으면 `output-limit`으로 멈춘다. 시간 상한을 넘으면 `timeout`이며 두 상한 중 먼저 관측한 쪽이 상태가 된다. 정상 종료를 포함해 시작된 모든 자식은 격리 범위 전체를 종료하고 확인한다. 범위 확인이 실패하거나 예외를 내거나, 종료 뒤 파이프가 5초 안에 닫히지 않으면 `unverified`다. 경계가 프로세스를 만들지 않았다고 보고하면 `not-started`다. 시작 중 예외나 범위 이탈은 `isolation-failed`와 `unverified`, 감시 중 예외는 `runner-error`와 `unverified`로 기록한다. 증거 검증기와 같은 규칙으로 정리가 확인되지 않으면 다음 군을 시작하지 않고 나머지를 `not-run`으로 기록한다. Windows Job은 `confirmed`와 `not-started` 외의 정리를, 프로세스 트리는 `exit-failed`도 미확인으로 본다. 수집기 stdout은 `ok`이고 정리가 확인된 군에서만 넘기며 stderr는 넘기지 않는다. 레거시 JS의 `collector-exited`는 만들지 않는다.

기본 경계 `defaultBoundary`는 모든 시작을 `isolation-unsupported`로 거부한다. 별도의 Windows Job 경계는 구현했다. Linux 세션·프로세스 그룹 경계는 구현하지 않았다. 호스트별 격리, 환경 전달, 입력 교체(TOCTOU) 실험과 수집 계약 시험 전에는 연결하지 않는다. 어댑터 단위 시험은 메모리의 가짜 경계와 가짜 자식을 사용한다. 별도의 Windows Job 시험은 실제 프로세스 생성, 환경 전달과 정리 동작을 확인한다. 어댑터는 허용 목록의 값을 경계에 넘긴다. Windows Job 경계는 전달받은 목록을 자식의 전체 환경으로 사용한다. 자식이 시작한 프로그램이 환경을 다시 바꾸는 경우는 별도 문제다. [GH-51 측정 기록](../../docs/benchmarks/gh-51/README.md)에 따르면 Windows의 libuv는 node가 시작하는 프로세스에 `USERDOMAIN`과 `USERNAME`을 다시 넣는데, 이 둘은 허용 목록에 없다. 경계 계약은 `CollectionAdapter.fs`의 형식 주석에 적었다. `NotStarted`는 프로세스를 전혀 만들지 않은 경우에만 쓰고, `ChildSpec.Environment`는 환경 전체이며, 정리 확인은 범위 조회로만 하고 PID 부재로 하지 않는다. 범위 핸들은 실행기가 소유한다. 어댑터는 시작한 자식마다 범위 종료와 파이프 비우기를 마친 뒤 `ReleaseScope`를 한 번 부른다. 감시 중 예외가 나도 같은 순서로 종료하고 놓으며, 그 군은 `runner-error`와 `unverified`다. 놓기가 예외를 내면 정리 미확인이다. 놓기는 정리 확인이 아니다. 어댑터는 읽기가 끝난 스트림을 닫는다. 닫기에 실패하면 정리를 미확인으로 둔다. 비우기 대기를 넘긴 읽기와 스트림은 닫지 않고 버린다. 경계는 `JobHandle`로 Windows Job 핸들 계약을 밝힌다. `RunnerOnlyKillOnClose`는 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)의 1번 선택지, 즉 운영자 결정 13이다. 실행기는 Job에 `KILL_ON_JOB_CLOSE`를 켠다. 실행기는 Job 핸들을 상속하거나 직접 복제하지 않는다. 운영자는 같은 계정의 자식이 핸들을 복제할 수 있는 위험을 수용했다. 기본 경계는 아무 계약도 약속하지 않으므로 `UnspecifiedJobHandle`이다. 정리 장벽의 `active`·`resolved` 게시와 시도 시작 마커는 아래 `FormalAttempt.fs`가 메모리 대역으로 잇는다. 수집기 출력 해석, 고정 입력 재검사와 증거 구성은 아직 연결하지 않았다. 정식 실행과 `fsharpSeries` 등록은 비활성이다.

`FormalAttempt.fs`는 실행기 조율 단위 중 메모리 대역으로 만들 수 있는 부분이다. 한 시도에서 정리 장벽, 시작 마커와 수집 어댑터를 다음 순서로 잇는다. 먼저 계획 ID, 실행 ID, cache, 시도 번호, 군과 수집 요청, 군별 장벽 토큰을 모두 검사한다. 군 이름은 `active` 기록에 들어가므로 장벽 필드 규칙(공백으로 시작·끝나지 않음, 256자 이하, 짝 없는 대리 문자 없음)도 미리 검사한다. 격리 방식과 허용 환경 변수도 이때 읽고, 읽기가 예외를 내면 거부한다. 이어 장벽 사슬이 앵커와 일치하고 미해결 `active`가 없는지(`CleanupBarrier.inspect`가 `StructurallyResolved`) 확인한다. 그다음 `gh164-formal-attempt-start-v1` 시작 마커를 게시한다. 군마다 계획 순열 순서로 `active`를 게시하고 자식을 시작한다. 정리가 확인되면 `resolved`를 게시한다. 경계가 프로세스를 만들지 않은 군은 `NotStarted`, 시작한 군은 `IsolationEnded`로 해소한다. `active` 기록에는 계획·실행 ID, 계열로 쓰는 cache, 시도 번호, 군, 격리 방식과 군마다 새로 만든 토큰을 담는다. 시작 마커는 정확한 키 순서, BOM 없는 UTF-8, 마지막 LF와 UTC 밀리초 시각을 쓴다.

게시 결과는 `Durable`, `Failed`, `Uncertain`이다. 게시자가 예외를 내면 `Uncertain`으로 본다. 장벽이 해소되지 않았거나 검사할 수 없으면 아무것도 게시하지 않고 거부한다. 시작 마커가 `Durable`이 아니면 장벽 기록과 자식을 만들지 않는다. `active`가 `Durable`이 아니면 그 군을 시작하지 않고 그 군과 남은 군을 `not-run`으로 기록한다. 정리가 확인되지 않은 군은 `resolved`를 게시하지 않는다. 판정은 어댑터와 증거 검증기의 정리 미확인 규칙과 같고, 프로세스 트리의 `exit-failed`도 여기에 든다. 이때 장벽은 미해결로 남아 다음 시도를 막는다. `resolved`가 `Durable`이 아니어도 남은 군을 시작하지 않는다. 원장은 불확실한 게시나 예외로 끝난 게시 뒤에 장벽을 해소된 상태로 보고하면 안 된다. 시험 대역은 두 경우 모두 기록을 남기고 앵커를 미확정으로 두어 다음 시도의 장벽 검사가 거부하게 한다. 마커 게시 뒤 자식 준비 중에 환경 조회가 예외를 내면 자식을 만들지 않고 `PreparationFailed`로 멈추며 모든 군을 `not-run`으로 기록한다. 토큰은 한 시도 안에서만 서로 다른지 검사한다. 이전 시도의 토큰을 다시 쓰면 장벽 사슬이 검증 불가가 되므로 기본값은 새 GUID를 쓴다. 자동 복구는 하지 않는다.

호스트 전역 잠금은 호출자가 보유한다고 가정하며 이 모듈은 잠금을 확인하지 않는다. 기본 장벽 원장 `defaultLedger`는 검사를 항상 실패하고, 기본 시도 저장소 `defaultStore`는 모든 게시를 거부한다. 따라서 기본값으로는 시도를 시작할 수 없다. 이 모듈은 CLI에 연결하지 않았다. 시험의 장벽 원장, 저장소, 경계와 자식은 메모리 대역이다. 실제 파일 게시와 flush, 앵커 CAS, 프로세스 생성, 정리 확인과 시각은 측정하지 않았다. 수집기 출력 해석, 비공개 정보 검사, 표본·증거 게시와 중단 기록 게시는 아래 `FormalRun.fs`와 `FormalPublication.fs`가 메모리 대역으로 잇는다. 고정 입력 재검사와 사후 격리 확인은 호출자가 주는 대역 값이다. 이 항목들에는 [증거 계약](../../docs/gh-164-formal-evidence-proposal.md)의 열린 결정이 남아 있고, 실제 JS와의 차등 시험도 필요하다. Windows Job 경계가 `RunnerOnlyKillOnClose`를 밝히지 않거나 그 값을 읽을 때 예외가 나면, 아무것도 게시하지 않고 `JobHandleUnsupported`로 거부한다. 프로세스 트리 경계에서는 이 값을 읽지 않는다. Linux 세션·프로세스 그룹의 부모 종료 동작은 측정하지 않았기 때문이다. 정리 미확인 군의 핸들도 그 군이 끝날 때 놓는다. 이전에는 이 시점을 따로 운영자 결정이 필요한 항목으로 적었는데, 이 단위에서 정했다. 정리 미확인이면 다음 군을 시작하지 않으므로, 시도가 끝날 때까지 들고 있는 것과 차이가 없다. 다른 안은 운영자 조사까지 핸들을 들고 있는 것이다. 그 안은 남은 프로세스를 조사 대상으로 남기지만, 실행기가 조사 동안 살아 있어야 하고, 실행기가 죽으면 이 기본값에서는 결국 핸들이 닫힌다. 운영자는 결정 13으로 이 안을 고르지 않았다. 이 기본값에서 핸들을 닫으면 Job에 남은 프로세스가 끝날 것으로 본다. 다만 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)가 보여 준 범위는 다음뿐이다. 한 Windows 호스트에서, 유일한 보유자를 `TerminateProcess`로 끝냈을 때와 다른 보유자가 핸들을 닫았을 때 5000 ms 안에 끝났다. 상속·복제된 핸들은 없었다. 충돌, 로그오프, 전원 같은 다른 종료와 실제 workload는 측정하지 않았다. 그러므로 놓기만으로 남은 프로세스가 끝났다고 보지 않는다. 그래도 `resolved`는 게시하지 않는다. 장벽의 `active`가 남아 다음 시작을 막고, 정리 확인은 운영자 복구 절차로만 한다. 운영자가 다른 선택지를 고르면 이 계약을 바꾼다.

`runGuarded`는 운영자 중단 여부를 두 번 확인한다. 아무것도 게시하기 전에 한 번 확인하고, 중단이면 `RunAborted`로 거부한다. 군마다 `active`를 게시하기 전에도 확인하고, 중단이면 그 군과 남은 군을 시작하지 않고 `OperatorAborted`로 멈춘다. 중단 상태를 읽을 때 예외가 나면 중단으로 본다. 확인 뒤 `active` 게시와 시작 사이에 들어온 중단은 그 군의 시작을 막지 못한다. 그 군은 실행되고 다음 군의 확인에서 멈춘다. 이미 실행 중인 자식을 중단 요청으로 끊지는 않는다. 그 자식은 시간 상한이나 정상 종료로 끝나고, 정리 확인을 거친 뒤 멈춘다.

`FormalRun.fs`는 실행기 조율 단위의 두 번째 메모리 대역이다. 한 시도를 자동 중단 기록과 운영자 중단에 잇고, 둘이 함께 있을 때의 복구를 판정한다. 시도 결과는 다음과 같다. 정리 미확인으로 멈춘 시도는 `run.stopped.json`을 무교체 게시한다. 형식은 [실행기 제안](../../docs/gh-164-formal-runner-proposal.md)의 예시 형식(`gh164-formal-stop-v1`, 키 순서 `schema`, `planId`, `runId`, `reason`, `stoppedUtc`, BOM 없는 UTF-8, 마지막 LF, UTC 밀리초)이다. 게시가 `Durable`이면 `Stopped`, 실패하거나 불확실하거나 예외면 `StopUnpublished`다. `StopUnpublished`는 진행을 보류하고 운영자가 조사한다. 어느 쪽이든 표본, 증거와 다음 시도는 없다. 운영자 중단으로 멈춘 시도는 `Aborted`이고 v1 기록을 더하지 않는다. 운영자의 v2 기록이 그대로 남는다. `active`·`resolved` 게시 실패와 준비 실패는 v1 사유가 아니므로 기록 없이 `Held`가 된다. 정리 미확인 외의 두 사유(`fixed-input-changed`, `private-evidence`)는 아래 게시 단계에서 감지한다.

`operatorStops`는 `OperatorAbort` 스냅샷을 실행기의 중단 확인으로 바꾼다. 중단 조건은 `OperatorAbort.Fixture.CanStartChild`의 것을 따른다. 중단 의도가 있거나, 그 실행의 기록이 게시됐거나, 읽을 수 없거나 다른 실행 이름에 놓인 기록이 하나라도 있으면 중단이다. 두 가지는 다르다. 손상 기록은 생성 시점이 아니라 읽을 때마다 판정한다. 복원 펜스는 확인하지 않는다. 펜스와 미해결 기록이 있을 때 시작을 막는 일은 장벽 원장의 `Inspect`가 맡는다.

`recover`는 `FormalRunner.recover`의 대조 규칙을 그대로 쓰고, 운영자 중단과의 결합을 이렇게 정한다. 운영자 중단이 있으면 자동 중단과 같이 마지막 시도의 마커만, 또는 마커와 표본(증거 없음)을 허용한다. 이것을 완성 시도로 취급하지는 않는다. 완성 증거의 v1 `stop`은 자동 중단 기록과만 대조한다. v1 증거는 `operator-abort`를 표현할 수 없기 때문이다. 자동 중단과 운영자 중단은 함께 있을 수 있고, 둘 다 영구 종료(`Ended`)다. 완성 시도 뒤의 운영자 중단도 영구 종료다. 완료 기록과 운영자 중단이 함께 있으면 완료와 자동 중단이 함께 있을 때처럼 충돌이다. `run.stopped.json`이 없어도 완성 증거의 `stop`이 있으면 영구 종료한다. `recover`는 계획 ID, 실행 ID, 계열(cache) 하나의 판정이며, 그 결과(`Recovered`)는 `recover`만 만들 수 있다. 다만 `recover`는 저장소를 읽지 않고 시도 목록, 중단 기록, 완료 여부를 호출자에게서 받는다. 그래서 `Recovered`는 호출자가 `recover`를 거쳤다는 것만 보이며, 그 입력이 저장소와 맞는지는 보증하지 않는다. `mayStart`는 열린 실행에서 계열 판정이 `StartNext`일 때만 시작 허가(`StartPermit`)를 만든다. 허가에는 계획 ID, 실행 ID, 계열, 다음 시도 번호가 담긴다. `attempt`는 이 넷이 요청과 모두 맞는 허가를 한 번만 받아들이고, 아니면 `NotPermitted`로 아무것도 게시하지 않는다. 그래서 cold 계열의 허가로 같은 번호의 warm 시도를 시작할 수 없다. 허가는 다른 확인보다 먼저 쓰이므로, 거부된 시도도 허가를 쓴다. 다시 시도하려면 `recover`와 `mayStart`를 다시 거친다. 한 번만 쓸 수 있다는 것은 허가 객체 단위다. 같은 `Recovered`로 `mayStart`를 두 번 부르면 같은 시도의 허가가 둘 나오고, 지금은 두 번째 사용을 마커 무교체 게시만 막는다. 전역 잠금은 아직 연결하지 않았다. 허가가 맞아도 `IStopStore.Recorded`가 `run.stopped.json`이 있다고 하거나 확인할 수 없으면 `StopRecorded`로 거부한다. 운영자 복원으로 장벽의 `active`가 해소된 뒤에도 같은 실행은 다시 시작하지 않는다. `attempt`가 따로 다시 확인하는 것은 중단 기록과 운영자 중단뿐이며, 완료 기록과 계열 판정은 다시 확인하지 않는다. 이 규칙들은 모두 재개를 막는 쪽이며 운영자 복구 범위를 넓히지 않는다.

기본 중단 저장소 `defaultStopStore`는 모든 게시를 거부하고, 기록이 없음을 확인할 수 없으므로 모든 실행에 기록이 있다고 답한다. 기본 운영자 중단 출처 `defaultOperatorStops`는 중단이 없음을 확인할 수 없으므로 모든 실행을 중단으로 본다. 이 모듈은 CLI에 연결하지 않았다. 실제 파일 게시와 flush, 실제 중단 명령과 그 저장소, 실행 중인 자식의 중단 종료, 실제 고정 입력 재검사와 사후 격리 확인, 완료 기록 게시, 전역 잠금, 등록부와 `run.json`은 연결하지 않았다. 레거시 JS의 `run.stopped.json`은 `reason`, `series`, `attempt`, `timestamp`를 쓰므로 이 형식과 다르다. 레거시의 `reason`은 코드가 아니라 문장이다. 레거시는 파일이 없을 때 증거의 `stop`으로 파일을 다시 쓰고 `restoredFromEvidence: true`를 더한다. `recover`는 증거에서 사유만 도출하고 다시 게시하지 않는다. 제안 문서도 다시 게시를 요구하지 않는다. 실제 JS와의 중단 결과 차등 시험은 하지 않았다. [증거 계약](../../docs/gh-164-formal-evidence-proposal.md)에는 비공개 탐지와 정리 미확인이 함께 날 때의 중단 사유가 열린 결정으로 남아 있다. 지금은 정리 미확인 군의 출력을 넘기지 않고 비공개 검사도 없으므로 정리 미확인만 기록한다. 비공개 검사를 연결할 때 이 결정에 따라 게시 순서를 다시 정해야 할 수 있다.

`FormalPublication.fs`와 `FormalRun.fs`의 `finish`는 실행기 조율 단위의 세 번째 메모리 대역이다.

시도를 시작하기 전에 계획 ID, 실행 ID, 계열, 군 이름과 metric 이름을 각각 같은 검사기로 본다. 값마다 두 형태를 검사한다. 하나는 원문 UTF-8 바이트이고(장벽 원장은 문자열을 길이를 앞에 붙인 UTF-8로 쓴다), 다른 하나는 기본 설정의 `Utf8JsonWriter`로 쓴 JSON 문자열 값이다(시작 마커, 표본·증거, 중단 기록). 검사기의 일부 규칙은 따옴표로 감싼 JSON 문자열에만 적용된다. 그래서 공백으로 나눈 base64는 원문에서는 통과하고 JSON에서는 걸린다. 반대로 비ASCII 사용자 이름이 든 역슬래시 경로는 원문에서는 걸리지만, JSON으로 쓰면 역슬래시와 `\u` 이스케이프가 붙어 검사기가 찾지 못한다. 하나라도 공개 검사를 통과하지 못하면 시작 마커를 쓰기 전에 `PrivateIdentity`로 거부한다. 이 값들은 시작 마커, `active` 기록, 표본·증거와 중단 기록에 그대로 들어가기 때문이다. 시작 마커가 실행 ID를 먼저 게시하는 문제는 이 단위 이전부터 있었고, 이 검사로 함께 막는다.

군마다 정리가 확인되고 `resolved`가 확정되면 그 군의 원본 stdout과 stderr를 검사한다. 결과가 `Private`나 `Hold`면 다음 군을 시작하지 않고 `PrivacyHalted`로 남긴다. 증거 계약의 "탐지하면 다음 군을 시작하지 않는다"와 플랫폼 제안의 "자동 중단은 감지 즉시 다음 자식을 금지"를 따른다. 정리가 확인되지 않은 군은 이 검사 전에 어댑터가 이미 멈춘다.

군이 모두 끝나거나 멈춘 뒤 다음 순서로 처리한다. 모든 검사는 첫 게시 전에 끝난다.

1. 비공개 검사: 실행한 모든 자식의 원본 stdout과 stderr를 각각 [증거 계약](../../docs/gh-164-formal-evidence-proposal.md)의 검사기(`FormalEvidence.inspectPublic`)로 본다. 어댑터는 두 스트림을 끝까지 읽었을 때만 원본을 메모리로 넘기고(`Streams.Complete`), 원본은 게시하지 않는다. 출력 상한 초과, 비우기 시간 초과, 읽기 실패(`Unfinished`), UTF-8이 아닌 바이트, NUL 바이트, 앞쪽의 BOM이 하나라도 있으면 `Withheld(OutputUnchecked)`다. UTF-16으로 쓴 ASCII 문자는 NUL이 섞인 유효한 UTF-8이 되어 경로 규칙에 맞지 않으므로 NUL로 보류한다. UTF-16 BOM은 UTF-8로 잘못된 바이트다. 이때는 정리 미확인이어도 중단 기록을 쓰지 않는다. 검사하지 못한 바이트에 비공개 정보가 있는지 알 수 없어서 기록할 사유를 다 정할 수 없기 때문이다. 군별 검사로 멈춘 시도에서 이 검사가 원인을 다시 찾지 못하면 역시 `Withheld(OutputUnchecked)`다.
2. 정리 미확인: 사유는 `cleanup-unconfirmed`이고, 비공개 경로가 함께 탐지되면 `private-evidence`도 기록한다. 운영자가 두 사유를 모두 기록하도록 정했다. 증거 계약의 우선순위에 따라 고정 입력은 다시 검사하지 않는다.
3. 고정 입력 재검사(`IAfterChecks.FixedAfter`): 예외면 `Withheld(AfterCheckFailed)`다. 값이 하나라도 정상 값과 다르면 `fixed-input-changed`이고, 비공개 경로가 함께 탐지되면 두 사유를 기록한다. 비공개 경로만 있으면 `private-evidence` 하나다.
4. 파일 구성: 중단이 없으면 수집기 stdout을 collector 객체로 정규화하고 `gh164-formal-samples-v1`과 `gh164-formal-attempt-evidence-v1` 바이트를 만든다. 만든 바이트는 `FormalEvidence.validate`로 다시 읽어 확인한다. 검증기가 거부하는 경우(계획 형식 위반, 1 MiB 초과)에는 `Withheld(EvidenceUnbuilt)`다. 사후 격리 값이 `unchanged`, `changed`, `unverified`가 아니거나 예외면 `unverified`로 쓴다.
5. 파일 검사: 만든 두 파일도 같은 검사기로 본다. 비공개 경로가 있으면 `private-evidence` 중단이다. 계획의 이름과 ID는 시작 전에 원문과 JSON 형태로 이미 검사했으므로, 이 단계는 그 검사가 놓친 경우에 대비한 방어용이다. 검사할 수 없는 파일은 `Withheld(EvidenceUnbuilt)`다. 원인이 원본 출력이 아니라 만든 파일이기 때문이다. `buildAttempt`가 1 MiB 초과를 이미 거부하므로 이 경로에는 사실상 닿지 않으며, 변이로도 확인하지 않았다.
6. 게시: 표본을 먼저, 증거를 다음에 무교체 게시한다. 둘 다 `Durable`이면 `Recorded`다. 하나라도 아니면 `ResultUnpublished`로 멈추고, 표본이 확정되지 않으면 증거는 게시하지 않는다.

중단 기록은 다른 파일보다 먼저, 다른 파일 없이 게시한다. 게시 전에 쓸 바이트를 같은 검사기로 본다. 기록에는 계획 ID, 실행 ID, 사유와 시각만 들어간다. 공개 검사를 통과하지 못하면 기록을 쓰지 않고 `StopWithheld`로 진행을 보류한다. 플랫폼 제안 112행의 "중단 기록 자체의 공개 검사가 실패하면 진행을 보류"를 따른다. 시작 전 신원 검사가 있으므로 `attempt`로는 이 경로에 닿지 않고, 시험은 `finish`를 직접 부른다. 사유가 하나면 기존 `gh164-formal-stop-v1` 형식을 그대로 쓴다. 사유가 둘이면 새 `gh164-formal-stop-v3`을 쓴다. v3의 키는 `schema`, `planId`, `runId`, `reasons`, `stoppedUtc` 순서다. `reasons`는 `cleanup-unconfirmed` 또는 `fixed-input-changed` 뒤에 `private-evidence`를 둔 두 항목 배열이다. 그 밖의 사유 목록은 쓰지 않는다. v1과 v2(운영자 중단)의 형식은 바뀌지 않았다. `parseStopRecord`는 v1과 v3만 읽는다. 다시 쓴 바이트가 원본과 같을 때만 받아들이므로 키 순서, 중복·추가 키, 공백과 이스케이프가 다르면 거부한다. v2는 `OperatorAbort.parse`가 읽는다. `recoverReasons`는 v3의 두 사유를 받는다. 완성 증거의 `stop`은 첫 사유와만 대조한다. v3을 쓰는 시도는 증거를 게시하지 않으므로 `private-evidence`가 증거에 나타나지 않는다. `recover`는 사유 하나를 받는 기존 형태를 유지한다.

정규화는 `tools/gh51-formal.mjs`의 `classifyGh51FormalAttempt`와 `tools/gh51-pilot.mjs`의 `collectorMismatch`를 따른다. 바이트는 `Buffer.toString`처럼 UTF-8로 읽고, 중복 키는 마지막 값을 쓰며, `replayPass`와 `hasPixels`는 정확히 `true`일 때만 통과한다. 음의 0은 0으로 쓴다. JSON 직렬화가 같은 값을 쓰기 때문이다. `tests/measurement-host-formal-publication-differential.test.mjs`는 보관된 시도 여섯 개와 변형마다 실제 JS와 F# 경로를 비교한다. 비교 항목은 유효성, 모든 표본의 상태와 값, 증거의 `stop`이다. 비공개 경로 사례에서는 실제 `gh51PublicFindings`와 F# 검사기의 판정을 비교한다. 이 비교는 문자열을 UTF-8로 넣어 `inspectPublic`만 본다. `scanStreams`의 원시 바이트 경로(NUL, BOM, 잘못된 UTF-8, `Unfinished`)는 비교 범위 밖이며 xUnit 시험만 확인한다. 준비 상태, wrappers 비교, 파일 부작용과 JS의 `withheldAttempt` 경로는 비교하지 않는다. JS는 비공개 탐지 시 실패 표본과 증거를 게시하지만 이 경로는 중단 기록만 게시한다. 이것은 제안의 의도된 차이다.

기본 결과 저장소 `defaultResults`는 모든 게시를 거부한다. 기본 사후 검사 `defaultAfter`는 격리를 `unverified`로 답하고 고정 입력 재검사에서 예외를 낸다. 시험의 결과 저장소, 사후 검사, 자식 출력은 메모리 대역이다. 실제 파일 게시와 flush, 별도 고정 입력 재검사 구현은 아래에 설명하며 기본값에는 연결하지 않았다. 실제 격리 확인과 비공개 검사의 누락 범위는 측정하지 않았다. 위에 적은 대로, 검사기는 비ASCII 사용자 이름이 든 역슬래시 경로를 JSON으로 이스케이프한 형태에서 찾지 못한다. 계획 문자열은 원문 검사로 막지만, 다른 경로로 JSON에 들어간 같은 문자열은 막지 못한다. 검사기 자체는 이 단위에서 바꾸지 않았다.

`PlatformProbe.RunJobParent`는 Windows Job 부모 종료 실험의 부모 프로세스에서만 쓰는 탐침이다. 이름 있는 Job을 만들고 생성 시 Job에 넣은 자식과 Job 밖 대조군을 시작한다. `ValidateJobFixture`로 부모와 대조군에 바깥 Job이 없는지, 자식과 손자가 실험 Job에 있는지 확인한 뒤 프로세스 목록을 보고하고 종료를 기다린다. 확인에 실패하면 만든 프로세스를 끝낸다. 실험은 `BarrierTests.fs`에 있으며 `GH164_WINDOWS_JOB_EXPERIMENT=1`일 때만 Windows에서 실행한다. 측정 값과 남은 조건은 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)에 적었다. 이 탐침은 Job 보조기, 수집 어댑터와 실행기 조율에 연결하지 않았으며 기본 격리 경계는 계속 모든 시작을 거부한다.

게시·flush·잠금 탐침은 `PublishLockExperiments.fs`에서 Windows의 `GH164_PUBLISH_LOCK_EXPERIMENT=1`로 선택 실행한다. CI와 다른 운영체제에서는 건너뛴다. 실행은 자식 프로세스와 임시 디렉터리를 정리하며 정리 실패를 시험 실패로 보고한다. 프로세스 종료를 확인하지 못하면 핸들을 닫고 임시 디렉터리를 보존한다. 판독기 종료가 시간 초과되면 판독기가 실제로 끝날 때까지 기다린 뒤 실패를 보고한다. 조건, 관측과 미측정 항목은 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)에 있다. 탐침은 정식 실행에 연결하지 않는다.

`FirstState.fs`는 서명, 시계, 설치 이력, 검사 결과와 앵커를 메모리 시험 대역으로 취급한다. 예약과 최초 증명의 신원·범위·유효 기간·이력 및 검사 조건을 확인하고 nonce 소비와 대역 CAS 결정을 직렬화한다. 대역은 CAS 결정과 nonce 및 초기화 상태를 하나의 스냅샷 전이로 기록한다. 예약 응답이 유실되면 적용 여부와 관계없이 복원 필요 상태를 보존한다. 검사 결과가 불확실하거나 변경돼도 복원 필요 상태를 보존하고 재시도를 거부한다. 같은 프로세스의 시험 대역은 CAS 결정 뒤 응답 수신, 영수증과 관찰자 증거, 완료 응답 확인을 순서대로 수행한다. 중단과 응답 유실은 복원 필요 상태를 남기며 재시작 시 미해결 작업을 자동 재사용하지 않는다. 완료 확인 뒤 재시작의 지속 증거는 구현하지 않았다. 이 대역은 실제 발급자 권한, 시계, 저장 범위 완전성, 접근 제어, 서비스 내구성 또는 플랫폼 보장을 측정하거나 증명하지 않는다. 실제 연결은 후속 단위다.



부트스트랩 인계 시험 대역은 예약 뒤 독점 생성한 가드와 최초 상태 CAS 완료를 확인한 뒤 일반 잠금을 독점 생성하고 두 핸들을 함께 보유한다. 복원 시험 대역은 앵커 펜스와 프로세스 종료 증거를 요구한 뒤 가드와 기존 일반 잠금을 순서대로 얻는다. 중단과 불확실성은 부분 파일과 예약을 보존한다. 이 코드는 파일 식별자, ACL, 디렉터리 내구성이나 독립 서비스의 신뢰를 검증하지 않으며 실제 초기화와 정식 실행에는 연결하지 않는다.

예약만 기록된 상태의 복원 시험은 같은 최초 상태 대역에서 승인된 펜스를 기록하고 예약과 CAS를 직렬화한다. 이 승인과 펜스는 메모리 대역이며 실제 권한이나 내구성을 증명하지 않는다.

최초 상태 대역은 실행기와 복원 호출자가 같은 메모리 서비스 객체를 다시 연결하도록 모델링한다. 그 서비스는 펜스와 CAS를 같은 잠금 아래 직렬화하며 적용된 결정과 응답 유실 이력을 보존한다. 스냅샷만으로 새 대역을 만드는 것은 독립 저장소를 모사할 뿐 기존 서비스에 대한 재연결이 아니다.

`InitialChain.fs`는 최초 상태와 부트스트랩 인계 대역이 확인된 같은 프로세스에서 등록부와 장벽의 순번 0 레코드를 메모리에 게시한다. 게시 기록은 서비스 대역이 공유하며 다른 게시자는 부분 기록을 인수하거나 같은 이름을 다시 게시할 수 없다. 두 레코드의 시험용 SHA-256과 신원·토큰을 앵커 대역의 한 `active` 결정에 묶는다. 부분 게시, 잠금 상실, CAS 응답 유실과 재시작은 복원을 요구한다. 파일 게시의 내구성, 실제 서비스와 관찰자, 신원 및 운영체제 잠금 신뢰성은 이 시험으로 입증하지 않는다. 정식 실행은 비활성 상태다.

루트 등록 시험 대역은 미리 마련된 메모리 기준값에서 시작한다. 각 레코드의 연속 순번과 이전 해시를 재계산하고 등록부 머리의 이전 값과 새 값을 앵커 대역에서 원자적으로 비교·갱신한다. 중복 계획·반복, 주입된 식별자 별칭과 상위·하위 루트, 비어 있지 않거나 검증되지 않은 후보를 거부한다. 게시와 CAS의 장애 및 응답 유실은 기록을 보존하고 재시작 후에도 진행을 거부한다. 경로·식별자·빈 상태는 시험 입력이며 실제 핸들, 잠금, 내구성 또는 자동 초기화의 검증이 아니다.
초기 사슬 활성화 시험에서 같은 서비스 대역을 전달해 등록부 머리가 바뀌는지 확인한다. 정상 작업 이력이 있는 스냅샷도 재시작 시 응답 수신을 증명하지 못하므로 복원 전 진행하지 않는다.

`FilePublication.Publish`는 파일을 같은 디렉터리의 새 임시 이름에 쓰고 파일 flush 후 무교체 이동과 디렉터리 flush를 시도하는 실험용 계층이다. 이동을 시도한 뒤 오류 또는 목적지 디렉터리 flush 실패는 `Uncertain`이다. 의도 파일의 디렉터리 flush 실패와 이동 전 파일 flush 실패는 `Failed`이고 남은 파일을 보존한다. 무교체 이동 충돌은 `Uncertain`이며 기존 목적지와 임시 파일을 보존한다. 이동 뒤 디렉터리 flush 실패는 `Uncertain`이며 게시된 목적지를 보존한다. 이 함수는 경로 구성 요소, 파일 시스템, ACL, 호스트 정책이나 앵커를 검증하지 않으며 정식 실행기에 연결하지 않았다.

`FileAttemptStore`는 시작 마커, 표본, 증거와 중단 기록을 위 게시 계층으로 저장한다. 세 디렉터리 중 하나라도 없거나 임시 파일이 남으면 게시와 중단 부재 확인을 거부한다. 실패나 불확실한 게시 뒤에는 같은 인스턴스의 후속 게시도 거부한다. 이 경계는 경로의 신뢰와 프로세스 간 독점 잠금을 호출자에게 요구하며, 재시작 뒤 불확실성 복구를 자체적으로 보장하지 않는다. 기본 저장소는 여전히 거부하고 정식 실행은 비활성이다. 전원 장애 내구성과 재시작 복구는 측정하지 않았다.

게시 계층은 별도 `.pending-intent-*` 파일과 그 디렉터리를 먼저 flush하고, 파일 이동 뒤 목적지 디렉터리 flush가 성공하기 전에는 의도 파일을 보존한다. 의도 파일이나 임시 파일이 남으면 새 저장소도 진행을 거부하고 원본을 보존한다. 의도 파일 삭제 뒤에는 디렉터리를 다시 flush하지 않으며 삭제의 내구성은 확인하지 않았다. [강제 종료 실험](../../docs/gh-164-platform-experiment-results.md#실행-저장소-게시-중-종료)은 한 Windows 호스트의 두 지점만 관찰했다. 의도 파일 삭제와 반환 사이의 모든 장애, 전원 장애와 승인된 복구 절차는 검증하지 않았다.

경로는 호출자가 잠금과 별도로 고정하고 보호해야 한다. 검사 뒤 `cold`, `warm`, 실행 루트 또는 상위 경로가 심볼릭 링크나 정션으로 교체되지 않도록 핸들 식별자와 접근 제어를 검증해야 한다. 절대·UNC 경로, 별칭, 대소문자·유니코드 정규화, 예약 이름과 끝의 점·공백은 이 저장소가 검증하지 않는다. 독점 잠금만으로 경로 교체를 막을 수 없다. 별도 비관리자 계정의 상위 경로 교체·링크·별칭과 검사와 사용 사이 교체 시험, 루트 식별자와 접근 제어 검증은 실제 연결 및 호스트 활성화의 차단 조건이다.

`RootObservation.fs`는 Windows에서 열린 핸들의 `FileAttributeTagInfo`와 `FileIdInfo`를 조회한다. 일반 디렉터리의 볼륨 일련번호와 128비트 파일 ID만 관찰하며, 조회 실패, 닫힌 핸들, 일반 파일, 재분석 지점과 불완전한 ID는 거부한다. 핸들은 호출자가 열고 소유한다. 호출자가 재분석 지점을 따라 열었다면 대상 핸들만 관찰하므로 원래 경로의 링크 여부는 알 수 없다. 이 값은 경로의 상위 구성 요소, ACL, 원격 파일 시스템의 식별자 안정성 또는 경로 교체 방지를 검증하지 않는다. 호스트 허용 목록, 정식 잠금과 실행기에 연결하지 않았으며 Windows 외 플랫폼은 거부한다.

`WindowsPathObservation.fs`는 호출자가 제공한 신뢰 루트 경로와 파일 ID를 기준으로 각 디렉터리를 재분석 지점을 열도록 지정한 핸들로 열고, 디렉터리 속성·파일 ID·핸들의 최종 DOS 경로를 비교하는 실험용 시점 관측이다. 상위 구성 요소나 최종 항목의 관측 실패, 재분석 지점, ID 또는 경로 불일치는 거부하고 열린 핸들을 닫는다. 성공 시 핸들은 반환된 객체를 닫을 때까지 유지한다. Windows 실기 시험에서는 핸들을 유지한 동안에도 디렉터리 이름 변경이 성공했으므로 핸들 보유를 교체 방지로 간주하지 않는다. 신뢰 루트 위의 구성 요소, ACL, 경합 중 일관성, 호스트 정책과 앵커는 검증하지 않는다. 정식 잠금과 실행기에는 연결하지 않는다.

`WindowsAclVerification.fs`는 호출자가 주입한 SID, 권한 비트, ACE 플래그와 상속 정책을 열린 Windows 디렉터리 핸들의 DACL과 비교한다. 일반 허용 ACE만 수용하며 누락·널 DACL, 빈 목록, 중복, 거부·콜백·객체 ACE, 불명확한 권한 비트, 예상 밖 SID·권한·플래그, 조회 실패와 Windows 외 플랫폼은 거부한다. 핸들에는 보안 설명자를 읽을 권한이 필요하다. 성공은 한 시점의 DACL 관찰일 뿐 소유자의 묵시적 권한, 특권, 그룹 구성원, 상위 경로, 이후 변경이나 호스트 정책을 검증하지 않는다. 정식 잠금과 실행기에 연결하지 않는다.

`ProtectedAnchorBoundary.fs`는 주입된 시험 관측과 가드·잠금 대역을 보유한 동안 앵커 시험 프로토콜을 순서대로 호출한다. 단계마다 관측을 다시 확인하며 실패·예외·응답 유실 또는 핸들 해제 실패는 해당 인스턴스를 차단한다. 기본 경계는 거부한다. 이 차단은 프로세스 메모리에만 있으며 재시작 복구, 실제 서비스 인증, 내구성, 관찰자의 독립성이나 Windows 경로·ACL 보호를 제공하지 않는다. 시험용 수신 및 증거와 저장 확인 값은 실제 보장이 아니다. 정식 실행기와 연결하지 않는다.

같은 파일의 `FormalBoundary`는 단위 16의 실제 구성이다. 관리 디렉터리 핸들(`ManagementGuard`, 삭제 공유 없음, `bootstrap.guard`가 있으면 거부)과 단위 15의 정식 잠금(`formal.lock`)을 쥔 채 실제 `IAnchorStore`로 앵커를 읽고 CAS를 보내며, 실행기 키로 준비 기록과 수신 확인에 서명하고, 서비스가 돌려준 완료 항목과 관찰자가 서명한 저장 증명을 확인한 뒤 앵커를 다시 읽는다. 실행기 신원과 서명 키는 `RunnerKeys`에 담는다. 서비스·관찰자 키는 공개 점만 담는 `PeerKeys`에 담는다. `peerKeysOf ledger serviceKeyId`는 신뢰 사슬 원장에서 이 값을 만든다. 서비스 키는 역할 `service`로 등록되고 원장 머리까지 폐기되지 않은 키이고, 관찰자 키는 원장을 재생할 때 구성으로 준 키다. `peerKeysOf`는 의존성을 구성할 때 한 번 부르므로, 실행 중 `rotation` 폐기는 경계를 멈추지 않는다(`compromise`와 `loss`는 자격 판정의 폐기 펜스로 멈춘다). 경계는 서비스·관찰자의 개인 키를 받지 않는다. 단계마다 호스트 자격과 가드, 관측한 관리 경로와 가드 식별자의 일치를 다시 확인한다. 실패, 예외, 재진입은 그 인스턴스와 같은 관리 디렉터리의 모든 경계를 프로세스가 끝날 때까지 막는다. 차단 키는 정규화한 경로와 디렉터리의 파일 식별자(볼륨 일련번호와 파일 ID)이므로, 새로 만든 인스턴스와 같은 디렉터리를 여는 다른 표기(`\\?\` 접두사, `\\localhost\C$` 공유, 대소문자와 끝 구분자 차이, 부모 경로의 정션)도 막힌다. 식별자를 읽기 전에 실패해도, 존재하는 가장 깊은 조상을 최종 경로로 푼 키(`resolved`, 로컬 관리 공유와 UNC 접두사를 드라이브로 바꾼 뒤)가 남는다. 그래서 디렉터리가 돌아온 뒤 같은 장소를 여는 다른 표기도 같은 프로세스 안에서는 막힌다. 이 키가 없는 표기(최종 경로가 드라이브 경로가 아닌 `\\[::1]\C$` 같은 공유 이름, 매핑한 네트워크 드라이브, 없는 드라이브)는 의존성을 부르기 전에 거부한다. 다른 프로세스와 재시작 뒤에는 이 차단이 남지 않는다. 실행 중인 다른 인스턴스도 다음 확인에서 멈춘다. 수신 확인 제출과 관찰자 읽기는 같은 프로세스 경로(`LocalCompletionPath`)만 있고 네트워크 경로는 없다. 기본값 `refusingFormal`은 거부하며 정식 실행기와 연결하지 않는다.

`FormalCommand.fs`는 단위 17의 정식 실행 명령이다. `execute`는 `GH164_FORMAL_RUN=1`이고 `CI`, `GITHUB_ACTIONS`, `TF_BUILD`가 비어 있을 때만 의존성을 읽으며, 그 밖에는 아무것도 읽지 않고 `Disabled`를 돌려준다. 켜지면 `FormalSession`으로 관리 디렉터리 가드와 정식 잠금을 실행 전체 동안 쥐고, 앵커가 로컬 루트 등록부와 정리 장벽의 마지막 기록 쌍을 묶는지(`hostChainHeadsHash`) 확인하고, 장벽을 검사하고, 빈 실행 루트를 등록한 뒤 계열 결정이 `StartNext`인 동안 `FormalRun.attempt`를 부른다. 두 사슬의 전진은 `HostChains`가 세션을 빌린 `FormalBoundary`의 CAS 한 번으로 앵커에 반영한다. 시도마다, 군의 `active` 기록 전마다, 게시 전마다 세션과 앵커 결합을 다시 판정하고(사슬 CAS는 경계가 단계마다 다시 본다), 실패하면 다음 자식을 시작하지 않고 게시하지 않으며 `QualificationLost`로 끝난다. 사슬 거부와 시도 안의 예외는 관리 디렉터리를 프로세스가 끝날 때까지 막고, 예외는 `QualificationLost`로 바꾼다. `Home`과 `User`가 없으면 시작하지 않는다. 시도나 실행 디렉터리 저장소가 거부할 요청(`FormalAttempt.requestOrder`, `FileAttemptStore.validRun`), 사용자 이름이나 홈 경로가 든 식별자(`identityPublic`), 새 실행에서 계열 결정이 `StartNext`가 아닌 구성은 세션을 열거나 실행 루트를 등록하기 전에 `Refused "input"`으로 거부한다(단위 18). 장벽 검사 뒤 실행 루트를 등록하기 전에 운영자 중단 원천을 읽어, 중단이 있거나 없음을 확인할 수 없거나 원천이 실패하면 `Refused "aborted"`로 끝난다(남은 일 7). 기본 원천은 늘 여기서 거부한다. 실행 루트 내용 보호 임대는 등록 동안만 유지된다. `Ran`으로 끝나면 두 저장소의 세대를 닫고(남은 일 11), 닫지 못하거나 마지막 시도가 `ResultUnpublished`로 끝났으면 닫지 않고 관리 디렉터리를 막아 `Unclosed`를 돌려준다. `QualificationLost`, 예외, 거부에서는 닫지 않으므로 나중 프로세스는 오프라인 복구 전까지 거부한다. 닫힌 실행과 같은 계획·실행이나 경로는 등록부가 다시 받지 않는다(`Refused "registry"`). `execute`는 아직 등록되지 않은 실행만 다룬다. 남은 일 10: 등록된 실행은 별도 진입점 `resume`이 이어 간다. `resume`은 같은 사용 설정, 입력, 세션, 앵커, 장벽 검사를 한 뒤, 등록부가 같은 계획·실행·경로로 그 루트를 쥐고 내용 보호가 있는 동안 실행 루트를 다시 읽는다(`readRun`). 루트에는 정규 `run.json`, `cold`, `warm`, 선택적 정규 v1·v3 중단 기록만 있어야 하고, 재개하는 계열에는 정규 시작 표지와 증거 계약·공개 검사를 통과한 표본·증거만, 다른 계열에는 아무것도 없어야 한다. 시도 번호 집합은 앵커된 장벽 사슬의 `active` 기록이 가진 번호 집합과 같아야 한다. 시도 목록, 중단 사유, 운영자 중단 원천을 `recoverReasons`에 넘겨 거부되거나 끝났거나 계열 결정이 시작을 허락하지 않으면 자식 없이 `Refused "resume"`, 등록부에 없는 루트나 내용 보호가 없으면 `Refused "registry"`다. 허락되면 다음 시도부터 이어 가고, 새로 등록하거나 `run.json`을 쓰지 않는다. 닫지 못한 세대는 재개에서도 지금처럼 거부된다. 기본값(`defaultConfig`, `refusingDependencies`)은 거부하고, 실행 루트 내용 보호 공급자가 없어 기본 등록도 거부한다. CLI 명령과 실행기에는 연결하지 않았다.

남은 일 9: `Config.Authenticate`는 계획의 공개 등록을 인증하는 출처, `Config.Clock`은 실행 시작 시각이다. 새 실행과 재개는 입력 검사 뒤 출처를 한 번씩 부르고, None이나 예외는 `Refused "input"`이다(기본 출처는 늘 None이다). `run.json`에는 인증한 등록만 적고, 재개는 `run.json`의 등록이 다시 인증한 값과 다르면 `Refused "resume"`이다. 등록이나 등록 전에 한 번 읽은 `Clock`의 시작 시각이 `run.json`에 맞지 않으면(댓글이 호스트 시계보다 늦은 경우 포함) 실행 루트를 등록하기 전에 `Refused "input"`이다. 실행 루트를 등록한 뒤, 첫 시도와 `cold`·`warm` 디렉터리보다 먼저 재판정을 거쳐 `run.json`을 무교체 게시로 쓴다. 재판정이 실패하거나, 다시 읽은 시작 시각을 쓸 수 없거나, 게시가 `Durable`이 아니면 관리 디렉터리를 막고 `Refused "run"`을 돌려준다. `planConfig`는 `Program.formalRunPlan`이 정식 계획 바이트에서 읽은 `PlanRun`, 로컬 경로(`LocalRun`)와 등록 출처로 한 계열의 `Config`를 만든다. 요청, 계열 결정 입력, 수집기 대상(고정 원본 커밋과 브라우저 버전), 지표 이름, 고정 입력 검사(계획의 입력 목록과 수집기·Node·JS Playwright·브라우저 해시)는 계획에서 오고, 나머지는 주입한 설정을 쓴다. `Program.formalApproved`는 `fsharpSeries` 승인 매핑을 검사하며 빈 매핑에서는 늘 거짓이다.

`FormalRunRecord.fs`는 남은 일 9의 `run.json`(`gh164-formal-run-v1`)이다. `bytes`는 등록 형식이 맞는 기록의 정규 바이트(키 순서 고정, 공백 없음, 마지막 LF, 밀리초 UTC 시각)를 만들고, `parse`는 그 바이트와 정확히 같은 입력만 받는다. 둘 다 4096바이트(`MaxBytes`)를 넘으면 거부한다. 등록은 계획 해시와 같은 blob 해시, 이 저장소의 blob URL과 PR 댓글 URL, 실행 시작보다 이른 댓글 시각을 요구한다. 등록 자체의 인증은 하지 않는다.

`Program.formalRegistration`은 결정 4의 정식 계획 등록 인증이다. 파일럿 등록 인증과 같은 규칙(계획 경로 `docs/benchmarks/gh-51/<이름>.json`, 고정 커밋 blob의 바이트, `OWNER`·`MEMBER`·`COLLABORATOR` 작성자의 수정되지 않은 댓글, 본문의 계획 ID와 blob 링크 하나씩, `freeze`·`start` 시각 순서)을 정식 계획 스키마 검사와 함께 적용한다. 인증되면 `run.json`의 등록 값(`blobUrl`, `blobSha256`, `commentUrl`, 댓글의 `created_at`)을 돌려주고, 실패·조회 불가·경로 위반은 모두 None이다. `githubFormalRegistration`은 부를 때마다 인증 없는 REST로 `api.github.com`을 새로 조회하는 출처를 만든다. 시험은 가짜 조회와 가짜 `HttpMessageHandler`만 쓴다. CLI와 실행기에는 아직 연결하지 않았다.

`tests/MeasurementHost.Tests/FormalTrialExperiments.fs`는 단위 18의 첫 정식 실행 시험이다. Windows에서 `GH164_FORMAL_TRIAL=1`, `GH164_FORMAL_RUN=1`과 `GH164_NODE`, `GH164_BROWSER`, `GH164_PLAYWRIGHT`(Node 실행 파일, 브라우저 실행 파일, Playwright Core의 `index.mjs`)가 있을 때만 돌고, `CI`, `GITHUB_ACTIONS`, `TF_BUILD` 중 하나가 있으면 건너뛴다. 본 실행은 기록된 시도 하나와 `valid: false` 증거를 단언한다. 단위 17 명령을 실제 Windows Job 경계, 실제 수집기 자식, `FixedInputChecks`, 매번 새로 하는 호스트 관측과 실제 저장소·잠금·가드·앵커 서비스·관찰자 서명자로 한 번 실행하고, 같은 호스트의 거부 사례를 출력한다. 신뢰 뿌리는 실행 중 만든 시험 키이고 서비스와 관찰자는 같은 프로세스에서 돌며, 운영자 중단 원천은 빈 스냅샷이다. 정식 측정이 아니며 `fsharpSeries`에 등록하지 않는다. 결과는 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md)에 있다.

`FixedInputChecks.fs`는 명시적으로 생성할 수 있는 `IAfterChecks` 구현이다. 호출자가 고정 커밋과 저장소 상대 입력, 절대 외부 파일 및 해시를 넘긴다. 생성자는 빈 목록, 잘못된 해시와 경로, 중복을 거부한다. 재검사는 Git HEAD·작업 트리·숨김 인덱스 상태와 파일 해시를 각각 확인하고, 누락·읽기 실패는 변경으로 보고한다. 링크가 포함된 파일 경로는 거부한다. 사후 격리는 `unverified`이며 기본 `defaultAfter`는 계속 거부한다. 경로와 해시를 전후에 확인해도 실행 중 일시 교체를 막지 못한다. 재검사는 파일 내용을 해시로 비교하므로 같은 바이트의 다른 파일로 교체해도 `unchanged`를 반환할 수 있다. 재검사는 경로의 재분석 지점을 확인한 뒤 파일을 별도로 연다. 검사와 열기 사이의 교체는 탐지하지 못한다. 실제 연결 전에는 열린 핸들의 파일 식별자 확인과 경로 보호를 갖춰야 한다. 실제 연결 전에는 검사와 열기 사이의 교체 경쟁 및 같은 내용의 다른 파일 교체를 시험해야 한다. 외부 입력에는 디렉터리 트리도 고정할 수 있다. `treeManifest`는 트리의 모든 파일(해시, 크기, 상대 경로. 숨김·시스템 파일 포함)과 디렉터리를 서수 순서로 적은 매니페스트를 엄격한 UTF-8로 인코딩한 SHA-256을 돌려주고, 트리 안팎의 재분석 지점, 인코딩할 수 없는 이름, 쓰기로 열린 파일, 빈 트리, 없는 경로는 해시를 주지 않는다. 명명 스트림은 해시하지 않는다. 생성자는 중복되거나 겹친 트리를 거부한다. `InputTrace`는 실행의 nonce를 담은 start·end 줄 사이의 추적만 받고(빈 추적과 잘린 추적은 결과가 없다), 추적한 경로를 고정 파일, 없어야 하는 경로, 트리, 고정 경로의 조상, 임시 디렉터리의 Playwright 프로필(`lstat`·`readdir`만)과 비교해 목록 밖의 경로와 명명 스트림을 돌려준다. `GH164_INPUT_TRACE=1`에서만 도는 `InputTraceExperiment`에서는 사전 적재 스크립트가 관측하는 범위 안에서 수집기 Node 프로세스가 네 workload의 24회 모두 고정 목록 밖의 파일을 열지 않았다(남은 일 12). 브라우저 프로세스, `git` 자식 프로세스, Node 내부 해석기의 `package.json` 읽기, 감싸지 않은 `fs` 함수는 관측하지 않았다. 접근 제어와 호스트 자격은 별도 선행 조건이며 이 구현은 정식 실행기에 연결하지 않았다. [수집기 관측과 한계](../../docs/gh-164-platform-experiment-results.md#수집기-요청-관측-단위-5)를 참고한다.

현재 `FormalAttempt` 대역은 `Cache`와 수집 요청의 `Warmup` 관계를 확인하지 않는다. `FormalRun` 대역도 게시 대상의 workload·warmup이 수집 요청과 같은지 확인하지 않는다. 정식 실행에 연결하기 전에는 cold는 warmup 0, warm은 양수라는 계획과 게시 대상·자식 요청의 일치를 시작 전에 검증해야 한다. 기본 경계와 사후 검사는 그 전까지 거부한다.

`AnchorService.fs`는 정수 요청 대역과 정규 앵커 상태의 결정 계산을 제공한다. 상태 비교는 호스트·설치 식별자와 세대·순번·해시·키 식별자를 확인하고 순번이 하나 증가할 때만 적용으로 계산한다. 기대 상태의 키 식별자가 현재 값과 다르면 미적용으로 결정하며, 기대 상태가 일치해도 다음 상태에서 키 식별자를 바꾸면 거부한다. 일반 CAS로는 키를 교체하지 않는다. 기록의 서명 검증은 호출자가 제공한 시험 키로만 하며 실제 키 신뢰는 판정하지 않는다. 정식 실행기에 연결하지 않는다.

`AnchorService.fs`의 `GenerationService`는 로그와 로컬 사본의 대역 인터페이스로 세대 요청, 항목 재조회와 사본 반영 순서를 검사한다. 일치하지 않는 세대 항목과 펜스 항목은 시작을 거부한다. 실제 외부 로그, 로그 항목 해시와 관찰자 서명 검증은 아직 구현하지 않았다. 기본 로그와 사본은 모두 거부한다.

`FileAnchorCopy.fs`는 확인된 세대·펜스·결정 항목을 한 순번 사슬의 파일로 보관하는 명시적 로컬 사본이다. 결정 항목은 정규 기록과 64바이트 서명 형식을 저장하고, 현재 세대와 작업 ID 중복을 검사한다. 게시에는 `FilePublication.Publish`를 쓰며, 불확실한 게시나 예상하지 않은 파일, 손상, 잘못된 순서와 펜스는 이후 진행을 거부한다. 초기 머리는 호출자가 제공하며 이 코드는 최초 상태를 증명하지 않고 경로 접근 제어도 검증하지 않는다. 파일 체크섬은 우발적 손상 검사이며 로그의 서명이나 항목 해시를 검증하지 않는다. 서명 유효성과 키 신뢰는 검사하지 않으며 시험에는 실행 중 생성한 키를 쓴다. 실제 로그 연결, 배포 서비스와 전원 장애 내구성 검증, 정식 실행기 연결은 남아 있다.

`DecisionService`는 세대 항목 확인 뒤에만 결정 요청을 로그 대역에 보내고, 동일 항목의 재조회와 로컬 파일 반영을 확인한 뒤에 결과를 반환한다. 정상 재시작은 사본의 결정 기록을 시험 키로 검증·재생하고 이어 간다. 재시작은 세대별 인증 조회(`IGenerationDecisionLog`)를 요구하며 로그의 현재 세대 머리가 사본 머리와 같고, 머리까지의 모든 순번에서 로그와 사본의 결정 항목이 같을 때만 시작한다. 각 순번은 로그가 결정을 돌려주거나 결정이 없다고 확인해야 하며(`IDecisionPresenceLog`), 조회 실패는 결정이 없다는 근거로 쓰지 않고 시작을 거부한다. 사본 체크섬은 인증이 아니므로 마지막 머리를 유지한 채 결정 파일을 다른 항목으로 바꾼 사본은 시작을 거부한다. 결정 파일을 지운 경우는 시험하지 않았다. 로그가 `IGenerationDecisionLog` 또는 `IDecisionPresenceLog`를 구현하지 않으면 `Start`는 거부한다. 시험용 대역은 테스트 코드에만 둔다. 로그 기록 뒤 로컬 저장 실패나 이전 사본 복원에서 다음 세대 요청은 로그 대역이 펜스를 기록하면 거부된다. 배포 로그의 항목 해시, 운영 키 신뢰, 배포 환경의 전송 인증과 완료 증거는 검증하지 않았으며 정식 실행에는 연결하지 않는다.

단위 11의 완료 경로는 다음 순서로 동작한다. 실행기 준비 기록(`PreparedLog`)은 관찰자가 서명하는 별도 추가 전용 사슬에 둔다. 자체 최초 도메인, 조건부 생성과 별도 디렉터리를 쓴다. 실행기가 관찰자에 직접 쓰는 기록을 결정 로그 사슬에 넣으면 서비스 사본의 머리가 로그 머리보다 뒤처지고, 계약 섹션 1은 서비스의 자동 따라잡기를 금지하므로 재시작이 펜스되기 때문이다. 같은 작업 ID의 다른 요청 해시는 거부한다. 준비 사슬이 있으면 결정은 같은 요청 해시의 준비 기록을 요구한다. 관찰자 서명자는 준비 기록, 같은 실행기 프로세스의 확인된 결정과 서비스 키로 서명한 수신 확인 제출이 있을 때만 수신 확인 항목을 결정 로그에 쓰고, 같은 단계에서 직전 증명 해시를 잇는 저장 증명을 서명한다. `DecisionService.Complete`는 자기 확인된 결정에 묶인 수신 확인만 받고, 수신 확인을 로컬 저장소(`ReceiptStore`)에 저장한 뒤 관찰자에 보낸다. 저장 증명의 서명, 작업·결정 결합, 로그 연속성과 직전 증명 해시를 검증한 뒤 서비스 키로 서명한 완료 항목을 기록하고, 재조회와 로컬 사본 반영 뒤에만 완료를 반환한다. 로컬 저장 실패는 관찰자에 아무것도 쓰지 않고 작업을 대기로 남긴다. 관찰자 기록 뒤 응답 유실이나 검증 실패는 완료하지 않고 서비스를 멈춘다. 재시작은 사본의 수신 확인·완료 항목이 로그의 같은 순번 항목과 같을 때만 시작한다. 수신 확인 저장소, 완료 로그와 관찰자 키가 없으면 완료는 거부한다. 일괄 복원 기록은 결정 로그 밖의 세 번째 관찰자 서명 사슬에 두므로 결정 로그 머리를 움직이지 않는다. 기록은 신뢰 사슬에서 대기 시간이 지난 복원 계획 승인과 유효한 승인자 키가 있을 때만 받고, 현재 준비 사슬 머리와 결정 로그 머리를 인용하며, 인용한 준비 접두 안의 한 실행기 프로세스 미해결 작업을 빠짐없이 정확히 적어야 한다. 각 작업은 인용한 로그 접두 안에서 결정이나 봉인이 끝나 있어야 하고, 완료된 작업도 복원 전까지 미해결이다. 복원 뒤의 수신 확인과 완료는 거부한다. 배치와 그 결과는 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#단위-11-기록-배치)에 적었다. 승인 대기 시간, 계획 접수·승인 쌍과 키 신뢰는 아래 단위 12 문단에 적었다. 체크포인트 바인딩은 완료 항목 쓰기를 감싸지 않는다. 실행기의 수신 확인 전송과 마지막 응답 확인은 연결하지 않았으며 정식 실행에는 쓰지 않는다.

단위 12의 키와 승인은 `KeyTrust.fs`가 판정한다. 키 등록·폐기와 복원 계획·완료·펜스 해제·가드 제거의 접수와 승인은 관찰자가 서명하는 네 번째 사슬인 신뢰 사슬에 둔다. 서명 유효성은 시각이 아니라 신뢰 사슬 순번으로 판정한다. 승인자와 설치자 키는 복구 루트만 등록·폐기하고, 한 공개 키는 한 역할만 가진다. 손상·분실 폐기는 펜스를 열고 그동안 새 결정을 거부하며, 손상 폐기는 폐기 키가 서명한 확인 순번 뒤의 승인을 의심 구간으로 둔다. 복구 루트를 교체 외 사유로 폐기하면 사슬은 영구히 닫히고 새 결정, 일괄 복원과 복원 사슬 읽기를 거부한다. 측정 호스트 키는 미해결 작업과 펜스가 없을 때만 교체한다. 승인자 키는 서비스·실행기·관찰자 키와 달라야 하고, 완료 확인은 복원 사슬에 있는 항목을 가리키며, 계획 만료는 복원 적용과 재생에서 다시 확인한다. 서명자 시계는 뒤로 가는 시각과 서버 시각과 5분 넘게 다른 시각을 거부하고, 계획과 펜스 해제 승인은 접수 뒤 24시간 + 2d를 기다린다. 신뢰 사슬과 복원 사슬의 머리는 관찰자 키로 서명한 사슬 체크포인트로 보호하며 체크포인트 아래로 자른 사슬은 읽지 않는다. 서명자의 쓰기는 디렉터리의 `.writer` 파일 독점 잠금으로 직렬화한다. 신뢰 사슬이나 체크포인트 저장소가 없으면 모든 승인과 복원을 거부한다. 배치와 남은 위험은 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#단위-12-기록-배치)에 적었다. 오프라인 복구 해제의 정리 장벽 HMAC는 단위 14 두 번째 PR에서 가드 제거 승인으로 바꿨으며 실행기와 정식 실행에는 연결하지 않는다.

단위 13의 감사 검증은 `AnchorAudit.fs`의 `audit`이 한다. 결정 로그와 준비·복원·신뢰 사슬의 디렉터리 복사본을 공개 키로 다시 계산하고 아무것도 쓰지 않는다. 서비스가 서명한 현재 앵커가 재생한 앵커와 같은지, 여러 곳에 보관한 결정 로그 체크포인트와 사슬 체크포인트가 모두 사슬 안에 있는지 확인한다. 측정 호스트 키 교체는 그 항목이 인용한 결정 로그 머리와 준비 사슬 머리에서 미해결 작업과 펜스를 다시 확인한다. 서명자는 교체 전에 준비 사슬에 교체 표지 항목을 쓰고 그 표지를 인용하며, 감사는 표지가 아닌 준비 머리를 인용한 교체를 거부한다. 신뢰 사슬 항목과 복원 항목은 비교한 서버 시각을 기록하고 재생이 그 차를 다시 확인한다. 호스트의 두 사슬 머리는 주입한 결합 함수로 대조하며, 실제 결합은 단위 14의 `HostChainBinding`이고 거부 기본값도 남아 있다. 배치는 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#단위-13-기록-배치)에 적었다. 실행기, 정식 실행과 CLI에는 연결하지 않는다.

단위 14의 첫 번째 PR은 실제 초기 사슬과 자동 초기화를 더한다. 설치 관리자가 서명한 예약, 최초 상태 증명의 소비, 완료를 신뢰 사슬 항목으로 기록하고, 최초 CAS는 소비를 기록한 실행기 토큰으로 처녀 앵커를 두 시작 레코드의 머리를 묶는 활성 값으로 옮긴다. `BootstrapGuard.fs`는 Windows에서 `bootstrap.guard`를 배타 생성하고 쥔 핸들로 지운다. `AutoInitialization.fs`의 `run`은 중간 실패마다 모든 파일과 기록을 남기고 복원을 요구한다. `installer-sign <reservation|proof> <key.pem> <key id> <record.json>`은 예약이나 증명 JSON을 정규 바이트로 바꿔 서명하고 base64로 출력하며, 거부하면 `installer-refused`와 종료 코드 1을 낸다. 시험 도구라서 `test-`로 시작하는 키 ID와 `GH164_INSTALLER_TEST_SIGNING=1`에서만 서명한다. 키 자료가 실제 키인지는 구별하지 못하므로 실제 설치 관리자 키로 쓰지 않는다. 배치는 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#단위-14-기록-배치-첫-번째-pr)에 적었다. 실행기와 정식 실행에는 연결하지 않는다.

단위 14의 두 번째 PR은 정리 장벽 오프라인 복원 해제의 HMAC 서명을 없애고 신뢰 사슬의 `bootstrap.guard` 제거 승인으로 해제한다. `AnchorProtocol.TestDouble`과 `FirstState.Fixture`는 신뢰 사슬 읽기(`trust`)를 주입받고, 주지 않으면 해제와 해제 이력 재검증을 모두 거부한다. 해제 인자는 가드 제거 승인의 신뢰 사슬 순번이며, `KeyTrust.guardRemovalApproval`은 같은 복원 ID·펜스·세대, 복원 기록 해시, 가드 파일 식별자와 해제 증거의 해시, 같은 기록의 완료 확인 인용과 끝난 펜스 해제를 요구한다. 신뢰 사슬에 첫 상태 소비가 기록돼 있으면 해제 증거의 가드 식별자가 그 소비 증명의 가드 식별자와 같아야 한다(남은 일 16). 영구히 닫힌 사슬, 열린 폐기 펜스, 가드 제거 승인이나 그것이 기대는 완료 확인·계획·펜스 해제 승인이 의심 구간에 든 경우는 거부한다. 스냅샷 증명은 시험용 HMAC으로 남았다. 배치는 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#단위-14-기록-배치-두-번째-pr)에 적었다.

남은 일 15: 복원 적용(`FirstState.Recovery.Fixture.Recover`)은 고정 키 HMAC 대신 주입된 신뢰 사슬에서 이 기록의 대기 있는 복원 계획 승인을 찾는다(`AnchorProtocol.TestDouble.RestorePlanApproved`, `KeyTrust.restorePlanApproved`). 승인은 같은 복원 ID, 펜스 ID와 세대, 복원 기록 해시를 주제로 담고, 만료가 기록의 `approvalExpiry`와 같으며, 승인 키는 침해 의심 구간 밖이어야 한다. 복구 루트 폐기로 원장이 영구 펜스이면 거부한다. 신뢰 사슬 읽기가 없으면 복원을 거부한다. 복원 기록의 `signature` 필드는 형식에 남고 빈 문자열만 받는다. 계약 240행은 승인자 키가 복원 기록에 서명한다고 적지만, 여기서는 기록 해시를 담은 계획 승인 항목에 서명한다. 차이와 근거는 [측정 흐름 문서](../../docs/gh-164-measurement-flow.md#남은-일-15-기록-배치)에 적었다.

`GH164_ANCHOR_CRASH_EXPERIMENT=1`은 비CI Windows에서만 세대 확인, 결정 로그와 로컬 사본의 종료 경계를 별도 프로세스로 시험한다. 결정 로그는 같은 호스트의 파일 대역이고 시험 키와 임시 파일은 실행 후 삭제한다. 실행 조건과 관측·미측정 범위는 [플랫폼 실험 결과](../../docs/gh-164-platform-experiment-results.md#앵커-서비스-강제-종료-실험)에 기록한다.

`ObserverDirectory.fs`는 단위 8의 로컬 저장소 대역 일부다. 순번 디렉터리를 독점 생성하고 내용에 체크섬을 붙인다. 생성 도중 중단되거나 내용이 손상된 항목은 손상으로 판정한다. 이 모듈은 디렉터리 flush, 접근 제어와 제공자 내구성을 검증하지 않으며 정식 실행기에 연결하지 않는다. 제공자와 계정이 지정되지 않아 제공자 조건부 생성·보존 잠금·서버 시각은 미측정이다.

`ObserverReplay.fs`는 호출자가 제공한 초기 머리와 단일 세대에 한정해 결정 기록을 재생한다. 시험 키 서명, 해시 연결, 작업 ID 중복과 기대 앵커를 확인한다. 초기 머리의 신뢰는 확인하지 않는다. `replayFrom`은 호출자가 넘긴 이전 작업 ID와 이번 세그먼트의 ID가 겹치지 않는지 확인해 합치지만, 이 함수 자체는 전체 로그 재생이나 관찰자 서명자의 직렬화 경계가 아니다.

`ObserverGate.fs`는 세대 변경, 봉인과 펜스의 순수 상태 전이를 시험한다. 이 모듈 자체는 기록을 게시하지 않으며 정식 결정을 기록하지 않는다.

`ObserverSigner.fs`는 로컬 디렉터리 대역의 다음 순번을 직접 조회해 항목을 재생하고, 시험 관찰자 키로 서명한 기록을 조건부 생성한 뒤 재조회한다. 유효한 세대 요청의 머리가 다르면 세대 번호를 재사용했더라도 펜스 항목으로 기록하고, 세대마다 주입된 시험 서비스 키의 공개 키 해시를 등록한 뒤에만 결정 서명을 확인한다. 작업 ID와 봉인·펜스를 재시작과 세대 전환에 걸쳐 검사하고, 검증한 머리의 서명된 체크포인트를 발급한다. 등록은 12단위의 실제 키 신뢰·폐기 판정이 아니며, 호출자가 초기 앵커와 시험 키를 제공한다. 로그는 로컬 파일 대역이며 디렉터리 flush, 접근 제어, 보존 잠금, 제공자 일관성·서버 시각과 배포 서비스는 미검증이다. 시험 전송은 이 서명자에 연결되지만 정식 실행기에는 연결하지 않았다. 시계 검사는 12단위에 남는다.

쓰기 결과를 확인하지 못한 경우에도 확인 가능한 머리를 독립 체크포인트에 보존하고 펜스를 시도한다. 조회에서도 관찰한 머리를 체크포인트에 보존하며 조회 중 머리가 바뀌면 펜스를 시도한다. 펜스 기록 뒤에도 체크포인트 전진을 시도한다. 체크포인트 저장 실패나 보존 전 종료는 이 보호의 한계다.

`AnchorAuthentication.fs`는 주입한 사설 인증 기관만 신뢰하고 인증서 공개 키의 SHA-256과 용도를 검증한다. 인증서 이름 오류, 만료, 인증 기관 인증서의 상대방 사용과 폐기 조회 실패를 거부한다. 폐기 조회는 호출자가 주입하는 경계다. 시험은 서명된 로컬 관찰자 로그의 폐기와 체크포인트를 TLS 양쪽 인증에 결합한다. 배포된 관찰자와 키 신뢰는 검증하지 않았다. 기본 정책은 거부한다. 주입한 스트림에서 상호 TLS를 수행하며 양쪽 인증을 요구한다. 서비스 인증과 실행기에는 아직 연결하지 않았다.

`tests/MeasurementHost.Tests/anchor-certificate-experiment.ps1`은 명시적 환경 변수가 있는 Windows 로컬 실험이다. 현재 호스트에서는 컴퓨터 키 생성이 거부됐고 인증서 저장소 성공 경로와 비관리자 사용 거부는 측정하지 않았다. 조건과 결과는 `docs/gh-164-platform-experiment-results.md`에 기록한다.

`AuthenticatedAnchorRequest.fs`는 요청 내용의 정규 바이트 해시와 서비스 세대를 시험 인증서 키로 검증한다. 호출자가 호스트·설치 신원과 인증서 바이트 및 공개 키 해시를 제공해야 한다. 인증서가 바뀌면 신뢰 설정도 바꿔야 한다. 시험 전송 경계는 이 검증과 로컬 폐기 로그를 사용한다.

`DecisionService.Lookup`은 로컬에 보존된 작업을 결정 로그에서 다시 읽은 뒤 요청 내용과 비교한다. 현재 서비스 세대에서 같은 요청에는 저장된 결정만 반환하고 다른 내용은 충돌로 처리한다. 이전 세대에서는 조회를 거부한다. 작업이 없거나 로그를 읽을 수 없으면 불확실로 반환한다. 시험 인증 서비스 경로는 이 조회를 사용하며 미해결 상태를 해제하지 않는다.

관찰자 서명자는 주입된 시험 승인 키가 서명한 폐기 항목을 로컬 로그에 추가한다. 체크포인트 바인딩은 인증서와 키 식별자의 폐기 상태를 확인하고 확인한 머리를 보존한다. 승인 키와 대상 목록은 호출자가 주입한다. 이 인증서 폐기 경로는 단위 12의 신뢰 사슬과 별개로 남는다.

`IAnchorStore`의 읽기와 CAS 요청은 전체 `AnchorState`를 전달한다. 이전 정수 기반 프로토콜은 내부 시험 전용 인터페이스로 유지하며 정수에서 앵커 해시를 만들지 않는다. 실제 저장소의 기본 구현은 모든 동작을 거부한다.

`AppendWithReceipt`은 관찰자가 확인한 결정 바이트, 서비스 서명, 세대와 로그 머리를 시험 관찰자 키의 서명에 묶는다. 체크포인트 바인딩은 확인된 머리를 보존한 뒤 응답을 돌려준다. 기록 확인의 정규 바이트 형식은 이번 시험 구현에서 정한 형식이다. 이 기록 확인은 단위 11의 수신 확인 저장 증명이나 완료 증거가 아니다.

`SignerTransport.fs`는 주입한 시험 인증 정책으로 사설망 상호 TLS를 열고 서비스가 서명한 결정을 관찰자에 전송한다. 관찰자의 기록 확인 서명이 요청과 일치할 때만 응답을 반환한다. 프레임은 최대 131072바이트이며 각 연결은 10초 뒤 시간 초과로 처리한다. 루프백, RFC 1918 IPv4와 고유 로컬 IPv6만 허용한다. 정규 형식과 서명을 검증하며 응답 유실은 불확실로 남긴다. 통신 형식은 이번 시험 구현의 가정이며 실제 배포 서비스와 실행기에는 연결하지 않았다. `DecisionService`에 주입할 원격 `IDecisionLog` 어댑터와 기록된 결정 항목의 독립적인 인증 재조회는 후속 작업으로 남는다.

남은 일 4: `submitReceipt`와 `serveReceiptOnce`는 같은 틀로 실행기 수신 확인, 실행기 서명, 서비스 제출 서명을 관찰자 서명기에 보낸다. 서명기는 정규형이고 `CasReceipt`로 읽히는 요청만 `ICompletionLog.AppendReceipt`에 넘긴다. 서비스는 자신이 가진 머리와 마지막 증명 해시를 넘긴다. 돌려받은 항목이 `AnchorService.Complete`가 보는 값과 모두 맞을 때만 받는다. 보낸 바이트, 이전 머리, 하나 큰 새 머리, 증명의 호스트·작업·결정 순번·서비스 세대·이전 증명 해시·봉투 해시, 관찰자 키 서명이 그 값이다. 새 머리의 해시는 서명된 증명 밖에 있어 상호 TLS로만 인증된다. 응답 유실은 `None`이다. 요청·응답 형식(`signer-receipt-request`, `signer-receipt-response`)은 임시다. 관찰자 로그 읽기의 네트워크 경로와 실행기 연결은 하지 않았다.

`HostTransport.fs`의 `IAnchorStore` 클라이언트는 상호 TLS와 서명 요청·응답으로 앵커 상태를 읽고 기존 결정을 조회한다. 상태 읽기는 확인된 현재 세대의 로그 머리와 서비스 로컬 머리가 일치할 때만 응답한다. 결정 조회는 전송 전에 기대 상태와 다음 상태가 클라이언트에 설정한 호스트·설치와 일치하는지 확인한다. 클라이언트는 응답의 호스트·설치와 난수, 서비스 세대와 서명을 확인한다. 시험은 양쪽 TLS 인증을 서명된 로컬 폐기 로그와 결합한다. 조회는 기록이나 미해결 상태를 바꾸지 않는다. 승인된 [플랫폼 제안](../../docs/gh-164-formal-platform-proposal.md#요청-결정과-확인의-지속-상태)은 CAS 전에 관찰자의 내구성 있는 `prepared`와 서비스 확인을 요구한다. 관찰자 준비 기록은 단위 11에서 별도 사슬로 구현했지만 이 클라이언트의 `Prepare`, `Decide`와 완료 동작은 계속 거부한다. 통신 형식은 시험 구현의 가정이다.
