#!/usr/bin/env python3
"""Draws Open Display's Windows icons from the same geometry as the macOS app icon.

    python3 windows/tools/make_icons.py      (needs Pillow: pip install pillow)

Writes to windows/src/OpenDisplay/Assets/:
  OpenDisplay.ico  the app icon: the light tile with the display outline (16 to 256 px)
  TrayBlack.ico    the tray glyph for a light taskbar
  TrayWhite.ico    the tray glyph for a dark taskbar

The tray glyphs are drawn per size on the pixel grid, so their 1 px lines stay sharp at
16, 20 and 24 px (100%, 125% and 150% scale) instead of blurring across two pixels.
"""
from pathlib import Path

from PIL import Image, ImageDraw

ASSETS = Path(__file__).resolve().parent.parent / "src" / "OpenDisplay" / "Assets"

# The same colours as macos/OpenDisplay/AppIcon.icon (light appearance).
TILE_TOP = (0xFF, 0xFF, 0xFF)
TILE_BOTTOM = (0xDF, 0xE3, 0xEA)
GLYPH = (0x2B, 0x2F, 0x38)

APP_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
TRAY_SIZES = [16, 20, 24, 32, 40, 48, 64]
SS = 8  # supersampling factor


def app_icon(size: int) -> Image.Image:
    """The tile and display outline on the app icon's 1024-unit grid."""
    big = size * SS
    u = big / 1024
    # Small sizes fill the square; larger ones leave room around the tile like other Windows icons.
    inset = 0 if size <= 24 else round(1024 * 0.0625)
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))

    # Vertical gradient tile, clipped to a rounded square.
    gradient = Image.new("RGBA", (big, big))
    gd = ImageDraw.Draw(gradient)
    for y in range(big):
        t = y / max(big - 1, 1)
        gd.line([(0, y), (big, y)], fill=tuple(round(a + (b - a) * t) for a, b in zip(TILE_TOP, TILE_BOTTOM)) + (255,))
    mask = Image.new("L", (big, big), 0)
    lo, hi = inset * u, (1024 - inset) * u
    radius = 230 * (1024 - 2 * inset) / 1024 * u
    ImageDraw.Draw(mask).rounded_rectangle([lo, lo, hi - 1, hi - 1], radius=radius, fill=255)
    img.paste(gradient, (0, 0), mask)

    d = ImageDraw.Draw(img)
    # A faint edge so the white tile still reads on a white background.
    d.rounded_rectangle([lo, lo, hi - 1, hi - 1], radius=radius, outline=(0, 0, 0, 36), width=max(SS, round(8 * u)))

    # The glyph scales with the tile; at small sizes its lines stay at least 1 px wide.
    scale = (1024 - 2 * inset) / 1024

    def p(x: float, y: float) -> tuple[float, float]:
        return ((inset + x * scale) * u, (inset + y * scale) * u)

    stroke = max(56 * scale * u, SS * 1.0)
    x0, y0 = p(212, 262)
    x1, y1 = p(812, 662)
    d.rounded_rectangle([x0, y0, x1, y1], radius=60 * scale * u, outline=GLYPH + (255,), width=round(stroke))
    w = round(stroke)
    cx, _ = p(512, 0)
    _, ny0 = p(0, 662)
    _, ny1 = p(0, 752)
    d.line([(cx, ny0), (cx, ny1)], fill=GLYPH + (255,), width=w)
    bx0, by = p(392, 770)
    bx1, _ = p(632, 770)
    d.line([(bx0, by), (bx1, by)], fill=GLYPH + (255,), width=w)
    for x in (bx0, bx1):
        d.ellipse([x - w / 2, by - w / 2, x + w / 2, by + w / 2], fill=GLYPH + (255,))
    return img.resize((size, size), Image.LANCZOS)


def tray_glyph(size: int, color: tuple[int, int, int]) -> Image.Image:
    """A display outline and stand, snapped to whole pixels at this size."""
    s = max(1, round(size / 16))           # line width in pixels: 1 up to 24 px, then 2, 3...
    m = max(1, round(size / 16))           # margin
    top = round(size * 0.125)
    bottom = round(size * 0.75)            # first row below the screen outline
    neck = 2 * ((s + 1) // 2)              # an even width, so the stand is centred
    base_w = 2 * round(size * 0.25)
    base_y = size - m - s                  # first row of the base line
    r = max(1, round(size * 0.12))

    big = size * SS
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    fill = color + (255,)
    # The outline's outer edge sits on pixel boundaries, s pixels thick.
    d.rounded_rectangle([m * SS, top * SS, (size - m) * SS - 1, bottom * SS - 1], radius=r * SS, outline=fill, width=s * SS)
    # Neck from the screen to the base, and the base.
    d.rectangle([(size // 2 - neck // 2) * SS, bottom * SS, (size // 2 + neck // 2) * SS - 1, base_y * SS - 1], fill=fill)
    d.rectangle([(size // 2 - base_w // 2) * SS, base_y * SS, (size // 2 + base_w // 2) * SS - 1, (base_y + s) * SS - 1], fill=fill)
    return img.resize((size, size), Image.BOX)


def save_ico(path: Path, images: list[Image.Image], bmp: bool = False) -> None:
    images = sorted(images, key=lambda i: i.width, reverse=True)
    extra = {"bitmap_format": "bmp"} if bmp else {}
    images[0].save(path, format="ICO", sizes=[(i.width, i.height) for i in images], append_images=images[1:], **extra)
    print(f"wrote {path.relative_to(ASSETS.parent.parent.parent.parent)} ({', '.join(str(i.width) for i in reversed(images))} px)")


def main() -> None:
    ASSETS.mkdir(parents=True, exist_ok=True)
    save_ico(ASSETS / "OpenDisplay.ico", [app_icon(n) for n in APP_SIZES])
    # Tray icons as plain 32-bit bitmaps, the format every version of the notification area reads.
    save_ico(ASSETS / "TrayBlack.ico", [tray_glyph(n, (0x1C, 0x1C, 0x1C)) for n in TRAY_SIZES], bmp=True)
    save_ico(ASSETS / "TrayWhite.ico", [tray_glyph(n, (0xFF, 0xFF, 0xFF)) for n in TRAY_SIZES], bmp=True)


if __name__ == "__main__":
    main()
