extends RefCounted

const Catalog = preload("asset_catalog.gd")
const MAX_PNG_BYTES = 8 * 1024 * 1024
const PNG_SIGNATURE = [137, 80, 78, 71, 13, 10, 26, 10]

static func read(root: String, name: String, max_side: int) -> Dictionary:
	if Catalog.is_linked(root, name):
		return {"error": "linked PNG path is unsupported"}
	var file = FileAccess.open(root.path_join(name), FileAccess.READ)
	if file == null:
		return {"error": "missing PNG"}
	var length = file.get_length()
	if length > MAX_PNG_BYTES:
		return {"error": "PNG exceeds encoded size limit"}
	var header = file.get_buffer(33)
	if header.size() != 33 or header.slice(0, 8) != PackedByteArray(PNG_SIGNATURE) \
		or chunk_name(header, 8) != "IHDR" or uint32(header, 8) != 13:
		return {"error": "invalid PNG header"}
	var size = Vector2i(uint32(header, 16), uint32(header, 20))
	if size.x <= 0 or size.y <= 0 or size.x > max_side or size.y > max_side:
		return {"error": "image exceeds page limits"}
	file.seek(0)
	return {"bytes": file.get_buffer(length), "size": size}

static func uint32(bytes: PackedByteArray, offset: int) -> int:
	return (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]

static func chunk_name(bytes: PackedByteArray, offset: int) -> String:
	return bytes.slice(offset + 4, offset + 8).get_string_from_ascii()
