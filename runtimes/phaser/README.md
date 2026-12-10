# Phaser 백엔드 시제품

이 디렉터리는 [GH-46 명세](../../docs/spec/GH-46-backend-contract.md) AC-10의 내부 실험이다. Phaser 3.90.0의 Canvas 렌더러와 Chromium SwiftShader WebGL에서 일부 사례를 검증했으며 공개 API나 공식 지원 완료를 뜻하지 않는다. Phaser 4, Chromium 외 브라우저와 물리 GPU 환경은 확인하지 않았다.

시제품은 [Canvas 시제품](../canvas/README.md)의 문서 검증, 수명주기, 상태와 입력 처리를 재사용한다. 기본 경로는 배경 사각형을 Phaser `Graphics`에 출력한다. 선택 표면 경로는 빌린 Canvas 표면에서 배경, 이미지와 텍스트를 합성하고 Phaser Canvas 텍스처와 이미지 객체로 표시한다. 인스턴스가 만든 `Graphics` 또는 텍스처와 이미지 객체는 인스턴스가 종료 시 해제한다. scene, 표면과 텍스트 호스트는 빌린다. 자원 슬롯은 리스를 소유하며 `current`로 얻는 리스는 빌린 참조다. 호스트는 인스턴스를 scene 종료 전에 종료하고, 포인터의 문서 좌표를 `clickAt`, 키를 `keyDown`에 명시적으로 전달한다. scene의 이벤트 리스너는 호스트가 연결하고 해제한다.

| 기능 | 상태 |
| --- | --- |
| 생성, 상태, 교체, 종료 | Canvas 시제품과 같은 처리. `Graphics`는 인스턴스가 소유한다. |
| 배경색, 순서, 상위 클립, 너비·가시성 바인딩 | 직사각형을 클립 교집합으로 잘라 Phaser `Graphics`에 그린다. |
| 포인터, 포커스, Enter·공백 활성화 | 공통 문서 좌표와 결과를 호스트가 전달한다. |
| 텍스트와 텍스트 바인딩 | 선택 표면 경로에서 Canvas 텍스트 호스트의 준비·측정·표시 정책을 사용한다. |
| 이미지, 9-slice와 이미지 바인딩 | 선택 표면 경로에서 노드별 자원 슬롯을 통해 표시한다. |
| 이미지 틴트와 아이콘 | 선택 표면 경로에서 Canvas 시제품과 같은 틴트 곱셈과 아이콘 텍스트 대체를 제공한다. |
| 비동기 폰트·자원 로딩, 카메라 변환, DPR 자동 적용 | 호스트가 폰트 준비와 자원 로딩을 제공한다. 호스트는 scene 카메라와 문서 좌표가 일치하도록 구성한다. |

필수 capability는 `{ name, version }` 객체로 요구한다. `morph.render`, `morph.pointer`, `morph.keyboard.activate` 버전 1을 제공하고, 선택 표면 경로에서 텍스트 호스트가 있으면 `morph.text` 버전 1을 제공하고, `morph.resource` 버전 1은 이미지 옵션과 무관하게 제공한다. 이전 `ext.morph.image@1` 요구는 별칭 기간 없이 거부하므로 외부 호스트는 `morph.resource@1`로 바꾸기 전 생성에 실패한다. 이전 `ext.morph.text@1` 요구는 거부하므로 `morph.text@1`로 바꾼다. 기본 그리기 메서드가 없는 Canvas 컨텍스트는 기본 렌더 미지원으로, 이미지 옵션을 켰지만 `drawImage`가 없는 컨텍스트는 `invalid-host`로 거부한다. 이전 문자열 요구는 거부하므로 호스트는 객체 배열로 전환한다. 자세한 규칙과 공통 fixture의 예외는 [capability 협상](../../docs/gh-46-capabilities.md)을 따른다. 미지원 의미나 다른 필수 capability는 거부한다. 공통 계약 적합성의 일부 사례만 통과했으며 전체 AC-10은 미완료다.

## 선택 표면 경로

