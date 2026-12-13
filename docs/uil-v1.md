# UIL v1 소비 계약

[`UI.document`](../src/Morph.Core/Dsl.fs)는 저작 트리의 배치를 계산하고 논리 ID를 부여한다. [`UI.json`](../src/Morph.Core/Json.fs)은 배치 결과를 UIL v1 JSON으로 직렬화한다.

## 문서와 노드

- 문서는 다음을 담는다: `version: 1`, 문자열 `name`, 양수 픽셀 크기 `viewport.width`와 `viewport.height`, `panel` 타입의 `root`.
- 각 노드의 `id`는 비어 있지 않은 문서 내 고유 문자열이다. 코어가 만드는 ID는 문서 이름과 조상 경로를 포함한다. 명명한 노드는 이름의 URI 이스케이프 값을 경로에 쓴다. 이름 없는 노드는 형제 인덱스를 경로에 쓴다. 명명한 노드는 같은 부모에서 형제 순서가 바뀌어도 ID를 유지한다. 소비자는 ID를 그대로 비교한다. 소비자는 ID를 이벤트와 바인딩에 사용한다.
- `kind`는 `panel`, `grid`, `label`, `button`, `icon` 중 하나다. `label`과 `button`에는 문자열 `text`가 있다. `icon`에는 문자열 `icon`이 있다. 코어는 `grid`의 열 수, 셀 크기, 간격을 메타데이터로 남긴다. 배치는 각 자식의 확정 좌표를 사용한다.
- `layout.x`, `layout.y`는 부모의 왼쪽 위에서부터 잰 픽셀 좌표다. 루트 좌표의 기준은 뷰포트다. `layout.width`와 `layout.height`는 0 이상의 픽셀 크기다. 네 수는 유한해야 한다. 좌표에는 소수와 음수가 올 수 있다. 노드는 뷰포트 밖에 배치될 수 있다. 저작자는 `style.clip`으로 클리핑을 요청한다.
- `children` 배열은 저작 트리의 자식 순서를 보존한다. 코어는 빈 배열도 출력한다. 코어는 기본 스타일을 빈 객체로 출력한다. 코어는 설정한 이벤트와 바인딩을 `events`, `bind`에 기록한다.

## 저작용 의미 IR

의미 IR(이하 IR)은 재배치와 변환에 필요한 다음 정보를 보존한다: 컴포넌트 계층과 논리 참조, 입력 출처, 고정 크기·`Hug`·`Fill`·`Percent` 제약, 행·열 흐름, 간격·여백·정렬, 최소·최대 크기. IR은 스타일과 리소스의 선언, 이벤트 의도, 바인딩과 상태의 연결도 유지한다. 현재 코어의 `LayoutSpec`에는 배치 제약이 들어 있다. 직렬화는 `Node.spec`을 제외한다. 크기를 다시 계산할 때 코어는 저작 입력으로 돌아간다.

