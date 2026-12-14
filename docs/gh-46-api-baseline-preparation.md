# GH-46 백엔드 안정 API 기준선 준비

상태: 검토 후보. 이 문서는 기준선의 승인, 패키지 공개 범위의 확정 또는 배포 허가가 아니다. [명세 AC-12](spec/GH-46-backend-contract.md), [ADR 0003](decisions/0003-stable-backend-api.md)과 [ADR 0004](decisions/0004-backend-api-shape.md)를 기준으로 최초 안정 배포 전에 결정·검증할 항목을 모은다. 최초 안정 API 기준선은 운영자가 별도로 승인하며 패키지별 실제 표면과 배포는 #47에서 확정한다. 기존 선택지의 근거는 [공개 API 결정 검토](GH-46-public-api-review.md), 전환 검토와 공개 컴파일 패스 제외는 [릴리스 검토 준비](gh-46-release-review-preparation.md)를 따른다.

## 조사 범위와 한계

기준은 main 커밋 `00f34bfedfbdc927f34f5670a330ac1282b190e2`의 `Morph.Core`다. `dotnet build src/Morph.Core/Morph.Core.fsproj -c Release --disable-build-servers`로 `net11.0`과 `netstandard2.1`을 빌드하고 .NET 11.0.100의 F# Interactive에서 각각 `Assembly.LoadFrom`과 `GetExportedTypes()`를 사용했다. 두 산출물에서 공개 타입은 각각 77개이고 `Morph.Core.Backend`는 각각 17개다. 정렬한 공개 타입명과 백엔드 타입의 `Public | Instance | Static | DeclaredOnly` 멤버 문자열이 두 타깃에서 일치했다. 이 비교는 두 타깃의 타입명과 백엔드 선언 멤버만 대상으로 하며, 비백엔드 멤버·상속 멤버·generic 제약·nullability·속성·사용자 정의 수정자나 바이너리 호환성 전체를 비교하지 않았다. `netstandard2.1` 어셈블리는 메타데이터 전용 컨텍스트가 아닌 .NET 11 호스트에 로드해 리플렉션했다. 참조 타입이 해당 호스트 프레임워크에서 해석되므로 독립 실행 환경의 ABI나 전체 메타데이터를 증명하지 않는다. 이 목록은 조사 시점의 관찰이며 확정된 허용 목록이 아니다.

이 조사 이후 공개 후보 `InMemoryBackend`, `morph.text@1`과 `morph.resource@1` 선택 계약이 추가됐다. 인메모리 타입은 공개 계약의 참조 어댑터이며 이 추가분은 아래 `00f34bf` 조사 목록과 개수에 포함되지 않는다. 실제 최초 기준선 후보는 모든 후속 변경을 반영해 다시 추출하고 승인을 받아야 한다.

### 관찰된 백엔드 공개 표면

| 타입 | 선언된 주요 공개 멤버와 역할 |
| --- | --- |
| `IBackend` | `TryCreate(Document, BackendCapability[], out IBackendInstance, out BackendDiagnostic)` |
| `IBackendInstance` | `IDisposable` 상속, `SetState`, `GetState`, `SubmitFrame`, `TryReplace` |
| `IBackendRenderSink` | `Submit(ReadOnlySpan<BackendRenderCommand>)` |
| `IBackendWithDiagnostics` | `IBackend` 상속, `TryCreateWithDiagnostics` |
| `IBackendDiagnosticSink` | `Emit(BackendDiagnostic)` |
| `IBackendInput` | `Supports`, `SupportsKey`, `FocusedId`, `TryDispatch(ReadOnlySpan<BackendInput>, Span<BackendEvent>, out int, out BackendDiagnostic)` |
| `BackendCapability` | `(string Name, int Version)` 생성자와 읽기 속성, F# 구조적 비교·동등성 멤버 |
| `BackendCapabilities` | `Render`, `Pointer`, `KeyboardActivate`, `ToolEmit`, `IsValidName` |
| `BackendDiagnostic` | 코드·심각도·노드 ID·필드·원인 생성자와 읽기 속성 |
| `BackendEvent` | ID·이벤트 생성자와 읽기 속성, F# 구조적 비교·동등성 멤버 |
| `BackendInputKind`, `BackendInput` | `PointerClick`, `KeyDown` 열거값 및 대응 입력 팩터리·읽기 속성 |
| `BackendRect`, `BackendImageSlice` | 의미별 좌표·경계 읽기 속성과 `Create` |
| `BackendRenderImage`, `BackendRenderText` | 이미지·텍스트 선언 읽기 속성과 `Create` |
| `BackendRenderCommand` | 노드·종류·사각형·클립·가시성·배경·이미지·텍스트 읽기 속성과 `Create` |

