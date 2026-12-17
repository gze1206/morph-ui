# HTML Canvas 백엔드 시제품

이 디렉터리는 [GH-46](../../docs/spec/GH-46-backend-contract.md) AC-10의 내부 실험이다. 공개 API와 공식 지원 완료를 뜻하지 않는다. 두 대상의 전체 적합성 검증은 남아 있다.

## 현재 범위

| 기능 | 상태 |
| --- | --- |
| 생성, 상태, 문서 교체, 종료 | 시제품. 입력 문서를 복사하고 무효 교체는 기존 문서와 상태를 유지한다. |
| 배경색, 순서, 상위 클립, 너비·가시성 바인딩 | Canvas 2D에 표시한다. 프레임은 UIL viewport로 제한한다. |
| 포인터, 포커스, Enter·공백 활성화 | 문서 좌표를 명시적으로 전달한다. Tab 등 다른 키는 진단을 반환한다. |
| 텍스트와 텍스트 바인딩 | 선택 텍스트 호스트가 폰트 준비 상태, 측정과 표시를 제공한다. 호스트가 없으면 텍스트 의미를 진단과 함께 거부한다. |
| 이미지, 9-slice와 이미지 바인딩 | 선택 이미지 기능을 켜고 호스트가 노드별 자원 슬롯을 완료하면 Canvas에 표시한다. |
| 이미지 틴트와 아이콘 | 이미지 색상·알파에 틴트를 곱한다. 아이콘은 이미지가 없을 때 텍스트 호스트로 이름을 표시한다. |
| 비동기 폰트·리소스 로딩, DPR 자동 적용, 이벤트 연결 | 호스트가 로딩, 준비 상태, 입력과 컨텍스트를 제공한다. 시제품은 백그라운드 로딩을 시작하지 않는다. |

필수 capability는 `{ name, version }` 객체로 요구한다. `morph.render`, `morph.pointer`, `morph.keyboard.activate` 버전 1을 제공하고, 텍스트 호스트가 있으면 `morph.text` 버전 1을 제공하고, `morph.resource` 버전 1은 이미지 옵션과 무관하게 제공한다. 이전 `ext.morph.image@1` 요구는 별칭 기간 없이 거부하므로 외부 호스트는 `morph.resource@1`로 바꾸기 전 생성에 실패한다. 이전 `ext.morph.text@1` 요구는 거부하므로 `morph.text@1`로 바꾼다. 기본 그리기 메서드가 없는 Canvas 컨텍스트는 기본 렌더 미지원으로, 이미지 옵션을 켰지만 `drawImage`가 없는 컨텍스트는 `invalid-host`로 거부한다. 이전 문자열 요구는 거부하므로 호스트는 객체 배열로 전환한다. 자세한 규칙과 공통 fixture의 예외는 [capability 협상](../../docs/gh-46-capabilities.md)을 따른다. 문서에 아직 지원하지 않는 의미가 있거나 다른 필수 capability를 요구하면 생성과 교체를 거부한다. 문서 검증에 기존 Three.js UIL 검증기를 사용하므로 독립 확장 패키지 경계는 아직 검증하지 않았다.

## 선택 텍스트 세션

`morph.text@1`을 요구한 인스턴스에서 `createTextSession(host, { fontId, scale, wrapWidth }, fallbackFontId)`를 호출한다. 요구하지 않은 인스턴스에서도 현재 세션을 만들 수 있으나 이 동작은 계약이 보장하지 않는다. 호스트는 `status(id, text, policy)`, `measure(policy, text)`, `draw(policy, text, size)`를 제공하며 호출자가 소유한다. `tryPrepare(text)`는 성공 시 불투명 `token`을, 실패 시 구조화 진단을 반환한다. `tryDraw(token)`은 준비 때 선택한 정책과 크기를 사용한다. 토큰은 발급한 세션에서만 유효하며 성공 교체 또는 종료 뒤 세션을 사용할 수 없다. 무효 교체는 세션을 보존한다. 폴백에 필요한 경고는 sink에 순서대로 전달하며 sink가 없거나 실패하면 측정하지 않는다. 호스트와 sink 콜백에서 같은 인스턴스에 재진입할 수 없다. 이 세션은 프레임 그리기 호스트와 별도로 제공되며 빌린 호스트를 해제하지 않는다.

## 호스트 연결