IR의 형식과 UIL의 인코딩은 각각 버전 관리할 수 있다. v1의 확정 좌표만으로는 `Hug`와 고정 크기처럼 같은 배치를 만든 저작 의도를 구분할 수 없다. 설계 근거는 [확장 설계의 초기 질문](morph-ui-expansion-draft.md#첫-이슈의-설계-질문과-답)과 [GH-1 명세](spec/GH-1-uil-v1.md)에 있다.

## 이미지, 이벤트, 바인딩

- 이식 가능한 9-slice는 `style.image`에 이미지 경로를 지정한다. 9-slice는 `style.imageSlice`에 왼쪽·위·오른쪽·아래 순서로 픽셀 경계를 기록한다. 경계는 0~2,147,483,647 범위의 JSON 정수 표기(`1`)로 쓴다. UXML 출력기는 소수점·지수 표기(`1.0`, `1e0`)를 거부한다. 그래서 내보내기 입력을 만드는 작업자는 표기도 확인한다.
- `events`는 생략할 수 있다. 선언한 `events`는 객체다. `click` 키가 있으면 `click`의 값은 문자열이어야 한다. 호환 가능한 클릭 방식은 다음과 같다: `button`에 비어 있지 않은 이벤트 이름을 선언하고, 호스트가 이벤트 이름과 논리 ID를 받는다.
- 클리핑된 자식의 클릭은 조상 클립 사각형의 교집합에서 받는다. 각 사각형의 왼쪽·위쪽 경계는 입력 영역에 포함된다. 오른쪽·아래쪽 경계는 입력 영역에서 제외된다. `bind.width`가 조상 너비를 바꾸면 너비가 바뀐 조상의 클립도 바뀐다.
- `bind.text`는 `label`과 `button`의 `{키}`를 호스트 상태의 값으로 치환한다. 값이 없거나 `null`이면 런타임은 빈 문자열을 쓴다. 숫자 표기가 같아야 하면 호스트가 포맷한 문자열을 전달한다. `bind.width`는 확정된 너비에 0~1 범위로 제한한 숫자 상태를 곱한다. 값이 없거나 숫자가 아니면 런타임은 원래 너비를 사용한다. `bind.visible`의 상태가 없거나 `null`이면 런타임은 노드를 표시한다. 명시적인 `false`이면 런타임은 노드를 숨긴다. 이식 가능한 상태에는 불리언을 사용한다.
- `bind.image`에 연결된 상태가 비어 있거나 없으면 런타임은 `style.image`로 돌아간다. 정적 이미지를 읽을 수 없으면 런타임이 경고를 내고 배경을 유지한다. 바인딩에 지정한 이미지의 로드 실패 처리와 수명주기는 각 런타임의 책임이다.

## 엔진별 기능

| 기능 | Godot | Three.js | Unity UI Toolkit |
| --- | --- | --- | --- |
| UIL JSON으로 객체 생성 | `load_document`로 논리 ID와 자식 순서를 보존한 `Control` 트리 생성 | `buildUil`로 호스트 씬에 붙이는 `THREE.Group` 생성. 부모 기준 좌표를 합산하고 논리 ID로 객체 조회 | 런타임 UIL 로더 미지원. 에미터가 논리 ID, 트리와 확정 좌표를 UXML로 출력 |
| 에디터에서 씬·에셋으로 열기 | 플러그인이 `Control` 씬을 `.tscn`으로 저장. 호스트가 인스턴스에 `bind_scene` 호출 | 에디터 임포트 미지원. 브라우저 미리 보기 제공 | UXML·USS 에셋 임포트와 에디터 미리 보기 지원 |
| 이미지·틴트·9-slice | 정적 이미지와 바인딩 이미지에 적용 | 정적 이미지와 바인딩 이미지에 적용 | 정적 배경 이미지·틴트·9-slice를 USS로 출력. `icon`은 툴팁이 있는 요소로 대체 |
| 클리핑·가로 및 세로 텍스트 정렬 | 지원 | 지원. 호스트 렌더러에서 `localClippingEnabled` 설정 | UIL 클리핑·정렬 미지원. 생략한 필드는 선택 진단에 기록 |
| 클릭 | 버튼에서 논리 ID와 이벤트 이름을 시그널로 전달 | `pick`이 클릭 대상을 반환. `mountUil`은 DOM 이벤트 발행 | 버튼 선언을 사이드카로 출력. 클릭 실행 미지원 |
| 상태 바인딩 | 텍스트·너비·표시·이미지 지원. 같은 로더로 상태 유지 | 텍스트·너비·표시·이미지 지원. 호스트가 상태를 공급 | 텍스트·너비·표시 선언을 사이드카로 출력. 바인딩 실행 및 이미지 바인딩 출력 미지원 |
| 런타임 문서 교체 | 샘플의 `--watch`가 유효한 JSON으로 트리를 교체. 로드 실패 시 기존 트리 유지 | `mountUil`의 `setDocument`와 URL 갱신으로 교체. 검증 실패 시 기존 트리 유지 | 미지원 |
| 인벤토리 리소스 아틀라스 | 등록 PNG 패킹과 원본 폴백 지원. JSON·바이너리 런타임에서 선택. 공통 24칸의 원본·아틀라스 프레임은 불일치하며 샘플링 경계의 픽셀 동일성을 보장하지 않음 ([#44 조사](benchmarks/gh-44/results.md), [GH-30 실행 기록](evidence/gh-30/README.md)) | Godot 아틀라스 소비 미지원 | Godot 아틀라스 소비 미지원 |
| 바이너리 UIL v1 | `.muil` 출력과 호스트 로드 지원 | 미지원 | 미지원 |
| 정적 래퍼 평탄화 | 미지원 | `buildUil`·`mountUil`에서 선택. 기본값 꺼짐 | 미지원 |

다음 표는 공통 fixture 외의 실행 증거와 재현 절차다. 결과는 기록된 환경과 사례에 한정한다.

| 엔진 | 실행 증거와 재현 |
| --- | --- |
| Godot 4.5.1 | [GH-30 실행 기록](evidence/gh-30/README.md): Windows, OpenGL 3.3의 렌더 텍스처, 합성 입력 및 헤드리스 테스트와 명령. 공통 24칸 아틀라스 프레임은 불일치했다. [런타임 절차](../runtimes/godot/README.md) · [바이너리 절차](../runtimes/godot/binary/README.md) |
| Three.js 0.170.0 | [GH-31 브라우저 실행 기록](phase2-threejs-validation.md): Windows, Edge 158 헤드리스 WebGL 2에서 24·100칸과 HUD 프레임, 합성 클릭과 자동화된 Tab, 교체·해제를 확인했다. 실행 명령과 캡처를 제공한다. [런타임 절차](../runtimes/threejs/README.md#검증) |
| Unity UI Toolkit 6000.4.9f1 | [GH-32 실행 기록](phase2-unity-validation.md): Windows EditMode 12개 통과. 임포트된 계층·스타일과 사이드카 선언·진단을 검사했다. 재현 명령은 기록과 [Unity 절차](../runtimes/unity/README.md#editmode-검증)에 있다. |

### 패스와 측정 결과

현재 측정에서 성능 이득이 입증되어 채택된 패스는 없다. 다음 표의 선택 기능 구현과 벤치마크 채택 판정은 별개다. 조건·원시 표본·재현 명령은 결과 문서에 있다.

| 패스 | 구현 범위와 판정 | 근거 |
| --- | --- | --- |
| Godot 아틀라스 | JSON·바이너리에서 선택 가능. GH-27의 24·100칸은 각각 프레임 불일치 또는 비용 상한 초과로 reject. | [GH-27](benchmarks/gh-27/results.md) · [GH-44 조사](benchmarks/gh-44/results.md) |
| Godot 바이너리 UIL | 선택 가능. GH-27의 24칸은 비교군·이득 부족으로 defer, 100칸은 비용 상한 초과로 reject. | [GH-27](benchmarks/gh-27/results.md) |
| Three.js 정적 래퍼 평탄화 | 선택 가능, 기본 꺼짐. GH-27의 래퍼 부하는 프레임 비용 상한 초과로 reject. | [GH-27](benchmarks/gh-27/results.md) |
| Three.js 바인딩 의존성 분석 | 실험 옵션, 기본 꺼짐. 100개 패널 합성 부하에서 이득 미확인과 비교군·계측 부족으로 defer. | [GH-28](benchmarks/gh-28/results.md) |
| Three.js 정적 배경 기술자 공유 | 색상·불투명도 기술자만 공유하는 실험 옵션, 기본 꺼짐. 101개 패널 합성 부하에서 이득 미확인과 비교군·계측 부족으로 defer. | [GH-29](benchmarks/gh-29/results.md) |

GH-27은 Windows 11, Ryzen 7 3700X, RTX 2080 SUPER에서 예열한 실행의 12개 블록을 측정했다. Godot 원본 실행의 이미지 검사는 노드 존재만 확인한다. 그래서 GH-27은 이미지 동등성을 입증하지 못한다. 공통 인벤토리의 수작업 비교군도 없다. Unity 수치는 에디터 임포트·복제에 한정한다. GH-28·29는 같은 CPU의 Node.js 헤드리스 합성 부하에서 각 10회 예열, 30개 교대 블록을 사용했다. 두 결과의 경과 시간은 CPU 사용 시간이 아니다. [공통 측정 절차](phase2-benchmark.md)

### 알려진 한계

- Godot 공통 24칸 아틀라스의 첫 프레임은 원본과 다르다. [#44 조사](benchmarks/gh-44/results.md)는 GPU 한 대에서 검 아이콘 픽셀 206개 차이를 관찰했다. 조사는 원인을 확정하지 못했다.
- Godot GUI 직접 조작과 Unity 미리 보기 캡처는 미실행이다. 컴퓨터 제어 런타임이 Windows 보안 검사에 차단되었다. [#30](https://github.com/gze1206/morph-ui/issues/30)과 [#32](https://github.com/gze1206/morph-ui/issues/32)는 열려 있다.
- 작업자는 실제 사용자의 수동 입력을 실행하지 않았다. Godot과 Three.js의 입력 기록은 합성 입력이나 브라우저 자동화다.
- GH-27은 차가운 실행, HUD 갱신·교체 성능, Unity 런타임을 측정하지 않았다. GH-28·29는 실제 프레임과 동등한 수작업 비교군을 측정하지 않았다. 각 결과 문서의 추가 제한을 따른다.
- 엔진별 기능 표는 진행 중인 [#42](https://github.com/gze1206/morph-ui/issues/42)의 .NET 11·netstandard2.1과 [#46](https://github.com/gze1206/morph-ui/issues/46)의 백엔드 계약을 반영하지 않았다.

### 선행 PR의 Godot 검증 기록

다음 표는 각 PR 본문에 기록된 작성자 로컬 실행 여부다. CI는 Godot을 생략한다. 그래서 CI는 로컬 실행을 대신하지 않는다. 후속 실행은 선행 PR 자체의 검증 기록을 바꾸지 않는다.

| PR | Godot 실행 기록 |
| --- | --- |
| [#35](https://github.com/gze1206/morph-ui/pull/35) (#20), [#37](https://github.com/gze1206/morph-ui/pull/37) (#26), [#40](https://github.com/gze1206/morph-ui/pull/40) (#28), [#41](https://github.com/gze1206/morph-ui/pull/41) (#29) | 공통 검증에서 생략했다. |
| [#39](https://github.com/gze1206/morph-ui/pull/39) (#32) | main 통합 전 전체 검증에서 미실행. 통합 후 Unity 관련 검증만 재실행했다. |
| [#36](https://github.com/gze1206/morph-ui/pull/36) (#25), [#38](https://github.com/gze1206/morph-ui/pull/38) (#27), [#43](https://github.com/gze1206/morph-ui/pull/43) (#30), [#45](https://github.com/gze1206/morph-ui/pull/45) (#31) | Godot 4.5.1을 포함한 공통 검증 통과를 기록했다. #38의 독립 검수자는 Godot을 실행하지 못했다. |
| [#48](https://github.com/gze1206/morph-ui/pull/48) (#44) | 작성자가 그래픽 프레임 캡처를 실행했다. 독립 검수자는 그래픽 실행을 재현하지 못했다. 공통 Godot 검증 통과는 기록하지 않았다. |

## 진단과 허용 차이

테스트는 필수 필드 누락, 중복·빈 ID, 잘못된 이벤트·바인딩 타입을 공유 사례에서 오류로 확인한다. 소비자는 다음 방식으로 오류를 전달한다: Godot은 반환값 `null`과 `loader.error`, Three.js는 `Invalid UIL: …` 예외, UXML은 예외와 CLI 종료 코드 1. 현재 소비자는 진단에서 오류 위치를 항상 제공하지 않는다. UXML CLI에 선택 진단 경로를 지정하면 CLI는 출력에서 생략하거나 대체한 기능을 노드 ID별로 기록한다.

| 입력 | Godot | Three.js | UXML |
| --- | --- | --- | --- |
| `children` 생략 | 빈 배열로 해석 | 빈 배열로 해석 | 필수 필드 오류 |
| 0인 뷰포트 너비, 비유한 좌표 | `Invalid viewport size`, `Invalid layout` | `document`, `layout` 오류 | `Invalid viewport size`, `Invalid x` 등 필드 오류 |
| 음수 노드 너비 | 입력을 수용하며 네이티브 크기 제약을 적용 | `layout` 오류 | 값을 그대로 출력 |
| 소수 9-slice 경계 | 경계 오류 | 수용 | 정수 경계 오류 |
| 정수값의 소수점·지수 표기 | 수용 | 수용 | 정수 경계 오류 |
| `Int32` 최댓값을 넘는 정수 9-slice 경계 | 입력 검증에서 수용 | 수용 | 정수 경계 오류 |
| 패널의 이름 있는 `events.click` | 경고를 내고 연결 생략 | 클릭 대상으로 수집 | 사이드카에서 생략 |
| 그 외 이벤트 키(예: `events.hover`) | 노드 ID와 이벤트 키를 경고에 기록 | 노드 ID와 이벤트 키를 `unsupported-event` 진단에 기록 | 사이드카에서 생략 |
| 버튼의 빈 `events.click` | 빈 이름으로 시그널 연결 | 클릭 대상에서 제외 | 빈 문자열을 사이드카에 기록 |

호환 가능한 출력은 자식 배열과 정수 9-slice 경계, 0 이상의 너비를 기록한다. 공유 사례는 음수 위치, 소수 위치, 0 크기, 뷰포트 밖 위치를 포함한다. 로컬 플레이그라운드는 Three.js 검증 뒤 가로 범위 초과를 오류로 표시한다. 로컬 플레이그라운드는 세로 범위 초과를 경고로 표시한다. 공개 DSL과 미리 보기의 한도는 [공개 플레이그라운드 정책](../public-playground/README.md#입력과-에셋-정책)을 따른다.

## 호스트가 제한할 입력

소비자는 에셋 기준 경로로 상대 경로를 해석한다. Godot은 절대 파일 경로도 연다. Three.js는 해석된 URL을 이미지 로더에 전달한다. 외부 문서를 받는 호스트는 허용한 파일 범위나 URL 출처만 해석한다. 호스트는 정적 이미지와 바인딩 이미지 모두에 같은 정책을 적용한다.

Three.js는 응답 본문을 메모리에 읽고 트리를 재귀 방문한다. Godot은 트리를 반복 방문하고 노드마다 객체를 만든다. UXML CLI는 파일 전체를 읽은 뒤 .NET JSON 파서의 깊이 제한을 적용한다. 호스트는 외부 입력을 소비자에 전달하기 전에 바이트 크기, 노드 수, 깊이 상한을 적용한다. 공개 플레이그라운드는 등록 PNG에만 접근한다. 공개 플레이그라운드는 소스·출력 크기, 노드 수와 깊이에 상한을 적용한다.

## 적합성 검증

[공통 사례 목록](../tests/fixtures/uil-v1/cases.json)의 `path`는 `tests/fixtures` 기준 경로다. 작은 오류 입력은 `document`에 넣는다. `diagnostics`의 `null`은 소비자가 입력을 수용한다는 뜻이다. 문자열은 오류 메시지를 뜻한다. `observations`에는 구조와 기하, 9-slice, 클릭, 바인딩의 기대 결과를 담는다. 테스트는 각 상태 갱신을 이전 상태와 병합한다.

작업자는 저장소 루트에서 다음 명령을 실행한다.

```sh
dotnet test tests/Morph.Core.Tests
dotnet test tests/Morph.Emit.Uxml.Tests
node --test runtimes/threejs/uil-loader.test.js
godot --headless --path runtimes/godot --script res://tests/test_uil_v1.gd
```

코어 검사는 인벤토리와 HUD 출력이 공유 입력과 일치하는지 비교한다. Godot 검사는 생성된 객체의 속성과 클릭 시그널을 확인한다. Three.js 검사는 검증기와 좌표·이벤트·바인딩·9-slice 계산을 검사한다. UXML 검사는 텍스트 출력과 사이드카를 비교한다. Unity EditMode 테스트는 공통 fixture를 변환한다. 이어서 테스트는 임포트된 트리와 배치·스타일, 사이드카 선언과 진단을 확인한다. 공통 사례는 구조와 동작을 비교한다. 공통 사례는 엔진 간 픽셀 일치를 검사하지 않는다.

[교체 fixture](../tests/fixtures/uil-v1/replacement.json)는 사전 빌드와 런타임에서 같은 문서를 실행한다. 테스트는 다음을 비교한다: 좌표, 상태 병합, 이전 트리 유지, 리스너·자원 해제, 이미지 폴백, 클립 안팎과 경계의 입력, 미지원 이벤트 진단. 작업자는 Godot 4.5.1 stable에서 `godot --headless --path runtimes/godot --script res://tests/test_replacement_conformance.gd`로 실행한다. 작업자는 [브라우저 검증 절차](../runtimes/threejs/README.md#검증)에 따라 Three.js를 실행하고 GH-4 항목 세 개의 `PASS`를 확인한다.
