# 공개 플레이그라운드

사용자는 전투 HUD와 인벤토리 예제로 [공개 DSL](../docs/public-dsl.md)을 편집한다. 사용자가 **컴파일**을 누르면 브라우저 Worker가 입력을 [UIL v1](../docs/uil-v1.md)으로 변환한다. 이어서 Three.js가 고정된 데모 상태로 결과를 그린다. 사용자가 예제를 고르면 새 예제가 자동으로 컴파일된다. 편집 내용은 현재 탭의 메모리에 있다. **UIL 다운로드**는 현재 입력의 성공 결과를 `morph-ui.uil.json`으로 내보낸다. 입력을 바꾸거나 컴파일에 실패하면 다운로드가 잠긴다. 다운로드가 잠겨도 미리 보기에는 마지막 성공 결과가 남는다. 새로 고침하면 앱은 전투 HUD에서 다시 시작한다.

## 빌드와 로컬 확인

개발자는 Node.js 22.14.0 이상에서 저장소 루트를 기준으로 다음 명령을 실행한다.

```sh
node public-playground/build.mjs
node public-playground/serve.mjs
```

개발자는 http://127.0.0.1:4173 에서 예제 선택, 편집, 컴파일, 진단과 다운로드를 확인한다. 로컬 F# 편집기도 기본 포트가 4173이다. 그래서 개발자는 두 서버를 번갈아 실행한다.

호스팅의 문서 루트는 `out/public-playground/`다. 빌드가 출력 디렉터리의 미등록 항목을 보고하면 개발자는 빈 출력 디렉터리를 사용한다. 산출물에는 다음이 들어 있다: 앱, Worker, 컴파일러, Three.js 객체 빌더의 의존 모듈, 예제, 등록 PNG, 라이선스, 정적 응답 헤더. 빌드와 테스트 도구, 로컬 편집 API, 서버의 .NET 실행 경로는 산출물에 포함되지 않는다.

정적 호스트가 `_headers` 형식을 지원하면 운영자는 빌드에서 함께 생성한 파일을 정책 설정으로 적용한다. 다른 호스트에서는 운영자가 같은 응답 헤더를 HTML과 Worker를 포함한 정적 파일에 설정한다. 운영자는 JavaScript 모듈을 MIME 유형 `text/javascript`로, PNG를 `image/png`로 제공한다. 운영자는 전용 정적 출처를 사용한다. 운영자는 앱 루트와 Worker 응답에서 실제 헤더를 확인한다. `connect-src 'none'`은 페이지와 Worker의 연결을 차단한다. 스크립트, Worker, CSS와 PNG는 같은 출처에서 로드한다. 예제는 빌드에서 JavaScript 모듈에 포함된다. UIL 다운로드는 브라우저가 생성한 Blob URL을 사용한다. 그래서 UIL 다운로드는 서버 요청을 만들지 않는다.

## 입력과 에셋 정책

