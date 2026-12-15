"""Renders the Jo3ba app icons from the SVG sources in src/MakeItOffline/Assets/Brand.

The rendered files are committed, so building the app needs none of this. Run it again after changing an SVG:

    python -m venv .venv-brand
    .venv-brand/Scripts/python -m pip install resvg-py pillow   (bin/python on Linux and macOS)
    .venv-brand/Scripts/python scripts/brand/render_brand_assets.py

Sizes up to 48 px use jo3ba-icon-small.svg, which leaves out the thin drawstring loop so the pouch stays readable;
larger sizes use jo3ba-icon.svg.
"""
import io
from pathlib import Path

import resvg_py
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
BRAND = ROOT / "src" / "MakeItOffline" / "Assets" / "Brand"
PACKAGING = ROOT / "packaging" / "icons"
SMALL_LIMIT = 48


def render(size: int, small: bool | None = None) -> Image.Image:
    if small is None:
        small = size <= SMALL_LIMIT
    source = BRAND / ("jo3ba-icon-small.svg" if small else "jo3ba-icon.svg")
    png = bytes(resvg_py.svg_to_bytes(svg_path=str(source), width=size, height=size))
    return Image.open(io.BytesIO(png)).convert("RGBA")


def save_multi(path: Path, sizes: list[int], fmt: str) -> None:
    images = [render(size) for size in sizes]
    largest = images[-1]
    largest.save(path, format=fmt, sizes=[(s, s) for s in sizes], append_images=images[:-1])
    print(f"wrote {path.relative_to(ROOT)}")


def main() -> None:
    # Windows: the executable, window and tray icon
    save_multi(BRAND / "jo3ba.ico", [16, 24, 32, 48, 64, 128, 256], "ICO")

    # The picture of the icon that the splash and welcome screens show
    render(256).save(BRAND / "jo3ba-icon-256.png")
    print("wrote src/MakeItOffline/Assets/Brand/jo3ba-icon-256.png")

    # The small mark for the title bar, where the icon is about 26 px
    render(64, small=True).save(BRAND / "jo3ba-icon-small-64.png")
    print("wrote src/MakeItOffline/Assets/Brand/jo3ba-icon-small-64.png")

    # Linux: the hicolor sizes; the 256 px one ships next to the executable for the autostart entry
    linux = PACKAGING / "linux"
    linux.mkdir(parents=True, exist_ok=True)
    for size in [16, 24, 32, 48, 64, 128, 256, 512]:
        render(size).save(linux / f"jo3ba-{size}.png")
    print(f"wrote {linux.relative_to(ROOT)}/jo3ba-*.png")

    # macOS: an .icns for an app bundle
    mac = PACKAGING / "macos"
    mac.mkdir(parents=True, exist_ok=True)
    save_multi(mac / "jo3ba.icns", [16, 32, 64, 128, 256, 512, 1024], "ICNS")


if __name__ == "__main__":
    main()
