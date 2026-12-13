# Unity UI Toolkit 임포트

`runtimes/unity`는 Unity 6000.4.9f1에서 확인한 에디터 프로젝트다. Unity의 에셋 임포터가 에미터가 생성한 UXML과 USS를 읽는다. 에디터 프로젝트는 `VisualTreeAsset`의 인스턴스에 스타일시트를 연결한다.

## 공통 UIL 예제 열기

개발자는 저장소 루트에서 .NET SDK와 Node.js를 사용해 공통 UIL fixture를 변환한다.

```sh
node runtimes/unity/verify.mjs --prepare
```

개발자는 Unity에서 `runtimes/unity` 프로젝트를 연다. 개발자는 Project 창에서 `Assets/MorphGenerated/Documents/behavior.uxml`을 선택하고 `Assets > MorphUI > Open Preview` 메뉴를 실행한다. 미리보기의 오른쪽에는 복제한 트리가 표시된다. 미리보기의 왼쪽에는 요소 ID별 클릭과 바인딩 선언, 진단이 표시된다. 개발자는 같은 폴더에서 `hud.uxml`과 `wire.uxml`도 열 수 있다.

## 자체 UIL 출력 열기

```sh
dotnet run --project src/Morph.Emit.Uxml -- input.json example.uxml example.uss example.events.json example.bindings.json example.diagnostics.json
```

개발자는 생성한 파일을 Unity 프로젝트의 같은 `Assets` 하위 폴더에 둔다. 이미지 파일은 USS의 `url(...)`이 참조하는 상대 경로에 있어야 한다. 예를 들어 `Assets/Docs/example.uss`에 `url("../games/assets/ui/button.png")`가 있으면 개발자는 이미지를 `Assets/games/assets/ui/button.png`에 둔다. 미리보기에서 진단을 표시하려면 개발자는 진단 파일에도 UXML과 같은 기본 이름을 쓴다.

| 기능 | 에디터 표시 |
| --- | --- |
| ID, 요소 순서, UIL 확정 좌표 | UXML의 요소 이름, 트리, 인라인 스타일로 읽는다. 화면에 그릴 때에는 Unity의 픽셀 스냅이 적용된다. |
| 색, 글자 크기, 이미지, 이미지 틴트와 9-slice | USS를 적용한다. Unity에서 읽을 수 있는 이미지 에셋이 필요하다. |
| 버튼 클릭과 텍스트·너비·표시 바인딩 | 사이드카의 선언 값과 미리보기에서 실행하지 않는다는 진단을 ID별로 표시한다. |
| 클리핑, 가로·세로 텍스트 정렬, 이미지 바인딩, 버튼 이외 요소의 클릭 | 에미터가 출력에서 생략한 필드를 선택 진단 JSON에 기록한다. |
| 아이콘과 그리드 메타데이터 | 아이콘은 툴팁이 있는 요소로 대체한다. 그리드는 자식의 확정 좌표로 표시하고 그리드 메타데이터 생략을 진단에 기록한다. |

기존 CLI는 진단 경로 없이 동일하게 동작한다. 선택 진단 JSON에는 노드별 `id`, `field`, `reason`이 들어간다. 개발자는 진단 경로를 입력 경로·다른 출력 경로와 겹치지 않게 지정한다.

미리보기는 사이드카 파일당 1 MiB까지 읽는다. 미리보기는 클릭과 바인딩 선언을 합계 2,048개까지 표시한다. 미리보기는 선택 진단을 별도로 2,048개까지 표시한다. 각 선언 파일의 노드 항목 수도 2,048개로 제한한다. UXML·USS 에셋 형식과 해석은 Unity 임포터가 담당한다.

## EditMode 검증

개발자는 Unity 프로젝트를 닫는다. 개발자는 그래픽 장치를 사용할 수 있는 환경에서 에디터 실행 파일을 `UNITY_EDITOR`에 지정한다. 저장소 루트에서 다음을 실행하면 검증 스크립트는 공통 fixture를 다시 생성하고 Unity EditMode 테스트를 실행한다.

```powershell
$env:UNITY_EDITOR = 'C:/path/to/Unity.exe'
node runtimes/unity/verify.mjs
```

개발자는 결과 XML과 에디터 로그를 각각 `runtimes/unity/TestResults.xml`과 `runtimes/unity/unity-tests.log`에서 확인한다. 개발자는 기존 에미터의 골든 검증을 `dotnet test tests/Morph.Emit.Uxml.Tests`로 실행한다.
