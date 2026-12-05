# morph-ui

엔진 중립적인 게임 UI 시스템을 탐색하는 해커톤 프로젝트의 작업 디렉터리다. `morph-ui`는 현재 디렉터리 이름이며 최종 제품명 확정 여부는 확인되지 않았다.

## 논의된 방향

확인한 대화에서는 선언형 F# UI DSL을 엔진 중립적인 중간 표현(IR)으로 변환하고 Godot과 Three.js 백엔드로 표현하는 방안이 제안됐다. UI 트리 평탄화, 인벤토리 가상화, Codex를 이용한 UI 수정과 벤치마크도 후보로 논의됐다. 이는 구현 완료나 설계 확정을 의미하지 않는다.

발표 도구로 언급된 Bento는 [bento.page](https://bento.page/)를 가리킨다. 라이브 데모를 Bento 문서에 직접 삽입할 수 있는지는 확인되지 않았으며, 별도 실행 화면과 백업 영상은 대화에서 제안된 대안이다.

## 현재 상태

F# 코어와 UIL JSON, 인벤토리와 HUD 데모, Three.js 및 Godot 런타임이 있다. 엔진 중립적인 레이아웃과 렌더링 기능은 계속 검증 중이다.

## 개발 및 발표 준비

로컬 Git 저장소와 GitHub `origin`을 연결하고 `dev-flow` 하네스 기본 설정을 추가했다. GitHub 이슈 워크플로는 사용할 프로젝트 보드가 정해진 뒤 별도로 온보딩한다.

발표 자료 작업에는 설치된 `bento-slides` 스킬을 사용한다. 덱을 만들 때 스킬의 형식 참조와 공식 셸을 확인하며, 발표 내용과 자료가 정해지기 전에는 덱 파일을 생성하지 않는다.

## 프레임워크 실행

`src/Morph.Core`는 F# 조합자와 UIL JSON 직렬화를 제공한다. `demo/inventory`는 화면 정의를 소유하며 `samples/inventory-100.json`은 100개 슬롯의 출력이다. .NET 10 SDK가 필요하다.

```sh
dotnet run --project demo/inventory -- 100 out/inventory.json
dotnet watch run --project demo/inventory -- 100 out/inventory.json
```

조합자는 부모 기준 픽셀 좌표를 만든다. 노드 ID는 문서 이름과 트리 위치로 결정한다. 출력 파일은 임시 파일을 작성한 뒤 교체한다.

### 레이아웃 계약

`rowPanel`과 `columnPanel`은 자식을 측정한 뒤 배치한다. `inset`은 균일 padding, `padding4 (top, right, bottom, left)`와 `margin (top, right, bottom, left)`은 면별 여백이다. Hug 부모는 자식의 margin을 포함하며 인접 margin을 병합하지 않는다. 음수 margin은 같은 방식으로 합산되어 형제 간격과 Hug 크기를 줄이며 자식이 부모 밖으로 나갈 수 있다. `clip`을 지정한 부모는 이렇게 확장된 영역도 경계에서 자른다. `gap`, `justify`(`Start`, `Center`, `End`, `SpaceBetween`), `align`(`CrossStart`, `CrossCenter`, `CrossEnd`, `Stretch`)은 행과 열에 적용한다. `minWidth`, `maxWidth`, `minHeight`, `maxHeight`는 Hug, Fixed, Fill, Percent 결과를 제한한다. 제한값이 부족하면 자식이 부모를 넘을 수 있다.

패널에 `slice (left, top, right, bottom)`을 지정하면 각 안쪽 여백은 명시된 padding과 이미지 경계 중 큰 값이다. `clip`은 UIL `style.clip: true`로 직렬화하며 Three.js와 Godot에서 자손을 패널 경계로 자른다. 스크롤 입력과 스크롤바는 제공하지 않는다. 인벤토리는 화면에 맞게 열을 줄이고 그리드 영역을 잘라 표시한다.

Hug 라벨은 기본 글꼴 크기 16을 사용하며, 한글·CJK 및 일부 전각 문자는 글꼴 크기만큼, 그 밖의 UTF-16 문자는 크기의 0.6배로 폭을 추정한다. 줄 높이는 글꼴 크기의 1.2배이며 개행과 `maxWidth`에서 글자 단위로 줄을 나눈다. 실제 글꼴의 글리프 폭, 결합 문자와 런타임의 줄바꿈 렌더링은 반영하지 않는 근사치다.

`Morph.Core.Builders`의 `ui`와 `panel` 계산 표현식으로 화면을 중첩해 작성한다. `named`는 부모 안에서 이름을 이용해 ID를 만들며, 이름이 없는 노드는 형제 인덱스를 이용한다. 같은 부모에서 이름이 중복되면 오류가 발생한다. `bindText`, `bindWidth`, `bindVisible`은 런타임이 사용할 상태 바인딩을 선언하며, 상태 계산은 호스트가 담당한다.

watch 실행 중 데모 소스 파일을 저장하면 JSON을 다시 생성한다. 배포 모드별 지원 범위와 공통 fixture 실행 방법은 [UIL v1 소비 계약](docs/uil-v1.md)에 있다.

## 기준 검증

.NET SDK는 `global.json`에 고정한 10.0.300을 사용한다. Node.js 22.14.0 이상에서 저장소 루트의 다음 명령을 실행한다.

```sh
node tools/verify.mjs
```

Core와 UXML의 .NET 테스트, Three.js 로더와 RPG 단위 테스트, Playground, 에셋 검사를 실행하고 마지막에 통과·실패·건너뜀을 요약한다. .NET SDK가 없으면 두 .NET 테스트와 Playground를 건너뛰고 종료 코드 1을 반환한다. 골든 파일은 Git에서 LF로 체크아웃한다. 기존 Windows 작업 트리에서 골든이 CRLF로 남아 있으면 새 체크아웃에서 실행한다.

Godot 4.5.1 stable을 `PATH`의 `godot`으로 실행할 수 있거나 `GODOT_BIN`에 실행 파일 경로를 지정하면 런타임을 임포트하고 헤드리스 테스트를 실행한다. Windows에서는 Godot의 콘솔 실행 파일을 사용한다. Godot이 없거나 버전이 맞지 않으면 건너뛴 이유를 표시한다. Windows와 Ubuntu의 GitHub Actions에서는 실행마다 플랫폼별 70~77 MB 엔진을 내려받는 비용을 줄이기 위해 `--skip-godot`을 사용한다.

## UXML 출력

.NET 10 SDK로 `dotnet run --project src/Morph.Emit.Uxml -- input.json output.uxml output.uss events.json bindings.json`을 실행한다. 위치와 크기는 인라인 스타일에 기록하고 같은 색과 글자 크기 조합은 트리에서 처음 등장한 순서로 `morph-style-N` 클래스를 공유한다. 아이콘은 자리표시자다. Unity 에디터에서 USS를 연결해 트리, 사이드카, 선택 진단을 확인하는 절차는 [Unity UI Toolkit 임포트](runtimes/unity/README.md)를 참고한다.

`events.json`은 노드 이름을 클릭 이벤트 이름에 대응시킨다. `bindings.json`은 노드 이름을 `bind` 객체에 대응시킨다. 바인딩 값의 계산과 상태 갱신은 호스트가 구현하며 이 변환기는 선언만 보존한다. 예를 들어 JSON을 `Dictionary<string, string>`으로 읽은 다음 다음과 같이 클릭을 연결한다.

`style.image`는 USS `background-image`, `style.imageSlice`는 네 방향의 `-unity-slice-*`, `style.imageTint`는 `-unity-background-image-tint-color`로 출력한다. 배경색도 함께 출력한다. 이미지 경로는 생성된 USS의 위치를 기준으로 Unity가 해석하므로 호스트가 이미지 자산과 USS를 알맞은 위치에 배치해야 한다. 이 에미터에는 런타임 `assetBase` 옵션이나 이미지 로딩 경고 기능이 없다. 픽셀아트는 Unity 텍스처 가져오기 설정에서 Filter Mode를 Point로 설정한다. 이미지 누락 시 폴백과 슬라이스 렌더링은 Unity에서 확인하지 못했다. [Unity USS 속성](https://docs.unity3d.com/kr/2023.2/Manual/UIE-USS-SupportedProperties.html)과 [배경 이미지 문서](https://docs.unity.com/en-us/engine/6000.6/manual/uitoolkits/uielements/uie-uss/properties/uib-styling-ui-backgrounds)를 참고한다.

```csharp
using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

static void ConnectEvents(VisualElement root, Dictionary<string, string> events,
    Action<string> dispatch)
{
    foreach (var entry in events)
    {
        var button = root.Q<Button>(name: entry.Key);
        if (button == null) throw new InvalidOperationException($"Button not found: {entry.Key}");
        string eventName = entry.Value;
        button.clicked += () => dispatch(eventName);
    }
}
```

출력의 `xmlns:ui="UnityEngine.UIElements"`는 `ui:Button`, `ui:Label`을 Unity UI Toolkit 요소에 연결한다. 이벤트와 바인딩 선언은 사이드카에 담는다. Unity 6000.4.9f1 EditMode에서 UXML·USS 임포트와 사이드카 표시를 검증했다. 에디터 미리보기는 선언 값과 비활성 진단을 함께 표시한다. [Unity UXML 문서](https://docs.unity3d.com/es/current/Manual/UIE-WritingUXMLTemplate.html) · [사용자 정의 속성 문서](https://docs.unity.com/en-us/engine/6000.6/manual/best-practice-guides/bpg-uiad-index/custom-controls)

`dotnet test tests/Morph.Emit.Uxml.Tests`로 전체 골든 출력을 검증한다. 인벤토리 입력은 core의 `samples/inventory-100.json`에서 그리드 자식 20개만 남긴 샘플이다.

## 웹 플레이그라운드

### 공개 DSL 플레이그라운드

브라우저에서 전투 HUD와 인벤토리 예제를 편집하고, Three.js 미리 보기를 확인한 뒤 UIL v1 JSON을 다운로드할 수 있다. 저장소 루트에서 정적 산출물을 만든 뒤 로컬에서 확인한다.

```sh
node public-playground/build.mjs
node public-playground/serve.mjs
```

브라우저에서 http://127.0.0.1:4173 을 연다. 입력 한도와 에셋 정책, 호스팅 준비 및 CI 검증 방법은 [공개 플레이그라운드 문서](public-playground/README.md)에 있다.

### 로컬 F# 편집기

Node.js와 .NET 10 SDK가 설치된 환경에서 저장소 루트의 다음 명령으로 실행한다.

```sh
node playground/server.js
```

브라우저에서 http://127.0.0.1:4173 을 열어 F# 코드를 편집하고 저장하면 임시 사본을 컴파일해 UIL을 검증한 뒤 원본과 미리보기에 반영한다. 신뢰할 수 있는 코드만 실행한다. 테스트는 `cd playground && npm test`로 실행한다.

### 크기와 배치

기존 `panel`, `label`, `grid` API는 고정 픽셀 크기를 유지한다. `sizing width height`에 `Fixed px`, `Hug`, `Fill weight`, `Percent ratio`를 지정하고 `rowPanel gap`, `columnPanel gap`, `inset padding`으로 컨테이너를 구성한다. 내용의 크기를 안쪽부터 측정하고 부모가 할당한 공간을 바깥쪽부터 배치해 UIL에 좌표와 크기를 기록한다. Fill은 행 또는 열의 남는 주축 공간을 가중치로 나눈다. Percent는 부모 안쪽 크기에 대한 비율이다. grid는 고정 셀 크기와 열 수로 크기와 좌표를 계산한다.

Hug 라벨의 문자 폭과 줄 높이는 앞의 레이아웃 계약에 따라 추정한다. 말줄임은 지원하지 않는다. Hug 부모 안의 Fill과 Percent는 측정 시 0으로 취급하므로 이 조합은 순환 크기 계산을 하지 않는다. 배치에 지정한 최소·최대 크기는 각 노드의 할당 크기를 제한한다. 공간을 초과한 자식은 그대로 배치하며, 부모의 `clip` 설정에 따라 Three.js와 Godot에서 잘라 표시한다. 인벤토리 데모는 화면에 맞게 열 수를 줄이고 그리드 영역을 잘라 표시한다. 스크롤 입력과 스크롤바는 제공하지 않는다.

인벤토리 실행: `dotnet run --project demo/inventory -- 20 output.json 6` (마지막 인자는 열 수이며 생략 시 10).

UIL `bind.image`는 상태 키를 지정한다. 상태 값이 문자열 이미지 경로이면 `assetBase` 기준으로 해석해 `style.image` 대신 표시하며 `imageSlice`와 `imageTint`는 그대로 쓴다. 값이 없거나 이미지를 읽을 수 없으면 기존 이미지 또는 배경색으로 폴백한다. 경로 읽기 실패는 경고하며 상태 변경 시 해당 노드만 갱신한다. F#에서는 `bindImage "key"`로 선언한다.

### 선언형 위젯 문법

`open Morph.Core.Widgets`로 기존 UIL 생성기를 속성 목록과 자식 목록으로 사용할 수 있다. 동일 속성은 마지막 값이 적용된다. 크기와 간격은 `float`이다.

```fsharp
Panel [ width 400.; height 300.; background "#171B26" ] [
    Column [ gap 12.; padding 24. ] [
        Text "인벤토리" [ fontSize 28.; color "#FFE5A0" ]
        Button "정렬" [ width 110.; height 32.; onClick "sort:name" ]
    ]
]
```

| Flutter | Morph UI |
| --- | --- |
| Container | `Panel` |
| Row / Column | `Row` / `Column` |
| GridView | `Grid` (`columns`, `cellWidth`, `cellHeight`) |
| Wrap | `Wrap` (`width`, `gap`) |
| Text / Icon | `Text` / `Icon` |
| 버튼 | `Button` / `onClick` |
| SizedBox | `Spacer` (`width`, `height`) |

`Stack`과 `Expanded`는 향후 지원 예정이다. `Wrap`은 기존 배치 함수처럼 자식의 현재 고정 크기를 기준으로 위치를 계산한다.

### 에셋 카탈로그

새 에셋을 `games/assets`에 추가하거나 `ui/slices.json`, `items/index.json`, `ui/rarity.json`을 수정한 뒤 저장소 루트에서 다음 명령을 실행한다.

```sh
node tools/assets/generate.cjs
```

이 명령은 PNG 원본 크기와 메타데이터를 `games/assets/manifest.json`에 기록하고 `demo/GameAssets.fs`를 생성한다. 두 생성 파일을 함께 커밋하며 직접 편집하지 않는다. 파일명은 camelCase 식별자로 바뀌고 같은 모듈에서 식별자가 충돌하면 생성이 실패한다.

```fsharp
open Morph.Core.UI
let frame = panel 300. 200. [] |> useImage GameAssets.Ui.panelFrameSmall
let width, height = aspectFit (100., 100., GameAssets.Items.sword)
```

`useImage`는 경로와 9-slice 경계를 함께 적용한다. 없는 이름을 참조하면 F# 컴파일러가 오류를 내므로 경로 문자열 오타를 미리 발견할 수 있다. 기존 `image` 문자열 API도 사용할 수 있다. `node tools/assets/test.cjs`는 재생성 결과와 매니페스트에 기록된 이미지의 실제 파일 및 크기를 확인한다.

UIL `style.textAlign`는 `left`, `center`, `right`, `style.verticalAlign`은 `top`, `middle`, `bottom`을 받는다. 생략하면 버튼은 가로·세로 가운데, 라벨은 왼쪽·위쪽으로 정렬한다. 9-slice 버튼은 장식 경계 안쪽에 텍스트를 배치한다. 텍스트가 영역을 넘으면 크기를 바꾸지 않고 잘라 내며 경고한다.
