extends SceneTree

const BinaryUil = preload("uil_binary.gd")

func _initialize() -> void:
	var args = OS.get_cmdline_user_args()
	if args.size() != 3 or not args[0].is_absolute_path() or not args[1].is_absolute_path() or not args[2].is_absolute_path():
		_fail("Usage: godot --headless --path runtimes/godot --script res://binary/emit_uil.gd -- <asset root> <input UIL JSON> <new binary file> (absolute paths)")
		return
	if FileAccess.file_exists(args[2]):
		_fail("Output already exists")
		return
	var codec = BinaryUil.new()
	var source = codec.read_file(args[1])
	if not codec.error.is_empty():
		_fail(codec.error)
		return
	var text = source.get_string_from_utf8()
	var parser = JSON.new()
	if text.to_utf8_buffer() != source or parser.parse(text) != OK:
		_fail("Invalid UIL JSON at line %d: %s" % [parser.get_error_line(), parser.get_error_message()])
		return
	var bytes = codec.encode(parser.data, args[0])
	if bytes.is_empty():
		_fail(codec.error)
		return
	var output = FileAccess.open(args[2], FileAccess.WRITE)
	if output == null or not output.store_buffer(bytes):
		_fail("Could not write binary UIL")
		return
	output.close()
	print("Wrote %d bytes" % bytes.size())
	quit()

func _fail(reason: String) -> void:
	printerr(reason)
	quit(1)
