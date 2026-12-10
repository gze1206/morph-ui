# .NET 백엔드 계약 후보

이 문서는 [GH-46](spec/GH-46-backend-contract.md) AC-11의 공개 계약 후보와 외부 소비 검증을 설명한다. 실제 패키지 ID, 공개 API 기준선과 배포는 #47 및 [ADR 0003](decisions/0003-stable-backend-api.md)의 검토 대상이다. 테스트가 만드는 임시 패키지 버전(`0.0.0-ac11-*`)은 배포 버전이 아니다.

`InMemoryBackend`는 `IBackend`와 선택 `IBackendWithDiagnostics`를 구현하는 공개 참조 어댑터 후보다. 반환한 인스턴스는 `IBackendInstance`, `IBackendInput`, `IBackendText`, `IBackendResources`를 구현하며 렌더·포인터·활성화 키·텍스트·리소스 capability 버전 1을 제공한다. F#·C# 소비자는 임시 패키지에서 이 타입을 직접 생성해 상태, 렌더 명령, 교체 실패, 진단과 입력을 확인한다. 이 참조 구현은 실제 엔진 렌더러나 텍스트·리소스 호스트를 대체하지 않는다. 공개 타입과 이름은 최초 안정 기준선의 승인을 받지 않았다.

진단 채널, 입력, capability와 렌더 명령의 방향은 [ADR 0004](decisions/0004-backend-api-shape.md)에 채택됐다. 현재 구현 및 후속 범위는 [공개 API 결정 검토](GH-46-public-api-review.md)와 [capability 협상](gh-46-capabilities.md)을 따른다. 최초 안정 기준선의 관찰과 미결 항목은 [기준선 준비 문서](gh-46-api-baseline-preparation.md)에 기록한다.

`Morph.Core.Backend.IBackend`는 UIL 문서와 필수 capability를 받아 인스턴스 또는 구조화 진단을 반환한다. `IBackendInstance`는 상태, 렌더 명령 제출, 문서 교체와 종료를 제공한다. 포인터·키 입력은 별도 선택 인터페이스 `IBackendInput`으로 제공한다. 성공 시 `TryCreate`는 인스턴스를 반환하고 진단은 비어 있다. 실패 시 인스턴스는 비어 있고 진단은 코드·심각도·원인과 가능한 노드 ID·필드를 담는다. `TryReplace` 실패는 기존 문서와 상태를 보존한다. 미지원 필수 입력 capability는 생성 시 구조화 진단으로 거부한다.

호스트는 인스턴스를 소유하고 생성 스레드에서 직렬 호출하며 종료한다. 종료는 멱등이고 종료 이후의 다른 호출 및 재진입은 거부한다. 이미 발급된 리소스 티켓의 늦은 완료는 아래 리소스 계약의 예외다. 구현은 입력 문서의 이후 변경이 활성 인스턴스에 영향을 주지 않도록 필요한 내용을 보존한다. `IBackendRenderSink.Submit`은 문서 순서의 `ReadOnlySpan<BackendRenderCommand>`를 받는다. 이 범위는 호출 중에만 유효하며 보관이 필요한 소비자는 복사한다. 명령은 좌표·클립·가시성, 배경, 이미지·슬라이스·틴트와 텍스트 표현을 담는다.

