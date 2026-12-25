"""Draws the logo: one white shape on a teal tile, in the language of OddSnap's. A round lens in the middle, short tapered
rays around it, and one long ray that is the handle.

    python draw.py            writes the pictures and icons of the app and the site
    python draw.py compare    writes compare.png with every candidate at 16, 32 and 256 px beside OddSnap's
"""
import math, re, sys, os
from PIL import Image, ImageDraw
from shapely.geometry import Polygon, Point
from shapely.ops import unary_union
from shapely import affinity

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
TEAL = (0x08, 0x7C, 0x8C)

def ray(angle, base, tip, length, at=(256, 256), start=0):
    a = math.radians(angle); ux, uy = math.cos(a), math.sin(a); px, py = -uy, ux
    p = lambda along, side: (at[0] + ux * along + px * side, at[1] + uy * along + py * side)
    return Polygon([p(start, -base), p(length, -tip), p(length, tip), p(start, base)])

def rounded(shape, outer=17, inner=20):
    shape = shape.buffer(-outer, quad_segs=24).buffer(outer, quad_segs=24)
    return shape.buffer(inner, quad_segs=24).buffer(-inner, quad_segs=24)

def lens(center, body, hole, rays, handle):
    parts = [Point(center).buffer(body, quad_segs=48)]
    parts += [ray(a, b, t, l, center) for a, b, t, l in rays]
    parts.append(ray(45, handle[0], handle[1], handle[2], center))
    return rounded(unary_union(parts)).difference(Point(center).buffer(hole, quad_segs=48))

def fit(shape, width=404):
    x0, y0, x1, y1 = shape.bounds
    k = width / max(x1 - x0, y1 - y0)
    shape = affinity.scale(shape, k, k, origin=(0, 0))
    x0, y0, x1, y1 = shape.bounds
    return affinity.translate(shape, 256 - (x0 + x1) / 2, 256 - (y0 + y1) / 2)

def star(center, body, hole, diagonal, straight, handle, inner=20, width=412):
    rays = [(a,) + diagonal for a in (135, 225, 315)] + [(a,) + straight for a in (0, 90, 180, 270)]
    parts = [Point(center).buffer(body, quad_segs=48)] + [ray(a, b, t, l, center) for a, b, t, l in rays] + [ray(45, *handle, center)]
    return fit(rounded(unary_union(parts), inner=inner).difference(Point(center).buffer(hole, quad_segs=48)), width)

LOGO = star((222, 222), 122, 81, (66, 20, 262), (74, 24, 190), (85, 52, 335))

def candidates():
    c = (222, 222)
    yield "the logo", LOGO
    yield "a star, big lens", star(c, 125, 82, (62, 22, 235), (70, 24, 186), (84, 50, 345))
    yield "b longer rays", star(c, 118, 76, (66, 20, 262), (74, 24, 190), (84, 52, 335))
    yield "c handle widens", star(c, 122, 80, (62, 22, 240), (70, 24, 186), (44, 62, 345))
    yield "d no side rays by handle", fit(rounded(unary_union([Point(c).buffer(128, quad_segs=48)] + [ray(a, 68, 23, l, c) for a, l in ((135, 236), (180, 196), (225, 250), (270, 196), (315, 236))] + [ray(45, 78, 52, 350, c)])).difference(Point(c).buffer(84, quad_segs=48)), 412)
    yield "e three rays", fit(rounded(unary_union([Point(c).buffer(138, quad_segs=48)] + [ray(a, 74, 25, l, c) for a, l in ((180, 216), (225, 262), (270, 216))] + [ray(45, 80, 54, 350, c)])).difference(Point(c).buffer(90, quad_segs=48)), 412)

def oddsnap():
    text = open(os.path.join(ROOT, "external/odd-snap/site/src/components/Logo.tsx"), encoding="utf8").read()
    d = re.search(r'LOGO = "([^"]+)"', text).group(1)
    rings = [[tuple(map(float, p.split())) for p in re.split(r"[ML]", r) if p.strip()] for r in d.split("Z") if r.strip()]
    return Polygon(rings[0], rings[1:])

def paint(shape, size, tile=TEAL, ink=(255, 255, 255), over=8):
    n = size * over; k = n / 512
    picture = Image.new("RGBA", (n, n), (0, 0, 0, 0)); draw = ImageDraw.Draw(picture)
    if tile:
        draw.rounded_rectangle((0, 0, n - 1, n - 1), n * 0.227, fill=tile + (255,))
    mask = Image.new("L", (n, n), 0); on = ImageDraw.Draw(mask)
    for part in getattr(shape, "geoms", [shape]):
        on.polygon([(x * k, y * k) for x, y in part.exterior.coords], fill=255)
        for hole in part.interiors:
            on.polygon([(x * k, y * k) for x, y in hole.coords], fill=0)
    picture.paste(Image.new("RGBA", (n, n), ink + (255,)), (0, 0), mask)
    return picture.resize((size, size), Image.LANCZOS)

