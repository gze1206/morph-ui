extends RefCounted

const Catalog = preload("asset_catalog.gd")
const PAGE_LIMIT = 1024

var _asset_root: String
var _atlas_dir: String
var _images: Dictionary
var _entries: Dictionary
var _pages: Dictionary
var _page_textures: Dictionary
var _original_textures: Dictionary

func configure(asset_root: String, atlas_dir: String) -> bool:
	var catalog = Catalog.read(asset_root)
	if catalog.is_empty():
		return false
	_asset_root = asset_root
	_atlas_dir = atlas_dir
	_images = catalog.images
	if not atlas_dir.is_empty():
		_read_atlas()
	return true

func resolve(reference: String) -> Dictionary:
	var id = Catalog.id_for(reference)
	if not _images.has(id):
		return {}
	if _entries.has(id):
		var entry: Dictionary = _entries[id]
		var texture = _load_page(entry.page)
		if texture != null:
			return {"texture": texture, "region": entry.region}
	if not _original_textures.has(id):
		var path = _asset_root.path_join(id)
		var image = Image.new()
		if not FileAccess.file_exists(path) or image.load(path) != OK:
			return {}
		_original_textures[id] = ImageTexture.create_from_image(image)
	return {"texture": _original_textures[id]}

func _read_atlas() -> void:
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(_atlas_dir.path_join("atlas.json")))
	if not manifest is Dictionary or manifest.get("version") != 1 \
		or manifest.get("sampling") != "nearest" or manifest.get("colorSpace") != "srgb" \
		or not manifest.get("pages") is Array or not manifest.get("entries") is Dictionary:
		push_warning("UIL atlas manifest unavailable or unsupported: " + _atlas_dir)
		return
	var name_pattern = RegEx.create_from_string("^page-[0-9]+\\.png$")
	for page in manifest.pages:
		if not page is Dictionary or not page.get("file") is String or not name_pattern.search(page.file) \
			or not _integer_in_range(page.get("width"), 1, PAGE_LIMIT) or not _integer_in_range(page.get("height"), 1, PAGE_LIMIT):
			push_warning("UIL atlas page descriptor is invalid")
			continue
		_pages[page.file] = Vector2i(page.width, page.height)
	for id in manifest.entries:
		if not _images.has(id):
			continue
		var region = _region(manifest.entries[id], _images[id])
		if region.has_area():
			_entries[id] = {"page": manifest.entries[id].page, "region": region}
		else:
			push_warning("UIL atlas region is invalid: " + id)

func _region(entry: Variant, source: Dictionary) -> Rect2:
	if not entry is Dictionary or not entry.get("page") is String or not _pages.has(entry.page):
		return Rect2()
	var page: Vector2i = _pages[entry.page]
	if not _integer_in_range(entry.get("x"), 0, page.x - 1) or not _integer_in_range(entry.get("y"), 0, page.y - 1) \
		or not _integer_in_range(entry.get("width"), 1, page.x - int(entry.x)) \
		or not _integer_in_range(entry.get("height"), 1, page.y - int(entry.y)):
		return Rect2()
	if entry.width != source.get("width") or entry.height != source.get("height") \
		or entry.width != entry.get("sourceWidth") or entry.height != entry.get("sourceHeight"):
		return Rect2()
	return Rect2(entry.x, entry.y, entry.width, entry.height)

func _load_page(name: String) -> ImageTexture:
	if not _page_textures.has(name):
		var image = Image.new()
		var path = _atlas_dir.path_join(name)
		if FileAccess.file_exists(path) and image.load(path) == OK and image.get_size() == _pages[name]:
			_page_textures[name] = ImageTexture.create_from_image(image)
		else:
			push_warning("UIL atlas page unavailable or invalid: " + name)
			_page_textures[name] = null
	return _page_textures[name]

func _integer_in_range(value: Variant, minimum: int, maximum: int) -> bool:
	return (value is int or value is float) and value >= minimum and value <= maximum and value == floor(value)
