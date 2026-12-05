extends RefCounted

const Wire = preload("uil_wire.gd")
const Catalog = preload("res://atlas/asset_catalog.gd")
const Loader = preload("res://uil_loader.gd")

const MAGIC = 0x4c49554d # MUIL
const FORMAT_VERSION = 1
const SCHEMA_VERSION = 1
const HEADER := 88
const DIGEST_OFFSET = 16
const SECTION_TABLE = 48
const SECTIONS = ["strings", "assets", "styles", "nodes", "bindings"]
const MAX_BYTES = 8 * 1024 * 1024
const MAX_NODES = 4096
const MAX_DEPTH = 64
const MAX_BINDING_BYTES = 4096
const MAX_RENDERED_BINDING_CHARACTERS = 4096
const MAX_EXPANDED_STYLE_BYTES = 2 * 1024 * 1024
const MAX_RUNTIME_TEXT_BYTES = 1024 * 1024
const MAX_COORDINATE = 16777216
const NO_PARENT = 0xffffffff
const NO_BINDINGS = 255
const BINDINGS = ["text", "width", "visible", "image"]

var error := ""

func read_file(path: String) -> PackedByteArray:
	error = ""
	var file = FileAccess.open(path, FileAccess.READ)
	if file == null:
		return _failed_bytes("Could not open input file")
	var length = file.get_length()
	if length > MAX_BYTES:
		return _failed_bytes("Input exceeds 8 MiB")
	var bytes = file.get_buffer(length)
	if bytes.size() != length:
		return _failed_bytes("Incomplete file read")
	return bytes

func encode(document: Variant, asset_root: String) -> PackedByteArray:
	error = ""
	if not document is Dictionary or document.get("version") != SCHEMA_VERSION or not document.get("root") is Dictionary:
		return _failed_bytes("Expected UIL v1 document")
	var catalog = Catalog.read(asset_root)
	if catalog.is_empty():
		return _failed_bytes("Invalid asset catalog")
	var wire = Wire.new()
	var nodes = PackedByteArray()
	var bindings = PackedByteArray()
	var styles = PackedByteArray()
	var assets = PackedByteArray()
	var style_ids = {}
	var asset_ids = {}
	var metadata = document.duplicate()
	metadata.erase("version")
	metadata.erase("root")
	Wire.u32(nodes, 0) # Node count is written after traversal.
	Wire.u32(styles, 0)
	Wire.u32(assets, 0)
	wire.write_value(nodes, metadata)
	var pending = [[document.root, NO_PARENT, 1]]
	var node_count = 0
	var expanded_style_bytes = 0
	var runtime_text_bytes = 0
	while not pending.is_empty():
		var entry = pending.pop_back()
		var item = entry[0]
		var children = item.get("children", [])
		if entry[2] > MAX_DEPTH or not children is Array or not _within_geometry_limits(item):
			return _failed_bytes("Invalid node geometry, children or depth")
		if node_count + pending.size() + children.size() >= MAX_NODES:
			return _failed_bytes("Node count exceeds limit")
		for i in range(children.size() - 1, -1, -1):
			if not children[i] is Dictionary:
				return _failed_bytes("Invalid child node")
			pending.append([children[i], node_count, entry[2] + 1])
		node_count += 1
		Wire.u32(nodes, entry[1])
		nodes.append(int(item.has("children")))
		var style_record = _write_style(wire, assets, item.get("style"), asset_ids, catalog.images)
		if item.has("style") and style_record.is_empty():
			return _failed_bytes("Invalid style or unregistered static image")
		expanded_style_bytes += style_record.size()
		if expanded_style_bytes > MAX_EXPANDED_STYLE_BYTES:
			return _failed_bytes("Expanded styles exceed limit")
		if not style_record.is_empty() and not style_ids.has(style_record):
			style_ids[style_record] = style_ids.size() + 1
			styles.append_array(style_record)
		Wire.u32(nodes, style_ids.get(style_record, 0))
		if not _write_bindings(wire, bindings, item):
			return _failed_bytes("Unsupported or invalid binding")
		runtime_text_bytes += _runtime_text_bytes(item)
		if runtime_text_bytes > MAX_RUNTIME_TEXT_BYTES:
			return _failed_bytes("Runtime text exceeds limit")
		var fields = item.duplicate()
		for key in ["children", "style", "bind"]:
			fields.erase(key)
		wire.write_value(nodes, fields)
		if not wire.error.is_empty():
			return _failed_bytes(wire.error)

	var validator = Loader.new()
	if not validator.validate_document(document):
		return _failed_bytes(validator.error)
	nodes.encode_u32(0, node_count)
	styles.encode_u32(0, style_ids.size())
	assets.encode_u32(0, asset_ids.size())
	return _assemble([wire.write_strings(), assets, styles, nodes, bindings])

