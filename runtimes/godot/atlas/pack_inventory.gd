extends SceneTree

const Packer = preload("res://atlas/inventory_atlas_packer.gd")

func _initialize() -> void:
	var args = OS.get_cmdline_user_args()
	if args.size() != 2 or not args[0].is_absolute_path() or not args[1].is_absolute_path():
		printerr("Usage: godot --headless --path runtimes/godot --script res://atlas/pack_inventory.gd -- <absolute asset root> <new absolute output directory>")
		quit(1)
		return
	var result = Packer.pack(args[0], args[1])
	for diagnostic in result.diagnostics:
		printerr("%s: %s" % [diagnostic.id, diagnostic.reason])
	if result.ok:
		print("Wrote inventory atlas to " + args[1])
	else:
		printerr(result.error)
	quit(0 if result.ok else 1)
