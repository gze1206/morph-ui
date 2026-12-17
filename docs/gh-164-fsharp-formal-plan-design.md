# GH-164 — 정식 F# 계획 v1과 실행기 설계

상태: 정식 v1 스키마 승인. 운영자는 2026-12-17 별도 정식 계열, 기존 규칙과 부하 유지, 별도 구현 승인과 이 문서의 정식 v1 스키마를 승인했다. 공개 등록과 실제 구현 승인은 별도이며 이 승인은 측정 실행이나 실제 승인 매핑 등록을 허용하지 않는다. 기존 [GH-51 명세](spec/GH-51-performance-baseline.md), [종료 명세](gh-164-js-retirement-proposal.md), [ADR 0006](decisions/0006-measurement-host-compatibility.md)과 [ADR 0007](decisions/0007-measurement-js-retirement.md)이 우선한다. 이 작업은 기존 측정 계약을 바꾸지 않는다.

## 범위와 접근

새 `gh164-fsharp-formal-v1`을 별도 계열로 제안한다. [예비 v2 설계](gh-164-fsharp-pilot-plan-design.md)의 출처·공개 등록 경계를 재사용하고 아래 정식 측정 필드를 추가한다. 실제 JSON은 루트에 `schema`, 예비 v2의 `generator`, `source`, `browser`, `collector`, `playwright`, `node`, `jsPlaywright`, `inputs`, `environment`와 아래 `formal` 객체를 둔다. `formal`은 `target`, `groups`, `metrics`, `timeoutMs`, `series`, `runs`, `comparisons`, `validity`, `conformance`, `rationale`, `decision`만 가진다. 예비 전용 `cache`, `warmup`, `attempts`, `rules`, `seriesId`는 정식 루트에 두지 않는다. 예비 계획을 정식 계획으로 암묵 변환하지 않는다. 이 구조는 승인된 스키마이며 구현은 별도 PR에서 진행한다.

대안은 기존 JS 계획에 F# 출처를 덧붙이는 것이다. 기존 검증기와 사전 등록된 바이트·런타임 출처의 의미를 바꾸므로 채택하지 않는다. 정식 계획은 예비 v2의 실제 수집기·입력 해시와 관측 환경 필드 및 검증을 그대로 요구한다. 공개 경로에 로컬 경로를 넣지 않고 실제 경로는 별도 실행 인자로 검증한다. `inputs`는 측정에 필요한 fixture·에셋과 코드 입력의 완전한 목록이어야 하며 수집기·Node·Playwright·브라우저는 각 출처 필드로 고정한다. 소스 커밋과 깨끗한 작업 트리, 실제 플랫폼과 파일을 실행 전과 각 시도 후 다시 확인한다. 기존 JS `commands`와 `fixed`는 원래 JS 실행 명령·출처이므로 그대로 복사하지 않는다. 새 실행 명령의 고정 인자와 입력 집합을 구체적으로 결정하기 전에는 실행할 수 없다.

모든 객체는 지정한 필드만 허용하고 필수 필드 누락, 중복 키(이스케이프 후 같은 키 포함), 암묵적 타입 변환, 비유한 수와 문자열 속 퍼센트 인코딩 바이트 시퀀스를 거부한다. 숫자의 범위와 동등성은 원 JSON 토큰을 정확한 십진수로 비교한다. 이진 부동소수점으로 먼저 반올림하지 않는다. 정수 필드는 지수나 소수점 없는 JSON 정수 토큰만 받는다. 계획 ID는 BOM 없는 UTF-8 JSON과 마지막 개행을 포함한 정확한 파일 바이트의 SHA-256이다. 배열 순서는 보존한다. 이 규칙은 새 계열에만 적용한다.

## 필드 대응과 검증

기존 의미의 기준은 [정식 검증기](../tools/gh51-formal.mjs), [비교 규칙](../tools/phase2-benchmark.mjs), [실제 계획](benchmarks/gh-51/formal-2026-12-14.json)이다. 아래 새 계열 제약은 승인된 스키마다.

