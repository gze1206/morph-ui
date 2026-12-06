# Godot UIL 런타임

Godot 4에서 실행한다. 캐시가 없는 최초 실행 시 `godot --headless --path runtimes/godot --editor --import`로 임포트한다.

`godot --path runtimes/godot -- --uil=/절대/경로.json --watch`로 실행한다. `--check`는 로드 결과를 종료 코드로 반환한다. 단위 점검은 `godot --headless --path runtimes/godot --script res://tests/test_loader.gd`로 실행한다. 다른 프로젝트에서는 `uil_loader.gd`를 복사하고 `load_document`에 JSON 데이터를 전달한다. `uil_event` 시그널은 이벤트 이름과 원래 노드 ID를 전달한다.

`load_document`를 호출하는 동일한 로더 인스턴스에서 `set_state({"gold": 42, "hpRatio": 0.5})`로 상태를 병합한다. `get_state()`는 현재 상태의 복사본을 반환한다. 재로드할 때도 같은 로더 인스턴스를 사용하면 상태가 유지된다. `uil_event`에 연결한 호스트가 이벤트에 응답해 상태를 갱신한다.

샘플 런타임의 재로드는 후보를 검증한 뒤 활성 트리를 교체한다. 교체 시 이전 버튼의 UIL 시그널 연결을 먼저 끊고, 트리와 트리가 소유한 자원은 현재 프레임 끝에 해제한다.

저장 씬의 정적 폴백 텍스처는 씬 노드가 소유한다. 이미지 바인딩이 다른 텍스처를 표시하는 동안에도 폴백을 유지하고, 씬을 해제하면 로더의 수명과 관계없이 씬이 가진 참조를 해제한다.

UIL의 클릭 이벤트는 버튼에 연결한다. 지원하지 않는 이벤트 선언은 런타임 빌드와 씬 생성 중에 이벤트 키와 UIL ID를 포함한 경고로 남긴다.

공유 UIL 교체 적합성 시험은 Godot 4.5.1 stable에서 실행한다. 저장소 루트에서 `godot --headless --path runtimes/godot --script res://tests/test_replacement_conformance.gd`를 실행한다.

이미지의 상대 경로는 로더의 `asset_base`를 기준으로 해석한다. 실행 프로그램에서는 `--asset-base=/에셋/경로`로 지정하며 기본값은 `res://`다. 이미지가 없으면 배경색을 유지하고 경고한다. `imageSlice`는 왼쪽, 위, 오른쪽, 아래 순서의 원본 픽셀 경계다. 이미지 점검은 `godot --headless --path runtimes/godot --script res://tests/test_images.gd`로 실행한다.

## 에디터에서 씬 생성

Godot 에디터에서 `runtimes/godot` 프로젝트를 연다. 프로젝트 설정의 **플러그인**에서 **Morph UIL Scene**을 활성화한다. **프로젝트 → 도구 → Generate Scene from UIL…**에서 신뢰하는 로컬 UIL JSON을 선택하고 프로젝트 안에 `.tscn`으로 저장한다. 상대 이미지 경로는 선택한 JSON의 디렉터리를 기준으로 해석한다.

씬이 에디터에서 열리면 각 Control의 배치와 속성을 편집할 수 있다. 열려 있는 씬을 같은 경로에 다시 생성하려면 미저장 편집을 버려도 되는지 확인한다. 실행 취소나 다시 실행 기록이 있는 씬은 열린 상태에서 교체할 수 없으므로, 다른 경로를 선택하거나 편집을 저장하고 씬을 닫은 뒤 다시 생성한다.

생성한 씬은 정적 텍스처와 UIL 선언을 포함하므로 JSON 없이 다시 열 수 있다. 절대 이미지 경로는 JSON 디렉터리 밖의 로컬 파일도 가리킬 수 있으며, 로드한 픽셀은 `.tscn`에 포함된다. 생성한 씬을 공유할 때는 포함한 이미지도 함께 배포된다. 별도 프로젝트에서 에디터 도구를 사용하려면 `addons/morph_uil_scene`과 `uil_loader.gd`를 프로젝트 루트 아래 같은 위치에 둔다.

클릭과 상태를 연결하려면 생성한 씬을 인스턴스화하고 인스턴스마다 새 로더를 만든다. 호스트는 씬을 사용하는 동안 해당 로더를 멤버 변수에 보관한다. 아래 예에서 `generated_uil.tscn`은 저장한 씬의 경로다.

```gdscript
const UilLoader = preload("res://uil_loader.gd")
const GeneratedUi = preload("res://generated_uil.tscn")
var ui_loader = UilLoader.new()

func _ready() -> void:
	var ui := GeneratedUi.instantiate() as Control
	ui_loader.asset_base = "res://ui_assets"
	add_child(ui)
	if not ui_loader.bind_scene(ui):
		push_error(ui_loader.error)
		return
	ui_loader.uil_event.connect(_on_uil_event)
	ui_loader.set_state({"gold": 42, "hpRatio": 0.5})

func _on_uil_event(event_name: String, node_id: String) -> void:
	print(event_name, " ", node_id)
```

`asset_base`는 실행 중 상태로 공급하는 이미지 경로에 적용한다. 상태 이미지가 비어 있거나 로드에 실패하면 씬에 저장된 정적 이미지로 돌아간다. `uil_id` 메타데이터는 에디터의 노드 이름과 별개로 논리 ID를 보존한다. 저장·재개방 및 인스턴스 격리는 `godot --headless --path runtimes/godot --script res://tests/test_tool_time_scene.gd`로 점검한다.