텍스트 호스트를 설정한 표면 경로는 `createTextSession`을 제공한다. 세션·토큰·교체 및 진단 규칙은 [Canvas 선택 텍스트 세션](../canvas/README.md#선택-텍스트-세션)과 같다.

생성 옵션에 Canvas `surface`, 다른 텍스처가 사용하지 않는 `textureKey`, Canvas 시제품과 같은 `text` 호스트 설정을 전달한다. 표면은 생성 시 양의 정수 크기여야 하고 문서 viewport보다 작을 수 없다. 생성 후 크기를 바꾸거나 더 큰 viewport로 교체하면 진단을 반환한다. 교체 실패 시 이전 문서와 상태를 보존한다. 호스트는 표면과 텍스처 키를 인스턴스 사용 중 다른 용도로 변경하지 않는다. 텍스처의 크롭은 viewport로 제한하며 `display`는 호스트가 Phaser 깊이 등을 설정할 수 있는 빌린 이미지 객체다.

표시 객체는 첫 성공 프레임 전까지 숨긴다. 렌더링을 시도할 때마다 숨기고 성공 후 텍스처를 갱신해 다시 표시한다. 폰트 대기나 그리기 실패 시에는 이전 프레임 대신 숨긴 상태로 남으며 호스트가 다시 `render()`를 호출한다. 텍스트 호스트의 폰트·스케일·줄바꿈, 클립, 측정과 표시 조건은 Canvas 시제품과 같다. WebGL에서의 텍스처 갱신 비용과 전체 적합성은 측정하지 않았다.

이미지를 사용하려면 표면 경로에서 `images: true`를 지정한다. `resourcesFor(nodeId)`의 슬롯은 Canvas 시제품과 같은 요청·완료·취소 및 소유권 규칙을 따른다. 호스트가 제공한 이미지 리스는 성공한 문서 교체나 자원 교체 또는 종료 시 해제하고, 문서 교체·종료 뒤 도착한 성공 리스도 해제한다. 로딩은 호스트가 맡으며 자원 대기나 오류가 있는 프레임은 숨긴다. 픽셀 읽기와 WebGL 텍스처 업로드에는 동일 출처 또는 CORS가 허용된 이미지가 필요하다.

틴트는 임시 캔버스의 픽셀을 읽어 곱하므로 원본 너비와 높이가 양수여야 하고 동일 출처 또는 CORS 허용 이미지가 필요하다. 자원 내용이 바뀔 수 있어 결과를 캐시하지 않고 매 프레임 임시 캔버스를 사용하며 비용은 측정하지 않았다. 이미지가 없는 아이콘은 텍스트 호스트로 아이콘 이름을 표시한다. 바인딩으로 이미지가 선택된 아이콘에는 이름을 겹치지 않는다. 현재 Three.js 경로는 기본 `style.image`가 없으면 바인딩 이미지와 아이콘 이름을 함께 표시한다.

## 확인

공통 fixture별 확인과 미지원 범위는 [브라우저 fixture 행렬](../../docs/gh-46-browser-fixture-matrix.md)에 정리한다.

```sh
node --test runtimes/phaser/backend.test.mjs
node --test public-playground/phaser-backend.test.mjs
```

두 번째 명령은 `public-playground`의 `npm ci --ignore-scripts`와 Playwright Chromium이 필요하다. `node --test public-playground/phaser-text.test.mjs`는 실제 Phaser scene의 텍스트와 겹침 순서, 이미지 9-slice 픽셀과 리스·텍스처 해제를 확인한다. 테스트의 고정 의존성 Phaser 3.90.0은 제품 런타임을 설치하거나 호스트의 Phaser 버전을 지정하지 않는다.

`node --test public-playground/backend-conformance.test.mjs`는 Phaser Canvas 렌더러의 기본 `Graphics` 경로와 Canvas 2D에 같은 공통 중첩 fixture와 입력 순서를 적용해 클립·색상·알파 픽셀, 포인터·포커스·가시성을 비교한다. 기본 경로는 공통 교체 fixture의 텍스트 바인딩을 노드·필드 진단과 함께 거부하고 기존 문서와 상태를 보존한다. 이미지 로딩과 텍스트 호스트를 포함한 전체 fixture 재생, WebGL 렌더러는 이 비교 범위 밖이다.

`node --test public-playground/backend-hud-conformance.test.mjs`는 Phaser 표면 경로와 Canvas 2D에서 같은 공통 HUD를 재생한다. Phaser 표면 경로는 Canvas 코어에서 그린 표면을 Phaser 텍스처로 표시한다. 단색 테스트 이미지와 브라우저 폰트로 두 상태의 텍스트 값과 상자, 이미지·너비·가시성 픽셀, 이벤트와 리스 해제를 확인한다. 실제 에셋 로딩, 이미지 바인딩 변경, 다른 공통 fixture 전체와 WebGL은 이 비교 범위 밖이다. 이 테스트는 `public-playground`의 `npm test`에 포함되어 Chromium CI에서 실행된다.

`node --test public-playground/backend-inventory-conformance.test.mjs`는 실제 PNG와 브라우저 폰트를 사용해 Canvas 2D와 Phaser 표면 경로에서 공통 24칸 inventory 및 교체 사례를 재생한다. 이미지 바인딩 변경·HTTP 404 실패·명시적 폴백과 교체·종료 후 늦은 완료 및 단계별 리스 해제를 확인한다. 교체 fixture의 미지원 `hover`는 진단을 확인한 뒤 테스트 호스트가 선언을 제거하고 재시도한다. 없는 보조 이미지의 투명 폴백도 테스트 호스트가 명시적으로 제공한다. 픽셀은 알파를 곱한 채널 기준 오차 2 이내로 비교한다. 두 경로는 Canvas 코어를 공유하므로 텍스트 쌍 일치는 독립적인 구현 비교가 아니다. 100칸 inventory도 같은 테스트에서 별도로 재생하고, 투명 폴백 아래 배경색과 빨간 대조 이미지의 출력 픽셀을 확인한다. 이 비교는 WebGL이 아닌 Canvas 렌더러에서 수행하며 전체 지원 범위는 [브라우저 fixture 행렬](../../docs/gh-46-browser-fixture-matrix.md)에 정리한다. 이 테스트는 `public-playground`의 `npm test`에 포함되어 Chromium CI에서 실행되며 `tools/verify.mjs`는 별도 브라우저 설치가 필요한 이 테스트를 실행하지 않는다.

`node --test public-playground/phaser-webgl.test.mjs`는 Chromium SwiftShader에서 실제 Phaser WebGL 렌더러를 선택한다. 틴트·중첩·텍스트 호스트 출력은 Canvas 표면에서 합성하고 WebGL은 완성된 텍스처를 표시한다. 테스트는 표시 픽셀, 입력, 가시성 갱신, 이미지 리스 해제와 표시 객체·텍스처 등록 제거 및 WebGL 텍스처 해제를 확인한다. 텍스트 호스트는 테스트용 사각형을 그리므로 실제 글꼴 표시 검증이 아니다. 이 검증은 소프트웨어 렌더러에 한정되며 물리 GPU와 다른 브라우저의 적합성, 컨텍스트 손실 복구 및 성능은 확인하지 않는다.

선택 `diagnosticSink`와 폰트·리소스 대체 경고는 [Canvas 진단 규칙](../canvas/README.md)을 따른다. 표면 경로는 Canvas 코어를 공유하며 진단 콜백의 같은 인스턴스 재진입을 거부한다.
