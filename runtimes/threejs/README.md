# Three.js UIL 런타임

저장소 루트에서 `python3 -m http.server 8000`을 실행하고 `http://localhost:8000/runtimes/threejs/?uil=sample.json&watch=1`을 연다. `uil`은 페이지 기준 JSON 경로이며 `watch=1`은 400ms마다 변경을 확인한다. 다른 출처는 CORS를 허용해야 한다.

임베드는 `import { mountUil } from './renderer.js'`로 불러 `mountUil(container, {url, watch: true})` 또는 `mountUil(container, {document})`를 호출한다. 반환 객체의 `setDocument(document)`, `refresh()`, `dispose()`를 사용할 수 있다. `fontFamily` 옵션으로 캔버스 글꼴을 지정할 수 있으며 호스트는 마운트 전에 웹 글꼴 로딩을 완료해야 한다. 클릭은 `window`에 `uil-event`를 발행하며 `event.detail`에 `id`와 `event`가 있다.

반환 객체의 `setState({gold: 10, hpRatio: 0.5})`는 상태를 병합하고 영향을 받는 바인딩만 갱신한다. `getState()`는 현재 상태의 복사본을 반환한다. `bind.text`는 `{gold}`를 상태 값으로 치환하고, `bind.width`는 상태 비율로 너비를 조절하며, `bind.visible`은 노드와 자식의 표시 여부를 정한다. `bind.image`는 상태 키가 가리키는 경로로 이미지를 바꾸며 값이 없거나 로드에 실패하면 `style.image` 또는 배경색으로 대체한다. 경로는 `assetBase` 기준이며 `imageSlice`와 `imageTint`가 적용된다. 상태는 문서가 갱신되어도 유지한다. 기본 실행 화면에서는 `window.uilRuntime`으로 같은 API를 제공한다.

`style.image`는 `assetBase` 옵션 기준의 이미지 경로다. `style.imageSlice`에 원본 픽셀 단위 `[left, top, right, bottom]`을 지정하면 9-slice로 표시하며, `style.imageTint`는 색을 곱한다. 이미지 로드가 실패하면 배경색을 유지한다. 이미지에는 최근접 필터를 적용한다.

`cd runtimes/threejs && npm test`로 로더를 검사한다. Three.js 0.170.0을 `vendor`에 포함하며 라이선스는 `vendor/LICENSE`에 있다.
