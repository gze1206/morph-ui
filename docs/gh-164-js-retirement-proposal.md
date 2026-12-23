# GH-164 — 측정 JS 종료 명세

상태: **approved**. 운영자는 2026-12-16에 이 명세와 [ADR 0007](decisions/0007-measurement-js-retirement.md)을 승인했다. 운영자는 2026-12-17에 기존 계열 추가 실행 종료와 [ADR 0006](decisions/0006-measurement-host-compatibility.md)의 유지 집합 변경도 승인했다. [GH-164 명세](spec/GH-164-measurement-host-migration.md)의 개정된 파일별 전제는 계속 적용한다.

## 목표와 범위

새 측정 계열의 계획 생성과 실행 조율을 F#으로 사전 등록한다. 기존 계열의 JS 추가 실행 종료는 승인되었으며 아래 순서에 따라 전환한다. 기존 결과, 원래 JS 출처, 실제 JS 차등 검증은 종료 후에도 재현한다. 브라우저 계측과 이전 유지 집합도 후보이나 공유 제품 기능의 소비자 전환이나 유지가 입증되기 전에는 삭제하지 않는다. 언어 비중은 추적할 관측치이며 동등성이나 삭제 승인 기준이 아니다.

새로 생성하는 v2 계획은 Node 버전·플랫폼·바이너리 SHA-256과 JS `playwright-core` 버전·진입점 SHA-256을 사전 등록한다. 승인 매핑은 이 값을 계획과 결합하고 후속 실행기는 실행 전에 실제 값과 대조한다. 경로와 사용자명은 공개 계획에 기록하지 않는다. 기존 v1 계획과 승인 매핑은 유지한다. 이 개정은 실행기를 구현하거나 실제 승인 항목을 추가하지 않는다.

Node의 해시 검사와 실행 사이 교체 가능성은 [승인된 로컬 개발 위협 모델](../tools/MeasurementBrowser/README.md)의 범위에 남는다. `playwright-core/index.mjs` 해시와 그 대조는 패키지 전체의 무결성이나 동등성을 증명하지 않는다.

## 소비자와 의존 관계

다음 표는 저장소의 `tools`, `tests`, `runtimes`, `.github`에서 2026-12-16에 문자열 검색한 결과다. 전체 경로별 소비자는 [흐름 목록](gh-164-measurement-flow.md)에 있다. 외부 저장소와 개인 스크립트의 호출은 확인하지 못했다.

| 대상 | 직접 소비자와 의존 | 종료 전 확인 |
| --- | --- | --- |
| [예비 계획 생성기](../tools/gh51-pilot-plan.mjs) | [CLI](../tools/make-gh51-pilot-plan.mjs), [계획 시험](../tests/gh-51-pilot-plan.test.mjs), [웜 시험](../tests/gh-51-warm-pilot.test.mjs). 생성기는 `gh51-warm-pilot.mjs` 규칙과 `gh51-pilot.mjs` 실행 환경을 사용한다. | 공개 CLI, 계획 바이트, 사전 등록과 기존 계열 실행 가능 경로 |
| [정식 실행기](../tools/gh51-formal.mjs) | [실행 CLI](../tools/run-gh51-formal.mjs), [정식 요약](../tools/gh51-formal-summary.mjs), [요약 CLI](../tools/summarize-gh51-formal.mjs), [정식 시험](../tests/gh-51-formal.test.mjs), `tests/gh-190-*`, [호스트 정식 시험](../tests/measurement-host-formal-report.test.mjs). 실행기는 파일·등록·격리·브라우저 비교 모듈과 웜 규칙을 사용한다. | 유효성·중단 순서, 출처, 재개, 파일과 플랫폼 격리 |
| [웜 규칙과 요약](../tools/gh51-warm-pilot.mjs) | 계획 생성기, 정식 실행기, [웜 CLI](../tools/summarize-gh51-warm-pilot.mjs), `tests/measurement-host-warm-*`, `tests/gh-174-warm-*`(특히 `tests/gh-174-warm-approval.test.mjs`의 직접 읽기), [서로게이트 시험](../tests/gh-194-surrogate-matrix.test.mjs). F# 호스트는 원래 JS 파일 다섯 개를 출처 확인에 사용하고 F# 프로젝트 파일로 저장소 위치를 확인한다. | 승인 매핑, 원계획 출처, 파일·규칙 검사, JS 기준 보존 |
| 실제 JS 차등 기준 | [정식 상태 행렬](../tests/gh-190-formal-matrix.test.mjs), `tests/gh-190-*`, [웜 CLI 비교](../tests/gh-174-warm-cli.test.mjs), `tests/measurement-host-warm-*`가 실제 JS 함수를 호출한다. [verify](../tools/verify.mjs)와 [CI](../.github/workflows/verify.yml)가 시험을 실행한다. | 불변 원본, 전이 import·런타임·패키지, 경계 입력과 고정 기대값, 복원 시험 |
| 보관 기록과 문서 | [기존 예비 계획](benchmarks/gh-51/pilot-2026-12-12-warm.json), [60회 계획](benchmarks/gh-51/pilot-2026-12-12-warm60.json), [측정 절차](benchmarks/gh-51/README.md), [후보 규칙](benchmarks/gh-51/warm-pilot-candidates.md). F# 승인 매핑은 [파일](../tools/measurement-host-approvals.json)에 있다. | 계획·증거 바이트, 원래 커밋, 승인 기록, 공개 복원과 소비 시험 |

