# GH-46 capability 협상

이 문서는 ADR 0004의 S3 구현 범위를 설명한다. capability 버전은 공개 API 버전, UIL 문서 버전과 독립이다. .NET의 `BackendCapability`는 이름과 정수 버전을 구분한 값이며 `BackendCapabilities`는 표준 요구를 제공한다.

| 표준 이름 | 버전 | 의미 |
| --- | --- | --- |
| `morph.render` | 1 | 런타임의 기본 렌더 의미 |
| `morph.text` | 1 | 폰트 준비·측정·표시와 폴백 경고를 위한 선택 텍스트 기능 후보 |
| `morph.resource` | 1 | 논리 리소스 요청·취소·완료·소유권 관리를 위한 선택 기능 후보 |
| `morph.pointer` | 1 | 포인터 입력 |
| `morph.keyboard.activate` | 1 | 키보드 활성화 입력 |
| `morph.tool.emit` | 1 | 툴타임 산출 |

`morph.text`와 `morph.resource`는 언어 중립 의미를 정리한 후보이며 이름과 버전은 최초 안정 API 기준선에서 확정한다. 공개 텍스트 세션 후보는 .NET과 Canvas·Phaser 표면 경로에 구현했다. 공개 리소스 슬롯 후보는 .NET과 Canvas·Phaser 기본·표면 경로에 구현했다.

이 묶음의 capability 협상은 요구 버전과 제공 버전이 정확히 일치할 때만 성공한다. 버전은 양의 정수이며 더 크거나 작은 다른 양수 버전의 호환성을 가정하지 않는다. 대문자 이름은 비교 전에 잘못된 이름으로 거부한다. null 요구 배열은 잘못된 입력이고 빈 배열은 추가 요구가 없음을 뜻한다. 런타임 렌더 백엔드는 빈 배열이라도 기본 렌더 의미를 제공한다. 현재 내부 `Tooling.emit`은 산출기와 무관하게 `morph.tool.emit` 버전 1만 협상하며 렌더 장치가 필요 없다. 산출기별 capability 선언이나 확장 기능 협상은 아직 제공하지 않으며 #47 기준선 전에 별도로 검토한다. 산출 대상은 별도로 검증한다.

표준 이름은 `morph.<기능>`으로 시작한다. 확장 이름은 `ext.<소유자>.<기능>`으로 시작하며 뒤에 추가 구간을 둘 수 있다. 점으로 구분한 각 구간은 ASCII 소문자로 시작하고 소문자·숫자·하이픈만 포함하며 하이픈으로 끝나지 않는다. 이름 전체는 최대 128자다. .NET 구현자는 `BackendCapabilities.IsValidName`으로 문법을 확인할 수 있다. 이 분리는 이름 문법만 검사하며 소유자 신원을 증명하지 않는다. 각 확장 패키지는 자기 소유자 구간의 충돌 방지를 관리한다. `ext.morph`와 `ext.ext`도 확장 접두사 아래의 소유자 이름이며 표준 `morph` 접두사와 구분된다.

잘못된 목록, 이름, 버전은 각각 `invalid-capabilities`, `invalid-capability-name`, `invalid-capability-version`으로 거부한다. 문법이 맞지만 지원하지 않는 이름은 `unsupported-capability`, 지원하는 이름의 다른 양수 버전은 `unsupported-capability-version`으로 거부한다. 진단은 `error` 심각도와 `capability` 필드를 담는다. 동일한 [언어 중립 fixture](../tests/fixtures/backend-capabilities.json)를 인메모리와 외부 패키지 구현에서 재생한다. 표준 식별자 추가와 공개 API 호환성은 ADR 0003과 #47의 기준선 절차를 따른다.

여러 오류가 함께 있으면 구현마다 서로 다른 오류를 먼저 반환할 수 있다. 기본 렌더 부재와 미지원 요구가 동시에 있으면 인메모리는 기본 렌더 부재를 먼저, JavaScript 시제품은 요구 목록의 첫 실패를 먼저 반환한다. 인메모리와 외부 예제는 각자의 문서 검증을 요구 목록 검사보다 먼저 수행하며, 지원 범위 차이에 따라 반환 진단이 다를 수 있다. 요구 목록을 검사할 때는 순서상 첫 실패를 반환한다. 인메모리 툴타임은 문서와 빈 대상, 요구 목록을 검사한 뒤 산출기에서 대상 지원 여부를 검사한다. 잘못된 이름의 원인에는 입력을 그대로 넣지 않는다.

