# 앵커 결정 기록 red 증거

GH-164 6a(PR #293)의 처음 여덟 red 커밋은 본문에 기대값과 실제값을 줄여 적었고, 첫 커밋은 이전 빌드에 기대는 `--no-build` 명령을 적었다. 공개된 이력은 다시 쓰지 않는다. 대신 각 red 커밋을 임시 작업 트리에서 다시 빌드하고 시험해 얻은 실제 실패 출력을 여기에 남긴다.

## 측정 조건

- 날짜: 2026-12-25
- 운영체제: Windows 11 Pro 10.0.26300
- SDK: 저장소 `global.json`의 .NET SDK 11.0.100(mise로 선택)
- 절차: `git worktree add --detach <임시 경로> <커밋>` 뒤 커밋마다 `git checkout --detach <커밋>`를 하고 아래 명령을 실행했다. 명령은 빌드를 포함하며 앞선 빌드 산출물에 기대지 않는다.
- 출력 정리: 컴파일 경고(`warning FS`)와 리플렉션 호출 스택 줄(`at System.Reflection`)은 뺐다. 작업 트리 절대 경로는 `<repo>`로 바꿨다. 나머지는 출력 그대로다.

```text
MISE_QUIET=1 mise exec dotnet@11.0.100 -- dotnet test tests/MeasurementHost.Tests/MeasurementHost.Tests.fsproj --filter FullyQualifiedName~AnchorRecordTests
```

뒤에 더한 red 커밋(도메인·기록 종류 결합, 낮은 S 서명 형식)은 커밋 본문에 같은 방식의 실제 출력을 담는다.

## `1100601` test: 앵커 기록 직렬화 벡터를 추가한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:01.03]     MeasurementHost.AnchorRecordTests.anchor record has stable versioned encoding [FAIL]
  실패 MeasurementHost.AnchorRecordTests.anchor record has stable versioned encoding [5 ms]
  오류 메시지:
   Assert.Equal() Failure: Strings differ
           ↓ (pos 0)
Expected: "{"version":1,"hostId":"host","installId":"···
Actual:   ""
  스택 추적:
     at MeasurementHost.AnchorRecordTests.anchor record has stable versioned encoding() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 12

실패!  - 실패:     1, 통과:     0, 건너뜀:     0, 전체:     1, 기간: 20 ms - MeasurementHost.Tests.dll (net11.0)
```

## `d980f5a` test: 앵커 기록 판독 거부를 추가한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:00.99]     MeasurementHost.AnchorRecordTests.anchor record round trips and rejects malformed input [FAIL]
  실패 MeasurementHost.AnchorRecordTests.anchor record round trips and rejects malformed input [35 ms]
  오류 메시지:
   Assert.Equal() Failure: Values differ
Expected: Some({ HostId = "host"
  InstallId = "install"
  OperationId = "op"
  KeyId = "key" })
Actual:   null
  스택 추적:
     at MeasurementHost.AnchorRecordTests.anchor record round trips and rejects malformed input() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 19

실패!  - 실패:     1, 통과:     1, 건너뜀:     0, 전체:     2, 기간: 64 ms - MeasurementHost.Tests.dll (net11.0)
```

## `73f0e40` test: 앵커 서명 검증을 추가한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:01.00]     MeasurementHost.AnchorRecordTests.signature rejects changed bytes missing signature and wrong key [FAIL]
  실패 MeasurementHost.AnchorRecordTests.signature rejects changed bytes missing signature and wrong key [11 ms]
  오류 메시지:
   Assert.True() Failure
Expected: True
Actual:   False
  스택 추적:
     at MeasurementHost.AnchorRecordTests.signature rejects changed bytes missing signature and wrong key() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 33

실패!  - 실패:     1, 통과:     2, 건너뜀:     0, 전체:     3, 기간: 57 ms - MeasurementHost.Tests.dll (net11.0)
```

## `1c3b87f` test: 앵커 결정 필드를 확인한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:00.98]     MeasurementHost.AnchorRecordTests.decision record includes its complete decision and log position [FAIL]
  실패 MeasurementHost.AnchorRecordTests.decision record includes its complete decision and log position [18 ms]
  오류 메시지:
   Assert.Contains() Failure: Item not found in collection
Collection: ["HostId", "InstallId", "KeyId", "OperationId"]
Not found:  "Expected"
  스택 추적:
     at MeasurementHost.AnchorRecordTests.decision record includes its complete decision and log position() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 45

실패!  - 실패:     1, 통과:     3, 건너뜀:     0, 전체:     4, 기간: 65 ms - MeasurementHost.Tests.dll (net11.0)
```

## `dbe3a01` test: 서명 키 식별자 일치를 확인한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:01.06]     MeasurementHost.AnchorRecordTests.verification requires a trusted key identity [FAIL]
  실패 MeasurementHost.AnchorRecordTests.verification requires a trusted key identity [8 ms]
  오류 메시지:
   Assert.True() Failure
Expected: True
Actual:   False
  스택 추적:
     at MeasurementHost.AnchorRecordTests.verification requires a trusted key identity() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 58

실패!  - 실패:     1, 통과:     4, 건너뜀:     0, 전체:     5, 기간: 65 ms - MeasurementHost.Tests.dll (net11.0)
```

## `73bcb5e` test: 기본 앵커 검증 거부를 확인한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:00.99]     MeasurementHost.AnchorRecordTests.default verifier refuses all records [FAIL]
  실패 MeasurementHost.AnchorRecordTests.default verifier refuses all records [< 1 ms]
  오류 메시지:
   Assert.False() Failure
Expected: False
Actual:   True
  스택 추적:
     at MeasurementHost.AnchorRecordTests.default verifier refuses all records() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 63

실패!  - 실패:     1, 통과:     5, 건너뜀:     0, 전체:     6, 기간: 65 ms - MeasurementHost.Tests.dll (net11.0)
```

## `33093b8` test: 이전 해시 형식 거부를 확인한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:01.06]     MeasurementHost.AnchorRecordTests.previous hash must be a lowercase sha256 [FAIL]
  실패 MeasurementHost.AnchorRecordTests.previous hash must be a lowercase sha256 [23 ms]
  오류 메시지:
   Assert.Equal() Failure: Values differ
Expected: null
Actual:   Some({ HostId = "host"
  InstallId = "install"
  OperationId = "op"
  KeyId = "key"
  Expected = "old"
  Requested = "new"
  Decision = "applied"
  Sequence = 1L
  PreviousHash = "hash"
  ServiceGeneration = 1L })
  스택 추적:
     at MeasurementHost.AnchorRecordTests.previous hash must be a lowercase sha256() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 68

실패!  - 실패:     1, 통과:     6, 건너뜀:     0, 전체:     7, 기간: 84 ms - MeasurementHost.Tests.dll (net11.0)
```

## `f7c9b61` test: 앵커 기록의 잘못된 유니코드를 거부한다 (#164)

```text
<repo>\tests\MeasurementHost.Tests\bin\Debug\net11.0\MeasurementHost.Tests.dll(.NETCoreApp,Version=v11.0)에 대한 테스트 실행
지정된 패턴과 일치한 총 테스트 파일 수는 1개입니다.
[xUnit.net 00:00:01.00]     MeasurementHost.AnchorRecordTests.encoding rejects an unpaired surrogate [FAIL]
  실패 MeasurementHost.AnchorRecordTests.encoding rejects an unpaired surrogate [4 ms]
  오류 메시지:
   Assert.ThrowsAny() Failure: No exception was thrown
Expected: typeof(System.ArgumentException)
  스택 추적:
     at MeasurementHost.AnchorRecordTests.encoding rejects an unpaired surrogate() in <repo>\tests\MeasurementHost.Tests\AnchorRecordTests.fs:line 81

실패!  - 실패:     1, 통과:     8, 건너뜀:     0, 전체:     9, 기간: 73 ms - MeasurementHost.Tests.dll (net11.0)
```
