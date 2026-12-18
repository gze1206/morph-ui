# GH-164 플랫폼 실험 결과

2026-12-18에 `mise exec -- dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~PlatformExperiments' --disable-build-servers --logger 'console;verbosity=detailed'`를 실행했다. 테스트 디렉터리는 Windows 임시 디렉터리이며 C 드라이브는 NTFS다. C 드라이브는 NVMe 방식 Samsung SSD 970 EVO Plus 1TB에 있다. 장치 캐시 설정과 전원 보호 기능은 확인하지 않았다. OS는 Windows 11 Pro 10.0.26300 64비트, SDK는 11.0.100, 테스트 런타임은 .NET 11.0.0이다.

- `CreateFileW`로 쓰기 접근과 백업 의미 플래그를 지정하여 디렉터리를 열고 `FlushFileBuffers`를 호출한 결과 성공했다. 이 결과는 전원 장애 내구성을 입증하지 않는다.
- 기존 목적지가 있는 `MoveFileExW` 무교체 호출은 실패 코드 183을 반환했고 두 파일의 내용이 유지됐다. 같은 목적지를 대상으로 예약한 두 호출의 한 번의 시험에서 하나만 성공하고 나머지 원본이 남았다. 작업을 순서대로 예약했으므로 실제 호출이 겹쳤는지는 확인하지 못했다. 이 관찰은 경합 시 원자성을 증명하지 않는다.
- Windows 시험에서 Linux `renameat2`는 실행하지 않았다.
- VM 전원 차단, 저장 장치별 내구성, 파일 시스템별 잠금, 프로세스 격리, 환경 전달 및 입력 교체 경쟁은 미측정이다. 플랫폼 제안의 나머지 실험과 열린 결정은 후속 작업으로 남는다.

## WSL Debian 관측

2026-12-18에 WSL Debian 13.5, 커널 `6.6.87.2-microsoft-standard-WSL2`의 `/tmp` (`tmpfs`)에서 Python 3와 libc 호출을 사용했다. Windows 호스트는 위와 같으며 저장 장치 캐시 및 전원 보호는 확인하지 않았다.

- 임시 파일에 `fsync`를 호출하고 해당 디렉터리를 `O_DIRECTORY`로 열어 `fsync`를 호출했을 때 각각 성공했다.
- `renameat2(RENAME_NOREPLACE)`는 목적지가 이미 있을 때 `-1`, errno `17`을 반환하고 양쪽 파일 내용을 보존했다. 목적지가 없을 때는 `0`을 반환하고 파일을 게시했다.
- 두 프로세스를 이벤트로 동시에 풀어 같은 목적지에 게시하는 실험 100회에서 매번 성공 1건, errno `17` 1건과 원본 파일 1개 잔존을 관측했다. 이벤트 해제가 시스템 호출의 실제 중첩을 보장하지는 않는다.

이 관측은 해당 환경의 결과이며 전원 장애 내구성이나 다른 커널·파일 시스템의 보장을 입증하지 않는다. Linux `fsync` 실패 주입, 다른 파일 시스템 및 VM 전원 차단은 미측정이다.
실험용 잠금 구현은 기존 파일을 Windows 공유 없는 핸들이나 Linux `flock`으로 연다. Windows 11 Pro 10.0.26300, NTFS, .NET 11.0.0에서 단일 보유자 경쟁과 보유자 강제 종료 후 재획득을 관찰했다. Linux 잠금과 다른 파일 시스템, ACL, 파일 교체 방지, 전원 장애는 측정하지 않았다. 실험 API의 성공은 호스트 정책 검증이 아니며 실제 잠금 제공자와 앵커 저장소는 항상 거부한다. 초기화와 정식 실행에는 연결하지 않았다.
