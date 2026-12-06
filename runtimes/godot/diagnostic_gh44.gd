extends SceneTree

const Loader = preload("res://uil_loader.gd")
const Binary = preload("res://binary/uil_binary.gd")
const ImageCheck = preload("res://benchmark_image_check.gd")
const WARMUPS := 4

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 5 or not args[4].is_valid_int() or int(args[4]) < 2 or int(args[4]) > 200:
		_fail("Expected fixture root, asset root, atlas directory, binary directory and repetitions")
		return
	if DisplayServer.get_name().to_lower() == "headless":
		_fail("A graphical display is required")
		return
	create_timer(180.0).timeout.connect(func(): _fail("Timed out waiting for Godot frames"))
	var cases: Array = _json(args[0].path_join("phase2/cases.json")).cases
	var sequences: Array = _json(args[0].path_join("phase2/replay.json")).sequences
	var workloads := {}
	for item in cases:
		var id: String = item.id
		if id not in ["inventory-24"]:
			continue
		var sequence: Dictionary = sequences.filter(func(value): return value.initial == id)[0]
		var viewport := SubViewport.new()
		viewport.size = Vector2i(int(item.viewport[0]), int(item.viewport[1]))
		viewport.disable_3d = true
		root.add_child(viewport)
		var source := args[0].path_join(item.source)
		for pass_name in ["atlas"]:
			var paths := {"pass-off": source, "pass-on": source if pass_name == "atlas" else args[3].path_join(id + ".muil")}
			var blocks := []
			var conformant: Variant = null
			for block in range(0, 1):
				var order := ["pass-off", "pass-on"] if block % 2 == 0 else ["pass-on", "pass-off"]
				var samples := []
				for group in order:
					var atlas := args[2] if pass_name == "atlas" and group == "pass-on" else ""
					var binary: bool = pass_name == "binary" and group == "pass-on"
					var sample: Dictionary = await _measure(viewport, paths[group], sequence.steps, args[1], atlas, binary, args[3])
					if sample.status != "ok":
						_fail(str(sample.reason))
						return
					samples.append(sample)
				if block >= 0:
					blocks.append({"order": order, "samples": samples})
					if samples.all(func(sample): return sample.status == "ok"):
						conformant = conformant != false and _equivalent(samples)
			workloads[pass_name + "-" + id] = {"conformant": conformant, "blocks": blocks}
		viewport.free()
	print("MORPH_BENCHMARK " + JSON.stringify({"workloads": workloads, "environment": {
		"version": Engine.get_version_info().string, "gpu": RenderingServer.get_video_adapter_name(),
		"renderer": RenderingServer.get_current_rendering_method(), "api": RenderingServer.get_video_adapter_api_version(),
		"vsync": DisplayServer.window_get_vsync_mode(), "maxFps": Engine.max_fps, "warmups": 0,
	}}))
	quit()

func _measure(viewport: SubViewport, path: String, steps: Array, assets: String, atlas: String, binary: bool, output: String) -> Dictionary:
	await process_frame
	var state: Dictionary = steps[0].patch.duplicate()
	var loader = Loader.new()
	var codec = Binary.new()
	var memory := OS.get_static_memory_usage()
	var start := Time.get_ticks_usec()
	var bytes: PackedByteArray = codec.read_file(path)
	if not codec.error.is_empty():
		return {"status": "failed", "reason": codec.error}
	loader.set_state(state)
	var tree: Control
	if binary:
		tree = codec.build(bytes, loader, assets)
	elif loader.configure_atlas(assets, atlas):
		tree = loader.load_document(JSON.parse_string(bytes.get_string_from_utf8()))
	if tree == null:
		return {"status": "failed", "reason": loader.error + codec.error}
	var prepared := Time.get_ticks_usec()
	viewport.add_child(tree)
	viewport.render_target_update_mode = SubViewport.UPDATE_ONCE
	await RenderingServer.frame_pre_draw
	var frame_start := Time.get_ticks_usec()
	await RenderingServer.frame_post_draw
	var frame_end := Time.get_ticks_usec()
	var delta := OS.get_static_memory_usage() - memory
	var frame := viewport.get_texture().get_image()
	var destination := output.path_join("original.png" if atlas.is_empty() else "atlas.png")
	if frame.save_png(destination) != OK:
		tree.free()
		return {"status": "failed", "reason": "Could not save frame: " + destination}
	var fingerprint := HashingContext.new()
	fingerprint.start(HashingContext.HASH_SHA256)
	fingerprint.update(frame.get_data())
	var observations: Array = _replay(viewport, tree, loader, state, steps, assets)
	tree.free()
	return {"status": "ok", "frameSha256": fingerprint.finish().hex_encode(), "replay": observations, "metrics": {
		"prepare-ms": (prepared - start) / 1000.0, "first-draw-ms": (frame_end - start) / 1000.0,
		"frame-ms": (frame_end - frame_start) / 1000.0, "static-memory-delta-b": delta,
	}}

func _replay(viewport: SubViewport, tree: Control, loader: RefCounted, state: Dictionary, steps: Array, assets: String) -> Array:
	var events := []
	loader.uil_event.connect(func(event, id): events.append({"id": id, "event": event}))
	var nodes := {}
	_index(tree, nodes)
	var observations := []
	for step in steps:
		if step.action == "state":
			state.merge(step.patch, true)
			loader.set_state(state)
			for expected in step.expect.bindings:
				var control: Control = nodes.get(expected.id)
				var observed: Variant = null
				if control != null:
					if expected.field == "text": observed = control.text
				var ok: bool = observed == expected.value
				if expected.field == "image":
					ok = ImageCheck.new().matches(control, expected.value, assets)
					observed = expected.value if ok else "image mismatch"
				observations.append({"id": expected.id, "field": expected.field, "value": observed, "ok": ok})
		if step.action == "click":
			events.clear()
			var input := InputEventMouseButton.new()
			input.position = Vector2(step.point[0], step.point[1])
			input.button_index = MOUSE_BUTTON_LEFT
			input.pressed = true
			viewport.push_input(input, true)
			var release := input.duplicate() as InputEventMouseButton
			release.pressed = false
			viewport.push_input(release, true)
			observations.append({"point": step.point, "events": events.duplicate(), "ok": events == step.expect.events})
	return observations

func _index(node: Node, nodes: Dictionary) -> void:
	if node.has_meta("uil_id"):
		nodes[node.get_meta("uil_id")] = node
	for child in node.get_children():
		_index(child, nodes)

func _equivalent(samples: Array) -> bool:
	return samples.all(func(sample):
		return sample.replay.all(func(observation): return observation.ok)
	) and samples[0].frameSha256 == samples[1].frameSha256

func _json(path: String) -> Variant:
	return JSON.parse_string(FileAccess.get_file_as_string(path))

func _fail(message: String) -> void:
	printerr(message)
	quit(1)
