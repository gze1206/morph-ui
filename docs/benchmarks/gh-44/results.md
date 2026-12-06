# GH-44 Godot 아틀라스 프레임 조사

2026-12-06 Windows에서 Godot 4.5.1 stable, OpenGL 3.3 compatibility, NVIDIA GeForce RTX 2080 SUPER, 드라이버 621.40으로 공통 24칸 인벤토리의 첫 그리기 직후 SubViewport 이미지를 읽었다. 뷰포트는 1280×720, VSync는 꺼짐, FPS 제한 없음이다. `slotIcon0`은 `items/sword.png`이며 원본과 아틀라스 모두 최근접 필터를 사용한다. 각 경로의 픽셀 데이터 SHA-256은 각각 `2748c7339cdeb18c12bc5ecbb9bb6b029de878d790a22c7249d4d6e1978a487f`, `7b03347afc155264fd5b5572bc570f67a1e7848d347155a9a7bd476e172ce569`이다. 이 해시는 PNG 파일이 아닌 디코딩된 프레임 데이터의 해시다.

[원본](original.png), [아틀라스](atlas.png), [채널별 절대 차이](difference.png)에서 RGB 또는 알파가 다른 픽셀은 206개다. 차이는 x=502~529, y=375~391의 검 아이콘 영역에 모이며, 경계 사각형은 28×17이다. 채널별 최대 절대 차이는 214이고 알파 채널 차이는 없다. 좌표는 왼쪽 위가 (0, 0)이다. 이 숫자는 해당 입력과 환경의 관찰값이며 다른 화면이나 GPU의 허용치가 아니다.

## 가설별 관찰

| 가설 | 관찰 및 한계 |
| --- | --- |
| 원본과 팩의 이미지 또는 알파 손실 | 검 PNG를 RGBA로 디코딩한 픽셀과 아틀라스 페이지의 해당 64×64 영역이 동일했다. 출력 차이는 검 영역에만 있으나 다른 에셋은 개별 비교하지 않았다. |
| 필터·UV와 패킹 좌표 | 두 경로의 이미지 컨트롤은 최근접 필터다. 검은 64×64이고 아틀라스 page-1의 정수 좌표 (529, 67)에 놓인다. 실험용 코드에서 아틀라스 영역을 x와 y 각각 +0.001픽셀 이동하자 이 환경의 두 프레임 해시가 같았다. x 또는 y 한 축만 이동하면 각각 다른 해시가 나왔고, 양 축을 -0.001픽셀 이동하면 기존 차이가 남았다. 샘플링 좌표의 영향을 지지하지만 GPU 내부 반올림을 직접 관측한 것은 아니다. 이 오프셋은 범용 수정이 아니다. |
| 여백·필터 클리핑 | 팩은 가장자리 픽셀을 1픽셀 복제한다. 실험에서 `AtlasTexture.filter_clip`을 꺼도 차이 206개와 범위는 같았다. 다른 여백 크기는 실험하지 않았다. |
| 픽셀 스냅·배치 | 같은 UIL 트리와 뷰포트에서 차이가 검 아이콘 안에 한정됐다. 스냅 설정이나 소수 좌표를 따로 바꾸지는 않았으므로 일반적인 영향을 배제하지 못한다. |
| 알파 합성·색 공간 | 디코딩한 검 픽셀과 출력 알파는 동일했다. 합성 방식과 색 공간을 독립적으로 바꾼 실험은 하지 않았다. |

## 재현

저장소 루트에서 아래 PowerShell 명령을 실행한다. `$atlas`는 존재하지 않는 경로, `$output`은 쓰기 가능한 기존 디렉터리다. 그래픽 디스플레이가 필요하다. 캡처 스크립트는 기존 벤치마크의 상태와 첫 그리기 시점을 사용하되 측정을 반복하지 않는다.

```powershell
$godot = 'Godot_v4.5.1-stable_win64_console.exe의 절대 경로'
$assets = (Resolve-Path games/assets).Path
$fixtures = (Resolve-Path tests/fixtures).Path
$atlas = Join-Path $env:TEMP ('gh44-atlas-' + [guid]::NewGuid())
$output = Join-Path $env:TEMP ('gh44-capture-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $output | Out-Null
& $godot --headless --path runtimes/godot --script res://atlas/pack_inventory.gd -- $assets $atlas
& $godot --rendering-method gl_compatibility --resolution 1280x720 --disable-vsync --max-fps 0 --audio-driver Dummy --path runtimes/godot --script res://diagnostic_gh44.gd -- $fixtures $assets $atlas $output 2
```

### 좌표와 클리핑 실험 재현

별도 작업 공간에서 `runtimes/godot/uil_loader.gd`를 `runtimes/godot/diagnostic_loader.gd`로 복사하고, 캡처 스크립트의 `res://uil_loader.gd`를 복사본 경로로 바꾼다. 복사본에서 `atlas.region = region`만 각각 다음 식으로 바꾸어 위 캡처 명령을 매번 실행한다. 앞의 네 숫자는 왼쪽·위·오른쪽·아래 성장량이며 영역 크기는 유지된다.

- 양 축 양수: `atlas.region = region.grow_individual(-0.001, -0.001, 0.001, 0.001)`
- x축만 양수: `atlas.region = region.grow_individual(-0.001, 0.0, 0.001, 0.0)`
- y축만 양수: `atlas.region = region.grow_individual(0.0, -0.001, 0.0, 0.001)`
- 양 축 음수: `atlas.region = region.grow_individual(0.001, 0.001, -0.001, -0.001)`

클리핑 실험은 원본 로더를 다시 복사하고 `atlas.filter_clip = true`만 `false`로 바꾸어 실행한다. 실험이 끝나면 캡처 스크립트의 로더 경로를 원복하고 복사본을 삭제한다. 이 실험은 프로덕션 설정 변경이 아니다.

## 비교 기준 제안

현재 공통 fixture와 GH-27 판정은 프레임 해시의 정확한 일치를 요구하며, 이 조사로 완화하지 않는다. 향후 차이를 허용하려면 fixture에 엔진·버전·렌더러·GPU, 입력과 상태, 비교 해상도, 허용 영역, 다른 픽셀 수와 채널 오차의 상한을 함께 명시하고 영역 밖 차이는 실패시킬 수 있다. 위 관측의 206개와 사각형은 단일 환경 표본으로, 상한 채택 전에 여러 GPU와 배율·이미지에서 반복 측정하고 승인해야 한다. 아틀라스 패스는 GH-27에서 이득이 확인되지 않아 채택되지 않았다.

후속 조사에서는 패딩 확장과 UV 보정의 효과를 다양한 배율·이미지·렌더러에서 각각 검증한다. 본 조사는 런타임 구현과 fixture 판정을 바꾸지 않는다.
