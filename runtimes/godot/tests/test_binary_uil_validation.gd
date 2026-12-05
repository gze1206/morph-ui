extends SceneTree

const Loader = preload("res://uil_loader.gd")
const Wire = preload("res://binary/uil_wire.gd")
const HEADER = 88

class ObservedLoader extends Loader:
	var builds := 0

	func load_binary_document(data: Variant, text_character_limit: int, asset_root: String, atlas_root: String) -> Control:
		builds += 1
		return super.load_binary_document(data, text_character_limit, asset_root, atlas_root)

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
	var node_start = _node_offsets(valid)[0]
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
	var wide: Dictionary = document.duplicate(true)
	for i in 512:
		wide.root.children.append({"id": "slot-%d" % i, "kind": "panel", "layout": document.root.layout, "children": []})
	var wide_bytes: PackedByteArray = codec.encode(wide, assets)
	if wide_bytes.is_empty() or wide_bytes.decode_u32(76) < 4097 * 10:
		_fail("GH-9 AC-2: could not create a node section large enough to check the count limit")
		return
	var nodes_start = wide_bytes.decode_u32(72)
	var offsets = _node_offsets(wide_bytes)
	malformed["node count"] = _changed(wide_bytes, nodes_start, 4097, true)
	malformed["non-root parent"] = _changed(wide_bytes, offsets[1], 2, true)
	var chain = wide_bytes.duplicate()
	for index in range(2, 64):
		chain.encode_u32(offsets[index], index - 1)
	_rehash(chain)
	if codec.decode(chain, assets).is_empty():
		_fail("GH-9 AC-2: valid 64-level tree was rejected: " + codec.error)
		return
	malformed["node depth"] = _changed(chain, offsets[64], 63, true)
	var loader = ObservedLoader.new()
	for label in malformed:
		var result = codec.build(malformed[label], loader, assets)
		if result != null:
			result.free()
		if result != null or loader.builds != 0 or codec.error.is_empty():
			_fail("GH-9 AC-2: malformed %s reached object creation or returned no diagnostic" % label)
			return
		if label == "node count" and codec.error != "nodes: Section count exceeds its limit or range":
			_fail("GH-9 AC-2: reader did not report the node count guard: " + codec.error)
			return
	var tree = codec.build(valid, loader, assets)
	if tree == null or loader.builds != 1:
		_fail("GH-9 AC-2: valid artifact did not reach object creation: " + codec.error)
		return
	tree.free()
	if not _preserves_scene_resolver(codec, assets, valid):
		_fail("GH-9 AC-2: a rejected binary build replaced the scene's image resolver")
		return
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
	if not _bounded_text(codec, assets):
		_fail("GH-9 AC-2: rendered binding text exceeded the character budget")
		return
	print("GH-9 AC-2: %d malformed artifacts rejected before object creation" % malformed.size())
	quit()

func _node_offsets(data: PackedByteArray) -> PackedInt32Array:
	var wire = Wire.new()
	wire.read_strings(Wire.Reader.new(data, data.decode_u32(48), data.decode_u32(52)))
	var nodes = Wire.Reader.new(data, data.decode_u32(72), data.decode_u32(76))
	var count = nodes.u32()
	wire.read_value(nodes)
	var offsets = PackedInt32Array()
	for i in count:
		offsets.append(nodes.pos)
		nodes.take(9)
		wire.read_value(nodes)
	return offsets

func _preserves_scene_resolver(codec, assets: String, binary: PackedByteArray) -> bool:
	var document = {
		"version": 1, "name": "attached scene", "viewport": {"width": 24, "height": 24},
		"root": {"id": "panel", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 24, "height": 24},
			"bind": {"image": "icon"}},
	}
	var maker = Loader.new()
	var scene = maker.load_document(document, true)
	if scene == null:
		return false
	var loader = Loader.new()
	loader.asset_base = assets.path_join("items")
	if not loader.bind_scene(scene):
		scene.free()
		return false
	loader.set_state({"icon": "sword.png"})
	var had_image = scene.get_node_or_null("UILImage") != null
	var rejected = codec.build(binary, loader, assets)
	var refused = rejected == null and codec.error.contains("already attached")
	if rejected != null:
		rejected.free()
	loader.set_state({"icon": "axe.png"})
	var current = scene.get_node_or_null("UILImage")
	var expected = Image.load_from_file(assets.path_join("items/axe.png"))
	var preserved = had_image and current != null and current.texture != null and expected != null
	preserved = preserved and current.texture.get_image().get_data() == expected.get_data()
	scene.free()
	return refused and preserved

func _bounded_text(codec, assets: String) -> bool:
	var layout = {"x": 0, "y": 0, "width": 200, "height": 32}
	var document = {
		"version": 1, "name": "text budget", "viewport": {"width": 200, "height": 32},
		"root": {"id": "panel", "kind": "panel", "layout": layout, "children": [
			{"id": "label", "kind": "label", "layout": layout, "text": "", "bind": {"text": "head{value}:{value}:tail"}},
		]},
	}
	var loader = Loader.new()
	var value = "한".repeat(2500)
	loader.set_state({"value": value})
	var tree = codec.build(codec.encode(document, assets), loader, assets)
	if tree == null:
		return false
	var label: Label = tree.get_child(0)
	var matches = label.text == "head" + value + ":" + value.substr(0, 1591)
	loader.set_state({"value": "ok"})
	matches = matches and label.text == "headok:ok:tail"
	for scalar in [42, 0.25, false]:
		loader.set_state({"value": scalar})
		matches = matches and label.text == "head%s:%s:tail" % [str(scalar), str(scalar)]
	for unsupported_value in [[1, 2], {"key": "value"}]:
		loader.set_state({"value": unsupported_value})
		matches = matches and label.text == "head::tail"
	tree.free()
	var json_loader = Loader.new()
	json_loader.set_state({"value": value})
	var json_tree = json_loader.load_document(document)
	if json_tree == null:
		return false
	matches = matches and json_tree.get_child(0).text == "head" + value + ":" + value + ":tail"
	for composite in [[1, 2], {"key": "value"}]:
		json_loader.set_state({"value": composite})
		var expected = "head%s:%s:tail" % [str(composite), str(composite)]
		matches = matches and json_tree.get_child(0).text == expected
	json_tree.free()
	return matches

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