def compare():
    items = [("OddSnap", oddsnap(), (0x0B, 0x2F, 0xB9))] + [(n, s, TEAL) for n, s in candidates()]
    sheet = Image.new("RGBA", (290 * len(items), 400), (243, 243, 243, 255)); draw = ImageDraw.Draw(sheet)
    for i, (name, shape, tile) in enumerate(items):
        x = 290 * i + 17
        for size, at in ((256, (x, 14)), (32, (x, 290)), (16, (x + 50, 298)), (48, (x + 90, 282))):
            picture = paint(shape, size, tile); sheet.alpha_composite(picture, at)
        small = paint(shape, 16, tile).resize((64, 64), Image.NEAREST); sheet.alpha_composite(small, (x + 170, 280))
        draw.text((x, 360), name, fill=(0, 0, 0))
    sheet.save(os.path.join(HERE, "compare.png"))

def path(shape, digits=1):
    n = lambda v: f"{v:.{digits}f}".rstrip("0").rstrip(".")
    shape = shape.simplify(0.12)
    out = ""
    for part in getattr(shape, "geoms", [shape]):
        for ring in (part.exterior, *part.interiors):
            points = list(ring.coords)[:-1]
            out += "M" + "L".join(f"{n(x)} {n(y)}" for x, y in points) + "Z"
    return out

def soft(points, r=9, holes=()):
    shape = Polygon(points)
    for hole in holes:
        shape = shape.difference(Polygon(hole).buffer(-6).buffer(6, quad_segs=12))
    return shape.buffer(-r, quad_segs=12).buffer(2 * r, quad_segs=12).buffer(-r, quad_segs=12)

def curves(d):
    """The rings of a path with M, L and Q."""
    rings, at = [], None
    for op, rest in re.findall(r"([MLQZ])([^MLQZ]*)", d):
        v = list(map(float, rest.replace(",", " ").split()))
        if op == "M": rings.append([(v[0], v[1])]); at = (v[0], v[1])
        elif op == "L": rings[-1].append((v[0], v[1])); at = (v[0], v[1])
        elif op == "Q":
            for i in range(1, 9):
                t = i / 8
                rings[-1].append(tuple((1 - t) ** 2 * at[j] + 2 * t * (1 - t) * v[j] + t * t * v[2 + j] for j in (0, 1)))
            at = (v[2], v[3])
    return rings

def name():
    """OddSearch: the two d's, the S and the a are OddSnap's. The e, r, c and h are drawn to match."""
    text = open(os.path.join(ROOT, "external/odd-snap/site/src/components/Logo.tsx"), encoding="utf8").read()
    r = curves(re.search(r'NAME = "([^"]+)"', text).group(1))
    d1, d2, s_, a_ = Polygon(r[0], [r[1]]), Polygon(r[2], [r[3]]), Polygon(r[4]), Polygon(r[6], [r[7]])
    e = soft([(56, -217), (150, -214), (200, -166), (199, -91), (82, -87), (83, -60), (188, -61), (190, -3), (56, 2), (2, -52), (8, -164)], holes=[[(80, -166), (128, -164), (127, -133), (80, -135)]])
    r_ = soft([(2, -214), (74, -217), (80, -200), (128, -219), (176, -214), (173, -140), (88, -136), (91, 1), (7, 3)])
    c = soft([(57, -217), (187, -213), (189, -142), (80, -138), (82, -77), (190, -81), (192, -3), (54, 2), (0, -53), (7, -165)])
    h = soft([(2, -314), (80, -321), (84, -205), (142, -218), (203, -178), (209, 0), (130, 3), (127, -137), (85, -137), (87, 1), (6, 3)])
    letters, x = [d1, d2, s_], s_.bounds[2]
    for letter, gap in ((e, 21), (a_, 22), (r_, 21), (c, 16), (h, 21)):
        x0, _, x1, _ = letter.bounds
        letters.append(affinity.translate(letter, x + gap - x0)); x = x + gap + x1 - x0
    return letters

def wordmark(ink="currentColor"):
    letters = name()
    k = 0.905
    x0, y0, x1, y1 = LOGO.bounds
    # As high as OddSnap's: it stands a little over and under the letters, right before the first d.
    left = 290 - 22 - x1 * k; top = -153 - 256 * k
    right = letters[-1].bounds[2]
    box = (left + x0 * k - 4, top + y0 * k - 4)
    width, height = right + 4 - box[0], (y1 - y0) * k + 8
    return box, width, height, left, top, k, "".join(path(l) for l in letters)

