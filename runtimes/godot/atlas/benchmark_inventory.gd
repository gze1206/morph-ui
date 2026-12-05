extends SceneTree

const Catalog = preload("asset_catalog.gd")
const Loader = preload("res://uil_loader.gd")
const WARMUPS = 5
const ITEM_COUNT = 24

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	var args = OS.get_cmdline_user_args()
	if args.size() != 4 or not args[3].is_valid_int() or int(args[3]) < 2:
		_abort("Usage: godot --headless --path runtimes/godot --script res://atlas/benchmark_inventory.gd -- <asset root> <atlas directory> <24-slot UIL fixture> <repetitions>")
		return
	var asset_root = args[0]
	var atlas_dir = args[1]
	var document = JSON.parse_string(FileAccess.get_file_as_string(args[2]))
	var catalog = Catalog.read(asset_root)
	var manifest_path = atlas_dir.path_join("atlas.json")
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(manifest_path))
	if catalog.is_empty() or not catalog.items is Array or catalog.items.size() < ITEM_COUNT \
		or not catalog.rarity is Dictionary or catalog.rarity.is_empty() \
		or not document is Dictionary or not document.get("root") is Dictionary or not document.get("viewport") is Dictionary \
		or not manifest is Dictionary or not manifest.get("entries") is Dictionary or not manifest.get("pages") is Array:
		_abort("Benchmark requires a registered 24-slot inventory and a generated atlas")
		return
	var state = _inventory_state(catalog)
	if state.is_empty():
		_abort("Benchmark inventory catalog is invalid")
		return
	var file_sizes = _file_sizes(asset_root, atlas_dir, catalog.images, manifest, _image_ids(document.root, state))
	if file_sizes.is_empty():
		_abort("Benchmark image dependencies differ from the generated atlas")
		return

	var repetitions = int(args[3])
	var samples = [[], []]
	var image_controls = 0
	for round_index in range(WARMUPS + repetitions):
		# Alternate order to avoid consistently measuring one mode first.
		for measurement_index in [round_index % 2, 1 - round_index % 2]:
			var directory = atlas_dir if measurement_index == 1 else ""
			var measurement = _measure(asset_root, directory, document, state)
			if measurement.is_empty() or measurement.imageControls != ITEM_COUNT * 2 + 1:
				_abort("Benchmark fixture did not create the expected images")
				return
			if measurement_index == 1 and measurement.packedControls != measurement.imageControls:
				_abort("Atlas benchmark encountered original fallback (%d of %d images packed)" % [measurement.packedControls, measurement.imageControls])
				return
			image_controls = measurement.imageControls
			if round_index >= WARMUPS:
				samples[measurement_index].append(measurement.usec)
	var report = {
		"godot": Engine.get_version_info().string,
		"renderer": DisplayServer.get_name(),
		"repetitions": repetitions, "warmups": WARMUPS,
		"items": ITEM_COUNT, "imageControls": image_controls, "viewport": document.viewport,
		"original": _summary(samples[0]), "atlas": _summary(samples[1]),
	}
	report.merge(file_sizes)
	print(JSON.stringify(report))
	quit()

func _inventory_state(catalog: Dictionary) -> Dictionary:
	var state = {}
	var rarities = catalog.rarity.keys()
	rarities.sort()
	for i in ITEM_COUNT:
		var item = catalog.items[i]
		if not item is Dictionary or not item.get("id") is String:
			return {}
		state["slotIcon%d" % i] = "../games/assets/items/%s.png" % item.id
		state["slotFrame%d" % i] = "../games/assets/ui/rarity/small-%s.png" % rarities[i % rarities.size()]
	return state

func _image_ids(node: Dictionary, state: Dictionary) -> Dictionary:
	var ids = {}
	var static_image: String = node.get("style", {}).get("image", "")
	var binding: String = node.get("bind", {}).get("image", "")
	var reference: String = state.get(binding, static_image)
	if not reference.is_empty():
		ids[Catalog.id_for(reference)] = true
	for child in node.get("children", []):
		ids.merge(_image_ids(child, state))
	return ids

func _file_sizes(asset_root: String, atlas_dir: String, registered: Dictionary, manifest: Dictionary, active_ids: Dictionary) -> Dictionary:
	var original_bytes = 0
	var active_bytes = 0
	var active_pages = {}
	for id in manifest.entries:
		var entry = manifest.entries[id]
		if not registered.has(id) or not entry is Dictionary or not entry.get("page") is String:
			return {}
		var size = _length(asset_root.path_join(id))
		if size <= 0:
			return {}
		original_bytes += size
		if active_ids.has(id):
			active_bytes += size
			active_pages[entry.page] = true
	for id in active_ids:
		if not manifest.entries.has(id):
			return {}
	var manifest_bytes = _length(atlas_dir.path_join("atlas.json"))
	var atlas_bytes = manifest_bytes
	var active_atlas_bytes = manifest_bytes
	var page_pattern = RegEx.create_from_string("^page-[0-9]+\\.png\\z")
	for page in manifest.pages:
		if not page is Dictionary or not page.get("file") is String or not page_pattern.search(page.file):
			return {}
		var size = _length(atlas_dir.path_join(page.file))
		if size <= 0:
			return {}
		atlas_bytes += size
		if active_pages.has(page.file):
			active_atlas_bytes += size
	return {
		"packedImages": manifest.entries.size(), "pages": manifest.pages.size(),
		"originalPngBytes": original_bytes, "atlasBytes": atlas_bytes, "atlasManifestBytes": manifest_bytes,
		"activeImageIds": active_ids.size(), "activePages": active_pages.size(),
		"activeOriginalPngBytes": active_bytes, "activeAtlasBytes": active_atlas_bytes,
	}

func _length(path: String) -> int:
	var file = FileAccess.open(path, FileAccess.READ)
	return file.get_length() if file != null else 0

func _measure(asset_root: String, atlas_dir: String, document: Dictionary, state: Dictionary) -> Dictionary:
	var start = Time.get_ticks_usec()
	var loader = Loader.new()
	if not loader.configure_atlas(asset_root, atlas_dir):
		return {}
	loader.set_state(state)
	var tree = loader.load_document(document)
	var elapsed = Time.get_ticks_usec() - start
	if tree == null:
		return {}
	var controls = _count_image_controls(tree)
	tree.free()
	return {"usec": elapsed, "imageControls": controls.x, "packedControls": controls.y}

func _count_image_controls(node: Node) -> Vector2i:
	var count = Vector2i.ZERO
	if node.name == "UILImage":
		count.x = 1
		if (node is NinePatchRect and node.region_rect.has_area()) or (node is TextureRect and node.texture is AtlasTexture):
			count.y = 1
	for child in node.get_children():
		count += _count_image_controls(child)
	return count

func _summary(samples: Array) -> Dictionary:
	samples.sort()
	var lower = floori((samples.size() - 1) / 2.0)
	var upper = floori(samples.size() / 2.0)
	return {
		"medianMs": (samples[lower] + samples[upper]) / 2000.0,
		"p95Ms": samples[ceili(samples.size() * 0.95) - 1] / 1000.0,
	}

func _abort(message: String) -> void:
	printerr(message)
	quit(1)