func _write_style(wire, assets: PackedByteArray, style: Variant, asset_ids: Dictionary, registered: Dictionary) -> PackedByteArray:
	if not style is Dictionary:
		return PackedByteArray()
	var image_id = 0
	var fields = style.duplicate()
	if style.has("image"):
		var reference = style.image
		if not reference is String:
			return PackedByteArray()
		image_id = 1
		if not reference.is_empty():
			if not registered.has(Catalog.id_for(reference)):
				return PackedByteArray()
			if not asset_ids.has(reference):
				asset_ids[reference] = asset_ids.size() + 2
				Wire.u32(assets, wire.string_id(reference))
			image_id = asset_ids[reference]
		fields.erase("image")
	var record = PackedByteArray()
	Wire.u32(record, image_id)
	wire.write_value(record, fields)
	return record

func _write_bindings(wire, output: PackedByteArray, item: Dictionary) -> bool:
	if not item.has("bind"):
		output.append(NO_BINDINGS)
		return true
	var binding = item.bind
	if not binding is Dictionary or binding.size() > BINDINGS.size():
		return false
	output.append(binding.size())
	for opcode in BINDINGS.size():
		var field = BINDINGS[opcode]
		if not binding.has(field):
			continue
		if not _valid_operand(opcode, binding[field], item.get("kind")):
			return false
		output.append(opcode)
		Wire.u32(output, wire.string_id(binding[field]))
	for field in binding:
		if not field in BINDINGS:
			return false
	return true

func decode(bytes: PackedByteArray, asset_root: String) -> Dictionary:
	error = ""
	var sections = _read_header(bytes)
	if sections.is_empty():
		return {}
	var wire = Wire.new()
	wire.read_strings(sections[0])
	if not _section_ok(sections, 0):
		return {}
	var catalog = Catalog.read(asset_root)
	if catalog.is_empty():
		return _failed("Invalid asset catalog")
	var assets = _read_assets(wire, sections[1], catalog.images)
	if not _section_ok(sections, 1):
		return {}
	var styles = _read_styles(wire, sections[2], assets)
	if not _section_ok(sections, 2):
		return {}
	var records = _read_nodes(wire, sections[3], sections[4], styles)
	if sections[3].error.is_empty() and not sections[4].error.is_empty():
		_section_ok(sections, 4)
		return {}
	if not _section_ok(sections, 3) or not _section_ok(sections, 4):
		return {}
	var document: Dictionary = records.metadata
	document.version = SCHEMA_VERSION
	document.root = records.nodes[0]
	for i in range(1, records.nodes.size()):
		records.nodes[records.parents[i]].children.append(records.nodes[i])
	var validator = Loader.new()
	if not validator.validate_document(document):
		return _failed(validator.error)
	return document

func build(bytes: PackedByteArray, loader, asset_root: String, atlas_root := "") -> Control:
	var document = decode(bytes, asset_root)
	if document.is_empty():
		return null
	if not loader.configure_atlas(asset_root, atlas_root):
		error = "Could not configure registered image resolver"
		return null
	var control: Control = loader.load_binary_document(document, MAX_RENDERED_BINDING_CHARACTERS)
	error = loader.error
	return control

