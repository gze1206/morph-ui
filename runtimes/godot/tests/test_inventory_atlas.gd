extends SceneTree

const PACKER = "res://atlas/inventory_atlas_packer.gd"

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	if not ResourceLoader.exists(PACKER):
		push_error("GH-8 AC-1: inventory atlas packer is unavailable")
		quit(1)
		return
	var asset_root = ProjectSettings.globalize_path("res://../../games/assets").simplify_path()
	var work = "user://atlas-test-%d-%d" % [OS.get_process_id(), Time.get_ticks_usec()]
	var first = work.path_join("first")
	var second = work.path_join("second")
	var packer = load(PACKER)
	var result: Dictionary = packer.pack(asset_root, first)
	var repeated: Dictionary = packer.pack(asset_root, second)
	var passed = _compare_packs(asset_root, first, second, result, repeated)
	_remove_output(first)
	_remove_output(second)
	DirAccess.remove_absolute(work)
	quit(0 if passed else 1)

func _compare_packs(asset_root: String, first: String, second: String, result: Dictionary, repeated: Dictionary) -> bool:
	if not result.ok or not repeated.ok:
		return _fail("packing failed: %s / %s" % [result, repeated])
	var names = DirAccess.get_files_at(first)
	if names != DirAccess.get_files_at(second) or names.size() < 2:
		return _fail("output names differ or pages are missing")
	for name in names:
		if FileAccess.get_file_as_bytes(first.path_join(name)) != FileAccess.get_file_as_bytes(second.path_join(name)):
			return _fail("output bytes differ: " + name)
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(first.path_join("atlas.json")))
	var catalog = JSON.parse_string(FileAccess.get_file_as_string(asset_root.path_join("manifest.json")))
	var expected = ["ui/panel-frame-small.png", "ui/inventory.png", "ui/button.png"]
	for item in catalog.items:
		expected.append("items/%s.png" % item.id)
	for rarity in catalog.rarity:
		expected.append("ui/rarity/%s.png" % rarity)
		expected.append("ui/rarity/small-%s.png" % rarity)
	if manifest.entries.size() != expected.size():
		return _fail("expected %d inventory images, got %d" % [expected.size(), manifest.entries.size()])
	var images = {}
	for page in manifest.pages:
		var image = Image.load_from_file(first.path_join(page.file))
		if image == null or image.get_size() != Vector2i(page.width, page.height):
			return _fail("incorrect page dimensions: " + page.file)
		images[page.file] = image
	for id in expected:
		if not manifest.entries.has(id):
			return _fail("missing inventory reference: " + id)
		var entry = manifest.entries[id]
		var source = Image.load_from_file(asset_root.path_join(id))
		var region = Rect2i(entry.x, entry.y, entry.width, entry.height)
		var page: Image = images[entry.page]
		if source.get_size() != region.size or region.size != Vector2i(entry.sourceWidth, entry.sourceHeight):
			return _fail("incorrect source dimensions: " + id)
		if page.get_region(region).get_data() != source.get_data():
			return _fail("page pixels differ from source: " + id)
		if page.get_pixel(entry.x - 1, entry.y - 1) != source.get_pixel(0, 0):
			return _fail("page padding differs from edge pixel: " + id)
	if PackedInt32Array(manifest.entries["ui/panel-frame-small.png"].slice) != PackedInt32Array([43, 60, 43, 55]):
		return _fail("source nine-slice margins differ")
	print("GH-8 AC-1: %d regions match their sources and repeat byte-for-byte" % expected.size())
	return true

func _fail(message: String) -> bool:
	push_error("GH-8 AC-1: " + message)
	return false

func _remove_output(path: String) -> void:
	for file in DirAccess.get_files_at(path):
		DirAccess.remove_absolute(path.path_join(file))
	DirAccess.remove_absolute(path)
