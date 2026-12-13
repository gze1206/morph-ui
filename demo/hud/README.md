# HUD 데모

개발자는 .NET 10 SDK로 데모를 실행한다. 데모는 출력 경로를 기준으로 에셋 경로를 해석한다.

```sh
dotnet run --project demo/hud -- out/hud.json
dotnet watch run --project demo/hud -- out/hud.json
```

소스를 저장하면 데모는 임시 파일을 작성한 뒤 출력 파일을 교체한다. 호스트는 `gold`, `stage`, 0부터 1까지의 `hpRatio`, `inventoryButtonVisible` 상태를 제공한다. 호스트는 `toggleInventory` 클릭 이벤트를 처리한다.

필요한 에셋은 `games/assets/ui/`의 `hero-portrait.png`, `health-bar.png`, `health-bar-frame.png`, `gold.png`, `button.png`, `corner.png`다. 에셋이 없으면 호스트가 별도로 제공해야 한다.
