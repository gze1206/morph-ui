# GH-164 플랫폼 실험 결과

## Windows 프로세스 간 게시와 잠금 실험

2026-12-23에 Windows 11 Pro 빌드 26300 64비트, NTFS의 로컬 임시 디렉터리, .NET SDK 11.0.100과 런타임 11.0.0에서 실험을 두 번 단독 실행했다. CPU는 AMD Ryzen 7 3700X다. 저장 장치는 NVMe Samsung SSD 970 EVO Plus 1TB다. 장치 캐시와 전원 보호 설정은 확인하지 않았다. 실행은 Windows에서 `GH164_PUBLISH_LOCK_EXPERIMENT=1`을 설정한 뒤 `mise exec -- dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~PublishLockExperiment.publish' --logger 'console;verbosity=detailed'`로 시작한다. CI에서는 이 값을 설정해도 건너뛴다.

- 각 실행에서 서로 다른 두 프로세스가 같은 디렉터리에 1 MiB 원본을 완전히 쓰고 `Flush(true)`한 뒤, 같은 이름으로 `MoveFileExW`를 플래그 0으로 호출했다. 실행별 50회 모두 한 호출만 성공하고 다른 호출은 오류 183을 반환했으며 패자의 원본과 목적지 내용이 완전했다. 네이티브 호출 직전과 직후에 사용자 공간에서 잰 시각의 구간은 각각 50회 모두 겹쳤다. 이 구간의 겹침은 커널 안에서 두 호출이 동시에 실행됐음을 증명하지 않는다. 목적지 읽기는 첫 실행 640회, 정리 경로 수정 후 두 번째 실행 580회였고 완전한 두 원본 중 하나와 다른 내용은 각각 0회였다. 기존 두 실행은 게시 전 원본의 내용과 승자의 원본이 목적지 내용과 대응하는지 검증하지 않았다. 반복과 폴링은 가능한 모든 시점을 관찰하거나 원자성을 증명하지 않는다.
- 각 실행에서 별도 프로세스를 절반 쓰기 후 종료한 세 차례에는 각각 524288바이트 임시 파일만 관측했다. 게시 호출 전 종료이므로 게시 중 강제 종료의 결과는 측정하지 않았다.
- 각 실행의 파일과 디렉터리 쓰기 핸들에서 `FlushFileBuffers`는 성공했고, 읽기 전용 핸들에서는 오류 5로 실패했다. 각 호출은 한 번씩 관측했다. 호출 성공은 실제 전원 차단 뒤 데이터의 내구성을 증명하지 않는다.
- 각 실행의 다섯 회에서 보유 프로세스가 잠금을 잡은 동안 다른 프로세스와 관찰 프로세스는 획득에 실패했다. 보유자를 약 5초간 유휴 상태로 둔 동안에도 다른 프로세스의 20회 시도는 모두 실패했다. 보유자를 강제 종료하고 종료를 기다린 뒤 다른 프로세스는 첫 재시도에 획득했고, 기존 잠금 파일과 그 내용은 남았다. 이 관찰은 종료 시점부터 재획득까지의 지연이나 자손 종료를 측정하지 않는다.

이 실험의 Linux 실행은 Debian에서 .NET을 실행할 수 없어 수행하지 않았다. 기존 Debian 관측은 아래에 별도로 보존한다. VM 전원 차단, 저장 장치의 물리 내구성, 다른 파일 시스템과 네트워크 드라이브, ACL·파일 교체·경로 별칭, 게시 호출 중 크래시와 오류 주입은 이 실험에서 측정하지 않았다. 실험 결과는 호스트 허용이나 정식 실행의 근거가 아니다.

같은 호스트에서 고정 장치를 수정한 후 두 번 더 실행했다. 매 회 게시 전 두 원본의 바이트를 확인했다. 실행마다 50회 모두 승자 하나의 목적지가 해당 승자의 원본과 일치하고 패자의 원본이 남았다. 패자의 오류는 실행마다 50회 모두 183이었다. 사용자 공간의 호출 전후 시각 구간은 실행마다 50회 모두 겹쳤다. 성공한 목적지 읽기는 실행별 540회와 669회였고 부분 내용은 각각 0회였다. 쓰기 핸들의 파일과 디렉터리 flush 호출은 각각 성공했고 읽기 핸들의 호출은 각각 오류 5였다. 실행마다 절반 쓰기 뒤 종료한 세 회는 각각 524288바이트 임시 파일만 남았다. 실행마다 잠금 다섯 회는 각각 보유 중 경쟁 획득을 거부했고, 5초 유휴 대기와 보유자 종료 후 재획득 결과도 앞의 관측과 같았다. 이 추가 실행도 커널 호출의 동시성이나 전원 장애 내구성을 증명하지 않는다.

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

## Windows Job 부모 종료 관측

### 단위 4 재실행과 복제 관측

2026-12-24 UTC에 Windows 11 Pro 빌드 26300, .NET SDK 11.0.100과 런타임 11.0.0인 호스트에서 관측했다. 작업자는 `Win32_Process.Create`로 별도 PowerShell 실행기를 만들었다. 실행기의 `IsProcessInJob` 조회는 성공했고 결과는 `false`였다. 작업자는 실험 중 다른 작업을 시작하지 않았다. 백그라운드 프로세스 전체의 부하는 측정하지 않았다. 실험은 명시적 환경 변수가 없거나 CI이면 건너뛴다.

기존 부모 종료 실험은 `GH164_WINDOWS_JOB_EXPERIMENT=1`로 세 시나리오를 한 번씩 실행했다. 세 시나리오의 부모와 대조군은 어떤 Job에도 속하지 않았다. `KILL_ON_JOB_CLOSE`가 없을 때 Job의 세 프로세스는 5000 ms에 살아 있었다. 플래그가 있고 관찰자 핸들이 없을 때 세 프로세스의 종료 관측은 각각 0 ms였다. 관찰자가 핸들을 보유한 경우 세 프로세스는 5000 ms에 살아 있었다. 관찰자가 핸들을 닫은 뒤 `cmd`, `conhost`, `PING`의 종료 관측은 각각 2 ms, 3 ms, 3 ms였다. 대조군은 각 관측 창의 5000 ms에 살아 있었다. 가짜 장벽은 시나리오마다 새 시작 네 번을 거부했다. 시험은 각 시나리오에서 실험 전에는 없던 `PING`이 남지 않았음을 확인했다.

새 경계의 강제 종료와 이탈 실험은 `GH164_WINDOWS_JOB_BOUNDARY_EXPERIMENT=1`로 각각 한 번 실행했다. 명령은 `dotnet test tests/MeasurementHost.Tests --no-build --filter 'FullyQualifiedName~windows job boundary rejects breakaway|FullyQualifiedName~windows job boundary ends descendants when its owner is killed'`다. 테스트 프로세스도 어떤 Job에도 속하지 않는지 검사한다. 소유자 강제 종료 시험은 자식과 손자가 살아 있는 것을 확인했다. 시험은 소유자를 종료한 뒤 각 프로세스의 종료를 5000 ms 이내에 확인했다. 이탈 시험에서 자식의 `CREATE_BREAKAWAY_FROM_JOB` 요청은 오류 5로 거부됐다. `BREAKAWAY_OK`를 의도적으로 켠 별도 변이 시험에서는 이탈 생성이 성공했고 시험이 실패했다. 시험은 생성한 프로세스와 임시 디렉터리를 정리했다.

