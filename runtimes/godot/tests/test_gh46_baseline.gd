extends SceneTree

const Loader = preload("res://uil_loader.gd")
const FIXTURE = "res://../../tests/fixtures/phase2/wrappers.json"
const POINTS = [[7, 11], [16, 15], [32, 15], [34, 15], [16, 32]]

var viewport := SubViewport.new()
var events: Array = []

func _initialize() -> void:
 create_timer(10.0).timeout.connect(func(): quit(1))
 call_deferred("_run")

func _run() -> void:
 var fixture: Dictionary = JSON.parse_string(FileAccess.get_file_as_string(FIXTURE))
 viewport.size = Vector2i(fixture.viewport.width, fixture.viewport.height)
 root.add_child(viewport)
 var loader := Loader.new()
 loader.uil_event.connect(func(event: String, id: String): events.append({"id": id, "event": event}))
 var tree := loader.load_document(fixture)
 if tree == null:
  push_error(loader.error)
  quit(1)
  return
 viewport.add_child(tree)
 await process_frame
 var visible := _hits()
 loader.set_state({"open": false})
 var hidden := _hits()
 print("GH46_OBSERVATION=" + JSON.stringify({"visible": visible, "hidden": hidden}))
 tree.free()
 viewport.free()
 quit()

func _hits() -> Array:
 var result: Array = []
 for point in POINTS:
  events.clear()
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
  result.append(null if events.is_empty() else events[0])
 return result
