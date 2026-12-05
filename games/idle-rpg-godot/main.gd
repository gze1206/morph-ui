extends Node2D

const FIELD = preload("res://assets/field-clean.png")
const HERO = preload("res://assets/hero-atlas/hero.png")
const SLIME = preload("res://art/slime.png")
const GOBLIN = preload("res://assets/goblin-atlas/goblin.png")
const SKELETON = preload("res://assets/skeleton-atlas/skeleton.png")
const Loader = preload("res://uil_loader.gd")
var hp := 100
var enemy_hp := 60
var gold := 0
var stage := 1
var selected := -1
var items: Array = []
var catalog: Array = []
var sort_key := ""
var sort_ascending := true
const RANK := {"common": 0, "uncommon": 1, "rare": 2, "epic": 3, "legendary": 4}
const GRADE := {"common": "일반", "uncommon": "고급", "rare": "희귀", "epic": "영웅", "legendary": "전설"}

var ticks := 0.0
var elapsed := 0.0
var impact := 0.0
var defeated := 0.0
var popups: Array = []
var shot_path := ""
var shot_frames := 0
var poll := 0.0
var hud_loader = Loader.new()
var inventory_loader = Loader.new()
var hud_root: Control
var inventory_root: Control
var hud_container: Control
var inventory_container: Control
var hud_content := ""
var inventory_content := ""
var failed_hud: Variant = null
var failed_inventory: Variant = null
var previous_state: Dictionary = {}
var hud_path := ""
var inventory_path := ""

func _ready() -> void:
 var shot_sort := ""
 var shot_loot := false
 var base := ProjectSettings.globalize_path("res://../../").simplify_path()
 hud_loader.asset_base = base.path_join("out")
 inventory_loader.asset_base = base.path_join("out")
 hud_path = base.path_join("out/hud.json")
 inventory_path = base.path_join("out/inventory.json")
 for arg in OS.get_cmdline_user_args():
  if arg == "--loot-shot": shot_loot = true
  if arg.begins_with("--sort-shot="):
   shot_sort = arg.trim_prefix("--sort-shot=")
  if arg.begins_with("--shot="):
   shot_path = arg.trim_prefix("--shot=")
   shot_frames = 10
 var data = JSON.parse_string(FileAccess.get_file_as_string(base.path_join("games/assets/items/index.json")))
 if data is Array:
  catalog = data
  for index in range(mini(12, catalog.size())):
   var item: Dictionary = catalog[index].duplicate()
   item["rarity"] = item.get("defaultRarity", "common")
   item["quantity"] = 1
   items.append(item)
 var layer := CanvasLayer.new()
 add_child(layer)
 hud_container = Control.new()
 var theme := Theme.new()
 theme.default_font = load("res://assets/fonts/Galmuri11-Bold.ttf")
 hud_container.theme = theme
 layer.add_child(hud_container)
 inventory_container = Control.new()
 inventory_container.theme = theme
 inventory_container.visible = OS.get_cmdline_user_args().has("--inventory-shot")
 layer.add_child(inventory_container)
 hud_loader.uil_event.connect(_on_uil_event)
 inventory_loader.uil_event.connect(_on_uil_event)
 sync_state()
 reload_documents()
 if shot_loot:
  for rarity in ["rare", "epic", "legendary"]:
   var item: Dictionary = catalog[items.size() % catalog.size()].duplicate()
   item["rarity"] = rarity
   item["quantity"] = 1
   items.append(item)
  sync_state()
 if not shot_sort.is_empty():
  _on_uil_event("sort:" + shot_sort, "screenshot")

func sync_state() -> void:
 var state := {"hp": hp, "hpRatio": float(hp) / 100.0, "gold": gold, "stage": stage, "inventoryButtonVisible": true}
 var sort_names := {"name": "이름", "quantity": "수량", "rarity": "등급"}
 state["sortLabel"] = "정렬: %s %s" % [sort_names[sort_key], "▲" if sort_ascending else "▼"] if sort_names.has(sort_key) else "정렬 기준을 선택한다"
 for i in range(100):
  var item: Dictionary = items[i] if i < items.size() else {}
  state["slotIcon%d" % i] = "../games/assets/items/%s.png" % item.id if not item.is_empty() else ""
  state["slotFrame%d" % i] = "../games/assets/ui/rarity/small-%s.png" % item.rarity if not item.is_empty() else ""
 state["detail"] = "%s | %s | %s" % [items[selected].name, GRADE.get(items[selected].rarity, "일반"), items[selected].get("type", "")] if selected >= 0 and selected < items.size() else "아이템을 선택한다"
 var changes := {}
 for key in state:
  if not previous_state.has(key) or previous_state[key] != state[key]:
   changes[key] = state[key]
 if not changes.is_empty():
  hud_loader.set_state(changes)
  inventory_loader.set_state(changes)
  previous_state = state.duplicate()

