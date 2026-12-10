# 백엔드 공통 적합성 검사기

이 도구는 GH-46 AC-11의 .NET 검사기 후보이다. 저장소의 `tools/backend-conformance/Morph.Backend.Conformance.csproj`를 .NET 11 테스트 호스트가 참조하고, 독립 백엔드의 `IBackend`와 지원 범위를 전달해 공통 fixture를 재생한다. 현재 도구는 NuGet으로 배포하지 않으며 안정 런타임 API가 아니다. 백엔드 계약 패키지는 `net11.0`과 `netstandard2.1`을 대상으로 하지만 이 검사기 실행 호스트는 `net11.0`이다. 외부 호스트에서 다른 타깃 어셈블리의 실행 적합성을 이 도구만으로 입증하지 않는다.

```csharp
using Morph.Backend.Conformance;
using Morph.Core.Backend;

IBackend backend = CreateMyBackend();
var profile = new BackendProfile(
    Backend: backend,
    CreateDocument: CreateFreshFixtureDocument,
    Pointer: true,
    Keyboard: true,
    Diagnostics: true,
    RenderFixtures: true,
    UnsupportedRenderField: testCase => null,
    AdditionalCapabilities: null,
    Text: true,
    Resource: true,
    CreateWithoutRenderer: CreateBackendWithoutRenderer);
ConformanceReport report = BackendConformance.Run(profile, fixtureDirectory);
Console.WriteLine($"입력 {report.InputCases}, 렌더 성공 {report.RenderAccepted}, 렌더 거부 {report.RenderRejected}");
foreach (string reason in report.Skipped) Console.WriteLine(reason);
```

`fixtureDirectory`에는 저장소 `tests/fixtures`의 `backend-capabilities.json`, `backend-input.json`, `backend-diagnostics.json`, `backend-render.json`, `backend-text-width.json`, `backend-resource-lifecycle.json`을 둔다. 호스트는 결과의 `Skipped`를 반드시 검토한다. 예외가 없다는 사실은 생략된 기능을 포함한 전체 적합성을 뜻하지 않는다. 검사는 호출 스레드에서 실행하며 다른 스레드 호출 검사에 보조 스레드를 사용한다. 생성된 인스턴스는 검사기가 해제한다.

`CreateDocument`는 호출할 때마다 독립된 유효 UIL 문서를 반환한다. 입력 fixture를 실행하려면 viewport 100×80, 0,0에 100×80 root 패널과 0,0에 50×30 `button` 노드, 버튼 click 이벤트 `activate`를 제공한다. 구현이 허용하는 텍스트 등 다른 필드는 호스트가 채운다. 검사기는 생성 후 입력 문서를 변경해 스냅샷 격리를 확인하므로 같은 객체를 재사용하지 않는다. 검사 전 두 번 호출해 문서·root·root.layout의 참조가 서로 다른지 확인한다. 이 확인은 이후 호출이나 다른 하위 객체의 독립성까지 보장하지 않는다.

`Pointer`, `Keyboard`, `Diagnostics`는 실제 지원 여부다. 검사기는 포인터와 키의 각 필수 capability를 생성 시 요구해 선언이 맞는지 확인한다. 부분 가용성 fixture는 선언된 조합이 일치하는 경우 실행한다. 추가 capability는 `AdditionalCapabilities`에 `ext.`로 시작하는 이름과 양의 버전을 선언한다. 같은 이름에 여러 지원 버전을 선언할 수 있다. 검사기는 선언한 버전의 수용과 선언하지 않은 양수 버전 하나의 거부를 확인하고, 공통의 미지원 이름과 충돌하는 음성 사례는 생략 사유로 기록한다. 추가 capability 검사 건수는 `AdditionalCapabilityCases`로 별도 보고한다. 선언하지 않은 실제 지원이나 다른 확장의 모든 동작은 이 검사만으로 판별할 수 없다.

`RenderFixtures`는 공통 단일 패널 렌더 fixture를 수용할 수 있는지 나타낸다. `true`이면 `UnsupportedRenderField`가 각 fixture에 대해 null을 반환할 때 생성을 요구하고, 필드명을 반환할 때 해당 필드의 `unsupported-feature` 진단을 요구한다. `UnsupportedRenderField`를 지정하지 않으면 모든 사례의 생성을 기대한다. 콜백은 백엔드 호출 전 모든 렌더 사례에 대해 실행하고 결과를 보관하므로 부작용 없이 작성한다. 반환 필드가 해당 사례에 없으면 사전 검증에 실패한다. 콜백의 `JsonElement`는 검사 호출 중에만 유효하며 보관하려면 복사한다. `false`이면 모든 렌더 fixture를 생략하되 기본 문서의 첫 렌더 명령은 확인한다. 보고서는 렌더 성공과 거부 건수를 구분한다. 픽셀 합성, 실제 엔진 창, 호스트별 글리프는 검증하지 않는다.