호스트는 `CanvasRenderingContext2D`를 빌려주고 `render()`를 호출한다. 현재 그림과 좌표는 컨텍스트의 기존 변환·클립 상태를 따른다. 호스트는 문서 좌표와 캔버스 크기, 픽셀 비율을 일관되게 설정한다. 예를 들어 DOM 포인터는 캔버스의 경계와 실제 픽셀 크기로 변환한 다음 `clickAt(x, y)`에 전달한다. 반환된 `{id, event}`는 호스트가 처리한다. 키 입력은 `keyDown(key)`의 반환값을 처리한다. 시제품은 DOM 이벤트 리스너를 등록하지 않고 빌린 컨텍스트를 폐기하지 않는다.

`setState`에는 인메모리 계약과 같은 문자열 값을 사용한다. 성공한 문서 교체는 상태를 보존하고 포커스를 지운다. `dispose()`는 반복 호출할 수 있고 종료 뒤 다른 호출은 오류를 낸다. 그리기와 문서 교체의 복사·검증 도중 같은 인스턴스에 재진입하면 거부한다.

텍스트를 표시하려면 생성 옵션 `text`에 `host`, `fontId`, 양수 `scale`과 선택 `fallbackFontId`를 전달한다. `host.status(fontId, text, policy)`는 실제 표시 문자열과 글꼴 크기·배율 정책을 받아 `ready`, `pending`, `failed` 중 하나를 반환하며 실패 원인을 제공하려면 `{ status: 'failed', cause: '원인' }`을 반환한다. 문자열 `failed`의 원인은 폰트 ID다. 기본 폰트가 `failed`일 때만 명시된 대체 폰트를 시도한다. 대기 또는 실패는 진단을 반환한다. `host.measure(policy, text)`는 유한한 음이 아닌 `width`, `height`를 반환하고, `host.draw(policy, text, size, box, context, style)`은 같은 폰트·스케일·줄바꿈 너비와 측정 크기를 사용한다. 정책, 크기, 상자와 스타일은 읽기 전용이며 호스트는 텍스트 최대 폭인 `wrapWidth`에 따른 줄바꿈·측정·표시의 일관성을 맡는다. 폭 0은 제한 없는 폭이 아니라 폭 0을 뜻한다. 글자는 노드와 상위 클립 안에서 표시한다. 준비 상태가 측정 후 바뀌면 해당 텍스트를 표시하지 않는다. 텍스트 호스트는 빌린 서비스이며 종료 시 폐기하지 않는다.

`morph.resource@1`을 요구한 인스턴스의 `resourcesFor(slotId)`는 이미지 옵션과 독립된 슬롯을 반환한다. 요구하지 않아도 현재 슬롯을 얻을 수 있지만 이 동작은 계약이 보장하지 않는다. `begin(id, fallbackId)` 또는 기존 `begin(id, { fallbackId })`로 요청을 시작하고, `completeSuccess(ticket, lease)`, `completeFailure(ticket, cause)`, `completeCancelled(ticket)`으로 완료한다. 이전 `complete(ticket, result)`도 시제품 호출 형태로 남는다. 이 경로에서도 다른 슬롯의 티켓이나 위조 티켓은 `TypeError`로 거부하며, 전달한 리스는 해제하지 않고 호출자가 계속 소유한다. 이전 시제품에서 이런 티켓을 무시하며 리스를 해제하던 동작은 바뀌었다. 티켓은 발급 슬롯에 묶이며 다른 슬롯·위조 티켓은 소유권을 이전하기 전에 거부한다. 정상 성공 시 슬롯이 `release()`를 가진 리스를 소유하며 `current`는 자원이 아닌 빌린 리스다. 기존에 `current`를 이미지로 사용한 호출자는 `current.resource`로 바꾼다. 종료와 성공 교체는 보류 요청을 취소하고 활성 리스를 해제한다. 취소·교체·종료 뒤 늦은 성공의 리스도 한 번 해제하고 실패와 취소는 무시한다.

티켓의 `onCancel(callback)`은 동기 취소 관찰 경로이며 등록 해제 함수를 반환한다. 이미 취소된 티켓에 등록하면 콜백을 즉시 실행한다. 콜백 오류는 취소 호출에 전달한다. 같은 정리 중 여러 콜백 또는 콜백과 리스 해제가 실패하면 `AggregateError`에 원인을 보존한다. 중첩 오류는 `errors`를 재귀적으로 확인한다. `signal`은 fetch와의 호환을 위해 제공하는 표준 `AbortSignal`이다. signal 리스너의 예외는 브라우저 전역 오류 경로로 전달되며 호출자가 잡는 동기 예외라는 보장은 없다. 예외 전파가 필요한 취소 관찰은 `onCancel`을 사용한다. 두 경로의 콜백에서 같은 인스턴스에 재진입할 수 없다. `onCancel` 콜백 안에서 등록 해제 함수를 호출하는 것도 재진입이므로 거부된다.

