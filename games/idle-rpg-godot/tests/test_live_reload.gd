extends SceneTree

func _initialize() -> void:
 call_deferred("run_test")

func write_file(path: String, text: String) -> void:
 var f := FileAccess.open(path, FileAccess.WRITE)
 f.store_string(text)
 f.close()

func run_test() -> void:
 var repo := ProjectSettings.globalize_path("res://../../").simplify_path()
 var path := "user://morph-live-proof-%d.json" % Time.get_ticks_usec()
 var before := FileAccess.get_file_as_string(repo.path_join("out/proof-10.json"))
 var after := FileAccess.get_file_as_string(repo.path_join("out/proof-6.json"))
 assert(not before.is_empty() and not after.is_empty())
 write_file(path, before)
 var game = load("res://main.tscn").instantiate()
 root.add_child(game)
 game.inventory_path = path
 game.reload_documents()
 game.inventory_container.visible = true
 game._on_uil_event("sort:name", "test")
 game._on_uil_event("inventory.select.0", "test")
 var old_root: Control = game.inventory_root
 var old_key: String = game.sort_key
 var old_direction: bool = game.sort_ascending
 var old_selection: int = game.selected
 await create_timer(0.8).timeout
 root.get_texture().get_image().save_png(repo.path_join("out/live-before.png"))
 var started := Time.get_ticks_msec()
 write_file(path, after)
 var deadline := started + 5000
 while game.inventory_root == old_root and Time.get_ticks_msec() < deadline:
  await process_frame
 var elapsed := Time.get_ticks_msec() - started
 if game.inventory_root == old_root:
  DirAccess.remove_absolute(ProjectSettings.globalize_path(path))
  push_error("Live reload timed out")
  quit(1)
  return
 assert(game.inventory_content == after)
 assert(game.selected == old_selection and game.sort_key == old_key and game.sort_ascending == old_direction)
 var current: Control = game.inventory_root
 await create_timer(0.5).timeout
 root.get_texture().get_image().save_png(repo.path_join("out/live-after.png"))
 write_file(path, "{")
 await create_timer(0.7).timeout
 assert(game.inventory_root == current and game.failed_inventory == "{")
 DirAccess.remove_absolute(ProjectSettings.globalize_path(path))
 print("[live reload] %.3f seconds; selection and sort preserved; invalid JSON retained prior UI" % (elapsed / 1000.0))
 quit(0)
