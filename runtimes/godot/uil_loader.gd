@tool
extends RefCounted

const BOUNDED_TEXT_TYPES = [TYPE_STRING, TYPE_BOOL, TYPE_INT, TYPE_FLOAT]

signal uil_event(event_name: String, node_id: String)
var error: String = ""
var asset_base: String = "res://"
var _state: Dictionary = {}
var _bindings: Dictionary = {}
var _pattern := RegEx.new()
var _asset_resolver
var _scene_root: WeakRef

func _init() -> void:
 _pattern.compile("\\{([^{}]+)\\}")

func configure_atlas(asset_root: String, atlas_dir: String) -> bool:
 # The game sample also uses this loader through a symlink into a separate project.
 var script = load("res://atlas/asset_resolver.gd")
 if script == null: return false
 var resolver = script.new()
 if not resolver.configure(asset_root, atlas_dir): return false
 _asset_resolver = resolver
 return true

func get_state() -> Dictionary:
 return _state.duplicate(true)

func set_state(values: Dictionary) -> void:
 var affected = {}
 for key in values:
  _state[key] = values[key]
  for entry in _bindings.get(key, []):
   affected[entry] = true
 for entry in affected:
  _apply_binding(entry)

func _apply_binding(entry: Dictionary) -> void:
 var control = entry.control.get_ref()
 if control == null: return
 var binding: Dictionary = entry.bind
 if binding.has("text"):
  control.text = _render_bound_text(binding.text, entry.text_character_limit)
  var overlay = control.get_node_or_null("UILText/Label")
  if overlay != null: overlay.text = control.text
  call_deferred("_warn_text_overflow", control, overlay if overlay != null else control)
 if binding.has("width"):
  var value = _state.get(binding.width)
  var ratio = clampf(float(value), 0.0, 1.0) if _number(value) else 1.0
  control.size.x = entry.width * ratio
 if binding.has("image"):
  _apply_image_binding(control, entry)
 if binding.has("visible"):
  var value = _state.get(binding.visible)
  if value == null:
   control.visible = true
  elif value is bool:
   control.visible = value
  elif _number(value):
   control.visible = value != 0
  elif value is String:
   control.visible = not value.is_empty()
  else:
   control.visible = false

func _render_bound_text(template: String, character_limit: int) -> String:
 var maximum = character_limit if character_limit > 0 else 0x7fffffff
 var result = ""
 var offset = 0
 for match_result in _pattern.search_all(template):
  var literal_count = mini(match_result.get_start() - offset, maximum - result.length())
  result += template.substr(offset, literal_count)
  if result.length() == maximum: return result
  var value = _state.get(match_result.get_string(1), "")
  if value != null and (character_limit <= 0 or typeof(value) in BOUNDED_TEXT_TYPES):
   var display: String = value if value is String else str(value)
   result += display.substr(0, mini(display.length(), maximum - result.length()))
  if result.length() == maximum: return result
  offset = match_result.get_end()
 var tail_count = mini(template.length() - offset, maximum - result.length())
 return result + template.substr(offset, tail_count)

func _apply_image_binding(control: Control, entry: Dictionary) -> void:
 var value = _state.get(entry.bind.image, "")
 var style: Dictionary = entry.style
 var image := {}
 if value is String and not value.is_empty():
  image = _load_image(value)
  if image.is_empty(): push_warning("UIL bound image could not be loaded: " + value)
 var existing = _find_uil_image(control)
 if image.is_empty():
  image = control.get_meta(&"_uil_packed_image", {})
  if existing != null and not image.is_empty() and existing.texture == image.texture:
   return
 if existing != null: existing.free()
 if not image.is_empty():
  _attach_image(control, style, image)
 elif style.has("image") and not style.image.is_empty():
  _add_image(control, style)

