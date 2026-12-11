# Three.js UIL 런타임

저장소 루트에서 `python3 -m http.server 8000`을 실행하고 `http://localhost:8000/runtimes/threejs/?uil=sample.json&watch=1`을 연다. `uil`은 페이지 기준 JSON 경로이며 `watch=1`은 400ms마다 변경을 확인한다. 다른 출처는 CORS를 허용해야 한다.

임베드는 `import { mountUil } from './renderer.js'`로 불러 `mountUil(container, {url, watch: true})` 또는 `mountUil(container, {document})`를 호출한다. 반환 객체의 `setDocument(document)`, `refresh()`, `dispose()`를 사용할 수 있다. `fontFamily` 옵션으로 캔버스 글꼴을 지정할 수 있으며 호스트는 마운트 전에 웹 글꼴 로딩을 완료해야 한다. 클릭은 `window`에 `uil-event`를 발행하며 `event.detail`에 `id`와 `event`가 있다.

반환 객체의 `setState({gold: 10, hpRatio: 0.5})`는 상태를 병합하고 영향을 받는 바인딩만 갱신한다. `getState()`는 현재 상태의 복사본을 반환한다. `bind.text`는 `{gold}`를 상태 값으로 치환하고, `bind.width`는 상태 비율로 너비를 조절하며, `bind.visible`은 노드와 자식의 표시 여부를 정한다. `bind.image`는 상태 키가 가리키는 경로로 이미지를 바꾸며 값이 없거나 로드에 실패하면 `style.image` 또는 배경색으로 대체한다. 경로는 `assetBase` 기준이며 `imageSlice`와 `imageTint`가 적용된다. 상태는 문서가 갱신되어도 유지한다. 기본 실행 화면에서는 `window.uilRuntime`으로 같은 API를 제공한다.

`setDocument(document)`가 성공하면 그 전에 시작한 URL 갱신 응답을 폐기한다. 이후 시작한 URL 갱신은 다시 문서를 교체할 수 있다. 검증에 실패한 교체는 활성 트리와 그 상태를 유지한다.

`events`를 선언하면 객체여야 하고, `events.click`을 선언하면 문자열이어야 한다. 이전에 수용하던 `events: []`, `events: null`, `events: {click: null}`은 이제 `Invalid UIL: events` 오류로 거부한다. `events` 생략은 허용하며, 빈 클릭 문자열은 클릭 대상을 만들지 않는다.

`style.image`는 `assetBase` 옵션 기준의 이미지 경로다. `style.imageSlice`에 원본 픽셀 단위 `[left, top, right, bottom]`을 지정하면 9-slice로 표시하며, `style.imageTint`는 색을 곱한다. 이미지 로드가 실패하면 배경색을 유지한다. 이미지에는 최근접 필터를 적용한다.

## 호스트 씬에 UIL 객체 붙이기

`buildUil`은 UIL을 검증하고 자체 캔버스나 렌더러 없이 호스트 씬에 추가할 `THREE.Group`을 만든다. UIL 텍스트에는 브라우저의 2D 캔버스를 사용한다.

```js
import {buildUil} from './renderer.js';

const ui = buildUil(uilDocument, {
  state: {hp: 100},
  resolveAsset: path => assetUrls.get(path) ?? null,
  onChange: () => requestRender(),
});
renderer.localClippingEnabled = true;
scene.add(ui.root);
requestRender();

const health = ui.getObjectByUilId('hud/i0/nhealth/nhealth-fill');
ui.updateState({hp: 75, hpRatio: 0.75});
requestRender();

const click = ui.pick(raycaster);
if (click) handleUiEvent(click.id, click.event);
// 화면을 닫을 때 호출한다.
ui.dispose();
```

좌표는 루트의 로컬 XY 평면에서 오른쪽이 +X, 아래쪽이 +Y다. 호스트가 카메라, 루트 변환, 렌더링 시점을 정한다. ID 조회는 해당 노드의 배경·입력 메시를 반환하고, ID가 없으면 `undefined`를 반환한다. `pick(raycaster)`는 가시성과 조상 클리핑을 적용하고 가장 위의 클릭 대상에서 `{id, event}`를 반환한다. 대상이 없으면 `null`을 반환한다.

상태는 호스트가 관리한다. `updateState(snapshot, keys)`에는 현재 상태 전체와 선택적으로 변경 키를 전달한다. 이전 키를 지웠으면 변경 키에도 넣는다. 변경 키를 생략하면 모든 바인딩을 다시 확인한다.

