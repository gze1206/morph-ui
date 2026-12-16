# Babylon HUD 예제

이 예제는 Babylon.js 장면 위에 별도 Canvas 2D로 체력, 점수, 일시정지 메뉴와 버튼을 표시한다. [HUD 선언](hud.morph)은 공개 DSL로 작성한다. `main.mjs`가 UIL로 변환하고 상태와 클릭 이벤트를 연결한다.

저장소 루트에서 다음 명령을 실행한다.

```sh
npm ci --ignore-scripts --prefix public-playground
node tools/build-babylon-hud.mjs
python -m http.server 8000 --directory out/babylon-hud
```

브라우저에서 `http://localhost:8000`을 연다. Pause와 Resume은 메뉴 상태를 바꾼다. 예제의 Babylon.js 버전은 `public-playground/package-lock.json`에 고정한다. `main.mjs`의 번들에는 Babylon.js가 포함된다. Babylon.js의 Apache-2.0 라이선스는 빌드 결과의 `BABYLON-LICENSE.md`에 포함한다. 이 예제는 데모이며 키보드 포커스와 스크린리더 지원은 제공하지 않는다.

부모 요소의 캡처 단계에서 포인터를 논리 좌표로 변환한다. 버튼이 처리한 입력은 Babylon에 전파하지 않는다. 나머지 포인터 입력은 게임 캔버스에 전달한다. 창 크기 변경 시 캔버스의 표시 크기와 backing store를 갱신한다. DPR만 바뀌는 환경에서는 호스트가 DPR 변경을 관찰해 `resize()`를 다시 호출해야 한다. 안전 영역·정수 배율·배포 계약은 [Canvas 백엔드 문서](../../runtimes/canvas/README.md)를 따른다.

브라우저 검증은 `node --test public-playground/babylon-hud.test.mjs`로 실행한다. Chromium이 필요하다. `MORPH_CHROMIUM_PATH`로 브라우저 실행 파일을 지정할 수 있다.

## 탐색 측정(사전 등록 아님)

다음 값은 2026-12-17에 직접 측정했다. Windows 10.0.26300, Ryzen 7 3700X, Microsoft Edge 159.0.4402.55, SwiftShader, 640×360, DPR 1에서 실행했다. 각 군은 60 프레임 예열 후 300 프레임을 세 번 실행했다. 원시 표본, 실행 시각과 번들 해시는 [exploratory-results.json](exploratory-results.json)에 있다. 글꼴 준비 처리 수정 전의 미커밋 변경이 있는 상태에서 측정했으므로 원시 파일의 `sourceRevision`만으로 소스를 재현할 수 없다.

| 지표 | morph-ui + Babylon | Babylon GUI 직접 구현 |
| --- | --- | --- |
| 프레임 CPU p50 / p95 (ms, 실행별) | 0.1 / 0.2, 0.1 / 0.3, 0.1 / 0.4 | 0.1 / 0.4, 0.1 / 0.3, 0.1 / 0.2 |
| 시작 시간 (ms, 실행별) | 863.1, 548.3, 519.1 | 555.6, 742.6, 609.1 |
| JS 번들 크기 (바이트, 비압축) | 10,982,429 | 11,865,217 |
| 표본에 남은 JS 할당량 (바이트, 실행별) | 49,216, 0, 50,124 | 33,468, 33,048, 33,040 |

프레임 시간은 `performance.now()`로 `scene.render()`와 해당하는 UI 그리기 호출을 감싼 CPU 시간이다. GPU 완료 시간은 포함하지 않는다. 시작 시간은 탐색 시작부터 예제 준비까지다. 할당량은 Chrome DevTools Protocol의 샘플링 힙 프로파일에서 살아 있는 표본의 합이다. 총 할당량이나 프레임당 할당량이 아니다. 샘플 0은 무할당 증거가 아니다. 캐시는 브라우저 기본 동작을 사용했다. 군 순서는 교대하지 않았다.

두 구현은 같은 장면과 HUD 내용을 목표로 하지만 픽셀, 글꼴 정렬, 입력과 메뉴 상태의 동등성을 아직 검증하지 않았다. 이번 수용 기준은 탐색 측정과 원시 표본·조건 기록이다. 정식 GH-51 경로는 계획 사전 등록, 교대 실행과 동등성 검증을 요구하며 이 측정은 그 조건을 충족하지 않는다. 탐색 측정과 원시 표본·조건 기록 여부는 확인할 수 있다. 이 결과로 정식 성능 판정이나 성능 우열을 결론 내리지 않는다. 브라우저 계측과 적합성 경로를 준비한 뒤 고정 커밋에서 정식 측정을 다시 해야 한다. 재현 명령은 `node tools/measure-babylon-hud.mjs`이며 `MORPH_CHROMIUM_PATH`로 브라우저를 지정한다.
