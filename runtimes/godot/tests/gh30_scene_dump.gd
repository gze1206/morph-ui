extends SceneTree

const Exporter = preload("res://addons/morph_uil_scene/scene_exporter.gd")

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	var fixture := ProjectSettings.globalize_path("res://../../tests/fixtures/uil-v1/behavior.json")
	var directory := DirAccess.create_temp("gh30-scene-evidence")
	if directory == null:
		push_error("Could not create a temporary scene directory")
		quit(1)
		return
	var target := directory.get_current_dir().path_join("scene.tscn")
	var error: String = Exporter.new().save_scene(FileAccess.get_file_as_string(fixture), target, ProjectSettings.globalize_path("res://../../games/assets"))
	if not error.is_empty():
		if FileAccess.file_exists(target):
			DirAccess.remove_absolute(target)
		push_error(error)
		quit(1)
		return
	var scene := ResourceLoader.load(target, "PackedScene", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
	DirAccess.remove_absolute(target)
	if scene == null:
		quit(1)
		return
	var instance := scene.instantiate()
	root.add_child(instance)
	await process_frame
	_dump(instance, 0)
	instance.free()
	quit()

func _dump(node: Node, depth: int) -> void:
	if node is Control:
		print("  ".repeat(depth), node.get_class(), " id=", node.get_meta("uil_id", ""), " position=", node.position, " size=", node.size)
	for child in node.get_children():
		_dump(child, depth + 1)
