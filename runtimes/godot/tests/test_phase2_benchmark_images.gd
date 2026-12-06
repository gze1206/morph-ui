extends SceneTree

func _initialize() -> void:
	var script = load("res://benchmark_image_check.gd")
	if script == null:
		printerr("GH-27 AC-1: image observation checker is missing")
		quit(1)
		return
	var checker = script.new()
	var root := Control.new()
	var rect := TextureRect.new()
	rect.name = "UILImage"
	root.add_child(rect)
	var assets := ProjectSettings.globalize_path("res://../../games/assets")
	var sword := Image.load_from_file(assets.path_join("items/sword.png"))
	var potion := Image.load_from_file(assets.path_join("items/potion.png"))
	rect.texture = ImageTexture.create_from_image(sword)
	assert(checker.matches(root, "../games/assets/items/sword.png", assets))
	assert(not checker.matches(root, "../games/assets/items/potion.png", assets))
	rect.texture = null
	assert(not checker.matches(root, "../games/assets/items/sword.png", assets))
	var atlas_image := Image.create(sword.get_width() + 4, sword.get_height() + 4, false, Image.FORMAT_RGBA8)
	atlas_image.blit_rect(sword, Rect2i(Vector2i.ZERO, sword.get_size()), Vector2i(2, 2))
	var atlas := AtlasTexture.new()
	atlas.atlas = ImageTexture.create_from_image(atlas_image)
	atlas.region = Rect2(2, 2, sword.get_width(), sword.get_height())
	rect.texture = atlas
	assert(checker.matches(root, "items/sword.png", assets))
	assert(not checker.matches(root, "items/potion.png", assets))
	rect.texture = ImageTexture.create_from_image(potion)
	assert(checker.matches(root, "items/potion.png", assets))
	assert(not checker.matches(root, null, assets))
	rect.free()
	assert(checker.matches(root, null, assets))
	assert(not checker.matches(root, "items/sword.png", assets))
	root.free()
	print("GH-27 AC-1: image and atlas contents checked")
	quit()