| 필드 | 기존 JS 정식 계열 | 새 계열 형식과 검증 제안 |
| --- | --- | --- |
| `target` | 엔진·부하·단계를 식별한다. | `{engine,workload,stage}` 필수. `engine=threejs`, `stage=display`, `workload`는 `wrappers`, `hud`, `inventory-24`, `inventory-100` 중 하나다. 수집기 결과와 비교의 workload도 일치해야 한다. |
| `series` | cold와 warm 계열을 따로 측정한다. | 1–2개 배열, cache 중복 금지. 원소는 `{cache,warmup,validTarget,maxAttempts}`. cache는 `cold` 또는 `warm`, cold warmup은 0, warm은 1–1000. 목표는 양의 정수, 최대 시도는 목표 이상 10000 이하. 목표 도달 즉시 결과를 보기 전에 중단하고 최대 시도까지 부족하면 defer다. |
| `runs` | 독립 반복의 ID와 간격을 사전 등록한다. | `{count,minIntervalMinutes,ids}`. count는 2 이상 정수, 간격은 0 이상의 유한 십진수, ids는 count개 고유한 `formal-` 접두 ASCII 영숫자·점·밑줄·하이픈 ID. ID별 결과를 합치지 않는다. 간격은 시작 순서상 바로 앞 반복의 종료부터 해당 반복 시작까지로 확인한다. |
| `comparisons` | 기준·후보별 주 지표, 가드, 잡음, 최소 이득, 허용 퇴행과 부수 비용을 고정한다. | 비어 있지 않은 배열. 원소는 `kind`, `baseline`, `candidate`, `primary`, `guardrails`, `sideCost`와 contract에 필요한 `stage`만 허용한다. 기준과 후보는 서로 다른 등록 군, kind는 `pass`, `code`, `contract` 중 하나이며 contract는 비어 있지 않은 stage와 primary의 `statistic=p50`을 요구한다. `guardrails`는 비어 있지 않은 배열이다. 지표는 등록된 이름·단위·방향과 일치하며 가드 이름은 주 지표 및 서로 중복되지 않는다. 각 지표의 denominator는 `none`, `baseline`, `candidate`; `none`이면 thresholdUnit은 지표 단위이고 zeroDenominator는 없어야 한다. 상대 기준은 `%`와 `zeroDenominator=defer`를 요구한다. noise는 `{value,unit,method}`, 값은 0 이상, 단위는 thresholdUnit, 방법은 비어 있지 않다. primary는 workload·minimumGain·maxRegression을, guardrail은 maxRegression과 `p50` 또는 `p95` statistic을 필수로 한다. 모든 임계값은 0 이상 정확 십진수다. |
| `validity` | `gh51-formal-v1`은 지표값의 우열을 보지 않는 기계적 유효성 규칙이다. | 같은 문자열만 허용한다. 모든 군의 프로세스·정리, 수집 대상·군·예열·출처, replay와 픽셀·동일 프레임, 유한 비음수 지표, 실행 후 격리와 고정 입력을 검사한다. 격리 방식의 실제 보증 한계는 결과에 기록한다. 규칙 변경은 새 버전과 재등록이 필요하다. |
| `conformance` | 실행 전에 적합성 상태와 증거를 등록하며 유효성과 별개다. | `{status,evidence}`; status는 `passed`, `failed`, `unverified`. evidence는 `{ref,sha256}` 배열, 참조는 비어 있지 않은 공개 가능 경로 또는 불변 참조, 해시는 소문자 64자리. passed는 하나 이상 필요하다. 실패는 reject, 미검증은 defer이며 유효 표본만으로 적합성을 추정하지 않는다. |

