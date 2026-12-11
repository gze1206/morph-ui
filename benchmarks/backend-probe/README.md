# 백엔드 호출 스모크 프로브

`mise exec -- dotnet run --project benchmarks/backend-probe/backend-probe.fsproj -c Release`로 내부 렌더 전송 시제품의 직접 호출과 인터페이스 호출에 같은 묶음을 주고 체크섬을 비교한다. 경과 틱과 현재 스레드 할당을 출력하며 계측 객체 비용을 포함한다. 이 프로브는 호출 경로와 계측 연결을 확인하는 뼈대다. 예열, 교대 순서, 원시 표본, 사전 등록과 실제 작업 부하가 없어 성능 비교나 채택 근거가 아니다. 값 타입 제네릭·net11 정적 추상 경로와 netstandard2.1 소비 호스트 비교는 구현 후 #51 측정 계획에 추가한다.

`node --test tests/gh-46-cross-target.test.mjs`는 동일한 백엔드 입력의 노드 조회·가시성·클릭·교체 후 핸들 거부를 .NET 11 호스트에서 `net11.0` 및 `netstandard2.1` 어셈블리로 비교한다. 이 검사는 동작 비교이며 성능 측정이 아니다.

`node --test tests/gh-46-services-cross-target.test.mjs`는 텍스트 정책, 리소스 해제, 버전 진단과 인메모리 산출물을 두 타깃 어셈블리에서 비교한다.
표준 타깃의 오류·취소·수명주기 사례는 `dotnet test tests/Morph.Backend.Standard.Tests`로 .NET 11 호스트에서 실행하며, 테스트가 실제 `netstandard2.1` 어셈블리를 불러왔는지도 확인한다.

## 컴파일 계측 연결 확인

`dotnet run --project benchmarks/backend-probe/backend-probe.fsproj -c Release -- --compiler-probe`는 inventory 24 생성의 정규화, 독립 layout, UIL 변환, 직렬화 및 전체 경로의 경과 틱과 현재 스레드 할당 바이트를 한 번씩 기록하고 결과를 공통 fixture와 비교한다. layout과 변환·전체 구간은 겹치므로 서로 빼지 않는다. 출력 크기는 UTF-8 바이트이며 계측 주파수·환경, 예열, 반복, 사전 등록과 에셋 변환·배포 번들 크기 계측은 아직 없다. 이 출력은 계측 연결 확인용이며 GH-51 AC-1의 완료나 성능 판정이 아니다.

단계별 첫 호출은 JIT 비용을 포함할 수 있고 `total`은 앞 단계 뒤에 실행되므로 구간 간 수치를 비교하지 않는다. 독립 layout 입력은 정규화 전 트리이며 UIL 변환 내부의 정규화된 입력과 다르다. 실행 명령은 저장소 루트를 기준으로 한다. `CoreTarget=netstandard2.1` 구성은 net11.0을 대상으로 빌드된 inventory 프로젝트를 전이 참조하며 실제로 로드한 Core 타깃은 교차 타깃 테스트로 확인한다.

## 컴파일 반복 수집

Release 빌드에서 `--compiler-measure inventory-100 1 2`를 지정하면 1회 예열 후 2회 표본을 출력한다. `inventory-24`도 선택할 수 있다. 각 표본은 단계별 경과 틱과 현재 스레드 할당 바이트, 전체 출력의 UTF-8 바이트 수와 SHA-256, fixture 바이트 일치 여부를 담는다. 틱 주파수는 `stopwatchFrequency`다. 입력 트리 생성과 출력 해시·fixture 비교는 계측 구간 밖이다. 수집은 같은 프로세스에서 정해진 순서로 실행되므로 JIT와 캐시 상태가 단계마다 다를 수 있으며 독립 layout 입력과 중첩 구간의 한계도 위와 같다. 외부 프로세스와 에셋 변환은 포함하지 않고 배포 번들 크기는 아직 수집하지 않는다.

이 명령은 등록·프로세스 교대·원시 파일 보관을 수행하지 않는다. 테스트의 짧은 호출은 기능 확인이며 본 측정이나 성능 판정이 아니다. 본 측정에는 사전 등록한 계획과 환경, 군 교대 및 원시 증거 연결이 필요하다.
