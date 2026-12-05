# Godot UIL 런타임

Godot 4에서 실행한다. 캐시가 없는 최초 실행 시 `godot --headless --path runtimes/godot --editor --import`로 임포트한다.

`godot --path runtimes/godot -- --uil=/절대/경로.json --watch`로 실행한다. `--check`는 로드 결과를 종료 코드로 반환한다. 단위 점검은 `godot --headless --path runtimes/godot --script res://tests/test_loader.gd`로 실행한다. 다른 프로젝트에서는 `uil_loader.gd`를 복사하고 `load_document`에 JSON 데이터를 전달한다. `uil_event` 시그널은 이벤트 이름과 원래 노드 ID를 전달한다.

`load_document`를 호출하는 동일한 로더 인스턴스에서 `set_state({"gold": 42, "hpRatio": 0.5})`로 상태를 병합한다. `get_state()`는 현재 상태의 복사본을 반환한다. 재로드할 때도 같은 로더 인스턴스를 사용하면 상태가 유지된다. `uil_event`에 연결한 호스트가 이벤트에 응답해 상태를 갱신한다.

이미지의 상대 경로는 로더의 `asset_base`를 기준으로 해석한다. 실행 프로그램에서는 `--asset-base=/에셋/경로`로 지정하며 기본값은 `res://`다. 이미지가 없으면 배경색을 유지하고 경고한다. `imageSlice`는 왼쪽, 위, 오른쪽, 아래 순서의 원본 픽셀 경계다. 이미지 점검은 `godot --headless --path runtimes/godot --script res://tests/test_images.gd`로 실행한다.
