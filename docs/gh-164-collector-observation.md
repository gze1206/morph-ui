# GH-164 수집기 요청 관측 자료

이 문서는 [단위 5 관측](gh-164-platform-experiment-results.md#수집기-요청-관측-단위-5)의 계측 코드, 비교 목록과 관측한 URL별 응답을 보존한다. 이 관측은 HTTP 서버에 도달한 요청만 다룬다. 브라우저 캐시 적중, Node와 Playwright의 전이 파일, 실행 중 입력 교체 방지는 다루지 않는다. 이 문서는 정식 실행을 승인하지 않는다.

## 관측 조건과 기록 범위

2026-12-25 관측의 소스는 커밋 `65fb627e30f407367b3a1a7c47da86f2dd52b34b`이다. Windows 11 Pro 빌드 26300, NTFS, Node 22.14.0, Playwright Core 1.56.1과 Chromium headless shell 141.0.7390.37을 사용했다. 네 workload, 세 군, warmup 0과 1을 각각 한 번씩 실행했다. 예비 실행은 `wrappers`, `pass-off`, warmup 0으로 한 번 실행했다. 24회 본 관측의 요청 수와 종료 결과는 [플랫폼 실험 결과](gh-164-platform-experiment-results.md#수집기-요청-관측-단위-5)에 있다.

아래 URL과 응답 상태는 본 관측 여섯 회를 workload별로 합쳐 중복을 제거한 결과다. 요청별 원본 로그와 사례별 URL 대응은 임시 디렉터리 정리로 남아 있지 않다. 따라서 아래 목록으로 각 군의 개별 요청 순서나 빈도를 복원할 수 없다. 아래 목록은 관측 당시 확인한 합집합을 기록한 것이다. 새 실행은 새로운 관측이며 과거 원본 로그를 복원하지 않는다.

### 비교 대상

비교 대상은 커밋 `65fb627`의 [수집기 고정 입력 목록](gh-164-formal-runner-proposal.md#수집기의-고정-입력-목록)이다. 수집기 자체는 별도의 `collector.sha256` 대상이다. 공통 입력은 다음 저장소 상대 경로다.

```text
runtimes/threejs/gh51-runner-support.mjs
runtimes/threejs/gh51-wrapper-group.js
runtimes/threejs/gh51-wrapper-compare.js
runtimes/threejs/gh51-wrapper-logical.js
runtimes/threejs/builder.js
runtimes/threejs/uil-loader.js
runtimes/threejs/binding-analysis.js
runtimes/threejs/bindings.js
runtimes/threejs/benchmark-manual.js
runtimes/threejs/vendor/three.module.min.js
runtimes/threejs/gh51-hud-group.js
runtimes/threejs/gh51-hud-compare.js
runtimes/threejs/gh51-group-checks.js
runtimes/threejs/benchmark-manual-hud.js
runtimes/threejs/gh51-inventory-group.js
runtimes/threejs/benchmark-manual-inventory.js
tools/phase2-benchmark.mjs
```

모든 workload는 `tests/fixtures/phase2/replay.json`을 사용한다. 각 workload의 추가 입력은 다음과 같다.

| workload | 추가 입력 |
| --- | --- |
| `wrappers` | `tests/fixtures/phase2/wrappers.json` |
| `hud` | `tests/fixtures/uil-v1/hud.json`, `games/assets/ui/hero-portrait.png`, `games/assets/ui/health-bar.png`, `games/assets/ui/health-fill.png`, `games/assets/ui/gold.png`, `games/assets/ui/button.png`, `games/assets/ui/corner.png` |
| `inventory-24` | `tests/fixtures/inventory/24-6.json`, `games/assets/ui/panel-frame-small.png`, `games/assets/items/sword.png` |
| `inventory-100` | `tests/fixtures/inventory/100-10.json`, `games/assets/ui/panel-frame-small.png` |

`/`는 수집기의 임시 HTTP 서버가 직접 반환하는 HTML이다. `/`는 저장소 파일이 아니므로 비교 대상 파일 목록에 넣지 않는다. 나머지 URL에서는 앞의 `/`를 뺀 저장소 상대 경로를 목록과 비교한다. 비교 대상은 출처에 명시된 파일 목록이며 모든 전이 의존성의 증명은 아니다.

### 관측한 URL과 응답 상태

다음 목록에서 한 줄은 해당 workload에서 관측한 서로 다른 URL과 상태 한 쌍이다. 모두 200인 경우 상태를 생략하지 않았다. 목록은 각 URL이 모든 군이나 warmup 조합에서 나왔다고 주장하지 않는다.

**wrappers**

```text
200 /
200 /runtimes/threejs/benchmark-manual.js
200 /runtimes/threejs/binding-analysis.js
200 /runtimes/threejs/bindings.js
200 /runtimes/threejs/builder.js
200 /runtimes/threejs/gh51-wrapper-group.js
200 /runtimes/threejs/gh51-wrapper-logical.js
200 /runtimes/threejs/uil-loader.js
200 /runtimes/threejs/vendor/three.module.min.js
200 /tests/fixtures/phase2/replay.json
200 /tests/fixtures/phase2/wrappers.json
```

**hud**

```text
200 /
200 /games/assets/ui/button.png
200 /games/assets/ui/corner.png
200 /games/assets/ui/gold.png
200 /games/assets/ui/health-bar.png
200 /games/assets/ui/health-fill.png
200 /games/assets/ui/hero-portrait.png
200 /runtimes/threejs/benchmark-manual-hud.js
200 /runtimes/threejs/binding-analysis.js
200 /runtimes/threejs/bindings.js
200 /runtimes/threejs/builder.js
200 /runtimes/threejs/gh51-hud-group.js
200 /runtimes/threejs/uil-loader.js
200 /runtimes/threejs/vendor/three.module.min.js
200 /tests/fixtures/phase2/replay.json
200 /tests/fixtures/uil-v1/hud.json
```

**inventory-24**

```text
200 /
200 /games/assets/items/sword.png
200 /games/assets/ui/panel-frame-small.png
200 /runtimes/threejs/benchmark-manual-inventory.js
200 /runtimes/threejs/binding-analysis.js
200 /runtimes/threejs/bindings.js
200 /runtimes/threejs/builder.js
200 /runtimes/threejs/gh51-inventory-group.js
200 /runtimes/threejs/uil-loader.js
200 /runtimes/threejs/vendor/three.module.min.js
200 /tests/fixtures/inventory/24-6.json
200 /tests/fixtures/phase2/replay.json
```

**inventory-100**

```text
200 /
200 /games/assets/ui/panel-frame-small.png
200 /runtimes/threejs/benchmark-manual-inventory.js
200 /runtimes/threejs/binding-analysis.js
200 /runtimes/threejs/bindings.js
200 /runtimes/threejs/builder.js
200 /runtimes/threejs/gh51-inventory-group.js
200 /runtimes/threejs/uil-loader.js
200 /runtimes/threejs/vendor/three.module.min.js
404 /runtimes/uil-fixture-missing.png
200 /tests/fixtures/inventory/100-10.json
200 /tests/fixtures/phase2/replay.json
```

`inventory-100`의 404 경로는 비교 대상에 없다. 나머지 파일 URL은 해당 workload의 비교 대상에 있다. URL 합집합은 요청이 발생하지 않은 비교 대상 파일까지 확인하지 않는다.

## 관측 재실행 절차

운영자는 격리된 로컬 시험 환경에서만 절차를 실행한다. CI에서는 실행하지 않는다. 다른 측정 작업과 병행하지 않는다. 정식 실행기, 정식 표본 게시와 `fsharpSeries` 등록은 사용하지 않는다. 원 관측은 호스트의 다른 프로세스를 확인하지 않았다. 재실행 전에 운영자는 다른 프로세스의 영향을 별도로 확인한다.

운영자는 저장소 루트에서 PowerShell을 연다. 운영자는 `65fb627`의 깨끗한 별도 체크아웃, Node 22.14.0, `tar`, Chromium headless shell 141.0.7390.37을 준비한다. 브라우저 실행 파일은 운영자가 직접 지정한다. 다른 버전이나 다른 호스트의 결과는 새 조건으로 기록한다. 이 절차는 공개된 Playwright fixture를 임시 디렉터리에 푼다. stdout, stderr와 원본 요청 기록에는 비공개 정보가 들어갈 수 있다. 운영자는 공개 전에 원본을 검토한다.

원 관측은 Python에서 각 자식을 150초까지 기다렸다. 시간이 지나면 프로세스 트리 종료를 시도하도록 설정했다. 24회 모두 시간 제한 전에 종료했다. 아래 PowerShell 재실행 절차는 자동 시간 제한을 두지 않는다. 수집기가 멈추면 운영자는 자식 프로세스와 브라우저 자손을 정리하고 실패를 기록한다.

원 관측에서 사용한 preload 내용은 다음과 같다. `MORPH_TRACE`는 요청 기록의 임시 파일 경로다. preload는 응답이 끝날 때 URL, 상태와 요청의 `cache-control` 헤더를 JSONL로 기록한다. 서버에 도달하지 않은 요청은 기록하지 않는다.

```js
const http = require('node:http');
const fs = require('node:fs');
const {syncBuiltinESMExports} = require('node:module');
const original = http.createServer;
http.createServer = function (listener) {
  return original.call(this, function (req, res) {
    res.on('finish', () => fs.appendFileSync(process.env.MORPH_TRACE, JSON.stringify({url:req.url, status:res.statusCode, cache:req.headers['cache-control'] ?? null}) + '\n'));
    return listener(req,res);
  });
};
syncBuiltinESMExports();
```

운영자는 위 내용을 임시 디렉터리의 `trace.cjs`로 저장한다. 다음 명령에서 브라우저 파일 경로를 로컬 값으로 바꾸고, `$morphTraceDir`은 새 빈 임시 디렉터리로 지정한다. `$morphTraceDir`은 체크아웃 밖에 두고 `trace.cjs` 외에는 비워 둔다. `$morphTraceDir`에 추출한 파일과 결과를 저장한다. 예시의 꺾쇠 괄호는 입력값을 뜻한다.

```powershell
if ($env:CI) { throw 'CI에서는 관측을 실행할 수 없다.' }
$morphTraceDir = '<새 빈 임시 디렉터리의 절대 경로>'
$morphBrowser = '<Chromium headless shell 실행 파일의 절대 경로>'
$morphNode = (Get-Command node -CommandType Application).Source
if ((& $morphNode --version).Trim() -ne 'v22.14.0') { throw 'Node 22.14.0이 필요하다.' }
if (-not [IO.Path]::IsPathFullyQualified($morphTraceDir)) { throw '절대 경로가 필요하다.' }
if (-not [IO.Path]::IsPathFullyQualified($morphBrowser)) { throw '절대 경로가 필요하다.' }
if (-not (Test-Path -LiteralPath (Join-Path $morphTraceDir 'trace.cjs'))) { throw 'trace.cjs가 필요하다.' }
$morphEntries = @(Get-ChildItem -Force -LiteralPath $morphTraceDir)
if ($morphEntries.Count -ne 1 -or $morphEntries[0].Name -ne 'trace.cjs' -or $morphEntries[0].PSIsContainer) { throw 'trace.cjs 외에 파일이 없어야 한다.' }
if ((git rev-parse HEAD).Trim() -ne '65fb627e30f407367b3a1a7c47da86f2dd52b34b') { throw '관측 커밋이 아니다.' }
if (git status --porcelain --untracked-files=all) { throw '작업 트리가 깨끗하지 않다.' }
tar -xf tests/fixtures/measurement-host/js-reference/playwright-core-1.56.1.tgz -C $morphTraceDir
if ($LASTEXITCODE -ne 0) { throw 'Playwright fixture 추출 실패' }
$morphPlaywright = Join-Path $morphTraceDir 'package/index.mjs'
try {
foreach ($workload in @('wrappers', 'hud', 'inventory-24', 'inventory-100')) {
  foreach ($group in @('pass-off', 'pass-on', 'manual-optimized')) {
    foreach ($warmup in @(0, 1)) {
      $name = "$workload-$group-$warmup"
      $env:MORPH_TRACE = Join-Path $morphTraceDir "$name.trace.jsonl"
      & $morphNode --require (Join-Path $morphTraceDir 'trace.cjs') runtimes/threejs/gh51-browser-runner.mjs $morphBrowser $morphPlaywright '-' $group $workload $warmup > (Join-Path $morphTraceDir "$name.stdout.json") 2> (Join-Path $morphTraceDir "$name.stderr.txt")
      if ($LASTEXITCODE -ne 0) { throw "수집기 실패: $name" }
      $result = Get-Content -Raw -LiteralPath (Join-Path $morphTraceDir "$name.stdout.json") | ConvertFrom-Json
      if ($result.sourceClean -ne $true) { throw "소스 상태 불일치: $name" }
      if ($result.warmup -ne $warmup) { throw "warmup 불일치: $name" }
      if ($warmup -eq 1 -and @($result.warmupTrace).Count -ne 1) { throw "warmup trace 불일치: $name" }
    }
  }
}
} finally {
  [Environment]::SetEnvironmentVariable('MORPH_TRACE', $morphPreviousTrace, 'Process')
}
```

각 `*.trace.jsonl`의 URL과 상태를 workload별로 합쳐 중복을 제거한다. 각 파일의 줄 수를 세면 군과 warmup별 요청 수를 확인할 수 있다. 공개 전에 운영자는 원본 stdout, stderr, 요청 기록의 비공개 정보를 검사한다. 운영자는 임시 디렉터리의 절대 경로가 직접 만든 디렉터리인지 확인한 뒤 삭제한다. 프로세스 종료나 삭제가 실패하면 운영자는 정리 실패를 기록한다. 반복 실행 전에 새 빈 임시 디렉터리를 사용한다.

운영자는 수집 명령이 모두 성공한 뒤 다음 명령으로 요청 수와 URL별 상태를 집계한다. 집계 결과를 위의 비교 대상과 대조한다. 결과에 비공개 정보가 있는지 확인하기 전에는 결과를 공개하지 않는다.

```powershell
foreach ($workload in @('wrappers', 'hud', 'inventory-24', 'inventory-100')) {
  $morphRows = @()
  foreach ($group in @('pass-off', 'pass-on', 'manual-optimized')) {
    foreach ($warmup in @(0, 1)) {
      $name = "$workload-$group-$warmup"
      $trace = Join-Path $morphTraceDir "$name.trace.jsonl"
      if (-not (Test-Path -LiteralPath $trace)) { throw "요청 기록 없음: $name" }
      $rows = @(Get-Content -LiteralPath $trace | ForEach-Object { $_ | ConvertFrom-Json })
      Write-Host "$name 요청 수: $($rows.Count)"
      $morphRows += $rows
    }
  }
  Write-Host "[$workload] URL과 상태"
  $morphRows | Sort-Object url, status -Unique | ForEach-Object { "$($_.status) $($_.url)" }
}
```