렌더 명령은 `BackendRect`, `BackendImageSlice`, `BackendRenderImage`, `BackendRenderText`의 불변 값과 `BackendRenderCommand.Create`로 구성한다. 사각형은 좌상단 원점 좌표와 너비·높이를, 클립은 조상의 클립을 반영한 교집합을 나타낸다. 슬라이스는 왼쪽·위·오른쪽·아래 순서다. 문자열 null과 `Nullable`의 값 없음은 해당 선언이 없음을 뜻한다. `default(BackendRenderCommand)`는 노드 ID와 종류가 없어 무효이며 생산자는 제출하지 않는다. 팩터리는 유한 좌표, 음수가 아닌 크기, 정수 슬라이스, 색상 형식, 양의 폰트 크기, 정렬 및 필수 ID·종류를 검사하고 잘못된 값에 `ArgumentException`을 던진다. 사각형의 오른쪽·아래 끝도 유한해야 한다. 문서 생성과 교체는 조상 좌표를 누적한 결과와 끝점을 검사한다. 종류는 비어 있지 않은지만 검사하므로 생산자는 해당 백엔드가 이해하는 종류인지 확인한다. 이미지의 `Source`가 빈 문자열이어도 팩터리는 보존하며 유효한 리소스 ID인지는 백엔드가 판단한다. 기본 사각형과 이미지·텍스트 값은 비어 있는 선택 값을 나타내는 데 사용할 수 있다. 소비자는 제출받은 명령을 검증해 무효 값을 거부할 수 있으며, 이를 검증할 의무는 생산자에게 있다. 구조체는 공개 setter가 없는 readonly 값이다. F# 컴파일러가 생성하는 비공개 백킹 필드는 CLR `initonly`가 아니므로 리플렉션을 통한 변조 방지 경계는 아니다. 렌더 명령은 문서 순서로 제출하며 `Visible=false`인 명령을 그리지 않는다.

색상과 이미지 틴트는 `#RRGGBB` 또는 `#RRGGBBAA`이며 각 채널은 0~255다. 알파는 0이 투명, 255가 불투명이고 여섯 자리 색상의 알파 기본값은 255다. 별도 합성 알파 선언이 없는 현재 UIL에서는 합성 알파가 1이며 이미지의 결과 알파는 원본 알파와 틴트 알파를 곱한다. 이미지 RGB도 틴트의 각 RGB 채널을 곱한다. 배경이 null이면 채우지 않고 틴트가 null이면 모든 채널에 1을 곱한다. 텍스트 색상이 null이면 불투명 흰색을 사용한다. 배경과 텍스트 색상은 각 색상의 알파를 사용한다. 명령에 별도 불투명도 필드를 추가하거나 픽셀 반올림·색 공간을 규정하지 않는다. 지원할 수 없는 필수 렌더 의미는 생성 또는 교체 때 `unsupported-feature` 코드와 노드 ID·필드·원인이 담긴 구조화 진단으로 거부한다.

인메모리 프레임과 독립 외부 `Backend` 예제는 공통 렌더 fixture를 재생한다. `Backend` 예제는 무스타일 패널만 지원해 색상·이미지·틴트·슬라이스가 있으면 해당 필드의 진단으로 거부한다. 같은 fixture는 Chromium Canvas에서 배경, 원본 이미지의 틴트, 배경 위 이미지의 기본 source-over 합성과 텍스트 호스트에 전달되는 색상으로 채운 사각형의 RGBA 픽셀을 검증한다. 텍스트 검증은 글리프 형태가 아닌 색상 전달을 확인한다. 별도 Canvas 이미지 테스트는 슬라이스의 네 모서리를 확인한다. 픽셀 비교는 채널당 허용 오차 5를 두며 다른 브라우저와 물리 GPU의 색 공간·반올림은 검증하지 않는다. 엔진 간 층 합성의 동등성은 별도 검증이 필요하다. 인메모리 제출은 프레임 배열을 할당하며 호출·할당 비용은 #51 측정 대상이다. 렌더 sink의 예외는 호출자에게 전파하고 콜백을 재호출하지 않는다. 이는 선택 진단 sink 실패 시 구조화 결과를 반환하는 규칙과 별개다.

이전 위치형 명령의 대응 필드는 다음과 같다.

| 이전 필드 | 새 필드 |
| --- | --- |
| `X`, `Y`, `Width`, `Height` | `Bounds.X`, `Bounds.Y`, `Bounds.Width`, `Bounds.Height` |
| `ClipX`, `ClipY`, `ClipWidth`, `ClipHeight` | `Clip.X`, `Clip.Y`, `Clip.Width`, `Clip.Height` |
| `Image`, `ImageTint` | `Image.Source`, `Image.Tint` |
| `HasImageSlice`, `SliceLeft`·`SliceTop`·`SliceRight`·`SliceBottom` | `Image.Slice.HasValue`, `Image.Slice.Value.Left`·`Top`·`Right`·`Bottom` |
| `Text`, `Icon`, `Color`, `FontSize`, `TextAlign`, `VerticalAlign` | `Text.Text`, `Text.Icon`, `Text.Color`, `Text.FontSize`, `Text.TextAlign`, `Text.VerticalAlign` |

