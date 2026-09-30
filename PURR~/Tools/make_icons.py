# PURR's component icons in the style of VGeo's (Editor/Icons): a dark outline around a shape of flat coloured facets.
# python make_icons.py  -> ../../Editor/PURR/Icons/*.png (128 x 128, drawn at 512 and downsampled)
import math, os, random
import numpy as np
from PIL import Image, ImageDraw, ImageFilter
from scipy.spatial import Delaunay

S = 512
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "Editor", "PURR", "Icons")
DARK = (20, 24, 34, 255)
PALETTE = [(40, 110, 215), (218, 83, 100), (255, 177, 46), (48, 165, 254), (154, 106, 238), (95, 221, 95), (40, 200, 190), (255, 120, 60)]


def circle(cx, cy, r, n=48):
    return [(cx + r * math.cos(2 * math.pi * i / n), cy + r * math.sin(2 * math.pi * i / n)) for i in range(n)]


def icon(name, shapes, seed, holes=(), palette=PALETTE, density=26):
    rnd = random.Random(seed)
    mask = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(mask)
    for poly in shapes:
        d.polygon(poly, fill=255)
    for poly in holes:
        d.polygon(poly, fill=0)
    # facets: a Delaunay triangulation of points on the outlines and inside, one palette colour each
    pts = []
    for poly in list(shapes) + list(holes):
        step = max(1, len(poly) // 10)
        pts += [poly[i] for i in range(0, len(poly), step)]
    m = np.asarray(mask) > 0
    while len(pts) < density + 40:
        x, y = rnd.uniform(0, S - 1), rnd.uniform(0, S - 1)
        if m[int(y), int(x)]:
            pts.append((x, y))
    pts += [(0, 0), (S, 0), (0, S), (S, S)]
    tri = Delaunay(np.array(pts))
    facets = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    fd = ImageDraw.Draw(facets)
    last = None
    for simplex in tri.simplices:
        c = rnd.choice([p for p in palette if p != last])
        last = c
        fd.polygon([tuple(pts[i]) for i in simplex], fill=c + (255,), outline=DARK, width=5)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # the outline: the shape grown by ~7 px of the final icon
    outline = mask.filter(ImageFilter.MaxFilter(29))
    img.paste(Image.new("RGBA", (S, S), DARK), (0, 0), outline)
    img.paste(facets, (0, 0), mask)
    small = img.resize((128, 128), Image.LANCZOS)
    os.makedirs(OUT, exist_ok=True)
    small.save(os.path.join(OUT, name + ".png"))
    return small


def star(cx, cy, r0, r1, n):
    return [(cx + (r1 if i % 2 == 0 else r0) * math.cos(math.pi * i / n - math.pi / 2),
             cy + (r1 if i % 2 == 0 else r0) * math.sin(math.pi * i / n - math.pi / 2)) for i in range(2 * n)]


# PURR (exposure, TAA, anti-flicker, render features): a cat's head - ears, cheeks
cat = [(96, 176), (118, 52), (206, 132), (256, 124), (306, 132), (394, 52), (416, 176), (440, 260), (420, 350), (360, 420),
       (256, 452), (152, 420), (92, 350), (72, 260)]
icon("PurrCat", [cat], 11)

# PURR Skinned Mesh: a figure (head, body with arms and legs)
head = circle(256, 110, 62, 40)
body = [(160, 190), (352, 190), (452, 300), (412, 336), (340, 262), (336, 330), (372, 460), (296, 460), (256, 360), (216, 460),
        (140, 460), (176, 330), (172, 262), (100, 336), (60, 300)]
icon("PurrSkinnedMesh", [head, body], 23, density=30)

# PURR GI: a sphere lit by probes around it
gi = circle(256, 276, 150, 56)
probes = [circle(92, 96, 44, 24), circle(420, 96, 44, 24)]
icon("PurrGI", [gi] + probes, 37)

# PURR Reflections: a mirror (a cut gem)
gem = [(136, 110), (376, 110), (456, 210), (256, 440), (56, 210)]
icon("PurrReflections", [gem], 5, density=18)

# PURR Fog: three bands of mist
def band(y, h, phase):
    top = [(x, y + 18 * math.sin(x / 70 + phase)) for x in range(56, 457, 16)]
    bottom = [(x, y + h + 18 * math.sin(x / 70 + phase)) for x in range(456, 55, -16)]
    return top + bottom
icon("PurrFog", [band(96, 72, 0.0), band(220, 72, 1.3), band(344, 72, 2.6)], 53)

# PURR shadows (HBAO, contact shadows): a sphere and its shadow
ball = circle(256, 214, 140, 56)
shade = [(80 + 350 * i / 40, 420 + 44 * math.sin(math.pi * i / 40)) for i in range(41)] + [(430, 420 - 30 * math.sin(math.pi * i / 40)) for i in range(0)]
ellipse = [(256 + 190 * math.cos(2 * math.pi * i / 40), 420 + 44 * math.sin(2 * math.pi * i / 40)) for i in range(40)]
icon("PurrShadows", [ball, ellipse], 71)

# PURR Sky (sky, exposure): a sun
icon("PurrSky", [star(256, 256, 150, 236, 12)], 89, holes=[], density=30)

sheet = Image.new("RGBA", (128 * 7, 128), (60, 60, 60, 255))
for k, n in enumerate(["PurrCat", "PurrSkinnedMesh", "PurrGI", "PurrReflections", "PurrFog", "PurrShadows", "PurrSky"]):
    im = Image.open(os.path.join(OUT, n + ".png"))
    sheet.paste(im, (128 * k, 0), im)
sheet.save(os.path.join(os.path.dirname(os.path.abspath(__file__)), "icons_sheet.png"))
print("icons in", os.path.abspath(OUT))
