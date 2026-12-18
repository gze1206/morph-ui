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
실험용 잠금 구현은 기존 파일을 Windows 공유 없는 핸들이나 Linux `flock`으로 연다. Windows 11 Pro 10.0.26300, NTFS, .NET 11.0.0에서 단일 보유자 경쟁과 보유자 강제 종료 후 재획득을 관찰했다. WSL Debian 13.5 커널 6.6.87.2의 tmpfs와 .NET SDK 11.0.100에서도 같은 경쟁과 강제 종료 후 재획득을 관찰했다. 강제 종료 직후 즉시 재획득은 한 차례 실패했고 제한된 시간 안의 재시도는 성공했다. 다른 파일 시스템, ACL, 파일 교체 방지, 전원 장애는 측정하지 않았다. 실험 API의 성공은 호스트 정책 검증이 아니며 실제 잠금 제공자와 앵커 저장소는 항상 거부한다. 초기화와 정식 실행에는 연결하지 않았다.

기존 Python 관찰의 원래 명령과 스크립트는 보존되지 않았다. 별도로 작성한 재현 스크립트 `tests/MeasurementHost.Tests/linux_publication_probe.py`를 Debian `/tmp`에서 다음 명령으로 실행하여 파일·디렉터리 fsync 성공, 충돌의 `EEXIST`, 목적지 부재 시 게시 성공, 100회 각각 승자와 패자 하나를 다시 관찰했다. 두 프로세스를 이벤트로 해제하지만 시스템 호출이 실제로 겹쳤는지는 확인하지 않는다.

```sh
python3 tests/MeasurementHost.Tests/linux_publication_probe.py
```

잠금 관찰을 재현하는 테스트는 다음과 같다. 원래 실행의 정확한 명령은 보존되지 않아 아래는 별도 재현 명령이다.

```sh
"$DOTNET_ROOT/dotnet" test tests/MeasurementHost.Tests --disable-build-servers --filter 'FullyQualifiedName~MeasurementHost.LockTests'
```

## 추가 실험

상태: **진행 중**. 아래 관찰은 정식 실행이나 호스트 허용의 근거가 아니다. 시간과 성능은 측정하지 않았다.

## 환경

- Windows 11 Pro 빌드 26300, C: NTFS, .NET SDK 11.0.100, Microsoft.NETCore.App 11.0.0.
- WSL 2 Debian GNU/Linux 13.5, 커널 6.6.87.2-microsoft-standard-WSL2, .NET SDK 11.0.100. Debian `/tmp`는 `findmnt -T /tmp -o TARGET,FSTYPE,SOURCE`에서 `tmpfs`로 표시됐다. Windows 측 경계와 Debian ext4는 이 실험에서 확인하지 않았다.

## 관찰

부트스트랩 시험은 한 프로세스의 두 스레드가 호출 직전 장벽에서 풀려 `FileMode.CreateNew`를 시도한다. Windows와 Debian에서 각각 두 번 실행했고 매번 한 호출만 성공했다. 실제 호출의 중첩은 확인하지 않았다. 프로세스 간 경쟁과 Linux `openat`·`flock` 사이의 종료는 이 결과에 포함되지 않는다.

Windows 가드 시험은 공유 없는 핸들에 삭제 권한을 요청하고 복제한 다음 원래 핸들에서 삭제를 요청했다. 요청은 성공했고 원래 핸들을 닫은 뒤 복제 핸들이 열려 있는 동안 같은 경로의 독점 재생성은 오류 5(`ERROR_ACCESS_DENIED`)로 실패했다. 이 오류는 접근 거부의 다른 원인도 포함하므로 오류 코드만으로 삭제 대기를 증명하지 않는다. 복제 핸들을 닫은 뒤 경로 부재와 재생성 성공을 확인했다. 이 시험은 일반 잠금, 파일 ID 및 각 경계의 강제 종료를 확인하지 않는다.

Debian에서 기존 장벽 시험을 한 번 실행했을 때 부모를 강제 종료한 뒤 자식은 살아 있었고 가짜 장벽은 새 시작을 거부했다. 이 시험은 Windows Job이나 Linux 세션·프로세스 그룹을 검증하지 않는다. 시험 빌드의 복사본은 ext4에 있었지만 시험의 임시 파일은 `/tmp`에 생성했다.