입력 호스트는 필요한 `morph.pointer`·`morph.keyboard.activate`를 생성 시 요구하고 반환된 인스턴스에서 `IBackendInput`을 확인한다. 요구하지 않은 입력 종류는 `Supports`로 이름과 버전을 질의한다. `Supports`의 대상은 입력 capability이며 렌더 capability는 이 질의에서 거짓이다. `SupportsKey`는 지원하는 활성화 키를 질의한다. 호스트는 원시 키 스트림에서 지원하지 않는 키를 걸러야 한다. 지원하지 않는 종류는 `unsupported-capability`(field `input`), 지원하지 않는 키는 `unsupported-key`(field `key`)로 배치 전체를 거부한다. 알 수 없는 입력 종류는 `unsupported-input`으로 거부한다. 각 입력 항목의 실패 진단 원인은 0부터 시작하는 `input[인덱스]`를 포함하며 키 원문은 포함하지 않는다. 현재 `PointerClick`은 좌상단 원점 문서 좌표의 클릭이며, 키는 `Enter`와 공백 활성화만 지원한다. 공백 활성화는 브라우저 기본 버튼의 keyup과 달리 keydown에서 처리한다. 이동·누름·놓음과 다른 키는 구현 범위 밖이다. 입력 배치는 순서대로 처리하며 클릭의 hit test 결과가 포커스를 바꾸고 이후 키 입력에 적용된다. 빈 곳을 클릭하면 포커스가 해제된다. 성공한 문서 교체는 포커스를 해제하고 거부된 교체는 보존한다.

`TryDispatch`는 호출자가 소유한 입력·출력 span을 호출 동안 빌린다. 호출자는 이 동안 양쪽 버퍼를 변경하지 않는다. 성공 시 기록된 이벤트 수와 순서가 반환되며, 여분의 출력 칸은 건드리지 않는다. 출력 용량이 부족하면 `buffer-too-small` 진단과 필요한 크기를 반환하고 출력 버퍼와 포커스를 변경하지 않아 같은 배치를 재시도할 수 있다. 용량 부족도 진단 sink에 오류로 전달한다. 다른 입력 실패도 배치 전체를 거부하고 출력과 포커스를 보존하며 이벤트 수는 0이다. 입력 실패 진단의 sink가 실패하면 원래 진단과 sink 실패가 호출 결과에 남는다.

진단 관찰은 `IBackendWithDiagnostics` 선택 인터페이스를 지원하는지 확인하고 `IBackendDiagnosticSink`를 생성 시 전달해 협상한다. sink는 호스트가 소유하고 백엔드는 인스턴스 수명 동안 빌린다. null sink는 sink가 없음을 뜻한다. 진단은 호출 스레드에서 동기로 순서대로 전달한다. .NET `BackendDiagnostic` 값은 불변 객체이므로 호스트가 보관할 수 있으며, 다른 언어의 임시 진단 버퍼는 콜백 동안만 유효하다. 콜백의 같은 인스턴스 재진입은 거부하고 종료 후에는 호출하지 않는다. 실패 진단을 전달하던 sink가 실패하면 호출 결과에 원래 오류와 sink 실패를 담는다. 텍스트·리소스의 경고가 필요한 fallback은 sink가 없거나 실패하면 거부한다. 이미 전달한 알림과 외부 부작용은 되돌릴 수 없으며 실패한 sink를 재호출하지 않는다. 후보 상태가 없는 연산은 실패 시 이후 작업을 중단한다. 종료·교체로 무효화된 늦은 완료는 진단 없이 소유 결과를 해제한다. 메모리 부족 등 치명적 예외의 변환은 보장하지 않는다. 호스트 sink 예외의 메시지는 반환 진단의 원인에 포함될 수 있다.

필수 capability는 생성 시 명시적으로 협상한다. 외부 검증의 `Backend` 예제는 `morph.render`, `morph.text`, `morph.resource` 버전 1을 제공한다. 별도 `InputBackend` 예제는 단일 무스타일 패널과 버튼에 한해 포인터·활성화 키를 제공한다. 두 예제는 각각 지원하지 않는 필수 capability와 문서를 진단으로 거부한다. 외부 입력 예제는 비가용 capability의 버전이 지원 범위를 벗어나도 비가용 진단을 우선한다. 텍스트와 리소스는 기존 필수 인터페이스에 멤버를 더하지 않는 별도 선택 계약 후보다. 외부 컴파일 패스는 포함하지 않는다.

