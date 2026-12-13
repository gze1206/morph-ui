# Godot 바이너리 UIL

바이너리 v1은 Godot 4.5.1에서 UIL v1을 출력하고 소비하는 실험 형식이다. JSON UIL은 저작·디버깅 입력이다. 바이너리에는 이미지를 참조할 등록 ID가 기록된다. 런타임은 호스트가 지정한 카탈로그에서 원본 PNG를 읽거나 [GH-8 아틀라스](../../../docs/spec/GH-8-inventory-atlas.md)를 사용한다.

## 출력과 읽기

개발자는 저장소 루트의 PowerShell에서 다음 명령으로 인벤토리 바이너리를 생성한다. `godot`은 Godot 4.5.1 콘솔 실행 파일이다. 개발자는 출력 파일 이름에 새 경로를 지정한다.

```powershell
$assets = (Resolve-Path games/assets).Path
$inputPath = (Resolve-Path tests/fixtures/inventory/24-6.json).Path
$artifact = Join-Path $env:TEMP ('inventory-' + [guid]::NewGuid() + '.muil')
godot --headless --path runtimes/godot --script res://binary/emit_uil.gd -- $assets $inputPath $artifact
```

Godot 호스트는 UIL 로더에 상태와 이벤트 핸들러를 연결한다. `asset_root`는 `manifest.json`과 등록 PNG가 들어 있는 호스트 지정 디렉터리다. 호스트가 `atlas_root`에 GH-8 패커의 출력 디렉터리를 전달하면 런타임은 아틀라스를 사용한다.

```gdscript
const BinaryUil = preload("res://binary/uil_binary.gd")
const Loader = preload("res://uil_loader.gd")
var loader = Loader.new()

func mount_inventory(path: String, asset_root: String, atlas_root := "") -> void:
	var codec = BinaryUil.new()
	var bytes = codec.read_file(path)
	if not codec.error.is_empty():
		push_error(codec.error)
		return
	var inventory = codec.build(bytes, loader, asset_root, atlas_root)
	if inventory == null:
		push_error(codec.error)
		return
	add_child(inventory)
```

## 바이너리 v1 범위

- 88바이트 헤더에는 다음이 들어간다: `MUIL`, 포맷 버전과 UIL 스키마 버전, 전체 크기, 본문의 SHA-256, 섹션 5개의 오프셋·길이. 필드 순서는 헤더 목록의 순서를 따른다. 버전·크기·오프셋·길이는 리틀 엔디언 32비트 부호 없는 정수다. 두 버전 값이 모두 1이어야 한다. 섹션은 헤더 직후부터 파일 끝까지 차례로 연속한다.
- 섹션 순서는 문자열, 에셋, 스타일, 노드, 바인딩이다. 문자열 섹션은 UTF-8 바이트 길이와 값을 저장한다. 에셋 섹션은 카탈로그에서 확인한 문자열을 참조한다. 스타일 섹션은 이미지 참조와 나머지 필드를 보관한다. 동일한 스타일 레코드는 공유된다. 노드 레코드는 선행 순회에 따른 부모 인덱스, 스타일 참조, 나머지 UIL 필드를 저장한다. 바인딩 섹션은 노드 순서대로 텍스트, 너비, 표시, 이미지 명령과 문자열 피연산자를 기록한다.
- 출력과 읽기의 한도는 다음과 같다: 전체 8 MiB, 노드 4,096개, 트리 깊이 64, 문자열 32,768개, 문자열당 16 KiB. 메타데이터는 깊이 8, 컨테이너당 항목 4,096개, 값 131,072개로 제한한다. 스타일 복원에는 누적 2 MiB의 레코드 예산을 적용한다. 노드의 텍스트와 텍스트 바인딩 템플릿은 누적 1 MiB까지 받는다. 바인딩의 개별 피연산자는 4 KiB까지 받는다. 바이너리로 불러온 텍스트 바인딩은 치환 결과의 앞 4,096개 유니코드 코드 포인트까지 표시한다. 좌표 크기는 최대 16,777,216이다. 글자 크기는 1~512, 9-slice 경계는 0~2,147,483,647을 허용한다.
- 바이너리 v1은 압축을 사용하지 않는다. 런타임은 섹션의 범위·해시·레코드와 참조를 확인한 뒤 UIL 트리를 조립한다. 런타임은 UIL 계약 검증을 통과한 트리만 Godot 객체로 만든다. SHA-256은 손상 검출에 쓰인다. 정적 이미지는 등록 ID와 UIL의 기존 인벤토리 경로 표기를 받는다. 동적 상태는 등록 이미지 리졸버의 해석과 정적 폴백을 따른다.
- 바이너리 텍스트 바인딩은 문자열·숫자·불리언만 치환한다. 배열·사전 등 다른 값은 빈 문자열로 처리한다. 씬 인스턴스에 연결된 로더에는 바이너리 문서를 추가로 불러올 수 없다. 거부할 때 로더는 기존 씬과 이미지 해석 설정을 유지한다.