func _read_assets(wire, reader, registered: Dictionary) -> Array[String]:
	var assets: Array[String] = []
	var seen = {}
	var count = reader.count(MAX_NODES, 4)
	for i in count:
		var reference = wire.string_at(reader)
		if not registered.has(Catalog.id_for(reference)) or seen.has(reference):
			reader.error = "Invalid or duplicate asset reference"
			return []
		seen[reference] = true
		assets.append(reference)
	return assets

func _read_styles(wire, reader, assets: Array[String]) -> Array:
	var styles = []
	var count = reader.count(MAX_NODES, 5)
	for i in count:
		var start = reader.pos
		var image_id = reader.u32()
		var fields = wire.read_value(reader)
		if image_id < 0 or image_id >= assets.size() + 2 or not fields is Dictionary or fields.has("image"):
			reader.error = "Invalid style record or asset index"
			return []
		if image_id >= 1:
			fields.image = "" if image_id == 1 else assets[image_id - 2]
		styles.append([fields, reader.pos - start])
	return styles

func _read_nodes(wire, reader, binding_reader, styles: Array) -> Dictionary:
	var count = reader.count(MAX_NODES, 10)
	if not reader.error.is_empty():
		return {}
	var metadata = wire.read_value(reader)
	if count == 0 or not metadata is Dictionary or metadata.has("root") or metadata.has("version"):
		reader.error = "Invalid document metadata or node count"
		return {}
	var nodes: Array[Dictionary] = []
	var ancestors: Array[int] = []
	var parents = PackedInt32Array()
	var expanded_style_bytes = 0
	var runtime_text_bytes = 0
	for i in count:
		var parent = reader.u32()
		var has_children = reader.u8()
		var style_id = reader.u32()
		var fields = wire.read_value(reader)
		if has_children < 0 or has_children > 1 or style_id < 0 or style_id > styles.size() or not fields is Dictionary or fields.has("children") or fields.has("style") or fields.has("bind"):
			reader.error = "Invalid node record or style index"
			return {}
		if style_id > 0:
			var style = styles[style_id - 1]
			expanded_style_bytes += style[1]
			if expanded_style_bytes > MAX_EXPANDED_STYLE_BYTES:
				reader.error = "Expanded styles exceed limit"
				return {}
			fields.style = style[0].duplicate(true)
		if has_children == 1:
			fields.children = []
		if not _within_geometry_limits(fields):
			reader.error = "Invalid node geometry"
			return {}
		if not _read_bindings(wire, binding_reader, fields):
			binding_reader.error = "Invalid binding record or operand"
			return {}
		runtime_text_bytes += _runtime_text_bytes(fields)
		if runtime_text_bytes > MAX_RUNTIME_TEXT_BYTES:
			reader.error = "Runtime text exceeds limit"
			return {}
		if i == 0:
			if parent != NO_PARENT or fields.get("kind") != "panel":
				reader.error = "Invalid root record"
				return {}
		else:
			while not ancestors.is_empty() and ancestors.back() != parent:
				ancestors.pop_back()
			if ancestors.is_empty() or ancestors.size() >= MAX_DEPTH or not nodes[parent].has("children"):
				reader.error = "Invalid parent reference or tree depth"
				return {}
		parents.append(-1 if i == 0 else parent)
		ancestors.append(i)
		nodes.append(fields)
	return {"metadata": metadata, "nodes": nodes, "parents": parents}

func _read_bindings(wire, reader, fields: Dictionary) -> bool:
	var count = reader.u8()
	if count == NO_BINDINGS:
		return true
	if count < 0 or count > BINDINGS.size():
		return false
	var binding = {}
	for i in count:
		var opcode = reader.u8()
		var operand = wire.string_at(reader)
		if opcode < 0 or opcode >= BINDINGS.size() or not reader.error.is_empty() or binding.has(BINDINGS[opcode]) or not _valid_operand(opcode, operand, fields.get("kind")):
			return false
		binding[BINDINGS[opcode]] = operand
	fields.bind = binding
	return true