표는 접근자와 F#이 자동 생성한 `Equals`, `GetHashCode`, 비교 인터페이스 등의 CLR 멤버를 일일이 나열한 API 승인 목록이 아니다. 생성 멤버, 접근자 가시성, readonly 특성, 기본값 및 예외 동작도 기준선 검토 대상이다. `BackendEvent`는 `[<Struct>]`이며 `IsReadOnly` 특성이 없다. `BackendCapability`, `BackendInput`과 의미별 렌더 값은 `[<Struct; IsReadOnly>]`다. 이 차이를 최초 기준선 전에 검토한다. 공개 `IBackend`의 서명은 `Morph.Core.Document`에 의존한다. 따라서 백엔드 네임스페이스만 고정하고 `Document`·`Node`·`Layout`·`Style` 등의 실제 공개 의존성을 제외한 채 전체 호환성을 주장할 수 없다. UIL 모델과 F# DSL을 어떤 패키지에서 어느 범위로 안정화할지는 #47에서 결정한다.

인메모리 인스턴스의 실제 구현·툴타임 산출기와 의미 IR은 현재 내부 구현이다. 텍스트와 리소스 서비스는 후보 공개 인터페이스를 제공한다. `BackendCapabilities.ToolEmit`이 공개되어 있다는 사실만으로 공개 툴타임 인터페이스나 산출기별 capability 협상이 존재하는 것은 아니다. 첫 배포에서 외부 컴파일 패스는 제외한다. `tests/PassSurfaceProbe`는 선택한 금지 이름과 내부 의미 IR 참조의 유출을 검사하지만, 전체 공개 API를 허용 목록과 비교하는 검사기는 아니다.

### 관찰된 공개 타입명 전체

아래는 위 빌드의 `GetExportedTypes()` 결과다. F# union과 모듈에서 생성한 중첩 타입을 포함한다. 각 타입의 모든 멤버와 특성을 확정하는 목록이 아니다.

```text
Morph.Core.Align
Morph.Core.Align+Tags
Morph.Core.Assets
Morph.Core.Assets+ImageAsset
Morph.Core.Backend.BackendCapabilities
Morph.Core.Backend.BackendCapability
Morph.Core.Backend.BackendDiagnostic
Morph.Core.Backend.BackendEvent
Morph.Core.Backend.BackendImageSlice
Morph.Core.Backend.BackendInput
Morph.Core.Backend.BackendInputKind
Morph.Core.Backend.BackendRect
Morph.Core.Backend.BackendRenderCommand
Morph.Core.Backend.BackendRenderImage
Morph.Core.Backend.BackendRenderText
Morph.Core.Backend.IBackend
Morph.Core.Backend.IBackendDiagnosticSink
Morph.Core.Backend.IBackendInput
Morph.Core.Backend.IBackendInstance
Morph.Core.Backend.IBackendRenderSink
Morph.Core.Backend.IBackendWithDiagnostics
Morph.Core.Binding
Morph.Core.Builders
Morph.Core.Builders+PanelBuilder
Morph.Core.Builders+UiBuilder
Morph.Core.Document
Morph.Core.Edges
Morph.Core.Events
Morph.Core.Flow
Morph.Core.Flow+Column
Morph.Core.Flow+Row
Morph.Core.Flow+Tags
Morph.Core.GridInfo
Morph.Core.Json
Morph.Core.Justify
Morph.Core.Justify+Tags
Morph.Core.Layout
Morph.Core.LayoutCombinators
Morph.Core.LayoutSpec
Morph.Core.Node
Morph.Core.Size
Morph.Core.Size+Fill
Morph.Core.Size+Fixed
Morph.Core.Size+Percent
Morph.Core.Size+Tags
Morph.Core.Style
Morph.Core.UI
Morph.Core.Viewport
Morph.Core.Widgets
Morph.Core.Widgets+Prop
Morph.Core.Widgets+Prop+Background
Morph.Core.Widgets+Prop+BindImage
Morph.Core.Widgets+Prop+BindText
Morph.Core.Widgets+Prop+BindVisible
Morph.Core.Widgets+Prop+BindWidth
Morph.Core.Widgets+Prop+CellHeight
Morph.Core.Widgets+Prop+CellWidth
Morph.Core.Widgets+Prop+Children
Morph.Core.Widgets+Prop+Color
Morph.Core.Widgets+Prop+Columns
Morph.Core.Widgets+Prop+FontSize
Morph.Core.Widgets+Prop+Gap
Morph.Core.Widgets+Prop+Height
Morph.Core.Widgets+Prop+Id
Morph.Core.Widgets+Prop+Image
Morph.Core.Widgets+Prop+ImageAsset
Morph.Core.Widgets+Prop+OnClick
Morph.Core.Widgets+Prop+Padding
Morph.Core.Widgets+Prop+Sizing
Morph.Core.Widgets+Prop+Slice
Morph.Core.Widgets+Prop+Tags
Morph.Core.Widgets+Prop+TextAlign
Morph.Core.Widgets+Prop+Tint
Morph.Core.Widgets+Prop+VerticalAlign
Morph.Core.Widgets+Prop+Width
Morph.Core.Widgets+Prop+X
Morph.Core.Widgets+Prop+Y
```

