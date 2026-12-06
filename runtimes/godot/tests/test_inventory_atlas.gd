extends SceneTree

const PACKER = "res://atlas/inventory_atlas_packer.gd"
const Loader = preload("res://uil_loader.gd")
const FRAME = "ui/panel-frame-small.png"
const SWORD = "items/sword.png"

func _initialize() -> void:
	call_deferred("_run")

func _run() -> void:
	if not ResourceLoader.exists(PACKER):
		push_error("GH-8 AC-1: inventory atlas packer is unavailable")
		quit(1)
		return
	var asset_root = ProjectSettings.globalize_path("res://../../games/assets").simplify_path()
	var work = "user://atlas-test-%d-%d" % [OS.get_process_id(), Time.get_ticks_usec()]
	var first = work.path_join("first")
	var second = work.path_join("second")
	var packer = load(PACKER)
	var result: Dictionary = packer.pack(asset_root, first)
	var repeated: Dictionary = packer.pack(asset_root, second)
	var passed = _compare_packs(asset_root, first, second, result, repeated)
	if passed:
		passed = await _compare_runtime(asset_root, first)
	if passed:
		passed = _check_diagnostics(asset_root, work, packer)
	if passed:
		passed = _check_benchmark(asset_root, second)
	_remove_output(first)
	_remove_output(second)
	DirAccess.remove_absolute(work)
	quit(0 if passed else 1)

func _compare_packs(asset_root: String, first: String, second: String, result: Dictionary, repeated: Dictionary) -> bool:
	if not result.ok or not repeated.ok:
		return _fail("packing failed: %s / %s" % [result, repeated])
	var names = DirAccess.get_files_at(first)
	if names != DirAccess.get_files_at(second) or names.size() < 2:
		return _fail("output names differ or pages are missing")
	for name in names:
		if FileAccess.get_file_as_bytes(first.path_join(name)) != FileAccess.get_file_as_bytes(second.path_join(name)):
			return _fail("output bytes differ: " + name)
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(first.path_join("atlas.json")))
	var catalog = JSON.parse_string(FileAccess.get_file_as_string(asset_root.path_join("manifest.json")))
	var expected = ["ui/panel-frame-small.png", "ui/inventory.png", "ui/button.png"]
	for item in catalog.items:
		expected.append("items/%s.png" % item.id)
	for rarity in catalog.rarity:
		expected.append("ui/rarity/%s.png" % rarity)
		expected.append("ui/rarity/small-%s.png" % rarity)
	if manifest.entries.size() != expected.size():
		return _fail("expected %d inventory images, got %d" % [expected.size(), manifest.entries.size()])
	var images = {}
	for page in manifest.pages:
		var image = Image.load_from_file(first.path_join(page.file))
		if image == null or image.get_size() != Vector2i(page.width, page.height):
			return _fail("incorrect page dimensions: " + page.file)
		images[page.file] = image
	for id in expected:
		if not manifest.entries.has(id):
			return _fail("missing inventory reference: " + id)
		var entry = manifest.entries[id]
		var source = Image.load_from_file(asset_root.path_join(id))
		var region = Rect2i(entry.x, entry.y, entry.width, entry.height)
		var page: Image = images[entry.page]
		if source.get_size() != region.size or region.size != Vector2i(entry.sourceWidth, entry.sourceHeight):
			return _fail("incorrect source dimensions: " + id)
		if page.get_region(region).get_data() != source.get_data():
			return _fail("page pixels differ from source: " + id)
		if page.get_pixel(entry.x - 1, entry.y - 1) != source.get_pixel(0, 0):
			return _fail("page padding differs from edge pixel: " + id)
	if PackedInt32Array(manifest.entries["ui/panel-frame-small.png"].slice) != PackedInt32Array([43, 60, 43, 55]):
		return _fail("source nine-slice margins differ")
	print("GH-8 AC-1: %d regions match their sources and repeat byte-for-byte" % expected.size())
	return true