## 외부 소비 확인

`node --test tests/gh-46-external-consumers.test.mjs`는 임시 로컬 피드에 코어와 독립 C# 백엔드를 각각 패키징하고 `net11.0`·`netstandard2.1`의 F#·C# 소비자를 패키지 참조로 빌드한다. .NET 11 호스트에서는 두 소비자의 생성·상태·null 문서 교체 거부와 종료를 실행하고, C# 소비자의 `ReadOnlySpan` sink와 렌더 명령도 확인한다. `netstandard2.1` 산출물은 빌드만 검증한다. F# 진단 sink 소비, C# 진단 sink의 실패·재진입과 기존 상태 보존도 확인한다. F#·C# 입력 소비자는 선택 입력 인터페이스를 호출한다. 독립 C# 입력 백엔드와 인메모리 입력 구현은 같은 배치 fixture의 순서·버퍼 부족·포커스·미지원 처리를 재생한다. 숨김·클립·겹침 hit test는 단일 버튼 외부 예제에서 다루지 않고 인메모리 테스트로 검증한다. F# 백엔드 구현과 포괄적인 스레드·문서 변경 격리는 이 테스트 범위 밖이다. 유효 문서 교체는 공통 검사기에서 별도로 확인한다. 폰트 폴백 fixture는 후보 공개 `IBackendText` 세션을 통해 인메모리와 독립 외부 구현에서 공통 검사기로 재생한다. 리소스 폴백과 수명주기 fixture는 후보 공개 `IBackendResources`와 슬롯을 통해 인메모리와 독립 외부 구현에서 공통 검사기로 재생한다. 테스트 호스트가 폰트 실패와 대체 폰트 준비, 리소스 완료와 무효화 여부를 제공한다. 이는 제품 텍스트 렌더러나 실제 엔진의 비동기 로더 검증이 아니다. 렌더 전용 예제는 단일 무스타일 패널을, 입력 예제는 단일 무스타일 패널과 버튼을 지원한다. 두 예제는 완전한 제품 백엔드가 아니다.

인메모리 공개 경로는 공통 capability 런타임 25개 중 24개와 입력 19개 중 16개를 재생한다. 렌더 부재 1개와 포인터·키 부분 가용성 3개는 공개 어댑터가 가용성 설정을 제공하지 않아 내부 구현 테스트에서만 재생한다. 인메모리 어댑터와 독립 외부 예제는 공통 공개 인터페이스로 F#·C# 소비 검사를 통과한다. 인메모리 어댑터는 렌더·포인터·활성화 키·텍스트·리소스를 지원하고 독립 예제는 각각 더 좁은 지원 범위를 갖는다. [외부 구현자용 공통 검사기](../tools/backend-conformance/README.md)는 지원 범위 선언을 받아 capability·입력·생성 진단·렌더 fixture와 수명 경계를 재생하고 생략 항목을 보고한다. 현재 도구는 저장소 소스와 .NET 11 테스트 호스트를 사용하며, 실제 엔진·픽셀과 누락된 선택 기능은 검증하지 않는다. 텍스트와 리소스 폴백은 공개 후보 세션·슬롯으로 검사한다.

## 선택 텍스트 계약 후보

