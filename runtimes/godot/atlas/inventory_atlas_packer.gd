extends RefCounted

const Catalog = preload("res://atlas/asset_catalog.gd")
const PAGE_LIMIT = 1024
const PADDING = 1
const PNG_SIGNATURE = [137, 80, 78, 71, 13, 10, 26, 10]
const MAX_PNG_BYTES = 8 * 1024 * 1024

static func pack(asset_root: String, destination: String) -> Dictionary:
	var catalog = Catalog.read(asset_root)
	if catalog.is_empty() or not catalog.items is Array or not catalog.rarity is Dictionary:
		return _failure("Invalid asset catalog")
	var ids = _inventory_ids(catalog)
	var diagnostics: Array = []
	var sources: Array = []
	for id in ids:
		var source = _read_source(asset_root, id, catalog.images.get(id, {}))
		if source.has("error"):
			diagnostics.append({"id": id, "reason": source.error})
		else:
			sources.append(source)
	sources.sort_custom(_source_order)
	if sources.is_empty():
		return _failure("No compatible inventory PNGs", diagnostics)
	if DirAccess.make_dir_recursive_absolute(destination.get_base_dir()) != OK or DirAccess.make_dir_absolute(destination) != OK:
		return _failure("Output directory must be new and writable: " + destination, diagnostics)

	var packed = _place(sources)
	var pages: Array = []
	for i in packed.pages.size():
		var page: Dictionary = packed.pages[i]
		var image = Image.create_empty(page.width, page.height, false, Image.FORMAT_RGBA8)
		for placement in page.placements:
			_blit_with_border(image, placement.source, placement.point)
		var name = _page_name(i)
		if image.save_png(destination.path_join(name)) != OK:
			return _failure("Could not write " + name, diagnostics)
		pages.append({"file": name, "width": page.width, "height": page.height})
	# The manifest is written last so an incomplete set has no usable index.
	var output = FileAccess.open(destination.path_join("atlas.json"), FileAccess.WRITE)
	if output == null:
		return _failure("Could not write atlas.json", diagnostics)
	var manifest = {
		"version": 1, "sampling": "nearest", "colorSpace": "srgb", "padding": PADDING,
		"pages": pages, "entries": packed.entries,
	}
	if not output.store_string(JSON.stringify(manifest, "  ", true) + "\n"):
		return _failure("Could not write atlas.json", diagnostics)
	return {"ok": true, "diagnostics": diagnostics}

static func _inventory_ids(catalog: Dictionary) -> Array:
	var ids = {"ui/inventory.png": true, "ui/panel-frame-small.png": true, "ui/button.png": true}
	for item in catalog.items:
		if item is Dictionary and item.get("id") is String:
			ids["items/%s.png" % item.id] = true
	for rarity in catalog.rarity:
		ids["ui/rarity/%s.png" % rarity] = true
		ids["ui/rarity/small-%s.png" % rarity] = true
	var sorted = ids.keys()
	sorted.sort()
	return sorted

static func _read_source(asset_root: String, id: String, metadata: Dictionary) -> Dictionary:
	if metadata.is_empty():
		return {"error": "unregistered"}
	var file = FileAccess.open(asset_root.path_join(id), FileAccess.READ)
	if file == null:
		return {"error": "missing PNG"}
	if file.get_length() > MAX_PNG_BYTES:
		return {"error": "PNG exceeds encoded size limit"}
	var bytes = file.get_buffer(file.get_length())
	if bytes.size() < 33 or bytes.slice(0, 8) != PackedByteArray(PNG_SIGNATURE) or _chunk_name(bytes, 8) != "IHDR" or _u32(bytes, 8) != 13:
		return {"error": "invalid PNG header"}
	var size = Vector2i(_u32(bytes, 16), _u32(bytes, 20))
	if size.x <= 0 or size.y <= 0 or size.x > PAGE_LIMIT - 2 * PADDING or size.y > PAGE_LIMIT - 2 * PADDING:
		return {"error": "image exceeds page limits"}
	var width = metadata.get("width")
	var height = metadata.get("height")
	if not _positive_integer(width) or not _positive_integer(height):
		return {"error": "invalid catalog dimensions"}
	if width != size.x or height != size.y:
		return {"error": "PNG dimensions differ from catalog"}
	var slice = _slice(metadata.get("slice"), size)
	if slice is String:
		return {"error": slice}
	var compatibility = _check_chunks(bytes)
	if not compatibility.is_empty():
		return {"error": compatibility}
	var image = Image.new()
	if image.load_png_from_buffer(bytes) != OK:
		return {"error": "PNG decode failed"}
	image.convert(Image.FORMAT_RGBA8)
	return {"id": id, "image": image, "width": size.x, "height": size.y, "slice": slice}

