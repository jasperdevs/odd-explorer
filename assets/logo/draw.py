"""Draws the logo: one white shape on the blue tile of the family. A folder with a thick rim, and rays out of the rim.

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
BLUE = (0x0B, 0x2F, 0xB8)

def ray(angle, base, tip, length, at=(256, 256), start=0):
    a = math.radians(angle); ux, uy = math.cos(a), math.sin(a); px, py = -uy, ux
    p = lambda along, side: (at[0] + ux * along + px * side, at[1] + uy * along + py * side)
    return Polygon([p(start, -base), p(length, -tip), p(length, tip), p(start, base)])

def rounded(shape, outer=17, inner=20):
    shape = shape.buffer(-outer, quad_segs=24).buffer(outer, quad_segs=24)
    return shape.buffer(inner, quad_segs=24).buffer(-inner, quad_segs=24)

def fit(shape, width=404):
    x0, y0, x1, y1 = shape.bounds
    k = width / max(x1 - x0, y1 - y0)
    shape = affinity.scale(shape, k, k, origin=(0, 0))
    x0, y0, x1, y1 = shape.bounds
    return affinity.translate(shape, 256 - (x0 + x1) / 2, 256 - (y0 + y1) / 2)

def rimmed(w, h, tab, height, rim=44, long=(74, 24, 96), side=(42, 24, 52), down=(44, 25, 52), up=None, first=True, slope=1.0, r=9, width=440, angle=42, inner=18):
    """A folder with a thick rim, and the rim has the rays: out of its corners, sides and bottom. The tab shows inside and outside."""
    x0, y0, x1, y1 = 256 - w / 2, 256 - h / 2, 256 + w / 2, 256 + h / 2
    hole = Polygon([(x0, y0 - height), (x0 + tab, y0 - height), (x0 + tab + height * slope, y0), (x1, y0), (x1, y1), (x0, y1)])
    parts = [hole.buffer(rim, join_style="mitre", mitre_limit=3)]
    corners = [((x1 + rim, y1 + rim), angle), ((x0 - rim, y1 + rim), 180 - angle), ((x1 + rim, y0 - rim), -angle)]
    if first: corners.append(((x0 - rim, y0 - height - rim), 180 + angle))
    for (x, y), a in corners:
        back = 74; q = math.radians(a)
        parts.append(ray(a, long[0], long[1], long[2] + back, (x - math.cos(q) * back, y - math.sin(q) * back)))
    if side: parts += [ray(a, side[0], side[1], w / 2 + rim + side[2]) for a in (0, 180)]
    if down: parts.append(ray(90, down[0], down[1], h / 2 + rim + down[2]))
    if up: parts.append(ray(-90, up[0], up[1], h / 2 + rim + up[2], (256 + up[3], 256)))
    hole = hole.buffer(-r, quad_segs=24).buffer(2 * r, quad_segs=24).buffer(-r, quad_segs=24)
    return fit(rounded(unary_union(parts), 17, inner).difference(hole), width)

LOGO = rimmed(190, 116, 74, 46, rim=42, first=False, long=(76, 24, 112), side=(42, 24, 60), down=(44, 25, 64), width=446)

def candidates():
    yield "the logo", LOGO
    yield "a square tab corner", rimmed(196, 118, 74, 44, first=False)
    yield "b no sides", rimmed(200, 124, 78, 46, side=None, long=(80, 26, 100))
    yield "c no sides, square tab", rimmed(200, 124, 78, 46, side=None, first=False, long=(80, 26, 100))
    yield "d ray up", rimmed(196, 118, 60, 44, up=(36, 22, 76, 62))
    yield "e longer rays", rimmed(178, 106, 66, 42, rim=42, long=(76, 23, 128), side=(42, 23, 70), down=(44, 24, 74))
    yield "f square tab, longer", rimmed(182, 110, 72, 46, rim=42, first=False, long=(76, 23, 118), side=(42, 23, 62), down=(44, 24, 66))

def oddsnap():
    text = open(os.path.join(ROOT, "external/odd-snap/site/src/components/Logo.tsx"), encoding="utf8").read()
    d = re.search(r'LOGO = "([^"]+)"', text).group(1)
    rings = [[tuple(map(float, p.split())) for p in re.split(r"[ML]", r) if p.strip()] for r in d.split("Z") if r.strip()]
    return Polygon(rings[0], rings[1:])

def paint(shape, size, tile=BLUE, ink=(255, 255, 255), over=8):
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
    items = [("OddSnap", oddsnap(), BLUE)] + [(n, s, BLUE) for n, s in candidates()]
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
    """OddExplorer: the two d's and the p are OddSnap's. The others are drawn to match."""
    text = open(os.path.join(ROOT, "external/odd-snap/site/src/components/Logo.tsx"), encoding="utf8").read()
    r = curves(re.search(r'NAME = "([^"]+)"', text).group(1))
    d1, d2, p_ = Polygon(r[0], [r[1]]), Polygon(r[2], [r[3]]), Polygon(r[8], [r[9]])
    big = soft([(4, -306), (186, -309), (189, -232), (86, -229), (87, -191), (172, -194), (174, -120), (87, -118), (88, -76), (193, -79), (196, -2), (7, 3)])
    x_ = soft([(0, -213), (86, -219), (110, -166), (137, -216), (222, -212), (160, -108), (226, 0), (138, 4), (111, -53), (83, 3), (-3, -1), (61, -109)])
    l_ = soft([(3, -314), (82, -321), (85, 0), (6, 3)])
    o_ = soft([(56, -217), (156, -215), (209, -163), (205, -50), (155, 1), (54, 2), (1, -52), (7, -164)], holes=[[(82, -143), (128, -142), (127, -74), (81, -75)]])
    r_ = soft([(2, -214), (74, -217), (80, -200), (128, -219), (176, -214), (173, -140), (88, -136), (91, 1), (7, 3)])
    e = soft([(56, -217), (150, -214), (200, -166), (199, -91), (82, -87), (83, -60), (188, -61), (190, -3), (56, 2), (2, -52), (8, -164)], holes=[[(80, -166), (128, -164), (127, -133), (80, -135)]])
    letters, x = [d1, d2], d2.bounds[2]
    for letter, gap in ((big, 24), (x_, 12), (p_, 16), (l_, 21), (o_, 20), (r_, 21), (e, 10), (r_, 21)):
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
    app = os.path.join(ROOT, "src/OddExplorer/Assets")
    os.makedirs(app, exist_ok=True)
    # Without the tile it uses all of the square, as icons next to the clock do.
    whole = fit(LOGO, 500)
    paint(whole, 256, None, (255, 255, 255)).save(os.path.join(app, "oddexplorer_on_dark.png"), optimize=True)
    paint(whole, 256, None, (0x1A, 0x1A, 0x1A)).save(os.path.join(app, "oddexplorer_on_light.png"), optimize=True)
    paint(LOGO, 512).save(os.path.join(app, "oddexplorer.png"), optimize=True)
    paint(LOGO, 1024, over=4).save(os.path.join(HERE, "oddexplorer-square.png"), optimize=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    pictures = [paint(LOGO, n) for n in sizes]
    pictures[-1].save(os.path.join(app, "oddexplorer.ico"), sizes=[(n, n) for n in sizes], append_images=pictures[:-1])
    # A Mac leaves a margin around the tile.
    mac = Image.new("RGBA", (1024, 1024), (0, 0, 0, 0)); mac.alpha_composite(paint(LOGO, 824, over=4), (100, 100))
    mac.save(os.path.join(HERE, "oddexplorer.icns"))
    write(os.path.join(HERE, "logo.svg"), f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"><rect width="512" height="512" rx="116" fill="#0B2FB8"/><path fill="#fff" fill-rule="evenodd" d="{path(LOGO)}"/></svg>\n')
    (bx, by), w, h, left, top, k, letters = wordmark()
    for tone, ink in (("dark", "#fff"), ("light", "#1a1a1a")):
        write(os.path.join(HERE, f"wordmark-on-{tone}.svg"), f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{bx:.0f} {by:.0f} {w:.0f} {h:.0f}" fill="{ink}"><g transform="translate({left:.1f} {top:.1f}) scale({k})"><path fill-rule="evenodd" d="{path(LOGO)}"/></g><path fill-rule="evenodd" d="{letters}"/></svg>\n')
    x0, y0, x1, y1 = LOGO.bounds
    write(os.path.join(HERE, "Logo.data.ts"), f'// Made by assets/logo/draw.py.\n/** The logo\'s shape, around 256, 256. */\nexport const LOGO = "{path(LOGO)}";\nexport const LOGO_BOX = "{x0 - 4:.0f} {y0 - 4:.0f} {x1 - x0 + 8:.0f} {y1 - y0 + 8:.0f}";\n/** The letters after the logo, which is the O. */\nexport const NAME = "{letters}";\nexport const NAME_BOX = "{bx:.0f} {by:.0f} {w:.0f} {h:.0f}";\nexport const NAME_LOGO = "translate({left:.1f} {top:.1f}) scale({k})";\n')
    # To look at: the name beside OddSnap's.
    sheet = Image.new("RGB", (1900, 640), (243, 243, 243)); on = ImageDraw.Draw(sheet)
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