이미지를 표시하려면 `images: true`를 설정하고 노드별 슬롯을 사용한다. 이미지 리스는 `resource`에 `drawImage`가 받는 이미지 객체를 제공한다. 9-slice에는 양수인 원본 너비와 높이가 필요하다. 실패 시 명시한 폴백 티켓만 반환하며, 취소는 폴백을 시작하지 않는다. `currentId`는 실제 자원, `currentRequestId`는 폴백 전 요청을 가리킨다. 현재 문서의 이미지 ID와 요청 ID가 다르거나 활성 리스가 없으면 그리기 전에 `resource-pending`을 반환한다. 활성 리스에 이미지 `resource`가 없으면 `resource-invalid`를 반환한다. 실패·취소 중 이전 자원은 보존하지만 다른 요청의 이미지로 표시하지 않는다.

틴트는 원본 크기의 임시 캔버스에서 픽셀을 읽어 색상과 알파를 곱한 뒤 그린다. 9-slice가 없는 이미지에도 양수인 원본 너비와 높이가 필요하다. 매 프레임 임시 캔버스와 픽셀 처리가 필요하며 비용은 측정하지 않았다. 자원 내용이 바뀔 수 있어 결과를 캐시하지 않는다. 틴트가 있는 이미지는 픽셀 읽기가 허용되는 동일 출처 또는 CORS 허용 자원이어야 한다. 읽기에 실패하면 프레임을 그리기 전에 노드 ID와 `image-tint-failed` 진단을 반환한다. 이미지가 없는 아이콘은 텍스트 호스트를 필요로 하며 아이콘 이름을 텍스트로 측정하고 표시한다. 바인딩으로 이미지가 선택된 아이콘에도 같은 규칙이 적용된다. 현재 Three.js 경로는 기본 `style.image`가 없는 경우 바인딩 이미지와 아이콘 이름을 함께 표시하므로 이 경우 결과가 다르다.

성공한 문서 교체와 종료는 모든 슬롯의 보류 요청을 취소하고 소유한 자원을 해제한다. 무효 교체는 슬롯을 유지한다. 교체·종료 뒤 도착한 성공 자원도 해제하며 중복 완료는 같은 핸들을 다시 해제하지 않는다. 서로 다른 소유 요청에는 별도 핸들을 제공한다. 리스 해제만 실패하면 다른 슬롯의 정리를 시도하고 `resource-release-failed` 구조화 결과를 반환한다. 이는 기존 리스를 교체하는 성공 완료에도 적용된다. 교체 중 정리에 실패하면 기존 문서는 유지되지만 정리를 시도한 자원은 해제됐을 수 있다. 종료 중 정리에 실패한 인스턴스도 종료 상태다. 콜백 중 인스턴스나 다른 슬롯에 재진입할 수 없다. 파일·네트워크 경로 정책과 실제 로딩은 호스트가 소유한다.

## 확인

공통 fixture별 확인과 미지원 범위는 [브라우저 fixture 행렬](../../docs/gh-46-browser-fixture-matrix.md)에 정리한다.

```sh
node --test runtimes/canvas/backend.test.mjs
node --test runtimes/canvas/resources.test.mjs
node --test public-playground/canvas-backend.test.mjs
```

브라우저 테스트는 `public-playground`의 `npm ci --ignore-scripts`와 Playwright Chromium이 필요하다. `node --test public-playground/canvas-text.test.mjs`는 브라우저 폰트의 측정 정책, 표시와 클립을 확인한다. `node --test public-playground/canvas-image.test.mjs`는 일반·9-slice·틴트 이미지 픽셀과 자원 해제를 확인한다. 공통 중첩 fixture는 클립 경계와 가시성에 따른 클릭·키 활성화를 검사한다. 전체 공통 적합성은 이 시험에 포함되지 않는다.

`node --test public-playground/backend-conformance.test.mjs`는 실제 브라우저의 Canvas 2D와 Phaser 기본 경로에서 같은 중첩 fixture와 입력 순서를 재생하고 클립·색상·알파 픽셀, 포인터·포커스·가시성을 비교한다. 텍스트 호스트 없이 생성한 두 백엔드는 공통 문서 교체 fixture의 텍스트 바인딩을 노드·필드 진단과 함께 거부하며 기존 문서와 상태를 보존한다. 이미지 로딩과 텍스트 호스트를 포함한 전체 fixture 재생은 이 비교 범위 밖이다.