`groups`는 `pass-off`, `pass-on`, `manual-optimized`를 각각 한 번 포함하는 순서 있는 배열이다. 여섯 순열을 등록 순서에 따라 반복한다. `metrics`는 `{name,unit,direction}`의 비어 있지 않은 고유 이름 배열이며 단위는 `ms`, 방향은 `lower-is-better` 또는 `higher-is-better`다. `timeoutMs`는 1–120000의 정수다. 비교 필드의 세부 허용 키와 kind별 조건은 기존 `verifyGh51Thresholds`를 기준으로 고정하되 미상 키를 거부하는 명시적 스키마를 구현 PR 전에 완성한다. `sideCost`는 수동 군이면 `{status:"not-applicable",reason}`이고 그 외에는 기존 `read-parse-ms`, 후보 군, `ms`, `p50`, `cold`, 상한 16.7과 방법을 요구한다. cold가 없으면 해당 비교는 거부한다.

`rationale`은 `{pilot,warmup,p95}`로 예비 증거의 `{ref,sha256}` 목록과 두 선택 근거를 포함한다. 기존에 정책 수립 전 관측된 웜 예비 결과의 사용 금지도 유지한다. `decision`은 `{target,affectedTargets,series}`로 TFM·호스트 대상, 영향 대상 전부와 판정할 등록 cache를 식별한다. 등록 대상과 영향 범위를 바꿀 때는 새 계획을 등록한다. GH-51의 p50·p95, 전체 군 공통 블록 제외, 독립 반복별 판정과 부수 비용 규칙을 그대로 따른다.

## 정식 v1 스키마 제안

상태: **승인**. 운영자는 2026-12-17 이 절의 스키마를 승인했다. 측정 실행과 실제 승인 매핑 등록에는 별도 승인이 필요하다. 숫자와 문자열의 공통 제한, 정확한 파일 바이트 해시와 공개 경로 검사는 이 문서의 범위와 접근 절을 따른다. 모든 객체는 나열한 키만 받는다. 필수와 선택을 별도로 표시하지 않은 키는 모두 필수다. 예시는 부분 객체이며 실제 계획이나 실측 결과가 아니다. 예시의 해시 `aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa`는 형식만 나타낸다.

### 루트와 출처

루트 키는 `schema`, `generator`, `source`, `browser`, `collector`, `playwright`, `node`, `jsPlaywright`, `inputs`, `environment`, `formal`이다. `schema`는 `gh164-fsharp-formal-v1`이다. `formal`은 `target`, `groups`, `metrics`, `timeoutMs`, `series`, `runs`, `comparisons`, `validity`, `conformance`, `rationale`, `decision`만 가진다. 각 정식 필드의 범위는 필드 대응과 검증 절을 따른다.

출처 객체는 예비 v2 검증기 `pilot-plan-validate`의 같은 이름 필드를 따른다. `generator`는 `{sha256,runtime}`, `source`는 `{commit,clean}`, `browser`는 `{revision,platform,sha256,version}`, `collector`는 `{id,sha256}`, `playwright`는 `{package,version}`, `node`는 `{version,platform,sha256}`, `jsPlaywright`는 `{version,sha256}`, `environment`는 `{os,cpu}`다. `inputs`는 `{path,sha256}`의 1–4096개 배열이다. 예비 v2의 해시·버전·플랫폼·경로 검사를 그대로 적용한다. Node와 브라우저 플랫폼은 일치해야 한다. 예비 v2의 `groups`, `metrics`, `cache`, `warmup`, `attempts`, `rules`, `seriesId`는 출처 필드가 아니며 정식 루트에 두지 않는다. 수집에 필요한 전체 입력 목록과 고정 실행 인자는 실행기 구현 전 별도로 확정한다.

### comparisons

`comparisons`는 비어 있지 않은 배열이다. 각 원소는 `{kind,baseline,candidate,primary,guardrails,sideCost}`를 필수로 가진다. `stage`는 `kind=contract`에서만 필수이며 공백만으로 이루어지지 않은 문자열이다. `kind`는 `pass`, `code`, `contract`다. 기준과 후보는 서로 다른 등록 군이다. 종류에 따른 추가 군 조합 제한은 제안하지 않는다.

