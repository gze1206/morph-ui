# Unity UI Toolkit 에디터 검증 기록

## 실행 조건

- 일시: 2026-12-06 07:49 UTC. Windows, Unity 6000.4.9f1 (f7258d6eebbe).
- 입력: `tests/fixtures/inventory/24-6.json`, `tests/fixtures/inventory/100-10.json`, `tests/fixtures/uil-v1/hud.json`. 기준: [공통 사례](../tests/fixtures/phase2/cases.json)와 [재생 자료](../tests/fixtures/phase2/replay.json).
- 명령: `node --test runtimes/unity/prepare.test.mjs`. 이어서 작업자는 `UNITY_EDITOR`를 Unity 실행 파일로 지정하고 `node runtimes/unity/verify.mjs`를 실행한다.
- 원본 결과: 실행 작업 공간의 `runtimes/unity/TestResults.xml`과 `runtimes/unity/unity-tests.log`. 원본에는 로컬 경로와 라이선스 환경 정보가 있다. 그래서 저장소는 원본을 포함하지 않는다.

## 결과

| 항목 | 결과 | 근거와 제한 |
| --- | --- | --- |
| UXML·USS와 사이드카 생성 | 통과 | 인벤토리 24·100과 HUD의 각 다섯 파일이 생성됐다. |
| Unity EditMode | 통과 | 12개 중 12개 통과, 실패·미실행 0개. 결과 XML의 실행 시각은 07:49:20–07:49:33 UTC다. |
| 인벤토리 임포트 | 통과 | 두 문서의 루트 ID, 슬롯 자식 수 24·100, USS 연결, 적용된 패널 이미지와 9-slice 값, 정렬 클릭 선언과 클리핑·이미지 바인딩 생략 진단을 검사했다. 픽셀 모양은 이 검사로 증명하지 않는다. |
| HUD 임포트 | 통과 | 루트의 다섯 자식 순서, USS 연결, HP 텍스트·너비 및 표시 바인딩 선언을 검사했다. 기존 EditMode 테스트는 HUD의 글자 크기·색과 배치를 확인한다. |
| 이벤트·바인딩 실행 | 지원 범위 밖 | 사이드카는 선언을 표시하며 에디터 미리 보기에서 실행하지 않는다. |
| 인벤토리·HUD 미리 보기와 캡처 | 미실행 | 재시도에서도 Windows 보안 검사가 Orca 컴퓨터 제어 런타임을 `ScriptContainedMaliciousContent`로 차단해 GUI 조작과 화면 캡처를 수행하지 못했다. 배치 EditMode 통과는 시각 미리 보기의 대체 증거가 아니다. |

작업자는 미리 보기의 각 선언 표시를 개별 대조하지 않았다. 실제 GUI 캡처와 함께 후속 확인이 필요하다. 작업자는 성능을 측정하지 않았다.




