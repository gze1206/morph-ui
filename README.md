# morph-ui

morph-ui는 게임 UI를 UIL로 빌드하고 여러 엔진에서 사용하는 실험 프로젝트다. F# DSL과 브라우저용 공개 DSL은 배치를 계산해 [UIL v1 JSON](docs/uil-v1.md)을 만든다. Godot과 Three.js는 UIL을 런타임에서 그린다. Unity UI Toolkit은 변환한 UXML·USS를 에디터에서 임포트한다. [엔진별 기능 표](docs/uil-v1.md#엔진별-기능)에서 지원 범위와 검증 근거를 확인할 수 있다.

## 개발 도구와 지원 타깃

`mise.toml`은 .NET SDK 11.0.100과 Node.js 22.14.0을 고정한다. `mise install`로 사용자 영역에 설치하고 `mise exec -- node tools/verify.mjs`로 검증한다. `global.json`과 CI의 도구 버전은 검증 과정에서 mise 설정과 비교한다. Windows에서는 mise의 PATH가 8191자를 넘으면 cmd.exe가 PATH를 무시할 수 있다. 현재 셸에서 필요한 경로만 남기는 방법을 사용하며 시스템 전역 PATH를 수정하지 않는다.

Morph.Core는 `net11.0`과 `netstandard2.1`을 빌드한다. 표준 타깃은 `System.Text.Json` 10.0.0 패키지에 의존한다. 도구, 데모와 테스트는 .NET 11에서 실행한다. 두 어셈블리는 .NET 11 호스트에서 같은 fixture의 UIL v1 출력 바이트를 비교한다. .NET 10 런타임이 있으면 표준 타깃을 해당 호스트에서도 비교한다. 런타임이 없으면 이 추가 검사를 건너뛴다. .NET Standard 빌드는 Unity 등 호스트에서의 실제 로딩 검증을 대신하지 않는다.

## F#에서 UIL 빌드

저장소 루트에서 `global.json`의 .NET SDK 11.0.100을 사용한다. 인벤토리 명령의 첫 번째 인자는 슬롯 수이고, 두 번째는 출력 경로, 세 번째는 열 수다. 열 수를 생략하면 10을 사용한다.

```sh
dotnet run --project demo/inventory -- 24 out/inventory.json 6
dotnet run --project demo/hud -- out/hud.json
```

인벤토리 화면은 [InventoryPanel.fs](demo/inventory/InventoryPanel.fs)에서, HUD는 [Program.fs](demo/hud/Program.fs)에서 편집한다. `dotnet watch run --project demo/inventory -- 24 out/inventory.json 6`을 실행하면 F# 소스를 저장할 때 UIL을 다시 생성한다.

### 크기와 배치

F# 코어는 자식의 크기를 측정한 뒤 부모가 할당한 공간에 배치한다. UIL에는 부모 기준 픽셀 좌표와 확정 크기를 기록한다. 다른 뷰포트에 맞춰 저작 제약을 다시 계산하려면 F# 입력에서 UIL을 다시 빌드한다.

- `sizing`의 `Fixed`는 픽셀 크기, `Hug`는 내용 크기다. `Fill`은 행과 열의 남은 주축 공간을 가중치로 나누고, `Percent`는 부모 안쪽 크기에 비례한다. `Hug`의 최초 측정에서 `Fill`과 `Percent`의 크기는 0으로 잡는다. 최소·최대 크기는 각 노드의 크기를 제한한다.
- `rowPanel`과 `columnPanel`은 `gap`, 주축의 `justify`, 교차축의 `align`을 적용한다. `inset`은 균일한 안쪽 여백이다. `padding4`와 `margin`의 인자 순서는 위·오른쪽·아래·왼쪽이다. 인접한 바깥 여백은 합산한다. 음수 바깥 여백은 간격과 `Hug` 크기를 줄일 수 있다. 9-slice 패널의 각 면에는 지정한 안쪽 여백과 이미지 경계 중 큰 값을 쓴다.
- `Hug` 라벨은 글자 폭과 줄 높이를 추정한다. 개행과 `maxWidth`를 측정에 반영하며 엔진의 글꼴 렌더링과 줄바꿈 결과는 달라질 수 있다.
- 인벤토리 저작 코드는 뷰포트에 맞춰 열 수를 줄이고 그리드에 클리핑을 지정한다. Godot과 Three.js는 그 경계를 적용한다. 스크롤과 가상화는 미지원이다.

F#에서는 `Morph.Core.Builders`의 계산 표현식이나 `Morph.Core.Widgets`의 속성·자식 목록으로 화면을 선언한다. 위젯을 사용한 예는 [HUD 소스](demo/hud/Program.fs)에 있다.

