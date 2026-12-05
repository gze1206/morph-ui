@tool
extends RefCounted

const Loader = preload("../../uil_loader.gd")

func save_scene(json: String, target: String, asset_base: String) -> String:
	var parser := JSON.new()
	if parser.parse(json) != OK:
		return "Invalid JSON at line %d: %s" % [parser.get_error_line(), parser.get_error_message()]
	var loader := Loader.new()
	loader.asset_base = asset_base
	var root: Control = loader.load_document(parser.data, true)
	if root == null:
		return loader.error
	var pending := root.get_children()
	while not pending.is_empty():
		var node: Node = pending.pop_back()
		node.owner = root
		pending.append_array(node.get_children())
	var packed := PackedScene.new()
	var result := packed.pack(root)
	root.free()
	if result != OK:
		return "Could not pack scene: " + error_string(result)
	result = ResourceSaver.save(packed, target)
	if result != OK:
		return "Could not save scene: " + error_string(result)
	return ""
