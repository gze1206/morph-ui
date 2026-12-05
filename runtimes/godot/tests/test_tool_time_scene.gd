extends SceneTree

const PLUGIN := "res://addons/morph_uil_scene/plugin.cfg"
const EXPORTER := "res://addons/morph_uil_scene/scene_exporter.gd"

func _initialize() -> void:
	call_deferred("_run")

# GH-2 AC-1
func _run() -> void:
	var config := ConfigFile.new()
	if config.load(PLUGIN) != OK:
		push_error("GH-2 AC-1: the Godot editor tool is unavailable")
		quit(1)
		return
	var script_path := PLUGIN.get_base_dir().path_join(config.get_value("plugin", "script"))
	if not ResourceLoader.load(script_path, "Script", ResourceLoader.CACHE_MODE_IGNORE).can_instantiate():
		push_error("GH-2 AC-1: the editor plugin could not be loaded")
		quit(1)
		return
	var exporter = load(EXPORTER).new()
	var target := "user://morph-uil-%d.tscn" % OS.get_process_id()
	var doc := _document([])
	var result: String = exporter.save_scene(JSON.stringify(doc), target, "res://")
	assert(result.is_empty(), result)
	assert(not exporter.save_scene("{", target, "res://").is_empty())
	assert(not exporter.save_scene("{}", target, "res://").is_empty())
	var scene := ResourceLoader.load(target, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
	DirAccess.remove_absolute(target)
	var control := scene.instantiate()
	assert(control is ColorRect and control.name == "screen" and control.size == Vector2(128, 96))
	control.free()
	print("GH-2 AC-1: editor tool, save, and reopen passed")
	if not _verify_declarations(exporter, target):
		quit(1)
		return
	quit()

# GH-2 AC-2
func _verify_declarations(exporter, target: String) -> bool:
	var bindings := {"text": "Gold {amount}", "width": "ratio", "visible": "shown", "image": "icon"}
	var children := [
		{"id": "bag/item", "kind": "button", "text": "Item", "layout": _layout(),
		 "events": {"click": "equip"}, "bind": bindings,
		 "style": {"image": "sword.png", "imageSlice": [2, 3, 4, 5]}},
		{"id": "bag:item", "kind": "label", "text": "Second", "layout": _layout()},
	]
	var assets := ProjectSettings.globalize_path("res://../../games/assets/items")
	var result: String = exporter.save_scene(JSON.stringify(_document(children)), target, assets)
	assert(result.is_empty(), result)
	var scene := ResourceLoader.load(target, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
	DirAccess.remove_absolute(target)
	var control := scene.instantiate()
	var button := control.get_child(0) as Button
	var label := control.get_child(1) as Label
	var patch := button.get_node("UILImage") as NinePatchRect
	assert(button.get_meta("uil_id") == "bag/item" and label.get_meta("uil_id") == "bag:item")
	var source := Image.load_from_file(assets.path_join("sword.png"))
	assert(patch.texture.get_image().get_data() == source.get_data())
	assert([patch.patch_margin_left, patch.patch_margin_top, patch.patch_margin_right, patch.patch_margin_bottom] == [2, 3, 4, 5])
	assert(button.get_node("UILText/Label") is Label)
	var declarations_match: bool = (
		button.get_meta("uil_click", "") == "equip"
		and button.get_meta("uil_binding", {}).get("bind") == bindings
	)
	control.free()
	if not declarations_match:
		push_error("GH-2 AC-2: saved click and binding declarations are missing or differ")
		return false
	print("GH-2 AC-2: order, IDs, assets, and declarations survived reopening")
	return true

func _document(children: Array) -> Dictionary:
	return {
		"version": 1, "name": "Tool-time test", "viewport": {"width": 128, "height": 96},
		"root": {"id": "screen", "kind": "panel", "layout": _layout(), "children": children},
	}

func _layout() -> Dictionary:
	return {"x": 0, "y": 0, "width": 128, "height": 96}
