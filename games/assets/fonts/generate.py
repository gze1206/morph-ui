#!/usr/bin/env python3
"""Generate deterministic nearest-neighbour atlas and sample. Requires Pillow and fonttools."""
import json
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont
from fontTools.ttLib import TTFont

HERE = Path(__file__).resolve().parent
FONT = HERE / 'Galmuri11-Bold.ttf'
LINES = ['칸을 6열로 줄이고, 정렬 기준에 등급별 정리를 추가해줘',
         '인벤토리 체력 골드 레벨 경험치 공격력 방어력 아이템 정렬 이름 수량 등급',
         'HP 100/100  MP 50/50  GOLD 1234  LV 12',
         'ABCDEFGHIJKLMNOPQRSTUVWXYZ abcdefghijklmnopqrstuvwxyz 0123456789 :/+-.,%!?()']
chars = sorted(set(''.join(LINES)))
cmap = TTFont(FONT).getBestCmap()
missing = [c for c in chars if ord(c) not in cmap]
if missing:
    raise SystemExit(f'Missing glyphs: {missing}')
font = ImageFont.truetype(str(FONT), 12)
ascent, descent = font.getmetrics()
cell = 20
cols = 16
rows = (len(chars) + cols - 1) // cols
base = Image.new('RGBA', (cols * cell, rows * cell), (255,255,255,0))
draw = ImageDraw.Draw(base)
metrics = {}
for i, ch in enumerate(chars):
    x, y = i % cols * cell, i // cols * cell
    draw.text((x + 2, y + 2), ch, font=font, fill='white', stroke_width=0)
    metrics[ch] = {'x': x, 'y': y, 'width': cell, 'height': cell,
                   'offsetX': -2, 'offsetY': -2, 'advance': font.getlength(ch)}
# Threshold alpha so magnified glyphs have only transparent or opaque pixels.
a = base.getchannel('A').point(lambda p: 255 if p >= 128 else 0)
base.putalpha(a)
for scale in (2, 3):
    name = f'galmuri11-bold-{12 * scale}px'
    base.resize((base.width * scale, base.height * scale), Image.Resampling.NEAREST).save(HERE / (name + '.png'))
    data = {'font': 'Galmuri11 Bold', 'nativeSize': 12, 'scale': scale,
            'lineHeight': (ascent + descent) * scale,
            'glyphs': {ch: {k: v * scale for k, v in m.items()} for ch, m in metrics.items()}}
    (HERE / (name + '.json')).write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n')
# Compose the preview from atlas glyphs, exercising the same metrics as consumers.
preview = Image.new('RGBA', (1500, 220), '#18252c')
for n, line in enumerate(LINES):
    px = 12
    for ch in line:
        m = metrics[ch]
        tile = base.crop((m['x'], m['y'], m['x'] + cell, m['y'] + cell)).resize((cell*2, cell*2), Image.Resampling.NEAREST)
        preview.alpha_composite(tile, (round(px + m['offsetX']*2), 12 + n*48 + m['offsetY']*2))
        px += m['advance'] * 2
preview.convert('RGB').save(HERE / 'sample.png')