`resolveAsset(path, id)`는 정적 이미지와 이미지 바인딩에 모두 적용한다. URL 또는 URL 문자열을 반환하고, 에셋을 허용하지 않으면 `null`을 반환한다. 생략할 경우 기존 `assetBase` 경로 해석을 쓴다. `onDiagnostic`에는 이미지 실패(`kind: 'image'`, `id`, `url`, `error`), 텍스트 잘림(`kind: 'text-clip'`, `id`), 미지원 이벤트(`kind: 'unsupported-event'`, `id`, 이벤트 선언 키 `event`)가 전달된다. 비동기 이미지가 표시되면 `onChange()`를 호출한다.

`dispose()`는 루트를 부모에서 떼고 빌더가 만든 메시, 머티리얼, 지오메트리와 텍스처를 정리한다. 반환된 메시의 리소스 수명은 빌더가 관리한다.

## 정적 래퍼 평탄화

`buildUil`과 `mountUil`은 `flattenStaticWrappers: true`를 받는다. 기본값은 꺼짐이다. 이 옵션을 켜면 루트 아래에서 자식이 있고 위치만 전달하는 패널의 투명 메시를 생략한다. 비어 있지 않은 스타일, 텍스트, 바인딩, 이벤트, 클립이나 인식할 수 없는 속성이 있는 패널은 기존 방식으로 생성한다.

자식의 절대 좌표, 그리기 순서, 클립, 가시성과 클릭 동작은 유지한다. 생략한 래퍼도 `getObjectByUilId(id)`로 처음 조회하면 투명 메시를 생성하고 이후 같은 객체를 반환한다. 모든 래퍼를 조회하면 빌더가 생략했던 메시를 모두 생성한다.

## 검증

`cd runtimes/threejs && npm test`로 로더와 객체 수명주기를 검사한다. 브라우저 검증은 저장소 루트에서 `python -m http.server 8000`을 실행하고 `http://localhost:8000/runtimes/threejs/renderer.browser-test.html`을 연다. 포커스 검증은 기본 경로와 평탄화 경로에서 한 번씩 `INPUT` 안내를 표시한다. 각 안내에서 30초 안에 Tab을 눌러 포커스가 Before UIL에서 After UIL로 이동하는지 확인한다. 결과에 모든 항목의 `PASS`가 표시되면 검증이 끝난다.

Playwright Core로 실제 WebGL과 Tab 입력을 자동 검증하는 명령과 실행 결과는 [2단계 Three.js 검증 기록](../../docs/phase2-threejs-validation.md)에 있다.

Three.js 0.170.0을 `vendor`에 포함하며 라이선스는 `vendor/LICENSE`에 있다.

## GH-51 Three.js 수집기

`node runtimes/threejs/gh51-browser-runner.mjs <브라우저 실행 파일> <playwright-core index.mjs> <새 출력 파일>`은 실제 WebGL 렌더러로 공통 inventory 24·100, HUD 상태 변경 두 단계, 유효·무효 교체를 실행한다. HUD 패치는 공통 `phase2/replay.json`에서 읽고 교체는 공통 `uil-v1/replacement.json`을 사용한다. 기존 파일은 덮어쓰지 않는다. 이 명령은 실행 연결을 확인하는 단계이며 사전 등록·군 교대·원시 표본 보관을 수행하지 않는다.

inventory 24·100의 `prepare-ms`는 fixture 읽기 시작부터 추적한 이미지 요청의 완료까지이며 호스트 생성은 제외한다. 읽기는 `cache: 'no-store'`로 로컬 서버에 매번 요청하고, 같은 구간 안에서 `read-ms`(응답 본문 수신과 UTF-8 디코드), `parse-ms`(JSON 역직렬화), `build-ms`(UIL 트리 구성), `asset-wait-ms`를 나눠 기록한다. 로컬 HTTP 서버를 거치므로 `read-ms`는 디스크·OS 파일 캐시와 서버 상태의 영향을 받는다. 이 기록에는 `prepareStart: 'fixture-read'`를 남기며 `prepare-ms`는 네 하위 구간의 합, `first-draw-ms`는 `prepare-ms`와 `frame-ms`의 합과 같다. HUD와 교체 fixture는 미리 읽으며 해당 첫 표시는 기록하지 않는다. `first-draw-ms`는 같은 읽기 시작부터 첫 `renderer.render` 및 WebGL `finish` 완료까지다. `update-cpu-ms`는 상태 변경 또는 교체 호출만 감싸고, 이미지 요청이 끝난 뒤의 `frame-ms`는 별도 `render`와 `finish` 시간이다. 무효 교체는 렌더링하지 않아 프레임 시간이 해당 없다. `nodes`는 Three.js 객체 수이며 UIL 노드 수와 같다고 가정하지 않는다. `draws`는 마지막 프레임의 렌더 호출 수다. 브라우저 관리 할당과 최대 메모리는 이 수집기에서 관측하지 못한다.