func _on_uil_event(event_name: String, _node_id: String) -> void:
 if event_name in ["toggleInventory", "inventory.toggle", "toggle_inventory"]:
  inventory_container.visible = not inventory_container.visible
 elif event_name.begins_with("inventory.select."):
  var index := int(event_name.trim_prefix("inventory.select."))
  selected = index if index < items.size() else -1
  sync_state()
 elif event_name.begins_with("sort:"):
  var key := event_name.trim_prefix("sort:")
  if not key in ["name", "quantity", "rarity"]:
   push_warning("Unknown sort key: " + key)
   return
  if key == sort_key:
   sort_ascending = not sort_ascending
  else:
   sort_key = key
   sort_ascending = key != "rarity"
  items.sort_custom(func(a, b):
   var first = a.name
   var second = b.name
   if sort_key == "rarity":
    first = RANK.get(a.rarity, 0)
    second = RANK.get(b.rarity, 0)
   elif sort_key == "quantity":
    first = a.get("quantity", 1)
    second = b.get("quantity", 1)
   if first == second: return a.name < b.name
   return first < second if sort_ascending else first > second)
  selected = -1
  sync_state()
 elif event_name == "inventory.use" and selected >= 0 and selected < items.size():
  if items[selected].get("type") == "consumable":
   hp = mini(100, hp + 30)
   items.remove_at(selected)
   selected = -1
   sync_state()
 else:
  print("UIL event: ", event_name)

func _unhandled_key_input(event: InputEvent) -> void:
 if event is InputEventKey and event.pressed and not event.echo and event.keycode == KEY_I:
  inventory_container.visible = not inventory_container.visible

func _unhandled_input(event: InputEvent) -> void:
 if inventory_container.visible and inventory_root != null and inventory_container.scale.x >= 1.0 and event is InputEventMouseButton and event.pressed:
  if event.button_index == MOUSE_BUTTON_WHEEL_DOWN:
   inventory_root.position.y -= 80
  elif event.button_index == MOUSE_BUTTON_WHEEL_UP:
   inventory_root.position.y = minf(0, inventory_root.position.y + 80)

func reload_documents() -> void:
 if FileAccess.file_exists(hud_path):
  var content := FileAccess.get_file_as_string(hud_path)
  if content != hud_content and content != failed_hud:
   var doc = JSON.parse_string(content)
   var tree: Control = hud_loader.load_document(doc)
   if tree != null:
    if hud_root != null: hud_root.queue_free()
    hud_root = tree
    var viewport: Dictionary = doc.get("viewport", {"width": 1280, "height": 720})
    tree.scale = Vector2(1280.0 / float(viewport.width), 720.0 / float(viewport.height))
    hud_container.add_child(tree)
    hud_content = content
    failed_hud = null
    print("[reload] HUD")
   elif content != failed_hud:
    failed_hud = content
    push_warning("HUD reload failed: " + hud_loader.error)
 if FileAccess.file_exists(inventory_path):
  var content := FileAccess.get_file_as_string(inventory_path)
  if content != inventory_content and content != failed_inventory:
   var doc = JSON.parse_string(content)
   var tree: Control = inventory_loader.load_document(doc)
   if tree != null:
    if inventory_root != null:
     tree.position.y = inventory_root.position.y
     inventory_root.queue_free()
    inventory_root = tree
    var screen := get_viewport_rect().size
    var scale_factor := minf(1.0, minf((screen.x - 32.0) / tree.size.x, (screen.y - 32.0) / tree.size.y))
    inventory_container.scale = Vector2.ONE * scale_factor
    inventory_container.position = (screen - tree.size * scale_factor) / 2.0
    if scale_factor < 1.0: tree.position.y = 0.0
    inventory_container.add_child(tree)
    inventory_content = content
    failed_inventory = null
    print("[reload] inventory")
   elif content != failed_inventory:
    failed_inventory = content
    push_warning("Inventory reload failed: " + inventory_loader.error)

