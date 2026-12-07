# GH-30·GH-32 추가 실행 기록

2026-12-07 KST, 기준 커밋 `0e715e830e65bcf90354fce95941f6e29c0127b2`에서 Windows, Godot 4.5.1 stable 및 Unity 6000.4.9f1을 사용했다. 두 엔진은 순차 실행했다. 기존 [GH-46 비교](../../gh-46-engine-baseline.md)의 입력과 테스트를 재사용했으며 성능은 측정하지 않았다.

| 범위 | 관측과 한계 |
| --- | --- |
| Godot 저장 씬 | `uil-v1/behavior.json`을 씬으로 저장·재개방한 [계층과 로컬 좌표](scene.log)를 수집했다. 루트는 `(3, 4, 100, 100)`, 프레임은 `(5, 9, 40, 20)`이다. 라벨 높이는 입력 20과 달리 엔진 레이아웃 결과 23이다. 이 실행에서 이미지 경로는 로드되지 않았고 지원하지 않는 패널 클릭 경고도 발생했으므로 이미지 표시나 클릭을 입증하지 않는다. 기존 씬 재개방·재연결 테스트와 GH-46 입력 비교는 통과했다. |
| Godot 픽셀 | 일반 렌더러의 슬롯 하나를 포함한 400×360 합성 인벤토리 fixture에서 원본과 아틀라스 [프레임](original.png), [프레임](atlas.png)의 픽셀 바이트가 일치했다. 이는 공통 24칸 인벤토리 비교가 아니다. [실행 로그](capture.log)의 진단 시험은 일부 누락·손상 에셋에 대한 경고와 오류를 의도적으로 발생시킨다. 두 PNG의 SHA-256은 `c34eb39cc5d867a15775e3e6b3b70a419e07e9a46c6e5d6e08fe99a0f994d1be`다. Godot 헤드리스 dummy 렌더러에서 별도 SubViewport의 `get_image()`는 null이었으므로 헤드리스 픽셀은 미검증이다. 이 렌더 텍스처는 사람이 창을 본 확인이 아니다. |
| Unity 임포트 | 배치 EditMode 14개가 통과했다([결과 발췌](unity-result-excerpt.txt), [임포트 로그 발췌](unity-import-excerpt.log)). 기존 GH-46 메모리 비교도 통과했다. 생성된 인벤토리 24·100과 HUD의 [요소 계층 및 좌표](unity-tree.txt)를 수집했다. 예를 들어 24칸 첫 슬롯의 로컬 사각형은 `(0, 0, 44, 44)`, 패널 기준 world 사각형은 `(493, 361, 44, 44)`다. 덤프는 임포트된 트리의 레이아웃 관측이며 화면 픽셀이나 사용자 입력의 증거가 아니다. 임포트 캐시는 유지됐다. |

Godot 에디터의 직접 메뉴 조작과 실제 창 확인, Unity 미리 보기의 사람이 본 확인과 캡처는 미실행이다. 이벤트·바인딩의 Unity 런타임 실행도 검증하지 않았다. 두 이슈는 열어 둔다.

## 재현

저장소 루트에서 각 버전 실행 파일을 `GODOT_BIN`, `UNITY_EDITOR`로 지정하고 .NET SDK 11.0.100을 PATH에서 사용할 수 있게 한다. 아래 명령은 새 임시 디렉터리를 만들고 결과를 그곳에 남긴다. Unity 프로젝트가 다른 에디터에서 열려 있지 않아야 한다. 명령은 순서대로 실행한다.

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) ('morph-evidence-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
Write-Output "증거 출력: $out"
& $env:GODOT_BIN --headless --path runtimes/godot --script res://tests/gh30_scene_dump.gd
$env:MORPH_FRAME_DIR = $out
& $env:GODOT_BIN --path runtimes/godot --script res://tests/test_inventory_atlas.gd
node --test tests/gh-46-godot-baseline.test.mjs
$env:MORPH_GH32_DUMP = Join-Path $out 'unity-tree.txt'
node --test tests/gh-46-unity-baseline.test.mjs
```

Unity 명령은 생성된 UXML·USS를 준비한 후 에디터 배치 테스트를 실행한다. 원본 Unity 로그와 XML에는 로컬 환경 정보가 포함될 수 있어 저장소에는 관련 부분만 수록했다. Unity의 좌표는 레이아웃과 픽셀 스냅 환경에 따라 달라질 수 있다.