## 단계

각 단계는 독립 PR로 진행하고 병합 후 다음 단계로 간다. 공개 F# 계획은 개인 브라우저 경로 대신 버전·리비전·플랫폼·해시를 기록하며 실제 경로는 기존 허용 정책을 따르는 로컬 관측기가 검증한다. 새 F# 실행 결과를 기존 계열 결과와 합치지 않는다.

| 순서 | 작업과 필수 증거 | 예상 언어 비중 |
| --- | --- | --- |
| 1 | 공개 F# 계획 생성기와 실제 승인 절차: 계획 바이트·등록·소스와 플랫폼별 DLL 해시를 연결하고 미승인·변조·사후 등록을 거부한다. 실제 JS와 고정·경계 입력을 비교하고 새 계열의 의도적 차이를 기록한다. | F# 추가량 미정, 삭제 없음 |
| 2 | 기존 정식 실행기를 대체할 F# 실행기: 실제 JS와 오류·파일·등록·중단·재개를 비교하고 실제 브라우저·플랫폼 격리와 종료를 검증한다. | F# 추가량 미정, 삭제 없음 |
| 3 | CLI·스크립트·시험·문서·CI 소비자 전환과 보관 결과 읽기를 검증한다. `MeasurementHost/Program.fs`의 기존 출처 검사에 쓰이는 `tools/gh51-warm-pilot.mjs`, `tools/summarize-gh51-warm-pilot.mjs`, `tools/gh51-summary.mjs`, `tools/phase2-benchmark.mjs`, `tools/gh51-public.mjs` 다섯 경로의 출처 검사를 추적하고 대체 또는 보존을 입증한다. 저장소 루트 탐색은 F# 프로젝트 파일을 사용한다. 실제 JS 차등 기준은 불변 보관물에서 계속 실행하고 공개 오프라인 복원과 해시를 시험한다. | 변경량 미정, 삭제 없음 |
| 4 | 아래 후보를 **파일별 별도 PR**로 처리한다. 각 PR은 아래 전제 표와 해당 파일의 증거를 포함한다. 공유 기능의 모든 소비자를 보존할 수 없는 파일은 유지한다. | 아래 가상 계산 참조 |

실제 JS를 차등 기준으로 보존하며 F# 자기 비교로 바꾸지 않는다. JS 기준 자체를 다른 증거로 대체하거나 없애려면 고정 산출물의 입력·생성 명령·환경·원본 커밋·출력 해시와 변형 입력에 대한 한계를 제시하고 운영자의 대체 증거 승인을 먼저 받는다. 그전에는 실제 JS와 전이 의존성을 해시 검증된 불변 보관물에서 오프라인 복원하여 계속 실행한다. 기존 원래 경로 삭제와 보관된 차등 기준 제거는 서로 다른 결정이다.