컴파일러는 [소스 바이트, 토큰, 문자열, 트리 깊이, 노드와 출력 상한](../docs/public-dsl.md#컴파일-상한)을 적용한다. Worker 경계도 소스와 출력의 바이트 크기를 검사한다. 앱은 컴파일을 한 번에 하나씩 수행한다. 새 입력, 취소, 새 요청이 오거나 2초가 지나면 앱은 실행 중인 Worker를 종료한다.

| 미리 보기의 검사 항목 | 상한 |
| --- | ---: |
| UIL JSON UTF-8 크기 | 131,072바이트 |
| 노드 수 / 루트 포함 깊이 | 512 / 24 |
| 논리 뷰포트의 각 변 | 1~2,048 |
| 노드 좌표의 절댓값과 크기, 9-slice 여백 | 8,192 |
| 글자 크기 / 원문과 바인딩 결과의 문자열 길이 | 2,048 / UTF-16 코드 단위 1,024 |
| 텍스트 캔버스 총 면적 | 2,097,152픽셀. 각 변을 최대 2,048픽셀로 계산해 면적을 합산한다. |
| WebGL 미리 보기 출력 | 변당 1,280픽셀, DPR 1 |
| 정적 이미지 또는 이미지 바인딩이 있는 노드 | 64 |
| 배포 PNG당 파일 크기 / 각 변 | 131,072바이트 / 512픽셀 |

DSL은 [정적 이미지 ID 7개](../docs/public-dsl.md)를 허용한다. 고정 데모 상태는 공통 슬롯 프레임과 검, 방어구, 물약, 반지 이미지를 추가로 사용한다. 미리 보기는 [등록 목록](asset-policy.mjs)의 상대 경로와 정확히 일치하는 항목만 PNG URL로 해석한다. 미리 보기는 이미지 바인딩에도 같은 규칙을 적용한다. 고정 상태에 없는 키는 UIL에 남는다. 미리 보기에서 고정 상태에 없는 키는 등록된 정적 이미지나 배경으로 돌아간다. 앱은 클릭 이벤트 이름을 UIL에 보존한다. 공개 앱은 이벤트 핸들러를 실행하지 않는다.

## 자동 검증과 메모리 표본

```sh
npm --prefix public-playground ci --ignore-scripts
node public-playground/node_modules/playwright-core/cli.js install --only-shell chromium
node --test public-playground/*.test.mjs
```

`node tools/verify.mjs --skip-godot`에는 브라우저 테스트가 포함되지 않는다. 그래서 개발자는 브라우저 테스트 명령을 별도로 실행한다. 공통 렌더 fixture의 Canvas 픽셀 검사도 브라우저 테스트와 CI의 `Public playground (Chromium)` 작업에서 실행한다.

Ubuntu CI는 Chromium 설치에 `--with-deps`를 사용한다. 설치한 Chrome이나 Edge를 사용하려면 개발자는 `MORPH_CHROMIUM_PATH`에 실행 파일 경로를 지정한다. 브라우저 검증은 임시 디렉터리에 생성한 산출물로 정적 서버를 실행한다. 브라우저 검증은 다음을 확인한다: 두 예제의 실제 WebGL 프레임과 UIL 다운로드, 로컬 API 경로의 404 응답, CSP의 연결 차단, 등록 PNG 요청, 잘못된 입력·취소·기한 초과 뒤 복구.

`MORPH_MEASURE_MEMORY=1`을 설정한 뒤 같은 테스트 명령을 실행하면 테스트는 선택 메모리 검사를 포함한다. 선택 메모리 검사에는 격리된 페이지에서 `measureUserAgentSpecificMemory()` 호출을 허용하는 Chromium 계열 브라우저가 필요하다. 기본 Playwright Chromium 셸 141.0.7390.37에서 `SecurityError`가 발생하면 개발자는 호출을 지원하는 브라우저의 실행 파일을 `MORPH_CHROMIUM_PATH`에 지정한다. 검증한 브라우저는 Edge 158.0.4370.45다.

작성자는 Windows NT 10.0.26300, Ryzen 7 3700X, Headless Edge 158.0.4370.45에서 1,366×768 CSS 픽셀과 장치 배율 2로 측정했다. 측정은 ANGLE SwiftShader와 `ForceEagerMeasureMemory`를 켰다. 각 회차는 새 탐색으로 전투 HUD를 열고 인벤토리와 상한 입력으로 바꿨다. 각 입력의 컴파일 성공과 네트워크 유휴를 확인한 뒤 측정은 `measureUserAgentSpecificMemory()`의 바이트 값을 한 번씩 기록했다.

| 입력 | 표본 수 | 범위(바이트) | 최대 표본(바이트) |
| --- | ---: | ---: | ---: |
| 초기 전투 HUD | 5 | 11,483,988~12,254,650 | 12,254,650 |
| 인벤토리 | 5 | 12,602,294~13,515,949 | 13,515,949 |
| 텍스트 캔버스 2,097,152픽셀 상한 | 5 | 19,785,691~19,861,261 | 19,861,261 |

메모리 표의 수치는 브라우저가 추정한 페이지 메모리의 최대 표본이다. 표본 간 순간 피크, Worker 컴파일 중 피크, GPU 메모리 전체는 측정 범위 밖이다. 작성자는 백그라운드 부하를 통제하지 않았다. [측정 API와 Chromium의 표본 수집 방식](https://web.dev/articles/monitor-total-page-memory-usage)
