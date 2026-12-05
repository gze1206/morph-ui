extends SceneTree

func _initialize() -> void:
 call_deferred("run_test")

func run_test() -> void:
 var game = load("res://main.tscn").instantiate()
 root.add_child(game)
 assert(game.inventory_root != null)
 var bounds: Vector2 = game.inventory_root.size * game.inventory_container.scale
 assert(bounds.x <= 1248.0 and bounds.y <= 688.0)
 var path := "user://hud-test.json"
 var doc := {"version": 1, "name": "hud", "viewport": {"width": 1280, "height": 720}, "root": {"id": "root", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 1280, "height": 720}, "children": [{"id": "gold", "kind": "label", "text": "", "layout": {"x": 0, "y": 0, "width": 200, "height": 30}, "bind": {"text": "Gold {gold}"}}]}}
 var file := FileAccess.open(path, FileAccess.WRITE)
 file.store_string(JSON.stringify(doc))
 file.close()
 game.hud_path = path
 game.reload_documents()
 assert(game.hud_root.get_child(0).text == "Gold 0")
 game._on_uil_event("toggleInventory", "button")
 assert(game.inventory_container.visible)
 var previous_inventory: Control = game.inventory_root
 var six_columns := ProjectSettings.globalize_path("res://../../out/inventory-6.json").simplify_path()
 if FileAccess.file_exists(six_columns):
  game.inventory_path = six_columns
  game.reload_documents()
  assert(game.inventory_root != previous_inventory and game.inventory_container.visible)
 for i in range(4): game._process(1.0)
 assert(game.gold == 10 and game.hp == 88 and game.stage == 2)
 assert(game.items.size() == 13)
 game._on_uil_event("sort:name", "sort")
 assert(game.sort_ascending and game.items[0].name == "갑옷")
 game._on_uil_event("sort:name", "sort")
 assert(not game.sort_ascending)
 game._on_uil_event("sort:rarity", "sort")
 assert(not game.sort_ascending and game.items[0].rarity == "rare")
 game._on_uil_event("sort:rarity", "sort")
 assert(game.sort_ascending and game.items[0].rarity == "common")
 var potion := -1
 for i in range(game.items.size()):
  if game.items[i].type == "consumable":
   potion = i
   break
 assert(potion >= 0)
 game._on_uil_event("inventory.select.%d" % potion, "slot")
 game._on_uil_event("inventory.use", "use")
 assert(game.hp == 100 and game.items.size() == 12)
 assert(game.hud_root.get_child(0).text == "Gold 10")
 doc.root.children[0].bind.text = "Coins {gold}"
 file = FileAccess.open(path, FileAccess.WRITE)
 file.store_string(JSON.stringify(doc))
 file.close()
 game.reload_documents()
 assert(game.hud_root.get_child(0).text == "Coins 10")
 DirAccess.remove_absolute(ProjectSettings.globalize_path(path))
 print("[test] UIL game passed")
 quit(0)