func _register_binding(declaration: Dictionary, control: Control, text_character_limit := 0) -> void:
 var binding: Dictionary = declaration.get("bind", {})
 if binding.is_empty(): return
 var entry := declaration.duplicate()
 entry.control = weakref(control)
 var keys = {}
 if binding.has("text"):
  entry.text_character_limit = text_character_limit
  for result in _pattern.search_all(binding.text): keys[result.get_string(1)] = true
 for field in ["width", "visible", "image"]:
  if binding.has(field): keys[binding[field]] = true
 for key in keys:
  if not _bindings.has(key): _bindings[key] = []
  _bindings[key].append(entry)
 _apply_binding(entry)

func bind_scene(root: Control) -> bool:
 error = ""
 if not is_instance_valid(root) or not root.get_meta("uil_scene", false):
  error = "Expected a generated UIL scene"
  return false
 if _scene_root != null and _scene_root.get_ref() != null:
  if _scene_root.get_ref() == root: return true
  error = "This loader is already attached to a UIL scene instance"
  return false
 var controls: Array[Control] = []
 var pending: Array[Node] = [root]
 while not pending.is_empty():
  var node: Node = pending.pop_back()
  if node is Control and node.has_meta("uil_id"):
   if not _validate_scene_declaration(node):
    error = "Invalid saved UIL declaration on node " + String(node.name)
    return false
   controls.append(node)
  for child in node.get_children():
   if child.owner == root: pending.push_back(child)
 _scene_root = weakref(root)
 _bindings.clear()
 for control in controls:
  if control is Button and control.has_meta("uil_click"):
   control.pressed.connect(_clicked.bind(control.get_meta("uil_click"), control.get_meta("uil_id")))
  if control.has_meta("uil_binding"):
   var declaration: Dictionary = control.get_meta("uil_binding").duplicate()
   if declaration.bind.has("image"):
    var original := _find_uil_image(control)
    var packed_image := {}
    if original is NinePatchRect:
     packed_image = {"texture": original.texture, "region": original.region_rect}
    elif original is TextureRect:
     packed_image = {"texture": original.texture}
    # The scene retains its fallback even while a bound image is displayed.
    # Keeping it on the node releases it with the scene, independent of the loader lifetime.
    if not packed_image.is_empty():
     control.set_meta(&"_uil_packed_image", packed_image)
   _register_binding(declaration, control)
 return true

func _validate_scene_declaration(control: Control) -> bool:
 var id = control.get_meta("uil_id")
 if not id is String or id.is_empty(): return false
 if control.has_meta("uil_click") and (not control is Button or not control.get_meta("uil_click") is String):
  return false
 if not control.has_meta("uil_binding"): return true
 var declaration = control.get_meta("uil_binding")
 if not declaration is Dictionary or not declaration.has_all(["bind", "width", "style"]):
  return false
 if not _number(declaration.width) or not is_finite(declaration.width) or not declaration.style is Dictionary:
  return false
 return _validate_binding(declaration.bind, control is Label or control is Button) and _validate_style(declaration.style)


func validate_document(data: Variant) -> bool:
 error = ""
 if not data is Dictionary or not data.has_all(["version", "name", "viewport", "root"]) or data.version != 1 or not data.name is String or not data.viewport is Dictionary or not data.viewport.has_all(["width", "height"]) or not _number(data.viewport.width) or not _number(data.viewport.height):
  error = "Invalid document"
  return false
 if not is_finite(data.viewport.width) or not is_finite(data.viewport.height) or data.viewport.width <= 0 or data.viewport.height <= 0:
  error = "Invalid viewport size"
  return false
 if not data.root is Dictionary or data.root.get("kind") != "panel":
  error = "Root must be a panel"
  return false
 var ids = {}
 var stack = [data.root]
 while not stack.is_empty():
  var item = stack.pop_back()
  if not _validate(item, ids):
   return false
  var children = item.get("children", [])
  for child in children:
   stack.push_back(child)
 return true

func load_document(data: Variant, for_scene: bool = false) -> Control:
 return _load_document(data, for_scene, 0)

func load_binary_document(data: Variant, text_character_limit: int, asset_root: String, atlas_root: String) -> Control:
 return _load_document(data, false, text_character_limit, asset_root, atlas_root)