`node --test public-playground/backend-hud-conformance.test.mjs`는 공통 HUD와 상태·입력 순서를 Canvas와 Phaser 표면 경로에서 재생한다. Phaser 표면 경로는 Canvas 코어에서 그린 표면을 Phaser 텍스처로 표시한다. 호스트가 제공한 단색 테스트 이미지와 브라우저 폰트로 두 상태의 텍스트 값과 상자, 이미지·너비·가시성 픽셀, 이벤트와 리스 해제를 확인한다. 실제 에셋 로딩, 이미지 바인딩 변경과 다른 공통 fixture 전체는 이 비교 범위 밖이다. 이 테스트는 `public-playground`의 `npm test`에 포함되어 Chromium CI에서 실행된다. `tools/verify.mjs`는 기존 브라우저 테스트와 같이 별도 브라우저 설치가 필요한 이 테스트를 실행하지 않는다.

`node --test public-playground/backend-inventory-conformance.test.mjs`는 공통 24칸 inventory와 문서 교체 사례를 Canvas와 Phaser 표면 경로에서 재생한다. 저장소의 실제 PNG, 이미지 바인딩 변경·HTTP 404 실패·명시적 폴백, 텍스트·입력, 교체·종료 후 늦은 완료와 단계별 리스 해제를 확인한다. 공통 교체 문서의 `hover`는 미지원 진단과 기존 상태 보존을 확인한 뒤 테스트 호스트가 해당 선언을 제거하고 재시도한다. 없는 보조 이미지는 테스트 호스트가 명시적으로 투명 폴백을 제공한다. 픽셀 비교는 알파를 곱한 채널 기준 오차 2 이내다. Phaser 표면 경로는 Canvas 코어를 공유하므로 텍스트 쌍 일치는 독립적인 구현 비교가 아니다. 100칸 inventory도 같은 테스트에서 별도로 재생하고, 투명 폴백 아래 배경색과 빨간 대조 이미지의 출력 픽셀을 확인한다. 전체 지원 범위는 [브라우저 fixture 행렬](../../docs/gh-46-browser-fixture-matrix.md)에 정리한다. 이 테스트는 `public-playground`의 `npm test`에 포함되어 Chromium CI에서 실행되며 `tools/verify.mjs`는 별도 브라우저 설치가 필요한 이 테스트를 실행하지 않는다.

생성 옵션 `diagnosticSink`는 호스트가 소유한 선택 함수다. 오류와 경고를 호출 스레드에서 순서대로 전달하며, 진단을 보관할 호스트는 복사한다. 기본 폰트를 사용할 수 없어 대체 폰트를 선택할 때 `font-unavailable`, `font-fallback` 경고를 순서대로 전달한다. 폴백을 사용하는 텍스트 노드마다 렌더할 때마다 경고를 전달한다. 리소스 실패의 명시적 대체는 `resource-fallback` 경고를 전달한 다음 티켓을 반환한다. sink가 없으면 `diagnostic-required`, sink가 던지면 `diagnostic-sink-failed`로 대체를 거부하고 원인을 보존한다. 기존 오류를 알리는 sink가 던지면 원래 오류와 sink 실패를 호출 결과에 담고 sink를 재호출하지 않는다. sink 콜백에서 같은 인스턴스의 재진입은 거부하며 종료 또는 교체로 무효화된 늦은 완료는 경고 없이 소유 리스를 해제한다. 종료는 sink 호출을 중단하고 빌린 sink 참조를 놓는다. 종료 중 리스 해제 실패는 sink에 전달하지 않고 종료 호출의 구조화 결과로 반환한다. 렌더 중 이미 호스트에 발생한 부작용은 되돌리지 않는다. `node --test runtimes/canvas/diagnostics.test.mjs`는 Canvas와 Phaser 표면 경로의 공통 진단 fixture와 재진입을 검사한다.

### 브라우저 텍스트 호스트

