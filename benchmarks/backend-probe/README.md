# 백엔드 호출 스모크 프로브

`mise exec -- dotnet run --project benchmarks/backend-probe/backend-probe.fsproj -c Release`로 내부 렌더 전송 시제품의 직접 호출과 인터페이스 호출에 같은 묶음을 주고 체크섬을 비교한다. 경과 틱과 현재 스레드 할당을 출력하며 계측 객체 비용을 포함한다. 이 프로브는 호출 경로와 계측 연결을 확인하는 뼈대다. 예열, 교대 순서, 원시 표본, 사전 등록과 실제 작업 부하가 없어 성능 비교나 채택 근거가 아니다. 값 타입 제네릭·net11 정적 추상 경로와 netstandard2.1 소비 호스트 비교는 구현 후 #51 측정 계획에 추가한다.

`node --test tests/gh-46-cross-target.test.mjs`는 동일한 백엔드 입력의 노드 조회·가시성·클릭·교체 후 핸들 거부를 .NET 11 호스트에서 `net11.0` 및 `netstandard2.1` 어셈블리로 비교한다. 이 검사는 동작 비교이며 성능 측정이 아니다.

`node --test tests/gh-46-services-cross-target.test.mjs`는 텍스트 정책, 리소스 해제, 버전 진단과 인메모리 산출물을 두 타깃 어셈블리에서 비교한다.
표준 타깃의 오류·취소·수명주기 사례는 `dotnet test tests/Morph.Backend.Standard.Tests`로 .NET 11 호스트에서 실행하며, 테스트가 실제 `netstandard2.1` 어셈블리를 불러왔는지도 확인한다.
