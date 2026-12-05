extends SceneTree
const Main = preload("res://main.gd")
func _initialize() -> void:
 var path = "user://reload-test.json"
 var document = {"version": 1, "name": "test", "viewport": {"width": 100, "height": 100}, "root": {"id": "root", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 100, "height": 100}, "children": [{"id": "label", "kind": "label", "text": "", "layout": {"x": 0, "y": 0, "width": 100, "height": 20}, "bind": {"text": "{gold}"}}]}}
 var file = FileAccess.open(path, FileAccess.WRITE)
 file.store_string(JSON.stringify(document))
 file.close()
 var main = Main.new()
 main.path = path
 main.status = Label.new()
 main.add_child(main.status)
 assert(main.reload())
 main.loader.set_state({"gold": 77})
 assert(main.reload())
 assert(main.current.get_child(0).text == "77")
 main.free()
 DirAccess.remove_absolute(ProjectSettings.globalize_path(path))
 print("UIL reload test passed")
 quit()
