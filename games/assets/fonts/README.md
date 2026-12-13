# 게임 폰트

Galmuri11 Bold는 한글과 영문을 지원하는 픽셀 폰트다. `sample.png`는 아틀라스로 합성한 시연 문자열이다. 재배포 조건은 LICENSE.txt와 PROVENANCE.md에 있다.

## 재생성

개발자는 Python 3에서 `pip install pillow==13.0.0 fonttools==4.69.1` 후 `python games/assets/fonts/generate.py`를 실행한다. LINES에 게임의 실제 문자열을 추가하면 생성기는 글리프 집합을 갱신한다. 현재 기준 브랜치에는 게임 HUD 구현이 없다. 그래서 생성기 입력은 시연 문자열과 예상 HUD 문구를 포함한다. 폰트에 없는 글자가 있으면 생성이 실패한다. 게임 워커는 실제 문자열을 추가해 다시 생성해야 한다.

생성기는 12px 원본의 2배와 3배를 최근접 보간한다. JSON의 글리프 키는 유니코드 문자다. x, y, width, height는 PNG의 픽셀 영역이다. 호스트는 그릴 위치에 offsetX, offsetY를 더한다. 호스트는 advance만큼 다음 글자를 이동한다. lineHeight는 줄 간격이다. 문자마다 셀에 여백이 포함되어 있다. 그래서 호스트는 알파 블렌딩으로 글자를 겹쳐 그린다. 아틀라스에는 열거된 문자만 있다. 새로운 문구는 재생성이 필요하다.

## Three.js

웹 UI 호스트는 로컬 폰트를 제공한다. CSS는 로컬 폰트를 불러올 수 있다. 개발자는 URL을 서버의 정적 파일 경로에 맞게 조정한다.

```css
@font-face { font-family: Galmuri; src: url('/assets/fonts/Galmuri11-Bold.ttf') format('truetype'); }
.hud { font-family: Galmuri, monospace; font-size: 24px; }
```

아틀라스를 텍스처로 쓸 때 개발자는 `THREE.NearestFilter`를 minFilter와 magFilter에 지정한다. 개발자는 밉맵을 끈다. 개발자는 화면 배율도 정수로 유지한다.

## Godot 4

개발자는 폰트를 프로젝트의 `res://assets/fonts/`에 복사하고 가져온다. 이어서 개발자는 다음처럼 폰트를 할당한다.

```gdscript
var font: FontFile = load("res://assets/fonts/Galmuri11-Bold.ttf")
$Label.add_theme_font_override("font", font)
$Label.add_theme_font_size_override("font_size", 24)
```

개발자는 픽셀 선명도를 프로젝트의 텍스처 필터와 실제 화면 배율에 따라 확인한다.
