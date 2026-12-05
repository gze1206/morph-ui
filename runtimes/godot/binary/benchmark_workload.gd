extends RefCounted

const BinaryUil = preload("uil_binary.gd")
const Loader = preload("res://uil_loader.gd")
const Catalog = preload("res://atlas/asset_catalog.gd")
const NATIVE_PATH = "res://binary/benchmark_native.gd"
const VIEWPORT_SIZE = Vector2i(640, 320)
const ITEM_NAMES = [
	"armor", "axe", "belt", "bomb", "book", "boots", "bow", "bracelet",
	"bread", "cheese", "cloak", "crossbow", "crystal", "dagger", "feather", "fish",
	"gem", "gloves", "hammer", "healthlarge", "healthmedium", "healthsmall", "helmet", "herb",
]

var error := ""

func prepare(asset_root: String, directory: String) -> Dictionary:
	var catalog = Catalog.read(asset_root)
	if catalog.is_empty() or not FileAccess.file_exists(NATIVE_PATH):
		return _fail("Registered assets and native workload are required")
	var state = {}
	var asset_bytes = 0
	for i in ITEM_NAMES.size():
		var id = "items/%s.png" % ITEM_NAMES[i]
		if not catalog.images.has(id):
			return _fail("Missing registered benchmark asset: " + id)
		var file = FileAccess.open(asset_root.path_join(id), FileAccess.READ)
		if file == null:
			return _fail("Could not read benchmark asset: " + id)
		asset_bytes += file.get_length()
		state["slotImage%d" % i] = id
	var document = _make_inventory()
	var json = JSON.stringify(document, "", true, true).to_utf8_buffer()
	var codec = BinaryUil.new()
	var binary = codec.encode(JSON.parse_string(json.get_string_from_utf8()), asset_root)
	if binary.is_empty():
		return _fail(codec.error)
	if DirAccess.make_dir_absolute(directory) != OK:
		return _fail("Benchmark output directory must be new")
	var json_path = directory.path_join("inventory.json")
	var binary_path = directory.path_join("inventory.muil")
	if not _write_artifact(json_path, json) or not _write_artifact(binary_path, binary):
		return _fail("Could not write benchmark artifacts")
	var native_file = FileAccess.open(NATIVE_PATH, FileAccess.READ)
	if native_file == null:
		return _fail("Could not read native benchmark source")
	return {
		"json": json_path, "binary": binary_path, "state": state, "asset_bytes": asset_bytes,
		"bytes": {"json": json.size(), "binary": binary.size(), "native": native_file.get_length()},
	}

func build(mode: String, fixture: Dictionary, asset_root: String) -> Dictionary:
	error = ""
	if mode == "native":
		var script = ResourceLoader.load(NATIVE_PATH, "GDScript", ResourceLoader.CACHE_MODE_IGNORE)
		var native = script.new()
		if not native.prepare(asset_root, fixture.state):
			native.free()
			return _fail("Could not prepare native icons")
		return {"tree": native}
	var loader = Loader.new()
	loader.set_state(fixture.state)
	var codec = BinaryUil.new()
	var bytes = codec.read_file(fixture[mode])
	if not codec.error.is_empty():
		return _fail(codec.error)
	var tree: Control
	if mode == "binary":
		tree = codec.build(bytes, loader, asset_root)
		if tree == null:
			return _fail(codec.error)
	else:
		if not loader.configure_atlas(asset_root, ""):
			return _fail("Could not configure original images")
		tree = loader.load_document(JSON.parse_string(bytes.get_string_from_utf8()))
		if tree == null:
			return _fail(loader.error)
	return {"tree": tree, "loader": loader}

func _make_inventory() -> Dictionary:
	var children = []
	for i in ITEM_NAMES.size():
		@warning_ignore("integer_division")
		var y = 36 + i / 6 * 64
		children.append({
			"id": "inventory/slot%d" % i, "kind": "panel",
			"layout": {"x": 132 + i % 6 * 64, "y": y, "width": 56, "height": 56},
			"style": {"background": "#284364"}, "bind": {"image": "slotImage%d" % i},
			"children": [],
		})
	return {
		"version": 1, "name": "binary-benchmark-inventory",
		"viewport": {"width": VIEWPORT_SIZE.x, "height": VIEWPORT_SIZE.y},
		"root": {
			"id": "inventory", "kind": "panel",
			"layout": {"x": 0, "y": 0, "width": VIEWPORT_SIZE.x, "height": VIEWPORT_SIZE.y},
			"style": {"background": "#152235"}, "children": children,
		},
	}

func _write_artifact(path: String, bytes: PackedByteArray) -> bool:
	var file = FileAccess.open(path, FileAccess.WRITE)
	return file != null and file.store_buffer(bytes)

func _fail(reason: String) -> Dictionary:
	error = reason
	return {}