func _load_document(data: Variant, for_scene: bool, text_character_limit: int, asset_root: Variant = null, atlas_root := "") -> Control:
 if _scene_root != null and _scene_root.get_ref() != null:
  error = "This loader is already attached to a UIL scene instance"
  return null
 if not validate_document(data):
  return null
 if asset_root != null and not configure_atlas(asset_root, atlas_root):
  error = "Could not configure registered image resolver"
  return null
 _bindings.clear()
 var root: Control = _make(data.root, for_scene, text_character_limit)
 if for_scene: root.set_meta("uil_scene", true)
 var pending = [[data.root, root]]
 while not pending.is_empty():
  var pair = pending.pop_back()
  for child in pair[0].get("children", []):
   var control: Control = _make(child, for_scene, text_character_limit)
   pair[1].add_child(control)
   pending.push_back([child, control])
 return root

func _number(value: Variant) -> bool:
 return value is int or value is float

func _validate(item: Variant, ids: Dictionary) -> bool:
 if not item is Dictionary or not item.has_all(["id", "kind", "layout"]) or not item.id is String or item.id.is_empty() or ids.has(item.id) or not item.kind in ["panel", "grid", "label", "button", "icon"] or not item.layout is Dictionary or not item.layout.has_all(["x", "y", "width", "height"]):
  error = "Invalid node"
  return false
 for key in ["x", "y", "width", "height"]:
  if not _number(item.layout[key]) or not is_finite(item.layout[key]):
   error = "Invalid layout"
   return false
 if item.kind in ["label", "button"] and (not item.has("text") or not item.text is String):
  error = "Missing text"
  return false
 if item.kind == "icon" and (not item.has("icon") or not item.icon is String):
  error = "Missing icon"
  return false
 if not item.get("children", []) is Array or not item.get("style", {}) is Dictionary or not item.get("events", {}) is Dictionary:
  error = "Invalid node fields"
  return false
 if not _validate_binding(item.get("bind", {}), item.kind in ["label", "button"]):
  return false
 if not _validate_style(item.get("style", {})):
  return false
 if item.get("events", {}).has("click") and not item.events.click is String:
  error = "Invalid event"
  return false
 ids[item.id] = true
 return true

func _validate_binding(binding: Variant, text_supported: bool) -> bool:
 if not binding is Dictionary:
  error = "Invalid binding"
  return false
 for field in ["text", "width", "visible", "image"]:
  if binding.has(field) and not binding[field] is String:
   error = "Invalid binding field"
   return false
 if binding.has("text") and not text_supported:
  error = "Text binding requires label or button"
  return false
 return true

func _validate_style(style: Dictionary) -> bool:
 if style.has("clip") and not style.clip is bool:
  error = "Invalid clip"
  return false
 for key in ["background", "color", "imageTint"]:
  if style.has(key) and (not style[key] is String or not (style[key].length() == 7 or style[key].length() == 9) or not style[key].begins_with("#") or not Color.html_is_valid(style[key])):
   error = "Invalid color"
   return false
 if style.has("image") and not style.image is String:
  error = "Invalid image path"
  return false
 if style.has("imageSlice"):
  if not style.imageSlice is Array or style.imageSlice.size() != 4:
   error = "Invalid image slice"
   return false
  for margin in style.imageSlice:
   if not _number(margin) or margin < 0 or margin != floor(margin):
    error = "Invalid image slice margin"
    return false
 if style.has("textAlign") and not style.textAlign in ["left", "center", "right"]:
  error = "Invalid text alignment"
  return false
 if style.has("verticalAlign") and not style.verticalAlign in ["top", "middle", "bottom"]:
  error = "Invalid vertical alignment"
  return false
 if style.has("fontSize") and not _number(style.fontSize):
  error = "Invalid font size"
  return false
 return true

