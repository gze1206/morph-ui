# GH-30 Godot 실행 기록

2026-12-06 KST에 기준 커밋 `b6234a4d71a87375ebd5d3cace64f7c2d8e2cd83`과 GH-30 프레임 저장 변경에서 실행했다. Windows NT 10.0.26300, Ryzen 7 3700X, GeForce RTX 2080 SUPER 드라이버 32.0.16.2140, Godot 4.5.1.stable.official.f62fdbde1이다. 그래픽 실행은 OpenGL 3.3 Compatibility, NVIDIA 621.40이다. 성능 측정은 하지 않았다.

| 항목 | 결과와 범위 |
| --- | --- |
| 씬 생성·저장·재개방과 호스트 재연결 | 헤드리스 테스트 통과. 에디터 프로세스를 자동 실행하고 저장 씬을 다시 읽으며 별도 인스턴스의 바인딩과 시그널을 검사했다. 실제 메뉴 클릭과 눈으로 본 에디터 확인은 미실행이다. [로그](test_tool_time_scene.log) |
| JSON과 아틀라스 프레임 | 비헤드리스 Godot 테스트의 400×360 SubViewport에서 원본과 아틀라스의 픽셀 바이트 일치. 이 테스트는 자체 인벤토리 이미지 fixture를 사용하며 공통 24·100칸 전체 재생을 증명하지 않는다. [로그](capture.log), [원본](original.png), [아틀라스](atlas.png). 두 PNG의 SHA-256은 `c34eb39cc5d867a15775e3e6b3b70a419e07e9a46c6e5d6e08fe99a0f994d1be`다. PNG는 화면 스크린샷이 아닌 렌더 텍스처다. |
| 바이너리 | 헤드리스에서 직렬화 왕복과 원본·아틀라스 트리 동등성 통과. 공통 인벤토리 24·100칸의 비헤드리스 비교는 아래 추가 실행에 기록한다. HUD 프레임은 미실행이다. [로그](test_binary_uil.log) |
| 상태·클립 입력·교체·해제 | 비헤드리스 Godot에서 기존 교체 fixture로 바인딩, 클립 안팎의 `SubViewport.push_input` 합성 입력, 무효 교체 거부와 이전 트리 유지, 시그널·트리·텍스처 해제를 검사해 통과했다. OS 물리 입력과 공통 재생 전체의 확인은 아니다. [로그](replacement-graphics.log) |
| 직접 GUI 조작 | 미실행. `orca computer capabilities` 실행 시 Windows 보안 검사가 컴퓨터 제어 런타임을 `ScriptContainedMaliciousContent`로 차단했다. 에디터 메뉴 조작, 직접 클릭 및 화면 캡처는 확인하지 않았다. |

## 재현

저장소 루트에서 Godot 4.5.1 콘솔 실행 파일을 `$g`로 지정한다. 최초 임포트는 `& $g --headless --path runtimes/godot --editor --import`다. [임포트 로그](import.log).

```powershell
$env:MORPH_FRAME_DIR = (Resolve-Path docs/evidence/gh-30).Path
& $g --path runtimes/godot --script res://tests/test_inventory_atlas.gd
& $g --path runtimes/godot --script res://tests/test_replacement_conformance.gd
& $g --headless --path runtimes/godot --script res://tests/test_tool_time_scene.gd
& $g --headless --path runtimes/godot --script res://tests/test_binary_uil.gd
```

프레임 저장 기능의 검증은 `GODOT_BIN`을 지정해 `node --test tests/gh30-capture.test.mjs`로 실행한다. 저장 기능이 없을 때 파일 부재로 실패한 [red 로그](red.log)와 구현 후 통과를 확인했다. 실행 로그의 경고는 의도적으로 누락된 이미지 및 이벤트 진단 사례를 포함한다.

헤드리스 회귀는 `runtimes/godot/tests/test_*.gd` 13개를 각각 `--headless --path runtimes/godot --script res://tests/<파일>`로 순차 실행했으며 모두 종료 코드 0이었다. 원시 출력은 `gh30-test_*-all.log`다. 공통 전체 검증 `node tools/verify.mjs`는 첫 .NET 테스트가 지연되어 중단했으며 미완료다.

## 공통 인벤토리 재생 추가 실행

기존 `benchmark_phase2.gd`를 24·100칸 JSON, 생성한 아틀라스와 바이너리로 비헤드리스 실행했다. 최초 실행은 Godot 4.5.1에서 변수 타입 추론 오류로 실패했으며 [로그](common-parse-failure.log)에 남겼다. 형식을 지정한 뒤 실행은 종료 코드 0이었다. 4회 예열 후 비교 블록 2회에서 100칸 아틀라스, 24·100칸 바이너리는 각 블록의 프레임 해시와 검사한 재생 값이 일치했다. **24칸 아틀라스는 두 블록 모두 프레임 해시가 달라 실패다.** 재생의 관찰값은 일치했으나 픽셀 차이의 원인은 아직 확인하지 않았다. 재현된 알려진 불일치는 [#44](https://github.com/gze1206/morph-ui/issues/44)에서 추적한다. 두 해시는 기존 [GH-27 기록](../../benchmarks/gh-27/results.md)과 같다. [원시 로그](common-graphics.log)는 자체 계측값도 포함하지만 이번 실행은 사전 확정된 성능 측정이 아니므로 성능 결론을 내리지 않는다. 이 스크립트는 인벤토리 상태·합성 클릭만 재생하며 HUD, 교체 및 모든 공통 사례를 확인하지 않는다.

아래는 추가 실행의 PowerShell 명령이다. 임시 디렉터리는 새로 만들고 `$g`는 앞서 지정한 Godot 실행 파일이다.

```powershell
$fixtures = (Resolve-Path tests/fixtures).Path
$assets = (Resolve-Path games/assets).Path
$scratch = Join-Path $env:TEMP ('gh30-' + [guid]::NewGuid())
New-Item -ItemType Directory $scratch | Out-Null
$atlas = Join-Path $scratch 'atlas'
& $g --headless --path runtimes/godot --script res://atlas/pack_inventory.gd -- $assets $atlas
foreach ($layout in @('24-6', '100-10')) {
    $id = $layout.Split('-')[0]
    & $g --headless --path runtimes/godot --script res://binary/emit_uil.gd -- $assets (Join-Path $fixtures "inventory/$layout.json") (Join-Path $scratch "inventory-$id.muil")
}
& $g --resolution 1280x720 --disable-vsync --max-fps 0 --audio-driver Dummy --path runtimes/godot --script res://benchmark_phase2.gd -- $fixtures $assets $atlas $scratch 2
```
