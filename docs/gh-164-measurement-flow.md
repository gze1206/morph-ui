# GH-164 측정 파일 실행과 소비 흐름

기준은 커밋 `50607815270809db5b43c4318d8899c06b50a67e`다. [파일 크기와 직접 참조 목록](gh-164-measurement-inventory.md)은 같은 후보의 바이트와 import를 기록한다. 아래 표의 소비자는 저장소에서 확인한 직접 소비자와 CLI 호출 경로다. 표본 결과 문서가 원본 산출물을 보관할 때 문서는 호환 입력이며 실행 소비자는 아니다. 모든 기존 JavaScript는 유지한다.

MeasurementHost의 JSON 표준 입력은 최대 8 MiB로 제한하며 원시 JSONL 파일 읽기 상한은 16 MiB다. 초과 시 종료 코드 1과 `invalid-input`을 반환하며, 이는 이전의 무제한 입력과 JS 구현보다 좁은 허용 범위다. 원시 `sha256` 표준 입력은 이 JSON 제한 대상이 아니다.

| 파일 | 실행 위치 | 산출물 | 소비자 | 이식 또는 유지 근거 |
| --- | --- | --- | --- | --- |
| `tools/MeasurementHost/FileAttemptStore.fs` | MeasurementHost 어셈블리; .NET 테스트 | 실행별 시작 마커·표본·증거·중단 파일의 무교체 게시 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/FilePublicationTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 경로 고정·접근 제어와 독점 잠금은 별도 선행 조건이며 정식 실행에는 연결하지 않음 |
| `tools/MeasurementHost/FileBarrierLedger.fs` | MeasurementHost 어셈블리; .NET 테스트 | 장벽 파일 사슬과 앵커 대조, 불확실한 게시 거부 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/FileBarrierLedgerTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 앵커 인터페이스와 거부형 구현을 제공하며 정식 실행에 연결하지 않음 |
| `tests/MeasurementHost.Tests/FileBarrierLedgerTests.fs` | .NET 테스트 | 파일 누락과 복원, 중복 이름, 게시 불확실성 및 거부 기본값 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 실제 앵커 서비스와 복구 절차는 별도 구현 |
| `tools/MeasurementHost/FilePublication.fs` | MeasurementHost 어셈블리; .NET 테스트 | 내구성 확인 전 의도 파일 보존, 임시 파일 flush와 무교체 이동, 디렉터리 flush 결과 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tools/MeasurementHost/FileAttemptStore.fs`; `tools/MeasurementHost/FileBarrierLedger.fs`; `tests/MeasurementHost.Tests/FilePublicationTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 게시 기본 구성 요소이며 호스트 자격과 경로 신뢰는 검증하지 않음 |
| `tests/MeasurementHost.Tests/FilePublicationTests.fs` | .NET 테스트 | 게시 충돌·불확실성·파일 저장소의 거부와 경로 검사 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 정식 실행에 앞선 파일 게시 시험 |
| `tools/MeasurementHost/FirstState.fs`의 부트스트랩 인계 대역 | .NET 테스트 | 예약과 CAS 확인 뒤 잠금 겹침, 복원 펜스 순서 | `tools/MeasurementHost/InitialChain.fs`; `tests/MeasurementHost.Tests/AnchorTests.fs`; `tools/verify.mjs` | 유지: 초기 사슬 시험과 연결하며 실제 플랫폼 연결은 별도 |
| `tools/MeasurementHost/FirstState.fs`의 `RootRegistry` 대역 | .NET 테스트 | 출력 루트 레코드 사슬과 앵커 머리 CAS | `tests/MeasurementHost.Tests/AnchorTests.fs`; `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 주입된 경로와 식별자만 검사하며 실제 등록은 비활성 |
| `tools/MeasurementHost/InitialChain.fs` | .NET 테스트 | 초기 등록부·장벽 레코드와 두 기준 해시의 대역 CAS | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/AnchorTests.fs`; `tools/verify.mjs` | 유지: 메모리 대역이며 실제 서비스와 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/AnchorTests.fs` | .NET 테스트 | 관찰자·서비스 CAS와 초기 사슬 대역의 장애 및 재시작 미해결 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 실제 신뢰 앵커와 별도 대역 시험 |
| `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | Windows 수동 시험 | 앵커와 복원 검증 모듈, `FirstState.fs`, `InitialChain.fs`, `OperatorAbort.fs`, `CollectionAdapter.fs`, `FormalAttempt.fs`, `FileAttemptStore.fs`, `FileBarrierLedger.fs`, `FormalPublication.fs`, `FormalRun.fs`, `FormalEvidence.fs`의 `inspectPublication`, `FormalRunner.fs`의 미완료 시도 허용 조건, `PlatformProbe.fs`의 Job·게시·잠금 고정 장치와 정리·CI 실행 가드, `PublishLockExperiments.fs`의 프로세스 핸들 정리 및 테스트 프로젝트의 임시 복사본을 변이해 거부 단언 확인 | 운영자 수동 실행 | 유지: 자동 검증과 별도 변이 시험 |
| `tools/MeasurementHost/AnchorContract.fs`, `AnchorProtocol.fs`, `CleanupBarrier.fs`의 등록부·복원 검증 모듈, `FirstState.fs` | MeasurementHost 어셈블리; .NET 테스트 | 앵커 계약과 최초 상태 증명·CAS 완료 확인 및 공유 복원 펜스 메모리 대역 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/AnchorTests.fs` | 유지: 실제 서비스와 정식 실행은 비활성 |
| `tools/MeasurementHost/OperatorAbort.fs` | MeasurementHost 어셈블리; .NET 테스트 | `gh164-formal-stop-v2` 운영자 중단 기록의 엄격한 직렬화와 메모리 중단 대역 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/OperatorAbortTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 메모리 대역이며 실제 명령, 저장소 게시와 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/OperatorAbortTests.fs` | .NET 테스트 | 운영자 중단 기록의 판독 거부, 권한, 무교체 게시, 장벽·복원 펜스 보존 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tests/MeasurementHost.Tests/FormalRunTests.fs`; `tools/verify.mjs` | 유지: 정식 실행 전 중단 기록 대역 검증 |
| `tools/MeasurementHost/CollectionAdapter.fs` | MeasurementHost 어셈블리; .NET 테스트 | 격리 경계와 수집 어댑터 계약, 실행기만 보유하는 Job 핸들 계약과 범위 핸들 놓기, 허용 환경, 스트림별 출력 상한, 비공개 검사용 원본 stdout·stderr(메모리 전용), 정리 확인과 다음 군 금지, 항상 거부하는 기본 경계 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tools/MeasurementHost/FormalPublication.fs`; `tests/MeasurementHost.Tests/CollectionAdapterTests.fs`; `tests/formal-publication-differential.fsx`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 가짜 경계 대역이며 실제 격리와 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/CollectionAdapterTests.fs` | .NET 테스트 | 가짜 경계·자식으로 인자, 환경, 시간 초과, 출력 상한, 범위 핸들 놓기, 정리 미확인과 기본 경계 거부 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 정식 실행 전 수집 어댑터 대역 검증 |
| `tools/MeasurementHost/FormalAttempt.fs` | MeasurementHost 어셈블리; .NET 테스트 | 한 시도의 장벽 검사, 시작 마커, 군별 `active`·`resolved` 게시와 수집 어댑터 조율, 군별 출력 검사 결과에 따른 다음 군 중지, Job 핸들 계약 검사, 운영자 중단 확인, 항상 거부하는 기본 원장과 저장소 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tools/MeasurementHost/FormalRun.fs`; `tests/MeasurementHost.Tests/FormalAttemptTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 메모리 대역이며 실제 게시, 증거 구성과 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/FormalAttemptTests.fs` | .NET 테스트 | 메모리 장벽 원장·저장소·경계로 게시 순서, 게시 실패·불확실·예외 시 중단, 정리 미확인 뒤 장벽 유지, Job 핸들 계약 거부, 운영자 중단과 기본값 거부 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tests/MeasurementHost.Tests/FormalRunTests.fs`; `tools/verify.mjs` | 유지: 정식 실행 전 시도 조율 대역 검증 |
| `tools/MeasurementHost/FormalRun.fs` | MeasurementHost 어셈블리; .NET 테스트 | 시작 전 계획 신원·군·metric 이름 공개 검사, 시도와 군별·전체 원본 출력 비공개 검사, 중단 기록 공개 검사, `run.stopped.json`(한 사유 `gh164-formal-stop-v1`, 두 사유 `gh164-formal-stop-v3`) 게시, 표본 뒤 증거 게시, 운영자 중단 확인 연결, 자동 중단과 운영자 중단이 함께 있을 때의 복구 판정, 항상 거부하는 기본 중단 저장소·결과 저장소·사후 검사와 운영자 중단 출처 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/FormalRunTests.fs`; `tests/MeasurementHost.Tests/FormalPublicationTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 메모리 대역이며 실제 게시, 중단 명령과 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/FormalRunTests.fs` | .NET 테스트 | 메모리 중단 저장소와 운영자 중단 대역으로 중단 기록 바이트, 게시 실패 시 보류, 운영자 중단 확인, 복구 공존 규칙과 기본값 거부 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tests/MeasurementHost.Tests/FormalPublicationTests.fs`; `tools/verify.mjs` | 유지: 정식 실행 전 실행기 연결 대역 검증 |
| `tools/MeasurementHost/FormalPublication.fs` | MeasurementHost 어셈블리; .NET 테스트; F# 스크립트 | 수집기 stdout의 collector 객체 정규화, `gh164-formal-samples-v1`·`gh164-formal-attempt-evidence-v1` 바이트 구성과 검증기 재확인, 원본 stdout·stderr 비공개 검사(NUL·BOM 보류 포함), 계획 신원 공개 검사, 중단 사유 규칙, `gh164-formal-stop-v1`·`v3` 기록 쓰기와 엄격한 판독 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tools/MeasurementHost/FormalRun.fs`; `tests/MeasurementHost.Tests/FormalPublicationTests.fs`; `tests/formal-publication-differential.fsx`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 순수 함수이며 실제 게시와 정식 실행은 비활성 |
| `tests/MeasurementHost.Tests/FormalPublicationTests.fs` | .NET 테스트 | 정규화, 파일 구성, 비공개 검사와 원시 바이트 보류, 군별 중지, 비공개 신원 거부, 중단 기록 공개 검사, v1·v3 중단 기록, 두 사유 복구, 표본·증거 게시 순서와 보류·기본값 거부 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1`; `tools/verify.mjs` | 유지: 정식 실행 전 게시 대역 검증 |
| `tests/formal-publication-differential.fsx` | F# 스크립트 | 원본 프로세스 기록에서 F# 정규화·파일 구성으로 계산한 유효성·표본·중단과 비공개 판정 | `tests/measurement-host-formal-publication-differential.test.mjs` | 유지: 실제 JS 차등 시험의 F# 쪽 |
| `tests/measurement-host-formal-publication-differential.test.mjs` | Node 테스트 | 보관 시도와 변형을 실제 `classifyGh51FormalAttempt`·`gh51PublicFindings`와 F# 경로로 계산해 비교 | `tools/verify.mjs` | 유지: 증거 계약이 요구하는 실제 JS 차등 시험 |
| `tests/MeasurementHost.Tests/BarrierTests.fs` | .NET 테스트 | 가짜 앵커와 불변 정리 장벽의 구조 및 장애 경계, Job 고정 장치 검증, `GH164_WINDOWS_JOB_EXPERIMENT=1`일 때만 실행하는 Windows Job 부모 종료 실험의 관측 출력과 임시 파일 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 정식 실행 전 정리 장벽 대역 검증 |
| `tests/MeasurementHost.Tests/LockTests.fs` | .NET 테스트 | 실험용 OS 잠금 경쟁과 보유자 종료 및 미검증 정책 거부 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 정식 잠금 신뢰 검증 전 실험 |
| `tests/MeasurementHost.Tests/PlatformExperiments.fs` | .NET 테스트 | 플랫폼 API 관찰, 게시 실패 및 프로세스 종료 시험의 임시 파일 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: 정식 게시 전 플랫폼 실험 |
| `tools/MeasurementHost/PlatformProbe.fs` | MeasurementHost 어셈블리; .NET 테스트 | 독점 생성, Windows 가드 삭제, Job과 게시·잠금 실험 및 고정 장치 검증 | `tools/MeasurementHost/MeasurementHost.fsproj`; `tests/MeasurementHost.Tests/PlatformExperiments.fs`; `tests/MeasurementHost.Tests/BarrierTests.fs`; `tests/MeasurementHost.Tests/PublishLockExperiments.fs`; `tests/MeasurementHost.Tests/ExperimentCleanupTests.fs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 테스트 전용 플랫폼 탐침 |
| `tests/MeasurementHost.Tests/PublishLockExperiments.fs` | .NET 테스트 | Windows 선택 실행 게시·flush·잠금 관측과 고정 장치 검증 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs` | 유지: CI와 기본 실행에서 실험 건너뜀 |
| `tests/MeasurementHost.Tests/ExperimentCleanupTests.fs` | .NET 테스트 | 정리 실패 보고와 실험 실행 가드 | `tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj`; `tools/verify.mjs`; `tests/MeasurementHost.Tests/auto-init-mutations.ps1` | 유지: 실험 고정 장치 검증 |
| `tests/MeasurementHost.Tests/linux_publication_probe.py` | Debian 수동 실험 | 파일·디렉터리 fsync와 무교체 게시 관찰 | `docs/gh-164-platform-experiment-results.md` | 유지: 기존 관찰의 별도 재현 절차; 자동 검증에 등록하지 않음 |
| `runtimes/threejs/benchmark-browser.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/benchmark-browser.mjs` | 유지: 브라우저 계측 코드 |
| `runtimes/threejs/benchmark-browser.mjs` | Node 호스트 | 래퍼 측정 JSON 파일 | `tools/run-phase2-benchmark.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `runtimes/threejs/benchmark-manual-hud.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/README.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-group.js`; `runtimes/threejs/gh51-runner-support.test.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/benchmark-manual-inventory.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/README.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-inventory-group.js`; `runtimes/threejs/gh51-runner-support.test.mjs` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/benchmark-manual.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/benchmark-browser.js`; `runtimes/threejs/benchmark-browser.mjs`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-group.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `tests/phase2-benchmark.test.mjs` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-asset-scope.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-asset-scope.test.js`; `runtimes/threejs/gh51-threejs.js` | 유지: 브라우저 계측 코드 |
| `runtimes/threejs/gh51-asset-scope.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-asset-tracker.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-asset-tracker.test.js`; `runtimes/threejs/gh51-threejs.js`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드 |
| `runtimes/threejs/gh51-asset-tracker.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-browser-runner.mjs` | Node 호스트와 브라우저 | 군 측정 JSON 및 출처 해시 | `tools/gh51-pilot.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs` (명령 인자); `tests/gh-194-runner-hash.test.mjs` (프로세스 실행) | 유지: 호스트와 페이지 계측 혼합 파일; AC-11 artifactPaths |
| `runtimes/threejs/gh51-collector.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-collector.test.js`; `runtimes/threejs/gh51-threejs.js` | 유지: 브라우저 계측 코드 |
| `runtimes/threejs/gh51-collector.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-group-checks.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-compare.js`; `runtimes/threejs/gh51-wrapper-compare.js`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-hud-compare.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-hud-compare.test.js`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-hud-compare.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-hud-group.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-inventory-group.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-runner-support.mjs` | Node 호스트 | 내보낸 함수 결과 또는 CLI 출력 | `docs/decisions/0006-measurement-host-compatibility.md`; `docs/spec/GH-164-measurement-host-migration.md`; `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-runner-support.test.mjs` | 유지: AC-11 artifactPaths; AC-11 runner import |
| `runtimes/threejs/gh51-runner-support.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-threejs.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드 |
| `runtimes/threejs/gh51-wrapper-compare.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-compare.test.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `runtimes/threejs/renderer.browser-test.js`; `tools/gh51-formal.mjs`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-observations.test.mjs`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-190-wrapper-applicability.test.mjs`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-wrapper-compare.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `runtimes/threejs/gh51-wrapper-group.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/renderer.browser-test.js` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-wrapper-logical.js` | 브라우저 페이지; 관련 Node 테스트 | UI 측정 객체 또는 비교 결과 | `runtimes/threejs/gh51-browser-runner.mjs`; `runtimes/threejs/gh51-wrapper-compare.js`; `runtimes/threejs/gh51-wrapper-group.js`; `runtimes/threejs/gh51-wrapper-logical.test.js`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs` | 유지: 브라우저 계측 코드; AC-11 artifactPaths |
| `runtimes/threejs/gh51-wrapper-logical.test.js` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/binding-index-comparison.mjs` | Node 테스트 보조 | 인덱스 비교 결과 | `tests/Morph.Core.Tests/Tests.fs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/fixtures/gh51-job/child.mjs` | 자식 Node 프로세스 | 테스트 프로세스·출력 | `tests/gh-51-job-runner.test.mjs` | 유지: Job 프로세스 검증 fixture |
| `tests/gh-28-benchmark.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-28-public-build.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-artifact-sizes.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-block-schedule.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-candidate-decision.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-clean-source.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-compiler-probe.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-environment.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-formal-summary.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-formal.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-input-hashes.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-job-build.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-job-runner.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-paired-summary.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-pilot-block.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tests/gh-51-job-build.test.mjs`; `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-pilot-fixed.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-pilot-plan.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-probe-runner.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-raw-samples.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-read-raw.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-registration-auth.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-registration.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-run-summary.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-side-cost-decision.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-threshold-plan.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-warm-pilot.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh-51-wrapper-record.mjs` | Node 테스트 보조 | 고정 wrapper 기록 객체 | `tests/gh-51-formal.test.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-51-formal-summary.test.mjs`; `runtimes/threejs/gh51-wrapper-compare.test.js`; `runtimes/threejs/gh51-wrapper-logical.test.js` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh30-capture.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `docs/evidence/gh-30/README.md` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/gh30-common-parse.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | 저장소 밖 직접 실행(미열거) | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tests/phase2-benchmark.test.mjs` | Node 테스트 | 테스트 결과와 임시 fixture | `tools/verify.mjs` | 유지: 단계 4까지 기존 회귀 테스트 사용 |
| `tools/check-gh51-public.mjs` | Node CLI | 공개 경로 검사 결과 | `tests/gh-164-public-files.test.mjs` (실제 JS 비교); 저장소 밖 CLI 호출자(미열거) | 유지: 보관 원본 비교 전환 및 삭제 전제 미충족 |
| `tools/gh-28-binding-benchmark.mjs` | Node CLI | 바인딩 표본 JSON | `tests/gh-28-benchmark.test.mjs`; `docs/benchmarks/gh-28/` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/gh-29-sharing-benchmark.mjs` | Node CLI | 공유 표본 JSON | `docs/benchmarks/gh-29/` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/gh51-formal-summary.mjs` | Node 호스트 라이브러리 | 정식 요약과 결정 객체 | `tools/summarize-gh51-formal.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/measurement-host-formal-runner-differential.test.mjs`; `tests/measurement-host-formal-series.test.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-formal-consumer.test.mjs`; `tests/gh-190-formal-matrix.test.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/gh51-formal.mjs` | Node 호스트 라이브러리 | 정식 실행 기록; 블록 JSONL 및 증거 | `tools/gh51-formal-summary.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-190-collector-reasons.test.mjs`; `tests/gh-190-frame-reasons.test.mjs`; `tests/gh-190-environment-state.test.mjs`; `tests/gh-190-attempt-validity.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-190-formal-matrix.test.mjs`; `tests/gh-190-attempt-samples.test.mjs`; `tests/gh-190-attempt-collectors.test.mjs`; `tests/gh-190-wrapper-provenance.test.mjs`; `tests/gh-190-wrapper-input-cost.test.mjs`; `tests/gh-190-wrapper-observations.test.mjs`; `tests/gh-190-wrapper-applicability.test.mjs`; `tests/gh-190-wrapper-identity.test.mjs`; `tests/gh-190-wrapper-verdict.test.mjs`; `tests/gh-190-process-state.test.mjs`; `tests/gh-190-collector-decode.test.mjs`; `tests/measurement-host-js-keys.test.mjs`; `tools/run-gh51-formal.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-formal-evidence.test.mjs`; `tests/measurement-host-formal-publication-differential.test.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-job-build.mjs` | Node 호스트 라이브러리 | Job 보조기 빌드 산출물 | `tests/gh-51-job-build.test.mjs`; Job 실행 테스트; `tests/gh-51-formal.test.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-51-job-runner.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-pilot-fixed.test.mjs`; `tests/gh-51-warm-pilot.test.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-job-process.mjs` | Node 호스트 라이브러리 | Job 격리 출력과 종료 증거 | `tools/gh51-pilot-process.mjs`; `tools/gh51-formal.mjs`; `tests/gh-51-job-runner.test.mjs`; `tests/gh-51-pilot-block.test.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-pilot-plan.mjs` | Node 호스트 라이브러리 | 예비 계획 JSON 바이트 | `tools/make-gh51-pilot-plan.mjs`; `tools/gh51-pilot.mjs`; `tests/gh-51-pilot-plan.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-164-pilot-generation-differential.test.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-pilot-process.mjs` | Node 호스트 라이브러리 | 프로세스 출력과 종료 증거 | `tools/gh51-pilot.mjs`; `tools/gh51-formal.mjs`; `tests/gh-51-pilot-block.test.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-pilot.mjs` | Node 호스트 라이브러리 | 블록 JSONL 및 프로세스 증거 | `tools/gh51-summary.mjs`; `tools/gh51-formal.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-190-collector-fixed.test.mjs`; `tests/gh-51-pilot-fixed.test.mjs`; `tests/gh-51-pilot-plan.test.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/run-gh51-pilot.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/gh51-public.mjs` | Node 호스트 라이브러리 | 공개 경로 검사 결과 | `tools/check-gh51-public.mjs`; `tests/gh-174-public-check.test.mjs`; `tests/measurement-host-formal-publication-differential.test.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/gh51-pilot.mjs`; `tools/gh51-warm-pilot.mjs`; `tools/run-gh51-formal.mjs`; `tools/run-gh51-pilot.mjs`; `tools/summarize-gh51-formal.mjs`; `tools/summarize-gh51-run.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/gh51-registration.mjs` | Node 호스트 라이브러리 | 등록 인증 증거 | `tools/gh51-pilot.mjs`; `tools/gh51-formal.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-pilot-block.test.mjs`; `tests/gh-51-registration-auth.test.mjs`; `tools/gh51-formal-summary.mjs`; `tools/run-gh51-formal.mjs`; `tools/run-gh51-pilot.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/gh51-summary.mjs` | Node 호스트 라이브러리 | 실행 요약 객체 | `tools/summarize-gh51-run.mjs`; `tools/gh51-warm-pilot.mjs`; `tests/gh-51-run-summary.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/gh-190-process-state.test.mjs`; `tests/measurement-host-evidence.test.mjs`; `tests/gh-194-provenance-keys.test.mjs`; `tests/measurement-host-pilot-report.test.mjs`; `tests/measurement-host-consumers.test.mjs`; `tests/measurement-host-block-evidence.test.mjs`; `tests/measurement-host-evidence-file.test.mjs`; `tests/measurement-host-evidence-pair.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs` | 유지: 기존 웜 계획의 summarizer 해시 고정·AC-16 실행 의존 및 JS 비교 기준 |
| `tools/gh51-warm-pilot.mjs` | Node 호스트 라이브러리 | 웜 예비 요약과 판정 후보 | `tools/summarize-gh51-warm-pilot.mjs`; `tests/gh-51-warm-pilot.test.mjs`; `tests/gh-174-warm-source.test.mjs`; `tests/gh-174-warm-files.test.mjs`; `tests/gh-174-warm-cli.test.mjs`; `tests/gh-164-offline-reference.test.mjs`; `tests/gh-164-fsharp-plan-create.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/measurement-host-js-keys.test.mjs`; `tests/gh-194-surrogate-matrix.test.mjs`; `tests/measurement-host-warm.test.mjs`; `tests/measurement-host-warm-format.test.mjs`; `tests/measurement-host-warm-rules.test.mjs`; `tests/measurement-host-warm-assembly.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs`; `tests/measurement-host-warm-statistics.test.mjs`; `tests/measurement-host-warm-settle.test.mjs`; `tests/measurement-host-warm-report.test.mjs`; `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/make-gh51-pilot-plan.mjs` | Node CLI | 예비 계획 JSON 파일 | `tools/run-gh51-pilot.mjs`; `tools/summarize-gh51-run.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/measure-gh51-timer-step.mjs` | Node 호스트와 브라우저 | 타이머 관측 JSON 표준 출력 | 저장소 밖 CLI 호출자(미열거); `docs/benchmarks/gh-51/` | 유지: 호스트와 페이지 계측 혼합 파일 |
| `tools/phase2-benchmark.mjs` | Node 호스트 라이브러리 | 검증 결과; raw JSONL; 통계 | `tools/gh51-pilot.mjs`; `tools/gh51-summary.mjs`; `tools/gh51-formal-summary.mjs`; `runtimes/threejs/gh51-browser-runner.mjs`; `tests/gh-51-artifact-sizes.test.mjs`; `tests/gh-51-block-schedule.test.mjs`; `tests/gh-51-candidate-decision.test.mjs`; `tests/gh-51-clean-source.test.mjs`; `tests/gh-51-environment.test.mjs`; `tests/gh-51-formal-summary.test.mjs`; `tests/gh-51-formal.test.mjs`; `tests/formal-runner-js-fixture.mjs`; `tests/gh-51-input-hashes.test.mjs`; `tests/gh-51-paired-summary.test.mjs`; `tests/gh-51-probe-runner.test.mjs`; `tests/gh-51-raw-samples.test.mjs`; `tests/gh-51-read-raw.test.mjs`; `tests/gh-51-registration.test.mjs`; `tests/gh-51-run-summary.test.mjs`; `tests/gh-51-side-cost-decision.test.mjs`; `tests/gh-51-threshold-plan.test.mjs`; `tests/measurement-host-jsonl.test.mjs`; `tests/measurement-host-lookup-working-set.test.mjs`; `tests/measurement-host-evidence-pair.test.mjs`; `tests/measurement-host-warm-consumer.test.mjs`; `tests/measurement-host-formal-consumer.test.mjs`; `tests/gh-190-formal-matrix.test.mjs`; `tests/measurement-host-consumers.test.mjs`; `tests/measurement-host-paired.test.mjs`; `tests/measurement-host-formal-progress.test.mjs`; `tests/measurement-host-formal-runner.test.mjs`; `tests/measurement-host-formal-runner-differential.test.mjs`; `tests/measurement-host-formal-series.test.mjs`; `tests/measurement-host-formal-report.test.mjs`; `tests/measurement-host-pilot-report.test.mjs`; `tests/measurement-host-offline-plan.test.mjs`; `tests/gh-194-surrogate-matrix.test.mjs`; `tests/phase2-benchmark.test.mjs` (동적 import); `tests/measurement-host-equivalence.test.mjs` (동적 import); `tools/gh51-formal.mjs`; `tools/gh51-pilot-plan.mjs`; `tools/gh51-pilot-process.mjs`; `tools/gh51-registration.mjs`; `tools/gh51-warm-pilot.mjs`; `tools/measurement-host-reference.mjs`; `tools/run-phase2-benchmark.mjs` | 유지: AC-11 artifactPaths; AC-11 runner import |
| `tools/run-gh51-formal.mjs` | Node CLI | 정식 실행 디렉터리 | `tools/gh51-formal-summary.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/run-gh51-pilot.mjs` | Node CLI | 예비 실행 JSONL과 증거 | `tools/gh51-summary.mjs` | 유지: AC-16 기존 계획·실행 경로 의존 |
| `tools/run-phase2-benchmark.mjs` | Node CLI | 측정 결과 JSON | `docs/benchmarks/gh-27/`; `tools/phase2-benchmark.mjs` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/summarize-gh51-formal.mjs` | Node CLI | 정식 요약 JSON 표준 출력 | `docs/benchmarks/gh-51/` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/summarize-gh51-run.mjs` | Node CLI | 요약 JSON 표준 출력 | `docs/benchmarks/gh-51/` | 유지: 호스트 이식 및 해당 동등성 검증 전 보존 |
| `tools/summarize-gh51-warm-pilot.mjs` | Node CLI | 웜 예비 요약 JSON 표준 출력 | `tools/gh51-warm-pilot.mjs` (summarizer 파일 해시 고정 및 검증); `tests/gh-51-warm-pilot.test.mjs`, `tests/gh-174-warm-cli.test.mjs` (비교 실행); `tools/MeasurementHost/Program.fs` (저장소 위치 확인) | 유지: JS 비교 기준과 과거 계획 출처 검증 의존성 |