func _make(item: Dictionary, for_scene: bool, text_character_limit: int) -> Control:
 var control: Control
 var events: Dictionary = item.get("events", {})
 for event_name in events:
  if event_name != "click" or item.kind != "button":
   push_warning("UIL event '%s' is unsupported on node '%s'" % [event_name, item.id])
 match item.kind:
  "label":
   control = Label.new()
   control.text = item.text
  "button":
   control = Button.new()
   control.text = item.text
   if events.has("click"):
    if for_scene:
     control.set_meta("uil_click", events.click)
    else:
     control.pressed.connect(_clicked.bind(events.click, item.id))
  _:
   control = ColorRect.new()
   control.color = Color.TRANSPARENT
 control.name = item.id.validate_node_name()
 control.set_meta("uil_id", item.id)
 control.clip_contents = item.get("style", {}).get("clip", false)
 if not control is Button:
  control.mouse_filter = Control.MOUSE_FILTER_IGNORE
 control.position = Vector2(item.layout.x, item.layout.y)
 control.size = Vector2(item.layout.width, item.layout.height)
 var style = item.get("style", {})
 if control is ColorRect and style.has("background"):
  control.color = Color(style.background)
 if control is Button and style.has("background"):
  var box = StyleBoxFlat.new()
  box.bg_color = Color(style.background)
  for state in ["normal", "hover", "pressed", "focus", "disabled"]:
   control.add_theme_stylebox_override(state, box)
 if style.has("color"):
  control.add_theme_color_override("font_color", Color(style.color))
 if style.has("fontSize"):
  control.add_theme_font_size_override("font_size", int(style.fontSize))
 if style.has("image"):
  _add_image(control, style)
 if control is Label:
  control.horizontal_alignment = {"left": HORIZONTAL_ALIGNMENT_LEFT, "center": HORIZONTAL_ALIGNMENT_CENTER, "right": HORIZONTAL_ALIGNMENT_RIGHT}.get(style.get("textAlign", "left"))
  control.vertical_alignment = {"top": VERTICAL_ALIGNMENT_TOP, "middle": VERTICAL_ALIGNMENT_CENTER, "bottom": VERTICAL_ALIGNMENT_BOTTOM}.get(style.get("verticalAlign", "top"))
  control.clip_text = true
  control.clip_contents = true
  call_deferred("_warn_text_overflow", control, control)
 elif control is Button:
  _add_button_text(control, style)
 if for_scene:
  var binding: Dictionary = item.get("bind", {})
  if not binding.is_empty():
   var image_style := {}
   if binding.has("image"):
    for key in ["imageSlice", "imageTint"]:
     if style.has(key): image_style[key] = style[key]
   control.set_meta("uil_binding", {
    "bind": binding, "width": item.layout.width, "style": image_style,
   })
 else:
  _register_binding({"bind": item.get("bind", {}), "width": item.layout.width, "style": style}, control, text_character_limit)
 return control

func _add_button_text(button: Button, style: Dictionary) -> void:
 var label := Label.new()
 label.name = "Label"
 label.text = button.text
 label.mouse_filter = Control.MOUSE_FILTER_IGNORE
 label.clip_text = true
 label.clip_contents = true
 label.horizontal_alignment = {"left": HORIZONTAL_ALIGNMENT_LEFT, "center": HORIZONTAL_ALIGNMENT_CENTER, "right": HORIZONTAL_ALIGNMENT_RIGHT}.get(style.get("textAlign", "center"))
 label.vertical_alignment = {"top": VERTICAL_ALIGNMENT_TOP, "middle": VERTICAL_ALIGNMENT_CENTER, "bottom": VERTICAL_ALIGNMENT_BOTTOM}.get(style.get("verticalAlign", "middle"))
 label.add_theme_color_override("font_color", Color(style.get("color", "#FFFFFF")))
 if style.has("fontSize"): label.add_theme_font_size_override("font_size", int(style.fontSize))
 for state in ["font_color", "font_hover_color", "font_pressed_color", "font_focus_color", "font_disabled_color"]:
  button.add_theme_color_override(state, Color.TRANSPARENT)
 var box := Control.new()
 box.name = "UILText"
 box.mouse_filter = Control.MOUSE_FILTER_IGNORE
 box.clip_contents = true
 button.add_child(box)
 box.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
 box.add_child(label)
 label.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)
 if style.has("image") and style.has("imageSlice"):
  var m: Array = style.imageSlice
  box.offset_left = minf(float(m[0]), button.size.x / 2.0)
  box.offset_top = minf(float(m[1]), button.size.y / 2.0)
  box.offset_right = -minf(float(m[2]), button.size.x / 2.0)
  box.offset_bottom = -minf(float(m[3]), button.size.y / 2.0)
 call_deferred("_warn_text_overflow", button, label)

