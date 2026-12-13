# Godot 방치형 RPG

데모는 Godot 4와 .NET 10을 사용한다. 개발자는 저장소 루트에서 UIL을 생성한다. 이어서 개발자는 Godot 프로젝트를 연다.

```sh
dotnet run --project demo/inventory -- 24 out/inventory.json
dotnet run --project demo/hud -- out/hud.json
godot --headless --import --path games/idle-rpg-godot
godot --path games/idle-rpg-godot
```

두 `dotnet run` 대신 각각 `dotnet watch run`을 실행하면 UIL 파일을 수정할 때 화면이 갱신된다. 시연 기본값은 24칸이다. 사용자는 I 키나 HUD 버튼으로 인벤토리를 연다. 사용자는 휠로 스크롤한다. 데모는 `runtimes/godot/uil_loader.gd` 심볼릭 링크로 Godot 런타임을 공유한다. 에셋 출처는 [PROVENANCE.md](../assets/PROVENANCE.md)에 기록한다.

```sh
godot --headless --path games/idle-rpg-godot --script res://tests/test_game.gd
```

`art/slime.png`은 에셋 PR #29의 초기 슬라임 아틀라스를 재사용한다. 현재 공용 몬스터 아틀라스의 알파가 대부분 투명하다. 그래서 데모는 공용 몬스터 아틀라스가 수정될 때까지 슬라임을 사용한다.