def write(path_, text):
    os.makedirs(os.path.dirname(path_), exist_ok=True)
    open(path_, "w", encoding="utf8", newline="\n").write(text)

def export():
    app = os.path.join(ROOT, "src/OddSearch/Assets")
    os.makedirs(app, exist_ok=True)
    # Without the tile it uses all of the square, as icons next to the clock do.
    whole = fit(LOGO, 500)
    paint(whole, 256, None, (255, 255, 255)).save(os.path.join(app, "oddsearch_on_dark.png"), optimize=True)
    paint(whole, 256, None, (0x1A, 0x1A, 0x1A)).save(os.path.join(app, "oddsearch_on_light.png"), optimize=True)
    paint(LOGO, 512).save(os.path.join(app, "oddsearch.png"), optimize=True)
    paint(LOGO, 1024, over=4).save(os.path.join(HERE, "oddsearch-square.png"), optimize=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    pictures = [paint(LOGO, n) for n in sizes]
    pictures[-1].save(os.path.join(app, "oddsearch.ico"), sizes=[(n, n) for n in sizes], append_images=pictures[:-1])
    # A Mac leaves a margin around the tile.
    mac = Image.new("RGBA", (1024, 1024), (0, 0, 0, 0)); mac.alpha_composite(paint(LOGO, 824, over=4), (100, 100))
    mac.save(os.path.join(HERE, "oddsearch.icns"))
    write(os.path.join(HERE, "logo.svg"), f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><rect width="512" height="512" rx="116" fill="#087C8C"/><path fill="#fff" fill-rule="evenodd" d="{path(LOGO)}"/></svg>\n')
    (bx, by), w, h, left, top, k, letters = wordmark()
    for tone, ink in (("dark", "#fff"), ("light", "#1a1a1a")):
        write(os.path.join(HERE, f"wordmark-on-{tone}.svg"), f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{bx:.0f} {by:.0f} {w:.0f} {h:.0f}" fill="{ink}"><g transform="translate({left:.1f} {top:.1f}) scale({k})"><path fill-rule="evenodd" d="{path(LOGO)}"/></g><path fill-rule="evenodd" d="{letters}"/></svg>\n')
    x0, y0, x1, y1 = LOGO.bounds
    write(os.path.join(HERE, "Logo.data.ts"), f'// Made by assets/logo/draw.py.\n/** The logo\'s shape, around 256, 256. */\nexport const LOGO = "{path(LOGO)}";\nexport const LOGO_BOX = "{x0 - 4:.0f} {y0 - 4:.0f} {x1 - x0 + 8:.0f} {y1 - y0 + 8:.0f}";\n/** The letters after the logo, which is the O. */\nexport const NAME = "{letters}";\nexport const NAME_BOX = "{bx:.0f} {by:.0f} {w:.0f} {h:.0f}";\nexport const NAME_LOGO = "translate({left:.1f} {top:.1f}) scale({k})";\n')
    # To look at: the name beside OddSnap's.
    sheet = Image.new("RGB", (1500, 640), (243, 243, 243)); on = ImageDraw.Draw(sheet)
    def put(shapes, dx, dy, z):
        for shape in shapes:
            for part in getattr(shape, "geoms", [shape]):
                on.polygon([(dx + x * z, dy + y * z) for x, y in part.exterior.coords], fill=(20, 20, 20))
                for hole in part.interiors: on.polygon([(dx + x * z, dy + y * z) for x, y in hole.coords], fill=(243, 243, 243))
    put([affinity.translate(affinity.scale(LOGO, k, k, origin=(0, 0)), left, top)] + name(), 120, 250, 0.6)
    text = open(os.path.join(ROOT, "external/odd-snap/site/src/components/Logo.tsx"), encoding="utf8").read()
    r = curves(re.search(r'NAME = "([^"]+)"', text).group(1))
    put([affinity.translate(affinity.scale(oddsnap(), 0.896, 0.896, origin=(0, 0)), -155.5, -380.9), Polygon(r[0], [r[1]]), Polygon(r[2], [r[3]]), Polygon(r[4]), Polygon(r[5]), Polygon(r[6], [r[7]]), Polygon(r[8], [r[9]])], 120, 540, 0.6)
    sheet.save(os.path.join(HERE, "compare-name.png"))

if __name__ == "__main__":
    compare() if sys.argv[1:] == ["compare"] else export()