Windows에서 기존 `tests/gh-51-job-runner.test.mjs`를 저장소 전체 검증의 일부로 실행했다. 실행기 강제 종료 시험에서는 관측된 Job 프로세스가 종료됐고, 테스트 결과는 정리 상태를 `unverified`로 보고했다. 별도의 Job 밖 대조군이나 가짜 장벽과의 결합은 이 시험에 없다.

전체 검증은 Windows PowerShell에서 다음 스크립트를 `$env:TEMP/gh164-verify.ps1`에 저장하여 실행했다. `DOTNET_ROOT`는 SDK 11.0.100이 설치된 디렉터리이며 `mise exec -- dotnet --version`으로 버전을 확인했다.

```powershell
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
node tools/verify.mjs *> $env:TEMP/gh164-verify-final.log
exit $LASTEXITCODE
```

```powershell
mise exec -- pwsh -NoProfile -File $env:TEMP/gh164-verify.ps1
```

Windows 명령:

```powershell
mise exec -- dotnet test tests/MeasurementHost.Tests --disable-build-servers --filter 'FullyQualifiedName~bootstrap'
mise exec -- dotnet test tests/MeasurementHost.Tests --disable-build-servers --filter 'FullyQualifiedName~guard deletion'
```

Debian에서는 저장소의 `tools/MeasurementHost`, `tests/MeasurementHost.Tests`, `global.json`을 `/tmp`의 새 임시 디렉터리에 복사하고 그 디렉터리에서 다음 명령을 실행했다. `DOTNET_ROOT`는 SDK 11.0.100의 `dotnet` 실행 파일이 있는 디렉터리로 설정한다. Windows 가드 시험은 `Windows API experiment requires Windows`라는 이유로 건너뛰었다.

```sh
"$DOTNET_ROOT/dotnet" test tests/MeasurementHost.Tests --disable-build-servers --filter 'FullyQualifiedName~bootstrap|FullyQualifiedName~guard deletion' --logger 'console;verbosity=normal'
```

Debian의 홈 디렉터리에 같은 파일을 복사한 뒤 위에서 설명한 `DOTNET_ROOT`와 `PATH="$DOTNET_ROOT:$PATH"`를 설정하고 다음 명령도 실행했다.

```sh
"$DOTNET_ROOT/dotnet" test tests/MeasurementHost.Tests --disable-build-servers --filter 'FullyQualifiedName~parent death with a surviving child|FullyQualifiedName~bootstrap' --logger 'console;verbosity=normal'
```

## 미측정

- 별도 비관리자·비권한 계정의 ACL, 파일·상위 디렉터리 교체와 링크 공격, 열린 파일 ID 및 WSL의 Windows 측 접근 경계. 별도 계정 자격과 교체·식별자 fixture를 준비하지 않았다.
- Windows Job 포함 자손과 Job 밖 대조군을 함께 관찰하는 부모 종료 시험, Linux 세션과 프로세스 그룹의 대응 관찰. 해당 대조군 fixture를 구현하지 않았다.
- Windows 가드의 삭제 권한 거부, 일반 잠금과 식별자, 삭제 전후·핸들 닫기 전후·디렉터리 flush 전후의 강제 종료와 API 실패. 해당 권한 및 장애 주입 fixture를 구현하지 않았다.
- 별도 프로세스의 부트스트랩 경쟁, Linux `openat`과 `flock` 사이의 종료, 서비스 예약·펜스와 최초 상태 증명 경쟁. 프로세스 경쟁 fixture와 서비스 대역을 구현하지 않았다.
- 전원 장애 내구성. 현재 호스트의 전원을 차단하지 않았다. 격리 VM과 시험용 가상 디스크, 재부팅 후 관찰 절차가 필요하며 물리 저장 장치의 내구성은 별도 격리 장비가 필요하다.
- 독립 서비스와 관찰자의 내구성·롤백 방지, 인증 및 CAS 직렬성. 해당 서비스와 독립 장애 영역을 이 로컬 실험에서 갖추지 않았다.

미측정 항목의 검증과 결과 정리는 완료되지 않았다. 이 문서는 부분 관찰만 기록한다.