별도 복제 시험은 실행기의 Job 핸들 값을 시험용 파일로 같은 계정의 자식에게 전달했다. 자식은 `OpenProcess(PROCESS_DUP_HANDLE)`과 `DuplicateHandle`로 핸들을 복제했다. 시험 출력은 `Job handle duplication was allowed: DUPLICATED`였다. 자식은 복제 핸들을 닫았다. 시험은 자식과 임시 디렉터리를 정리했다. 시험은 `GH164_JOB_DUPLICATION_DECISION=1`일 때만 실행하며 복제 성공을 확인한다. 운영자는 2026-12-25에 복제 가능성을 위험으로 명시하는 방안을 선택했다. 이 결정은 프로세스 DACL이나 토큰을 바꾸지 않는다. 다른 계정, 토큰, 프로세스 DACL과 핸들 값을 자식에게 전달하지 않은 경우는 측정하지 않았다.

2026-12-19와 2026-12-20에 Windows 11 Pro 10.0.26300 64비트, SDK 11.0.100, 런타임 .NET 11.0.0에서 다음 명령을 PowerShell로 실행했다. 실행자는 같은 시간에 다른 무거운 작업을 돌리지 않았다고 기록했으며, 이는 측정값이 아니다. 실험은 `GH164_WINDOWS_JOB_EXPERIMENT=1`일 때만 실행되고, 변수가 없으면 건너뛴다. 따라서 CI와 기본 검증에서는 돌지 않는다.

```powershell
$env:GH164_WINDOWS_JOB_EXPERIMENT='1'
mise exec -- dotnet test tests/MeasurementHost.Tests --no-build --disable-build-servers --filter 'FullyQualifiedName~windows job parent death' --logger 'console;verbosity=detailed'
```

고정 장치는 다음과 같다. 테스트 프로세스(관찰자)가 부모 프로세스를 `dotnet exec <SDK>/FSharp/fsi.dll --exec <스크립트>`로 시작한다. 부모는 `PlatformProbe.RunJobParent`를 호출해 이름 있는 Job을 만들고, `PROC_THREAD_ATTRIBUTE_JOB_LIST`로 `cmd.exe /d /c PING.EXE -n 600 127.0.0.1`을 Job에 넣어 생성한다. 이어서 같은 `PING.EXE`를 Job 속성 없이 대조군으로 시작한다. 대조군은 부모의 직접 자식이고 Job 쪽 `PING`은 `cmd`의 자식, 즉 부모의 손자다. 따라서 대조군은 Job 소속만 통제하고 프로세스 트리의 깊이는 통제하지 않는다. 두 자식 모두 `CREATE_NO_WINDOW`로 만들고 핸들은 상속하지 않는다. 부모는 Job 핸들을 대기 끝까지 붙잡는다(`GC.KeepAlive`). 부모는 다음을 모두 확인한 뒤에만 준비 줄을 출력한다. 부모와 대조군이 어떤 Job에도 속하지 않아야 하고, 자식은 실험 Job에 있어야 하며, Job 안에서 손자 `PING`이 보여야 한다. 바깥 Job이 있으면 그 Job의 수명이 관측과 섞이므로 거부한다. 확인되지 않으면 만든 프로세스를 끝내고 실패한다. 관찰자는 보고된 부모 PID가 자기가 시작한 프로세스와 같은지 확인한다. 그다음 Job의 모든 프로세스와 대조군의 프로세스 핸들을 미리 연다. 부모를 종료하기 직전에 그 프로세스가 모두 살아 있는지 확인한 뒤, 부모를 `Process.Kill(false)`(`TerminateProcess`)로 종료한다. 부모의 종료를 확인한 시점부터 5000 ms 동안 각 프로세스의 종료를 기다린다. 대기는 차례로 하므로 뒤 프로세스의 시각에는 앞 대기 시간이 포함된다. 가짜 장벽에는 부모 시작 전에 `active`를 게시했고, 부모 종료 뒤 두 계획으로 새 시작을 두 번씩 시도했다.

최종 고정 장치로 2026-12-20에 세 번 실행했다. 세 번 모두 부모와 대조군은 어떤 Job에도 속하지 않았고(`IsProcessInJob` 결과 `false`), Job에는 `cmd`, `conhost`, `PING` 세 프로세스가 있었다. 부모를 종료하기 직전에는 관찰한 프로세스와 대조군이 모두 살아 있었다.

| 시나리오 | 부모 종료 뒤 5000 ms 안의 Job 프로세스 | 대조군 | 관찰자 Job 핸들을 닫은 뒤 |
| --- | --- | --- | --- |
| `KILL_ON_JOB_CLOSE` 없음, 관찰자 핸들 없음 | 세 번 모두 세 프로세스가 5000 ms에 살아 있었다 | 세 번 모두 5000 ms에 살아 있었다 | 해당 없음 |
| `KILL_ON_JOB_CLOSE`, 관찰자 핸들 없음 | 세 번 모두 첫 대기가 0 ms에 끝났고 세 프로세스가 0 ms에 종료로 관측됐다 | 세 번 모두 5000 ms에 살아 있었다 | 해당 없음 |
| `KILL_ON_JOB_CLOSE`, 관찰자가 부모 종료 전에 Job을 이름으로 열어 보유 | 세 번 모두 세 프로세스가 5000 ms에 살아 있었다 | 세 번 모두 5000 ms에 살아 있었다 | Job 프로세스 종료 시각(`cmd`, `conhost`, `PING`): 4·5·6 ms, 4·7·7 ms, 3·5·5 ms. 대조군은 세 번 모두 5000 ms에 살아 있었다 |

모든 시나리오에서 가짜 장벽은 새 시작 네 번을 모두 거부했다. 이는 장벽 대역의 동작이며 Windows의 보장이 아니다. 살아 있던 프로세스는 관찰자가 미리 연 핸들로 종료하고 종료를 확인했다. 시험은 정리 뒤 실험 전에 없던 `PING` 프로세스가 5초 안에 모두 사라졌는지도 이미지 이름으로 확인한다. 세 번 모두 통과했다. 이 확인은 같은 시간에 다른 곳에서 시작한 `PING`도 잔여로 본다. 관찰하지 않은 `cmd`와 `conhost`, 특히 대조군의 `conhost`는 시험이 확인하지 않는다.

앞서 2026-12-19에는 바깥 Job 거부와 종료 직전 생존 확인을 더하기 전의 고정 장치로 세 번 실행했다. 세 시나리오의 패턴은 위 표와 같았다. 관찰자 핸들을 닫은 뒤 종료 시각은 3·6·6 ms, 4·8·8 ms, 4·7·7 ms였다. 이 세 번은 부모와 대조군의 Job 소속을 출력만 했고(모두 `false`) 종료 직전 생존은 확인하지 않았다. 실행 뒤 남은 `PING`, `cmd`, `dotnet` 프로세스는 실행 전후의 이미지 이름별 프로세스 개수(`Get-Process`, `Get-CimInstance Win32_Process`)를 비교해 확인했고 늘어난 것은 없었다.

이 관측이 보여 주는 것은 이 호스트에서 생성 시 Job에 넣은 프로세스와 그 손자가 부모 강제 종료 자체로는 끝나지 않았다는 점이다. `KILL_ON_JOB_CLOSE`가 있으면 Job의 마지막 핸들이 닫힐 때 끝났다. 다른 프로세스가 Job 핸들을 보유하면 부모가 죽어도 그 핸들을 닫을 때까지 살아 있었다. Job 밖 대조군은 세 시나리오 모두에서 부모 종료와 Job 종료의 영향을 받지 않았다. 5000 ms 뒤의 생존, 0 ms 측정의 실제 지연과 반복 횟수 밖의 변동은 확인하지 않았다.

