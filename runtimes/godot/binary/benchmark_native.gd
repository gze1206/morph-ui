extends Node2D

const Resolver = preload("res://atlas/asset_resolver.gd")

var _icons: Array[Texture2D] = []

func prepare(asset_root: String, state: Dictionary) -> bool:
	texture_filter = CanvasItem.TEXTURE_FILTER_NEAREST
	var resolver = Resolver.new()
	if not resolver.configure(asset_root, ""):
		return false
	for i in 24:
		var image = resolver.resolve(state["slotImage%d" % i])
		if image.is_empty():
			return false
		_icons.append(image.texture)
	return true

func _draw() -> void:
	draw_rect(Rect2(0, 0, 640, 320), Color("#152235"))
	for i in _icons.size():
		@warning_ignore("integer_division")
		var slot = Rect2(132 + i % 6 * 64, 36 + i / 6 * 64, 56, 56)
		draw_rect(slot, Color("#284364"))
		draw_texture_rect(_icons[i], slot, false)
