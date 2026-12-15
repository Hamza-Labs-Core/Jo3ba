"""Renders the Jo3ba app icons.

The rendered files are committed, so building the app needs none of this. Run it again after changing a source:

    python -m venv .venv-brand
    .venv-brand/Scripts/python -m pip install pillow   (bin/python on Linux and macOS)
    .venv-brand/Scripts/python scripts/brand/render_brand_assets.py

Two sources, both 2048 px realistic art of the velvet pouch with a gold cord, play triangle and coin:
- design/brand/original/jo3ba-icon-realistic.png, on a dark tile. Every size of the .ico, the .icns and the Linux
  icons comes from it, from 16 px up, as do jo3ba-icon-256.png and jo3ba-icon-64.png.
- design/brand/original/jo3ba-icon-realistic-light.png, on a cream tile. It gives jo3ba-icon-light-256.png and
  jo3ba-icon-light-64.png, which the app shows in the Light theme and the README shows in light mode.

Each is cropped to its tile, the black corners outside the tile are made transparent, and it is scaled down with
Lanczos on premultiplied alpha. Sizes up to 64 px get a light unsharp mask so the pouch keeps its shape.
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[2]
BRAND = ROOT / "src" / "MakeItOffline" / "Assets" / "Brand"
ORIGINALS = ROOT / "design" / "brand" / "original"
REALISTIC = ORIGINALS / "jo3ba-icon-realistic.png"
REALISTIC_LIGHT = ORIGINALS / "jo3ba-icon-realistic-light.png"
PACKAGING = ROOT / "packaging" / "icons"

# The tile of the realistic art. In both images the bright line of the gold rim sits about 20 px in from the left
# and top edges, at about 2028 px on the right and 2023 px at the bottom. The box keeps a few pixels of rim past
# that line, and both images use the same box so the two icons have the same shape.
TILE_BOX = (0, 0, 2032, 2032)
# Pixels darker than this, reached from a corner without crossing the rim, are outside the tile
OUTSIDE_LEVEL = 40


def realistic_master(source: Path) -> Image.Image:
    art = Image.open(source).convert("RGB").crop(TILE_BOX)
    width, height = art.size

    # Flood the dark background in from each corner; the bright rim stops it, so what it reaches is outside the tile
    dark = art.convert("L").point(lambda v: 0 if v < OUTSIDE_LEVEL else 255)
    for corner in [(0, 0), (width - 1, 0), (0, height - 1), (width - 1, height - 1)]:
        if dark.getpixel(corner) == 0:
            ImageDraw.floodfill(dark, corner, 128)
    outside = dark.point(lambda v: 255 if v == 128 else 0)
    # Soften the cut over a couple of pixels so the rim keeps a smooth edge
    alpha = Image.eval(outside.filter(ImageFilter.GaussianBlur(2)), lambda v: 255 - v)

    master = art.convert("RGBA")
    master.putalpha(alpha)
    return master


def scale(master: Image.Image, size: int) -> Image.Image:
    # Premultiplied, so the transparent corners don't bleed into the rim
    small = master.convert("RGBa").resize((size, size), Image.LANCZOS).convert("RGBA")
    if size <= 64:
        small = small.filter(ImageFilter.UnsharpMask(radius=0.6, percent=60, threshold=2))
    return small


def save(image: Image.Image, path: Path) -> None:
    image.save(path)
    print(f"wrote {path.relative_to(ROOT)}")


def main() -> None:
    master = realistic_master(REALISTIC)
    light = realistic_master(REALISTIC_LIGHT)

    def save_multi(path: Path, sizes: list[int], fmt: str) -> None:
        images = [scale(master, size) for size in sizes]
        images[-1].save(path, format=fmt, sizes=[(s, s) for s in sizes], append_images=images[:-1])
        print(f"wrote {path.relative_to(ROOT)}")

    # Windows: the executable, window and tray icon
    save_multi(BRAND / "jo3ba.ico", [16, 24, 32, 48, 64, 128, 256], "ICO")

    # The pictures the About, splash and welcome screens and the README show, and the title bar's icon,
    # which is about 26 px; the light ones are for the Light theme
    save(scale(master, 256), BRAND / "jo3ba-icon-256.png")
    save(scale(master, 64), BRAND / "jo3ba-icon-64.png")
    save(scale(light, 256), BRAND / "jo3ba-icon-light-256.png")
    save(scale(light, 64), BRAND / "jo3ba-icon-light-64.png")

    # Linux: the hicolor sizes; the 256 px one ships next to the executable for the autostart entry
    linux = PACKAGING / "linux"
    linux.mkdir(parents=True, exist_ok=True)
    for size in [16, 24, 32, 48, 64, 128, 256, 512]:
        scale(master, size).save(linux / f"jo3ba-{size}.png")
    print(f"wrote {linux.relative_to(ROOT)}/jo3ba-*.png")

    # macOS: an .icns for an app bundle
    mac = PACKAGING / "macos"
    mac.mkdir(parents=True, exist_ok=True)
    save_multi(mac / "jo3ba.icns", [16, 32, 64, 128, 256, 512, 1024], "ICNS")


if __name__ == "__main__":
    main()