func _valid_operand(opcode: int, value: Variant, kind: Variant) -> bool:
	return value is String and value.to_utf8_buffer().size() <= MAX_BINDING_BYTES and (opcode != 0 or kind in ["label", "button"])

func _runtime_text_bytes(fields: Dictionary) -> int:
	var text = fields.get("text")
	var binding: String = fields.get("bind", {}).get("text", "")
	return (text.to_utf8_buffer().size() if text is String else 0) + binding.to_utf8_buffer().size()

func _within_geometry_limits(fields: Dictionary) -> bool:
	var layout = fields.get("layout")
	if not layout is Dictionary:
		return false
	for key in ["x", "y", "width", "height"]:
		var value = layout.get(key)
		var minimum = 0 if key in ["width", "height"] else -MAX_COORDINATE
		if not _bounded_number(value, minimum, MAX_COORDINATE):
			return false
	var style = fields.get("style", {})
	if not style is Dictionary:
		return false
	if style.has("fontSize") and not _bounded_number(style.fontSize, 1, 512):
		return false
	if style.has("imageSlice"):
		if not style.imageSlice is Array or style.imageSlice.size() != 4:
			return false
		for margin in style.imageSlice:
			if not _bounded_number(margin, 0, 2147483647):
				return false
	return true

func _bounded_number(value: Variant, minimum: int, maximum: int) -> bool:
	return (value is int or value is float) and value >= minimum and value <= maximum

func _assemble(sections: Array) -> PackedByteArray:
	var total = HEADER
	for section in sections:
		total += section.size()
	if total > MAX_BYTES:
		return _failed_bytes("Artifact exceeds 8 MiB")
	var bytes = PackedByteArray()
	bytes.resize(HEADER)
	bytes.encode_u32(0, MAGIC)
	bytes.encode_u32(4, FORMAT_VERSION)
	bytes.encode_u32(8, SCHEMA_VERSION)
	bytes.encode_u32(12, total)
	for i in sections.size():
		bytes.encode_u32(SECTION_TABLE + i * 8, bytes.size())
		bytes.encode_u32(SECTION_TABLE + i * 8 + 4, sections[i].size())
		bytes.append_array(sections[i])
	var digest = _digest(bytes)
	for i in digest.size():
		bytes[DIGEST_OFFSET + i] = digest[i]
	return bytes

func _read_header(bytes: PackedByteArray) -> Array:
	if bytes.size() < HEADER or bytes.size() > MAX_BYTES or bytes.decode_u32(0) != MAGIC or bytes.decode_u32(12) != bytes.size():
		error = "Invalid binary UIL header or size"
		return []
	if bytes.decode_u32(4) != FORMAT_VERSION or bytes.decode_u32(8) != SCHEMA_VERSION:
		error = "Unsupported binary UIL format or schema version"
		return []
	var sections = []
	var expected = HEADER
	for i in SECTIONS.size():
		var offset = bytes.decode_u32(SECTION_TABLE + i * 8)
		var length = bytes.decode_u32(SECTION_TABLE + i * 8 + 4)
		if offset != expected or length == 0 or length > bytes.size() - offset:
			error = "Invalid %s section range" % SECTIONS[i]
			return []
		sections.append(Wire.Reader.new(bytes, offset, length))
		expected += length
	if expected != bytes.size() or bytes.slice(DIGEST_OFFSET, SECTION_TABLE) != _digest(bytes):
		error = "Invalid binary UIL extent or SHA-256 digest"
		return []
	return sections

func _section_ok(sections: Array, index: int) -> bool:
	var section = sections[index]
	if section.complete():
		return true
	error = "%s: %s" % [SECTIONS[index], section.error if not section.error.is_empty() else "Unexpected trailing bytes"]
	return false

func _digest(bytes: PackedByteArray) -> PackedByteArray:
	var hashing = HashingContext.new()
	hashing.start(HashingContext.HASH_SHA256)
	hashing.update(bytes.slice(HEADER))
	return hashing.finish()

func _failed(message: String) -> Dictionary:
	error = message
	return {}

func _failed_bytes(message: String) -> PackedByteArray:
	error = message
	return PackedByteArray()