Canvas·Phaser JavaScript 시제품은 `required`에 `{ name, version }` 객체 배열을 받으며 런타임 공통 fixture를 Canvas와 Phaser 기본·표면 경로에서 재생한다. 정수 버전의 허용 범위는 .NET `Int32`와 같고 양수만 유효하다. 문법 오류, 버전 오류, 미지원 이름과 버전 불일치는 위의 코드와 같은 구조화 진단으로 거부한다. 요구 목록의 이름과 버전을 먼저 복사한다. Canvas와 Phaser 기본 경로는 문서와 요구를 판정한 뒤 호스트의 기본 그리기 메서드를 조회한다. Phaser 표면 경로는 표면의 `getContext`를 호출해 컨텍스트를 얻은 뒤 문서와 요구를 판정하고 기본 그리기 메서드를 조회한다. JavaScript에서는 상속된 `name`과 `version` 속성도 읽는다. 이 순서는 이후 호스트·문서 getter가 원래 요구 목록을 바꿔 미지원 요구를 통과시키지 못하게 한다. 요구 목록을 읽을 때의 getter·반복자 실패는 구조화 진단으로 보존하며, 문서 검증과 순서상 앞선 요구의 실패가 우선할 수 있다. 기본 그리기 메서드가 없는 컨텍스트는 `unsupported-capability`와 `morph.render` 원인으로 거부하며, Canvas와 Phaser 기본·표면 경로에서 공통 fixture의 `renderAvailable: false` 사례를 재생한다. 렌더 호스트 자체가 없거나 호스트 getter가 실패하면 별도의 `invalid-host`로 거부한다. Phaser 기본 Graphics 경로에서 `scene.add.graphics()`가 null을 반환하거나 그리기 메서드가 없으면 기본 렌더 미지원으로 거부한다. scene이나 `scene.add.graphics`가 없거나 Graphics의 정리 메서드가 없으면 `invalid-host`로 거부한다. 현재 툴타임 fixture는 인메모리 산출기의 두 .NET 타깃에서 재생하며, 독립 외부 예제는 런타임 사례를 재생한다.

기존 버전 없는 문자열 요구는 안정 API가 아닌 이전 시제품 형태이며 더 이상 받지 않는다. 호스트는 `render`, `pointer`, `keyboard.activate`를 각각 `morph.render`, `morph.pointer`, `morph.keyboard.activate` 이름과 버전 1의 객체로 바꾼다. 텍스트 호스트가 있으면 `morph.text@1`을 제공하며 이전 `ext.morph.text@1`은 별칭 기간 없이 즉시 거부하므로 외부 호스트도 이름을 바꾸기 전에는 생성에 실패한다. 이 이름으로 요구한 뒤 선택 텍스트 세션과 토큰을 사용할 수 있다. 리소스 슬롯은 이미지 설정과 무관하게 `morph.resource@1`로 제공한다. 이전 `ext.morph.image@1` 요구는 별칭 기간 없이 즉시 거부하므로 외부 호스트는 이름을 바꾸기 전 생성에 실패한다. 이미지 옵션을 켠 컨텍스트에 `drawImage`가 없으면 `invalid-host` 진단으로 거부한다. `@1`은 문서의 표기이며 실제 객체는 이름과 정수 버전을 별도 필드에 담는다. 이름과 지원 범위는 #47 기준선 결정에서 검토한다. 예를 들어 이전 `required: ['render', 'image']` 호출은 다음처럼 바꾼다.

```js
required: [
  { name: 'morph.render', version: 1 },
  { name: 'morph.resource', version: 1 },
]
```

Canvas·Phaser 시제품의 진단 sink와 fallback 규칙은 [Canvas 문서](../runtimes/canvas/README.md)에 정리한다. 나머지 공식 백엔드의 이식은 아직 남아 있다.

동일 이름에 여러 버전을 요구하면 각 항목을 독립적인 필수 요구로 검사한다. 두 버전이 모두 지원되는 경우에는 모두 만족할 수 있으며, 현재 구현은 버전 1만 지원하므로 다른 버전이 포함되면 거부한다.
