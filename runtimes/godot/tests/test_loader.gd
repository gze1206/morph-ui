extends SceneTree
const Loader = preload("res://uil_loader.gd")
func _initialize() -> void:
 var loader = Loader.new()
 var document = {"version": 1, "name": "test", "viewport": {"width": 100, "height": 100}, "root": {"id": "root", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 100, "height": 100}, "children": [{"id": "a/b", "kind": "label", "text": "안녕", "layout": {"x": 1, "y": 2, "width": 30, "height": 20}}]}}
 var root = loader.load_document(document)
 assert(root != null and root.get_child(0).get_meta("uil_id") == "a/b")
 root.free()
 document.root.children = [{"id": "bar", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 100, "height": 10}, "bind": {"width": "hp", "visible": "open"}, "children": [{"id": "gold", "kind": "label", "text": "base", "layout": {"x": 0, "y": 0, "width": 50, "height": 10}, "bind": {"text": "골드 {gold} G {missing}"}}]}]
 root = loader.load_document(document)
 var bar = root.get_child(0)
 var label = bar.get_child(0)
 assert(label.text == "골드  G ")
 assert(bar.size.x == 100 and bar.visible)
 loader.set_state({"gold": 42, "hp": 0.5, "open": false})
 assert(label.text == "골드 42 G ")
 assert(bar.size.x == 50 and not bar.visible)
 loader.set_state({"hp": 2, "open": "yes"})
 assert(bar.size.x == 100 and bar.visible and label.text == "골드 42 G ")
 assert(loader.get_state().gold == 42)
 root.free()
 root = loader.load_document(document)
 assert(root.get_child(0).get_child(0).text == "골드 42 G ")
 assert(root.get_child(0).visible and root.get_child(0).size.x == 100)
 root.free()
 document.root.children = [{"id": "clip", "kind": "panel", "style": {"clip": true}, "layout": {"x": 0, "y": 0, "width": 10, "height": 10}}]
 root = loader.load_document(document)
 assert(root.get_child(0).clip_contents)
 root.free()
 document.root.children[0].style.clip = "yes"
 assert(loader.load_document(document) == null)
 document.root.children = [{"id": "bad", "kind": "label", "text": "x", "layout": {"x": 0, "y": 0, "width": 1, "height": 1}}]
 document.root.children[0].erase("text")
 assert(loader.load_document(document) == null)
 print("UIL tests passed")
 quit()