격리된 페이지에서 `TextureLoader.load`를 임시 관찰해 요청과 실패 콜백 안에서 시작한 폴백 요청이 모두 끝날 때까지 기다린다. 10초 안에 끝나지 않으면 실행은 실패한다. 각 준비·갱신·교체 단계의 요청 성공·실패와 진단을 별도로 기록한다. 공통 재생이 의도한 inventory 누락 이미지와 교체 fixture의 누락 이미지는 해당 노드 ID와 URL이 일치할 때만 예상된 진단으로 표시한다. 진단이 없던 실패 요청이나 일치하지 않은 진단은 예상 밖 실패로 남긴다. 교체 fixture는 `games/assets`를, inventory와 HUD는 `runtimes`를 에셋 기준으로 사용한다.

요청 완료는 필수 에셋과 폴백의 올바른 표시를 보장하지 않는다. 이미지 디코드나 GPU 텍스처 업로드가 첫 렌더에서 발생하면 프레임 구간에 포함될 수 있다. `asset-wait-ms`는 각 단계에서 이미지 요청 완료를 기다린 시간이며 `prepare-ms`에 포함된다. 로컬 HTTP와 브라우저 캐시 상태에 따라 달라지므로 구성 비용과 나눠 해석한다. 대기 대상은 `TextureLoader.load`로 시작한 요청뿐이다. 다른 로더, 직접 만든 `Image`, 캔버스 텍스트의 글꼴 로딩은 기다리지 않으며, 늦게 적용된 글꼴은 첫 프레임 텍스트를 바꿀 수 있다. 해석기에서 요청 전에 거부한 경로는 이미지 진단으로 기록한다. 다른 코드가 같은 페이지에서 동시에 로더를 바꾸는 사용은 지원하지 않는다.

이 수집기는 본 측정 준비 상태가 아니다. 필수 에셋·폴백의 표시 결과, 시각·이벤트 적합성, 수작업 대조 경로, 사전 등록과 독립 프로세스 실행을 확인한 후 본 측정에 사용한다. 짧은 브라우저 실행은 기능 확인이며 성능 결과가 아니다.

inventory 첫 상태와 교체 전 상태는 공통 재생에서 가져온다. HUD는 빈 상태로 준비하고 재생의 상태 단계를 순서대로 갱신한다. 실행기는 교차 출처 격리 헤더를 설정하고 격리 여부와 반복 관찰한 타이머의 최소 양수 간격을 기록한다. 각 시간 값은 이 추정 간격보다 짧은지 함께 표시하며 간격을 얻지 못하면 판정은 null이다. 추정 간격은 계측 잡음 전체를 뜻하지 않는다. 실행기 제한 시간은 120초이며 브라우저 실행 자체의 제한은 30초다.

렌더러의 antialias와 alpha는 `mountUil`과 같고 그리기 버퍼는 보존하지 않는다. 픽셀 비율은 1로 고정한다. 직접 장면에 트리를 설치하므로 `mountUil`의 입력과 포커스 연결은 포함하지 않는다. WebGL `finish`는 합성이나 화면 표시 완료를 뜻하지 않는다. 각 작업은 한 페이지에서 순서대로 실행되므로 JIT와 캐시 상태가 공유된다. 이 출력은 AC-16 원시 표본이 아니며 후속 실행기에서 단위·군·블록·캐시를 연결해야 한다.

## GH-51 래퍼 수작업 대조

`gh51-browser-runner.mjs`의 넷째 인자에 `pass-off`, `pass-on`, `manual-optimized` 중 하나를 주면 공통 래퍼 fixture의 해당 군만 새 브라우저 프로세스에서 실행한다. 두 패스 군은 같은 `buildUil` 코드에서 `flattenStaticWrappers`만 달리하고 수작업 군은 독립 Three.js 경로를 쓴다. 수작업 경로는 두 사각형이 하나의 지오메트리를 공유하고 각각의 머티리얼을 사용하며 클릭은 직접 좌표로 판정한다. 이 fixture에는 이미지 에셋과 텍스트가 없다. 각 군은 같은 뷰포트·초기 가시 상태와 공통 클릭·상태 재생을 사용한다.