func _process(delta: float) -> void:
 elapsed += delta
 impact = maxf(0.0, impact - delta)
 defeated = maxf(0.0, defeated - delta)
 for popup in popups: popup.life -= delta
 popups = popups.filter(func(p): return p.life > 0.0)
 if shot_frames > 0:
  shot_frames -= 1
  if shot_frames == 0:
   get_viewport().get_texture().get_image().save_png(shot_path)
   get_tree().quit()
 ticks += delta
 poll += delta
 if ticks >= 1.0:
  ticks -= 1.0
  enemy_hp -= 15
  hp -= 3
  impact = 0.32
  popups.append({"text": "15", "life": 0.9, "x": 855.0, "color": Color("fff4d4")})
  if enemy_hp <= 0:
   gold += 10
   stage += 1
   if not catalog.is_empty():
    var drop: Dictionary = catalog[(stage * 7) % catalog.size()].duplicate()
    drop["rarity"] = ["common", "uncommon", "rare", "epic", "legendary"][stage % 5]
    drop["quantity"] = 1
    items.append(drop)
   defeated = 0.8
   popups.append({"text": "+10 GOLD", "life": 1.2, "x": 925.0, "color": Color("ffe17d")})
   enemy_hp = 60
  if hp <= 0: hp = 100
  sync_state()
 if poll >= 0.3:
  poll = 0.0
  reload_documents()
 queue_redraw()

func _draw() -> void:
 var shake := Vector2(sin(elapsed * 85.0) * impact * 10.0, cos(elapsed * 72.0) * impact * 5.0)
 draw_set_transform(shake)
 draw_texture_rect(FIELD, Rect2(-12, -8, 1304, 736), false)
 # 한 장의 필드 이미지는 층별 원본이 없으므로 카메라 흔들림만 적용한다.
 draw_rect(Rect2(0, 0, 1280, 720), Color(0.04, 0.07, 0.10, 0.12))
 draw_ellipse_shadow(Vector2(410, 585), Vector2(105, 18))
 draw_ellipse_shadow(Vector2(850, 585), Vector2(100, 17))
 var frame := int(elapsed * 7.0) % 4
 var attack := impact > 0.0
 var hero_row := 2 if attack else (1 if defeated > 0.0 else 0)
 var hero_x := 304.0 + (18.0 * (1.0 - impact / 0.32) if attack else 0.0)
 draw_texture_rect_region(HERO, Rect2(hero_x, 330, 230, 307), Rect2(frame * 256, hero_row * 342, 256, 342))
 var alpha := clampf(1.0 - defeated / 0.8, 0.0, 1.0) if defeated > 0.0 else 1.0
 var slime_color := Color(1.0, 0.55, 0.55, alpha) if impact > 0.13 else Color(1, 1, 1, alpha)
 var slime_row := 2 if ticks > 0.65 else 0
 var monster: Texture2D = SLIME
 draw_texture_rect_region(monster, Rect2(740 + impact * 30, 360, 230, 307), Rect2(frame * 256, slime_row * 342, 256, 342), slime_color)
 if impact > 0.0:
  var a := impact / 0.32
  draw_arc(Vector2(803, 488), 83, -1.25, 1.1, 24, Color(1.0, 0.92, 0.65, a), 9.0 * a, true)
  for i in range(6):
   var angle := TAU * i / 6.0
   draw_line(Vector2(845, 482) + Vector2.from_angle(angle) * 25, Vector2(845, 482) + Vector2.from_angle(angle) * (65 - impact * 70), Color(1, 0.85, 0.45, a), 3.0, true)
 for popup in popups:
  var age: float = 1.0 - minf(popup.life, 1.0)
  draw_string(ThemeDB.fallback_font, Vector2(popup.x, 410 - age * 60), popup.text, HORIZONTAL_ALIGNMENT_CENTER, 180, 30, popup.color)
 draw_set_transform(Vector2.ZERO)


func draw_ellipse_shadow(center: Vector2, radius: Vector2) -> void:
 draw_set_transform(center, 0.0, Vector2(1.0, radius.y / radius.x))
 draw_circle(Vector2.ZERO, radius.x, Color(0.02, 0.04, 0.04, 0.35))
 draw_set_transform(Vector2.ZERO)

