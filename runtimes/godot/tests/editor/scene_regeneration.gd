@tool
extends "res://addons/morph_uil_scene/editor_plugin.gd"

const SOURCE := "res://fixture.json"
const TARGET := "res://fixture.tscn"

func _enter_tree() -> void:
	super._enter_tree()
	EditorInterface.get_resource_filesystem().filesystem_changed.connect(_verify_regeneration, CONNECT_ONE_SHOT | CONNECT_DEFERRED)

# GH-2 AC-1
func _verify_regeneration() -> void:
	_choose_source()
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
	if not await _shows_label("Second"):
		_fail("an open scene still has the previous content after regeneration")
		return
	print("GH-2 AC-1: editor saved and refreshed a generated scene")
	get_tree().quit()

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
