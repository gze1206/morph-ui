extends SceneTree
const Loader = preload("res://uil_loader.gd")
func _initialize() -> void:
 var loader = Loader.new()
 loader.asset_base = ProjectSettings.globalize_path("res://../../games/assets/items")
 var doc = {"version":1,"name":"test","viewport":{"width":64,"height":64},"root":{"id":"root","kind":"panel","layout":{"x":0,"y":0,"width":64,"height":64},"style":{"image":"sword.png"},"bind":{"image":"icon"}}}
 var tree = loader.load_document(doc)
 assert(tree != null and tree.get_node_or_null("UILImage") != null)
 var old = tree.get_node("UILImage")
 loader.set_state({"icon":"potion.png"})
 assert(tree.get_node_or_null("UILImage") != null and tree.get_node("UILImage") != old)
 loader.set_state({"icon":"missing.png"})
 assert(tree.get_node_or_null("UILImage") != null)
 loader.set_state({"icon":""})
 assert(tree.get_node_or_null("UILImage") != null)
 tree.free()
 print("[test] bind.image passed")
 quit()
