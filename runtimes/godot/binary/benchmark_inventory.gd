extends SceneTree

const Workload = preload("benchmark_workload.gd")
const MODES = ["json", "binary", "native"]
const ORDERS = [
	["json", "binary", "native"], ["binary", "native", "json"], ["native", "json", "binary"],
	["native", "binary", "json"], ["binary", "json", "native"], ["json", "native", "binary"],
]
const WARMUPS = 5

var _viewport: SubViewport
var _workload = Workload.new()

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	var args = OS.get_cmdline_user_args()
	if args.size() != 3 or not args[0].is_absolute_path() or not args[1].is_absolute_path() or not args[2].is_valid_int() or int(args[2]) < 2 or int(args[2]) > 200:
		_abort("Usage: godot --path runtimes/godot --script res://binary/benchmark_inventory.gd -- <absolute asset root> <absolute new directory> <2 to 200 repetitions>")
		return
	if DisplayServer.get_name().to_lower() == "headless" or OS.get_static_memory_usage() <= 0:
		_abort("A rendering display driver and a debug build with memory tracking are required")
		return
	var asset_root = args[0]
	var repetitions = int(args[2])
	create_timer(60.0 + repetitions * 2.0).timeout.connect(
		func(): _abort("Timed out waiting for benchmark rendering")
	)
	var fixture = _workload.prepare(asset_root, args[1])
	if fixture.is_empty():
		_abort(_workload.error)
		return
	_viewport = SubViewport.new()
	_viewport.size = Workload.VIEWPORT_SIZE
	_viewport.disable_3d = true
	root.add_child(_viewport)
	var samples = {}
	for mode in MODES:
		samples[mode] = {"first_frame_usec": [], "static_memory_delta_bytes": []}
	var reference_frame: PackedByteArray
	var blocks := []
	for round_index in range(WARMUPS + repetitions):
		var order = ORDERS[(round_index - WARMUPS + ORDERS.size()) % ORDERS.size()]
		var block := []
		for mode in order:
			var result = await _measure(mode, fixture, asset_root)
			if result.is_empty():
				_abort("Measurement failed for %s: %s" % [mode, _workload.error])
				return
			var pixels = result.image.get_data()
			if reference_frame.is_empty():
				if not _has_inventory_pixels(result.image):
					_abort("The first viewport frame did not contain the inventory")
					return
				reference_frame = pixels
			elif reference_frame != pixels:
				_abort("First frame pixels differ for " + mode)
				return
			if round_index >= WARMUPS:
				samples[mode].first_frame_usec.append(result.usec)
				samples[mode].static_memory_delta_bytes.append(result.memory)
				block.append({"group": mode, "first_frame_usec": result.usec, "static_memory_delta_bytes": result.memory})
		if round_index >= WARMUPS:
			blocks.append(block)
	var summary = {}
	for mode in MODES:
		summary[mode] = {
			"artifact_bytes": fixture.bytes[mode],
			"first_frame_usec": _percentiles(samples[mode].first_frame_usec),
			"static_memory_delta_bytes": _percentiles(samples[mode].static_memory_delta_bytes),
		}
	var fingerprint = HashingContext.new()
	fingerprint.start(HashingContext.HASH_SHA256)
	fingerprint.update(reference_frame)
	print(JSON.stringify({
		"godot": Engine.get_version_info().string, "display": DisplayServer.get_name(),
		"rendering_method": RenderingServer.get_current_rendering_method(),
		"gpu": RenderingServer.get_video_adapter_name(), "graphics_api": RenderingServer.get_video_adapter_api_version(),
		"viewport": [Workload.VIEWPORT_SIZE.x, Workload.VIEWPORT_SIZE.y],
		"vsync": DisplayServer.window_get_vsync_mode(), "max_fps": Engine.max_fps,
		"warmups_per_mode": WARMUPS, "samples_per_mode": repetitions, "slots": fixture.state.size(),
		"shared_png_bytes": fixture.asset_bytes, "frame_sha256": fingerprint.finish().hex_encode(),
		"results": summary, "blocks": blocks,
	}))
	quit()

func _measure(mode: String, fixture: Dictionary, asset_root: String) -> Dictionary:
	await process_frame
	var memory_before = OS.get_static_memory_usage()
	var start = Time.get_ticks_usec()
	var built = _workload.build(mode, fixture, asset_root)
	if built.is_empty():
		return {}
	_viewport.add_child(built.tree)
	_viewport.render_target_update_mode = SubViewport.UPDATE_ONCE
	await RenderingServer.frame_post_draw
	var elapsed = Time.get_ticks_usec() - start
	var memory_delta = OS.get_static_memory_usage() - memory_before
	var image = _viewport.get_texture().get_image()
	built.tree.free()
	if image == null or image.get_size() != Workload.VIEWPORT_SIZE:
		return {}
	return {"usec": elapsed, "memory": memory_delta, "image": image}

func _has_inventory_pixels(image: Image) -> bool:
	if image.get_pixel(0, 0) != Color("#152235"):
		return false
	for x in range(132, 188):
		for y in range(36, 92):
			if image.get_pixel(x, y) != Color("#284364"):
				return true
	return false

func _percentiles(numbers: Array) -> Dictionary:
	numbers.sort()
	var p50 = int(ceil(numbers.size() * 0.5)) - 1
	var p95 = int(ceil(numbers.size() * 0.95)) - 1
	return {"min": numbers.front(), "p50": numbers[p50], "p95": numbers[p95], "max": numbers.back()}

func _abort(message: String) -> void:
	printerr(message)
	quit(1)
