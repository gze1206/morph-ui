extends RefCounted

const LEGACY_PREFIX = "../games/assets/"
const MAX_INDEX_BYTES = 1024 * 1024

static func read(asset_root: String) -> Dictionary:
	var data = read_index(asset_root, "manifest.json")
	if not data is Dictionary or not data.get("images") is Array:
		return {}
	var path_pattern = RegEx.create_from_string("^[a-z0-9_-]+(?:/[a-z0-9_-]+)*\\.png\\z")
	var images = {}
	for image in data.images:
		if not image is Dictionary or not image.get("path") is String:
			return {}
		var id: String = image.path
		if not path_pattern.search(id) or images.has(id):
			return {}
		images[id] = image
	return {"images": images, "items": data.get("items", []), "rarity": data.get("rarity", {})}

static func id_for(reference: String) -> String:
	return reference.trim_prefix(LEGACY_PREFIX)

static func read_index(root: String, name: String) -> Variant:
	if is_linked(root, name):
		return null
	var file = FileAccess.open(root.path_join(name), FileAccess.READ)
	if file == null or file.get_length() > MAX_INDEX_BYTES:
		return null
	return JSON.parse_string(file.get_as_text())

# The host selects root. Inspect each child component of a validated relative path.
static func is_linked(root: String, relative: String) -> bool:
	var directory = DirAccess.open(root)
	var components = relative.split("/")
	for i in components.size():
		if directory == null:
			return false
		if directory.is_link(components[i]):
			return true
		if i < components.size() - 1 and directory.change_dir(components[i]) != OK:
			return false
	return false