func _warn_text_overflow(control: Control, label: Control) -> void:
 if not is_instance_valid(control) or not is_instance_valid(label) or not label is Label: return
 var font := label.get_theme_font("font")
 var font_size := label.get_theme_font_size("font_size")
 var extent := font.get_string_size(label.text, HORIZONTAL_ALIGNMENT_LEFT, -1, font_size)
 var area: Vector2 = label.get_parent().size if label.get_parent() != null and label.get_parent().name == "UILText" else label.size
 if extent.x > area.x or extent.y > area.y:
  push_warning("UIL text clipped: " + control.name)

func _load_image(reference: String) -> Dictionary:
 if _asset_resolver != null: return _asset_resolver.resolve(reference)
 var path = reference if reference.is_absolute_path() else asset_base.path_join(reference)
 var image = Image.new()
 if not FileAccess.file_exists(path) or image.load(path) != OK: return {}
 return {"texture": ImageTexture.create_from_image(image)}

func _add_image(control: Control, style: Dictionary) -> void:
 var image = _load_image(style.image)
 if image.is_empty():
  push_warning("UIL image could not be loaded: " + style.image)
  return
 _attach_image(control, style, image)

func _find_uil_image(control: Control) -> Control:
 for child in control.get_children():
  if (child is TextureRect or child is NinePatchRect) and child.get_meta("uil_image", false):
   return child
 return null

func _attach_image(control: Control, style: Dictionary, image: Dictionary) -> void:
 var texture: Texture2D = image.texture
 var region: Rect2 = image.get("region", Rect2())
 var image_control: Control
 if style.has("imageSlice"):
  var patch = NinePatchRect.new()
  patch.texture = texture
  if region.has_area(): patch.region_rect = region
  patch.patch_margin_left = int(style.imageSlice[0])
  patch.patch_margin_top = int(style.imageSlice[1])
  patch.patch_margin_right = int(style.imageSlice[2])
  patch.patch_margin_bottom = int(style.imageSlice[3])
  image_control = patch
 else:
  var rect = TextureRect.new()
  if region.has_area():
   var atlas = AtlasTexture.new()
   atlas.atlas = texture
   atlas.region = region
   atlas.filter_clip = true
   texture = atlas
  rect.texture = texture
  rect.expand_mode = TextureRect.EXPAND_IGNORE_SIZE
  rect.stretch_mode = TextureRect.STRETCH_SCALE
  image_control = rect
 if control is Label or control is Button:
  image_control.show_behind_parent = true
  if control is Button:
   var empty = StyleBoxEmpty.new()
   for state in ["normal", "hover", "pressed", "focus", "disabled"]:
    control.add_theme_stylebox_override(state, empty)
 image_control.name = "UILImage"
 image_control.set_meta("uil_image", true)
 image_control.mouse_filter = Control.MOUSE_FILTER_IGNORE
 image_control.texture_filter = CanvasItem.TEXTURE_FILTER_NEAREST
 if style.has("imageTint"):
  image_control.modulate = Color(style.imageTint)
 control.add_child(image_control)
 control.move_child(image_control, 0)
 image_control.set_anchors_and_offsets_preset(Control.PRESET_FULL_RECT)

func _disconnect_clicks(root: Control) -> void:
 for button: Button in root.find_children("*", "Button", true, false):
  for connection: Dictionary in button.pressed.get_connections():
   var callback: Callable = connection.callable
   if callback.get_object() == self and callback.get_method() == &"_clicked":
    button.pressed.disconnect(callback)

func _clicked(event_name: String, node_id: String) -> void:
 print("UIL event: ", event_name, " (", node_id, ")")
 uil_event.emit(event_name, node_id)
