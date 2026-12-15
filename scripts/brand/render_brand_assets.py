"""Renders the Jo3ba app icons.

The rendered files are committed, so building the app needs none of this. Run it again after changing a source:

    python -m venv .venv-brand
    .venv-brand/Scripts/python -m pip install resvg-py pillow   (bin/python on Linux and macOS)
    .venv-brand/Scripts/python scripts/brand/render_brand_assets.py

Two sources:
- 48 px and up: design/brand/original/jo3ba-icon-realistic.png, the realistic velvet pouch with a gold cord, play
  triangle and coin. It is cropped to its tile, the corners outside the tile are made transparent, and it is scaled
  down with Lanczos on premultiplied alpha.
- 16 to 32 px: src/MakeItOffline/Assets/Brand/jo3ba-icon-small.svg, a flat gold mark of the same pouch, play
  triangle and coin, because the realistic art turns to mush at those sizes.
"""
import io
from pathlib import Path

import resvg_py
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[2]
BRAND = ROOT / "src" / "MakeItOffline" / "Assets" / "Brand"
REALISTIC = ROOT / "design" / "brand" / "original" / "jo3ba-icon-realistic.png"
PACKAGING = ROOT / "packaging" / "icons"
SMALL_LIMIT = 32

# The tile of the realistic art: its gold rim reaches the left and top edges and ends at about 2029 px on the right
# and 2026 px at the bottom of the 2048 px image
TILE_BOX = (0, 0, 2032, 2032)
# Pixels darker than this, reached from a corner without crossing the rim, are outside the tile
OUTSIDE_LEVEL = 40


def realistic_master() -> Image.Image:
    art = Image.open(REALISTIC).convert("RGB").crop(TILE_BOX)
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


def render_small(size: int) -> Image.Image:
    png = bytes(resvg_py.svg_to_bytes(svg_path=str(BRAND / "jo3ba-icon-small.svg"), width=size, height=size))
    return Image.open(io.BytesIO(png)).convert("RGBA")


def main() -> None:
    master = realistic_master()

    def icon(size: int) -> Image.Image:
        return render_small(size) if size <= SMALL_LIMIT else scale(master, size)

    def save_multi(path: Path, sizes: list[int], fmt: str) -> None:
        images = [icon(size) for size in sizes]
        images[-1].save(path, format=fmt, sizes=[(s, s) for s in sizes], append_images=images[:-1])
        print(f"wrote {path.relative_to(ROOT)}")

    # Windows: the executable, window and tray icon
    save_multi(BRAND / "jo3ba.ico", [16, 24, 32, 48, 64, 128, 256], "ICO")

    # The pictures the About, splash and welcome screens and the README show
    icon(256).save(BRAND / "jo3ba-icon-256.png")
    print("wrote src/MakeItOffline/Assets/Brand/jo3ba-icon-256.png")

    # The flat mark for the title bar, where the icon is about 26 px
    render_small(64).save(BRAND / "jo3ba-icon-small-64.png")
    print("wrote src/MakeItOffline/Assets/Brand/jo3ba-icon-small-64.png")

    # Linux: the hicolor sizes; the 256 px one ships next to the executable for the autostart entry
    linux = PACKAGING / "linux"
    linux.mkdir(parents=True, exist_ok=True)
    for size in [16, 24, 32, 48, 64, 128, 256, 512]:
        icon(size).save(linux / f"jo3ba-{size}.png")
    print(f"wrote {linux.relative_to(ROOT)}/jo3ba-*.png")

    # macOS: an .icns for an app bundle
    mac = PACKAGING / "macos"
    mac.mkdir(parents=True, exist_ok=True)
    save_multi(mac / "jo3ba.icns", [16, 32, 64, 128, 256, 512, 1024], "ICNS")


if __name__ == "__main__":
    main()
