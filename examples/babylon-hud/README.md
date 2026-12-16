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
