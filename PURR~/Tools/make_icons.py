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

WATER = [(20, 90, 200), (40, 150, 235), (60, 200, 230), (150, 225, 245), (30, 120, 170), (90, 170, 255), (235, 250, 255)]


def ellipse(cx, cy, rx, ry, n=48, a0=0.0):
    return [(cx + rx * math.cos(a0 + 2 * math.pi * i / n), cy + ry * math.sin(a0 + 2 * math.pi * i / n)) for i in range(n)]


# PURR Water Surface: a breaking wave over a swell
crest = [(56, 300)] + [(x, 300 - 150 * math.sin(math.pi * (x - 56) / 300) ** 2) for x in range(56, 357, 12)] + \
        [(380, 140), (430, 110), (456, 150), (420, 175), (392, 230), (456, 300)]
wave = crest + [(456, 330)] + [(x, 330 + 22 * math.sin(x / 40)) for x in range(456, 55, -16)]
swell = [(x, 380 + 18 * math.sin(x / 55 + 1.0)) for x in range(56, 457, 16)] + [(456, 452), (56, 452)]
icon("PurrWater", [wave, swell], 101, palette=WATER, density=34)

# PURR Underwater: a fish and bubbles
fish = ellipse(236, 300, 150, 92, 48) + [(380, 300)]
tail = [(370, 300), (460, 220), (440, 300), (460, 380)]
bubbles = [circle(150, 110, 40, 28), circle(250, 80, 28, 24), circle(330, 130, 20, 20)]
icon("PurrUnderwater", [fish, tail] + bubbles, 103, palette=WATER, density=30)

# PURR Water Drops: a drop
drop = [(256, 40)] + [(256 + 150 * math.cos(a), 300 + 150 * math.sin(a)) for a in [math.radians(d) for d in range(-35, 216, 8)]]
icon("PurrWaterDrops", [drop], 107, palette=WATER, density=24)

# PURR Volumetric Clouds: a cloud
cloud = [circle(170, 290, 100, 40), circle(280, 220, 130, 48), circle(370, 300, 90, 40), [(80, 300), (440, 300), (440, 380), (80, 380)]]
icon("PurrClouds", cloud, 109, palette=[(150, 170, 200), (200, 210, 230), (240, 245, 255), (110, 130, 170), (255, 210, 150), (180, 190, 215)], density=30)

# PURR Local Volumetric Fog: a box of mist
cube = [(256, 60), (440, 150), (440, 360), (256, 452), (72, 360), (72, 150)]
icon("PurrLocalFog", [cube], 113, density=26)

# PURR Planar Reflection Probe: a mirror plane under a ball
plane = [(56, 380), (256, 300), (456, 380), (256, 460)]
icon("PurrPlanar", [plane, circle(256, 180, 110, 48)], 127, density=28)

# PURR ray tracing (RT shadows, RTAO): a ray bouncing
ray = [(70, 120), (150, 70), (300, 260), (360, 170), (450, 230), (330, 450), (270, 300), (190, 380)]
icon("PurrRayTracing", [ray], 131, density=24)

# PURR Subsurface Scattering / diffusion profiles: a leaf with light through it
leaf = [(256 + 190 * math.sin(t) * (1 - abs(math.cos(t)) * 0.0), 256 - 200 * math.cos(t)) for t in [i * math.pi / 24 for i in range(25)]]
leaf = [(256 + 170 * math.sin(math.pi * i / 24), 56 + 400 * i / 24) for i in range(25)] + [(256 - 170 * math.sin(math.pi * i / 24), 456 - 400 * i / 24) for i in range(25)]
icon("PurrSubsurface", [leaf], 137, palette=[(218, 83, 100), (255, 140, 110), (255, 177, 46), (240, 100, 80), (255, 200, 160), (95, 221, 95)], density=28)

names = ["PurrCat", "PurrSkinnedMesh", "PurrGI", "PurrReflections", "PurrFog", "PurrShadows", "PurrSky",
         "PurrWater", "PurrUnderwater", "PurrWaterDrops", "PurrClouds", "PurrLocalFog", "PurrPlanar", "PurrRayTracing", "PurrSubsurface"]
sheet = Image.new("RGBA", (128 * len(names), 128), (60, 60, 60, 255))
for k, n in enumerate(names):
    im = Image.open(os.path.join(OUT, n + ".png"))
    sheet.paste(im, (128 * k, 0), im)
sheet.save(os.path.join(os.path.dirname(os.path.abspath(__file__)), "icons_sheet.png"))
print("icons in", os.path.abspath(OUT))