[승인 시험](../tests/gh-174-warm-approval.test.mjs)은 이전에 `gh51-warm-pilot.mjs`를 포함한 JS 다섯 파일을 Git 시험용으로 읽었다. 현재는 같은 경로의 고정 fixture를 생성하며, [독립성 시험](../tests/gh-164-fixture-independence.test.mjs)이 실제 JS 파일 없이 승인 시험을 실행한다. [원본 출처 차등 시험](../tests/gh-174-warm-source.test.mjs)과 [공개 CLI 차등 시험](../tests/gh-174-warm-cli.test.mjs)은 계속 실제 JS 파일을 읽는다.

## 동적 호출과 입력 경계

- `runtimes/threejs/benchmark-browser.mjs`는 페이지에서 `benchmark-browser.js`를 동적 import한다. `playwrightPath`는 CLI 입력이며 외부 `playwright-core`를 가리킨다.
- `runtimes/threejs/gh51-browser-runner.mjs`는 workload와 group에 따라 `gh51-hud-group.js`, `gh51-inventory-group.js`, `gh51-wrapper-group.js`, `gh51-threejs.js`를 페이지에서 동적 import한다. `playwrightPath`와 브라우저 경로는 호출자가 제공한다. runner와 정적 import 폐쇄 및 artifact 목록은 AC-11에 따라 유지한다.
- `tools/gh51-pilot-plan.mjs`는 그룹별 `commands[group]`에 현재 Node, browser, Playwright와 브라우저 runner 인자를 기록한다. `tools/gh51-pilot.mjs`는 등록된 명령과 외부 파일 해시를 확인한다. `tools/gh51-formal.mjs`는 Node 실행 파일과 runner 경로를 확인하고 workload와 warmup을 덧붙인다.
- `tools/gh51-pilot-process.mjs`는 검증한 `commands[group]`의 file과 args를 셸 없이 실행한다. 테스트 주입 API와 고정되지 않은 계획은 임의의 호출자 입력을 허용하므로 모든 가능한 외부 실행 파일을 저장소의 파일 목록으로 열거할 수 없다. 정식 등록 실행의 입력과 실제 외부 해시는 계획과 실행 증거에 남는다.
- `tools/gh51-job-process.mjs`는 `dotnet`으로 저장소의 `tools/gh51-job-runner` 보조기를 실행한다. `tools/gh51-job-build.mjs`가 보조기를 빌드한다. 기존 C# 보조기는 유지한다.
- `tools/run-phase2-benchmark.mjs`는 명령 인자와 실행 설정으로 엔진 프로세스를 실행한다. `tests/gh30-capture.test.mjs`와 `tests/gh30-common-parse.test.mjs`는 `GODOT_BIN`이 가리키는 Godot를 실행한다. 외부 바이너리는 호출 환경에 따라 달라진다.
- `tools/gh51-registration.mjs`는 `gh api`로 공개 저장소의 계획 blob과 댓글을 읽는다. 테스트는 API 응답을 주입한다. `tools/gh51-warm-pilot.mjs`는 계획 커밋의 요약 코드와 파일 해시를 확인한다.
- `tools/gh51-pilot.mjs`와 `tools/gh51-formal.mjs`가 쓰는 블록 JSONL은 `tools/phase2-benchmark.mjs`의 raw reader를 거쳐 `tools/gh51-summary.mjs`와 `tools/gh51-formal-summary.mjs`가 소비한다. `tools/gh51-warm-pilot.mjs`도 `gh51-summary.mjs`의 블록 증거 reader를 거쳐 JSONL을 소비한다. `tools/summarize-gh51-run.mjs`, `tools/summarize-gh51-formal.mjs`, `tools/summarize-gh51-warm-pilot.mjs`는 그 결과를 출력한다. `docs/benchmarks/gh-51/`의 기존 계획과 결과는 호환성 검증 입력이다.

