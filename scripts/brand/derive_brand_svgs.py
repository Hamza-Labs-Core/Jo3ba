"""Derives the Jo3ba wordmark SVGs from the generated original in design/brand/original.

    python scripts/brand/derive_brand_svgs.py design/brand/original src/MakeItOffline/Assets/Brand

The icon is not derived here: 48 px and up come from design/brand/original/jo3ba-icon-realistic.png, and
jo3ba-icon-small.svg, the flat mark for 16 to 32 px, is drawn by hand to follow it.
The wordmark is recoloured gold, without the white background, with its counters cut out (even-odd).
It prints the wordmark as Avalonia path data for BrandWordmarkGeometry in Styles/Brand.axaml.
Then run render_brand_assets.py to make the .ico, .icns and PNGs.
"""
import re
import sys

src_dir, out_dir = sys.argv[1], sys.argv[2]
GOLD = "#E0B13C"
DARK_GOLD = "#7A5A10"


def paths(svg):
    svg = re.sub(r"<metadata>.*?</metadata>", "", svg, flags=re.S)
    return [(m.group(1), " ".join(m.group(2).split())) for m in
            re.finditer(r'fill="rgb\(([\d,]+)\)" d="([^"]+)"', svg)]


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
