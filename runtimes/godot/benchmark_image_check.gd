extends RefCounted

const Catalog = preload("res://atlas/asset_catalog.gd")

func matches(control: Control, reference: Variant, assets: String) -> bool:
	var node = control.get_node_or_null("UILImage") if control != null else null
	if reference == null:
		return control != null and node == null
	if not reference is String or not (node is TextureRect or node is NinePatchRect) or node.texture == null:
		return false
	var id: String = Catalog.id_for(reference)
	if id.is_empty(): return false
	var expected := Image.load_from_file(assets.path_join(id))
	if expected == null or expected.is_empty(): return false
	var texture: Texture2D = node.texture
	var region := Rect2()
	if texture is AtlasTexture:
		region = texture.region
		texture = texture.atlas
	elif node is NinePatchRect:
		region = node.region_rect
	if texture == null: return false
	var actual := texture.get_image()
	if actual == null or actual.is_empty(): return false
	if region.has_area():
		actual = actual.get_region(Rect2i(region))
	actual.convert(Image.FORMAT_RGBA8)
	expected.convert(Image.FORMAT_RGBA8)
	return actual.get_size() == expected.get_size() and actual.get_data() == expected.get_data()
