"""Derives the clean Jo3ba brand SVGs from the generated originals in design/brand/original.

    python scripts/brand/derive_brand_svgs.py design/brand/original src/MakeItOffline/Assets/Brand

The icon is the original's black tile and pouch, recoloured gold on black, without the outer orange frame.
jo3ba-icon-small.svg leaves out the thin drawstring loop and draws the pouch larger, for 16 to 48 px.
The wordmark is recoloured gold, without the white background, with its counters cut out (even-odd).
It prints the wordmark as Avalonia path data for BrandWordmarkGeometry in Styles/Brand.axaml.
Then run render_brand_assets.py to make the .ico, .icns and PNGs.
"""
import re
import sys

src_dir, out_dir = sys.argv[1], sys.argv[2]
GOLD = "#E0B13C"
DARK_GOLD = "#7A5A10"
BLACK = "#0A0A0A"


def paths(svg):
    svg = re.sub(r"<metadata>.*?</metadata>", "", svg, flags=re.S)
    return [(m.group(1), " ".join(m.group(2).split())) for m in
            re.finditer(r'fill="rgb\(([\d,]+)\)" d="([^"]+)"', svg)]


pouch = paths(open(f"{src_dir}/3-pouch.svg", encoding="utf-8").read())
# 0 background, 1 orange frame, 2 black tile, 3 pouch body, 4 play triangle, 5 arrow, 6 drawstring loop,
# 7 hole in the loop, 8 neck band
body, play, arrow, loop, hole, neck = (pouch[i][1] for i in (3, 4, 5, 6, 7, 8))


def icon(with_loop, cx, cy, scale):
    tx, ty = 512 - cx * scale, 512 - cy * scale
    parts = [f'<path fill="{GOLD}" d="{body}"/>', f'<path fill="{BLACK}" d="{play}"/>',
             f'<path fill="{GOLD}" d="{arrow}"/>', f'<path fill="{GOLD}" d="{neck}"/>']
    if with_loop:
        parts += [f'<path fill="{GOLD}" d="{loop}"/>', f'<path fill="{BLACK}" d="{hole}"/>']
    inner = "\n    ".join(parts)
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="1024" height="1024">
  <title>Jo3ba</title>
  <rect width="1024" height="1024" rx="224" fill="{BLACK}"/>
  <g transform="translate({tx:.2f} {ty:.2f}) scale({scale})">
    {inner}
  </g>
</svg>
'''


# Full mark spans x 715..1335, y 620..1406; without the loop, x 830..1335, y 810..1406.
open(f"{out_dir}/jo3ba-icon.svg", "w", encoding="utf-8").write(icon(True, 1025, 1013, 0.92))
open(f"{out_dir}/jo3ba-icon-small.svg", "w", encoding="utf-8").write(icon(False, 1082, 1108, 1.2))

word = paths(open(f"{src_dir}/4-wordmark.svg", encoding="utf-8").read())
# 0 background, 1 b, 2 b counter, 3 a, 4 a counter, 5 o, 6 o counter, 7 play in o, 8 3, 9 J
b, bc, a, ac, o, oc, tri, three, j = (word[i][1] for i in range(1, 10))


def wordmark(color, name):
    letters = [j, f"{o} {oc}", tri, three, f"{b} {bc}", f"{a} {ac}"]
    body = "\n  ".join(f'<path fill="{color}" fill-rule="evenodd" d="{d}"/>' for d in letters)
    svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="650 490 1770 520" width="1770" height="520">
  <title>Jo3ba</title>
  {body}
</svg>
'''
    open(f"{out_dir}/{name}", "w", encoding="utf-8").write(svg)


wordmark(GOLD, "jo3ba-wordmark.svg")
wordmark(DARK_GOLD, "jo3ba-wordmark-on-light.svg")

# Avalonia path data for the wordmark, in the same coordinates (F0 = even-odd, so counters stay open)
print("F0 " + " ".join([j, o, oc, tri, three, b, bc, a, ac]))