`morph.text@1`을 요구해 얻은 인스턴스는 `IBackendText`를 제공한다. 요구 없이도 인터페이스를 노출하고 동작하는 구현이 있을 수 있으나 이 경우 동작은 계약이 보장하지 않는다. 이식 가능한 호출자는 타입 검사에만 의존하지 않고 생성 시 capability를 요구한다. 호스트가 `IBackendTextHost`로 폰트 상태와 측정·표시를 제공하고, `BackendTextPolicy.Create`로 폰트·스케일·줄바꿈 폭을 지정한다. `WrapWidth`는 텍스트의 최대 폭이며 `0`은 폭 0을 뜻한다. 호스트는 이 값을 그대로 받아 폭을 제한해 측정·표시한다. 필수 값 누락, 빈 폰트 ID, 비유한 값, 0 이하 스케일, 음수 폭과 빈 대체 폰트 ID는 `ArgumentException` 계열로 거부한다. 세션의 `TryPrepare`는 해당 세션과 문서 세대에 묶인 불투명 토큰을 반환하고 `TryDraw`는 측정한 정책과 크기를 사용한다. null·위조 토큰이나 다른 세션·인스턴스 토큰은 `ArgumentException`으로 거부한다. 성공 교체 후 기존 세션의 준비와 표시 호출은 `InvalidOperationException`, 종료 후 호출은 `ObjectDisposedException`으로 거부한다. 인자 오류와 종료·스레드 오류가 동시에 있는 경우의 우선순위는 정하지 않는다. 폴백 경고가 필요한데 sink가 없거나 실패하면 측정하지 않는다. 호스트의 폰트 실패 원인이 null 또는 빈 문자열이면 `Unknown font failure.`를 진단에 사용한다. 세션의 정확한 공개 범위는 [후보 계약](gh-46-text-resource-contract-candidate.md)과 #47 최초 기준선에서 검토한다. 실제 엔진의 폰트 호스트와 성능은 이 예제가 검증하지 않는다.

## 선택 리소스 계약 후보

`morph.resource@1`을 요구해 얻은 인스턴스는 `IBackendResources`를 제공한다. 호스트는 논리 슬롯 ID로 `ResourcesFor`를 호출하고 `Begin`이 발급한 `IBackendResourceTicket`의 ID와 취소 토큰으로 요청을 수행한다. 같은 슬롯의 래퍼 객체가 항상 동일할 필요는 없지만 상태와 발급 티켓은 공유해야 한다. 기능을 요구하지 않은 인스턴스의 노출·사용은 보장하지 않는다.

슬롯의 `CompleteSuccess`, `CompleteFailure`, `CompleteCancelled`와 `Cancel`은 각각 `Applied`, `Ignored`, `Retry`, `Rejected` 중 하나를 반환한다. `Retry`만 새 티켓을, `Rejected`만 구조화 진단을 담는다. 호스트는 대체 티켓을 받은 뒤에만 폴백 요청을 시작한다. 경고가 필요한 폴백에서 sink가 없거나 실패하면 대체 티켓 없이 실패한다. null 또는 빈 리소스 실패 원인은 `Unknown resource failure.`로 기록한다. null·위조·다른 슬롯 티켓과 null 리스는 `ArgumentException` 계열로 거부하며 소유권은 호출자에게 남는다. 다른 스레드의 완료도 거부하고 소유권을 이전하지 않는다.

생성 스레드에서 성공 완료를 정상 수락하면 `IDisposable` 리스 소유권이 슬롯으로 이전하고 `Current`는 빌린 참조를 반환한다. 호출자는 활성 리스를 해제하지 않는다. 취소·새 요청·성공 교체·종료는 보류 티켓을 취소한다. 같은 슬롯의 중복 완료는 리스를 두 번 해제하지 않으며, 서로 다른 소유 요청에는 다른 리스 객체를 제공한다. 교체 또는 종료 뒤 늦은 성공은 적용하지 않고 이전된 리스를 한 번 해제한다. 늦은 실패·취소는 무시하며 sink를 호출하거나 폴백을 시작하지 않는다. 종료 후에는 발급된 티켓의 세 완료 메서드만 생성 스레드에서 호출할 수 있고 새 요청·취소·활성 조회는 `ObjectDisposedException`으로 거부한다.

리스 해제나 취소 콜백이 실패하면 호출은 예외로 실패하며 삼키지 않는다. 여러 슬롯을 정리하는 교체·종료는 오류를 `AggregateException`으로 전한다. 교체 중 정리 오류가 나면 새 문서는 커밋하지 않지만 이미 발생한 외부 해제·취소는 되돌릴 수 없다. 리소스 ID 경로 접근과 실제 비동기 로더는 호스트 책임이며 공통 검사기의 가짜 리스가 이들을 검증하지 않는다. [후보 계약](gh-46-text-resource-contract-candidate.md)과 #47에서 공개 범위를 검토한다.