래퍼 군의 `prepare-ms`는 fixture를 읽은 뒤 `buildUil` 또는 수작업 구성 호출부터 재며 `prepareStart: 'object-build'`를 남긴다. 같은 이름이라도 inventory 수집기의 `prepare-ms`와 구간이 다르므로 두 수집기의 값을 서로 비교하지 않는다. `compareWrapperGroups`의 `intervals` 검사는 세 군의 시작점이 같지 않으면 실패한다. 수작업 경로는 UIL 입력을 쓰지 않는다. 그래서 이 수집기는 군 간 비교에 객체 구성부터의 구간을 쓰고, 두 MorphUI 군의 fixture 읽기(`cache: 'no-store'`, 본문 수신과 UTF-8 디코드)와 JSON 역직렬화를 `read-ms`, `parse-ms`로 따로 기록한다. 이 두 값은 `prepare-ms`에 들어가지 않는다. 수작업 군은 두 지표를 `notApplicable`에 이유와 함께 남긴다. 이는 누락(`missing`)이 아니며, 원시 표본으로 옮길 때 `status: 'not-applicable'`과 그 이유가 된다. 수작업 군의 수집기 프로세스도 뷰포트와 루트 ID를 얻으려고 fixture를 읽지만, 계측 구간 전에 끝나고 수작업 경로는 그 문서를 쓰지 않는다.

이 규칙은 `pass-off`와 `pass-on` 비교에서는 중립이다. 두 군이 같은 입력을 같은 방식으로 읽기 때문이다. MorphUI 군과 수작업 군을 비교할 때는 MorphUI 쪽에 유리하다. 데이터 주도 UI의 입력 비용이 비교 구간에서 빠지기 때문이다. 기능 확인 실행에서 `read-ms`는 약 5.7ms로 `pass-on`의 `prepare-ms` 7.6ms에 가까웠다. 그래서 `compareWrapperGroups`는 결과의 `inputCosts`에 군별 `read-ms`, `parse-ms`와 이 둘을 `prepare-ms`에 더한 `prepare-with-input-ms`를 낸다. MorphUI 군과 수작업 군의 비교는 `read-ms + parse-ms`를 MorphUI 군의 부수 비용으로 판정하고, `prepare-with-input-ms`를 보조 지표로 함께 보고한다. 부수 비용 상한은 사전 등록 계획에 등록한다. `read-ms`는 새 브라우저에서 한 번만 읽은 차가운 값이라 JIT와 네트워크 스택 초기화가 섞이며, 같은 이름의 inventory 수집기 값과 직접 비교하지 않는다.

`compareWrapperGroups`의 `inputCost` 검사는 MorphUI 군에 0 이상의 두 값이 있고, 수작업 군에 해당 없음 사유가 있으며, 어느 군도 두 지표를 `missing`에 두지 않아야 통과한다. 두 값이 `prepare-ms`에 섞이지 않는다는 점은 수집기 코드 구조로만 보장한다. 읽기를 포함한 구간은 군 간 비교에 쓰지 않는다. 사전 등록 계획은 이 규칙을 그대로 등록하거나 다른 규칙을 정할 수 있다.

출력은 첫 프레임의 픽셀 해시와 투명도, 재생별 이벤트와 숨김 상태, 준비·첫 프레임·WebGL `finish`까지의 프레임 시간을 담는다. 픽셀 읽기와 재생은 시간 구간 밖이다. 렌더러는 alpha와 보존 버퍼를 사용하고 antialias는 끄며 픽셀 비율은 1이다. 이는 `mountUil`의 기본 설정과 다르다. GPU 동기화는 브라우저 합성·표시 완료를 뜻하지 않는다. 타이머 해상도 추정과 그보다 짧은 시간 표시를 함께 기록한다.

