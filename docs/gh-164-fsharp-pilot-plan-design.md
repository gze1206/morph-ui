# GH-164 — F# 예비 계획 생성 설계 초안

상태: 제안 A 진행. 운영자는 2026-12-16에 이 설계 방향을 선택했다. 패키지 버전은 아래 사유로 미결이다. 이 문서는 기존 계열을 종료하거나 측정 계획을 등록하지 않는다. [ADR 0007](decisions/0007-measurement-js-retirement.md)은 새 F# 계열의 버전·환경·입력과 판정 기준을 실행 전에 등록하도록 요구한다. [승인된 단계 계획](gh-164-js-retirement-proposal.md)은 새 계열의 버전과 스키마를 별도로 설계하도록 한다.

## 제안 A: 독립된 새 계획 형식

F# 공개 명령은 `pilot-plan-create <요청.json> <새 계획.json>`을 받는다. 요청은 브라우저와 기존 페이지 수집기 경로, F# 계열 식별자, 예열 수와 시도 수를 담는다. 출력은 `schema: gh164-fsharp-pilot-v1`, 생성기 어셈블리 SHA-256, .NET 런타임, 소스 커밋, 수집기 실행 파일과 외부 파일 해시, 관측 환경, 군, 지표, 예열과 판정 규칙을 포함한다. 출력은 `CreateNew`로 쓴다. 입력 오류나 검증 실패는 파일을 만들지 않는다.

이 형식은 과거 JS 계획과 구별된다. 기존 JS 실행기는 새 필드를 해석한다고 가정하지 않는다. 단계 2의 F# 실행기는 새 스키마를 별도로 검사해야 한다. 테스트는 공통 군·지표·규칙을 실제 JS 계획과 비교한다. F# 생성기와 런타임 필드의 차이는 별도 기대값으로 검증한다.

## 관측과 등록 경계

계획 생성기는 현재 체크아웃의 커밋과 깨끗한 상태를 직접 확인한다. 계획 생성기는 입력·수집기·외부 파일을 직접 열어 SHA-256을 계산한다. 계획 생성기는 허용된 파일과 실제 경로의 개인정보 검사를 적용한다. 호출자가 제공한 `observed` 값이나 해시를 검증 없이 신뢰하지 않는다.

기존 JS 생성기는 Playwright로 브라우저를 실행해 버전을 읽는다. F# 경로에는 아직 Playwright for .NET 의존성이 없다. F# 생성기가 브라우저의 `--version` 출력만 사용하면 현재 Playwright 관측과 같다고 증명되지 않는다. 선택 가능한 방법은 (1) 정확한 버전의 Playwright for .NET을 고정해 실제 브라우저를 관측하거나, (2) 수집기가 기록한 관측 증거와 바이너리 해시를 별도 검증하는 것이다. 후자는 검증 가능한 관측 형식과 신뢰 경계를 새로 정의해야 한다.

운영자는 2026-12-16에 제안 A와 Playwright for .NET 사용을 지시했다. [NuGet 버전 목록](https://api.nuget.org/v3-flatcontainer/microsoft.playwright/index.json)에는 1.56.1이 없고 1.56 계열에는 1.56.0만 있다. 목록의 다음 안정 버전은 1.57.0이다. Playwright JS [1.56.1](https://raw.githubusercontent.com/microsoft/playwright/v1.56.1/packages/playwright-core/browsers.json)의 Chromium revision은 1194이고 [1.57.0](https://raw.githubusercontent.com/microsoft/playwright/v1.57.0/packages/playwright-core/browsers.json)은 1200이다. 같은 브라우저 빌드인 상위 패치를 확인하지 못했으므로 F# 패키지 버전은 아직 고정하지 않았다. 상위 버전의 브라우저 차이를 숨기지 않는다. 패키지를 추가하기 전에 관측 방식과 버전을 확정한다.

참고 후보인 [.NET 1.56.0 NuGet 패키지](https://api.nuget.org/v3-flatcontainer/microsoft.playwright/1.56.0/microsoft.playwright.1.56.0.nupkg)의 `.playwright/package/browsers.json`도 Chromium revision 1194와 버전 141.0.7390.37을 명시한다. HTTP 범위 요청으로 패키지의 해당 파일을 확인했다. 이 버전은 요청한 1.56.1보다 낮으므로 상위 패치 대체 조건을 충족하지 않는다. 버전이 같아도 실제 브라우저 바이너리와 동작의 동등성은 별도로 확인한다.

[Microsoft.Playwright 1.56.0](https://www.nuget.org/packages/Microsoft.Playwright/1.56.0)의 라이선스는 MIT다. MIT의 저작권·라이선스 문구 유지 조건은 저장소의 Apache-2.0 또는 Caffeineware 배포와 양립할 수 있다. [기여 지침](../CONTRIBUTING.md)은 제3자 코드의 출처와 라이선스를 PR에 기록하도록 한다. 이 PR은 NuGet 패키지를 추가하지 않는다. 실제 패키지를 추가하는 PR은 패키지와 전이 의존성의 라이선스·고지 의무를 다시 확인한다.

계획 파일의 SHA-256은 계획 ID다. 기존 절차대로 공개 PR에 계획 blob을 올린다. 권한 있는 계정이 고정 댓글을 남긴다. F# 검증기는 댓글·blob·시각·작성자 권한을 확인한다. 현재 `offline-plan`은 고정 입력의 해시와 시각만 확인하므로 GitHub 인증을 대신하지 않는다.

## 기존 JS와의 비교 및 삭제 전제

- 순수 계획 규칙은 고정 입력에서 실제 보관 JS와 F#의 공통 필드 바이트를 비교한다.
- 파일·등록·공개 경로·실제 브라우저의 성공과 실패는 부작용과 종료 코드를 포함해 비교한다.
- 구분된 새 스키마, .NET 런타임과 검증한 파일 해시는 의도된 차이로 기록한다.
- 기존 JS 생성기와 실제 JS 차등 기준은 유지한다. 기존 계열 종료는 별도 승인한다.
- [삭제 전제 표](gh-164-js-retirement-proposal.md#삭제-전제-표)는 새 CLI·인증·원본 재현과 실제 소비자 전환이 검증되기 전에는 미충족이다.

## 미확정 항목

운영자는 제안 A를 선택했다. 단계 2 실행기의 상세 연결과 등록 인증의 공개 인터페이스는 구현·검증이 필요하다. NuGet에서 지정된 1.56.1 및 같은 Chromium 빌드의 상위 패치를 찾지 못해 실제 패키지 버전은 미결이다. 기존 JS 계획은 변경하지 않는다.
