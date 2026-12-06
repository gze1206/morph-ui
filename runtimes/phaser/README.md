# Phaser 백엔드 시제품

이 디렉터리는 [GH-46 명세](../../docs/spec/GH-46-backend-contract.md) AC-10의 내부 실험이다. Phaser 3.90.0의 Canvas 렌더러에서 검증했으며 공개 API나 공식 지원 완료를 뜻하지 않는다. Phaser 4와 WebGL 렌더러는 확인하지 않았다.

시제품은 [Canvas 시제품](../canvas/README.md)의 문서 검증, 수명주기, 상태와 입력 처리를 재사용하고 배경 사각형을 Phaser `Graphics`에 출력한다. 인스턴스는 장면에서 새 `Graphics` 하나를 만들고 종료 시 해제한다. scene과 입력 서비스는 빌린다. 호스트는 인스턴스를 scene 종료 전에 종료하고, 포인터의 문서 좌표를 `clickAt`, 키를 `keyDown`에 명시적으로 전달한다. scene의 이벤트 리스너는 호스트가 연결하고 해제한다.

| 기능 | 상태 |
| --- | --- |
| 생성, 상태, 교체, 종료 | Canvas 시제품과 같은 처리. `Graphics`는 인스턴스가 소유한다. |
| 배경색, 순서, 상위 클립, 너비·가시성 바인딩 | 직사각형을 클립 교집합으로 잘라 Phaser `Graphics`에 그린다. |
| 포인터, 포커스, Enter·공백 활성화 | 공통 문서 좌표와 결과를 호스트가 전달한다. |
| 텍스트, 이미지, 이미지 슬라이스·틴트, 아이콘과 해당 바인딩 | 미지원. 생성·교체 시 노드와 필드를 포함한 진단으로 거부한다. |
| 비동기 폰트·리소스, 카메라 변환, DPR 자동 적용 | 미구현. 호스트는 scene 카메라와 문서 좌표가 일치하도록 구성한다. |

필수 capability는 `render`, `pointer`, `keyboard.activate`만 인식한다. 미지원 의미나 다른 필수 capability는 거부한다. 공통 계약 적합성의 일부 사례만 통과했으며 전체 AC-10은 미완료다.

## 확인

```sh
node --test runtimes/phaser/backend.test.mjs
node --test public-playground/phaser-backend.test.mjs
```

두 번째 명령은 `public-playground`의 `npm ci --ignore-scripts`와 Playwright Chromium이 필요하다. 실제 Phaser scene의 Canvas 렌더링과 포인터를 확인한다. 테스트의 고정 의존성 Phaser 3.90.0은 제품 런타임을 설치하거나 호스트의 Phaser 버전을 지정하지 않는다.