실행기는 군별 스위치와 커밋, 작업 트리 상태, 실행 모듈의 개별 SHA-256 및 이 목록의 결합 해시, fixture와 재생 파일의 SHA-256을 기록한다. 실행 전후 파일 해시와 커밋이 바뀌면 실패한다. `compareWrapperGroups`는 세 군의 출처와 스위치뿐 아니라 화면 해시·입력 재생·숨김 상태를 비교한다. 작업 트리가 깨끗하지 않거나 파일·커밋 지문이 다르면 실패한다. Git 상태 검사는 무시된 파일과 실행 중 바뀌었다 복구된 파일을 증명하지 않으므로 본 측정에는 별도 고정 입력 검증이 필요하다.

각 군은 첫 프레임 직후와 재생 끝의 숨김 상태에서 논리 스냅숏을 남긴다. 스냅숏은 UIL ID가 붙고 불투명도가 0보다 큰 메시만 담으며, 노드 ID, 그리기 순서, 클립을 적용한 루트 기준 사각형, 조상까지 따진 가시성, 색과 불투명도를 기록한다. 수작업 군은 같은 UIL ID를 메시에 붙여 대응을 밝힌다. `compareWrapperGroups`의 `logical` 검사는 세 군의 스냅숏이 같고, 숨김 스냅숏이 첫 스냅숏과 같은 수의 노드를 모두 숨김으로 담아야 통과한다. 스냅숏은 각 메시의 위치·크기로 사각형을 계산하므로 태그된 메시가 루트의 직계 자식이 아니면 거부한다. 그리기 순서는 `renderOrder`만으로 정하므로 값이 같은 메시도 거부한다. 세 군끼리의 일치만 보며 fixture 기대 좌표와의 대조는 단위 테스트에만 있다.

투명한 래퍼(`example`, `example/outer`, `example/outer/inner`)는 그리는 노드 스냅숏에 없다. 그래서 pass-off와 pass-on은 문서의 모든 UIL 노드를 ID로 조회한 기록(`logical.wrappers`)을 따로 남기고, `compareWrapperGroups`의 `wrappers` 검사가 두 기록을 비교한다. 래퍼 식별, 형제 순서, 좌표·클립(`non-drawn-wrapper-identity`, `non-drawn-wrapper-sibling-order`, `non-drawn-wrapper-geometry-and-clip`)은 이 비교로만 확인되므로, 수집기는 세 항목을 `unverified`에 남기고 `measurementReady`는 `false`다. 비교가 통과해야 비교 결과에서 세 항목이 빠진다. 수작업 군은 UIL 조회를 제공하지 않으며, 이를 미지원 기능(`featureDifferences`)으로 기록한다. UIL ID가 없는 메시(빌더의 텍스트 라벨, 수작업 군이 더 그리는 메시)는 스냅숏에 없으며 픽셀 해시로만 확인한다. 이 fixture는 이미지를 참조하지 않으므로 `asset-fallback`은 해당 없음이다. 직접 장면 설치라 포커스 연결이 없어서 `focus`도 해당 없음이다. 실행기는 캔버스가 호스트 페이지의 Tab 순서를 막지 않는지(`hostFocus`)만 기록한다. 항목별 규칙은 [GH-51 README](../../docs/benchmarks/gh-51/README.md)의 "Three.js wrappers 적합성 항목"에 있다. 공통 조건과 별도 프로세스 실행만으로 전체 AC-9 적합성을 주장하지 않는다. inventory·HUD 수집기의 `measurementReady`는 false다. 짧은 기능 검사는 성능 결과가 아니다.

### HUD 세 군

`gh51-browser-runner.mjs`의 다섯째 인자에 `hud`를 주면(예: `... <출력> manual-optimized hud`) 공통 HUD fixture(`tests/fixtures/uil-v1/hud.json`)의 해당 군을 새 브라우저 프로세스에서 실행한다. 다섯째 인자를 생략하면 래퍼 군이다. `pass-off`와 `pass-on`은 같은 `buildUil` 코드에서 `flattenStaticWrappers`만 달리하고, `manual-optimized`는 `benchmark-manual-hud.js`의 독립 Three.js 경로를 쓴다. 세 군은 같은 이미지 여섯 개, 같은 뷰포트(1920×1080), 빈 초기 상태, 공통 재생 `hud-updates`, 같은 완료 조건(모든 이미지가 로드 또는 실패)을 쓴다.

수작업 경로의 최적화와 제외 비용은 다음과 같다.

