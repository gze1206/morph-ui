@tool
extends EditorPlugin

const Exporter = preload("scene_exporter.gd")
const MENU := "Generate Scene from UIL…"

var _source_dialog: EditorFileDialog
var _target_dialog: EditorFileDialog
var _error_dialog: AcceptDialog
var _source_path: String

func _enter_tree() -> void:
	_source_dialog = EditorFileDialog.new()
	_source_dialog.title = "Select UIL JSON"
	_source_dialog.access = EditorFileDialog.ACCESS_FILESYSTEM
	_source_dialog.file_mode = EditorFileDialog.FILE_MODE_OPEN_FILE
	_source_dialog.add_filter("*.json", "UIL JSON")
	_source_dialog.file_selected.connect(_choose_target)
	add_child(_source_dialog)
	_target_dialog = EditorFileDialog.new()
	_target_dialog.title = "Save Generated UIL Scene"
	_target_dialog.access = EditorFileDialog.ACCESS_RESOURCES
	_target_dialog.file_mode = EditorFileDialog.FILE_MODE_SAVE_FILE
	_target_dialog.add_filter("*.tscn", "Godot scene")
	_target_dialog.file_selected.connect(_save)
	add_child(_target_dialog)
	_error_dialog = AcceptDialog.new()
	_error_dialog.title = "UIL Scene Generation Failed"
	add_child(_error_dialog)
	add_tool_menu_item(MENU, _choose_source)

func _exit_tree() -> void:
	remove_tool_menu_item(MENU)
	_source_dialog.queue_free()
	_target_dialog.queue_free()
	_error_dialog.queue_free()

func _choose_source() -> void:
	_source_dialog.popup_centered_ratio(0.7)

func _choose_target(path: String) -> void:
	_source_path = path
	_target_dialog.current_file = path.get_file().get_basename() + ".tscn"
	_target_dialog.popup_centered_ratio(0.7)

func _save(path: String) -> void:
	var source := FileAccess.open(_source_path, FileAccess.READ)
	if source == null:
		_show_error("Could not open UIL JSON: " + error_string(FileAccess.get_open_error()))
		return
	var error := Exporter.new().save_scene(source.get_as_text(), path, _source_path.get_base_dir())
	if not error.is_empty():
		_show_error(error)
		return
	EditorInterface.get_resource_filesystem().scan()
	if path in EditorInterface.get_open_scenes():
		EditorInterface.reload_scene_from_path(path)
	EditorInterface.open_scene_from_path(path)

func _show_error(message: String) -> void:
	_error_dialog.dialog_text = message
	_error_dialog.popup_centered()
