extends SceneTree

const Loader = preload("res://uil_loader.gd")
const Wire = preload("res://binary/uil_wire.gd")
const HEADER = 88

class ObservedLoader extends Loader:
	var builds := 0

	func load_document(data: Variant, for_scene: bool = false) -> Control:
		builds += 1
		return super.load_document(data, for_scene)

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	# GH-9 AC-2
	var path = "res://binary/uil_binary.gd"
	if not ResourceLoader.exists(path):
		_fail("GH-9 AC-2: binary validation and guarded build are unavailable")
		return
	var codec = load(path).new()
	var assets = ProjectSettings.globalize_path("res://../../games/assets").simplify_path()
	var document = {
		"version": 1, "name": "검증", "viewport": {"width": 24, "height": 24},
		"root": {"id": "root", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 24, "height": 24},
			"style": {"image": "items/sword.png"}, "bind": {"visible": "show"}, "children": []},
	}
	var valid: PackedByteArray = codec.encode(document, assets)
	if valid.size() <= HEADER:
		_fail("GH-9 AC-2: could not encode validation fixture: " + codec.error)
		return
	var node_start = _first_node_offset(valid)
	var malformed = {
		"truncated": valid.slice(0, -1),
		"oversize": _oversize(),
		"magic": _changed(valid, 0, 0),
		"format": _changed(valid, 4, 2),
		"schema": _changed(valid, 8, 2),
		"size": _changed(valid, 12, valid.size() + 1),
		"hash": _changed(valid, 16, 0),
		"overlap": _changed(valid, 56, HEADER),
		"string count": _changed(valid, HEADER, 32769, true),
		"asset reference": _changed(valid, valid.decode_u32(56) + 4, 0xffffffff, true),
		"root parent": _changed(valid, node_start, 0, true),
		"style reference": _changed(valid, node_start + 5, 0xffffffff, true),
		"binding key": _changed(valid, valid.size() - 4, 0xffffffff, true),
	}
	var opcode = valid.duplicate()
	opcode[valid.size() - 5] = 255
	_rehash(opcode)
	malformed["binding opcode"] = opcode
	var loader = ObservedLoader.new()
	for label in malformed:
		var result = codec.build(malformed[label], loader, assets)
		if result != null:
			result.free()
		if result != null or loader.builds != 0 or codec.error.is_empty():
			_fail("GH-9 AC-2: malformed %s reached object creation or returned no diagnostic" % label)
			return
	var tree = codec.build(valid, loader, assets)
	if tree == null or loader.builds != 1:
		_fail("GH-9 AC-2: valid artifact did not reach object creation: " + codec.error)
		return
	tree.free()
	document.root.style.image = "outside.png"
	if not codec.encode(document, assets).is_empty():
		_fail("GH-9 AC-2: unregistered static PNG encoded successfully")
		return
	document.root.style.image = "items/sword.png"
	var tail = document.root
	for i in 64:
		var child = {"id": "node-%d" % i, "kind": "panel", "layout": tail.layout, "children": []}
		tail.children.append(child)
		tail = child
	if not codec.encode(document, assets).is_empty():
		_fail("GH-9 AC-2: over-depth tree encoded successfully")
		return
	print("GH-9 AC-2: %d malformed artifacts rejected before object creation" % malformed.size())
	quit()

func _first_node_offset(data: PackedByteArray) -> int:
	var wire = Wire.new()
	wire.read_strings(Wire.Reader.new(data, data.decode_u32(48), data.decode_u32(52)))
	var nodes = Wire.Reader.new(data, data.decode_u32(72), data.decode_u32(76))
	nodes.u32()
	wire.read_value(nodes)
	return nodes.pos

func _oversize() -> PackedByteArray:
	var bytes = PackedByteArray()
	bytes.resize(8 * 1024 * 1024 + 1)
	return bytes

func _changed(data: PackedByteArray, offset: int, value: int, update_hash := false) -> PackedByteArray:
	var modified = data.duplicate()
	modified.encode_u32(offset, value)
	if update_hash:
		_rehash(modified)
	return modified

func _rehash(data: PackedByteArray) -> void:
	var context = HashingContext.new()
	context.start(HashingContext.HASH_SHA256)
	context.update(data.slice(HEADER))
	var digest = context.finish()
	for i in digest.size():
		data[16 + i] = digest[i]

func _fail(reason: String) -> void:
	printerr(reason)
	quit(1)
