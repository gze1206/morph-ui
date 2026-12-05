extends RefCounted

const LEGACY_PREFIX = "../games/assets/"

static func read(asset_root: String) -> Dictionary:
	var data = JSON.parse_string(FileAccess.get_file_as_string(asset_root.path_join("manifest.json")))
	if not data is Dictionary or not data.get("images") is Array:
		return {}
	var path_pattern = RegEx.create_from_string("^[a-z0-9_-]+(?:/[a-z0-9_-]+)*\\.png$")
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