검사기는 런타임 capability·입력·생성 진단·렌더 fixture, 상태 격리, 문서 스냅샷, 잘못된 교체와 성공 교체, 소유 스레드와 종료를 확인한다. 진단 지원 시 콜백 재진입 거부, sink 예외 시 원래 오류와 상태 보존, 종료 후 진단 미전달도 확인한다. `CreateWithoutRenderer`에 기본 렌더가 없는 별도 백엔드를 생성하는 팩터리를 제공하면 기본 렌더 부재 사례도 검사한다. 지정하지 않으면 해당 사례와 이유를 생략 목록에 기록한다. 팩터리가 null을 반환하면 사전 검증에서 거부한다. `Text`를 선언하면 기본 준비·표시와 버전 거부·종료 후 토큰 거부를 확인한다. `Text`와 `Diagnostics`를 함께 선언하면 `morph.text@1` 공개 세션으로 폰트 폴백 fixture와 요청한 측정·표시 정책을 확인한다. 기본 텍스트 검사는 준비·실패·대체 실패, 호스트 예외와 잘못된 측정값, 위조·다른 인스턴스 토큰과 교체 뒤 세션 무효화를 확인한다. `backend-text-width.json`의 0·제한·여유 폭을 .NET 검사기와 Canvas·Phaser 브라우저 호스트가 재생한다. `Resource`를 선언하면 슬롯 독립성, 같은 세대의 활성 리스 교체, 티켓·취소·교체·종료, 소유 리스의 한 번 해제와 다른 스레드 거부 및 수명주기 fixture를 확인한다. 취소·해제 콜백의 예외와 재진입, 같은 슬롯의 동시 정리 오류 및 실패 교체의 문서 미커밋도 확인한다. `Resource`와 `Diagnostics`를 함께 선언하면 폴백 fixture, 대체 티켓의 성공·실패 완료, sink 재진입 거부와 종료 뒤 진단 미전달을 확인한다. 텍스트·리소스의 미선언 기능이나 진단 sink는 이유와 함께 생략하며 툴타임과 실제 호스트 환경은 검증하지 않는다. 지원 선언이나 렌더 정책은 호스트가 제공하므로 적합성의 허용 범위는 결과와 함께 검토한다.

`dotnet run --project tests/external-backend/Smoke/Smoke.csproj -c Release`는 저장소 소스를 참조해 예제를 실행한다. `tests/gh-46-external-consumers.test.mjs`는 임시 패키지의 인메모리, 독립 렌더 전용, 독립 입력 구현과 부분 입력·확장 capability 예제에 같은 검사기를 적용한다. 고의로 잘못된 생성 결과, 렌더 명령, 입력 이벤트, 진단 전달, 지원 선언, 스레드·종료·스냅샷과 교체 동작을 검사기가 거부하는지도 확인한다.

다른 스레드 호출 검사는 백그라운드 스레드에서 기본 10초까지 기다린다. `BackendProfile.WrongThreadTimeout`으로 1밀리초부터 2147483647밀리초까지 조정할 수 있다. 시간 초과는 `thread-timeout`과 해당 사례 ID(`lifecycle:wrong-thread` 또는 `resource:wrong-thread`)로 보고하며 호출 중인 인스턴스는 경쟁을 피하려고 해제하지 않는다. 시간 초과된 호출이 나중에 끝나더라도 검사기는 인스턴스를 해제하지 않으므로 호스트는 프로세스 종료 등으로 자원을 회수한다. 스레드 검사 실패는 구조화된 코드를 제공한다. capability·입력·생성 진단·렌더·리소스 fixture 처리 중 발생한 예외는 원래 예외 형태를 유지하며 `Exception.Data["case"]`에 사례 ID를 추가한다. 그 밖의 오류에는 `profile-or-lifecycle`이 기록될 수 있다. 다른 호스트 호출이나 종료가 멈추는 경우를 격리하거나 제한하지 않으므로 신뢰할 수 없는 구현은 별도 프로세스에서 실행한다. 성공 교체에는 기본 문서를 다시 사용하므로 내용이 다른 문서의 렌더 갱신은 생략으로 보고한다. 입력 진단 sink의 실패 전달과 sink 예외는 검사하며 출력 버퍼 부족 진단의 sink 전달은 생략으로 보고한다.

교체 후 포커스 초기화와 다른 스레드·종료 후 모든 멤버의 동작은 검사하지 않으며 각각 생략으로 보고한다. 이 검사기는 제품 패키지나 공개 표면 검사 대상이 아니고 #47의 패키지 ID 결정 범위에도 포함하지 않는다.