고정 장치를 고치기 전 두 번의 실행도 기록한다. 첫 실행은 부모를 `dotnet fsi --exec`로 시작하고 `dotnet` 프로세스를 종료했다. 이때 부모는 Job 안에 있었고 대조군도 어떤 Job에 속했다. `KILL_ON_JOB_CLOSE`가 없는 시나리오를 포함한 모든 시나리오에서 Job 프로세스와 대조군이 0~4 ms 안에 종료됐다. `dotnet fsi`는 스크립트를 별도 자식 프로세스에서 실행하므로 종료한 프로세스가 실험 부모가 아니었다. 이 Job을 누가 만들었는지는 확인하지 않았다. 이후 부모는 `fsi.dll`을 직접 실행하고 자기 PID를 보고한다. 두 번째 실행은 Job 프로세스 두 개가 보이면 준비를 출력했다. 그 두 개는 `cmd`와 `conhost`였고 손자 `PING`은 관찰 목록에 없었다. 실행 뒤 부모가 없는 `PING` 하나가 남아 수동으로 강제 종료했다. 이후 부모는 이미지 이름으로 손자를 확인하며, 고정 장치 검증은 자손의 Job 소속을 직접 받는다. 이 두 실행의 값은 위 표에 넣지 않았다.

이 실험은 Job 보조기, 실행기 조율, 수집 어댑터에 연결하지 않았다. 기본 격리 경계는 계속 모든 시작을 거부한다.

### Job 핸들 수명과 `KILL_ON_JOB_CLOSE`의 선택지

이 측정은 다음 조건에서만 성립한다. 부모를 `TerminateProcess`로 죽였고, 시나리오에 따라 부모만 또는 부모와 관찰자만 Job 핸들을 보유했고, 자식에 상속되거나 복제된 Job 핸들이 없었다. 실행기에 연결할 방식은 다음 셋이다.

| 선택지 | 측정이 뒷받침하는 범위 | 측정하지 않은 위험 |
| --- | --- | --- |
| 1. 실행기만 Job 핸들을 보유하고 `KILL_ON_JOB_CLOSE`를 켠다 | 유일한 보유자인 부모가 `TerminateProcess`로 죽으면 Job 프로세스가 끝났다. 다른 보유자가 있으면 그 핸들을 닫을 때까지 끝나지 않았다 | 충돌·로그오프·전원 같은 다른 종료, 핸들 상속·복제, 실제 workload. 다른 프로세스에 핸들이 넘어가면 종료가 미뤄진다 |
| 2. `KILL_ON_JOB_CLOSE`를 끄고 부모 종료 뒤 자손을 따로 정리한다 | 플래그가 없으면 부모가 죽은 뒤 5000 ms 동안 Job 프로세스가 살아 있었다 | 남은 자손을 찾아 끝내는 절차와 그 확인 방법. 5000 ms 뒤의 상태 |
| 3. 별도 감시 프로세스가 Job 핸들을 보유한다 | 보유자가 핸들을 닫으면 Job 프로세스가 3~8 ms 안에 끝났다 | 감시 프로세스 자신이 죽는 경우, 감시자와 실행기가 함께 죽는 경우, 감시자의 신뢰 경계 |