## 삭제 전제 표

각 삭제 PR은 이 표에 해당 파일의 증거 링크와 결과를 채운다. 한 항목이라도 미충족 또는 미확인이면 삭제하지 않는다.

| 전제 | 요구 증거 |
| --- | --- |
| 승인 | ADR 0007 및 명세와 2026-12-17 기존 계열 종료 승인; 각 파일의 삭제 전제 및 차등 기준 대체 시 별도 대체 증거 승인 |
| 소비자 | 정적·동적 import, CLI, 문서, CI, 기존·외부 소비자 조사와 전환 또는 유지 근거 |
| F# 대체 | 새 계열 사전 등록, 출력·오류·부작용 비교, 지원하지 않는 입력과 플랫폼별 검증 |
| 보관 재현 | 원본 JS와 전이 의존성의 불변 위치·SHA-256·버전·공개 오프라인 복원 시험 |
| 동등성 | 원본 JS와 고정·경계·변형 입력의 바이트·해시·종료 코드·오류·부작용 비교 결과 |
| 과거 출처 | 과거 계획 바이트와 JS 커밋, 승인 매핑, 원래 결과 소비와 새 계열 구분 |
| 복구 | 되돌리기 방법과 원본·새 실행 경로의 확인 결과 |

고정 산출물은 기준 JS의 커밋, 생성 명령, 입력 해시, 실행 환경과 출력 해시를 함께 담는다. 테스트는 고정 산출물과 현재 F# 결과를 비교한다. 별도 테스트는 보관된 실제 JS를 복원해 같은 입력과 변형 입력을 비교한다. F#의 자기 비교로 실제 JS 차등 시험을 대체하지 않는다.

## 삭제 후보와 비중 계산

2026-12-17 01:00 KST GitHub 언어 API: JavaScript 1,528,987바이트, F# 524,087바이트, 전체 2,520,917바이트. 각각 60.65%, 20.79%이며 목표 34%, 41% 대비 +26.65%p, -20.21%p다. API는 기본 브랜치의 GitHub Linguist 집계다. 다음 목록은 `origin/main` 커밋 `90e2f6a2352b78b560c59f4b802b6731981f01b3`의 Git blob 크기이며 삭제 승인이 아니다. 파일별 PR의 순서는 소비자와 증거에 따라 조정한다.

| 후보군 | 경로 | 바이트 |
| --- | --- | ---: |
| 계획 | `tools/gh51-pilot-plan.mjs` | 6,354 |
| 계획 | `tools/make-gh51-pilot-plan.mjs` | 1,248 |
| 실행 | `tools/gh51-pilot.mjs` | 14,085 |
| 실행 | `tools/run-gh51-pilot.mjs` | 1,924 |
| 실행 | `tools/gh51-pilot-process.mjs` | 9,599 |
| 실행 | `tools/gh51-job-build.mjs` | 1,361 |
| 실행 | `tools/gh51-job-process.mjs` | 5,071 |
| 실행 | `tools/gh51-formal.mjs` | 30,536 |
| 실행 | `tools/run-gh51-formal.mjs` | 2,249 |
| 실행 | `tools/gh51-registration.mjs` | 4,817 |
| 요약 | `tools/gh51-warm-pilot.mjs` | 17,822 |
| 요약 | `tools/summarize-gh51-warm-pilot.mjs` | 1,764 |
| 요약 | `tools/gh51-summary.mjs` | 6,643 |
| 요약 | `tools/summarize-gh51-run.mjs` | 1,106 |
| 요약 | `tools/gh51-formal-summary.mjs` | 18,882 |
| 요약 | `tools/summarize-gh51-formal.mjs` | 1,239 |
| 요약 | `tools/gh51-public.mjs` | 3,822 |
| 요약 | `tools/check-gh51-public.mjs` | 634 |
| 공유·계측 | `tools/phase2-benchmark.mjs` | 41,900 |
| 공유·계측 | `tools/run-phase2-benchmark.mjs` | 5,577 |
| 공유·계측 | `tools/measure-gh51-timer-step.mjs` | 2,832 |
| 공유·계측 | `runtimes/threejs/gh51-browser-runner.mjs` | 8,923 |
| 공유·계측 | `runtimes/threejs/gh51-runner-support.mjs` | 294 |
| 공유·계측 | `runtimes/threejs/gh51-wrapper-group.js` | 7,095 |
| 공유·계측 | `runtimes/threejs/gh51-wrapper-compare.js` | 5,151 |
| 공유·계측 | `runtimes/threejs/gh51-wrapper-logical.js` | 5,776 |
| 공유·계측 | `runtimes/threejs/gh51-hud-group.js` | 8,219 |
| 공유·계측 | `runtimes/threejs/gh51-hud-compare.js` | 2,863 |
| 공유·계측 | `runtimes/threejs/gh51-group-checks.js` | 3,436 |
| 공유·계측 | `runtimes/threejs/gh51-inventory-group.js` | 9,032 |

