# GH-51 정식 실행 formal-20261212a 중단 기록

상태: **판정과 요약에 쓰지 않는 중단 실행이다.** 고르지 않고 보고하려고 증거를 모두 공개한다.

## 실행

- 계획: [formal-2026-12-12.json](formal-2026-12-12.json), 계획 ID `cc27770117f604d4b14957320c279b79d3d5fc0d601819400b8d273d8f346277`, 등록 댓글은 [PR #132](https://github.com/gze1206/morph-ui/pull/132)에 있다.
- 실행 ID `formal-20261212a`, 시작 2026-12-11T19:22:56Z, 멈춤 2026-12-11T19:29:14Z(UTC).
- cold 계열은 30시도가 모두 유효해 끝났다. warm 계열은 시도 0~3이 유효했고, 시도 4에서 실행기가 `process cleanup not confirmed`로 멈췄다.
- 증거: [formal-20261212a](formal-20261212a/) 디렉터리. 시도 파일, 프로세스 증거, 시작 표식, `run.json`, `run.stopped.json`, 실행기 출력(`runner-result.json`), 요약(`summary.json`), freeze, 실행 중 CPU 부하(`host-load.json`)가 들어 있다.

## 시도 4에서 일어난 일

증거(`warm-4.jsonl.processes.json`)에 남은 사실은 다음과 같다.

- 순서는 manual-optimized → pass-off → pass-on이다.
- manual-optimized는 정상 종료(exit 0)했고 Job 배출을 확인했다(`treeCleanup: confirmed`).
- pass-off는 Job 보조기가 종료 코드 1073807364(0x40010004)로 끝났다. 수집기 프로세스 목록은 비어 있고 표준 오류도 없다. 정리를 확인하지 못했으므로(`treeCleanup: unverified`) 실행기는 규칙대로 시도를 무효로 하고 실행 전체를 멈췄다.
- pass-on은 앞 군의 정리를 확인하지 못해 실행하지 않았다(`prior-job-unverified`).
- 같은 시도의 격리 재확인은 `unverified`, 고정 재확인은 소스 `dirty`(입력·외부 파일은 그대로)였다.

## 원인(추론)

이 원인은 증거와 시각에서 끌어낸 추론이다.

- 0x40010004는 Windows에서 콘솔 종료 같은 외부 종료로 프로세스가 끝날 때의 상태 코드다.
- 측정을 띄운 작업 세션이 같은 시각에 끝났다. 그 세션이 띄운 다른 프로세스(실행 래퍼, CPU 기록기)도 함께 끝났다. CPU 기록의 마지막 표본은 19:29:12Z이다.
- 그래서 세션이 끝나면서 그 아래의 콘솔 프로세스 트리가 종료됐고, 막 시작하던 pass-off의 보조기도 그때 죽은 것으로 본다. Job 배출 실패나 수집기·브라우저의 잔존을 보여 주는 증거는 없다.
- 고정 재확인의 `dirty`는 같은 순간에 확인용 git 프로세스도 종료되어 깨끗함을 확인하지 못한 결과로 추정한다. 나중에 확인한 소스 checkout은 고정 커밋에서 깨끗했다.
- 직전 CPU 부하 표본은 49 %와 66 %로 앞선 예비 실행의 범위 안이다. 부하나 타이밍이 원인이라는 증거는 없다.

## 판정과 요약에 쓰지 않는 이유

- 실행기 규칙상 `run.stopped.json`이 있으면 같은 실행을 다시 호출해도 새 시도를 시작하지 않는다. 그 실행은 판정에 쓰지 않고 새 실행 ID로 다시 한다([측정 증거 README](README.md)의 "정식 실행기").
- 정식 요약도 이 실행을 쓸 수 없는 실행으로 낸다(`usable: false`, 문제: `run stopped: process cleanup not confirmed`, `series warm did not finish (continue)`). 판정은 이 실행을 제외 실행으로 둔다.
- 계획은 실행 ID를 두 개(`formal-20261212a`, `formal-20261212b`)로 고정했으므로, 새 실행 ID를 쓰려면 새 계획이 필요하다. 코디네이터의 결정에 따라 같은 값에 실행 ID만 늘린 새 계획을 등록하고 두 실행을 새로 한다. 이 계획(#132)으로는 더 실행하지 않는다.
- 다시 실행할 때는 측정 프로세스를 작업 세션과 분리된 독립 콘솔에서 띄운다.
