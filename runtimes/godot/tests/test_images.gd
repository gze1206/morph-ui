extends SceneTree
const Loader = preload("res://uil_loader.gd")
func _initialize() -> void:
 var asset_dir = "user://uil-assets"
 DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(asset_dir))
 var image = Image.create(8, 8, false, Image.FORMAT_RGBA8)
 image.fill(Color.WHITE)
 assert(image.save_png(asset_dir.path_join("frame.png")) == OK)
 var loader = Loader.new()
 loader.asset_base = asset_dir
 var document = {"version": 1, "name": "images", "viewport": {"width": 100, "height": 100}, "root": {"id": "root", "kind": "panel", "layout": {"x": 0, "y": 0, "width": 100, "height": 100}, "style": {"image": "frame.png", "imageSlice": [1, 2, 3, 4], "imageTint": "#ff0000"}}}
 var root = loader.load_document(document)
 assert(root != null)
 var patch = root.get_child(0)
 assert(patch is NinePatchRect)
 assert(patch.patch_margin_left == 1 and patch.patch_margin_top == 2 and patch.patch_margin_right == 3 and patch.patch_margin_bottom == 4)
 assert(patch.texture_filter == CanvasItem.TEXTURE_FILTER_NEAREST and patch.modulate == Color.RED)
 root.free()
 document.root.style.erase("imageSlice")
 root = loader.load_document(document)
 assert(root.get_child(0) is TextureRect)
 root.free()
 document.root.style.image = "missing.png"
 document.root.style.background = "#123456"
 root = loader.load_document(document)
 assert(root != null and root.get_child_count() == 0 and root.color == Color("#123456"))
 root.free()
 document.root.style.imageSlice = [1, 2, 3]
 assert(loader.load_document(document) == null)
 DirAccess.remove_absolute(ProjectSettings.globalize_path(asset_dir.path_join("frame.png")))
 DirAccess.remove_absolute(ProjectSettings.globalize_path(asset_dir))
 print("UIL image tests passed")
 quit()