공유·계측 후보에는 다른 기능이 쓰는 `phase2-benchmark.mjs`와 브라우저 페이지 코드가 포함된다. 해당 기능과 모든 소비자가 보존됨을 확인하지 못하면 삭제하지 않는다. `builder.js`, `uil-loader.js`, 바인딩 모듈, Three.js 벤더 및 수동 예제 등 공유 제품 자산은 무조건 삭제할 대상이 아니다.

아래는 각 후보군을 순서대로 **모두** 삭제하고 모든 파일이 Linguist의 JS에 포함되며 F#과 다른 파일 크기는 변하지 않는다는 가상 계산이다. 공유 파일의 삭제 가능성, 새 F# 구현·시험·보관물의 크기와 Linguist 재분류는 미확인이다. 실제 예상치나 달성 보장이 아니다.

| 가상 누적 후보군 | 누적 바이트 | JS | F# |
| --- | ---: | ---: | ---: |
| 계획 | 7,602 | 60.53% | 20.85% |
| 계획 + 실행 | 77,244 | 59.41% | 21.45% |
| 위 + 요약 | 129,156 | 58.53% | 21.91% |
| 위 + 공유·계측 | 230,254 | 56.70% | 22.88% |

## 수용 기준

- **AC-1** 소비자 목록은 각 대상의 정적·동적 호출, CLI·문서·시험과 미확인 외부 소비자를 기록한다.
- **AC-2** 보관 복원 시험은 고정 커밋과 보관물 해시가 일치할 때만 실제 JS 기준을 실행한다.
- **AC-3** 계획 시험은 동일한 고정 입력의 JS·F# 출력 바이트와 오류를 비교한다. 새 계열의 의도한 출처 차이는 별도 표에 기록한다.
- **AC-4** 실행 시험은 등록·파일·격리·종료·재개·공개 경계의 성공과 실패를 비교한다.
- **AC-5** 삭제 PR은 삭제 전제 표의 모든 행에 검증 결과와 증거 링크를 적는다.
- **AC-6** 과거 계획·결과의 해시와 원래 JS 출처는 삭제 전후에 같다.
- **AC-7** 고정 기대값 시험과 보관된 실제 JS의 변형 입력 시험은 삭제 후에도 CI에서 실행한다.
- **AC-8** 언어 비중 보고는 GitHub API의 관측 시점, 전체 바이트와 계산 가정을 기록한다.

## 열린 작업

운영자는 보관물의 공개 저장 위치와 오프라인 배포 방식을 승인한다. 작업자는 신규 계열의 버전·스키마와 실제 브라우저·운영체제 시험을 별도 설계한다. 기존 계열 종료는 승인되었고, 실제 전환·각 파일의 삭제 전제와 차등 기준 대체 증거 승인은 아직 남아 있다.

- **AC-9** 공개 F# 계획 생성·실제 승인, F# 실행기, 소비자 전환, 파일별 삭제의 순서를 지키며 증거를 먼저 제거하지 않는다.