- 색 사각형과 텍스트는 단위 사각형 지오메트리 하나를 공유한다. 투명한 래퍼와 빈 텍스트에는 메시를 만들지 않는다.
- 이미지는 한 번씩 로드한다. 나인 슬라이스 꼭짓점은 한 번 계산하고, 체력 바 너비가 바뀌면 그 지오메트리의 위치 버퍼만 고쳐 쓴다.
- 텍스트 캔버스는 문자열이 바뀔 때만 다시 그린다. 클릭은 버튼 사각형으로 직접 판정한다.
- Three.js는 투명한 양면 메시를 뒷면·앞면 두 번 그린다. 평면 사각형은 어느 쪽으로 그려도 같은 픽셀을 덮으므로 수작업 경로는 `forceSinglePass`로 한 번만 그린다. 그래서 `draws`는 MorphUI 군이 메시마다 2, 수작업 군이 1이다. 기록의 `transparentPasses`가 이 값을 남긴다. 두 군의 `draws` 차이 가운데 절반가량은 이 렌더러 설정 차이이며 구조 최적화의 효과가 아니다. 성능을 해석할 때 이 교란 요인을 따로 본다.
- 텍스처 아틀라스, 지오메트리 병합, 인스턴싱은 하지 않는다. 이미지마다 그리기 호출이 하나씩 남는다.
- UIL 문서를 읽지 않으므로 `read-ms`·`parse-ms`는 `notApplicable`이다. 읽기 구간 규칙은 래퍼 군과 같다.

`prepare-ms`는 객체 구성 호출부터 모든 이미지가 끝날 때까지이며 `build-ms`와 `asset-wait-ms`로 나눈다(`prepareStart: 'object-build'`). 첫 프레임 뒤 재생의 상태 단계마다 `update-cpu-ms`(상태 반영 호출)와 `frame-ms`(그리기와 WebGL `finish`)를 `updates`에 남긴다. 클릭 판정, 픽셀 읽기, 바인딩 확인은 시간 구간 밖이다. `nodes`와 `draws`는 첫 프레임의 장면 객체 수와 그리기 호출 수다.

`compareHudGroups`는 다음을 확인한다. 군별 출처(래퍼 군과 같은 규칙), 첫 프레임과 상태 단계마다의 픽셀 해시가 세 군에서 같음, 클릭 사건, 재생의 너비·가시성 바인딩, 이미지 완료 수와 실패 0, 시작점, 입력 비용 기록이다. 결과에는 래퍼 비교와 같은 `inputCosts`가 붙는다. 재생의 너비·가시성 확인은 두 경로 모두 장면 객체에서 값을 읽는다. 빌더 군은 배경 메시의 너비와 가시성, 수작업 군은 체력 바 위치 버퍼와 버튼 메시의 가시성을 읽는다. 빌더는 텍스트 바인딩 값을 직접 읽는 수단이 없어 `text-binding-read`를 미확인으로 남긴다. 그린 텍스트는 세 군의 프레임 해시가 같은지로만 확인한다. HUD에는 래퍼 비교 같은 논리 스냅숏이 없다. 노드 ID 대응, 형제·그리기 순서, 좌표·클립 범위는 픽셀 해시로만 간접 확인하므로 `logical-structure`도 미확인이다. 폴백 이미지(`asset-fallback`)와 포커스도 미확인이므로 비교 결과는 `defer`다. 공통 재생은 `gold`·`stage`를 바꾸지 않으므로, 수작업 경로의 이 두 갱신은 별도 브라우저 시험이 확인한다.

HUD 실행에서 `fixtureSha256`은 HUD 문서와 이미지 여섯 개의 개별 SHA-256(`fixtureFiles`)을 묶은 해시다. 같은 페이지에서 세 군을 차례로 실행하는 브라우저 테스트에서는 뒤 군이 이미지를 브라우저 캐시에서 받을 수 있다. 실행기는 군마다 새 브라우저를 띄운다.

### inventory 세 군

다섯째 인자에 `inventory-24` 또는 `inventory-100`을 주면 공통 inventory fixture의 해당 군을 새 브라우저 프로세스에서 실행한다. 세 군은 같은 문서 배치, 같은 이미지, 재생 `inventory-24-first-display`·`inventory-100-first-display`를 쓴다. 재생의 첫 상태 단계(`sortLabel`, `slotIcon0`)를 첫 표시의 초기 상태로 쓰고, 그 뒤 상태 단계와 클릭을 재생한다. 수작업 경로는 `benchmark-manual-inventory.js`다.

수작업 경로의 최적화와 제외 비용은 다음과 같다.

