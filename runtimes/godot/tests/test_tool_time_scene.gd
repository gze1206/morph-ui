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
	quit()

func _document(children: Array) -> Dictionary:
	return {
		"version": 1, "name": "Tool-time test", "viewport": {"width": 128, "height": 96},
		"root": {"id": "screen", "kind": "panel", "layout": _layout(), "children": children},
	}

func _layout() -> Dictionary:
	return {"x": 0, "y": 0, "width": 128, "height": 96}
