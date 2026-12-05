# 숲의 방랑자

Three.js 전투 장면과 Morph UIL HUD·인벤토리를 결합한 방치형 RPG 데모다. 에셋 출처는 [에셋 출처](../assets/PROVENANCE.md)에 기록한다.

.NET 10 SDK와 Python 3이 필요하다. 저장소 루트에서 각각 실행한다.

```sh
dotnet watch run --project demo/hud -- out/hud.json
dotnet watch run --project demo/inventory -- 20 out/inventory.json
python3 -m http.server 8765
```

저장된 UIL을 최신 정의로 갱신하려면 `dotnet run --project demo/hud -- out/hud.json`과 `dotnet run --project demo/inventory -- 20 out/inventory.json`을 실행한다.

`http://localhost:8765/games/idle-rpg-three/`를 연다. I 키나 HUD의 인벤토리 버튼으로 열고 I, Escape 또는 닫기 버튼으로 닫는다. 인벤토리에서 정렬하고 슬롯을 선택해 상세를 확인한다. 체력이 부족할 때 포션을 사용하면 수량이 줄고 체력이 회복된다. 적을 처치할 때마다 아이템과 골드를 얻는다. 아이템 이름과 기본 등급은 `games/assets/items/index.json`에서 읽으며, 드롭에는 희귀도를 부여한다. 시연은 메타데이터 앞의 16종을 순환해 드롭하며 각 아이템의 희귀도를 정한다. 시작 아이템의 기본 등급과 합쳐 최대 19개 묶음이 생겨 20개 보관 슬롯에 들어간다.

같은 정렬 버튼을 다시 누르면 정렬 방향이 바뀐다. 등급 정렬은 높은 등급부터 시작하며, 시연 전에는 등급 정렬 버튼이 없다.

HUD와 인벤토리는 각각 `out/hud.json`과 `out/inventory.json`을 감시하며 F# 소스를 변경하면 갱신한다. 게임 상태와 인벤토리 내용은 UIL 문서가 갱신되어도 유지한다. Three.js 런타임과 시각 에셋은 저장소에서 제공하므로 시연 중 CDN이 필요하지 않다.

```sh
node --test games/idle-rpg-three/*.test.mjs
cd runtimes/threejs && npm test
```

정렬 버튼 글자의 브라우저 회귀 검사는 Chromium에서 실제 버튼을 30회 클릭하고 이벤트 수신과 화면의 글자 픽셀을 확인한다. 별도 터미널에서 다음 명령을 실행한다.

```sh
npm --prefix games/idle-rpg-three ci
npm --prefix games/idle-rpg-three exec -- playwright install chromium
npm --prefix games/idle-rpg-three run test:browser
```

이미 설치된 Chromium을 사용하려면 `PLAYWRIGHT_CHROMIUM_EXECUTABLE`에 실행 파일 경로를 지정한다. Orca 브라우저에서 10열과 6열을 번갈아 핫 리로드하는 추가 검사는 `ORCA_TEST_PAGE=<페이지 ID> node games/idle-rpg-three/test/sort-text-orca.mjs`로 실행한다.