func _compare_runtime(asset_root: String, directory: String) -> bool:
	var packed = Loader.new()
	if not packed.has_method("configure_atlas"):
		return _fail("Godot atlas resolver is unavailable", 2)
	if not packed.call("configure_atlas", asset_root, directory):
		return _fail("Godot atlas configuration failed", 2)
	var originals = Loader.new()
	originals.asset_base = asset_root
	var document = {
		"version": 1, "name": "inventory images", "viewport": {"width": 400, "height": 360},
		"root": {
			"id": "frame", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 400, "height": 360},
			"style": {"image": FRAME, "imageSlice": [43, 60, 43, 55]},
			"children": [{
				"id": "slot", "kind": "panel", "layout": {"x": 48, "y": 66, "width": 44, "height": 44},
				"style": {"image": SWORD, "background": "#202934"}, "bind": {"image": "icon"},
			}],
		},
	}
	var baseline = originals.load_document(document)
	var atlas = packed.load_document(document)
	if baseline == null or atlas == null:
		return _fail("comparison document failed to load", 2)
	var base_frame = baseline.get_node_or_null("UILImage")
	var atlas_frame = atlas.get_node_or_null("UILImage")
	var base_slot = _find_control(baseline, "slot")
	var atlas_slot = _find_control(atlas, "slot")
	var valid = base_frame is NinePatchRect and atlas_frame is NinePatchRect \
		and atlas_frame.region_rect.size == Vector2(255, 375) and atlas_frame.region_rect.position != Vector2.ZERO \
		and _slice_margins(base_frame) == _slice_margins(atlas_frame) \
		and _same_image(base_frame, atlas_frame) and base_slot != null and atlas_slot != null
	# Canonical, legacy, unpacked, cleared and rejected bindings all use the same target path.
	for next_id in ["items/potion.png", "../games/assets/items/armor.png", "ui/health-bar.png", "", "../items/axe.png", "items/unregistered.png"]:
		if not valid:
			break
		var base_id = next_id.trim_prefix("../games/assets/")
		if next_id in ["../items/axe.png", "items/unregistered.png"]:
			base_id = ""
		packed.set_state({"icon": next_id})
		originals.set_state({"icon": base_id})
		var base_icon = base_slot.get_node_or_null("UILImage")
		var atlas_icon = atlas_slot.get_node_or_null("UILImage")
		valid = base_icon is TextureRect and atlas_icon is TextureRect and _same_image(base_icon, atlas_icon)
		if valid:
			valid = (atlas_icon.texture is AtlasTexture) == (next_id != "ui/health-bar.png")
			valid = valid and atlas_icon.texture_filter == CanvasItem.TEXTURE_FILTER_NEAREST
	if valid and DisplayServer.get_name() != "headless":
		packed.set_state({"icon": "items/potion.png"})
		originals.set_state({"icon": "items/potion.png"})
		valid = await _compare_drawn_pixels(baseline, atlas)
	baseline.free()
	atlas.free()
	if not valid:
		return _fail("Godot regions, nine-slice or binding fallbacks differ", 2)
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(directory.path_join("atlas.json")))
	DirAccess.remove_absolute(directory.path_join(manifest.entries[FRAME].page))
	var fallback = Loader.new()
	fallback.call("configure_atlas", asset_root, directory)
	var fallback_tree = fallback.load_document(document)
	var fallback_frame = fallback_tree.get_node_or_null("UILImage")
	valid = fallback_frame is NinePatchRect and fallback_frame.region_rect == Rect2() \
		and fallback_frame.texture.get_size() == Vector2(255, 375)
	fallback_tree.free()
	if not valid:
		return _fail("missing page did not fall back to the original", 2)
	print("GH-8 AC-2: Godot regions, nine-slice, binding and fallback match originals")
	return true

func _compare_drawn_pixels(baseline: Control, atlas: Control) -> bool:
	var viewports: Array[SubViewport] = []
	for tree in [baseline, atlas]:
		var viewport = SubViewport.new()
		viewport.size = Vector2i(400, 360)
		viewport.transparent_bg = true
		viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
		root.add_child(viewport)
		viewport.add_child(tree)
		viewports.append(viewport)
	await RenderingServer.frame_post_draw
	var original = viewports[0].get_texture().get_image()
	var packed = viewports[1].get_texture().get_image()
	for viewport in viewports:
		viewport.remove_child(viewport.get_child(0))
		viewport.free()
	if original == null or packed == null or original.get_used_rect().get_area() == 0:
		return _fail("Godot produced no comparison frame", 2)
	if original.get_data() != packed.get_data():
		return _fail("rendered Godot frame differs", 2)
	var frame_dir := OS.get_environment("MORPH_FRAME_DIR")
	if not frame_dir.is_empty():
		if original.save_png(frame_dir.path_join("original.png")) != OK or packed.save_png(frame_dir.path_join("atlas.png")) != OK:
			return _fail("could not save comparison frames", 2)
	print("GH-8 AC-2: Godot 400x360 rendered frames match byte-for-byte")
	return true

