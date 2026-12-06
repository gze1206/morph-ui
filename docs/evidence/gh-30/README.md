# GH-30 Godot 실행 기록

2026-12-06 KST에 기준 커밋 `b6234a4d71a87375ebd5d3cace64f7c2d8e2cd83`과 GH-30 프레임 저장 변경에서 실행했다. Windows NT 10.0.26300, Ryzen 7 3700X, GeForce RTX 2080 SUPER 드라이버 32.0.16.2140, Godot 4.5.1.stable.official.f62fdbde1이다. 그래픽 실행은 OpenGL 3.3 Compatibility, NVIDIA 621.40이다. 성능 측정은 하지 않았다.

| 항목 | 결과와 범위 |
| --- | --- |
| 씬 생성·저장·재개방과 호스트 재연결 | 헤드리스 테스트 통과. 에디터 프로세스를 자동 실행하고 저장 씬을 다시 읽으며 별도 인스턴스의 바인딩과 시그널을 검사했다. 실제 메뉴 클릭과 눈으로 본 에디터 확인은 미실행이다. [로그](test_tool_time_scene.log) |
| JSON과 아틀라스 프레임 | 비헤드리스 Godot 테스트의 400×360 SubViewport에서 원본과 아틀라스의 픽셀 바이트 일치. 이 테스트는 자체 인벤토리 이미지 fixture를 사용하며 공통 24·100칸 전체 재생을 증명하지 않는다. [로그](capture.log), [원본](original.png), [아틀라스](atlas.png). 두 PNG의 SHA-256은 `c34eb39cc5d867a15775e3e6b3b70a419e07e9a46c6e5d6e08fe99a0f994d1be`다. PNG는 화면 스크린샷이 아닌 렌더 텍스처다. |
| 바이너리 | 헤드리스에서 직렬화 왕복과 원본·아틀라스 트리 동등성 통과. 실제 바이너리 공통 화면 프레임은 미실행이다. [로그](test_binary_uil.log) |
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
`r`n헤드리스 회귀는 `runtimes/godot/tests/test_*.gd` 13개를 각각 `--headless --path runtimes/godot --script res://tests/<파일>`로 순차 실행했으며 모두 종료 코드 0이었다. 원시 출력은 `gh30-test_*-all.log`다. 공통 전체 검증 `node tools/verify.mjs`는 첫 .NET 테스트가 지연되어 중단했으며 미완료다.