## 인벤토리 실측

측정은 640×320 화면에 6열·4행, 24개의 원본 PNG가 표시되는 고정 상태를 사용한다. MorphUI 두 경로는 같은 UIL과 Godot 로더를 사용한다. 네이티브 대조군은 수동으로 고정 좌표를 계산한다. 네이티브 대조군에서는 하나의 `Node2D`가 슬롯 배경과 아이콘을 그린다. 측정은 세 경로에서 동일한 첫 프레임을 픽셀 단위로 확인한다.

```powershell
$assets = (Resolve-Path games/assets).Path
$output = Join-Path $env:TEMP ('morph-binary-bench-' + [guid]::NewGuid())
godot --position -2000,-2000 --resolution 640x320 --disable-vsync --max-fps 0 --audio-driver Dummy --path runtimes/godot --script res://binary/benchmark_inventory.gd -- $assets $output 25
```

측정은 같은 프로세스에서 경로별로 5회 워밍업하고 25회씩 측정했다. 측정은 매 라운드 시작 경로를 바꿨다. 측정은 파일을 측정 전 생성하거나 열어 운영체제 캐시가 준비된 상태에서 실행했다. 측정은 매번 새 이미지 리졸버와 UI를 만들었다. 첫 프레임 시간에는 파일 읽기, 검증과 객체 생성부터 `frame_post_draw`까지의 시간이 포함된다. 메모리는 읽기 직전부터 첫 그리기까지의 Godot 정적 할당량 차이다. 디스플레이 표시 지연, 운영체제 프로세스 RSS와 VRAM은 지표에서 제외한다. [Godot 렌더링 신호](https://docs.godotengine.org/en/4.5/classes/class_renderingserver.html), [Godot 메모리 계측](https://docs.godotengine.org/en/4.5/classes/class_os.html)

작성자는 2026-12-05에 Windows 11 Pro 빌드 26300, Ryzen 7 3700X, RAM 32 GiB, GeForce RTX 2080 SUPER에서 측정을 실행했다. 측정은 Godot 4.5.1 디버그 빌드, OpenGL Compatibility 3.3, NVIDIA 드라이버 621.40을 사용했다. 측정은 VSync를 껐고 FPS 제한을 0으로 설정했다.

| 경로 | 산출물 크기 (B) | 첫 그리기 p50 / p95 (ms) | Godot 정적 메모리 증가 p50 / p95 (B) |
| --- | ---: | ---: | ---: |
| MorphUI JSON | 4,252 | 78.860 / 128.730 | 463,364 / 463,364 |
| MorphUI 바이너리 | 3,640 | 90.989 / 148.120 | 459,268 / 459,268 |
| 수동 최적화 Godot | 747 | 88.295 / 137.230 | 31,456 / 31,456 |

산출물 크기는 압축하지 않은 JSON 파일, 바이너리 파일, LF 줄바꿈을 사용하는 네이티브 GDScript 소스의 바이트 수다. 공통 상태·카탈로그·런타임은 크기 비교에서 제외한다. 세 경로가 공통으로 읽은 PNG 24개의 합계는 121,906 B다. 바이너리 파일은 JSON보다 612 B 작았다. 첫 그리기의 관측 범위는 세 경로에서 겹쳤다. 첫 프레임 픽셀의 SHA-256은 `20f86070cca6bad01b6f01981199c68a9e5192e0c57842f65ec844841a859e21`이다.
