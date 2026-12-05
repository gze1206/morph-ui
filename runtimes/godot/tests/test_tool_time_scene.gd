extends SceneTree

const PLUGIN := "res://addons/morph_uil_scene/plugin.cfg"
const EXPORTER := "res://addons/morph_uil_scene/scene_exporter.gd"
const Loader := preload("res://uil_loader.gd")

func _initialize() -> void:
	create_timer(10.0).timeout.connect(func(): quit(1))
	call_deferred("_run")

# GH-2 AC-1
func _run() -> void:
	if not _verify_editor():
		quit(1)
		return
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
	if not _verify_instances(exporter, target):
		quit(1)
		return
	quit()

# GH-2 AC-1
func _verify_editor() -> bool:
	var temp := DirAccess.create_temp("morph-uil-editor")
	if temp == null:
		push_error("GH-2 AC-1: could not create an editor test project")
		return false
	var addon := "addons/morph_uil_scene"
	assert(temp.make_dir_recursive(addon) == OK)
	var files := {
		"res://uil_loader.gd": "uil_loader.gd",
		"res://tests/editor/scene_regeneration.gd": addon.path_join("scene_regeneration.gd"),
		"res://".path_join(addon).path_join("editor_plugin.gd"): addon.path_join("editor_plugin.gd"),
		EXPORTER: addon.path_join("scene_exporter.gd"),
	}
	for source: String in files:
		assert(DirAccess.copy_absolute(source, temp.get_current_dir().path_join(files[source])) == OK)
	var config := ConfigFile.new()
	assert(config.load(PLUGIN) == OK)
	config.set_value("plugin", "script", "scene_regeneration.gd")
	assert(config.save(temp.get_current_dir().path_join(addon).path_join("plugin.cfg")) == OK)
	var project := FileAccess.open(temp.get_current_dir().path_join("project.godot"), FileAccess.WRITE)
	assert(project != null)
	project.store_string('config_version=5\n[application]\nconfig/name="UIL Scene Regression"\n')
	project.store_string('[rendering]\nrenderer/rendering_method="gl_compatibility"\n')
	project.store_string('[editor_plugins]\nenabled=PackedStringArray("' + PLUGIN + '")\n')
	project.close()
	var output := []
	var result := OS.execute(OS.get_executable_path(), [
		"--headless", "--editor", "--path", temp.get_current_dir(), "--quit-after", "600", "--max-fps", "60",
	], output, true)
	var log_text: String = output[0] if not output.is_empty() else ""
	if result != 0 or not log_text.contains("GH-2 AC-1: editor saved and refreshed a generated scene"):
		push_error("GH-2 AC-1: editor regression failed\n" + log_text)
		return false
	print("GH-2 AC-1: editor saved and refreshed a generated scene")
	return true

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

# GH-2 AC-3
func _verify_instances(exporter, target: String) -> bool:
	var left_loader = Loader.new()
	var right_loader = Loader.new()
	if not left_loader.has_method("bind_scene"):
		push_error("GH-2 AC-3: the loader cannot connect a saved scene instance")
		return false
	var assets := ProjectSettings.globalize_path("res://../../games/assets/items")
	var children := [
		{"id": "item/open", "kind": "button", "text": "Item", "layout": _layout(),
		 "events": {"click": "equip"}, "bind": {"text": "Gold {amount}"}},
		{"id": "image", "kind": "panel", "layout": _layout(),
		 "style": {"image": "sword.png", "imageSlice": [2, 3, 4, 5]},
		 "bind": {"width": "ratio", "visible": "shown", "image": "icon"},
		 "children": [{"id": "foreground", "kind": "label", "text": "Foreground", "layout": _layout()}]},
		{"id": "without/static", "kind": "panel", "layout": _layout(), "bind": {"image": "icon"},
		 "children": [{"id": "UILImage", "kind": "label", "text": "Keep me", "layout": _layout()}]},
	]
	var result: String = exporter.save_scene(JSON.stringify(_document(children)), target, assets)
	assert(result.is_empty(), result)
	var scene := ResourceLoader.load(target, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
	DirAccess.remove_absolute(target)
	var left := scene.instantiate()
	var right := scene.instantiate()
	root.add_child(left)
	root.add_child(right)
	left_loader.asset_base = assets
	right_loader.asset_base = assets
	var left_events := []
	var right_events := []
	left_loader.uil_event.connect(func(event, id): left_events.append([event, id]))
	right_loader.uil_event.connect(func(event, id): right_events.append([event, id]))
	var left_button := left.get_child(0) as Button
	var right_button := right.get_child(0) as Button
	var original_binding: Dictionary = left_button.get_meta("uil_binding")
	left_button.set_meta("uil_binding", {})
	assert(not left_loader.bind_scene(left))
	assert(not left_loader.bind_scene(left) and not left_loader.error.is_empty(), "A malformed declaration must fail on retry")
	left_button.pressed.emit()
	assert(left_events.is_empty())
	left_button.set_meta("uil_binding", original_binding)
	assert(left_loader.bind_scene(left))
	assert(right_loader.bind_scene(right))
	assert(left_loader.bind_scene(left))
	left_button.pressed.emit()
	assert(left_events == [["equip", "item/open"]] and right_events.is_empty())
	right_button.pressed.emit()
	assert(left_events.size() == 1 and right_events == [["equip", "item/open"]])
	left_loader.set_state({"amount": 7, "ratio": 0.5, "shown": false, "icon": "potion.png"})
	right_loader.set_state({"amount": 18})
	assert(left_button.text == "Gold 7" and right_button.text == "Gold 18")
	assert(left_button.get_node("UILText/Label").text == left_button.text)
	var left_panel := left.get_child(1) as Control
	var right_panel := right.get_child(1) as Control
	assert(left_panel.size.x == 64 and not left_panel.visible)
	assert(right_panel.size.x == 128 and right_panel.visible)
	var left_image: NinePatchRect = left_panel.get_node("UILImage")
	var right_image: NinePatchRect = right_panel.get_node("UILImage")
	assert(left_image.get_index() == right_image.get_index(), "A bound background must stay behind logical children")
	assert(left_image.texture.get_image().get_data() == Image.load_from_file(assets.path_join("potion.png")).get_data())
	var independent_image := left.get_child(2)
	assert(independent_image.get_node("UILImage") is Label)
	assert(independent_image.get_child_count() == 2)
	var fallback := right_image.texture.get_image().get_data()
	left_loader.asset_base = "res://"
	left_loader.set_state({"icon": "missing.png"})
	assert(left_panel.get_node("UILImage").texture.get_image().get_data() == fallback)
	assert(left_panel.get_node("UILImage").get_index() == right_image.get_index())
	assert(independent_image.get_child_count() == 1)
	assert(independent_image.get_node("UILImage") is Label)
	left.free()
	right.free()
	print("GH-2 AC-3: scene instances handled clicks and state independently")
	return true

func _document(children: Array) -> Dictionary:
	return {
		"version": 1, "name": "Tool-time test", "viewport": {"width": 128, "height": 96},
		"root": {"id": "screen", "kind": "panel", "layout": _layout(), "children": children},
	}

func _layout() -> Dictionary:
	return {"x": 0, "y": 0, "width": 128, "height": 96}
