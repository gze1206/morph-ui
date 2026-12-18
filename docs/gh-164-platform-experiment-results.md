# GH-164 플랫폼 실험 결과

2026-12-18에 `mise exec -- dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~PlatformExperiments' --disable-build-servers --logger 'console;verbosity=detailed'`를 실행했다. 테스트 디렉터리는 Windows 임시 디렉터리이며 C 드라이브는 NTFS다. C 드라이브는 NVMe 방식 Samsung SSD 970 EVO Plus 1TB에 있다. 장치 캐시 설정과 전원 보호 기능은 확인하지 않았다. OS는 Windows 11 Pro 10.0.26300 64비트, SDK는 11.0.100, 테스트 런타임은 .NET 11.0.0이다.

- `CreateFileW`로 쓰기 접근과 백업 의미 플래그를 지정하여 디렉터리를 열고 `FlushFileBuffers`를 호출한 결과 성공했다. 이 결과는 전원 장애 내구성을 입증하지 않는다.
- 기존 목적지가 있는 `MoveFileExW` 무교체 호출은 실패 코드 183을 반환했고 두 파일의 내용이 유지됐다. 같은 목적지를 대상으로 예약한 두 호출의 한 번의 시험에서 하나만 성공하고 나머지 원본이 남았다. 작업을 순서대로 예약했으므로 실제 호출이 겹쳤는지는 확인하지 못했다. 이 관찰은 경합 시 원자성을 증명하지 않는다.
- Linux `renameat2` 시험은 Windows에서 실행할 수 없어 건너뛰었다. Linux 커널과 파일 시스템별 동작, `fsync`, 실패 주입 및 경쟁은 미측정이다.
- VM 전원 차단, 저장 장치별 내구성, 파일 시스템별 잠금, 프로세스 격리, 환경 전달 및 입력 교체 경쟁은 미측정이다. 플랫폼 제안의 나머지 실험과 열린 결정은 후속 작업으로 남는다.
