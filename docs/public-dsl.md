# 공개 DSL

공개 DSL은 브라우저에서 [UIL v1](uil-v1.md) 문서로 컴파일하는 선언형 문법이다. [인벤토리](../public-dsl/examples/inventory.morph)와 [HUD](../public-dsl/examples/hud.morph)는 UIL v1 적합성 사례의 확정 배치, 자식 순서, 스타일, 이벤트, 바인딩을 재현한다.

```text
ui counter 320 180 {
  panel {
    size 320 180;
    row actions {
      at 16 16; size 288 32; gap 8;
      label gold { size 160 32; text "골드"; bindText "골드 {gold}"; }
      button open { size 120 32; text "인벤토리"; click "inventory.open"; }
    }
  }
}
```

## 문법

```ebnf
document = "ui", name, number, number, "{", panel, "}" ;
panel    = "panel", [name], "{", {node | property}, "}" ;
node     = kind, [name], "{", {node | property}, "}" ;
kind     = "panel" | "row" | "column" | "grid" | "label" | "button" | "icon" ;
property = keyword, literal, {literal}, ";" ;
```

`ui` 뒤의 두 수는 뷰포트의 너비와 높이다. 두 수는 양수여야 한다. 이름은 영문자나 `_`로 시작한다. 이름에는 영문자, 숫자, `_`, `-`를 쓸 수 있다. 이름은 대소문자를 구분한다. 같은 부모 아래에서 이름이 겹치면 컴파일러는 오류를 낸다. 이름 없는 노드의 UIL ID는 형제 인덱스를 사용한다.

수와 큰따옴표 문자열은 JSON 리터럴 문법을 사용한다. 수는 유한해야 한다. 정수가 필요한 곳에는 소수점과 지수 없이 적는다. 문자열은 한글과 이모지 등 유니코드 텍스트를 지원한다. 컴파일러는 UIL 소비자가 표현할 수 없는 제어 문자와 짝이 맞지 않는 서로게이트를 거부한다. 문법은 공백과 `//` 줄 주석을 허용한다. 작성자는 노드 안에서 각 속성을 순서에 관계없이 한 번씩 쓴다. 컴파일러는 자식 노드를 작성 순서대로 출력한다. `label`과 `icon`은 자식을 가질 수 없다. 문법은 함수 호출, 모듈, 변수, 산술식, 반복문을 지원하지 않는다.

### 배치와 내용

| 속성 | 값과 적용 범위 |
| --- | --- |
| `size` | 0 이상인 너비와 높이. `grid`를 제외한 모든 노드에서 필수다. |
| `at` | 부모의 왼쪽 위 기준 `x y`. 생략하면 `0 0`이다. 음수와 소수를 허용한다. `row`, `column`, `grid`의 직계 자식은 부모가 위치를 계산한다. |
| `gap` | `row`의 가로 간격 또는 `column`의 세로 간격. 0 이상이며 기본값은 0이다. 두 노드는 자식 위치를 계산한 뒤 UIL `panel`을 출력한다. |
| `cells` | `grid`에서 필수다. 열 수, 셀 너비, 셀 높이, 가로 간격, 세로 간격 순서다. 열 수는 양의 32비트 정수이고 나머지는 0 이상이다. 자식을 행 우선으로 배치하며 그리드 크기는 셀과 간격으로 계산한다. 자식 크기는 각 자식의 선언을 사용한다. |
| `text` | `label`과 `button`의 필수 문자열이며 빈 문자열을 허용한다. |
| `iconName` | `icon`의 필수 문자열이다. |
| `click` | `button`의 호스트 이벤트 이름이다. 영문자나 `_`로 시작하고 영문자, 숫자, `_`, `.`, `:`, `-`를 쓸 수 있다. |

### 스타일과 바인딩

| 속성 | 값 |
| --- | --- |
| `background`, `color`, `imageTint` | `"#RRGGBB"` 또는 `"#RRGGBBAA"` |
| `fontSize` | 양수 |
| `clip` | `true` 또는 `false` |
| `textAlign`, `verticalAlign` | 각각 `left`, `center`, `right` 또는 `top`, `middle`, `bottom` |
| `image` | 등록된 에셋 ID 문자열 |
| `imageSlice` | 왼쪽, 위, 오른쪽, 아래의 0 이상인 32비트 정수. `image` 또는 `bindImage`가 필요하다. |
| `bindText` | `label` 또는 `button`에 사용하는 문자열. `{상태 키}` 형태로 호스트 상태를 참조한다. 예시는 `"골드 {gold}"`다. |
| `bindWidth`, `bindVisible`, `bindImage` | 호스트 상태 키 문자열 |

상태 키는 영문자나 `_`로 시작한다. 이후에는 영문자, 숫자, `_`, `.`, `-`를 허용한다. 점도 키에 포함된다. `constructor`와 같은 `Object.prototype`의 속성 이름은 상태 키로 사용할 수 없다. `bindText`에서 중괄호는 유효한 상태 키 참조에만 쓸 수 있다.

등록된 정적 에셋 ID는 `button`, `corner`, `gold`, `health-bar`, `health-fill`, `hero-portrait`, `panel-frame-small`이다. 컴파일러가 등록 에셋 ID를 `../games/assets/ui/` 아래의 PNG 상대 경로로 변환한다. 호스트는 이벤트와 이미지 바인딩 상태를 제공한다. 호스트는 렌더링하기 전에 이미지 바인딩에 사용할 에셋의 허용 범위를 적용한다.

## 컴파일 API

```js
import { compileDsl } from './public-dsl/compiler.mjs';

const result = compileDsl(source);
if (result.ok) {
  const json = JSON.stringify(result.document);
  // json을 UIL 소비자에 전달한다.
} else {
  const { code, message, position } = result.diagnostics[0];
  // position.line과 position.column은 1부터, position.offset은 0부터 센다.
}
```

`compileDsl`은 문자열을 받아 동기적으로 실행되는 브라우저 ES 모듈이다. 성공하면 `compileDsl`은 `document`를 반환한다. 저작 입력을 거부하면 `compileDsl`은 `diagnostics`에 첫 오류를 담아 반환한다. 컴파일러는 오프셋과 열을 UTF-16 코드 단위로 계산한다. 컴파일러는 CRLF를 줄바꿈 하나로 센다. [공개 플레이그라운드](../public-playground/README.md)는 컴파일 모듈을 브라우저 Worker에서 실행한다. 공개 플레이그라운드는 별도의 미리 보기 상한을 적용한다.

## 컴파일 상한

| 검사 | 허용 상한 | 진단 코드 |
| --- | ---: | --- |
| UTF-8 소스 바이트 | 65,536 | `source-limit` |
| 토큰 수. 공백, 주석, EOF 제외 | 8,192 | `token-limit` |
| 디코딩한 문자열과 이름·수 토큰의 UTF-16 길이 | 1,024 | `literal-limit` |
| 노드 깊이. 루트가 1 | 24 | `depth-limit` |
| 노드 수. 루트 포함 | 512 | `node-limit` |
| `JSON.stringify(document)`의 UTF-8 바이트 | 131,072 | `output-limit` |

LF 소스 기준으로 인벤토리는 12,374바이트, 132노드, 깊이 6, 출력 25,590바이트다. HUD는 1,394바이트, 13노드, 깊이 3, 출력 2,490바이트다.

작업자는 저장소 루트에서 `node --test public-dsl/compiler.test.mjs`를 실행한다. 테스트는 문법과 경계 사례를 확인한다. 테스트는 두 예제를 기존 UIL v1 사례와 비교한다. `node tools/verify.mjs`도 컴파일러 테스트를 포함한다.
