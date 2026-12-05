extends SceneTree

const Loader = preload("res://uil_loader.gd")
const Packer = preload("res://atlas/inventory_atlas_packer.gd")

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	# GH-9 AC-1
	var codec_script = ResourceLoader.load("res://binary/uil_binary.gd") if ResourceLoader.exists("res://binary/uil_binary.gd") else null
	if codec_script == null:
		_fail("GH-9 AC-1: binary encoder and reader are unavailable")
		return
	var codec = codec_script.new()
	var repo = ProjectSettings.globalize_path("res://../../").simplify_path()
	var assets = repo.path_join("games/assets")
	var fixtures = repo.path_join("tests/fixtures")
	var atlas = OS.get_temp_dir().path_join("morph-binary-test-%d" % OS.get_process_id())
	var packed = Packer.pack(assets, atlas)
	if packed.has("error"):
		_fail(str(packed.error))
		return
	var failure = _verify_equivalence(codec, assets, fixtures, atlas)
	for file in DirAccess.get_files_at(atlas):
		DirAccess.remove_absolute(atlas.path_join(file))
	DirAccess.remove_absolute(atlas)
	if not failure.is_empty():
		_fail("GH-9 AC-1: " + failure)
		return
	print("GH-9 AC-1: binary round trip, original and atlas passed")
	quit()

func _verify_equivalence(codec, assets: String, fixtures: String, atlas: String) -> String:
	var inventory = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("inventory/24-6.json")))
	var behavior = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("uil-v1/behavior.json")))
	var unicode: Dictionary = behavior.duplicate(true)
	unicode.root.children[2].text = "\ufeffHello"
	var unicode_binary: PackedByteArray = codec.encode(unicode, assets)
	if unicode_binary.is_empty() or not _same_document(codec.decode(unicode_binary, assets), unicode):
		return "leading U+FEFF did not round trip (%s)" % codec.error
	for document in [inventory, behavior]:
		var binary: PackedByteArray = codec.encode(document, assets)
		if binary.is_empty():
			return "encoding %s failed (%s)" % [document.name, codec.error]
		if binary != codec.encode(document, assets):
			return "nondeterministic encoding for " + document.name
		if not _same_document(codec.decode(binary, assets), document):
			return "round trip differed for %s (%s)" % [document.name, codec.error]
	var hud = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("uil-v1/hud.json")))
	var hud_binary: PackedByteArray = codec.encode(hud, assets)
	if hud_binary.is_empty() or not _same_document(codec.decode(hud_binary, assets), hud):
		return "HUD round trip differed (%s)" % codec.error
	var scenarios = [
		[inventory, [
			{"slotIcon0": "items/sword.png", "slotFrame0": "ui/rarity/small-rare.png"},
			{"slotIcon0": "items/axe.png", "slotFrame0": "ui/rarity/small-epic.png"},
			{"slotIcon0": "unregistered.png"},
		]],
		[behavior, [
			{"ratio": 0.5, "open": true, "gold": 7, "art": "ui/panel-frame-small.png"},
			{"ratio": 2, "open": false, "gold": null, "art": ""},
		]],
	]
	for atlas_root in ["", atlas]:
		for scenario in scenarios:
			var failure = _compare_trees(codec, scenario[0], scenario[1], assets, atlas_root)
			if not failure.is_empty():
				return failure
	return ""

func _compare_trees(codec, document: Dictionary, states: Array, assets: String, atlas_root: String) -> String:
	var json_loader = Loader.new()
	var binary_loader = Loader.new()
	if not json_loader.configure_atlas(assets, atlas_root):
		return "could not configure fixture assets"
	var binary: PackedByteArray = codec.encode(document, assets)
	var json_tree = json_loader.load_document(document)
	var binary_tree = codec.build(binary, binary_loader, assets, atlas_root)
	if json_tree == null or binary_tree == null:
		if json_tree != null:
			json_tree.free()
		if binary_tree != null:
			binary_tree.free()
		return "could not build trees (%s)" % codec.error
	root.add_child(json_tree)
	root.add_child(binary_tree)
	var matches = true
	for state in states:
		json_loader.set_state(state)
		binary_loader.set_state(state)
		matches = matches and _describe(json_tree) == _describe(binary_tree)
	if document.name == "inventory":
		matches = matches and _uses_atlas(binary_tree) == (not atlas_root.is_empty())
	var json_events = _click(json_loader, json_tree)
	matches = matches and not json_events.is_empty() and json_events == _click(binary_loader, binary_tree)
	json_tree.free()
	binary_tree.free()
	if not matches:
		return "render properties or click events differ (atlas %s)" % (not atlas_root.is_empty())
	return ""

func _uses_atlas(tree: Control) -> bool:
	for patch in tree.find_children("UILImage", "NinePatchRect", true, false):
		if patch.region_rect.has_area():
			return true
	for rect in tree.find_children("UILImage", "TextureRect", true, false):
		if rect.texture is AtlasTexture:
			return true
	return false

func _same_document(actual: Dictionary, expected: Dictionary) -> bool:
	if actual.has("version"):
		actual.version = float(actual.version)
	return JSON.stringify(actual, "", true, true) == JSON.stringify(expected, "", true, true)

func _click(loader, control: Control) -> Array:
	var events = []
	loader.uil_event.connect(func(event, id): events.append([event, id]))
	var buttons = control.find_children("*", "Button", true, false)
	if not buttons.is_empty():
		buttons.front().pressed.emit()
	return events

func _describe(control: Control) -> Array:
	var fields = [control.get_class(), control.get_meta("uil_id", ""), control.position, control.size, control.visible, control.clip_contents]
	if control is Label or control is Button:
		fields.append(control.text)
	if control is NinePatchRect:
		fields.append([control.region_rect, control.patch_margin_left, control.patch_margin_top, control.patch_margin_right, control.patch_margin_bottom])
	if (control is TextureRect or control is NinePatchRect) and control.texture != null:
		fields.append(control.texture.get_image().get_data())
	for child in control.get_children():
		fields.append(_describe(child))
	return fields

func _fail(reason: String) -> void:
	printerr(reason)
	quit(1)
