# GH-164 소비자 전환과 JS 종료 계획

이 문서는 기존 측정 하네스의 소비자와 파일별 전환 순서를 기록한다. 기준은 `3702aa3fdf2aae74905d73554753d5b7808a6a1a`다. [종료 명세](gh-164-js-retirement-proposal.md)와 [기존 실행 흐름](gh-164-measurement-flow.md)을 함께 사용한다. 문서 작성은 실행, 승인 등록, 파일 삭제 또는 Release 발행이 아니다.

운영자는 2026-12-24에 과거 JS 원본을 GitHub Release 자산으로 보관하도록 정했다. 운영자는 #276까지 병합된 구현과 플랫폼 실험의 현재 실용적 수준을 정식 실행 경계의 최종 수준으로 정했다. 이 결정은 측정하지 않은 운영체제·파일 시스템·내구성을 실측했다는 뜻이 아니다. 실제 정식 실행과 `fsharpSeries` 등록은 현재 비활성이다. 새 계열 등록, 구현 승인과 실제 실행은 각각의 계약 및 증거를 충족해야 한다. [플랫폼 관측과 미측정 범위](gh-164-platform-experiment-results.md)를 따른다.

## 조사 범위와 읽는 방법

[종료 명세](gh-164-js-retirement-proposal.md)의 30개 삭제 후보와 [원본 목록](gh-164-measurement-inventory.md)의 JS·MJS·CJS 경로 전체를 조사했다. 파일명으로 저장소의 추적 텍스트를 검색했다. 실행 코드·시험뿐 아니라 파일명 참조도 기재했다. 이름이 나온 파일은 실제 호출자가 아닐 수 있다. 후보끼리의 정적 import도 포함한다. `tests/fixtures/`와 기존 GH-164 계획 문서는 참조 목록에서 제외했다. 다른 결과 파일과 문서의 파일명 참조는 호출 증거가 아니어도 함께 적었다. 기존 파일의 동적 import, 명령 인자, 기록된 산출물과 외부 소비자는 [실행 흐름](gh-164-measurement-flow.md#동적-호출과-입력-경계)을 함께 확인한다. 저장소 외부 사용자는 열거할 수 없다. 파일을 삭제하는 PR은 검색과 동적 호출 조사를 다시 수행한다.

재현: `git ls-files`로 추적 경로를 정하고 `rg -n -F '<파일명>' --glob '!tests/fixtures/**'`로 파일별 참조를 찾는다. 같은 이름의 다른 파일이 있으면 경로를 수동 대조한다. 이름 검색은 변수로 구성한 경로와 외부 호출을 증명하지 않는다. 표의 `없음`은 검색 범위에서 발견하지 못했다는 뜻이다.

## 전환 순서와 공통 삭제 전제

1. 과거 원본과 의존성의 Release 보관물을 게시하고 다운로드·해시·오프라인 복원 시험을 확인한다. 현재 보관 TAR의 범위와 한계는 [오프라인 기준](gh-164-offline-js-reference.md)에 있다.
2. 웜 공개 CLI와 공개 경로 검사처럼 이미 부분 F# 경로가 있는 소비자부터 전환한다. 실제 JS와 같은 입력을 쓰는 차등 시험을 먼저 추가한다. 미지원 입력과 의도한 차이를 명시한다.
3. 예비 계획·실행·보고서와 정식 보고서의 소비자를 전환한다. 기존 계열과 새 F# 계열을 구분한다. 등록·출처·오류·파일 부작용을 각각 검증한다.
4. 정식 실행 소비자는 현재 구현 경계와 실제 관측 범위를 문서에 유지한다. 동등성 증거가 없는 기능은 거부하거나 JS를 유지한다. 플랫폼 실험을 전체 플랫폼 보증으로 확대하지 않는다.
5. 전환과 차등 증거를 갖춘 파일을 하나씩 삭제한다. 공유 기능과 브라우저 계측은 모든 소비자를 보존할 수 있을 때만 별도로 판단한다.

각 파일의 삭제 PR은 공통으로 다음을 충족한다. 삭제 대상의 모든 정적·동적 import, CLI, 시험, 문서, CI, `artifactPaths`와 출처 해시 소비자를 조사한다. 삭제 PR은 각 소비자를 대체 경로로 전환하거나 소비 동작을 보존한 근거와 검증 결과를 기록한다. 미전환 소비자가 있거나 보존 근거가 없으면 원래 경로와 바이트를 유지한다. `gh51-browser-runner.mjs`의 동적 페이지 모듈, `gh51-runner-support.mjs`와 `phase2-benchmark.mjs` 의존성 및 artifact 경로에도 이 조건을 적용한다. 이는 [실행 흐름](gh-164-measurement-flow.md#동적-호출과-입력-경계)의 AC-11과 [종료 명세의 삭제 전제](gh-164-js-retirement-proposal.md#삭제-전제-표)를 따른다.

`tools/MeasurementHost/Program.fs`는 과거 계획의 JS 출처 검사에 `tools/gh51-warm-pilot.mjs`, `tools/summarize-gh51-warm-pilot.mjs`, `tools/gh51-summary.mjs`, `tools/gh51-public.mjs`, `tools/phase2-benchmark.mjs`를 사용한다. 다섯 파일 중 어느 파일이든 삭제하기 전에 출처 검사 소비자를 보관 원본으로 전환하거나 동등하게 보존한다. 삭제 PR은 같은 과거 계획과 원본 해시로 삭제 전후 출처 검사 성공을 비교한다. 삭제 PR은 원본 또는 해시를 변조한 입력의 거부도 삭제 전후 비교한다. 검사 소비자가 전환되지 않았거나 두 결과의 동등성이 입증되지 않으면 다섯 파일의 해당 경로와 바이트를 유지한다.

실제 JS 원본과 전이 의존성을 해시 검증한 보관물에서 복원한다. 같은 고정·경계·변형 입력으로 실제 JS와 F#의 출력 바이트, 종료 코드, 오류와 파일·프로세스 부작용을 비교한다. 차등 시험은 삭제 후에도 `tools/verify.mjs`에서 실행한다. 파일별 소비자, 과거 계획 출처와 산출물, 지원 제한, 복구 절차를 확인한다. `fsharpSeries`의 실제 항목은 계획·플랫폼·구현 해시와 승인 근거가 충족될 때만 등록한다. 각 파일은 아래 추가 시험과 전제도 충족해야 한다. 시험이 아직 없거나 부분 구현이면 삭제하지 않는다.

### 예비 계획 생성 소비자 진행 상태

[측정 안내](benchmarks/gh-51/README.md#새-f-예비-계획-생성)는 새 F# 계열의 생성 경로와 입력 제한을 안내하고 기존 JS 계열의 절차는 보존한다. [차등 시험](../tests/gh-164-pilot-generation-differential.test.mjs)은 실제 JS 생성 함수와 F# 주입식 생성기에 같은 예열·시도 입력을 주어 공통 웜 규칙, 정상 거부와 명시된 시도 수 제한 차이를 확인한다. 이 시험은 주입된 관측값을 사용하므로 실제 브라우저 관측, 전체 계획 바이트·등록·출처의 동등성을 입증하지 않는다. 파일 삭제 전 공통 전제와 표의 남은 시험은 여전히 필요하다.

`fsharpSeries`는 비어 있다. 새 계열의 실제 승인·등록은 운영자 결정과 계약에 필요한 증거가 선행되어야 하며 실제 정식 실행도 비활성 상태다. 미측정 플랫폼과 실제 실행의 결과는 이 안내만으로 확인되지 않는다.

## 파일별 소비자, 대체와 추가 전제

표의 참조 경로는 기준 커밋의 검색 결과다. `요구 시험`은 삭제 전 반드시 통과해야 할 실제 JS 대 F# 차등 시험이며, 시험이 이미 완성됐다는 뜻이 아니다. `유지`는 현재 삭제를 계획하지 않는 경로다. 시험 코드와 fixture의 F# 대체 여부를 확인할 때 기존 검증 범위와 실행 결과도 보존한다.

| JS 파일 | 저장소 내 참조 | F# 대체와 삭제 전 요구 시험 |
| --- | --- | --- |
| `tools/gh51-pilot-plan.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/warm-pilot-candidates.md`; `tests/gh-164-browser-observation.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-51-pilot-plan.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tools/make-gh51-pilot-plan.mjs` | F# `pilot-plan-create`(새 계열, 바이트 계약 차이 있음). 공통 전제와 함께 실제 계획 생성 결과·등록·거부와 원계획 출처를 비교하는 차등 시험 필요. |
| `tools/make-gh51-pilot-plan.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/warm-pilot-candidates.md` | F# 공개 계획 생성 CLI(새 계열). 공통 전제와 함께 CLI 인자·파일 출력·오류와 등록을 비교하는 차등 시험 필요. |
| `tools/gh51-pilot.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/formal-2026-12-13-prestart/launch-2-formal-20261213a.log`; `tests/gh-190-collector-fixed.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-pilot-fixed.test.mjs`; `tests/gh-51-pilot-plan.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tools/MeasurementHost/FormalPublication.fs`; `tools/MeasurementHost/README.md`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/run-gh51-pilot.mjs` | F# 예비 실행기 `pilot-plan-run`. 공통 전제와 함께 고정 계획·등록·파일·프로세스 종료와 표본·증거를 비교하는 차등 시험 필요. |
| `tools/run-gh51-pilot.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-51-pilot-block.test.mjs` | F# `pilot-plan-run` 공개 CLI. 공통 전제와 함께 CLI 인자·오류·출력 파일과 정리 결과를 비교하는 차등 시험 필요. |
| `tools/gh51-pilot-process.mjs` | `tests/gh-51-pilot-block.test.mjs`; `tests/measurement-host-inventory.test.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot.mjs` | F# 예비 실행기 프로세스 경로(부분). 공통 전제와 함께 출력·시간 초과·격리·정리 실패를 실제 자식으로 비교하는 차등 시험 필요. |
| `tools/gh51-job-build.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-51-formal.test.mjs`; `tests/gh-51-job-build.test.mjs`; `tests/gh-51-job-runner.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-pilot-fixed.test.mjs`; `tests/gh-51-warm-pilot.test.mjs` | F# 빌드 및 Job 연결은 미완성. 공통 전제와 함께 빌드 실패·산출물과 Windows Job 사용을 비교하는 차등 시험 필요. |
| `tools/gh51-job-process.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-51-job-runner.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/measurement-host-inventory.test.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-process.mjs` | F# 예비 실행기 격리 경로(정식 연결 미완성). 공통 전제와 함께 Windows Job·자손 종료·실패와 Linux 경계를 실제 프로세스로 비교하는 차등 시험 필요. |
| `tools/gh51-formal.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/formal-2026-12-13-prestart/launch-2-formal-20261213a.log`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-190-attempt-collectors.test.mjs`; `tests/gh-190-attempt-samples.test.mjs`; `tests/gh-190-attempt-validity.test.mjs`; `tests/gh-190-collector-decode.test.mjs`; `tests/gh-190-collector-reasons.test.mjs`; `tests/gh-190-environment-state.test.mjs`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-190-frame-reasons.test.mjs`; `tests/gh-190-process-state.test.mjs`; `tests/gh-190-wrapper-applicability.test.mjs`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-observations.test.mjs`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs`; `tests/measurement-host-formal-evidence.test.mjs`; `tests/measurement-host-formal-publication-differential.test.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-js-keys.test.mjs`; `tools/MeasurementHost/FormalPublication.fs`; `tools/MeasurementHost/README.md`; `tools/gh51-formal-summary.mjs`; `tools/run-gh51-formal.mjs`; `tools/summarize-gh51-formal.mjs` | F# `FormalRunner.fs`, `FormalAttempt.fs`, `FormalRun.fs` 대역 및 `formal-report`(부분). 공통 전제와 함께 등록·순서·유효성·중단·재개·파일·격리와 실제 JS를 비교하는 차등 시험 필요. |
| `tools/run-gh51-formal.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/formal-2026-12-13-prestart/launch-2-formal-20261213a.log`; `tests/gh-51-formal.test.mjs` | 정식 F# 공개 실행 CLI 미구현. 공통 전제와 함께 CLI 인자·출력·거부·재개·프로세스 정리를 비교하는 차등 시험 필요. |
| `tools/gh51-registration.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/formal-2026-12-13-prestart/launch-1-formal-20261213a.log`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-registration-auth.test.mjs`; `tools/gh51-formal-summary.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot.mjs`; `tools/run-gh51-formal.mjs`; `tools/run-gh51-pilot.mjs` | F# 계획 등록 검증(새 계열). 공통 전제와 함께 공개 등록 원본·권한·시각·변조·오류를 비교하는 차등 시험 필요. |
| `tools/gh51-warm-pilot.mjs` | `docs/benchmarks/gh-51/warm-pilot-candidates.md`; `tests/gh-164-fsharp-plan-create.test.mjs`; `tests/gh-164-fsharp-registration.test.mjs`; `tests/gh-164-historical-source.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-174-warm-approval.test.mjs`; `tests/gh-174-warm-cli.test.mjs`; `tests/gh-174-warm-files.test.mjs`; `tests/gh-174-warm-source.test.mjs`; `tests/gh-194-surrogate-matrix.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tests/measurement-host-inventory.test.mjs`; `tests/measurement-host-js-keys.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/measurement-host-warm-assembly.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs`; `tests/measurement-host-warm-format.test.mjs`; `tests/measurement-host-warm-report.test.mjs`; `tests/measurement-host-warm-rules.test.mjs`; `tests/measurement-host-warm-settle.test.mjs`; `tests/measurement-host-warm-statistics.test.mjs`; `tests/measurement-host-warm.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/summarize-gh51-warm-pilot.mjs` | F# `warm-pilot`, `warm-rules`, `warm-report` 등. 공통 전제와 함께 웜 규칙·파일·출처·공개 경로·경계 입력과 오류를 비교하는 차등 시험 필요. |
| `tools/summarize-gh51-warm-pilot.mjs` | `tests/gh-164-historical-source.test.mjs`; `tests/gh-174-warm-approval.test.mjs`; `tests/gh-174-warm-cli.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/gh51-warm-pilot.mjs` | F# `warm-pilot`. 공통 전제와 함께 실제 CLI의 stdout·오류·종료 코드·파일 접근을 비교하는 차등 시험 필요. |
| `tools/gh51-summary.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-164-historical-source.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-174-warm-approval.test.mjs`; `tests/gh-190-process-state.test.mjs`; `tests/gh-194-provenance-keys.test.mjs`; `tests/gh-51-run-summary.test.mjs`; `tests/measurement-host-block-evidence.test.mjs`; `tests/measurement-host-consumers.test.mjs`; `tests/measurement-host-evidence-file.test.mjs`; `tests/measurement-host-evidence-pair.test.mjs`; `tests/measurement-host-evidence.test.mjs`; `tests/measurement-host-inventory.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/measurement-host-pilot-report.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/gh51-warm-pilot.mjs`; `tools/summarize-gh51-run.mjs` | F# `pilot-report`, 증거 읽기 명령(부분). 공통 전제와 함께 원시 블록·프로세스 증거·파일 해시와 요약을 비교하는 차등 시험 필요. |
| `tools/summarize-gh51-run.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/warm-pilot-candidates.md`; `tools/gh51-warm-pilot.mjs` | F# `pilot-report`(사전 검증 필요), 공개 CLI 미완성. 공통 전제와 함께 동일 파일·출처·등록·요약 바이트와 오류를 비교하는 차등 시험 필요. |
| `tools/gh51-formal-summary.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/measurement-host-formal-consumer.test.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-formal-runner-differential.test.mjs`; `tests/measurement-host-formal-series.test.mjs`; `tools/summarize-gh51-formal.mjs` | F# `formal-report`(사전 검증 필요). 공통 전제와 함께 시도·파일·출처·등록·보고서·거부를 비교하는 차등 시험 필요. |
| `tools/summarize-gh51-formal.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-51-formal-summary.test.mjs` | F# `formal-report`(사전 검증 필요), 공개 CLI 미완성. 공통 전제와 함께 동일 파일·등록·보고서 바이트·오류를 비교하는 차등 시험 필요. |
| `tools/gh51-public.mjs` | `docs/benchmarks/gh-51/README.md`; `tests/gh-164-historical-source.test.mjs`; `tests/gh-174-public-check.test.mjs`; `tests/gh-174-warm-approval.test.mjs`; `tests/measurement-host-formal-publication-differential.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/check-gh51-public.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/gh51-pilot.mjs`; `tools/gh51-warm-pilot.mjs`; `tools/run-gh51-formal.mjs`; `tools/run-gh51-pilot.mjs`; `tools/summarize-gh51-formal.mjs`; `tools/summarize-gh51-run.mjs` | F# `public-check`(입력 제한 있음). 공통 전제와 함께 원문·이스케이프·인코딩·Base64·개인 경로·거부를 비교하는 차등 시험 필요. |
| `tools/check-gh51-public.mjs` | 기준 시점: `docs/benchmarks/gh-51/README.md`. 현재: `tests/gh-164-public-files.test.mjs`의 실제 JS 비교와 열거하지 못한 외부 CLI 소비자 | F# `public-check-files`로 문서의 사용자 명령을 전환했다. 실제 CLI 차등 시험은 지원 입력의 출력·종료와 의도된 거부를 확인한다. JS 비교를 해시 검증된 보관 원본으로 전환하고 공통 삭제 전제를 충족하기 전까지 JS를 유지한다. |
| `tools/phase2-benchmark.mjs` | `docs/benchmarks/gh-27/plan.json`; `docs/benchmarks/gh-27/results.md`; `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `docs/spec/GH-164-measurement-host-migration.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-164-historical-source.test.mjs`; `tests/gh-174-warm-approval.test.mjs`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-194-surrogate-matrix.test.mjs`; `tests/gh-51-artifact-sizes.test.mjs`; `tests/gh-51-block-schedule.test.mjs`; `tests/gh-51-candidate-decision.test.mjs`; `tests/gh-51-clean-source.test.mjs`; `tests/gh-51-environment.test.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs`; `tests/gh-51-input-hashes.test.mjs`; `tests/gh-51-paired-summary.test.mjs`; `tests/gh-51-probe-runner.test.mjs`; `tests/gh-51-raw-samples.test.mjs`; `tests/gh-51-read-raw.test.mjs`; `tests/gh-51-registration.test.mjs`; `tests/gh-51-run-summary.test.mjs`; `tests/gh-51-side-cost-decision.test.mjs`; `tests/gh-51-threshold-plan.test.mjs`; `tests/measurement-host-consumers.test.mjs`; `tests/measurement-host-equivalence.test.mjs`; `tests/measurement-host-evidence-pair.test.mjs`; `tests/measurement-host-formal-consumer.test.mjs`; `tests/measurement-host-formal-progress.test.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-formal-runner.test.mjs`; `tests/measurement-host-formal-series.test.mjs`; `tests/measurement-host-jsonl.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/measurement-host-offline-plan.test.mjs`; `tests/measurement-host-paired.test.mjs`; `tests/measurement-host-pilot-report.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs`; `tests/phase2-benchmark.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/gh51-formal-summary.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/gh51-pilot-process.mjs`; `tools/gh51-pilot.mjs`; `tools/gh51-registration.mjs`; `tools/gh51-summary.mjs`; `tools/gh51-warm-pilot.mjs`; `tools/measurement-host-reference.mjs`; `tools/run-phase2-benchmark.mjs` | F# JSONL·해시·통계 명령은 부분 대체. 공통 전제와 함께 모든 공유 함수·JSONL 바이트·오류와 기존 타깃을 비교하는 차등 시험 필요. |
| `tools/run-phase2-benchmark.mjs` | `docs/benchmarks/gh-27/plan.json` | F# 전체 대체 없음. 공통 전제와 함께 각 엔진 명령·출력·종료·오류와 실제 JS를 비교하는 차등 시험 필요. |
| `tools/measure-gh51-timer-step.mjs` | `docs/benchmarks/gh-51/warm-pilot-candidates.md`; `docs/spec/GH-164-measurement-host-migration.md` | F# 전체 대체 없음; 페이지 타이머는 JS. 공통 전제와 함께 브라우저 타이머 관측·출력·오류를 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-browser-runner.mjs` | `docs/benchmarks/gh-51/README.md`; `docs/benchmarks/gh-51/formal-2026-12-12.json`; `docs/benchmarks/gh-51/formal-2026-12-14.json`; `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `docs/benchmarks/gh-51/pilot-2026-12-11.json`; `docs/benchmarks/gh-51/pilot-2026-12-12-policy60.json`; `docs/benchmarks/gh-51/pilot-2026-12-12-warm.json`; `docs/benchmarks/gh-51/pilot-2026-12-12-warm60.json`; `docs/benchmarks/gh-51/taskkill-diagnostic-2026-12-11.json`; `docs/spec/GH-164-measurement-host-migration.md`; `runtimes/threejs/README.md`; `runtimes/threejs/gh51-runner-support.test.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-164-browser-observation.test.mjs`; `tests/gh-164-fsharp-formal-schema.test.mjs`; `tests/gh-194-runner-hash.test.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-pilot-fixed.test.mjs`; `tests/gh-51-pilot-plan.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tests/measurement-host-inventory.test.mjs`; `tools/MeasurementHost/Program.fs`; `tools/MeasurementHost/README.md`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/gh51-pilot.mjs`; `tools/measure-gh51-timer-step.mjs` | F# `MeasurementBrowser`와 예비 실행기(부분); 페이지 코드는 JS. 공통 전제와 함께 실제 브라우저의 군·fixture·출처·출력과 환경·정리를 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-runner-support.mjs` | `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `docs/spec/GH-164-measurement-host-migration.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-runner-support.test.mjs` | F# fixture 해시 구현(부분). 공통 전제와 함께 실제 JS의 경로·순서·바이트·해시와 오류를 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-wrapper-group.js` | `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 브라우저 JS 유지; 전체 F# 대체 없음. 공통 전제와 함께 실제 페이지의 상태·이벤트·프레임·출력을 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-wrapper-compare.js` | `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-compare.test.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `runtimes/threejs/renderer.browser-test.js`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-190-wrapper-applicability.test.mjs`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-observations.test.mjs`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs`; `tools/gh51-formal.mjs` | F# 래퍼 검증(부분); 브라우저 JS 유지. 공통 전제와 함께 래퍼 비교·판정·경계 변형을 실제 JS와 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-wrapper-logical.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-compare.js`; `runtimes/threejs/gh51-wrapper-group.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs` | F# 래퍼 identity 검증(부분); 브라우저 JS 유지. 공통 전제와 함께 논리 트리·식별·이벤트 변형을 실제 JS와 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-hud-group.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 브라우저 JS 유지; 전체 F# 대체 없음. 공통 전제와 함께 실제 HUD 페이지 상태·입력·출력을 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-hud-compare.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-compare.test.js`; `runtimes/threejs/renderer.browser-test.js` | 브라우저 JS 유지; 전체 F# 대체 없음. 공통 전제와 함께 HUD 비교·경계 입력·판정을 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-group-checks.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-compare.js`; `runtimes/threejs/gh51-wrapper-compare.js`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs` | F# 래퍼 검증(부분); 브라우저 JS 유지. 공통 전제와 함께 공유 검사 정상·누락·변형·판정을 비교하는 차등 시험 필요. |
| `runtimes/threejs/gh51-inventory-group.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 브라우저 JS 유지; 전체 F# 대체 없음. 공통 전제와 함께 실제 인벤토리 페이지 상태·입력·출력을 비교하는 차등 시험 필요. |
| `runtimes/threejs/benchmark-browser.js` | `runtimes/threejs/benchmark-browser.mjs` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/benchmark-browser.mjs` | `tools/run-phase2-benchmark.mjs` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/benchmark-manual-hud.js` | `runtimes/threejs/README.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-group.js`; `runtimes/threejs/gh51-runner-support.test.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/benchmark-manual-inventory.js` | `runtimes/threejs/README.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-inventory-group.js`; `runtimes/threejs/gh51-runner-support.test.mjs` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/benchmark-manual.js` | `docs/benchmarks/gh-51/pilot-2026-12-11-observations.json`; `runtimes/threejs/benchmark-browser.js`; `runtimes/threejs/benchmark-browser.mjs`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-group.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `tests/phase2-benchmark.test.mjs` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/gh51-asset-scope.js` | `runtimes/threejs/gh51-asset-scope.test.js`; `runtimes/threejs/gh51-threejs.js` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/gh51-asset-scope.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-asset-tracker.js` | `runtimes/threejs/gh51-asset-tracker.test.js`; `runtimes/threejs/gh51-threejs.js`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/gh51-asset-tracker.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-collector.js` | `runtimes/threejs/gh51-collector.test.js`; `runtimes/threejs/gh51-threejs.js` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/gh51-collector.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-hud-compare.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-runner-support.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-threejs.js` | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 또는 공유 코드다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 대체 경로의 페이지 입력·상태·출력 차등 시험 및 모든 페이지 소비자 보존이 필요하다. |
| `runtimes/threejs/gh51-wrapper-compare.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `runtimes/threejs/gh51-wrapper-logical.test.js` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/binding-index-comparison.mjs` | `tests/Morph.Core.Tests/Tests.fs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/fixtures/gh51-job/child.mjs` | `tests/gh-164-fsharp-pilot-run.test.mjs`; `tests/gh-51-job-runner.test.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-28-benchmark.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-28-public-build.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-artifact-sizes.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-block-schedule.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-candidate-decision.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-clean-source.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-compiler-probe.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-environment.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-formal-summary.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-formal.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-input-hashes.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-job-build.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-job-runner.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-paired-summary.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-pilot-block.test.mjs` | `tests/gh-51-job-build.test.mjs`; `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-pilot-fixed.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-pilot-plan.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-probe-runner.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-raw-samples.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-read-raw.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-registration-auth.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-registration.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-run-summary.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-side-cost-decision.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-threshold-plan.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-warm-pilot.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh-51-wrapper-record.mjs` | `runtimes/threejs/gh51-wrapper-compare.test.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh30-capture.test.mjs` | `docs/evidence/gh-30/README.md`; `docs/evidence/gh-30/red.log` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/gh30-common-parse.test.mjs` | 없음 | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tests/phase2-benchmark.test.mjs` | `tools/verify.mjs` | 유지: 회귀 시험 또는 시험 보조다. F# 대응 시험은 미정이다. 삭제하려면 같은 실제 JS 입력과 F# 경로의 결과·거부를 비교하는 시험 및 기존 검증 범위 보존이 필요하다. |
| `tools/gh-28-binding-benchmark.mjs` | `docs/benchmarks/gh-28/plan.md`; `tests/gh-28-benchmark.test.mjs` | 유지: 다른 측정 경로나 공유 호스트다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 F#의 입력·출력·오류·부작용 차등 시험 및 모든 소비자 보존이 필요하다. |
| `tools/gh-29-sharing-benchmark.mjs` | `docs/benchmarks/gh-29/plan.md` | 유지: 다른 측정 경로나 공유 호스트다. F#의 전체 대체는 미정이다. 삭제하려면 실제 JS와 F#의 입력·출력·오류·부작용 차등 시험 및 모든 소비자 보존이 필요하다. |

## 계속 유지할 JS와 기타 파일

브라우저 페이지의 계측, HUD·인벤토리·래퍼 그룹, Three.js 런타임과 제품 자산은 브라우저가 직접 실행하므로 유지한다. `phase2-benchmark.mjs`는 다른 벤치마크도 사용하므로 해당 소비자의 대체를 검증할 때까지 유지한다. `tests/`의 기존 시험과 자식 fixture는 대체 시험이 검증 범위를 보존할 때까지 유지한다. 실제 JS 차등 기준은 파일 삭제 후에도 보관물에서 실행한다. 저장소 밖 직접 호출은 확인하지 못했다.

## Release 원본 보관 절차

코디네이터가 Release를 발행한다. 이 PR은 Release를 만들지 않는다. 자산 `gh-164-legacy-history-3702aa3.bundle`은 기준 커밋까지의 전체 Git 이력과 추적 파일을 포함한다. 기존 JS 원본의 여러 커밋, 파일 모드와 이력도 포함한다. 기준 커밋은 `3702aa3fdf2aae74905d73554753d5b7808a6a1a`다. 별도 자산 `ec20b5d.tar.gz`, `manifest.json`, `playwright-core-1.56.1.tgz`는 기존 오프라인 복원 시험의 694개 파일과 패키지를 보존한다. TAR SHA-256은 `01d2b809f828fe42908319ed1445e799b7d0ea38376cf9f12918309b4b31d7ae`이고 목록 SHA-256은 `c5ae3cd7dd5938cdc73500f40b74c230d5f98bd0699c775ea961ca0ac43dd03a`이며 패키지 SHA-256은 `fa648e5442796d4160c68dcfc3914ed5224f147852264993e6376e29f0228238`이다. 파일별 해시는 목록에 있다.

PowerShell에서 전체 이력이 있는 저장소의 `origin/main`이 기준 커밋인지 먼저 확인한다. 아래 명령은 로컬 파일만 만든다. `git bundle verify`가 완전한 이력을 보고하는지 확인한다. bundle 생성 방식에 따라 바이트가 달라질 수 있으므로 발행할 실제 파일을 해시한다. 2026-12-24 로컬 시험 bundle은 72,889,579바이트와 SHA-256 `3b17a966e4277641c6b93fae1e1960bb7b75ecd6298404cbb21ae41faa97392d`를 보였다. 재생성 파일의 값이라는 보장은 없다.

```powershell
git rev-parse origin/main
git bundle create gh-164-legacy-history-3702aa3.bundle origin/main
git bundle verify gh-164-legacy-history-3702aa3.bundle
Get-FileHash -Algorithm SHA256 gh-164-legacy-history-3702aa3.bundle, tests/fixtures/measurement-host/js-reference/ec20b5d.tar.gz, tests/fixtures/measurement-host/js-reference/manifest.json, tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz
```

코디네이터는 네 자산의 실제 해시를 Release 본문에 적는다. 코디네이터는 새 태그 `gh-164-legacy-js-3702aa3`의 Release를 작성한다. 발행 명령은 자격 증명과 저장소 정책에 맞게 실행한다. `release-notes.md`에는 기준 커밋, 네 SHA-256, 범위와 의존성·운영체제 한계를 적는다.

```powershell
gh release create gh-164-legacy-js-3702aa3 --target 3702aa3fdf2aae74905d73554753d5b7808a6a1a --title 'GH-164 legacy JS originals' --notes-file release-notes.md gh-164-legacy-history-3702aa3.bundle tests/fixtures/measurement-host/js-reference/ec20b5d.tar.gz tests/fixtures/measurement-host/js-reference/manifest.json tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz
```

발행 뒤 코디네이터는 Node 22.14.0, .NET SDK 11.0.100, Git, GitHub CLI와 gzip을 지원하는 `tar`를 준비한다. 다음 PowerShell 절차는 비어 있는 새 작업 디렉터리를 사용한다. Release 본문에 게시한 bundle SHA-256을 입력한다. 해시가 하나라도 다르면 중단한다. Git 복원 경로는 `$restoreRoot/repo`, TAR 추출 경로는 `$restoreRoot/extracted`다. 저장소 밖에서 별도 복원하므로 현재 작업 트리를 덮어쓰지 않는다.

```powershell
$restoreRoot = Join-Path $env:TEMP 'gh164-release-restore'
if (Test-Path -LiteralPath $restoreRoot) { throw '새 복원 디렉터리가 필요하다' }
New-Item -ItemType Directory -Path $restoreRoot | Out-Null
$assets = Join-Path $restoreRoot 'assets'
New-Item -ItemType Directory -Path $assets | Out-Null
gh release download gh-164-legacy-js-3702aa3 -R gze1206/morph-ui --dir $assets
if ($LASTEXITCODE -ne 0) { throw 'Release 다운로드 실패' }
$bundleHash = (Read-Host 'Release 본문의 bundle SHA-256').Trim().ToLowerInvariant()
if ($bundleHash -notmatch '^[0-9a-f]{64}$') { throw 'bundle SHA-256 형식 오류' }
$expected = @{
  'gh-164-legacy-history-3702aa3.bundle' = $bundleHash
  'ec20b5d.tar.gz' = '01d2b809f828fe42908319ed1445e799b7d0ea38376cf9f12918309b4b31d7ae'
  'manifest.json' = 'c5ae3cd7dd5938cdc73500f40b74c230d5f98bd0699c775ea961ca0ac43dd03a'
  'playwright-core-1.56.1.tgz' = 'fa648e5442796d4160c68dcfc3914ed5224f147852264993e6376e29f0228238'
}
foreach ($name in $expected.Keys) {
  $file = Join-Path $assets $name
  if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "자산 없음: $name" }
  if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected[$name]) { throw "SHA-256 불일치: $name" }
}
$repo = Join-Path $restoreRoot 'repo'
git init $repo
if ($LASTEXITCODE -ne 0) { throw '저장소 초기화 실패' }
$bundle = Join-Path $assets 'gh-164-legacy-history-3702aa3.bundle'
git -C $repo bundle verify $bundle
if ($LASTEXITCODE -ne 0) { throw 'bundle 검증 실패' }
git -C $repo fetch $bundle refs/remotes/origin/main:refs/remotes/legacy/main
if ($LASTEXITCODE -ne 0) { throw 'bundle 참조 복원 실패' }
git -C $repo checkout --detach 3702aa3fdf2aae74905d73554753d5b7808a6a1a
if ($LASTEXITCODE -ne 0) { throw '기준 커밋 복원 실패' }
if ((git -C $repo rev-parse HEAD) -ne '3702aa3fdf2aae74905d73554753d5b7808a6a1a') { throw 'HEAD 불일치' }
foreach ($commit in @('ec20b5d7cb738023378ae888cb223276e56ba537', '37a1066b6370ac944d7b8a482f2626010870683e', '086dcdaa7bbfb9362ba10ab1268cd2548f5f8820')) {
  git -C $repo cat-file -e "$commit^{commit}"
  if ($LASTEXITCODE -ne 0) { throw "과거 커밋 없음: $commit" }
}
$reference = Join-Path $repo 'tests/fixtures/measurement-host/js-reference'
foreach ($name in @('ec20b5d.tar.gz', 'manifest.json', 'playwright-core-1.56.1.tgz')) {
  if ((Get-FileHash -LiteralPath (Join-Path $reference $name) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected[$name]) { throw "복원 저장소 자산 불일치: $name" }
}
$extract = Join-Path $restoreRoot 'extracted'
New-Item -ItemType Directory -Path $extract | Out-Null
Push-Location $repo
try {
  node --input-type=module -e 'import {restoreReference} from "./tools/gh164-offline-reference.mjs"; const m=restoreReference(process.argv[1], process.argv[2]); console.log(`restored ${m.files.length} files`)' $extract $assets
  if ($LASTEXITCODE -ne 0) { throw 'TAR 및 패키지 복원 실패' }
  node tools/gh164-verify-reference-source.mjs
  if ($LASTEXITCODE -ne 0) { throw '과거 Git 원본 비교 실패' }
  dotnet build tools/MeasurementHost/MeasurementHost.fsproj
  if ($LASTEXITCODE -ne 0) { throw 'F# 호스트 빌드 실패' }
  node --test tests/gh-164-offline-reference.test.mjs
  if ($LASTEXITCODE -ne 0) { throw '오프라인 차등 시험 실패' }
} finally { Pop-Location }
```

성공 조건은 네 해시 일치, `bundle verify` 성공, 기준 HEAD와 세 과거 커밋 확인, `restored 694 files`, `verified 694 files against ec20b5d7cb738023378ae888cb223276e56ba537` 및 빌드와 오프라인 시험 종료 코드 0이다. 복원기는 694개 파일 각각의 크기·해시를 확인한다. 복원기는 Playwright 패키지를 `extracted/node_modules/playwright-core`에 푼다. 오프라인 시험은 다운로드 자산과 해시가 일치하는 복원 저장소의 자산을 사용한다. 이 검사는 모든 과거 커밋의 모든 전이 의존성과 실제 브라우저 실행을 입증하지 않는다. 파일별 삭제 PR은 해당 계획의 소스 커밋과 의존성도 별도로 확인한다. bundle과 패키지는 Node 실행 파일, 브라우저, 운영체제 또는 과거 실행 환경을 보장하지 않는다. Release 다운로드와 발행은 아직 수행하지 않았다.

## 언어 통계

2026-12-24 13:13 KST에 `gh api repos/gze1206/morph-ui/languages`로 기본 브랜치를 조회했다. 합계는 3,451,858바이트다. JavaScript는 1,664,410바이트(48.22%), F#은 1,269,322바이트(36.77%)다. 비율은 API의 모든 언어 바이트 합계를 분모로 계산했다. 항목 192의 목표는 JavaScript 34%, F# 41%다. GitHub Linguist 집계는 기본 브랜치의 관측치이며 PR의 변화량이나 성능 측정이 아니다.
