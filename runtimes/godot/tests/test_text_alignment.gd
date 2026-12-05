extends SceneTree
const Loader = preload("res://uil_loader.gd")
func _initialize() -> void:
 call_deferred("run_test")

func run_test() -> void:
 var loader = Loader.new()
 loader.asset_base = ProjectSettings.globalize_path("res://../../games/assets/ui")
 var doc = {"version":1,"name":"align","viewport":{"width":300,"height":150},"root":{"id":"root","kind":"panel","layout":{"x":0,"y":0,"width":300,"height":150},"children":[{"id":"button","kind":"button","text":"가방","layout":{"x":0,"y":0,"width":300,"height":150},"style":{"image":"button.png","imageSlice":[75,65,75,65]},"bind":{"text":"{caption}"}},{"id":"label","kind":"label","text":"gold","layout":{"x":0,"y":0,"width":100,"height":30}}]}}
 var root = loader.load_document(doc)
 assert(root != null)
 get_root().add_child(root)
 await process_frame
 var button = root.get_child(0)
 var box = button.get_node("UILText")
 var text = box.get_node("Label")
 assert(text.horizontal_alignment == HORIZONTAL_ALIGNMENT_CENTER and text.vertical_alignment == VERTICAL_ALIGNMENT_CENTER)
 assert(box.offset_left == 75 and box.offset_right == -75 and box.offset_top == 65 and box.offset_bottom == -65)
 assert(text.clip_text and box.clip_contents)
 loader.set_state({"caption": "새 이름"})
 assert(text.text == "새 이름" and button.text == "새 이름")
 assert(is_equal_approx(box.size.x, 150.0) and is_equal_approx(box.size.y, 20.0))
 var label = root.get_child(1)
 assert(label.horizontal_alignment == HORIZONTAL_ALIGNMENT_LEFT and label.vertical_alignment == VERTICAL_ALIGNMENT_TOP)
 doc.root.children[0].style.textAlign = "right"
 doc.root.children[0].style.verticalAlign = "bottom"
 var next = loader.load_document(doc)
 var text2 = next.get_child(0).get_node("UILText/Label")
 assert(text2.horizontal_alignment == HORIZONTAL_ALIGNMENT_RIGHT and text2.vertical_alignment == VERTICAL_ALIGNMENT_BOTTOM)
 root.free()
 next.free()
 print("[test] text alignment passed")
 quit()
