# GH-42 예비 경로 계측

2026-12-06 Windows x64, AMD Ryzen 7 3700X, .NET SDK 11.0.100 및 런타임 11.0.0, Debug 빌드에서 사용자 영역 mise SDK로 실행했다. 백그라운드에서 저장소 검증이 함께 실행되어 잡음이 크다. `dotnet build src/Morph.Core -f net11.0` 뒤 `dotnet fsi docs/benchmarks/gh-42/profile.fsx`로 재현한다. 200개 레이블 fixture, 항목당 예열 10회, 50회 묶음 10개다. 각 표본은 호출당 평균 시간(ms)과 현재 스레드 할당량(byte)이다. [원시 표본](profile.csv)은 한 번의 예비 실행 기록이다. 각 작업은 서로 겹치는 범위이며 CPU 프로파일러의 함수별 귀속 결과가 아니다.

| 경로 | 표본 중앙값 ms/호출 | 중앙값 byte/호출 |
| --- | ---: | ---: |
| 의미 IR 정규화와 UIL 변환을 포함한 document | 0.5189 | 445104 |
| 독립 layout resolve | 0.3762 | 302136 |
| UIL 직렬화 | 0.7565 | 130901 |
| JsonDocument 파싱 | 0.7805 | 1418 |
| ID 문자열 이스케이프 | 0.0756 | 15200 |

Core에는 JSON 파서가 없으므로 파싱 값은 범용 API의 참고 값이며 Core의 병목으로 해석하지 않는다. document와 layout은 작업 범위가 달라 값을 빼서 독립 비용을 추정하지 않는다. 이 결과는 후보 선정용 예비 측정이다. 대표 입력, Release 빌드, 엔진별 비교군, 블록 순서, 잡음 경계 및 최소 이득을 사전 확정한 본 측정이 아니므로 성능 개선이나 채택 근거로 쓰지 않는다.

직렬화 설정 재사용과 안전 문자 ID의 이스케이프 단축을 예비 비교했다. 같은 입력의 결과 문자열을 확인했으나 실행 순서가 고정됐고 백그라운드 부하가 있어 효과를 판정할 수 없다. 두 후보 모두 보류한다. 배치 계산의 임시 목록은 다음 후보로 남긴다. 각 후보의 net11 전용 구현과 netstandard2.1 대체 경로를 비교하기 전에 `docs/phase2-benchmark.md`에 따른 계획을 등록하고 적합성, 할당량, 원시 표본 및 판정을 남긴다. 현재 후보별 대조군과 엔진별 렌더링 측정이 없어 모두 보류하며 최적화 변경이나 성능 향상 주장은 없다.

이 작업에서는 사용자 영역의 mise dotnet-root에 이미 존재한 SDK 11.0.100을 mise의 dotnet 도구 경로로 사용했다. `dotnet --info`의 SDK 커밋은 `297acf930f`다. 기존 설치의 다운로드 출처는 확인하지 못했으며 새 SDK를 시스템에 설치하지 않았다. Node.js는 로컬의 기존 22 계열 실행 파일을 사용했다.

이후 Microsoft의 [dotnet-install 스크립트](https://dot.net/v1/dotnet-install.ps1)로 사용자 영역에 SDK 11.0.100을 별도 설치했다. 스크립트는 `https://builds.dotnet.microsoft.com/dotnet/Sdk/11.0.100/dotnet-sdk-11.0.100-win-x64.tar.gz`를 받았고, 해당 SDK의 커밋도 `297acf930f`다. 이 SDK로 두 타깃 빌드를 확인했다. 예비 계측은 앞서 기술한 기존 mise SDK로 실행했다.

별도로 받은 같은 SDK 아카이브의 SHA-512는 `9beef28998c50eaa011f4241ff71c8c450c76a8556eda084d1f9857de3d6b5d9b136144a3e1a98b9f9b3e1e2fe50b06fff4c2f3b41208780a800408859084591`이며 Microsoft의 [.NET 11 배포 메타데이터](https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json)의 SDK 11.0.100 win-x64 tar.gz 해시와 일치했다. 검증한 아카이브를 별도 사용자 디렉터리에 풀어 양 타깃 빌드를 확인했다. 앞서 예비 계측에 사용한 기존 mise SDK와 최초 설치 스크립트가 받은 파일은 이 해시 비교의 대상이 아니므로 해당 표본의 공급망 신뢰성은 확인되지 않았다.
