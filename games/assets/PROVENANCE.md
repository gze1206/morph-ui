# 에셋 출처

이 디렉터리의 이미지는 글꼴 디렉터리(`fonts/`, [폰트 출처](fonts/PROVENANCE.md))를 빼면 Gen Forge로 생성한 AI 이미지이거나, 그 이미지를 자르기·축소·합성·보정으로 가공한 것이다. Gen Forge는 운영자가 쓰는 비공개 이미지 생성 도구이고, 아틀라스 JSON의 `meta.app` 값과 아래 절의 "도구: genforge"가 같은 도구를 가리킨다. 예외로 체력 채움(`ui/health-fill.png`)은 아래 "후속 보정"에 적은 대로 수작업으로 제작했다. 생성일은 2026-12-05, 모델은 openai/gpt-image-2.6-flare다. 항목별 생성 프롬프트와 가공 방법은 아래 절에 적는다.

## 필드

프롬프트: HD-2D pixel art fantasy forest path, side view, ground across bottom, cohesive muted teal and warm gold palette, cinematic layered depth, no text, no watermark
후처리: 중앙 16:9 자르기, 1280×720 크기 조정.

## hero

프롬프트: hero knight with sword HD-2D pixel art, cohesive muted teal and warm gold palette, no text, no watermark sprite sheet, 4 columns 3 rows, solid flat pure magenta (#FF00FF) background, no text, no labels, no shadow. Row 1: idle. Row 2: walk. Row 3: attack.
참조: 필드 원본. 후처리: 마젠타 키잉, 128색 양자화, 4×3 분할 및 아틀라스 내보내기.

## slime

프롬프트: round blue slime HD-2D pixel art, cohesive muted teal and warm gold palette, no text, no watermark sprite sheet, 4 columns 3 rows, solid flat pure magenta (#FF00FF) background, no text, no labels, no shadow. Row 1: idle. Row 2: walk. Row 3: attack.
참조: 필드 원본. 후처리: 마젠타 키잉, 128색 양자화, 4×3 분할 및 아틀라스 내보내기.

## 아이템 8종

프롬프트: Eight distinct game item icons in a strict 4 columns by 2 rows grid: sword, shield, potion, scroll, ring, helmet, armor, key. Each centered in a separate equal cell. Solid magenta background. HD-2D pixel art, cohesive muted teal and warm gold palette, no text, no watermark
참조: 필드 원본. 후처리: 4×2 셀 분할 및 64×64 크기 조정. 초기 결과이며 아래 후속 생성 이미지로 교체했다.

## 크레딧

이 게임의 일부 시각 에셋은 OpenAI 이미지 생성 모델을 활용해 제작했으며, 생성 결과를 편집하고 게임에 맞게 가공했다.

## 생성 비용 작업 노트

dry-run은 가격을 제공하지 않아 장당 0.15달러로 가정했다. 8장 생성(고블린과 해골 각 1회 재생성 포함), 추정 누계 1.20달러. 실제 청구액은 확인하지 못했다. 고블린과 해골은 배경 키잉과 캐릭터 일관성 실패로 제외했다.

## 2차 생성과 비용 기록

모델: openai/gpt-image-2.6-flare. 생성일: 2026-12-05. dry-run에 가격이 없어 장당 0.15달러를 가정한다. 실제 청구액은 확인하지 못했다. 기존 8장 포함 총 18장, 추정 누계 2.70달러다.

### goblin

프롬프트: small green goblin with dagger HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark sprite sheet, 4 columns 3 rows, solid flat #00FFFF background, no text, no labels, no shadow. Row 1: idle. Row 2: walk. Row 3: hit reaction.

참조: games/assets/hero.png. 추정 누계: $1.35.

### skeleton

프롬프트: skeleton warrior holding sword HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark sprite sheet, 4 columns 3 rows, solid flat pure green (#00FF00) background, no text, no labels, no shadow. Row 1: idle. Row 2: walk. Row 3: hit reaction.

참조: games/assets/hero.png. 추정 누계: $1.50.

### slime

프롬프트: round blue slime HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark sprite sheet, 4 columns 3 rows, solid flat pure green (#00FF00) background, no text, no labels, no shadow. Row 1: idle. Row 2: walk. Row 3: hit reaction.

참조: games/assets/hero.png. 추정 누계: $1.65.

### items

프롬프트: Eight distinct game item icons in a strict 4 columns by 2 rows grid: sword, shield, potion, scroll, ring, helmet, armor, key. Center each in a separate equal cell. Entire background uniformly pure flat bright green #00FF00 with no gradients, shadows, texture or vignette. HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark

참조: games/assets/hero.png. 추정 누계: $1.80.

### ui

프롬프트: Game UI asset sheet: separate inventory panel frame, rectangular button, empty health bar frame, gold coin icon, decorative corner ornament, arranged clearly separated without overlap, front view. Entire background uniformly pure flat bright green #00FF00 with no gradients, shadows, texture or vignette. HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark

참조: games/assets/hero.png. 추정 누계: $1.95.

### slash

프롬프트: Game VFX sprite sheet, exactly 4 columns by 1 row: consecutive frames of sword slash arc appearing and fading, no character, centered separated equal cells. Entire background uniformly pure flat bright green #00FF00, no gradients, no shadows. HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark

참조: games/assets/hero.png. 추정 누계: $2.10.

### hit

프롬프트: Game VFX sprite sheet, exactly 4 columns by 1 row: consecutive frames of impact spark appearing and fading, no character, centered separated equal cells. Entire background uniformly pure flat bright green #00FF00, no gradients, no shadows. HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark

참조: games/assets/hero.png. 추정 누계: $2.25.

### gold

프롬프트: Game VFX sprite sheet, exactly 4 columns by 1 row: consecutive frames of gold coin pickup sparkle appearing and fading, no character, centered separated equal cells. Entire background uniformly pure flat bright green #00FF00, no gradients, no shadows. HD-2D pixel art, muted teal and warm gold palette, matching reference visual style, no text, no labels, no watermark

참조: games/assets/hero.png. 추정 누계: $2.40.

### goblin2

프롬프트: a short green goblin creature with big pointed ears, leather armor, and dagger, not a human HD-2D pixel art, muted teal and warm gold palette, no text, no labels, no watermark sprite sheet, 4 columns 3 rows, solid flat #00FFFF background, no text, no labels, no shadow. Row 1: idle animation. Row 2: walking animation. Row 3: hit reaction recoiling from an impact not attacking.

참조: games/assets/field.png. 추정 누계: $2.55.

### skeleton2

프롬프트: a bare bone skeletal monster with exposed skull, ribs and limbs, ragged cloth and rusty sword, not a human HD-2D pixel art, muted teal and warm gold palette, no text, no labels, no watermark sprite sheet, 4 columns 3 rows, solid flat pure green (#00FF00) background, no text, no labels, no shadow. Row 1: idle animation. Row 2: walking animation. Row 3: hit reaction recoiling from an impact not attacking.

참조: games/assets/field.png. 추정 누계: $2.70.

후처리: goblin2와 skeleton2, slime은 응답의 알파 채널을 보존하고 genforge 128색 양자화와 4×3 분할, 아틀라스 내보내기를 적용했다. items는 알파를 보존해 4×2로 자르고 각 64×64로 축소했다. ui는 알파를 보존해 구성 요소별로 자르고 effects는 알파를 보존해 512×512로 축소했다. goblin과 skeleton의 첫 2차 결과는 형태 불일치로 사용하지 않았다. 패럴랙스 레이어는 제작하지 않았다.

## 후속 보정

몬스터 프레임마다 알파 48 미만과 24픽셀 미만의 고립 성분을 제거하고 가장자리 알파를 조정한 뒤 아틀라스를 다시 내보냈다. 인벤토리 패널 내부는 균일한 반투명 색으로 채웠으며 체력 채움은 수작업으로 제작했다. UI 슬라이스 경계는 `ui/slices.json`에 기록한다. 추가 이미지 생성은 없다.

### field-clean

`field.png`의 영웅을 제거하기 위해 OpenAI 이미지 편집으로 영웅 없는 배경을 생성하고 해당 영역을 원본에 합성했다. 나머지 영역은 원본을 유지했다. 편집 프롬프트: 영웅과 검, 그림자를 제거하고 주변 숲과 덤불, 길을 같은 픽셀 아트로 복원한다.

## HUD 영웅 초상

`ui/hero-portrait.png`은 hero 아틀라스의 첫 프레임을 잘라 제작했다.
## 아이템 및 희귀도 프레임 추가

생성일: 2026-12-05. 모델: openai/gpt-image-2.6-flare. 도구: genforge. 실제 청구액은 확인하지 못했다.

- 프롬프트: Sixteen distinct fantasy game item icons in strict 4 by 4 grid, one centered per cell: dagger, axe, bow, staff, spear, gloves, boots, cloak, red small potion, red medium potion, red large potion, blue mana potion, bread, ore, leather, gemstone. Transparent background. HD-2D pixel art, muted teal and warm gold palette, match reference style, no text, no labels, no watermark, no frames.
- 프롬프트: Sixteen distinct fantasy game item icons in strict 4 by 4 grid, one centered per cell: rune stone, necklace, hammer, wand, crossbow, book, herb, mushroom, fish, cheese, crystal, ingot, feather, belt, bracelet, bomb. Transparent background. HD-2D pixel art, muted teal and warm gold palette, match reference style, no text, no labels, no watermark, no frames.
- 프롬프트: Five distinct square inventory slot frames arranged horizontally with ample spacing: common gray iron, uncommon green, rare blue, epic purple, legendary luminous ornate gold. Front view, empty transparent center and transparent background, perfectly straight edges, symmetrical corners, suitable for nine slice scaling. HD-2D fantasy pixel art, no text, no icons, no watermark.

참조: 아이템 시트는 items/sword.png, 프레임 시트는 ui/inventory.png. 후처리: 아이템 4×4 분할 및 64×64 축소, 낮은 알파 제거. 프레임 5분할 및 96×96 축소, 중앙 잡티 제거. contact sheet는 합성 미리보기다.

## 축소 인벤토리 프레임

`ui/panel-frame-small.png`은 `ui/inventory.png`를 최근접 보간으로 절반 크기로 줄였다.

`ui/rarity/small-*.png`은 각 등급 테두리 원본을 최근접 보간으로 절반 크기로 줄였다.

## Godot 데모의 슬라임

`games/idle-rpg-godot/art/slime.png`은 이 디렉터리 밖에 있지만 같은 방식으로 Gen Forge로 생성한 AI 이미지다. [Godot 데모 문서](../idle-rpg-godot/README.md)에 따르면 에셋 PR #29의 초기 슬라임 아틀라스를 재사용한다. 초기 슬라임의 생성 기록은 위 "slime" 절에 있다. 현재 `slime-atlas/slime.png`과는 바이트가 다르다.
