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
	var world_ok = _verify_equivalence(codec, assets, fixtures, atlas)
	for file in DirAccess.get_files_at(atlas):
		DirAccess.remove_absolute(atlas.path_join(file))
	DirAccess.remove_absolute(atlas)
	if not world_ok:
		_fail("GH-9 AC-1: " + codec.error)
		return
	print("GH-9 AC-1: binary round trip, original and atlas passed")
	quit()

func _verify_equivalence(codec, assets: String, fixtures: String, atlas: String) -> bool:
	var inventory = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("inventory/24-6.json")))
	var behavior = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("uil-v1/behavior.json")))
	for document in [inventory, behavior]:
		var binary: PackedByteArray = codec.encode(document, assets)
		if binary.is_empty() or binary != codec.encode(document, assets) or codec.decode(binary, assets) != document:
			return false
	var hud = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("uil-v1/hud.json")))
	var hud_binary: PackedByteArray = codec.encode(hud, assets)
	if hud_binary.is_empty() or codec.decode(hud_binary, assets) != hud:
		return false
	var first_slot = {"slotIcon0": "items/sword.png", "slotFrame0": "ui/rarity/small-rare.png"}
	var second_slot = {"slotIcon0": "items/axe.png", "slotFrame0": "ui/rarity/small-epic.png"}
	for atlas_root in ["", atlas]:
		var json_loader = Loader.new()
		var binary_loader = Loader.new()
		if not json_loader.configure_atlas(assets, atlas_root):
			return false
		var binary: PackedByteArray = codec.encode(inventory, assets)
		var json_tree = json_loader.load_document(inventory)
		var binary_tree = codec.build(binary, binary_loader, assets, atlas_root)
		if json_tree == null or binary_tree == null:
			if json_tree != null:
				json_tree.free()
			return false
		root.add_child(json_tree)
		root.add_child(binary_tree)
		var matches = true
		for state in [first_slot, second_slot, {"slotIcon0": "unregistered.png"}]:
			json_loader.set_state(state)
			binary_loader.set_state(state)
			matches = matches and _describe(json_tree) == _describe(binary_tree)
		var json_events = _click(json_loader, json_tree)
		matches = matches and not json_events.is_empty() and json_events == _click(binary_loader, binary_tree)
		json_tree.free()
		binary_tree.free()
		if not matches:
			return false
	return true

func _click(loader, control: Control) -> Array:
	var events = []
	loader.uil_event.connect(func(event, id): events.append([event, id]))
	for child in control.find_children("*", "Button", true, false):
		child.pressed.emit()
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