배치 규칙과 결과는 [Layout.fs](src/Morph.Core/Layout.fs), [코어 테스트](tests/Morph.Core.Tests/Tests.fs), [인벤토리 fixture](tests/fixtures/inventory)에서 확인한다.

## 엔진에서 UIL 사용

### Godot

Godot 4.5.1에서 앞서 생성한 JSON을 연다. 다음 명령은 저장소 루트의 PowerShell에서 실행한다.

```powershell
godot --headless --path runtimes/godot --editor --import
$uil = (Resolve-Path out/inventory.json).Path
$assetBase = (Resolve-Path out).Path
godot --path runtimes/godot -- "--uil=$uil" "--asset-base=$assetBase" --watch
```

인벤토리와 HUD 예제는 `../games/assets/` 아래 이미지를 참조하므로 이 예에서는 `out`을 에셋 기준 경로로 지정한다. 호스트는 `load_document`로 받은 `Control` 트리를 붙이고 `set_state`와 `uil_event`를 연결한다. 에디터에서 UIL로 편집 가능한 `.tscn`을 생성한 경우에는 씬 인스턴스에 `bind_scene`을 호출한다. [Godot 런타임과 씬 생성 절차](runtimes/godot/README.md)

### Three.js

저장소 루트에서 `python -m http.server 8000 --bind 127.0.0.1`을 실행한 뒤 [기본 런타임 예제](http://127.0.0.1:8000/runtimes/threejs/?uil=sample.json&watch=1)를 연다. 같은 서버가 제공하는 호스트 페이지에서 아래 모듈을 실행하면 F#으로 생성한 인벤토리를 읽는다. `container`는 크기를 지정한 DOM 요소다.

```js
import {mountUil} from '/runtimes/threejs/renderer.js';

const ui = mountUil(container, {
  url: '/out/inventory.json',
  assetBase: '/out/',
  watch: true,
});
ui.setState({sortLabel: '이름순'});
```

`mountUil`은 WebGL 캔버스를 만들고 클릭을 `uil-event`로 발행한다. 기존 씬에서는 `buildUil`의 루트를 붙이고 호스트가 렌더링과 클릭 조회를 담당한다. [Three.js 호스트 예제](runtimes/threejs/README.md)

### UXML 출력

Unity UI Toolkit용 UXML·USS와 클릭·바인딩 사이드카를 F#으로 생성한 JSON에서 변환한다. 마지막 인자는 생략 가능한 진단 파일이다.

```sh
dotnet run --project src/Morph.Emit.Uxml -- out/inventory.json out/inventory.uxml out/inventory.uss out/inventory.events.json out/inventory.bindings.json out/inventory.diagnostics.json
```

생성한 다섯 파일을 Unity 프로젝트의 같은 `Assets` 하위 폴더에 두고 이미지도 USS의 상대 경로에 맞춰 배치한다. Project 창에서 UXML을 선택하고 **Assets → MorphUI → Open Preview**를 실행한다. 에디터에서 트리, 스타일, 선언과 진단을 확인한다. 클릭 연결과 상태 갱신은 호스트가 구현한다. [Unity 임포트와 EditMode 검증](runtimes/unity/README.md)

## 플레이그라운드

두 플레이그라운드는 Node.js 22.14.0 이상을 사용하며 기본 포트가 4173이다. 아래 서버를 번갈아 실행한다.

### 공개 DSL 편집과 UIL 다운로드

```sh
node public-playground/build.mjs
node public-playground/serve.mjs
```

[로컬 공개판](http://127.0.0.1:4173)에서 전투 HUD 또는 인벤토리를 선택하고 편집한다. **컴파일**로 Three.js 미리 보기를 갱신하고 성공한 결과를 **UIL 다운로드**로 저장한다. 공개판은 브라우저 Worker에서 제한된 공개 DSL을 컴파일한다. 미리 보기는 등록 에셋과 고정 데모 상태를 사용한다. 다운로드한 UIL을 엔진에서 읽을 때 필요한 에셋과 상태는 호스트가 공급한다. 정적 배포 디렉터리는 `out/public-playground/`다. [공개 DSL 문법](docs/public-dsl.md) · [호스팅과 입력 정책](public-playground/README.md)

### 로컬 F# 편집

```sh
node playground/server.js
```

[로컬 편집기](http://127.0.0.1:4173)에서 인벤토리 패널과 테마의 F# 코드를 편집하고 저장한다. 서버는 임시 사본을 .NET SDK로 빌드하고 UIL을 검증한 뒤 소스와 미리 보기에 반영한다. 신뢰하는 F# 코드만 사용하고, 이 서버는 로컬에서 실행한다. [로컬 편집기 구현](playground/server.js)

## 리소스 패킹과 런타임 옵션

- **에셋 카탈로그.** 원본 PNG나 이미지 메타데이터를 수정한 뒤 `node tools/assets/generate.cjs`를 실행한다. `games/assets/manifest.json`과 F#의 `demo/GameAssets.fs`를 생성한다. F#의 `useImage`와 `imageOfAt`은 경로와 등록된 9-slice 경계를 적용한다. [생성기](tools/assets/generate.cjs)
- **Godot 아틀라스.** `res://atlas/pack_inventory.gd`에 에셋 루트와 새 출력 디렉터리를 전달한다. 등록 인벤토리 PNG를 페이지와 `atlas.json`으로 패킹한다. JSON 런타임에 `--atlas`와 `--atlas-asset-root`를 지정하거나 호스트에서 `configure_atlas`를 호출한다. 팩에서 빠진 등록 이미지는 원본 PNG를 조회한다. [패킹 및 실행 예제](runtimes/godot/README.md#인벤토리-아틀라스)
- **Godot 바이너리 UIL.** `res://binary/emit_uil.gd`는 JSON과 에셋 카탈로그에서 `.muil`을 생성한다. 호스트에서 `read_file`과 `build`로 트리를 만들고 원본 PNG 또는 아틀라스를 사용한다. [바이너리 출력 및 소비 예제](runtimes/godot/binary/README.md)
- **Three.js 정적 래퍼 평탄화.** `buildUil` 또는 `mountUil`에 `flattenStaticWrappers: true`를 전달한다. 조건에 맞는 정적 패널의 투명 메시를 생략하며 논리 ID로 처음 조회할 때 생성한다. 기본값은 꺼짐이다. [적용 조건과 검증](runtimes/threejs/README.md#정적-래퍼-평탄화)

## 엔진 검증과 측정

[엔진별 기능 표](docs/uil-v1.md#엔진별-기능)는 Godot·Three.js·Unity 실행 증거와 재현 절차, [패스별 측정과 판정](docs/uil-v1.md#패스와-측정-결과), [알려진 한계](docs/uil-v1.md#알려진-한계)를 연결한다. 현재 성능 이득이 입증되어 채택된 패스는 없다. 결과는 각 문서에 적힌 환경과 작업 부하에 한정한다.

## 기준 검증

.NET SDK 11.0.100과 Node.js 22.14.0으로 저장소 루트에서 `node tools/verify.mjs`를 실행한다. 코어·UXML, Three.js, 로컬 편집기, 에셋과 공개 DSL을 검사한다. Godot 4.5.1 stable을 `PATH`의 `godot` 또는 `GODOT_BIN`으로 제공하면 Godot 헤드리스 검사도 실행한다. Windows에서는 Godot 콘솔 실행 파일을 사용한다.

Windows와 Ubuntu의 CI는 `--skip-godot`으로 기본 검증을 실행하고, 별도 Ubuntu 작업에서 공개 플레이그라운드의 Chromium 검증을 실행한다. Unity EditMode와 Three.js 런타임 브라우저 검증은 각 엔진 문서의 절차를 따른다. [CI 설정](.github/workflows/verify.yml)

## 라이선스

morph-ui는 [Apache License 2.0](LICENSE)과 [Caffeineware License](LICENSE-CAFFEINEWARE) 중 하나를 골라 쓸 수 있다(SPDX 식: `Apache-2.0 OR LicenseRef-Caffeineware`, `LicenseRef-Caffeineware`는 SPDX 목록에 없는 자체 식별자다). 두 라이선스 모두 용도 제한이 없으며, 어느 쪽이든 그 조건을 지키면 된다. 고지는 [NOTICE](NOTICE)에 있다.

목적별 권장:

| 목적 | 권장 | 이유 |
|---|---|---|
| 상업 제품, 법적 안정성이 필요한 배포 | Apache-2.0 | 특허 허여를 포함한 조문이 널리 검토돼 있다. 라이선스 사본 제공과 NOTICE 고지 포함(4(d)) 등 조건을 따른다 |
| 학습, 비영리, 개인 사용 | Caffeineware | 저작권 고지와 라이선스 문구를 유지하면 되는 짧은 허용형 문구다. 기여자(법인 소속 기여면 그 법인)가 자기 기여분 단독 또는 기여분과 소프트웨어의 결합이 침해하는 청구항 중 허여 권한이 있는 것에 대해 특허 사용권을 준다. 이 소프트웨어나 그 안의 기여분이 특허를 침해한다며 소송이나 그 밖의 법적 청구를 내면, 그 사람이 이 라이선스로 받은 모든 특허 사용권이 청구한 날 끝난다 |

쓸모가 있었고 만날 일이 생기면 커피 한 잔이나 몬스터 에너지 울트라(Monster Energy Ultra) 한 캔을 사 주면 좋겠다. 권유일 뿐 어느 라이선스의 조건도 아니다. 상표명은 취향을 밝히는 표기이며 해당 제품·회사의 보증이나 제휴를 뜻하지 않는다.