`browser-text-host.mjs`의 `createBrowserTextHost(context)`는 실제 표시 문자열과 글꼴 크기·배율로 `document.fonts.check(font, text)`를 확인한다. 브라우저가 해당 글꼴을 준비하지 않았으면 `document.fonts.load(font, text)`를 요청한다. 로딩 중에는 `font-pending` 진단이 나오므로 호스트는 완료 후 `render()`를 다시 호출한다. 로딩이 실패하면 `font-failed` 진단이 나온다. 상태가 바뀐 텍스트도 같은 절차로 확인한다. `prepare(fontId, text, {fontSize, scale})`는 명시적으로 로딩을 요청하며 처리가 끝나면 반환한다. 성공 여부는 `status`로 확인한다. `fontId`는 CSS 글꼴 패밀리다. 시스템 대체 글꼴을 포함해 등록된 글꼴이 없으면 브라우저 API는 이를 실패로 구별하지 않는다. 호스트는 한 줄을 측정하고 `fillText`의 최대 너비로 축소해 그린다. 자동 줄바꿈은 제공하지 않는다.

호스트는 완료된 요청을 최근 사용 순서로 최대 128개 보관한다. 진행 중인 요청과 각 인스턴스의 가장 최근 렌더 프레임에서 참조된 요청은 이 상한 때문에 축출하지 않는다. 따라서 진행 중이거나 현재 화면에 필요한 요청이 많으면 전체 `cacheSize`가 128을 넘을 수 있다. `cacheSize`는 진행 중인 요청을 포함한다. `clear()`는 보관된 요청을 잊고 캐시 크기를 0으로 만든다. 이미 브라우저에 전달한 로딩을 취소하지는 않는다. 같은 요청을 다시 사용하면 브라우저 준비 상태를 확인하고 필요한 경우 로딩을 다시 요청한다. `instance.dispose()`는 해당 인스턴스의 프레임 보호를 해제하지만 빌린 텍스트 호스트나 그 캐시를 비우지 않는다. 호출자가 호스트를 별도로 보유하거나 여러 인스턴스에서 공유하면 더 이상 캐시가 필요하지 않을 때 `host.clear()`를 호출한다.

## 배포와 오버레이

`npm ci --ignore-scripts --prefix public-playground` 후 저장소 루트에서 `node tools/build-canvas.mjs out/canvas`를 실행한다. `out/canvas/morph-canvas.mjs`는 Canvas 백엔드와 브라우저 텍스트 호스트를 내보내는 단일 ESM 파일이다. `manifest.json`은 기준 Git 커밋, 관련 파일의 미커밋 변경 여부(`dirty`), 각 파일의 SHA-256을 기록한다. 배포물은 `dirty: false`인 커밋에서 만든다. 게시 트리에는 함께 생성된 `LICENSE`, `LICENSE-CAFFEINEWARE`, `NOTICE`를 둔다. 제3자 에셋을 추가하면 해당 에셋의 라이선스와 고지도 별도로 포함한다.

320×180 논리 화면은 안전 영역 안에서 균일하게 맞춘다. 안전 영역의 CSS 크기를 `w`, `h`라 하면 맞춤 배율 `s = min(w / 320, h / 180)`이다. 픽셀 경계를 선호하고 `s >= 1`이면 `floor(s)`를 사용할 수 있다. 1보다 작을 때 정수 1을 강제하면 화면이 잘리므로 맞춤 배율을 쓴다. 표시 크기는 `320*s` × `180*s`이고 안전 영역 안에 가운데 놓는다. 안전 영역은 호스트가 CSS `env(safe-area-inset-*)`와 컨테이너 경계로 구한다.

캔버스의 CSS 사각형을 표시 영역과 일치시키고 backing store를 `320*dpr` × `180*dpr`로 설정한 다음 2D 컨텍스트에 `setTransform(dpr, 0, 0, dpr, 0, 0)`을 적용한다. 크기나 DPR이 바뀌면 backing store와 변환을 다시 설정한다. 포인터는 캔버스의 `getBoundingClientRect()`를 `r`이라 할 때 `x=(event.clientX-r.left)*320/r.width`, `y=(event.clientY-r.top)*180/r.height`로 역변환한다. 표시 영역 밖의 입력과 빈 영역의 게임 전달 여부는 호스트가 결정한다. UI가 처리한 포인터 이벤트는 Babylon 게임 입력으로 전파하지 않는다.

호스트는 매 프레임 `render()`를 호출할 수 있다. 렌더는 뷰포트를 지우고 다시 그린다. 인스턴스는 `needsRender` 신호를 제공하지 않는다. 호스트가 렌더를 생략하려면 상태와 문서 변경뿐 아니라 폰트·이미지 준비, 캔버스 크기 변경과 외부 캔버스 내용 변경도 추적해야 한다. 렌더 결과의 진단은 호스트가 처리한다.