## 호환성과 capability 확장 검사 준비

[ADR 0003](decisions/0003-stable-backend-api.md)에 따라 최초 안정 릴리스는 1.0.0 이상이며 패키지별 SemVer를 적용한다. 필수 인터페이스와 기존 선택 인터페이스에 필수 멤버를 추가하거나 기존 시그니처·동작·소유권을 비호환으로 바꾸는 것은 메이저 변경이다. 기존 구현체를 유지하면서 기능을 확장할 때는 별도 선택 인터페이스와 명시적 capability 협상을 사용한다. 하위 호환 기능은 마이너, 하위 호환 수정은 패치다. 비권장 표시는 즉시 제거를 허용하지 않으며 제거는 메이저에서 변경 기록과 이전 경로를 제공한다. 보안 수정도 호환성을 깨면 메이저다. 의도된 메이저 변경은 변경 목록과 마이그레이션 가이드를 검토하고 새 기준선을 명시적으로 승인한 뒤 갱신한다. API, UIL과 capability 버전은 별개이며 지원 조합과 거부 조건을 문서화한다. 미지원 UIL 버전의 구조화 거부는 AC-7과 함께 검증한다. #42의 실제 TFM 빌드와 #47의 패키지 소비·배포 검증은 선행 조건이다.

| 검사 | 현재 증거 | 기준선·배포 전 남은 작업 |
| --- | --- | --- |
| TFM 표면 | 위 제한된 리플렉션 비교, 두 TFM 빌드 | 각 TFM의 전체 공개 API, 생성 멤버·상속·제약·특성·서명을 기계적으로 기록하고 검토한다. 첫 안정 버전은 이전 안정 패키지가 없으므로 승인된 최초 산출물을 기준으로 삼고 이후 릴리스에서 직전 안정 패키지와 비교한다. |
| 바이너리·소스 호환성 | `tests/gh-46-external-consumers.test.mjs`가 임시 패키지로 외부 C# 구현과 F#·C# 소비자를 두 TFM에 빌드하고 .NET 11 호스트에서 소비 예제를 실행한다. | #47에서 승인된 기준선과 새 산출물을 각 TFM별로 비교하는 API 호환성 CI를 구성한다. 이전에 빌드한 외부 구현체·소비자 바이너리를 새 패키지에 연결해 실행하고 F#·C# 소스도 재빌드한다. netstandard는 TFM이지 실행 런타임이 아니므로 실제 호스트를 기록한다. 현재 임시 패키지 재빌드는 이전 바이너리 호환성 증거가 아니다. |
| capability 부재·추가 | `tests/fixtures/backend-capabilities.json`을 인메모리와 외부 런타임 예제가 재생한다. 입력이 없는 외부 구현과 선택 입력 구현, 지원 버전·잘못된 요구가 검사된다. | 기존 바이너리 구현체가 새 선택 capability 없이 동작하는지, 새 호스트가 미지원·fallback을 관찰하는지, 필수 멤버 추가 변이가 호환성 검사에서 실패하는지 검증한다. 현재 fixture의 성공만으로 향후 추가의 바이너리 호환성이 증명되지는 않는다. |
| 언어 간 표현 | [capability 협상 문서](gh-46-capabilities.md)의 표준 이름과 버전 1, 정확 일치, 소유자별 `ext` 문법을 사용한다. | 조사 기준 커밋의 Canvas·Phaser는 버전 없는 문자열을 사용했다. 이후 시제품은 이름·버전 객체로 전환하고 런타임 fixture의 해당 경로를 재생한다. 텍스트·이미지 확장 이름의 안정 API 포함 여부, Godot·Three.js·Unity 경로의 지원 범위와 계약 이식 상태는 따로 검증한다. |
| 금지 표면 | [AC-15 검사기 준비 범위](gh-46-release-review-preparation.md#검사기-준비-범위)의 `tests/gh-46-pass-surface.test.mjs`가 양 TFM에서 내부 IR 및 선택된 외부 컴파일 패스 이름·서명을 검사하고 부정 사례를 실행한다. | 이 검사는 일반 API 호환성 검사나 전체 금지 이름 증명이 아니다. #47의 패키지 공개 범위 검사와 결합한다. |
| 계약 적합성 | [AC-11 외부 소비 확인](backend-contract-dotnet.md#외부-소비-확인)의 진단·입력·렌더·capability 공통 fixture, 외부 예제 및 일부 인메모리 경로가 있다. | 전체 공개 인메모리 어댑터와 [외부 구현자용 공통 검사기](../tools/backend-conformance/README.md)가 추가됐다. 검사기의 생략 범위와 호스트별 검증은 별도로 확인해야 한다. 텍스트와 리소스 폴백 및 리소스 수명주기는 후보 공개 서비스 경로로 공통 검증한다. 실제 엔진 호스트의 적합성과 검사기 생략 범위는 따로 확인해야 한다. |

필수 기능의 미지원은 조용한 성공이 아니라 정의된 구조화 진단으로 반환한다. 이름과 양의 정수 버전의 정확 일치, null·빈 목록, 표준과 확장 네임스페이스 및 오류 우선순위의 현재 규칙은 [협상 문서](gh-46-capabilities.md)를 따른다. 필수 API에 멤버를 추가하지 않는다는 정책만으로 선택 인터페이스의 기존 멤버를 바꾸거나 선택 기능의 의미를 조용히 바꿔도 된다는 뜻은 아니다.

## 최초 기준선 전 결정할 항목

아래 추천은 검토안이며 승인된 결정이 아니다. 각 항목은 1.0.0 최초 기준선 승인 전에 운영자가 결정한다. 결정 결과가 구현을 바꾸면 별도 테스트·외부 소비 검증과 검수를 거친 뒤 후보를 다시 제시한다.

| 항목 | 현 상태와 유지 시 영향 | 선택지 및 추천 검토안 |
| --- | --- | --- |
| capability C# 동등 연산자·`ToString` | `Equals`와 F# 생성 비교는 있지만 `==`·`!=`와 명시적 `ToString` 정책은 없다. 후자의 변경은 관찰 가능한 문자열을 바꾼다. | 연산자를 추가하고 문자열 표현을 명세하거나, 표면을 최소화해 `Equals`와 별도 표시 서식을 유지한다. 추천은 우선 `Equals`를 유지하고 연산자와 `ToString` 재정의를 추가하지 않는 것이다. C# 사용성이 낮아질 수 있으므로 외부 소비 예제에서 확인한다. |
| 렌더 값의 동등성 | F# 구조적 동등성은 색상 문자열의 대소문자를 구분한다. `#ABCDEF`와 `#abcdef`는 같은 색 표현이어도 값 비교에서 다를 수 있다. | 원문 기준 서수 비교를 명문화하거나 생성 시 정규화·의미 비교를 제공한다. 추천은 원문 기준 비교를 명문화하는 것이다. 동등한 색의 다른 표기들이 같지 않다는 점은 소비자가 알아야 한다. 해시·직렬화와의 호환성은 아직 검증하지 않았다. |
| F# `Nullable` 사용성 | 이미지 슬라이스·폰트 크기 팩터리는 `Nullable`을 사용한다. F# 소비 예제는 명시적 래핑을 한다. | 현재 API를 유지하거나 별도 편의 팩터리를 추가한다. 추천은 현재 팩터리를 유지해 표면을 작게 두는 것이다. F# 소비자가 `Nullable`을 직접 만들어야 하는 비용은 남는다. |
| 기본 명령·빈 이미지 원본 | `default(BackendRenderCommand)`는 무효이며 생산자가 제출하지 않아야 한다. 빈 이미지 원본은 보존되며 리소스 ID 유효성은 백엔드가 판단한다. | 현 생산자 책임을 확정하거나 명시적 검사 API·빈 원본 정책을 추가한다. 추천은 현재 생산자 책임을 유지하고 외부 구현체의 실패 진단과 기본값 오용을 검증하는 것이다. 소비자가 무효 기본값을 별도로 검증하지 않으면 오류를 놓칠 위험이 있다. |
| 공개 표면과 패키지 경계 | 조사 당시 77개 타입이 어셈블리에서 공개됐으며 이후 추가된 후보를 포함해 안정 API로 승인된 것은 아니다. `Document` 등 의존 타입과 F# 생성 멤버가 포함된다. | 현 공개 표면을 승인하거나 내부화·패키지 분리 후 승인한다. 추천은 실제 외부 구현에 필요한 최소 의존 폐포를 함께 검토하는 것이다. |
| 공개 `ToolEmit` 식별자 | `BackendCapabilities.ToolEmit`과 `morph.tool.emit@1` 이름·버전은 공개되어 있으나 툴타임 협상 구현과 산출기는 내부이고 산출기별 선언은 없다. 그대로 승인하면 공개 식별자가 안정 표면에 포함된다. | 공개 식별자를 유지하고 의미를 검증하거나, 1.0 이전에 숨기거나 제거한다. 추천은 최초 배포에서 실제 외부 툴타임 계약이 필요한지 확인해 결정하는 것이다. 정적 속성만 제거하면 사전 소비 예제의 소스 변경이 필요할 수 있지만 표준 이름과 내부 협상은 별도로 유지할 수 있다. `morph.tool.emit` 식별자 자체도 표준에서 제외한다면 [표준 이름 목록](gh-46-capabilities.md)과 [공통 capability fixture](../tests/fixtures/backend-capabilities.json)의 `tool-emit` 관련 사례, 내부 툴타임 협상 및 소비 예제를 함께 검토·변경해야 한다. |
| 테스트 백엔드 공개 위치 | `InMemoryBackend`는 `Morph.Core`에 추가된 공개 후보이며 ADR 0003은 테스트 백엔드의 패키지 공개 여부를 #47에 남긴다. | 코어 공개를 유지하거나 별도 테스트 패키지로 옮기거나 `internal`과 `InternalsVisibleTo`로 제한한다. 추천은 외부 구현자와 소비자의 검증 수요를 확인해 공개 의존성과 배포 비용을 비교한 뒤 #47 최초 기준선 승인 전에 결정하는 것이다. |
| 선택 텍스트·리소스 서비스 | 텍스트와 리소스 선택 서비스는 공개 후보이며 실제 엔진 호스트 검증과 최초 기준선 승인은 남아 있다. | 최초 안정 범위에서 명시적으로 제외하고 추후 선택 계약으로 확장하거나, 필요한 계약을 먼저 정의·검증한다. 추천은 최초 배포에 필수인지 결정하고 미완성 서비스를 안정 표면으로 간주하지 않는 것이다. |
| `BackendEvent` readonly 특성 | `BackendEvent`에는 다른 입력·렌더 값과 달리 `IsReadOnly` 특성이 없다. 공개 속성은 읽기 전용이지만 CLR 특성 차이는 관찰 가능하다. | 현 특성을 유지하거나 1.0 이전에 readonly 값으로 바꾸고 소스·바이너리 영향과 F#·C# 소비를 재검증한다. 추천은 변경 이득과 호환성 비용을 검증한 뒤 결정하는 것이다. |
| 렌더 알파·팩터리 예외 | [렌더 동작 계약](backend-contract-dotnet.md)은 색상·틴트의 알파 범위·기본값·결합, null 값, 미지원 `unsupported-feature` 진단과 팩터리의 `ArgumentException`을 설명한다. 공통 fixture와 Chromium Canvas 시험이 일부 의미를 확인한다. | 현 의미와 예외 계약을 승인하거나 변경 후 공통 fixture·외부 구현을 재검증한다. 추천은 1.0 이전에 각 항목을 명시적으로 검토하고 실제 엔진·호스트 검증의 한계를 유지하는 것이다. |
| 인메모리 어댑터·공통 검사기 | 외부 예제, 공개 인메모리 어댑터 후보와 공통 검사기 후보가 있다. 텍스트와 리소스 후보는 공통 검사에 포함됐으며 생략된 기능과 실제 엔진 호스트 검증은 남아 있다. | 기준선 전에 완성하거나 적합성 부족을 기록하고 범위를 재결정한다. 추천은 AC-11 요구에 맞게 완성한 뒤 기준선 승인을 요청하는 것이다. |
| 렌더 sink 예외·호스트 차이 | 렌더 sink 예외는 전파되며 진단 sink 실패 규칙과 다르다. Canvas 픽셀 시험은 Chromium에서 실행됐고 엔진 간 층 합성 동등성을 보장하지 않는다. | 현재 경계를 승인하거나 결과 채널을 바꾼다. 추천은 현 예외 전파 경계를 유지하되 외부 호스트의 예외·부분 부작용 처리를 검증하는 것이다. 호스트가 예외를 처리하지 않으면 실패가 상위 호출로 전파된다. |

## 기준선 승인과 #47 배포의 경계

1. 이 문서 PR은 조사와 선택지 정리다. 구현·API 변경, API 호환성 검사기의 도입, 기준선 확정 및 패키지 게시는 포함하지 않는다.
2. #46의 미완성 계약 적합성·공통 검사와 위 결정 항목을 처리하고, #47의 실제 패키지 구성 및 각 TFM별 API·외부 소비 검증을 준비한다. 사용자에게 최종 후보와 검증 증거를 제시한 뒤 최초 안정 기준선 승인을 받는다. 승인 전 임시 패키지와 이 문서의 목록을 안정 기준선으로 취급하지 않는다.
3. #47은 패키지 ID·분할·공개 범위, SemVer 및 API 호환성 CI, 실제 nupkg 의존성·소비·릴리스 산출물을 다룬다. 최초 기준선 승인과 nuget.org 게시 승인은 별개다.
4. [#47 배포 선행 조건](https://github.com/gze1206/morph-ui/issues/47#issuecomment-7580050719)에 따라 `netstandard2.1`의 `System.Text.Json` 하한을 10.0.16 이상으로 올리고 nupkg 의존성 하한과 소비자 복원을 확인한다. .NET 11 런타임은 11.0.1 이상 수정 버전을 사용하고 해당 런타임을 포함하는 SDK가 준비되면 `global.json`, `mise.toml`, CI와 버전 검사를 함께 갱신한다. DLL 직접 배포 호스트의 의존성도 확인한다. `netstandard2.1`의 `System.Text.Json` 하한은 [#160](https://github.com/gze1206/morph-ui/issues/160)에서 10.0.16으로 올렸고, 로컬 pack의 nuspec 하한도 10.0.16이다. 수정 런타임(11.0.1 이상) 적용, 게시 패키지의 소비자 복원과 DLL 직접 배포 호스트 확인은 남아 있다. 이 문서 작성은 보안 수정 전체의 완료를 뜻하지 않는다.
5. 성능·할당은 [#51](https://github.com/gze1206/morph-ui/issues/51)의 사전 등록 측정 계약으로 판단한다. 이 문서의 API 형상과 단위 검증은 성능 개선의 증거가 아니다.

## 부록: 백엔드 선언 멤버의 관찰 문자열

아래는 `net11.0` 빌드에서 타입별 `GetMembers(Public | Instance | Static | DeclaredOnly)` 중 생성자·메서드·속성·필드·이벤트의 `ToString()`을 정렬한 기록이다. `netstandard2.1`에서도 같은 순서의 문자열을 확인했다. 접근자와 F# 생성 비교 멤버가 포함되며 상속 멤버·파라미터의 `out` 특성·generic 제약·세부 특성은 이 출력만으로 완전히 나타나지 않는다. 이 기록은 안정 API 기준선이나 ABI 호환성 검사 결과가 아니다.

```text
TYPE Morph.Core.Backend.BackendCapabilities
  Boolean IsValidName(System.String)
  Morph.Core.Backend.BackendCapability KeyboardActivate
  Morph.Core.Backend.BackendCapability Pointer
  Morph.Core.Backend.BackendCapability Render
  Morph.Core.Backend.BackendCapability ToolEmit
  Morph.Core.Backend.BackendCapability get_KeyboardActivate()
  Morph.Core.Backend.BackendCapability get_Pointer()
  Morph.Core.Backend.BackendCapability get_Render()
  Morph.Core.Backend.BackendCapability get_ToolEmit()
TYPE Morph.Core.Backend.BackendCapability
  Boolean Equals(Morph.Core.Backend.BackendCapability)
  Boolean Equals(Morph.Core.Backend.BackendCapability, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Int32 CompareTo(Morph.Core.Backend.BackendCapability)
  Int32 CompareTo(System.Object)
  Int32 CompareTo(System.Object, System.Collections.IComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Int32 Version
  Int32 get_Version()
  System.String Name
  System.String get_Name()
  Void .ctor(System.String, Int32)
TYPE Morph.Core.Backend.BackendDiagnostic
  System.String Cause
  System.String Code
  System.String Field
  System.String NodeId
  System.String Severity
  System.String get_Cause()
  System.String get_Code()
  System.String get_Field()
  System.String get_NodeId()
  System.String get_Severity()
  Void .ctor(System.String, System.String, System.String, System.String, System.String)
TYPE Morph.Core.Backend.BackendEvent
  Boolean Equals(Morph.Core.Backend.BackendEvent)
  Boolean Equals(Morph.Core.Backend.BackendEvent, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Int32 CompareTo(Morph.Core.Backend.BackendEvent)
  Int32 CompareTo(System.Object)
  Int32 CompareTo(System.Object, System.Collections.IComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  System.String Event
  System.String Id
  System.String get_Event()
  System.String get_Id()
  Void .ctor(System.String, System.String)
TYPE Morph.Core.Backend.BackendImageSlice
  Boolean Equals(Morph.Core.Backend.BackendImageSlice)
  Boolean Equals(Morph.Core.Backend.BackendImageSlice, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Double Bottom
  Double Left
  Double Right
  Double Top
  Double get_Bottom()
  Double get_Left()
  Double get_Right()
  Double get_Top()
  Int32 CompareTo(Morph.Core.Backend.BackendImageSlice)
  Int32 CompareTo(System.Object)
  Int32 CompareTo(System.Object, System.Collections.IComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendImageSlice Create(Double, Double, Double, Double)
TYPE Morph.Core.Backend.BackendInput
  Boolean Equals(Morph.Core.Backend.BackendInput)
  Boolean Equals(Morph.Core.Backend.BackendInput, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Double X
  Double Y
  Double get_X()
  Double get_Y()
  Int32 CompareTo(Morph.Core.Backend.BackendInput)
  Int32 CompareTo(System.Object)
  Int32 CompareTo(System.Object, System.Collections.IComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendInput KeyDown(System.String)
  Morph.Core.Backend.BackendInput PointerClick(Double, Double)
  Morph.Core.Backend.BackendInputKind Kind
  Morph.Core.Backend.BackendInputKind get_Kind()
  System.String Key
  System.String get_Key()
TYPE Morph.Core.Backend.BackendInputKind
  Int32 value__
  Morph.Core.Backend.BackendInputKind KeyDown
  Morph.Core.Backend.BackendInputKind PointerClick
TYPE Morph.Core.Backend.BackendRect
  Boolean Equals(Morph.Core.Backend.BackendRect)
  Boolean Equals(Morph.Core.Backend.BackendRect, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Double Height
  Double Width
  Double X
  Double Y
  Double get_Height()
  Double get_Width()
  Double get_X()
  Double get_Y()
  Int32 CompareTo(Morph.Core.Backend.BackendRect)
  Int32 CompareTo(System.Object)
  Int32 CompareTo(System.Object, System.Collections.IComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendRect Create(Double, Double, Double, Double)
TYPE Morph.Core.Backend.BackendRenderCommand
  Boolean Equals(Morph.Core.Backend.BackendRenderCommand)
  Boolean Equals(Morph.Core.Backend.BackendRenderCommand, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Boolean Visible
  Boolean get_Visible()
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendRect Bounds
  Morph.Core.Backend.BackendRect Clip
  Morph.Core.Backend.BackendRect get_Bounds()
  Morph.Core.Backend.BackendRect get_Clip()
  Morph.Core.Backend.BackendRenderCommand Create(System.String, System.String, Morph.Core.Backend.BackendRect, Morph.Core.Backend.BackendRect, Boolean, System.String, Morph.Core.Backend.BackendRenderImage, Morph.Core.Backend.BackendRenderText)
  Morph.Core.Backend.BackendRenderImage Image
  Morph.Core.Backend.BackendRenderImage get_Image()
  Morph.Core.Backend.BackendRenderText Text
  Morph.Core.Backend.BackendRenderText get_Text()
  System.String Background
  System.String Kind
  System.String NodeId
  System.String get_Background()
  System.String get_Kind()
  System.String get_NodeId()
TYPE Morph.Core.Backend.BackendRenderImage
  Boolean Equals(Morph.Core.Backend.BackendRenderImage)
  Boolean Equals(Morph.Core.Backend.BackendRenderImage, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendRenderImage Create(System.String, System.String, System.Nullable`1[Morph.Core.Backend.BackendImageSlice])
  System.Nullable`1[Morph.Core.Backend.BackendImageSlice] Slice
  System.Nullable`1[Morph.Core.Backend.BackendImageSlice] get_Slice()
  System.String Source
  System.String Tint
  System.String get_Source()
  System.String get_Tint()
TYPE Morph.Core.Backend.BackendRenderText
  Boolean Equals(Morph.Core.Backend.BackendRenderText)
  Boolean Equals(Morph.Core.Backend.BackendRenderText, System.Collections.IEqualityComparer)
  Boolean Equals(System.Object)
  Boolean Equals(System.Object, System.Collections.IEqualityComparer)
  Int32 GetHashCode()
  Int32 GetHashCode(System.Collections.IEqualityComparer)
  Morph.Core.Backend.BackendRenderText Create(System.String, System.String, System.String, System.Nullable`1[System.Double], System.String, System.String)
  System.Nullable`1[System.Double] FontSize
  System.Nullable`1[System.Double] get_FontSize()
  System.String Color
  System.String Icon
  System.String Text
  System.String TextAlign
  System.String VerticalAlign
  System.String get_Color()
  System.String get_Icon()
  System.String get_Text()
  System.String get_TextAlign()
  System.String get_VerticalAlign()
TYPE Morph.Core.Backend.IBackend
  Boolean TryCreate(Morph.Core.Document, Morph.Core.Backend.BackendCapability[], Morph.Core.Backend.IBackendInstance ByRef, Morph.Core.Backend.BackendDiagnostic ByRef)
TYPE Morph.Core.Backend.IBackendDiagnosticSink
  Void Emit(Morph.Core.Backend.BackendDiagnostic)
TYPE Morph.Core.Backend.IBackendInput
  Boolean Supports(Morph.Core.Backend.BackendCapability)
  Boolean SupportsKey(System.String)
  Boolean TryDispatch(System.ReadOnlySpan`1[Morph.Core.Backend.BackendInput], System.Span`1[Morph.Core.Backend.BackendEvent], Int32 ByRef, Morph.Core.Backend.BackendDiagnostic ByRef)
  System.String FocusedId
  System.String get_FocusedId()
TYPE Morph.Core.Backend.IBackendInstance
  Boolean TryReplace(Morph.Core.Document, Morph.Core.Backend.BackendDiagnostic ByRef)
  System.String GetState(System.String)
  Void SetState(System.String, System.String)
  Void SubmitFrame(Morph.Core.Backend.IBackendRenderSink)
TYPE Morph.Core.Backend.IBackendRenderSink
  Void Submit(System.ReadOnlySpan`1[Morph.Core.Backend.BackendRenderCommand])
TYPE Morph.Core.Backend.IBackendWithDiagnostics
  Boolean TryCreateWithDiagnostics(Morph.Core.Document, Morph.Core.Backend.BackendCapability[], Morph.Core.Backend.IBackendDiagnosticSink, Morph.Core.Backend.IBackendInstance ByRef, Morph.Core.Backend.BackendDiagnostic ByRef)
```

## 별도 후속 AC와 환경 한계

| 수용 기준 | 현재 증거와 남은 일 |
| --- | --- |
| AC-10 | Canvas·Phaser는 공통 중첩, HUD, 24칸 inventory·교체와 일부 실제 브라우저 픽셀을 재생한다. Phaser 표면 경로는 Canvas 코어를 공유하므로 독립 구현 간 비교가 아니다. 두 시제품은 버전형 capability와 진단 sink·fallback을 제공한다. 남은 공통 fixture·다른 inventory 크기와 호스트 연결은 승인된 계약에 맞춰 이식·검증해야 한다. Phaser WebGL은 Chromium SwiftShader에서 완성 표면의 표시 등을 검사했다. 물리 GPU, Chromium 외 브라우저, Phaser 4, WebGL 컨텍스트 손실 복구와 해당 성능은 미검증이다. 관련 범위는 [Canvas](../runtimes/canvas/README.md), [Phaser](../runtimes/phaser/README.md), [capability 문서](gh-46-capabilities.md)를 따른다. |
| AC-11·AC-15 | [외부 소비 확인](backend-contract-dotnet.md#외부-소비-확인)과 [AC-15 검사 계획](gh-46-release-review-preparation.md#ac-15-공개-컴파일-패스-제외-확인-계획)을 따른다. 공통 검사기의 선택 서비스 생략 범위와 실제 배포 패키지의 금지 표면 확인은 남아 있다. |
| AC-13 | #46 이식별 직접 경로와 계약 경로의 사전 등록된 대조 측정·유효 표본·판정은 아직 없다. [명세의 측정 계약](spec/GH-46-backend-contract.md#측정-계약)과 #51에 따라 조건·한계·원시 표본을 등록하고 적합성에 이어 판정한다. 인메모리 프레임 배열은 할당하며 API 형상이나 미시 하네스 존재만으로 성능 이득을 주장하지 않는다. 실제 호스트·GPU 등 확보하지 못한 환경은 미측정으로 남긴다. |
| AC-14 | [명세의 이식 평가](spec/GH-46-backend-contract.md#언어-경계와-이식-계획)는 초기 비용·위험과 단계 순서를 제시한다. [AC-14 대상별 검토 자료](gh-46-release-review-preparation.md#ac-14-대상별-검토-자료)를 바탕으로 현재 구현·미지원 범위, 전면 이식 비용과 위험, 단계별 전환·실패 시 기존 경로 유지에 대한 대상별 최신 검토와 수동 판정은 남아 있다. Unity 실행 백엔드의 지원 범위도 별도로 결정·검증해야 한다. |
