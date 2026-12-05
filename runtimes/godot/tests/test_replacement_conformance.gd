extends SceneTree

const Main = preload("res://main.gd")
const Loader = preload("res://uil_loader.gd")
const Exporter = preload("res://addons/morph_uil_scene/scene_exporter.gd")
const FIXTURE = "res://../../tests/fixtures/uil-v1/replacement.json"
const ASSETS = "res://../../games/assets"

var viewport := SubViewport.new()

func _initialize() -> void:
 create_timer(10.0).timeout.connect(func(): quit(1))
 call_deferred("_run")

func _run() -> void:
 var fixture: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(FIXTURE))
 viewport.size = Vector2i(fixture.before.viewport.width, fixture.before.viewport.height)
 root.add_child(viewport)
 var scratch := DirAccess.create_temp("uil-replacement")
 assert(scratch != null)
 var path := scratch.get_current_dir().path_join("active.json")
 var scene_path := scratch.get_current_dir().path_join("candidate.tscn")
 var asset_base := ProjectSettings.globalize_path(ASSETS)
 var expected: Dictionary = fixture.expected
 var events: Array = []
 var receive := func(event: String, id: String): events.append({"id": id, "event": event})

 var exporter := Exporter.new()
 var export_error := exporter.save_scene(JSON.stringify(fixture.after), scene_path, asset_base)
 assert(export_error.is_empty(), export_error)
 var packed := ResourceLoader.load(scene_path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
 var saved := packed.instantiate() as Control
 var saved_loader := Loader.new()
 saved_loader.asset_base = asset_base
 saved_loader.set_state(fixture.merged)
 saved_loader.set_state({"open": true})
 saved_loader.uil_event.connect(receive)
 assert(saved_loader.bind_scene(saved), saved_loader.error)
 viewport.add_child(saved)
 await process_frame
 _assert_caption(saved, expected)
 _click(expected.inside)
 assert(events == [expected.newClick], "Saved scene click")
 events.clear()
 saved.free()

 _write_document(path, fixture.before)
 var runtime := Main.new()
 runtime.path = path
 runtime.loader.asset_base = asset_base
 runtime.loader.uil_event.connect(receive)
 viewport.add_child(runtime)
 await process_frame
 assert(is_instance_valid(runtime.current), "Initial tree exists")
 _click(expected.oldPoint)
 assert(events == [expected.oldClick], "Initial runtime click")
 events.clear()
 for patch: Dictionary in fixture.updates:
  runtime.loader.set_state(patch)
 _write_document(path, fixture.after)
 var old: Control = runtime.current
 var old_button := _find(old, "open") as Button
 var old_texture: WeakRef = weakref(_find(old, "art").get_node("UILImage").texture)
 assert(runtime.reload(), "Replacement succeeds")
 assert(runtime.current != old and old.get_parent() == null)
 # GH-4 AC-2
 assert(old_button.pressed.get_connections().is_empty(), "Retired button listener survives until queued deletion")
 await process_frame
 assert(not is_instance_valid(old) and old_texture.get_ref() == null, "Retired tree and texture are released")
 assert(runtime.loader.get_state() == fixture.merged)
 _assert_caption(runtime.current, expected)
 _click(expected.inside)
 assert(events.is_empty(), "Replacement retains hidden state")

 _write_document(path, fixture.invalid)
 var active: Control = runtime.current
 assert(not runtime.reload(), "Invalid candidate is rejected")
 assert(not runtime.loader.error.is_empty(), "Invalid candidate produces a diagnostic")
 assert(runtime.current == active)
 runtime.loader.set_state({"open": true, "gold": 13})
 _click(expected.inside)
 assert(events == [expected.newClick], "Previous tree still receives input after failure")
 assert(_find(active, "caption").text == "New 13", "Previous tree still binds after failure")
 var active_texture: WeakRef = weakref(_find(active, "art").get_node("UILImage").texture)
 runtime.free()
 assert(not is_instance_valid(active) and active_texture.get_ref() == null, "Runtime teardown releases the active tree")
 viewport.free()
 print("GH-4 AC-1: saved scene, replacement, merged state and rejected candidate passed")
 print("GH-4 AC-2: listeners, trees and textures released")
 quit()

func _write_document(path: String, document: Dictionary) -> void:
 var file := FileAccess.open(path, FileAccess.WRITE)
 assert(file != null)
 file.store_string(JSON.stringify(document))
 file.close()

func _find(tree: Control, id: String) -> Control:
 for child: Node in tree.get_children():
  if child.get_meta("uil_id", "") == id:
   return child
 return null

func _assert_caption(tree: Control, expected: Dictionary) -> void:
 var caption := _find(tree, "caption") as Label
 assert(caption != null and caption.text == expected.caption)
 var rect := caption.get_global_rect()
 var actual := [rect.position.x, rect.position.y, rect.size.x, rect.size.y]
 assert(actual == expected.captionRect, "Caption rectangle: %s, expected %s" % [actual, expected.captionRect])

func _click(point: Array) -> void:
 var event := InputEventMouseButton.new()
 event.button_index = MOUSE_BUTTON_LEFT
 event.position = Vector2(point[0], point[1])
 event.global_position = event.position
 event.pressed = true
 event.button_mask = MOUSE_BUTTON_MASK_LEFT
 viewport.push_input(event, true)
 var released := event.duplicate() as InputEventMouseButton
 released.pressed = false
 released.button_mask = 0
 viewport.push_input(released, true)
