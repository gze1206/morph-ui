extends SceneTree

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	# GH-9 AC-3
	var path = "res://binary/benchmark_workload.gd"
	if not ResourceLoader.exists(path):
		_fail("GH-9 AC-3: matched JSON, binary and native workloads are unavailable")
		return
	var workload = load(path).new()
	var assets = ProjectSettings.globalize_path("res://../../games/assets").simplify_path()
	var directory = OS.get_temp_dir().path_join("morph-binary-benchmark-test-%d-%d" % [OS.get_process_id(), Time.get_ticks_usec()])
	var result = workload.prepare(assets, directory)
	if result.is_empty():
		_fail("GH-9 AC-3: could not prepare the three workloads: " + workload.error)
		return
	var failure = _verify_workload(workload, result, assets)
	for file in DirAccess.get_files_at(directory):
		DirAccess.remove_absolute(directory.path_join(file))
	DirAccess.remove_absolute(directory)
	if not failure.is_empty():
		_fail("GH-9 AC-3: " + failure)
		return
	print("GH-9 AC-3: matched 24-slot artifacts and three build paths passed")
	quit()

func _verify_workload(workload, fixture: Dictionary, assets: String) -> String:
	if fixture.state.size() != 24 or fixture.bytes.size() != 3 or fixture.asset_bytes <= 0:
		return "missing input state or artifact sizes"
	var json = JSON.parse_string(FileAccess.get_file_as_string(fixture.json))
	if json.root.children.size() != 24:
		return "expected 24 slots"
	for mode in ["json", "binary", "native"]:
		var built = workload.build(mode, fixture, assets)
		if built.is_empty():
			return "could not build %s: %s" % [mode, workload.error]
		var child_count = built.tree.get_child_count()
		built.tree.free()
		if child_count != (0 if mode == "native" else 24) or fixture.bytes[mode] <= 0:
			return "unexpected scene shape or artifact size in " + mode
	return ""

func _fail(message: String) -> void:
	printerr(message)
	quit(1)