`primary`의 필수 키는 `metric`, `unit`, `direction`, `denominator`, `thresholdUnit`, `workload`, `noise`, `minimumGain`, `maxRegression`이다. `statistic`은 선택 키이며 `p50` 또는 `p95`다. `contract`에서는 `statistic=p50`이 필수다. `zeroDenominator`는 상대 분모에서만 필수다. `guardrails`는 비어 있지 않다. 각 가드의 필수 키는 `metric`, `unit`, `direction`, `denominator`, `thresholdUnit`, `noise`, `maxRegression`, `statistic`이다. 가드의 조건부 키 `zeroDenominator`는 분모가 `none`이면 금지하며 상대 분모이면 `defer`로 필수다. 가드의 선택 키 `workload`가 있으면 주 지표의 workload와 같아야 한다. 가드의 `statistic`은 `p50` 또는 `p95`다. 각 가드의 metric은 주 지표 및 다른 가드의 metric과 달라야 한다. 각 지표는 등록된 `metrics`의 이름·단위·방향과 같아야 한다. 주 지표의 workload는 `target.workload`와 같다.

각 지표의 `denominator`는 `none`, `baseline`, `candidate`다. `none`이면 `thresholdUnit`은 `unit`과 같고 `zeroDenominator`는 없어야 한다. 나머지 분모에서는 `thresholdUnit`이 `%`이고 `zeroDenominator`는 `defer`다. `noise`는 `{value,unit,method}`다. 값은 음수가 아닌 정확한 십진수이며 단위는 `thresholdUnit`과 같다. 방법은 공백을 제외하고 비어 있지 않다. `minimumGain`과 `maxRegression`은 음수가 아닌 정확한 십진수다.

후보가 `manual-optimized`이면 `sideCost`는 `{status:"not-applicable",reason}`이며 reason은 비어 있지 않다. 다른 후보면 `sideCost`는 `{metric,unit,group,statistic,cap,method,cache}`다. 값은 각각 `read-parse-ms`, `ms`, 후보 군, `p50`, `16.7`, 비어 있지 않은 방법, `cold`다. `read-parse-ms`는 주 지표나 가드와 중복할 수 없다. cold 계열이 등록되지 않으면 수동 군 이외의 후보를 거부한다.

유효 예시: 등록된 workload가 `wrappers`이고 두 지표와 cold 계열이 등록된 경우다.

```json
{"kind":"contract","stage":"display","baseline":"pass-off","candidate":"pass-on","primary":{"metric":"frame-ms","unit":"ms","direction":"lower-is-better","denominator":"none","thresholdUnit":"ms","workload":"wrappers","noise":{"value":0.1,"unit":"ms","method":"policy"},"minimumGain":0.2,"maxRegression":0.1,"statistic":"p50"},"guardrails":[{"metric":"prepare-ms","unit":"ms","direction":"lower-is-better","denominator":"baseline","thresholdUnit":"%","zeroDenominator":"defer","noise":{"value":1,"unit":"%","method":"policy"},"maxRegression":2,"statistic":"p95"}],"sideCost":{"metric":"read-parse-ms","unit":"ms","group":"pass-on","statistic":"p50","cap":16.7,"method":"policy","cache":"cold"}}
```

무효 예시: 같은 조건에서 `contract`에 필수인 `stage`가 없다. 다른 필드는 유효 예시와 같다.

```json
{"kind":"contract","baseline":"pass-off","candidate":"pass-on","primary":{"metric":"frame-ms","unit":"ms","direction":"lower-is-better","denominator":"none","thresholdUnit":"ms","workload":"wrappers","noise":{"value":0.1,"unit":"ms","method":"policy"},"minimumGain":0.2,"maxRegression":0.1,"statistic":"p50"},"guardrails":[{"metric":"prepare-ms","unit":"ms","direction":"lower-is-better","denominator":"baseline","thresholdUnit":"%","zeroDenominator":"defer","noise":{"value":1,"unit":"%","method":"policy"},"maxRegression":2,"statistic":"p95"}],"sideCost":{"metric":"read-parse-ms","unit":"ms","group":"pass-on","statistic":"p50","cap":16.7,"method":"policy","cache":"cold"}}
```

### rationale