func _find_control(tree: Control, id: String) -> Control:
	for child in tree.get_children():
		if child.get_meta("uil_id", "") == id:
			return child
	return null

func _slice_margins(patch: NinePatchRect) -> Vector4i:
	return Vector4i(patch.patch_margin_left, patch.patch_margin_top, patch.patch_margin_right, patch.patch_margin_bottom)

func _same_image(source: Control, candidate: Control) -> bool:
	var texture: Texture2D = candidate.texture
	var image: Image
	if texture is AtlasTexture:
		image = texture.atlas.get_image().get_region(Rect2i(texture.region))
	elif candidate is NinePatchRect and candidate.region_rect.has_area():
		image = texture.get_image().get_region(Rect2i(candidate.region_rect))
	else:
		image = texture.get_image()
	return image.get_data() == source.texture.get_image().get_data()

func _check_diagnostics(asset_root: String, work: String, packer) -> bool:
	var fixture = work.path_join("invalid-assets")
	DirAccess.make_dir_recursive_absolute(fixture.path_join("items"))
	var file = FileAccess.open(fixture.path_join("manifest.json"), FileAccess.WRITE)
	var linked = OS.get_name() == "Linux"
	file.store_string(JSON.stringify({
		"images": [
			{"path": SWORD, "width": 64, "height": 64},
			{"path": "items/missing.png", "width": 64, "height": 64},
			{"path": "items/oversize.png", "width": 1023, "height": 1},
			{"path": "items/profile.png", "width": 64, "height": 64},
			{"path": "items/bad-width.png", "width": [64], "height": 64},
			{"path": "items/bad-slice.png", "width": 64, "height": 64, "slice": {"left": 64, "top": 0, "right": 0, "bottom": 0}},
			{"path": "items/bad-decode.png", "width": 64, "height": 64},
			{"path": "items/runtime-oversize.png", "width": 2049, "height": 1},
			{"path": "items/linked.png", "width": 64, "height": 64},
		],
		"items": [{"id": "sword"}, {"id": "missing"}, {"id": "oversize"}, {"id": "profile"}, {"id": "bad-width"},
			{"id": "bad-slice"}, {"id": "bad-decode"}, {"id": "runtime-oversize"}, {"id": "linked"}],
	}))
	file.close()
	var sword = FileAccess.get_file_as_bytes(asset_root.path_join(SWORD))
	var copy = FileAccess.open(fixture.path_join(SWORD), FileAccess.WRITE)
	copy.store_buffer(sword)
	copy.close()
	DirAccess.copy_absolute(fixture.path_join(SWORD), fixture.path_join("items/bad-width.png"))
	DirAccess.copy_absolute(fixture.path_join(SWORD), fixture.path_join("items/bad-slice.png"))
	Image.create_empty(1023, 1, false, Image.FORMAT_RGBA8).save_png(fixture.path_join("items/oversize.png"))
	Image.create_empty(2049, 1, false, Image.FORMAT_RGBA8).save_png(fixture.path_join("items/runtime-oversize.png"))
	var broken = sword.duplicate()
	for i in range(33, broken.size() - 4):
		if broken.slice(i, i + 4) == PackedByteArray([73, 68, 65, 84]):
			broken[i + 4] = broken[i + 4] ^ 255
			break
	var corrupt = FileAccess.open(fixture.path_join("items/bad-decode.png"), FileAccess.WRITE)
	corrupt.store_buffer(broken)
	corrupt.close()
	var outside = work.path_join("outside.png")
	if linked:
		DirAccess.copy_absolute(fixture.path_join(SWORD), outside)
		var items_dir = DirAccess.open(fixture.path_join("items"))
		if items_dir.create_link(ProjectSettings.globalize_path(outside), "linked.png") != OK:
			return _fail("could not create external PNG link fixture", 2)
	var profile = FileAccess.open(fixture.path_join("items/profile.png"), FileAccess.WRITE)
	profile.store_buffer(sword.slice(0, 33))
	profile.store_buffer(PackedByteArray([0, 0, 0, 4, 103, 65, 77, 65, 0, 0, 177, 143, 11, 252, 97, 5]))
	profile.store_buffer(sword.slice(33))
	profile.close()
	var output = work.path_join("diagnostics")
	var report: Dictionary = packer.pack(fixture, output)
	var by_id = {}
	for diagnostic in report.diagnostics:
		by_id[diagnostic.id] = diagnostic.reason
	var background_only = _check_background_fallback(fixture)
	_remove_output(output)
	_remove_output(fixture.path_join("items"))
	_remove_output(fixture)
	if linked:
		DirAccess.remove_absolute(outside)
	if not report.ok or by_id.get("items/missing.png") != "missing PNG" \
		or by_id.get("items/oversize.png") != "image exceeds page limits" \
		or by_id.get("items/profile.png") != "unsupported PNG color metadata: gAMA" \
		or by_id.get("items/bad-width.png") != "invalid catalog dimensions" \
		or by_id.get("items/bad-slice.png") != "nine-slice margins exceed image" \
		or by_id.get("items/bad-decode.png") != "PNG decode failed" \
		or (linked and by_id.get("items/linked.png") != "linked PNG path is unsupported"):
		return _fail("missing or incompatible source diagnostics differ: %s" % by_id, 2)
	if not background_only:
		return _fail("unavailable or oversized images did not preserve the background", 2)
	print("GH-8 AC-2: missing, oversized and incompatible PNGs diagnosed")
	return true