운영자는 [결정 13](gh-164-anchor-trust-contract.md#운영자-결정-2026-12-24)으로 1번을 선택했다. 정리 장벽의 `active`는 정리 확인 전까지 남는다. Windows Job 경계는 `RunnerOnlyKillOnClose`를 밝힌다. 실행기는 자식의 범위를 종료한 뒤 핸들을 한 번 놓는다(`tools/MeasurementHost/CollectionAdapter.fs`, `FormalAttempt.fs`). 정리 미확인 군의 핸들도 그 군이 끝날 때 놓는다. 운영자는 조사까지 핸들을 보유하는 안을 고르지 않았다. 실제 Windows Job 경계는 별도로 구현했다. 정식 실행기는 실제 경계를 사용하지 않는다.

## 실행 저장소 게시 중 종료

2026-12-24에 Windows 10.0.26300.0, NTFS 임시 디렉터리, .NET SDK 11.0.100 및 런타임 11.0.0인 한 호스트에서 `GH164_FILE_STORE_CRASH_EXPERIMENT=1`로 `dotnet test tests/MeasurementHost.Tests --filter "FullyQualifiedName~publisher termination preserves complete visible file and fences restart"`를 실행했다. CI에서는 실행하지 않는다. 각 지점마다 별도 F# 프로세스가 동기화 신호를 낸 뒤 부모가 종료하고 프로세스 종료를 확인했다. 최종 실행에서 지점별 한 번씩 관찰했다.

- 임시 파일 flush 뒤 이동 직전: 목적지 없음, 의도 파일과 임시 파일이 남음, 새 저장소가 진행을 거부함.
- 무교체 이동 뒤 목적지 디렉터리 flush 직전: 목적지 바이트가 입력 세 바이트와 일치, 의도 파일이 남음, 새 저장소가 진행을 거부함.

이 실험은 강제 종료의 두 시점만 확인한다. 전원 차단, 파일 시스템과 OS의 다른 조합, 의도 파일 삭제·응답 유실의 모든 경계, 별도 비관리자 계정의 경로 교체와 승인된 복구 절차는 측정하지 않았다. 디스크 부족과 접근 거부는 실제 디스크 소진이나 권한 변경이 아니라 쓰기·flush에서 예외를 주입한 시험이다.

## 미측정

- 별도 비관리자·비권한 계정의 ACL, 파일·상위 디렉터리 교체와 링크 공격, 열린 파일 ID 및 WSL의 Windows 측 접근 경계. 별도 계정 자격과 교체·식별자 fixture를 준비하지 않았다.
- Linux 세션과 프로세스 그룹에서 부모 종료를 관찰하는 시험. 해당 대조군 fixture를 구현하지 않았다.
- Windows Job의 나머지 조건. 다른 OS 빌드, 부모가 다른 프로세스의 Job 안에 있는 경우, breakaway 허용(`JOB_OBJECT_LIMIT_BREAKAWAY_OK`, `JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK`)과 `CREATE_BREAKAWAY_FROM_JOB`, 자식에 상속되거나 복제된 Job 핸들, 시작 뒤 할당(`AssignProcessToJobObject`) 경쟁, 강제 종료 외의 부모 종료(충돌, 로그오프, 전원), 5000 ms 뒤의 생존, 실제 node·브라우저 workload, `Gh51JobRunner` 자체. 이 조건들의 고정 장치를 구현하지 않았다.
- Windows 가드의 삭제 권한 거부, 일반 잠금과 식별자, 삭제 전후·핸들 닫기 전후·디렉터리 flush 전후의 강제 종료와 API 실패. 해당 권한 및 장애 주입 fixture를 구현하지 않았다.
- 별도 프로세스의 부트스트랩 경쟁, Linux `openat`과 `flock` 사이의 종료, 서비스 예약·펜스와 최초 상태 증명 경쟁. 프로세스 경쟁 fixture와 서비스 대역을 구현하지 않았다.
- 전원 장애 내구성. 현재 호스트의 전원을 차단하지 않았다. 격리 VM과 시험용 가상 디스크, 재부팅 후 관찰 절차가 필요하며 물리 저장 장치의 내구성은 별도 격리 장비가 필요하다.
- 독립 서비스와 관찰자의 내구성·롤백 방지, 인증 및 CAS 직렬성. 해당 서비스와 독립 장애 영역을 이 로컬 실험에서 갖추지 않았다.
- 단위 11 완료 경로의 별도 프로세스 강제 종료. 수신 확인 저장, 저장 증명, 완료 항목 기록과 응답 전후의 종료 주입 fixture를 구현하지 않았다. 응답 유실, 증명 변조와 로컬 저장 실패는 같은 프로세스 안의 대역 주입 시험으로만 확인했으며 플랫폼 관측이 아니다.

미측정 항목의 검증과 결과 정리는 완료되지 않았다. 이 문서는 부분 관찰만 기록한다.

## 수집기 요청 관측 (단위 5)

2026-12-25에 Windows 11 Pro 빌드 26300, C: NTFS에서 Node 22.14.0, Playwright Core 1.56.1과 Chromium headless shell 141.0.7390.37을 사용했다. 소스는 `65fb627`이며 각 자식은 소스가 깨끗하다고 보고했다. 수집기와 브라우저를 순차 실행했으며 다른 측정 작업은 시작하지 않았다. 호스트의 다른 프로세스는 확인하지 않았고 정식 실행기는 실행하지 않았다. 각 workload(`wrappers`, `hud`, `inventory-24`, `inventory-100`), 세 군(`pass-off`, `pass-on`, `manual-optimized`), warmup 0과 1의 조합을 한 번씩 실행해 총 24회 관측했다. 예비 실행으로 `wrappers/pass-off/0`을 한 번 더 실행했다.

[계측 코드, 비교 목록, URL별 상태와 재실행 절차](gh-164-collector-observation.md)를 별도로 보존한다. 원본 사례별 요청 로그는 보존하지 않았다.

명령은 `node --require <임시 trace.cjs> runtimes/threejs/gh51-browser-runner.mjs <browser> <playwright-core/index.mjs> - <group> <workload> <warmup>`이다. 임시 preload는 `node:http`의 `createServer`를 감싸 응답 종료 시 URL과 상태를 기록하고 `syncBuiltinESMExports`를 호출했다. Playwright는 저장소의 `tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz`를 임시 디렉터리에 풀어 사용했다. 이 계측은 파일 요청 관측용이며 성능 비교가 아니다.

| workload | cold 요청 수(군 순서) | warm 요청 수(군 순서) | 고정 목록과의 차이 |
| --- | --- | --- | --- |
| `wrappers` | 11, 11, 11 | 13, 13, 13 | 파일 요청은 명시 목록 안이다. |
| `hud` | 16, 16, 16 | 24, 24, 20 | 파일 요청은 명시 목록 안이다. |
| `inventory-24` | 12, 12, 12 | 15, 15, 14 | 파일 요청은 명시 목록 안이다. |
| `inventory-100` | 12, 12, 12 | 16, 16, 15 | `/runtimes/uil-fixture-missing.png`가 목록 밖이며 404다. |

요청 수는 루트 `/`를 포함하고 중복 요청을 센다. 24회 모두 종료 코드 0과 JSON stdout을 받았으며, warmup 출력은 입력과 같고 warmup 1의 trace 길이는 1이었다. 이 관측은 HTTP 서버에 도달한 요청과 응답만 포함한다. 요청 수만으로 브라우저 캐시의 정확한 상태나 캐시 적중을 판정할 수 없다. Node와 Playwright의 전이 파일, 다른 warmup 횟수와 실행 경로, 일시 교체, 다른 호스트와 파일 시스템은 측정하지 않았다(수집기 Node 프로세스의 읽기 중 사전 적재 스크립트가 관측하는 범위는 뒤에 측정했다, [수집기 Node 프로세스의 읽기](#수집기-node-프로세스의-읽기-남은-일-12)). 입력 목록의 완전성과 실행 기간 불변성을 입증하지 못했으므로 수집기 연결과 정식 실행은 계속 거부한다.

실험 임시 디렉터리는 실행 환경의 자동 승인 검토가 삭제를 거부한 뒤 운영자가 정리했다. 앞선 테스트의 임시 Git 디렉터리와 경로 기록 파일은 2026-12-25에 더 이상 존재하지 않음을 확인했다. 이 관측은 정식 실행 증거나 호스트 자격이 아니다.

## 앵커 서비스 강제 종료 실험

2026-12-25에 Windows 11 Pro 빌드 26300 64비트, C: NTFS 임시 디렉터리, NVMe Samsung SSD 970 EVO Plus 1TB, AMD Ryzen 7 3700X, .NET SDK 11.0.100과 런타임 11.0.0에서 단독 실행했다. 서비스 코어는 `3922f9c`, 파일 사본은 `a02e939`, 실험 고정 장치는 `7b7f005`의 내용이다. 다음 명령은 환경 변수가 명시되고 CI가 아닐 때만 실행하며, 평소 검증에서는 건너뛴다.

```powershell
$env:GH164_ANCHOR_CRASH_EXPERIMENT = '1'
mise exec -- dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~anchor service process termination preserves the log boundary' --logger 'console;verbosity=detailed' --nologo
Remove-Item Env:GH164_ANCHOR_CRASH_EXPERIMENT
```

이 실험은 F# Interactive 별도 프로세스에서 `DecisionService`와 실제 `FilePublication.Publish` 파일 사본을 사용한다. 결정 로그는 같은 호스트의 파일 대역이며, 시험용 P-256 키를 매 시나리오 생성한다. 대역은 세대 항목과 정규 결정 바이트·시험 서명을 새 파일에 쓰고 파일을 flush한 뒤 머리 파일을 갱신한다. 로그 기록의 디렉터리 flush, 외부 관찰자와 보존 잠금은 시험하지 않았다. 종료 뒤 부모는 로그의 세대 파일과 해당할 경우 결정 기록·서명을 확인하고 별도 프로세스에서 재시작한다.

강화된 고정 장치의 성공 실행 한 번에서 각 지점을 한 번씩, 총 일곱 프로세스를 강제 종료하고 일곱 번 재시작했다. 계산 전과 로그 기록 전에는 각각 초기 앵커에서 CAS를 재개했다. 로그 기록 후와 로컬 사본 반영 전에는 각각 로그 대역이 펜스를 기록했고 재시작 서비스는 CAS를 보내지 않았다. 로컬 사본 반영 후, 응답 전과 응답 후에는 각각 반영된 앵커에서 CAS를 재개했다. 응답은 시험 프로세스 간 표준 출력이며 실제 네트워크 전달이나 실행기의 완료 확인이 아니다. 각 자식의 종료를 확인했고 실행 뒤 생성한 임시 디렉터리와 시험 키 파일, 남은 실험 프로세스는 없었다.

같은 날 로그 머리만 보존하던 초기 고정 장치로도 일곱 지점을 두 번 실행해 같은 분류를 관측했으나, 그 두 실행은 결정 바이트의 로그 보존을 검증하지 않았다. 기록 보존 검사를 추가한 첫 시도는 계산 전 종료 뒤 세대 로그 파일이 없어 실패했으며 임시 파일과 자식 프로세스는 정리됐다. 파일 대역이 기록을 보존하도록 고친 뒤 위 일곱 지점이 통과했다. 키 식별자 비교 수정 `761d76a`를 적용한 뒤 같은 Windows 빌드와 C: NTFS NVMe에서 강제 종료 일곱 지점을 한 번씩 단독 재실행했다. 초기 상태 재개 두 지점, 펜스 두 지점, 반영된 상태 재개 세 지점이 앞과 같았고 임시 디렉터리와 자식 프로세스가 남지 않았다. 기록 누락과 펜스 누락 변이 세 개는 각각 시험 실패로 검출했다. 다른 운영체제·파일 시스템, 제공자와 배포 서비스, 동시에 실행하는 서비스, 임의 시점의 종료, 파일 시스템 호출 도중 종료, 전원 차단과 장치 캐시의 내구성, 로그 대역의 디렉터리 flush, 관찰자 서명자와 객체 저장소 서버 시각의 차이, 실제 네트워크 응답 유실 및 완료 증거는 측정하지 않았다. 이 결과는 호스트 자격이나 정식 실행 승인 근거가 아니다.

### 관찰자 저장소 대역의 범위

단위 8에서 사용하는 제공자와 계정은 지정되지 않았다. 조건부 생성 경쟁, 보존 잠금에 따른 삭제·덮어쓰기 거부와 서버 시각은 미측정이다. 로컬 디렉터리 대역과 결정 재생 시험은 제공자 실험이 아니며 제공자의 일관성이나 내구성을 증명하지 않는다.

## 서비스와 관찰자 로컬 결합의 강제 종료 (단위 9)

2026-12-25 Windows 빌드 26300, C: NTFS 고정 볼륨, .NET SDK 11.0.100·런타임 11.0.0에서 다음 명령을 단독으로 두 번 실행했고, 이력 단언을 강화한 뒤 같은 명령을 한 번 더 실행했다. 각 실행은 시험용 P-256 키와 로컬 디렉터리 대역을 새로 만들고 각 종료 지점을 한 번씩 시험했다.

```powershell
$env:GH164_COUPLED_CRASH_EXPERIMENT='1'
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~coupled service and observer survive injected termination' --disable-build-servers --no-restore --logger 'console;verbosity=detailed'
```

세 실행 모두 로그 기록 전 종료는 재시작 뒤 결정 한 건, 로그 기록 후와 로컬 사본 기록 전 종료는 각각 펜스와 기존 결정 한 건을 관측했다. 로컬 사본 기록 뒤에는 첫 서비스와 재시작한 둘째 서비스를 차례로 강제 종료하고 셋째 서비스가 이어 실행했으며 서명된 연속 이력에서 서로 다른 작업의 `applied` 세 건을 확인했다. 실행당 강제 종료는 다섯 번이며 각 자식의 종료를 확인하고 임시 디렉터리를 삭제했다. 세 실행 모두 시험은 통과했고 종료 뒤 해당 접두사의 임시 디렉터리와 자식 프로세스는 남지 않았다. 마지막 실행은 각 최종 이력의 작업 ID를 순서대로 검사했다. 로그 기록 전은 `op2`, 로그 기록 후와 사본 기록 전은 각각 `op1`, 사본 기록 후는 `op1`, `op2`, `op3`였다. 사본 기록 뒤 세 건 이력에서 두 번째 `op2`를 누락하는 변이는 이 단언에 거부됐다.

이 관측은 같은 호스트의 로컬 대역과 시험 키에 한정한다. 다른 운영체제·파일 시스템·저장 장치, 홈 서버와 외부 객체 저장소, 제공자 서버 시각과 관찰자 시계의 차이, 실제 인증·키 신뢰, 정전과 전원 장애 내구성은 측정하지 않았다. 서비스 두 개를 동시에 별도 프로세스로 실행하는 경쟁도 이 종료 주입에서는 측정하지 않았다.

## 컴퓨터 인증서 키 생성 권한 관측

2026-12-25에 Windows 11 Pro 빌드 26300, PowerShell 7.7.1과 .NET 런타임 11.0.1에서 단독 실행했다. 현재 프로세스의 관리자 그룹은 거부 전용이었다. 시험은 임의 이름의 P-256 컴퓨터 키를 내보내기 불가 정책으로 생성한 뒤 컴퓨터 `My` 인증서 저장소에 넣고 개인 키 내보내기와 정리를 확인하도록 구성했다. 실제 키와 비밀은 사용하지 않았다.

네 번의 실행에서 키 생성은 모두 `CryptographicException`의 액세스 거부로 실패했다. 각 실행의 키 존재 조회는 `False`였다. 마지막 두 실행은 실패를 종료 코드 1로 보고했다. 인증서를 만들거나 저장소에 추가하는 단계에는 도달하지 않았다. 마지막 실행과 같은 진입 명령은 `$env:GH164_CERTIFICATE_EXPERIMENT='1'; pwsh -NoProfile -File tests/MeasurementHost.Tests/anchor-certificate-experiment.ps1`이다. 스크립트는 Windows가 아니거나 CI이거나 환경 변수가 없으면 시작을 거부한다. 관측 후 스크립트의 예외 처리 정리 경로를 보강했으며 보강한 성공 경로는 실행하지 않았다.

컴퓨터 인증서 저장소의 성공 경로, 개인 키 내보내기 거부, 키 ACL 설정, 별도 비관리자 계정의 키 사용 거부와 성공 경로의 정리는 측정하지 않았다. 권한 상승과 계정 생성은 하지 않았다. 이 관측은 호스트 자격 증거가 아니다.

## 부트스트랩 가드 경쟁과 삭제 경계의 강제 종료 (단위 14)

2026-12-26 Windows 11 Pro 빌드 26300, 사용자 임시 디렉터리(NTFS), .NET SDK 11.0.100에서 다음 명령을 단독으로 한 번 실행했다. 자식 프로세스는 F# 스크립트로 `BootstrapGuard.Guard.Create`와 `Remove`를 부른다. 시험은 Windows가 아니거나 CI이거나 환경 변수가 없으면 건너뛴다.

```powershell
$env:GH164_BOOTSTRAP_EXPERIMENT='1'
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~bootstrap guard separate process' --logger 'console;verbosity=detailed'
```

- 생성 경쟁: 두 자식 프로세스가 준비를 알린 뒤 같은 신호 파일을 보고 같은 관리 디렉터리에 가드를 만들었다. 10회 모두 한 프로세스는 생성(`CREATED`), 다른 프로세스는 거부(`REFUSED`)였다.
- 핸들을 쥔 상태의 강제 종료: 종료 전 가드 파일이 있었고, 종료 뒤에도 남았으며, 새 가드 생성은 거부됐다.
- 삭제 표시 뒤의 강제 종료: 자식의 `Remove`는 삭제 표시 뒤 멈추도록 주입해 불확실(`Uncertain`)을 돌려줬다. 종료 전에는 경로 조회에서 파일이 보였고, 종료로 핸들이 닫힌 뒤에는 파일이 없었으며, 새 가드 생성이 성공했다.

시험은 44초에 통과했고 임시 디렉터리를 삭제했다. 삭제 표시 뒤 종료하면 가드는 사라진다. 그래서 자동 초기화는 가드가 아니라 신뢰 사슬의 소비 기록으로 이전 시도를 알아보고, 소비가 있으면 가드 유무와 관계없이 복원을 요구한다. 이 동작은 단위 시험(`partial initialization requires restore after restart`)이 같은 프로세스 안에서 확인한다.

닫기 뒤 확인 전의 종료, 다른 운영체제·파일 시스템, 네트워크 드라이브, 전원 차단과 장치 캐시의 내구성, 설치 관리자에서 실행기로의 핸들 상속과 프로세스 간 전달, 별도 비관리자 계정에서의 생성·삭제 거부는 측정하지 않았다. 권한 상승과 계정 생성은 하지 않았다. 이 결과는 호스트 자격이나 정식 실행 승인 근거가 아니다.

## 호스트 자격 명령 (단위 15)

2026-12-27 Windows 11 Pro 빌드 26300, 사용자 임시 디렉터리(NTFS), .NET SDK 11.0.100, 런타임 .NET 11.0.0 win-x64에서 다음 명령을 단독으로 한 번 실행했다. 관리 디렉터리는 새로 만든 빈 임시 디렉터리다. 서비스와 관찰자 버전은 배포가 없어 기본값 `not-deployed`다.

```powershell
$env:GH164_HOST_QUALIFICATION='1'
pwsh -NoProfile -File tests/MeasurementHost.Tests/host-qualification.ps1 -ManagementDirectory <빈 임시 디렉터리> -Output <새 출력 디렉터리>
```

이 실행은 기록을 원본 커밋·빌드·시험 실행 ID에 묶기 전(검수 반영 전)의 명령으로 했으므로 기록에 그 세 값이 없다. 지금 명령으로 만든 기록만 서명할 수 있다. 명령은 4분 57초 걸렸다. 각 실행의 TRX 결과는 다음과 같다. "건너뜀"은 콘솔 요약의 값이며 환경 변수로 켜는 다른 실험이다.

| 증거 이름 | 시험 | 결과 |
| --- | --- | --- |
| `lock-race-reacquire`, `publication-race-flush` | `publish flush and lock between processes` (`GH164_PUBLISH_LOCK_EXPERIMENT=1`) | 1개 통과, 57초 |
| `publication-kill-injection` | `publisher termination preserves complete visible file` (`GH164_FILE_STORE_CRASH_EXPERIMENT=1`) | 1개 통과, 4초 |
| `isolation-job-parent-exit` | `WindowsJobParentDeathExperiment` 세 시나리오 (`GH164_WINDOWS_JOB_EXPERIMENT=1`) | 3개 통과, 25초 |
| `isolation-inheritable-breakaway` | 상속 가능 Job 핸들 거부와 breakaway 거부 (`GH164_WINDOWS_JOB_BOUNDARY_EXPERIMENT=1`) | 2개 통과, 982 ms |
| `unit-1-pass` | `FilePublicationTests` | 17개 통과, 1개 건너뜀 |
| `unit-3-pass` | `FileRootRegistryTests` | 30개 통과, 1개 건너뜀 |
| `unit-4-pass` | `WindowsJobBoundaryTests` | 15개 통과, 3개 건너뜀 |
| `unit-5-pass` | `CollectionAdapterTests`, `FixedInputChecksTests` | 18개 통과 |
| `unit-7-pass` | `AnchorServiceTests`, `FileAnchorCopyTests` | 43개 통과 |
| `unit-8-pass` | `ObserverDirectoryTests`, `ObserverGateTests`, `ObserverReplayTests`, `ObserverSignerTests` | 87개 통과 |
| `unit-9-pass` | `ObserverSignerTests` | 79개 통과 |
| `unit-10-pass` | `AnchorAuthenticationTests`, `AuthenticatedAnchorRequestTests`, `HostTransportTests`, `SignerTransportTests` | 65개 통과 |
| `unit-11-pass` | `AnchorRecordTests`, `AnchorServiceTests`, `FileAnchorCopyTests`, `ObserverSignerTests` | 157개 통과 |

명령은 다음 일곱 증거를 만들지 않았다: `lock-management-path-acl`(관리 디렉터리 ACL의 승인된 정책이 없음), `lock-nonadmin-path-replacement`(별도 비관리자 계정이 필요하며 만들지 않음), `anchor-deployed-units-7-11`, `anchor-service-crash-durability`(배포된 앵커 서비스와 관찰자 서명자가 없음), `anchor-nonadmin-key-refusal`(배포된 서비스와 비관리자 계정이 없음), `anchor-provider-consistency`(로그 제공자를 고르지 않음), `collector-workloads`(단위 5가 네 workload의 전이 입력 완전성을 입증하지 않음).

출력한 서명 전 기록을 실행 중 만든 시험 키로 `host-evidence-sign`에 넣었더니 14개 증거 항목에서 `isolation`, `publication` 두 플래그만 참이었다. `lock`, `anchor`, `collector`는 거짓이므로 이 기록으로는 정식 잠금이 열리지 않는다. 시험 키는 서명 뒤 지웠고 기록을 신뢰 사슬에 쓰지 않았다. 관측한 볼륨, 저장 장치, 관리 경로와 ACL 값은 이 문서에 적지 않는다.

이 결과는 이 호스트의 한 번 실행이다. 명령은 시험의 통과 여부만 기록한다. 앞 절의 Job 종료 관측 시각이나 경쟁별 승자 수 같은 세부 관측은 이번 실행에서 따로 남기지 않았다. 전원 차단, 다른 운영체제와 파일 시스템, 비관리자 계정의 경로 교체 저항, 배포된 서비스에서의 시험은 측정하지 않았다. 권한 상승과 계정 생성은 하지 않았다. 이 결과는 호스트 자격이나 정식 실행 승인 근거가 아니다.

## 관리 디렉터리 가드의 이름 변경 거부 (단위 16)

2026-12-27 Windows 11 Pro 빌드 26300, 사용자 임시 디렉터리(NTFS), .NET SDK 11.0.100에서 단위 16의 `ManagementGuard`가 관리 디렉터리 핸들을 쥔 동안 같은 프로세스의 `Directory.Move`로 그 디렉터리의 이름을 바꿔 보았다. 환경 변수 없이 기본 시험 묶음에서 실행하는 시험이며 Windows가 아니면 아무것도 확인하지 않는다.

```powershell
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~ProtectedAnchorBoundaryFormalTests'
```

- 가드 핸들(목록 권한과 속성 읽기, 읽기·쓰기 공유, 삭제 공유 없음)만 쥔 상태: 이름 변경이 예외로 거부됐고 디렉터리가 그대로 남았다. 핸들을 닫은 뒤에는 이름 변경과 되돌리기가 성공했다.
- 경계 실행 중(가드 핸들과 그 안의 `formal.lock` 정식 잠금 핸들을 함께 쥔 상태): 이름 변경이 거부됐다.
- 변이로 확인한 대조: 가드 핸들이 삭제 공유를 허용하거나(`protected-boundary-guard-share`), 목록 권한 없이 속성 읽기만 요청하면(`protected-boundary-guard-list`) 가드만 쥔 상태의 이름 변경이 성공해 시험이 실패했다. 삭제 공유 변이를 손으로 적용한 실행에서는 경계 실행 중의 이름 변경이 여전히 거부됐다. 디렉터리 안에 열린 잠금 파일 핸들이 이름 변경을 막은 것으로 보이지만 원인은 확인하지 않았다. 목록 권한 변이에서 경계 실행 중의 이름 변경은 따로 보지 않았다.

각 관측은 한 번 실행이다. 상위 디렉터리의 이름 변경, 다른 계정·관리자 권한의 이름 변경, 다른 파일 시스템과 네트워크 드라이브, 다른 운영체제는 측정하지 않았다. 이 결과는 호스트 자격 증거가 아니다.

## 첫 정식 실행 시험 (단위 18, 시험 키, 정식 측정 아님)

계약 순서 계획 18행의 시험이다. 신뢰 뿌리가 시험 키이므로 정식 측정이 아니다. 2026-12-27 Windows 11 Pro 빌드 26300(`Microsoft Windows NT 10.0.26300.0`), 사용자 임시 디렉터리(NTFS), .NET SDK 11.0.100(런타임 11.0.0), Node 22.14.0, Playwright Core 1.56.1(`tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz`를 임시 디렉터리에 푼 것), Chromium headless shell 141.0.7390.37(Playwright 브라우저 캐시의 `chromium_headless_shell-1194`)에서 실행했다. 소스는 `ab34e0b`이며 작업 트리는 깨끗했다. 한 PC에서 다른 측정 작업 없이 순차로 돌렸고, 호스트의 다른 프로세스는 확인하지 않았다.

```powershell
$env:GH164_FORMAL_TRIAL = '1'; $env:GH164_FORMAL_RUN = '1'
$env:GH164_NODE = '<node.exe>'; $env:GH164_BROWSER = '<headless_shell.exe>'; $env:GH164_PLAYWRIGHT = '<playwright-core>\package\index.mjs'
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~FormalTrialExperiment' --logger 'console;verbosity=detailed'
```

구성: 단위 17의 `FormalCommand.execute`에 실제 Windows Job 경계(`WindowsJobBoundary.Boundary`), 실제 수집기 자식(`runtimes/threejs/gh51-browser-runner.mjs`, `wrappers` workload, warmup 0, 시간 제한 120000 ms), 고정 입력 재검사(`FixedInputChecks`, 수집기의 출처 입력 20개와 Node·브라우저·Playwright `index.mjs` 해시), 확인할 때마다 새로 하는 호스트 관측, 실제 루트 등록부·정리 장벽·실행 디렉터리 저장소·정식 잠금·관리 디렉터리 가드·앵커 서비스·관찰자 서명자를 넣었다. 신뢰 뿌리는 실행 중 만든 P-256 시험 키이고, 서비스와 관찰자는 같은 프로세스에서 돌며 로그는 임시 디렉터리다. 운영자 중단 원천은 연결된 것이 없어 빈 스냅샷을 실제 `operatorStops` 판정으로 읽었다. 계열 결정은 목표 1, 최대 1, 세션 한도 1이다. 실제 키, 인증서, 계정, 홈 서버와 객체 저장소는 쓰지 않았으므로 이 실행은 정식 측정이 아니며 `fsharpSeries`에 등록하지 않는다.

같은 명령을 별도 프로세스로 세 번 실행했다. 아래 사례별 결과와 호스트 관측 횟수(93회)는 세 번 모두 같았다(시간과 `frame-ms` 값만 다르다).

| 사례 | 관측 |
| --- | --- |
| 실행 | `Ran [Recorded]`. 세 군(`pass-on`, `manual-optimized`, `pass-off`) 모두 `status: ok`, `treeCleanup: confirmed`, 격리 방법 `windows-job`. 수집기 출력은 세 군 모두 `targetMatch`, `warmupMatch`, `replayPass`, `hasPixels`가 참이고 `frameSha256`이 같았다. `fixedAfter`는 `source: clean`, `inputs: unchanged`, `external: unchanged`다. 증거의 `valid`는 거짓이다. 사후 격리 확인 구현이 없어 `isolationAfter`가 `unverified`이기 때문이다. |
| 게시 | `cold/0.start.json` 211바이트, `cold/0.samples.json` 446바이트, `cold/0.evidence.json` 1459바이트. 증거 파일에는 사용자 경로나 이름이 없었다(명령의 공개 검사도 통과). |
| 사슬과 앵커 | 등록부 기록 2개(시작과 등록), 장벽 기록 7개(시작과 군마다 `active`·`resolved`), 앵커 순번 1에서 8. 실행 뒤 정식 잠금은 풀려 있었다. |
| 시간 | 실행 하나의 벽시계 시간 15720, 15617, 15986 ms. 그동안 호스트 관측은 세 번 모두 93회. |
| 접두사 없는 실행 ID(`trial-1`) | `Refused input`. 등록부는 시작 기록 하나로 남았다. 아래 빈틈을 고친 뒤의 결과다. |
| 기본 운영자 중단 원천 | `Ran [Refused RunAborted]`. 자식은 시작하지 않았지만 그 전에 실행 루트 등록(등록부 기록 2개)과 앵커 전진(순번 1에서 2)이 일어났고, 실행 루트에 `cold`·`warm` 디렉터리가 남았다. |
| 변수 없음(`GH164_FORMAL_RUN`을 숨긴 조회) | `Disabled` |
| 기본 구성(`defaultConfig`) | `Refused input` |
| 같은 프로세스의 두 번째 실행(같은 관리 디렉터리, 새 빈 실행 루트) | `Refused barrier`. 저장소가 남긴 이전 세대 표지 때문이다. 자식은 시작하지 않았다. 남은 일 11 뒤 2026-12-27 같은 호스트의 재실행에서는 첫 실행이 두 저장소의 세대를 닫았고, 두 번째 실행은 등록부가 그 프로세스 세대를 다시 쓰지 않아 `Refused registry`였다. 첫 실행은 `Ran Recorded`, 앵커 순번 1에서 8, 등록부 기록 2개, 장벽 기록 7개였다. |

검수 뒤 시험이 기록된 시도 하나, 증거 `valid: false`, `isolationAfter: unverified`, 두 번째 실행의 `Refused barrier`를 단언하도록 고친 뒤 `9cc48ea`에서 한 번 더 실행했다. 사례별 결과와 호스트 관측 93회는 같았고 벽시계 시간은 20639 ms였다.

남은 일 9(run.json 게시) 뒤 2026-12-28 같은 호스트의 `f072162`에서 한 번 더 실행했다. 시험은 등록 값으로 시험 등록(계획 해시가 같은 blob 해시, 2026-12-01 댓글 시각)과 현재 시각을 넣는다. 사례별 결과는 같았다. 접두사 없는 실행 ID는 `Refused input`, 기본 운영자 중단 원천은 `Ran [Refused RunAborted]`, 시험 실행은 `Ran Recorded`(세 군 모두 정리 확인), 앵커 순번 1에서 8, 등록부 기록 2개, 두 번째 실행은 `Refused barrier`였다. 기본 운영자 중단 원천의 실행 루트 항목은 `run.json`, `cold`, `warm` 세 개였다. run.json은 등록 뒤 첫 시도 전에 게시되기 때문이다. 호스트 관측은 94회, 벽시계 시간은 19539 ms였다.

#313 검수 반영(등록 전 시작 시각 확인, run.json 4096바이트 상한) 뒤 2026-12-28 같은 호스트의 `ae419fc`에서 다시 실행했다. 사례별 결과는 같았다. 접두사 없는 실행 ID는 `Refused input`(등록부 기록 1개), 기본 운영자 중단 원천은 `Ran [Refused RunAborted]`(등록부 기록 2개, 앵커 순번 1에서 2, 실행 루트 항목 3개), 기본 설정은 `Refused input`, 시험 실행은 `Ran Recorded`(세 군 모두 정리 확인), 앵커 순번 1에서 8, 등록부 기록 2개, 두 번째 실행은 `Refused barrier`였다. 호스트 관측은 94회, 벽시계 시간은 16209 ms였다.

남은 일 7(등록 전 운영자 중단 확인) 뒤 2026-12-28 같은 호스트의 `b914896b`에서 한 번 더 실행했다. 기본 운영자 중단 원천은 이제 실행 루트 등록 전에 `Refused aborted`로 거부했다. 등록부 기록은 1개 그대로, 앵커 순번은 1 그대로였고, 실행 루트는 비어 있었다. 나머지 사례는 같았다. 접두사 없는 실행 ID는 `Refused input`, 시험 실행은 `Ran Recorded`(세 군 모두 정리 확인), 앵커 순번 1에서 8, 등록부 기록 2개, 두 번째 실행은 `Refused barrier`였다. 호스트 관측은 93회, 벽시계 시간은 18823 ms였다. 작업 트리에 커밋하지 않은 문서 변경이 있던 첫 재실행은 시험 실행이 `Stopped [FixedInputChanged]`였다. 고정 원본 검사가 그대로 동작한 결과라 기록에서 뺐다. PR #313 병합 위로 다시 올린 `dad696be`에서도 사례별 결과는 같았다. 기본 운영자 중단 원천은 `Refused aborted`(등록부 기록 1개, 앵커 순번 1 그대로, 실행 루트 항목 0개), 시험 실행은 `Ran Recorded`, 앵커 순번 1에서 8, 등록부 기록 2개, 두 번째 실행은 `Refused barrier`였다. 호스트 관측은 94회, 벽시계 시간은 16132 ms였다.

세 실행의 `frame-ms`(ms)는 `pass-on` 77.03, 78.22, 82.73, `manual-optimized` 37.23, 25.44, 26.14, `pass-off` 69.78, 71.45, 82.32였다. 이 값은 시도가 무효(`valid: false`)라 표본 상태가 `excluded`이며, 반복이 세 번뿐이고 cold 캐시 첫 표시 하나라 성능 비교의 근거가 아니다.

작성 중 찾은 빈틈: 첫 시험은 실행 ID를 `trial-1`로 두었다(커밋하지 않은 작업 커밋에서 실행). 명령은 실행 루트를 등록하고 앵커를 한 번 전진시킨 뒤 시도에서 `StopRecorded`로 끝났다. 실행 디렉터리 저장소와 시도는 `formal-`로 시작하는 실행 ID만 받기 때문이다. 이 빈틈은 이 PR의 red·green 커밋으로 고쳤다(시도나 저장소가 거부할 요청은 등록 전에 `Refused input`). 두 번째 시험은 기본 운영자 중단 원천으로 위의 `RunAborted`를 냈다.

측정하지 않은 것: 홈 서버(지정된 기기가 없어 운영체제와 가용성을 기록하지 못했다), 외부 객체 저장소, 상호 TLS와 컴퓨터 인증서 저장소의 키, 실제 설치 관리자·승인자 키, 다른 workload(`hud`, `inventory-24`, `inventory-100`)와 warm 계열, warmup 1 이상, 두 번 이상의 시도, 별도 프로세스에서의 재시작, 실행 중 강제 종료와 정리 미확인, 실제 운영자 중단 기록, 사후 격리 확인, Playwright와 Node의 전이 파일, 다른 호스트·파일 시스템·운영체제. 이 결과는 호스트 자격 증거가 아니다.

## 호스트 자격 기록 파일과 조상 경로 (남은 일 13·14)

2026-12-27 Windows 11 Pro 빌드 26300, 사용자 임시 디렉터리(NTFS), .NET SDK 11.0.100, 비관리자 권한(권한 상승 없음)의 같은 프로세스에서 관측했다. 환경 변수 없이 기본 시험 묶음에서 실행하는 시험이며, 배치는 [측정 흐름의 남은 일 13·14 기록 배치](gh-164-measurement-flow.md#남은-일-1314-기록-배치)에 있다.

```powershell
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~HostQualificationTests|FullyQualifiedName~WindowsAclVerificationTests|FullyQualifiedName~WindowsPathObservationTests'
```

- TRX 형식: `dotnet test --logger trx`가 이 호스트에서 쓴 파일은 루트 `TestRun`(이름공간 `http://microsoft.com/schemas/VisualStudio/TeamTest/2010`), 소문자 GUID `id`, `ResultSummary/Counters`의 `total`, `executed`, `passed`, `failed`, `error`, `timeout`, `aborted` 등 속성을 담았다. 서명 도구의 TRX 읽기는 이 형식을 받는다.
- 임시 디렉터리의 ACL: 사용자 임시 디렉터리 아래에 새로 만든 디렉터리와 파일은 현재 사용자 소유였다. DACL은 현재 사용자, SYSTEM, Administrators의 모든 권한과 함께 다른 로컬 계정 SID 다섯 개의 수정 권한(넷은 `0x1301bf`, 하나는 `0x1301ff`)을 상속했다. 관리자 소유 설정 규칙은 이 파일을 거부했다. 시험은 설정 디렉터리에 보호된 DACL(SYSTEM, Administrators, 현재 사용자)을 건 뒤 내부 생성자로 현재 사용자를 더해 여는 경우를 확인했다. 공개 생성자는 같은 파일을 거부했다.
- 쓰기 권한 추가: 파일에 Everyone 쓰기, 디렉터리에 Everyone 파일 추가 권한을 더하면 기록이 거부됐고, 그 규칙을 지우면 다시 열렸다.
- 정션: 디렉터리 정션은 권한 없이 만들어졌다(`mklink /J`). 정션을 지나는 기록 경로, 결과 디렉터리, 관리 디렉터리는 모두 거부됐다.
- 조상의 이름 변경: 조상 디렉터리를 속성 읽기와 `READ_CONTROL`만으로 삭제 공유 없이 연 핸들을 쥔 동안, 열린 자식이 없는 부모 디렉터리의 `Directory.Move`가 성공했다. 목록 권한을 더해 연 핸들을 쥔 동안에는 같은 이름 변경이 거부됐고, 핸들을 놓은 뒤에는 성공했다. 열린 자식 핸들이 있는 상위 디렉터리의 이름 변경은 두 경우 모두 거부됐다.

측정하지 않은 것: Administrators 소유 파일로 실제로 여는 경우(소유자 변경에 권한 상승이 필요해 하지 않았다), 심볼릭 링크(만들려면 권한이나 개발자 모드가 필요하다), 별도 비관리자 계정의 상위 경로 교체 시도, 다른 파일 시스템과 원격 볼륨.

## 수집기 Node 프로세스의 읽기 (남은 일 12)

2026-12-27 Windows 11 Pro 빌드 26300, 사용자 임시 디렉터리와 작업 트리(NTFS), .NET SDK 11.0.100, Node 22.14.0, 저장소의 tgz에서 푼 playwright-core 1.56.1, chromium_headless_shell-1194(`chrome-win`), 비관리자 권한(권한 상승 없음)에서 관측했다. 배치는 [측정 흐름의 남은 일 12 기록 배치](gh-164-measurement-flow.md#남은-일-12-기록-배치)에 있다.

```powershell
$env:GH164_INPUT_TRACE = '1'; $env:GH164_NODE = '<node.exe>'; $env:GH164_BROWSER = '<chrome-headless-shell.exe>'; $env:GH164_PLAYWRIGHT = '<playwright-core>/index.mjs'
dotnet test tests/MeasurementHost.Tests --filter 'FullyQualifiedName~InputTraceExperiment'
```

- 24회(`wrappers`, `hud`, `inventory-24`, `inventory-100` × `pass-off`, `pass-on`, `manual-optimized` × warmup 0, 1) 모두 종료 코드 0, start·end 표지가 맞는 완전한 추적이었고 고정 목록 밖의 경로는 0개였다. 실행마다 러너 스크립트와 workload 고정 파일의 내용 읽기, Playwright 트리 안의 내용 읽기가 있었다(양성 대조).
- 관측한 서로 다른 경로 수는 `wrappers` 339, `hud` 345, `inventory` 341이었다. Playwright Core 트리의 파일 340개 중 269개를 내용 읽기나 모듈 적재로 열었다(첫 판의 269는 상태 확인과 디렉터리를 포함한 서로 다른 경로 수였다. 다시 센 값도 269였다). 브라우저 트리에는 파일 15개가 있었다.
- 음성 대조: `wrappers pass-off warmup 0` 추적에서 Playwright 트리를 빼면 그 트리 아래의 서로 다른 경로 269개, `wrappers.json`을 빼면 그 경로 하나가 보고됐다.
- 실행 뒤 재검사: 저장소 입력, `node.exe`, 두 트리가 모두 `unchanged`였다.
- 실패 시 닫힘(수동 확인): 출력 디렉터리가 없거나 nonce가 없으면 종료 코드 1, 실행 중 추적 파일을 읽기 전용으로 바꾼 뒤의 쓰기 실패는 종료 코드 97이었고 end 줄이 없었다.
- 주 스레드 밖 쓰기 실패 조사(#311 델타 검수 뒤): 추적을 읽기 전용으로 바꾸고 추적되는 호출의 오류를 잡은 뒤 다시 쓰기 가능하게 하는 조사 세 개다. 지금 사전 적재로는 주 스레드 종료 코드 97, worker 스레드 1, 동적 import 1이었고 셋 다 완전한 추적이 아니었다. 이전 사전 적재로는 worker와 동적 import 조사가 종료 코드 0과 완전한 추적을 남겼다.
- 첫 재실험(#311 검수 뒤)에서는 Node가 모듈 훅 스레드에서도 사전 적재를 실행해 start 줄이 두 번 쓰였고, 24회 모두 불완전한 추적으로 실패했다. 표지를 주 스레드만 쓰게 고친 뒤 위 결과를 얻었다.

측정하지 않은 것: 브라우저 프로세스의 파일 읽기, 러너가 시작하는 `git` 자식 프로세스의 읽기(`.git`, 전역·시스템 gitconfig), Node 내부 해석기의 `package.json` 읽기, 감싸지 않은 `fs` 함수와 파일 기술자로만 하는 읽기, Node 내부의 네이티브 읽기(실행 파일, 시스템 DLL), 실행 중 일시 교체, 다른 Node·Playwright 판, 다른 호스트·파일 시스템·운영체제. 이 결과는 호스트 자격 증거가 아니며 `collector-workloads` 증거를 채우지 않는다.