## 인벤토리 아틀라스

Godot 4.5.1에서 `games/assets/manifest.json`에 등록된 인벤토리 패널, 버튼, 아이템 아이콘, 등급 배경을 패킹한다. 높이와 너비의 내림차순으로 정렬하고, 크기가 같으면 논리 ID 순으로 배치한다. 최대 1024×1024 페이지에 회전 없이 행 단위로 배치한다. 각 영역 둘레에는 원본 가장자리 픽셀을 1픽셀 복제한다. sRGB로 해석하는 RGBA8 페이지를 최근접 필터로 샘플링하며 밉맵은 사용하지 않는다. 지원하지 않는 PNG는 ID와 이유를 출력하고 팩에서 제외한다.

아틀라스 경로는 샘플링 경계에서 원본 경로와 픽셀 동일성을 보장하지 않는다. 공통 24칸 사례에서 검 아이콘의 차이가 관측되었고, 이 패스는 공통 벤치마크에서 채택되지 않았다. 조건과 한계는 [GH-44 조사](../../docs/benchmarks/gh-44/results.md)를 따른다.

저장소 루트에서 Godot으로 새 팩을 만든다. 아래 명령은 PowerShell 기준이며 `$atlas`는 아직 존재하지 않는 절대 경로여야 한다.

```powershell
$assets = (Resolve-Path games/assets).Path
$fixture = (Resolve-Path tests/fixtures/inventory/24-6.json).Path
$atlas = Join-Path ([System.IO.Path]::GetTempPath()) ('morph-inventory-atlas-' + [guid]::NewGuid())
godot --headless --path runtimes/godot --script res://atlas/pack_inventory.gd -- $assets $atlas
godot --path runtimes/godot -- "--uil=$fixture" "--atlas=$atlas" "--atlas-asset-root=$assets"
```

호스트는 로더의 `configure_atlas(asset_root, atlas_dir)`를 첫 로드 전에 호출해 같은 경로를 사용한다. 등록표에서 `items/sword.png`처럼 에셋 루트 기준으로 지정한 경로가 논리 ID다. 기존 인벤토리의 `../games/assets/` 접두어도 인식한다. 등록된 이미지가 팩에서 빠졌거나 페이지를 읽지 못하면 원본을 조회한다. 등록되지 않은 바인딩은 정적 이미지로 돌아가며, 정적 이미지도 찾지 못하면 배경을 표시한다. `atlas.json`은 Godot 로컬 실험 형식이다. [#9 바이너리 UIL·리소스 출력](https://github.com/gze1206/morph-ui/issues/9)과 연계하면 바뀔 수 있다.

호스트가 신뢰하는 로컬 에셋 루트와 팩 디렉터리를 지정한다. 이 모드에서는 각 루트 아래의 링크 경로를 제외한다. PNG당 8 MiB, 아틀라스 페이지당 최대 1024×1024, 등록 원본당 최대 2048×2048로 디코딩을 제한한다. 등록표와 팩 인덱스는 각각 최대 1 MiB까지 읽는다.

### 팩 크기와 CPU 로딩 비용

같은 `$assets`, `$fixture`, `$atlas`로 아래 명령을 실행한다. 테스트는 아틀라스 재생성, Godot 표시 영역·9-slice·바인딩·폴백, 측정 보고를 검사한다. `--headless`를 빼면 원본과 아틀라스를 그린 400×360 프레임의 픽셀도 비교한다.

```powershell
godot --headless --path runtimes/godot --script res://atlas/benchmark_inventory.gd -- $assets $atlas $fixture 40
godot --headless --path runtimes/godot --script res://tests/test_inventory_atlas.gd
```

Windows NT 빌드 26300, AMD Ryzen 7 3700X, Godot 4.5.1 stable 헤드리스에서 측정했다. 1280×720의 24칸 인벤토리에 등록 순서대로 아이템 24개와 다섯 등급 배경을 채웠다. 두 경로는 같은 등록표를 쓰고, 각 로더는 로드한 원본 또는 페이지 텍스처를 재사용한다. 원본 경로는 팩 경로를 비운 채 실행한다. 두 경로에서 각각 49개 이미지 컨트롤을 만들고, 아틀라스 측정 중 원본 폴백이 발생하면 측정을 중단한다.

파일 캐시는 5회 예열하고, 경로별로 새 로더를 생성하는 측정을 40회씩 순서를 교대로 바꿔 반복했다. 측정 시간에는 등록표·팩 인덱스 읽기, PNG 디코딩, 텍스처와 UIL 객체 준비가 포함된다. UIL JSON 파싱과 GPU 업로드, 첫 화면 표시는 측정 범위 밖이다. 백그라운드 부하는 통제하지 않았다.

| 항목 | 원본 PNG | 아틀라스 |
| --- | ---: | ---: |
| 패킹한 이미지 53개의 배포 크기 | 633,315 B | 682,254 B |
| 24칸 인벤토리에서 참조한 이미지 파일의 크기 | 193,094 B (30개) | 682,254 B (2페이지와 인덱스) |
| CPU 준비 시간 중앙값 | 156.039 ms | 56.783 ms |
| CPU 준비 시간 95백분위수 | 230.380 ms | 78.756 ms |

아틀라스 682,254바이트에는 990×1000, 990×132 PNG 페이지와 11,733바이트 JSON 인덱스가 포함된다. 이 화면은 두 페이지를 모두 참조했다. 같은 장치에서 아틀라스 경로의 CPU 준비 시간 중앙값은 짧았고, 화면에 필요한 파일의 총 크기는 늘었다.
