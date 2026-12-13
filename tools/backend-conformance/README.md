# 백엔드 공통 적합성 검사기

백엔드 공통 적합성 검사기(이하 검사기)는 GH-46 AC-11의 .NET 검사기 후보다. .NET 11 테스트 호스트가 저장소의 `tools/backend-conformance/Morph.Backend.Conformance.csproj`를 참조한다. 테스트 호스트는 독립 백엔드의 `IBackend`와 지원 범위를 전달해 공통 fixture를 재생한다. 현재 검사기는 NuGet으로 배포하지 않는다. 검사기는 안정 런타임 API가 아니다. 백엔드 계약 패키지는 `net11.0`과 `netstandard2.1`을 대상으로 한다. 검사기 실행 호스트는 `net11.0`이다. 검사기만으로는 외부 호스트에서 다른 타깃 어셈블리의 실행 적합성을 입증하지 않는다.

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

호스트는 `fixtureDirectory`에 저장소 `tests/fixtures`의 `backend-capabilities.json`, `backend-input.json`, `backend-diagnostics.json`, `backend-render.json`, `backend-text-width.json`, `backend-resource-lifecycle.json`을 둔다. 호스트는 결과의 `Skipped`를 반드시 검토한다. 예외가 없다는 사실은 생략된 기능을 포함한 전체 적합성을 뜻하지 않는다. 검사기는 호출 스레드에서 검사를 실행한다. 검사기는 다른 스레드 호출 검사에 보조 스레드를 사용한다. 검사기는 생성된 인스턴스를 해제한다.

`CreateDocument`는 호출할 때마다 독립된 유효 UIL 문서를 반환한다. 입력 fixture를 실행하려면 호스트는 다음을 갖춘 문서를 제공한다: viewport 100×80, 0,0에 100×80 root 패널, 0,0에 50×30 `button` 노드, 버튼 click 이벤트 `activate`. 구현이 허용하는 텍스트 등 다른 필드는 호스트가 채운다. 검사기는 생성 후 입력 문서를 변경해 스냅샷 격리를 확인한다. 그래서 호스트는 같은 객체를 재사용하지 않는다. 검사기는 검사 전 `CreateDocument`를 두 번 호출해 문서·root·root.layout의 참조가 서로 다른지 확인한다. 참조 확인은 이후 호출이나 다른 하위 객체의 독립성까지 보장하지 않는다.

`Pointer`, `Keyboard`, `Diagnostics`는 실제 지원 여부다. 검사기는 포인터와 키의 각 필수 capability를 생성 시 요구해 선언이 맞는지 확인한다. 검사기는 선언된 조합이 일치하면 부분 가용성 fixture를 실행한다. 호스트는 추가 capability를 `AdditionalCapabilities`에 `ext.`로 시작하는 이름과 양의 버전으로 선언한다. 호스트는 같은 이름에 여러 지원 버전을 선언할 수 있다. 검사기는 선언한 버전의 수용과 선언하지 않은 양수 버전 하나의 거부를 확인한다. 검사기는 공통의 미지원 이름과 충돌하는 음성 사례를 생략 사유로 기록한다. 검사기는 추가 capability 검사 건수를 `AdditionalCapabilityCases`로 별도 보고한다. 선언하지 않은 실제 지원이나 다른 확장의 모든 동작은 추가 capability 검사만으로 판별할 수 없다.

`RenderFixtures`는 공통 단일 패널 렌더 fixture를 수용할 수 있는지 나타낸다. `true`이면 검사기는 `UnsupportedRenderField`가 fixture에 null을 반환할 때 생성을 요구한다. `true`에서 `UnsupportedRenderField`가 필드명을 반환하면 검사기는 반환한 필드의 `unsupported-feature` 진단을 요구한다. `UnsupportedRenderField`를 지정하지 않으면 검사기는 모든 사례의 생성을 기대한다. 검사기는 백엔드 호출 전 모든 렌더 사례에 콜백을 실행한다. 검사기는 콜백 결과를 보관한다. 그래서 호스트는 콜백을 부작용 없이 작성한다. 반환 필드가 렌더 사례에 없으면 사전 검증에 실패한다. 콜백의 `JsonElement`는 검사 호출 중에만 유효하다. 보관하려면 호스트는 `JsonElement`를 복사한다. `false`이면 검사기는 모든 렌더 fixture를 생략한다. 다만 `false`에서도 검사기는 기본 문서의 첫 렌더 명령을 확인한다. 보고서는 렌더 성공과 거부 건수를 구분한다. 검사기는 픽셀 합성, 실제 엔진 창, 호스트별 글리프를 검증하지 않는다.

