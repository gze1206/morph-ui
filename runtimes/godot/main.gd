extends Control

const Loader = preload("res://uil_loader.gd")
var loader = Loader.new()
var path = ""
var watching = false
var last_content = ""
var current: Control
var status: Label
var elapsed = 0.0

func _ready() -> void:
 var check = false
 var atlas_dir = ""
 var atlas_asset_root = ProjectSettings.globalize_path("res://../../games/assets").simplify_path()
 for arg in OS.get_cmdline_user_args():
  if arg.begins_with("--uil="): path = arg.substr(6)
  if arg.begins_with("--asset-base="): loader.asset_base = arg.substr(13)
  if arg.begins_with("--atlas="): atlas_dir = arg.trim_prefix("--atlas=")
  if arg.begins_with("--atlas-asset-root="): atlas_asset_root = arg.trim_prefix("--atlas-asset-root=")
  if arg == "--watch": watching = true
  if arg == "--check": check = true
 if not atlas_dir.is_empty() and not loader.configure_atlas(atlas_asset_root, atlas_dir):
  push_error("UIL asset catalog could not be loaded: " + atlas_asset_root)
  get_tree().quit(1)
  return
 status = Label.new()
 status.position = Vector2(8, 8)
 status.z_index = 4096
 add_child(status)
 var ok = reload()
 if check:
  get_tree().quit(0 if ok else 1)

func _process(delta: float) -> void:
 if not watching: return
 elapsed += delta
 if elapsed < 0.25: return
 elapsed = 0.0
 if FileAccess.file_exists(path):
  var content = FileAccess.get_file_as_string(path)
  if content != last_content: reload()

func reload() -> bool:
 var start = Time.get_ticks_usec()
 if path.is_empty() or not FileAccess.file_exists(path):
  push_error("UIL file not found: " + path)
  return false
 var content = FileAccess.get_file_as_string(path)
 last_content = content
 var json = JSON.new()
 if json.parse(content) != OK:
  push_error("UIL JSON parse error: " + json.get_error_message())
  return false
 var tree = loader.load_document(json.data)
 if tree == null:
  push_error("UIL error: " + loader.error)
  return false
 if current != null:
  loader._disconnect_clicks(current)
  remove_child(current)
  current.queue_free()
 current = tree
 add_child(current)
 move_child(status, -1)
 status.text = "%s | %.2f ms" % [Time.get_time_string_from_system(), (Time.get_ticks_usec() - start) / 1000.0]
 print(status.text)
 return true
