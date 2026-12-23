# GH-164 — 오프라인 JS 기준 보관

## 목적과 범위

이 보관물은 [ADR 0007](decisions/0007-measurement-js-retirement.md)의 첫 단계다. 테스트는 네트워크 없이 고정된 JS 소스와 입력을 복원한다. 테스트는 보관 JS, 현재 JS와 F# 결과를 비교한다. 이 PR은 기존 파일을 삭제하지 않는다.

## 보관 내용

- 원본 커밋: `ec20b5d7cb738023378ae888cb223276e56ba537`.
- [소스 TAR.GZ](../tests/fixtures/measurement-host/js-reference/ec20b5d.tar.gz): SHA-256 `01d2b809f828fe42908319ed1445e799b7d0ea38376cf9f12918309b4b31d7ae`, 4,624,933바이트.
- [목록](../tests/fixtures/measurement-host/js-reference/manifest.json): TAR.GZ의 일반 파일 694개에 경로, 바이트 수와 SHA-256을 기록한다. 목록 자체의 SHA-256은 `c5ae3cd7dd5938cdc73500f40b74c230d5f98bd0699c775ea961ca0ac43dd03a`이다.
- [Playwright core 1.56.1 패키지](../tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz): SHA-256 `fa648e5442796d4160c68dcfc3914ed5224f147852264993e6376e29f0228238`. 테스트는 TAR.GZ에 들어 있는 `public-playground/package-lock.json`의 SHA-512 무결성 값과도 비교한다. 패키지의 라이선스는 원본 패키지 안에 있다.
- [고정 기대값](../tests/fixtures/measurement-host/js-reference/formal-expected.json): Node 22.14.0의 실제 보관 JS로 만든 정식 시도 12개의 입력 SHA-256, stdout 바이트·SHA-256, stderr와 종료 코드를 기록한다. 입력은 보관된 정식 계획과 cold 증거 여섯 순서다. 각 순서에는 원본과 첫 프로세스 `not-run` 변형이 있다.

TAR.GZ는 `git -c core.autocrlf=false -c core.eol=lf archive`로 원본 커밋의 `tools`, `runtimes/threejs`, `tests/fixtures/phase2`, `tests/fixtures/uil-v1`, `tests/fixtures/inventory`, `games/assets/ui`, `games/assets/items`, `docs/benchmarks/gh-51`, `global.json`, `mise.toml`, `public-playground/package-lock.json`을 보관한다. TAR.GZ는 해당 경로의 동적 import 대상과 계획·증거에 사용되는 파일도 포함한다. [목록](../tests/fixtures/measurement-host/js-reference/manifest.json)은 이 범위의 모든 일반 파일을 나열한다. 이 목록 밖의 도구가 필요하면 파일을 보관했다고 가정하지 않는다.

## 복원과 검증

개발자는 Node 22.14.0, .NET SDK 11.0.100과 gzip을 지원하는 `tar`를 설치한다. 개발자는 저장소 루트에서 F# 호스트를 빌드한다. 개발자는 다음 시험을 실행한다.

```sh
dotnet build tools/MeasurementHost/MeasurementHost.fsproj
node --test tests/gh-164-offline-reference.test.mjs
```

시험의 [복원기](../tools/gh164-offline-reference.mjs)는 빈 임시 디렉터리만 받는다. 복원기는 고정된 목록과 TAR.GZ의 SHA-256을 추출 전에 확인한다. 복원기는 해시를 확인한 바이트를 `tar`의 표준 입력으로 전달한다. 복원기는 추출된 파일 각각의 크기·SHA-256과 파일 수를 검사한다. 복원기는 Playwright 패키지도 확인한 바이트로 로컬 `node_modules`에 푼다. 테스트는 네트워크를 호출하지 않는다. 변경된 TAR.GZ와 비어 있지 않은 대상 디렉터리는 거부한다.

테스트는 실제 보관 JS와 현재 JS의 계획 바이트·거부 및 웜 규칙을 비교한다. 테스트는 보관 JS, 현재 JS와 F#의 정식 시도 결과를 여섯 순서와 두 상태에서 비교한다. 테스트는 입력과 출력 해시·stdout·stderr·종료 코드를 고정 기대값과 대조한다. 첫째와 여섯째 순서의 시간 초과, 누락된 프로세스 상태·종료 정리·격리·고정 증거 변형도 보관 JS와 현재 JS 및 F#을 비교한다. JS 문자열 변환 예외에는 F#의 명시적 `invalid-input` 거부를 확인한다. 기존 JS 차등 시험도 그대로 실행한다.

## 아직 남은 재현 범위

TAR.GZ는 `.git` 이력, Node 실행 파일, .NET SDK, 운영체제와 실제 브라우저 실행 파일을 담지 않는다. 따라서 이 보관물만으로 과거 계획 커밋의 Git 원본 검사나 전체 브라우저 실행을 오프라인에서 재현할 수 있다고 주장하지 않는다. 원본 커밋이 로컬 Git 저장소에 있으면 `node tools/gh164-verify-reference-source.mjs`가 694개 파일의 Git blob 해시를 원본 트리와 비교한다. 이 검사는 해당 커밋이 없는 얕은 복제본에서는 실행할 수 없다. Playwright core는 보관하지만 정확한 브라우저 바이너리와 Windows Job 실행 환경은 별도 확보·검증이 필요하다. 새 F# 계획 생성기와 실행기는 아직 없다. 이 항목을 해결하고 [삭제 전제 표](gh-164-js-retirement-proposal.md#삭제-전제-표)를 충족하기 전에는 기존 JS를 삭제하지 않는다.
