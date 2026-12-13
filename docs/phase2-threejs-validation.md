# Three.js 브라우저 검증 기록

작업자는 2026-12-06에 Windows 11 Pro 10.0.26300, AMD Ryzen 7 3700X, NVIDIA GeForce RTX 2080 SUPER에서 실행했다. 실행은 Edge 158.0.4370.61의 헤드리스 WebGL 2와 ANGLE D3D11을 사용했다. Node는 22.14.0이다. Three.js는 저장소에 포함된 0.170.0이다. DPR은 1이다. 저장소는 [결과와 렌더러 정보](evidence/gh-31/edge-webgl.json), [결과 화면과 세 프레임](evidence/gh-31/edge-webgl.png)을 보관한다.

작업자는 저장소 루트에서 Playwright Core를 별도 디렉터리에 설치한 다음 실행한다. 출력 접두사의 JSON이나 PNG가 이미 있으면 스크립트는 기존 파일을 보존하고 실패한다.

```powershell
npm install --prefix "$env:TEMP/morph-gh31-browser" --no-save --no-audit --no-fund playwright-core
node runtimes/threejs/browser-validation.mjs 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe' "$env:TEMP/morph-gh31-browser/node_modules/playwright-core/index.mjs" "$env:TEMP/morph-gh31-browser/result"
```

| 항목 | 관측 |
| --- | --- |
| 공통 24·100칸 인벤토리와 HUD | 이미지 요청이 끝난 후 평탄화 전후 프레임의 모든 RGBA 바이트가 일치했다. 캡처에는 평탄화 경로의 프레임을 표시한다. |
| 중첩 래퍼 | 기존 WebGL 픽셀 검사에서 평탄화 전후와 수작업 대조군이 일치했다. 공통 래퍼 문서의 논리 ID를 양쪽에서 조회하고 반복 조회의 객체 동일성을 확인했다. |
| 입력과 교체 | 기존 브라우저 테스트에서 클릭 대상, 호스트 Tab 포커스, 유효·무효 교체와 상태 유지를 확인했다. 클릭은 합성 이벤트이며 Tab은 브라우저 자동화로 전달했다. |
| 정리 | 기존 브라우저 테스트에서 교체된 객체, 텍스처·재질·지오메트리와 이벤트 리스너의 정리를 확인했다. 지연 이미지 완료는 실제 네트워크 지연이 아니라 모의 로더의 완료 콜백을 직접 호출해 확인했다. |

새 프레임과 ID 검사는 구현 변경 없이 처음 실행부터 통과했다. 기존 교체와 해제 검증도 처음 실행부터 통과했다. 그래서 작업자는 실패를 인위적으로 만들지 않았다. 작업자는 실제 사용자의 수동 입력과 화면이 표시된 브라우저의 확인을 실행하지 않았다. 검증 기록은 성능 측정이나 채택 판단이 아니다.