검사기는 다음을 확인한다: 런타임 capability·입력·생성 진단·렌더 fixture, 상태 격리, 문서 스냅샷, 잘못된 교체와 성공 교체, 소유 스레드와 종료. 진단을 지원하면 검사기는 다음도 확인한다: 콜백 재진입 거부, sink 예외 시 원래 오류와 상태 보존, 종료 후 진단 미전달. 호스트가 `CreateWithoutRenderer`에 기본 렌더가 없는 별도 백엔드를 생성하는 팩터리를 제공하면 검사기는 기본 렌더 부재 사례도 검사한다. 팩터리를 지정하지 않으면 검사기는 기본 렌더 부재 사례와 이유를 생략 목록에 기록한다. 팩터리가 null을 반환하면 검사기는 사전 검증에서 거부한다. `Text`를 선언하면 검사기는 기본 준비·표시와 버전 거부·종료 후 토큰 거부를 확인한다. `Text`와 `Diagnostics`를 함께 선언하면 검사기는 `morph.text@1` 공개 세션으로 폰트 폴백 fixture와 요청한 측정·표시 정책을 확인한다. 기본 텍스트 검사는 다음을 확인한다: 준비·실패·대체 실패, 호스트 예외와 잘못된 측정값, 위조·다른 인스턴스 토큰, 교체 뒤 세션 무효화. .NET 검사기와 Canvas·Phaser 브라우저 호스트가 `backend-text-width.json`의 0·제한·여유 폭을 재생한다. `Resource`를 선언하면 검사기는 다음을 확인한다: 슬롯 독립성, 같은 세대의 활성 리스 교체, 티켓·취소·교체·종료, 소유 리스의 한 번 해제와 다른 스레드 거부, 수명주기 fixture. `Resource`를 선언하면 검사기는 다음도 확인한다: 취소·해제 콜백의 예외와 재진입, 같은 슬롯의 동시 정리 오류, 실패 교체의 문서 미커밋. `Resource`와 `Diagnostics`를 함께 선언하면 검사기는 다음을 확인한다: 폴백 fixture, 대체 티켓의 성공·실패 완료, sink 재진입 거부, 종료 뒤 진단 미전달. 검사기는 텍스트·리소스의 미선언 기능이나 진단 sink를 이유와 함께 생략한다. 검사기는 툴타임과 실제 호스트 환경을 검증하지 않는다. 지원 선언이나 렌더 정책은 호스트가 제공한다. 그래서 적합성의 허용 범위는 결과와 함께 검토한다.

`dotnet run --project tests/external-backend/Smoke/Smoke.csproj -c Release`는 저장소 소스를 참조해 예제를 실행한다. `tests/gh-46-external-consumers.test.mjs`는 다음 예제에 같은 검사기를 적용한다: 임시 패키지의 인메모리 구현, 독립 렌더 전용 구현, 독립 입력 구현, 부분 입력·확장 capability 예제. 외부 소비자 테스트는 검사기가 다음 항목의 고의로 잘못된 동작을 거부하는지도 확인한다: 생성 결과, 렌더 명령, 입력 이벤트, 진단 전달, 지원 선언, 스레드·종료·스냅샷, 교체 동작.

검사기는 다른 스레드 호출 검사에서 백그라운드 스레드를 기본 10초까지 기다린다. 호스트는 `BackendProfile.WrongThreadTimeout`으로 대기 시간을 1밀리초부터 2147483647밀리초까지 조정할 수 있다. 검사기는 시간 초과를 `thread-timeout`과 시간 초과한 사례 ID(`lifecycle:wrong-thread`나 `resource:wrong-thread`)로 보고한다. 검사기는 경쟁을 피하려고 호출 중인 인스턴스를 해제하지 않는다. 시간 초과된 호출이 나중에 끝나도 검사기는 인스턴스를 해제하지 않는다. 그래서 호스트는 프로세스 종료 등으로 자원을 회수한다. 스레드 검사 실패는 구조화된 코드를 제공한다. capability·입력·생성 진단·렌더·리소스 fixture 처리 중 발생한 예외는 원래 예외 형태를 유지한다. 검사기는 예외의 `Exception.Data["case"]`에 사례 ID를 추가한다. 다른 오류에는 `profile-or-lifecycle`이 기록될 수 있다. 검사기는 다른 호스트 호출이나 종료가 멈추는 경우를 격리하거나 제한하지 않는다. 그래서 호스트는 신뢰할 수 없는 구현을 별도 프로세스에서 실행한다. 검사기는 성공 교체에 기본 문서를 다시 사용한다. 그래서 검사기는 내용이 다른 문서의 렌더 갱신을 생략으로 보고한다. 검사기는 입력 진단 sink의 실패 전달과 sink 예외를 검사한다. 검사기는 출력 버퍼 부족 진단의 sink 전달을 생략으로 보고한다.

검사기는 교체 후 포커스 초기화와 다른 스레드·종료 후 모든 멤버의 동작을 검사하지 않는다. 검사기는 두 항목을 각각 생략으로 보고한다. 검사기는 제품 패키지나 공개 표면 검사 대상이 아니다. 검사기는 #47의 패키지 ID 결정 범위에도 들어가지 않는다.
