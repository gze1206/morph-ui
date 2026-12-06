# 백엔드 호출 스모크 프로브

`mise exec -- dotnet run --project benchmarks/backend-probe/backend-probe.fsproj -c Release`로 내부 렌더 전송 시제품의 직접 호출과 인터페이스 호출에 같은 묶음을 주고 체크섬을 비교한다. 경과 틱과 현재 스레드 할당을 출력하며 계측 객체 비용을 포함한다. 이 프로브는 호출 경로와 계측 연결을 확인하는 뼈대다. 예열, 교대 순서, 원시 표본, 사전 등록과 실제 작업 부하가 없어 성능 비교나 채택 근거가 아니다. 값 타입 제네릭·net11 정적 추상 경로와 netstandard2.1 소비 호스트 비교는 구현 후 #51 측정 계획에 추가한다.
