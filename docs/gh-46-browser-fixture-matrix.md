# GH-46 Canvas·Phaser 브라우저 fixture 범위

이 표는 Chromium에서 확인한 시제품 범위를 기록한다. Phaser 표면 경로는 Canvas 코어의 결과를 Phaser 텍스처로 표시하므로 두 경로의 일치는 독립 구현 간 비교가 아니다. 실제 엔진 통합과 공식 지원 완료를 뜻하지 않는다.

| 공통 입력 | Canvas 2D | Phaser | 확인과 남은 범위 |
| --- | --- | --- | --- |
| `backend-capabilities.json` | 런타임 25개 | Graphics·표면 각 25개 | 이름·버전·순서·진단을 확인한다. 기본 렌더 부재는 불완전한 테스트 호스트로 재현한다. 툴타임 사례는 이 런타임 검사 범위 밖이다. |
| `backend-render.json` | 17개 | 표면 17개 | 배경·이미지·틴트·텍스트 색·합성 픽셀과 지정된 9-slice 모서리를 기대값과 비교한다. Phaser Canvas 출력 픽셀을 읽는다. 텍스트는 글리프 대신 테스트 호스트가 색 사각형을 그린다. Graphics의 이미지·텍스트는 지원하지 않는다. |
| `backend-input.json` | 성공 사례 8개 | Graphics·표면 각 8개 | 단일 입력을 순서대로 호출해 이벤트와 키 활성화로 관찰한 포커스를 비교한다. 출력 버퍼, 배치 원자성, 비유한 좌표·미지원 키·부분 가용성 등 나머지 11개는 JS 선택 입력 계약이 없어 재생하지 않는다. 성공 사례에서도 용량 의미는 검사하지 않는다. |
| `backend-diagnostics.json` | 11개 | 표면 11개 | 생성 실패와 텍스트·리소스 폴백의 코드·필드·심각도·원인·순서와 sink 부재·실패를 확인한다. 폰트·리스는 테스트 호스트가 제공한다. |
| `backend-text-width.json` | 3개 | 표면 3개 | 프레임 렌더와 선택 세션에서 0·제한·여유 폭과 표시 정책을 확인한다. 실제 글리프 계량의 엔진 간 일치는 주장하지 않는다. |
| `backend-resource-lifecycle.json` | 2개 | 표면 2개 | 동기 취소 알림, 교체·종료 후 늦은 완료와 단일 해제를 확인한다. 실제 네트워크 로더가 아닌 테스트 리스를 사용한다. |
| `uil-v1/cases.json` | 18개 | 표면 18개 | 생성과 교체의 성공 또는 진단, 실패 시 문서·상태 보존을 확인한다. 비버튼 이벤트, 자식 배열 누락, 소수 또는 Int32 초과 슬라이스는 기존 Three.js 검증기와 다르게 거부한다. |
| `phase2/replay.json` | 24칸·100칸 inventory, HUD, 중첩, 교체 | Graphics 중첩, 표면 나머지 | 100칸은 실제 프레임 PNG, 404와 명시적 투명 폴백, 상태·두 클릭·해제를 확인한다. 아이콘 좌표의 배경색 절대값과 빨간 대조 이미지의 출력 픽셀을 확인한다. 교체 fixture의 `hover`는 진단 후 테스트 호스트가 제거하며, 누락 이미지는 명시적 폴백을 제공한다. |

`public-playground/backend-conformance.test.mjs`, `backend-inventory-conformance.test.mjs`, `backend-hud-conformance.test.mjs`, `canvas-render-fixture.test.mjs`, `canvas-text.test.mjs`, `phaser-text.test.mjs`가 이 표의 사례를 검사한다. 브라우저 검사는 `public-playground`의 `npm test`와 Chromium CI에서 실행한다. `tools/verify.mjs`는 브라우저 설치가 필요한 이 검사들을 실행하지 않는다.

Phaser WebGL의 별도 사례는 Chromium SwiftShader에서 Canvas 표면을 텍스처로 표시하는 경로를 확인한다. 위 fixture 전체를 WebGL에서 재생하지 않았으며 물리 GPU, Chromium 외 브라우저, DPR·카메라 변환과 실제 호스트의 폰트·비동기 로더는 확인하지 않았다. Canvas 검증은 현재 Three.js UIL 검증기를 사용하므로 독립 패키지 경계도 남아 있다.