func _check_background_fallback(fixture: String) -> bool:
	var loader = Loader.new()
	if not loader.configure_atlas(fixture, ""):
		return false
	var document = {
		"version": 1, "name": "background fallback", "viewport": {"width": 32, "height": 32},
		"root": {
			"kind": "panel", "id": "root", "layout": {"x": 0, "y": 0, "width": 32, "height": 32},
			"style": {"image": "items/missing.png", "background": "#202934"}, "bind": {"image": "icon"},
		},
	}
	var tree = loader.load_document(document)
	if not tree is ColorRect:
		return false
	loader.set_state({"icon": "items/runtime-oversize.png"})
	var unchanged = tree.color == Color("#202934") and tree.get_node_or_null("UILImage") == null
	loader.set_state({"icon": "items/linked.png"})
	unchanged = unchanged and tree.get_node_or_null("UILImage") == null
	tree.free()
	return unchanged

func _check_benchmark(asset_root: String, atlas_dir: String) -> bool:
	var script = "res://atlas/benchmark_inventory.gd"
	if not ResourceLoader.exists(script):
		return _fail("inventory benchmark is unavailable", 3)
	var project = ProjectSettings.globalize_path("res://")
	var fixture = ProjectSettings.globalize_path("res://../../tests/fixtures/inventory/24-6.json").simplify_path()
	var output: Array = []
	var args = ["--headless", "--path", project, "--script", script, "--",
		asset_root, ProjectSettings.globalize_path(atlas_dir), fixture, "2"]
	var exit_code = OS.execute(OS.get_executable_path(), args, output, true)
	if exit_code != 0:
		return _fail("benchmark exited %d: %s" % [exit_code, output], 3)
	var report: Variant = null
	for line in String(output[0]).split("\n"):
		if line.begins_with("{"):
			report = JSON.parse_string(line)
	if not report is Dictionary or report.get("repetitions") != 2 or report.get("items") != 24 \
		or report.get("imageControls") != 49 or report.get("originalPngBytes", 0) <= 0 or report.get("atlasBytes", 0) <= 0 \
		or report.get("original", {}).get("medianMs", 0) <= 0 or report.get("atlas", {}).get("medianMs", 0) <= 0:
		return _fail("benchmark did not report sizes and timings for both paths: %s" % output, 3)
	var manifest = JSON.parse_string(FileAccess.get_file_as_string(atlas_dir.path_join("atlas.json")))
	var page = atlas_dir.path_join(manifest.entries[FRAME].page)
	if Image.create_empty(1, 1, false, Image.FORMAT_RGBA8).save_png(page) != OK:
		return _fail("could not substitute the active atlas page", 3)
	output.clear()
	var failed_code = OS.execute(OS.get_executable_path(), args, output, true)
	if failed_code != 1 or not String(output[0]).contains("Atlas benchmark encountered original fallback"):
		return _fail("benchmark accepted a run with original fallback (exit %d)" % failed_code, 3)
	print("GH-8 AC-3: inventory size and timing report verified")
	return true

func _fail(message: String, criterion: int = 1) -> bool:
	push_error("GH-8 AC-%d: %s" % [criterion, message])
	return false

func _remove_output(path: String) -> void:
	for file in DirAccess.get_files_at(path):
		DirAccess.remove_absolute(path.path_join(file))
	DirAccess.remove_absolute(path)