`rationale`은 `{pilot,warmup,p95}`다. `pilot`은 비어 있지 않은 `{ref,sha256}` 배열이다. `ref`는 비어 있지 않은 공개 가능 경로 또는 불변 참조다. `sha256`은 소문자 64자리다. `warmup`과 `p95`는 각각 선택 근거를 담은 비어 있지 않은 문자열이다. 정책 수립 전에 관측한 웜 예비 결과는 근거로 사용할 수 없다. 기존 검증기의 금지 경로 패턴 `docs/benchmarks/gh-51/pilot-20261212w/`, `pilot-20261212w60/`, `pilot-2026-12-12-warm.json`, `pilot-2026-12-12-warm60.json`을 유지한다.

유효 예시:

```json
{"pilot":[{"ref":"docs/benchmarks/gh-51/pilot-example/summary.json","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}],"warmup":"사전 정책을 따른다.","p95":"표본 수의 근거를 기록한다."}
```

무효 예시: 예비 증거가 없다.

```json
{"pilot":[],"warmup":"사전 정책을 따른다.","p95":"표본 수의 근거를 기록한다."}
```

### decision

`decision`은 `{target,affectedTargets,series}`다. `target`과 `affectedTargets`의 각 원소는 `{tfm,hostRuntime}`이다. 두 값은 앞뒤 공백이 없는 비어 있지 않은 문자열이다. `affectedTargets`는 비어 있지 않으며 `target`과 같은 두 값을 가진 원소를 포함한다. 영향 대상은 각각 한 번만 기록한다. `series`는 비어 있지 않은 고유 cache 문자열 배열이다. 각 cache는 `formal.series`에 등록되어야 한다. 각 계열과 반복은 따로 판정한다.

유효 예시: `warm` 계열이 등록된 경우다.

```json
{"target":{"tfm":"browser-esm","hostRuntime":"runtime-1"},"affectedTargets":[{"tfm":"browser-esm","hostRuntime":"runtime-1"}],"series":["warm"]}
```

무효 예시: 영향 대상에 판정 대상이 없다.

```json
{"target":{"tfm":"browser-esm","hostRuntime":"runtime-1"},"affectedTargets":[{"tfm":"browser-esm","hostRuntime":"runtime-2"}],"series":["warm"]}
```

## 실행·등록·중단·재개