static func _positive_integer(value: Variant) -> bool:
	return (value is int or value is float) and is_finite(value) and value > 0 and value == floor(value)

static func _check_chunks(bytes: PackedByteArray) -> String:
	var offset = 8
	while offset + 12 <= bytes.size():
		var length = _u32(bytes, offset)
		if length > bytes.size() - offset - 12:
			return "invalid PNG chunk length"
		var name = _chunk_name(bytes, offset)
		if name in ["iCCP", "gAMA", "cHRM", "cICP", "mDCV", "cLLI"]:
			return "unsupported PNG color metadata: " + name
		if name == "acTL":
			return "animated PNG is unsupported"
		if name == "IEND":
			return "" if length == 0 and offset + 12 == bytes.size() else "invalid PNG end"
		offset += 12 + length
	return "missing PNG end"

static func _u32(bytes: PackedByteArray, offset: int) -> int:
	return (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]

static func _chunk_name(bytes: PackedByteArray, offset: int) -> String:
	return bytes.slice(offset + 4, offset + 8).get_string_from_ascii()

static func _slice(value: Variant, size: Vector2i) -> Variant:
	if value == null:
		return null
	if not value is Dictionary:
		return "invalid nine-slice metadata"
	var margins: Array[int] = []
	for key in ["left", "top", "right", "bottom"]:
		var margin = value.get(key)
		if not (margin is int or margin is float) or not is_finite(margin) or margin != floor(margin) or margin < 0 or margin > PAGE_LIMIT:
			return "invalid nine-slice metadata"
		margins.append(int(margin))
	if margins[0] + margins[2] >= size.x or margins[1] + margins[3] >= size.y:
		return "nine-slice margins exceed image"
	return margins

static func _source_order(a: Dictionary, b: Dictionary) -> bool:
	if a.height != b.height:
		return a.height > b.height
	if a.width != b.width:
		return a.width > b.width
	return a.id < b.id

static func _place(sources: Array) -> Dictionary:
	var pages: Array = []
	var entries = {}
	var page = {"placements": [], "width": 0, "height": 0}
	var cursor = Vector2i.ZERO
	var row_height = 0
	for source in sources:
		var width: int = source.width + 2 * PADDING
		var height: int = source.height + 2 * PADDING
		if cursor.x + width > PAGE_LIMIT:
			cursor = Vector2i(0, cursor.y + row_height)
			row_height = 0
		if cursor.y + height > PAGE_LIMIT:
			pages.append(page)
			page = {"placements": [], "width": 0, "height": 0}
			cursor = Vector2i.ZERO
			row_height = 0
		var point = cursor + Vector2i(PADDING, PADDING)
		page.placements.append({"source": source.image, "point": point})
		entries[source.id] = {
			"page": _page_name(pages.size()), "x": point.x, "y": point.y,
			"width": source.width, "height": source.height, "sourceWidth": source.width,
			"sourceHeight": source.height, "slice": source.slice,
		}
		cursor.x += width
		row_height = maxi(row_height, height)
		page.width = maxi(page.width, cursor.x)
		page.height = maxi(page.height, cursor.y + row_height)
	pages.append(page)
	return {"pages": pages, "entries": entries}

static func _blit_with_border(page: Image, source: Image, point: Vector2i) -> void:
	var size = source.get_size()
	page.blit_rect(source, Rect2i(Vector2i.ZERO, size), point)
	for offset in range(1, PADDING + 1):
		for x in range(-PADDING, size.x + PADDING):
			var edge_x = clampi(x, 0, size.x - 1)
			page.set_pixelv(point + Vector2i(x, -offset), source.get_pixel(edge_x, 0))
			page.set_pixelv(point + Vector2i(x, size.y - 1 + offset), source.get_pixel(edge_x, size.y - 1))
		for y in size.y:
			page.set_pixelv(point + Vector2i(-offset, y), source.get_pixel(0, y))
			page.set_pixelv(point + Vector2i(size.x - 1 + offset, y), source.get_pixel(size.x - 1, y))

static func _page_name(index: int) -> String:
	return "page-%d.png" % index

static func _failure(error: String, diagnostics: Array = []) -> Dictionary:
	return {"ok": false, "error": error, "diagnostics": diagnostics}