- 칸마다 있는 빈 테두리와 타일은 종류별 인스턴스 메시 하나로 그린다(그리기 호출 두 번). 두 사각형은 불투명하고 칸끼리 겹치지 않아, 종류별로 묶어 그려도 칸 순서대로 그린 것과 픽셀이 같다.
- 잘린 격자 뷰포트 밖에 완전히 있는 칸은 인스턴스와 이미지 자리를 만들지 않는다. 클릭은 뷰포트 사각형으로 판정한다. 이 생략은 UIL v1에 스크롤 상태가 없어 그 칸이 어떤 상태에서도 보이지 않는다는 전제에 기댄다. MorphUI 군은 빌더 기본값으로 실행하며, 빌더의 텍스트 전용 컬링 옵션(`cullTextOutsideViewport`)도 켜지 않는다.
- 투명 래퍼, 빈 텍스트, 이미지가 없는 아이콘·등급 테두리에는 메시를 만들지 않는다. 투명 사각형은 HUD처럼 `forceSinglePass`로 한 번만 그린다(`transparentPasses`).
- 아이콘·등급 테두리 아틀라스나 배칭은 하지 않는다. 그래서 칸 이미지는 이미지마다 그리기 호출이 하나씩 남는다.
- 팝업 배치는 화면 1280×720에서 inventory 구성 규칙(48px 테두리 여백, 최소 너비 438px, 격자 뷰포트 최대 높이 382px)을 손으로 옮긴 값이다. 두 fixture 밖의 크기는 다루지 않는다.

`prepare-ms`는 객체 구성부터 시작한 이미지 로드가 모두 로드 또는 실패로 끝날 때까지다. inventory 100의 첫 상태는 없는 파일(`uil-fixture-missing.png`)을 가리킨다. 그래서 세 군 모두 이 실패를 `assets.expectedFailed`(수)와 `assets.expectedFailedPaths`(해석한 URL 경로)로 기록한다. 실제로 실패한 경로는 `assets.failedPaths`에 남는다. `compareInventoryGroups`는 실패한 경로 목록이 예상 경로 목록과 같을 때만 통과한다. 그래서 의도한 누락 파일이 로드되고 다른 이미지가 실패하면 수가 같아도 실패한다. 상태 갱신 단계에서 시작한 이미지 로드는 세지도 기다리지도 않는다. 지금 재생의 갱신은 아이콘을 지우는 것뿐이라 영향이 없지만, 갱신이 새 이미지를 지정하면 프레임이 로드 전 상태를 잡고 수작업 군에서는 컬링한 칸의 갱신이 생략된다. 비교 항목은 HUD 비교와 같고, 작업 이름(`workload`)이 같은지도 확인한다. 텍스트와 이미지 바인딩은 빌더에서 읽을 수 없고 논리 스냅숏도 없다. 그래서 `text-binding-read`, `image-binding-read`, `logical-structure`, `asset-fallback`, `focus`가 미확인이고(아래 `filled-inventory`도 미확인이다) 결과는 `defer`다.

측정 상태는 사실상 빈 inventory다. 두 재생의 첫 상태는 아이콘 하나(`slotIcon0`)만 지정하고, 나머지 칸은 빈 테두리와 타일이다. 수작업 군과 MorphUI 군의 차이(inventory 100에서 노드 620 대 13, 그리기 호출 1238 대 12 정도)는 대부분 빈 칸 사각형의 인스턴싱과 뷰포트 밖 칸 생략에서 나온다. 아이콘이 채워진 inventory에서는 아틀라스·배칭을 하지 않은 칸 이미지가 칸마다 그리기 호출을 더하므로 차이의 크기가 달라질 수 있다. 이 결과는 빈 inventory 기준이며 채워진 inventory로 일반화하지 않는다. 채워진 상태는 지금 비교로 잴 수도 없다. 수작업 군은 컬링한 칸의 이미지를 로드하지 않아 군마다 `assets.expected`가 달라지고 `assets` 검사가 실패한다. 그래서 inventory 기록의 미확인 목록에 `filled-inventory`를 둔다. 대표 부하로 채워진 inventory를 쓰려면 채워진 상태 재생과, 보이지 않는 칸의 이미지를 비교에서 다루는 규칙을 먼저 정해야 한다.

inventory 실행에서 `fixtureSha256`은 문서와 첫 표시가 불러오는 이미지(패널 테두리, inventory 24는 `sword.png`)의 개별 SHA-256을 묶은 해시다.
