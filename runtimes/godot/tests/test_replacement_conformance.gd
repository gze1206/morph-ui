extends SceneTree

const Main = preload("res://main.gd")
const Loader = preload("res://uil_loader.gd")
const Exporter = preload("res://addons/morph_uil_scene/scene_exporter.gd")
const FIXTURE = "res://../../tests/fixtures/uil-v1/replacement.json"
const ASSETS = "res://../../games/assets"

var viewport := SubViewport.new()

class WarningLog:
 extends Logger
 var warnings: Array[String] = []

 func _log_error(_function: String, _file: String, _line: int, code: String, rationale: String,
   _editor_notify: bool, error_type: int, _script_backtraces: Array[ScriptBacktrace]) -> void:
  if error_type == Logger.ERROR_TYPE_WARNING:
   warnings.append(rationale if not rationale.is_empty() else code)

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
 var log := WarningLog.new()
 OS.add_logger(log)
 var events: Array = []
 var receive := func(event: String, id: String): events.append({"id": id, "event": event})

 var exporter := Exporter.new()
 var export_error := exporter.save_scene(JSON.stringify(fixture.after), scene_path, asset_base)
 assert(export_error.is_empty(), export_error)
 var packed := ResourceLoader.load(scene_path, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
 var saved := packed.instantiate() as Control
 packed = null
 var saved_loader := Loader.new()
 saved_loader.asset_base = asset_base
 saved_loader.set_state(fixture.merged)
 saved_loader.set_state({"open": true, "art": expected.missingArt})
 saved_loader.uil_event.connect(receive)
 assert(saved_loader.bind_scene(saved), saved_loader.error)
 viewport.add_child(saved)
 await process_frame
 assert(_caption_matches(saved, expected), "Saved caption matches fixture")
 _click(expected.inside)
 assert(events == [expected.newClick], "Saved scene accepts input inside the clip")
 events.clear()
 _click(expected.edge)
 assert(events.is_empty(), "Saved scene rejects input on the clip's right edge")
 _click(expected.outside)
 assert(events.is_empty(), "Saved scene rejects input outside the clip")
 assert(_bound_clip_matches(saved_loader, expected, events), "Saved scene updates the clip after a width binding")
 # GH-4 AC-3
 assert(_has_fallback(saved, asset_base, expected), "Saved scene uses image and background fallbacks")
 var unsupported := "UIL event '%s' is unsupported on node '%s'" % [expected.unsupported.event, expected.unsupported.id]
 assert(log.warnings.has(unsupported), "Saved scene emits unsupported event diagnostic")
 assert(log.warnings.has("UIL bound image could not be loaded: " + expected.missingArt))
 assert(log.warnings.has("UIL image could not be loaded: " + expected.missingArt))
 # GH-4 AC-2
 var saved_art := _find(saved, "art")
 var saved_texture: WeakRef = weakref(saved_art.get_node("UILImage").texture)
 saved_loader.set_state({"art": expected.lateArt})
 assert(saved_art.get_node("UILImage").texture != saved_texture.get_ref(), "Bound image replaces the packed fallback")
 saved_loader.set_state({"art": expected.missingArt})
 assert(saved_art.get_node("UILImage").texture == saved_texture.get_ref(), "Packed fallback is available while the scene lives")
 log.warnings.clear()
 events.clear()
 saved.free()
 assert(saved_texture.get_ref() == null, "Packed texture is released while the saved scene's loader still lives")
 assert(saved_loader.get_state().art == expected.missingArt)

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
 assert(_caption_matches(runtime.current, expected), "Mounted caption matches fixture")
 _click(expected.inside)
 assert(events.is_empty(), "Replacement retains hidden state")

 _write_document(path, fixture.invalid)
 var active: Control = runtime.current
 assert(not runtime.reload(), "Invalid candidate is rejected")
 assert(not runtime.loader.error.is_empty(), "Invalid candidate produces a diagnostic")
 assert(runtime.current == active)
 for test_case: Dictionary in fixture.invalidEvents:
  var candidate: Dictionary = fixture.before.duplicate(true)
  candidate.root.children[1].events = test_case.events
  _write_document(path, candidate)
  assert(not runtime.reload(), "Invalid candidate is rejected: " + test_case.name)
  assert(runtime.loader.error == test_case.godotError)
  assert(runtime.current == active and runtime.loader.get_state() == fixture.merged)
 runtime.loader.set_state({"open": true, "gold": 13, "art": expected.missingArt})
 _click(expected.inside)
 assert(events == [expected.newClick], "Previous tree still receives input after failure")
 events.clear()
 _click(expected.edge)
 assert(events.is_empty(), "Runtime rejects input on the clip's right edge")
 _click(expected.outside)
 assert(events.is_empty(), "Runtime rejects input outside the clip")
 assert(_bound_clip_matches(runtime.loader, expected, events), "Runtime updates the clip after a width binding")
 assert(_find(active, "caption").text == "New 13", "Previous tree still binds after failure")
 assert(_has_fallback(active, asset_base, expected), "Runtime uses image and background fallbacks")
 assert(log.warnings.has(unsupported), "Runtime emits unsupported event diagnostic")
 assert(log.warnings.has("UIL bound image could not be loaded: " + expected.missingArt))
 assert(log.warnings.has("UIL image could not be loaded: " + expected.missingArt))
 var active_texture: WeakRef = weakref(_find(active, "art").get_node("UILImage").texture)
 runtime.free()
 OS.remove_logger(log)
 assert(not is_instance_valid(active) and active_texture.get_ref() == null, "Runtime teardown releases the active tree")
 viewport.free()
 print("GH-4 AC-1: saved scene, replacement, merged state and rejected candidate passed")
 print("GH-4 AC-2: listeners, trees and textures released")
 print("GH-4 AC-3: image fallbacks, clipped input and unsupported event diagnostic passed")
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

func _caption_matches(tree: Control, expected: Dictionary) -> bool:
 var caption := _find(tree, "caption") as Label
 if caption == null or caption.text != expected.caption:
  return false
 var rect := caption.get_global_rect()
 return [rect.position.x, rect.position.y, rect.size.x, rect.size.y] == expected.captionRect

func _has_fallback(tree: Control, asset_base: String, expected: Dictionary) -> bool:
 var fallback := _find(tree, "art").get_node_or_null("UILImage") as TextureRect
 var missing := _find(tree, expected.unsupported.id) as ColorRect
 var source := Image.load_from_file(asset_base.path_join(expected.fallbackArt))
 return (fallback != null and fallback.texture.get_image().get_data() == source.get_data()
   and missing.get_node_or_null("UILImage") == null and missing.color == Color(expected.background))

func _bound_clip_matches(loader: RefCounted, expected: Dictionary, events: Array) -> bool:
 loader.set_state({"clipWidth": expected.narrowWidth})
 _click(expected.inside)
 var outside_blocked := events.is_empty()
 _click(expected.narrowInside)
 var inside_allowed := events == [expected.newClick]
 events.clear()
 loader.set_state({"clipWidth": 1})
 _click(expected.inside)
 var expanded_allowed := events == [expected.newClick]
 events.clear()
 return outside_blocked and inside_allowed and expanded_allowed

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
