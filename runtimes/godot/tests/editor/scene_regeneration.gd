@tool
extends "res://addons/morph_uil_scene/editor_plugin.gd"

const SOURCE := "res://fixture.json"
const TARGET := "res://fixture.tscn"

func _enter_tree() -> void:
	super._enter_tree()
	EditorInterface.get_resource_filesystem().filesystem_changed.connect(_verify_regeneration, CONNECT_ONE_SHOT | CONNECT_DEFERRED)

# GH-2 AC-1
func _verify_regeneration() -> void:
	if not _open_source_from_menu():
		_fail("the registered project tool did not open the source dialog")
		return
	_source_dialog.hide()
	_write_source("First")
	_source_dialog.file_selected.emit(SOURCE)
	_target_dialog.hide()
	_target_dialog.file_selected.emit(TARGET)
	if not await _shows_label("First"):
		_fail("the editor did not open the first scene")
		return
	_write_source("Second")
	_source_dialog.file_selected.emit(SOURCE)
	_target_dialog.hide()
	_target_dialog.file_selected.emit(TARGET)
	if not _overwrite_dialog.visible or not await _shows_label("First"):
		_fail("the open scene was not held for confirmation")
		return
	_overwrite_dialog.hide()
	_overwrite_dialog.confirmed.emit()
	if not await _shows_label("Second"):
		_fail("an open scene still has the previous content after regeneration")
		return
	if not _preserves_unsaved_scene():
		_fail("regeneration changed the open scene, its undo history, or the disk file")
		return
	print("GH-2 AC-1: editor saved and refreshed a generated scene")
	get_tree().quit()

func _open_source_from_menu() -> bool:
	for menu: PopupMenu in EditorInterface.get_base_control().find_children("*", "PopupMenu", true, false):
		for index in menu.item_count:
			if menu.get_item_text(index) == MENU:
				menu.index_pressed.emit(index)
				return _source_dialog.visible
	return false

func _preserves_unsaved_scene() -> bool:
	var scene := EditorInterface.get_edited_scene_root()
	var label := scene.get_node("caption") as Label
	var manager := EditorInterface.get_editor_undo_redo()
	manager.create_action("Edit generated label")
	manager.add_do_property(label, "text", "Unsaved edit")
	manager.add_undo_property(label, "text", "Second")
	manager.commit_action()
	EditorInterface.mark_scene_as_unsaved()
	var history := manager.get_history_undo_redo(manager.get_object_history_id(scene))
	var version := history.get_version()
	var before := FileAccess.get_file_as_string(TARGET)
	_write_source("Third")
	_source_dialog.file_selected.emit(SOURCE)
	_target_dialog.hide()
	_target_dialog.file_selected.emit(TARGET)
	var current := EditorInterface.get_edited_scene_root().get_node("caption") as Label
	if not _error_dialog.visible or _overwrite_dialog.visible or current.text != "Unsaved edit":
		return false
	if not is_instance_valid(history) or not history.has_undo() or history.get_version() != version:
		return false
	if FileAccess.get_file_as_string(TARGET) != before or not history.undo() or current.text != "Second":
		return false
	_error_dialog.hide()
	_target_dialog.file_selected.emit(TARGET)
	return _error_dialog.visible and history.has_redo() and FileAccess.get_file_as_string(TARGET) == before

func _write_source(text: String) -> void:
	var source := FileAccess.open(SOURCE, FileAccess.WRITE)
	var layout := {"x": 0, "y": 0, "width": 128, "height": 96}
	source.store_string(JSON.stringify({
		"version": 1, "name": "Editor regression", "viewport": {"width": 128, "height": 96},
		"root": {"id": "screen", "kind": "panel", "layout": layout,
			"children": [{"id": "caption", "kind": "label", "layout": layout, "text": text}]},
	}))
	source.close()

func _shows_label(expected: String) -> bool:
	for frame in 120:
		await get_tree().process_frame
		var scene := EditorInterface.get_edited_scene_root()
		if scene != null and scene.scene_file_path == TARGET:
			var label := scene.get_node_or_null("caption") as Label
			if label != null and label.text == expected:
				return true
	return false

func _fail(reason: String) -> void:
	push_error("GH-2 AC-1: " + reason)
	get_tree().quit(1)