후속 PR은 파일의 새 호출 경로나 출력 소비자가 생기면 이 목록을 갱신한다. 외부에서 임의로 호출한 CLI나 사용자가 작성한 계획은 저장소 조사만으로 열거할 수 없다. 따라서 JS 삭제 PR은 대상 파일의 실제 소비자와 고정 입력 동등성을 다시 확인한다.

정식 보고서의 보관 소비 시험은 실제 JS `summarizeGh51FormalRun`과 F# `formal-report`를 비교한다. F#은 전체 시도 증거에서 프로세스 상태, 유효성·사유·중단, 표본, collector와 readiness 및 준비되지 않은 유효 시도의 문제를 독립 재계산한다. 지원하지 않는 collector 인코딩·깊이·형식, 비문자열 미확인 항목과 래퍼 비교 예외는 명시적으로 거부한다. 계획, 파일 해시·출처·등록·공개 경로와 그 밖의 context는 여전히 사전 검증 대상이며 파일 교체 경합 방지와 공개 CLI는 #174에 남는다.

웜 그룹·지표, fixture-hash와 warm-rules를 포함한 JSON 속성 조회는 UTF-16 키를 비교하고 중복 키의 마지막 값을 사용한다. 관련 변경은 [이슈 #194](https://github.com/gze1206/morph-ui/issues/194)에 연결한다.

## JS 삭제 전제조건 (진행 중)

## 계획별 요약 구현 매핑 (C 방식)

운영자는 계획별 승인 구현 매핑 방식을 선택했다. 기존 계획의 소스 커밋과 규칙은 그대로 보존하며, 기존 JS 재현과 사후 승인된 F# 재현을 같은 원계획의 실행으로 취급하지 않는다. 아래 표는 확인된 기존 계약과 아직 채워야 하는 승인 상태를 기록한다. F# 구현이나 매핑 항목이 승인되었다는 뜻은 아니다.

| 계획 | 원계획의 JS 출처 | 승인 매핑 상태 |
| --- | --- | --- |
| [pilot-2026-12-12-warm](benchmarks/gh-51/pilot-2026-12-12-warm.json) | `37a1066b6370ac944d7b8a482f2626010870683e`의 요약 코드 | 원래 JS 재현 계약 유지, F# 매핑 미등록 |
| [pilot-2026-12-12-warm60](benchmarks/gh-51/pilot-2026-12-12-warm60.json) | `086dcdaa7bbfb9362ba10ab1268cd2548f5f8820`의 요약 코드 | 원래 JS 재현 계약 유지, F# 매핑 미등록 |

[커밋된 매핑](../tools/measurement-host-approvals.json)은 계획 바이트의 SHA-256, 원래 JS 커밋, 플랫폼별 F# DLL SHA-256을 연결한다. 운영자의 커밋 또는 PR 승인으로 CI 산출물 해시를 등록하며, F# 항목은 사후 승인된 별도 재현이다. 누락·미승인·불일치는 공개 CLI가 종료 코드 1, 빈 stdout과 `unapproved-implementation`으로 거부한다. DLL 외 의존성과 재현 가능한 빌드는 이 해시만으로 인증하지 않으므로 승인 시 CI 빌드·소스 근거를 별도로 검토한다. 기존 JS 실행 경로와 실제 JS 차등 시험은 유지한다.

웜 요약 JS의 남은 소비자는 용도가 다르므로 다음과 같이 전환과 검증을 각각 추적한다. 이 표는 아직 삭제 승인이 아니다.

| 소비자 | 현재 의존과 남은 작업 | 증거 |
| --- | --- | --- |
| 예비 계획 생성 | 동기식 계획 생성이 웜 규칙과 정책 예열 수를 JS 모듈에서 읽는다. F# 경로로 바꾸려면 규칙 제공, 실패 방식과 동기 호출자의 호환성을 확인해야 한다. | [계획 생성기](../tools/gh51-pilot-plan.mjs), [웜 규칙 검사](../tests/measurement-host-warm-rules.test.mjs) |
| 정식 계획 검증 | 부수 비용 상한을 같은 JS 모듈에서 읽는다. F# 경로와 실제 정식 계획 검증의 허용·거부 결과를 비교해야 한다. | [정식 실행기](../tools/gh51-formal.mjs), [정식 시험](../tests/gh-51-formal.test.mjs) |
| 차등 시험과 verify | 호스트 시험은 실제 JS를 독립 비교 기준으로 가져오고 verify가 시험을 실행한다. 비교 대상을 호스트 자신으로 바꾸면 동등성 근거가 사라지므로 삭제 전 대체 기준과 보존 방식을 정해야 한다. | [CLI 비교](../tests/gh-174-warm-cli.test.mjs), [규칙 비교](../tests/measurement-host-warm-rules.test.mjs), [verify](../tools/verify.mjs) |
| 계획 출처와 공개 CLI | 호스트가 과거 계획의 JS 다섯 파일을 현재 작업 트리와 비교한다. 저장소 루트 탐색은 F# 프로젝트 파일을 사용한다. 호스트 코드는 계획 커밋에 묶이지 않으므로 과거 계획의 보증 계약을 결정하고 시험해야 한다. | [호스트 구현](../tools/MeasurementHost/Program.fs), [출처 비교 시험](../tests/gh-174-warm-source.test.mjs), [호스트 설명](../tools/MeasurementHost/README.md) |
| 문서·외부 소비자 | 저장소 사용자 지침은 F# CLI를 안내하지만 과거 산정 규칙은 JS 출처를 설명한다. 외부 사용자의 직접 import와 CLI 사용 여부는 알 수 없다. | [실행 절차](benchmarks/gh-51/README.md), [산정 규칙](benchmarks/gh-51/warm-pilot-candidates.md) |

| 전제조건 | 현재 상태 |
| --- | --- |
| 실제 소비자 전환 | [예열 실행 절차](benchmarks/gh-51/README.md)와 [후보 산정 지침](benchmarks/gh-51/warm-pilot-candidates.md)은 F# CLI를 안내한다. [CLI 시험](../tests/gh-174-warm-cli.test.mjs)은 이 사용자 명령을 실제 JS CLI와 비교하고, [verify](../tools/verify.mjs)와 [CI](../.github/workflows/verify.yml)가 이를 실행한다. 두 npm 패키지의 스크립트에는 웜 요약 CLI 호출이 없으며 저장소 밖 소비자는 확인하지 못했다. JS 모듈은 다른 계획·정식 실행 경로와 시험의 기준값으로 남아 있다. |
| 과거 계획 출처 | [F# 호스트](../tools/MeasurementHost/Program.fs)는 과거 계획의 요약 코드 출처 검증에 JS 파일을 사용한다. 저장소 위치 확인은 F# 프로젝트 파일을 사용한다. F# 호스트 코드 자체는 계획 커밋에 묶여 있지 않으므로 출처 계약을 대체·검증해야 한다. |
| 동등성 근거 | [웜 공개 CLI 시험](../tests/gh-174-warm-cli.test.mjs)은 격리된 Git 저장소에서 실제 JS와 파일·출력·거부를 비교한다. [runner 시험](../tests/gh-194-runner-hash.test.mjs)은 브라우저 대역을 사용해 실제 JS runner의 네 워크로드 fixture 해시를 비교한다. 지원 제한 및 실제 소비자 환경의 종단 간 결과는 추가 확인이 필요하다. |
| 알려진 제한 | [호스트 계약](../tools/MeasurementHost/README.md)은 표준 입력 8 MiB, 파일 16 MiB, JSON 깊이 256 제한을 명시한다. 웜 파일 입력의 일부 형식, Windows에서 대소문자 구분이 있는 비ASCII 문자·조합 문자·서로게이트 쌍이 포함된 정규화 경로, 공개 경로 검사의 비ASCII 개인정보·U+0130 및 링크·특수 파일은 거부한다. |

[오프라인 JS 기준 보관](gh-164-offline-js-reference.md)은 고정 커밋의 694개 파일과 Playwright core 패키지를 복원한다. 이 보관물은 실제 JS와 F#의 일부 정식 시도 비교를 보존한다. 보관물에는 Git 이력과 실제 브라우저 실행 환경이 없으므로 전체 재현이나 JS 삭제 전제의 완료를 뜻하지 않는다.

이 표의 남은 항목은 [#174](https://github.com/gze1206/morph-ui/issues/174)와 [#194](https://github.com/gze1206/morph-ui/issues/194)에서 검증한 뒤 갱신한다. 제한된 입력의 거부를 포함해 실제 소비자에게 필요한 계약이 확인되기 전에는 JS 삭제를 진행하지 않는다.

runner 해시 시험은 실제 JS runner를 실행하되 브라우저를 대역으로 교체한다. runner의 fixture 경로는 네 워크로드에 고정되어 있어 이 시험은 임의의 서로게이트 fixture 키를 주입하지 않는다. 동적 키의 서로게이트 비교는 별도 fixture-hash 시험에서 다룬다.

정식 F# 계획 검증 CLI와 생성기 fixture의 시험 소비자는 `tests/gh-164-fsharp-formal-schema.test.mjs`다. 같은 시험은 브라우저 경로가 제공되면 공개 생성 CLI도 호출한다. 공개 CLI의 저장소 외부 소비자는 확인할 수 없다.



루트 등록의 메모리 시험 대역은 준비된 기준값을 사용해 레코드 사슬과 앵커 머리 CAS를 검증한다. 실제 출력 루트 확인과 자동 초기화는 이 대역에 연결하지 않는다.

자동 초기화 시험 대역은 최초 상태 검사와 잠금 인계, 초기 사슬 게시 및 기준값 확인을 순서대로 연결한다. 검사 결과는 주입된 증거이며 실제 저장 범위의 완전성이나 내구성을 입증하지 않는다. 부분 상태와 중단은 자동 복구하지 않는다.

공개 경로 검사의 사용자 명령은 `dotnet run --project tools/MeasurementHost -- public-check-files <파일>...`이다. 벤치마크 안내 문서는 이 경로를 사용한다. 기존 `tools/check-gh51-public.mjs`는 실제 JS 차등 기준과 과거 소비자용으로 유지한다. [차등 시험](../tests/gh-164-public-files.test.mjs)은 실제 JS CLI와 F# CLI의 파일·출력·종료 상태를 비교하며, 16 MiB 초과와 지원하지 않는 Unicode 입력의 거부를 확인한다. 절대 경로 입력은 저장소 기준 상대 경로로 출력하며, 저장소 밖 경로와 개인정보가 포함된 상대 경로는 거부한다. 오류 문구와 지원 범위는 다르다. 정식 실측과 `fsharpSeries` 등록은 계속 비활성이다.

새 F# 예비 계획 생성 안내는 [측정 증거 안내](benchmarks/gh-51/README.md#새-f-예비-계획-생성)의 소비자다. [차등 시험](../tests/gh-164-pilot-generation-differential.test.mjs)은 실제 JS 계획 생성 함수와 F# 주입식 생성기의 웜 정책을 비교하며, 실제 브라우저 관측과 새 계열 승인을 대신하지 않는다. 기존 JS 생성기와 실행 절차는 유지한다.
