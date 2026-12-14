# 기여 안내

morph-ui는 실험 단계이고 한 사람이 관리한다. UIL 형식, 공개 DSL과 백엔드 계약이 아직 바뀔 수 있다.

## 라이선스

이 저장소는 Apache License 2.0(`LICENSE`)과 Caffeineware License(`LICENSE-CAFFEINEWARE`) 중 하나를 골라 쓰는 이중 허용이다. PR을 보내면 그 기여물을 두 라이선스 모두의 조건으로 제공하는 데 동의한 것으로 본다. 제3자 코드나 에셋을 넣을 때는 출처와 라이선스를 PR에 적고, 에셋은 `games/assets/PROVENANCE.md`처럼 출처 문서를 함께 둔다.

## 이슈

- 버그: 재현 입력(F# 소스, 공개 DSL, UIL JSON), 기대 동작과 실제 동작, 대상 엔진과 버전(Godot, Three.js, Unity), .NET·Node.js 버전을 적는다.
- 기능 제안: [UIL v1 문서](docs/uil-v1.md)의 엔진별 기능 표와 알려진 한계를 먼저 확인한다. 필요한 게임 UI 요구를 함께 적는다.
- 보안 문제는 이슈로 올리지 않는다. [SECURITY.md](SECURITY.md)를 따른다.

## 변경 전 확인

`mise.toml`의 .NET SDK와 Node.js가 필요하다. 저장소 루트에서 다음이 통과해야 한다.

```sh
mise exec -- node tools/verify.mjs
```

- Godot 4.5.1이 없으면 `--skip-godot`을 붙인다. CI도 이 옵션으로 실행한다. Godot 런타임을 바꿨으면 Godot을 `PATH`의 `godot`이나 `GODOT_BIN`으로 주고 옵션 없이 실행한다.
- 공개 플레이그라운드를 바꿨으면 [공개 플레이그라운드 문서](public-playground/README.md#자동-검증과-메모리-표본)의 브라우저 테스트를 실행한다. 이 테스트는 Playwright Chromium 설치나 `MORPH_CHROMIUM_PATH` 지정이 필요하고, 위 검증 명령에는 들어 있지 않다.
- Unity EditMode와 Three.js 브라우저 검증은 [Unity 런타임 문서](runtimes/unity/README.md)와 [Three.js 런타임 문서](runtimes/threejs/README.md)의 절차를 따른다.
- 성능에 영향을 주는 변경은 측정 조건과 실측 결과를 함께 남긴다. 예시나 시뮬레이션 값을 성능 개선 수치로 적지 않는다.

## 커밋과 PR

- 커밋 메시지는 `종류(범위): 한국어 요약 (#이슈)` 형식이다(예: `docs(runtime): Godot 실행 예를 고친다 (#12)`). 종류는 `feat`, `fix`, `docs`, `test`, `perf`, `refactor`, `chore`를 쓴다.
- PR 하나에는 한 가지 목적만 담는다. 관련 이슈가 있으면 본문에 `Closes #번호`를 적는다.
- 문서와 주석은 평서체(`-다`)로 쓴다.
- `AGENTS.md`와 `.github/noru-harness.json`은 관리자가 쓰는 에이전트 작업 규칙과 설정이다. 외부 기여에는 이 규칙이 필요하지 않다.