1. 정식 계획의 모든 바이트와 ID를 고정한 뒤 공개 PR에 blob을 올린다. [예비 v2의 등록 검증](gh-164-fsharp-pilot-plan-design.md#등록-검증과-실행-승인)과 동일하게 고정 커밋 blob의 바이트, 권한 있는 작성자의 수정되지 않은 댓글, 단일 ID와 blob 링크, 등록 UTC와 시작 UTC의 선후를 GitHub 원본에서 인증한다. 네트워크·권한·공개 경계 실패는 실행 거부다. 오프라인 메타데이터 검사만으로 승인하지 않는다.
2. 저장소에 커밋되고 운영자가 승인한 `fsharpSeries` 항목을 계획 ID로 찾는다. 계획별 원 JS 커밋을 식별하는 C 방식의 과거 항목과 구별해 F# 소스 커밋, 플랫폼별 MeasurementHost·MeasurementBrowser DLL 해시와 Node·JS Playwright 출처를 대조한다. 정식 스키마를 이 항목에 허용하는 변경은 별도 승인과 구현이 필요하다. 미등록·불일치·미지원 플랫폼은 거부한다. 등록과 구현 승인은 각각 필요하며 어느 하나가 다른 하나를 대체하지 않는다.
3. 실행 ID가 등록되어 있고 시작 순서상 바로 앞 반복의 종료부터 이번 시작까지 최소 간격을 충족하는지 실행 전에 확인하도록 제안한다. 이 확인은 후술할 최종 판정을 대체하지 않는다. 대상·정식 필드·전체 입력·브라우저·수집기와 런타임 출처를 확인하고 계획의 군 순서에 따른 순열로 별도 프로세스를 실행한다. Windows Job 및 Linux 프로세스 그룹의 실제 정리 보장과 한계는 [예비 실행기 설계](gh-164-fsharp-pilot-plan-design.md#미확정-항목)와 ADR 0005를 따른다. 시작·종료, 원시 표본과 프로세스·격리·고정 입력 증거를 보존한다. 정리 미확인은 즉시 중단한다.
4. 시도 시작 마커를 먼저 기록한다. 증거 없이 마커만 남거나 결과가 부분적으로 남으면 같은 시도를 다시 측정하지 않고 중단된 무효 시도로 보존한다. 완성된 증거는 ID·계열·순번·내용과 해시를 재검증해 진행 상태를 재구성한다. 누락·변조·모순은 안전하게 중단한다. 기존 JS의 세부 파일 순서와 오류·부작용을 기준 실행으로 비교하며, 안전을 위해 더 엄격히 거부할 차이는 명시하고 승인받는다.
5. 실행 중단 사유와 시각을 남기고 기존 증거를 덮어쓰지 않는다. 아래 구분에 따라 재개 가능할 때만 등록·승인·출처·시각과 기존 시도를 다시 검증하고 다음 시도부터 계속하도록 제안한다. 목표 도달 또는 최대 시도에 이른 계열은 재실행하지 않는다. 계획 변경은 새 ID와 사전 등록으로 처리하며 표본을 합치지 않는다.

기존 [JS 실행기](../tools/gh51-formal.mjs)는 다음 상태를 구분한다. 새 실행기도 같은 구분을 따르는 방안을 제안한다.

| 사유·증거 | 기존 JS 처리와 새 실행기의 제안 |
| --- | --- |
| 정리 미확인, 고정 입력 변경 또는 증거의 비공개 경로로 인한 중단 | `run.stopped.json`에 남긴 해당 실행은 영구 종료한다. 파일이 없어도 시도 증거의 `stop`에서 복원하며 추가 시도는 시작하지 않는다. |
| 호출별 시도 수 제한에 따른 일시 정지 | 영구 중단이 아니다. 기존 증거에서 진행 상태를 복원해 다음 시도부터 재개할 수 있다. |
| 시작 마커만 있거나 표본은 있으나 시도 증거가 없는 중단 | 해당 시도는 재측정하지 않고 무효 중단 시도로 기록한다. 표본만 남은 경우 기존 JS는 원본을 `.orphaned`로 보존하며, 충돌이 없고 영구 중단이 아니라면 이후 시도부터 재개할 수 있다. |

최종 판정은 [JS 요약기](../tools/gh51-formal-summary.mjs)의 시작 순서상 바로 앞 반복의 종료 시각부터 현재 반복의 시작 시각까지를 비교한다. 직전 반복이 다른 이유로 제외됐더라도 같은 호스트에서 실행되었으므로 간격 기준에 포함하며, 직전 반복의 종료 시각이 없으면 현재 반복을 제외한다. 예를 들어 직전 반복이 50분 실행되고 10분 뒤 다음 반복이 시작되면 시작 간격은 60분이지만 유효 간격은 10분이다. 실행 전 확인은 부적합한 반복을 미리 막기 위한 제안이고 최종 판정은 기록된 전체 반복을 시작 순서로 정렬하여 다시 계산한다.

실제 JS 차등 시험은 영구 중단의 세 사유와 중단 파일 누락 후 증거 복원에서 재개 거부를 확인하고, 일시 정지와 마커만 남은 시도 및 표본만 남은 시도의 복원·후속 시도를 각각 확인한다. 반복 간격은 종료 직후·정확한 경계·경계 미만, 제외된 직전 반복, 종료 시각 누락과 위 50분·10분 사례를 비교한다. 실행 전 확인은 새 동작 제안이므로 JS 최종 판정과 별도로 검사하며 의도된 차이를 기록한다.

재개 상태 복원, 시작 마커와 결과 파일의 원자성, 충돌과 부분 기록의 구체적 파일 형식은 구현 전에 고정해야 한다. 테스트는 빈 디렉터리·완료·중단·부분 기록·변조·중복·공개 검사 실패·정리 실패를 실제 JS와 비교한다. 정상과 오류의 종료 코드, stdout/stderr, 파일 이름·내용·생성 순서, 등록 호출 및 재개 후 결과를 비교하고 새 스키마·출처의 의도된 차이는 별도로 표기한다.

## ADR과 증거

ADR 0007은 정식 v1의 계열과 `fsharpSeries` 승인 적용 방향을 기록한다. 실행 전 출처 대조와 정식 실행기의 등록·중단·재개 검증 의무는 세부 설계 승인 때 확정한다. 현재의 예비 v1/v2를 재해석하거나 이미 승인된 기존 계획을 바꾸지 않는다. 별도 ADR 후보는 새 정식 스키마와 재개 증거 형식의 공개 데이터 계약, 그리고 실제 JS 차등 기준을 대체할 경우의 증거 정책이다. 둘은 개정 범위와 독립적으로 검토하며 이 문서는 ADR을 채택하지 않는다.

새 등록과 성공적인 F# 실행만으로 기존 계열과 동등성이 증명되지는 않는다. ADR 0007에 따라 실제 JS와 전이 의존성을 불변 커밋 또는 승인 보관물, 해시, 버전 및 오프라인 복원 절차로 보존하고 경계·변형 입력 차등 시험을 계속한다. 고정 기대값도 보관하되 실제 JS 대체 증거로 단독 취급하지 않는다. 삭제는 소비자 전환·출처·복원·동등성·복구의 파일별 전제가 충족된 별도 PR에서만 검토한다.

## 질문·답과 구현 순서

| 종류 | 질문 | 추천 답과 근거 | 상태 |
| --- | --- | --- | --- |
| 의도 | 새 정식 v1을 예비 v2 출처와 분리된 계열로 도입할까? | 도입한다. 기존 등록 바이트와 의미를 보존한다. | 운영자 승인, 2026-12-17 |
| 의도 | 정식 v1에 기존 `gh51-formal-v1` 판정·중단 규칙과 현재 허용 부하만 적용할까? | 적용한다. 측정 계약 변경 없이 실행기 교체를 검증한다. | 운영자 승인, 2026-12-17 |
| 의도 | 기존 `fsharpSeries`에 정식 계획을 명시적으로 허용하고 플랫폼별 같은 승인 기준을 적용할까? | 적용한다. 계획 등록과 구현 승인을 별도로 유지한다. | 운영자 승인, 2026-12-17 |
| 설계 | 예비 v2를 바로 실행할까? | 아니오. 정식의 비교·반복·적합성 필드가 없어 별도 스키마가 필요하다. | 문서와 검증기 확인 |
| 설계 | 계획 ID를 정규화한 JSON으로 계산할까? | 아니오. 기존처럼 원본 바이트 해시를 사용한다. | GH-51 AC-14 |
| 설계 | 고정 기대값으로 실제 JS를 대체할까? | 아니오. 변형 입력에서 증거가 줄어든다. | ADR 0007 |
| 설계 | 재개 시 마커만 있는 시도를 재측정할까? | 아니오. 중단된 무효 시도로 남겨 선택적 재측정 편향을 막는다. | 기존 실행기 확인 |

후속 PR은 선행 문서·ADR 승인 후 순서대로 진행한다.

1. 정식 v1의 완전한 필드별 스키마, 명령·고정 입력 목록, 재개 파일 형식과 ADR 0007 개정안을 확정하고 승인한다.
2. 파서·생성기·공개 등록 및 정식 승인 매핑을 구현하고 정확 십진수·키·경로·등록 실패 경계를 검증한다. 실제 승인 항목은 별도 운영자 승인으로 등록한다.
3. 순수 순열·유효성·중단·재개 상태 기계를 구현하고 실제 보관 JS와 성공·실패·부작용을 차등 검증한다.
4. 플랫폼 격리·브라우저·수집기 실행과 파일 증거를 연결하고 Windows와 Linux에서 정리 및 재개 통합 시험을 수행한다.
5. 요약·소비자 전환을 검증하고 파일별 삭제 전제를 별도 PR로 검토한다. 장시간 정식 측정은 별도의 등록과 승인 뒤에만 한다.
