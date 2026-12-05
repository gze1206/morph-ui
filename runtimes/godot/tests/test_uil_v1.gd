extends SceneTree

const Loader = preload("res://uil_loader.gd")

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	var count = _verify_fixtures()
	if count == 0:
		quit(1)
		return
	print("GH-1 AC-3 Godot UIL v1: %d shared cases passed" % count)
	quit()

func _verify_fixtures() -> int:
	var repo = ProjectSettings.globalize_path("res://../../").simplify_path()
	var fixtures = repo.path_join("tests/fixtures")
	var cases = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join("uil-v1/cases.json")))
	assert(cases is Array and not cases.is_empty(), "Missing UIL v1 cases")
	for entry in cases:
		var data = entry.get("document")
		if entry.has("path"):
			data = JSON.parse_string(FileAccess.get_file_as_string(fixtures.path_join(entry.path)))
		assert(data is Dictionary, "%s: missing UIL input" % entry.id)
		var loader = Loader.new()
		loader.asset_base = repo.path_join("runtimes")
		var tree = loader.load_document(data)
		var expected = entry.diagnostics.godot
		if expected == null:
			assert(tree != null, "%s: %s" % [entry.id, loader.error])
			var tree_matches = _preserves_tree(data.root, tree)
			var behavior_matches = true
			if entry.has("observations"):
				root.add_child(tree)
				behavior_matches = _verify_behavior(loader, tree, entry.observations)
			tree.free()
			assert(tree_matches, "%s: logical tree differs" % entry.id)
			assert(behavior_matches, "%s: behavior differs" % entry.id)
		else:
			assert(tree == null and loader.error == expected, "%s: expected '%s', got '%s'" % [entry.id, expected, loader.error])
	return cases.size()

func _preserves_tree(data: Dictionary, control: Control) -> bool:
	if data.id != control.get_meta("uil_id"):
		return false
	var expected = data.get("children", [])
	var actual = control.get_children().filter(func(child): return child.has_meta("uil_id"))
	if expected.size() != actual.size():
		return false
	for i in expected.size():
		if not _preserves_tree(expected[i], actual[i]):
			return false
	return true

func _verify_behavior(loader, tree: Control, expected: Dictionary) -> bool:
	var by_id = {}
	for child in tree.get_children():
		by_id[child.get_meta("uil_id")] = child
	var boundary: Control = by_id[expected.boundary.id]
	assert(tree.clip_contents)
	assert([boundary.position.x, boundary.position.y, boundary.size.x, boundary.size.y] == expected.boundary.local)
	assert([boundary.global_position.x, boundary.global_position.y, boundary.size.x, boundary.size.y] == expected.boundary.absolute)
	var patch = by_id[expected.slice.id].get_node("UILImage")
	assert(patch is NinePatchRect)
	assert(patch.texture.get_width() == expected.slice.sourceWidth)
	var margins = PackedInt32Array([patch.patch_margin_left, patch.patch_margin_top, patch.patch_margin_right, patch.patch_margin_bottom])
	assert(margins == PackedInt32Array(expected.slice.margins))
	var received = []
	loader.uil_event.connect(func(event, id): received.append({"event": event, "id": id}))
	by_id[expected.click.id].pressed.emit()
	assert(received == [expected.click])
	for difference in expected.clickDifferences:
		received.clear()
		var control = by_id[difference.id]
		if control is Button:
			control.pressed.emit()
		var events = [] if difference.godot == null else [{"id": difference.id, "event": difference.godot}]
		assert(received == events)
	var panel: Control = by_id[expected.bindings.panelId]
	var label: Label = by_id[expected.bindings.labelId]
	for step in expected.bindings.steps:
		loader.set_state(step.state)
		assert(label.text == step.text, "Expected '%s', got '%s'" % [step.text, label.text])
		assert(panel.size.x == step.width and panel.visible == step.visible)
		var image = Image.load_from_file(loader.asset_base.path_join(step.image))
		assert(panel.get_node("UILImage").texture.get_image().get_data() == image.get_data())
	return true
