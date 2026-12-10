# GH-46 capability 협상

이 문서는 ADR 0004의 S3 구현 범위를 설명한다. capability 버전은 공개 API 버전과 UIL 문서 버전과 독립이다. .NET의 `BackendCapability`는 이름과 정수 버전을 구분한 값이며 `BackendCapabilities`는 표준 요구를 제공한다.

| 표준 이름 | 버전 | 의미 |
| --- | --- | --- |
| `morph.render` | 1 | 런타임의 기본 렌더 의미 |
| `morph.pointer` | 1 | 포인터 입력 |
| `morph.keyboard.activate` | 1 | 키보드 활성화 입력 |

이 묶음의 협상은 버전이 정확히 일치할 때만 지원한다. 버전은 양의 정수이며 더 크거나 작은 다른 양수 버전의 호환성을 가정하지 않는다. 이름 비교는 대소문자를 구분한다. null 요구 배열은 잘못된 입력이고 빈 배열은 추가 요구가 없음을 뜻한다. 런타임 렌더 백엔드는 빈 배열이라도 기본 렌더 의미를 제공한다. 툴타임 산출기는 렌더 장치를 요구하지 않으며 별도의 대상 요구를 사용한다.

표준 이름은 `morph.<기능>`으로 시작한다. 확장 이름은 `ext.<소유자>.<기능>`으로 시작하며 뒤에 추가 구간을 둘 수 있다. 점으로 구분한 각 구간은 ASCII 소문자로 시작하고 소문자·숫자·하이픈만 포함하며 하이픈으로 끝나지 않는다. 이 분리는 이름 문법만 검사하며 소유자 신원을 증명하지 않는다. 각 확장 패키지는 자기 소유자 구간의 충돌 방지를 관리한다.

잘못된 목록, 이름, 버전은 각각 `invalid-capabilities`, `invalid-capability-name`, `invalid-capability-version`으로 거부한다. 문법이 맞지만 지원하지 않는 이름은 `unsupported-capability`, 지원하는 이름의 다른 양수 버전은 `unsupported-capability-version`으로 거부한다. 진단은 `error` 심각도와 `capability` 필드를 담는다. 동일한 [언어 중립 fixture](../tests/fixtures/backend-capabilities.json)를 인메모리와 외부 패키지 구현에서 재생한다. 표준 식별자 추가와 공개 API 호환성은 ADR 0003과 #47의 기준선 절차를 따른다.
