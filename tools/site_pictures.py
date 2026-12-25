"""Puts pictures of the app's windows in front of the color of OddExplorer, for the website and the README.

    python tools/site_pictures.py <folder with pictures> <folder for the result>

The windows are drawn by the tests, with ODDEXPLORER_TEST_PICTURES=<folder>, ODDEXPLORER_TEST_GLASS=1 and
ODDEXPLORER_TEST_SCALE=2. With glass the sidebar of the Mac is a hole in the picture, and what macOS does there is done
here: what is behind the window, blurred, with a little of the color of a sidebar on it. Needs Pillow.
"""
import os
import sys

from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
SOLID, LIGHT = (6, 122, 148), (24, 129, 156)
TITLES = {"RenameMany": "Rename", "SpaceDuplicates": "Duplicates"}
S = 2  # everything is drawn twice as large and made smaller at the end


def logo(size, color):
    """The burst without its tile: what is white in the picture of the logo."""
    red = Image.open(os.path.join(HERE, "..", "assets", "logo", "oddexplorer-square.png")).convert("RGBA")
    red = Image.alpha_composite(Image.new("RGBA", red.size, SOLID + (255,)), red).getchannel("R").resize((size, size), Image.LANCZOS)
    mask = red.point(lambda r: max(0, min(255, (r - 130) * 8 + 128)))  # large, and still with a sharp edge
    picture = Image.new("RGBA", (size, size), color + (0,))
    picture.putalpha(mask)
    return picture


def ground(width, height):
    """The color of OddExplorer with one very large logo on it, a shade lighter."""
    picture = Image.new("RGBA", (width * S, height * S), SOLID + (255,))
    size = int(max(width, height) * S * 1.5)
    burst = logo(size, LIGHT)
    picture.alpha_composite(burst.crop(((size - width * S) // 2, (size - height * S) // 2, (size + width * S) // 2, (size + height * S) // 2)))
    return picture


def rounded(size, radius):
    big = Image.new("L", (size[0] * 2, size[1] * 2))
    ImageDraw.Draw(big).rounded_rectangle((0, 0, big.width - 1, big.height - 1), radius * 2, fill=255)
    return big.resize(size, Image.LANCZOS)


def with_title(window, title):
    """The title bar that macOS draws over a window without a sidebar."""
    u = 2
    whole = Image.new("RGBA", (window.width, window.height + 32 * u), (32, 32, 33, 255))
    whole.paste(window, (0, 32 * u), window)
    for font in ("/System/Library/Fonts/SFNS.ttf", "Inter-SemiBold.ttf", "segoeuib.ttf", "DejaVuSans-Bold.ttf"):
        try:
            letters = ImageFont.truetype(font, 13 * u)
            break
        except OSError:
            continue
    ImageDraw.Draw(whole).text((whole.width / 2, 16 * u), title, (255, 255, 255, 217), letters, anchor="mm")
    return whole


def put(picture, window, x, y, width, system, buttons=26):
    """The window at a place, so wide, all in pixels of the finished picture. Returns how high it is."""
    points = window.width / 2  # the windows were drawn at 200 %
    k = width / points  # pixels of the finished picture in one pixel of the app
    window = window.resize((round(width * S), round(window.height * width * S / window.width)), Image.LANCZOS)
    radius = {"mac": 16, "linux": 12, "windows": 8}[system]
    mask = rounded(window.size, radius * k * S)
    left, top = round(x * S), round(y * S)
    # The shadow: far and soft, and a thin one at the edge.
    for far, soft, dark in ((22, 34, 120), (2, 5, 90)):
        shadow = Image.new("L", picture.size)
        shadow.paste(mask.point(lambda a: a * dark // 255), (left, top + int(far * S)))
        picture.paste((0, 14, 20, 255), (0, 0), shadow.filter(ImageFilter.GaussianBlur(soft * S)))
    if system == "mac":
        # What macOS puts behind the glass of a sidebar.
        area = (max(0, left), max(0, top), min(picture.width, left + window.width), min(picture.height, top + window.height))
        behind = Image.new("RGBA", window.size, SOLID + (255,))
        behind.paste(picture_without_shadow(picture).crop(area), (area[0] - left, area[1] - top))
        behind = behind.filter(ImageFilter.GaussianBlur(40 * S))
        glass = Image.blend(behind, Image.new("RGBA", window.size, (38, 39, 42, 255)), 0.66)
        glass.alpha_composite(window)
        window = glass
    pen = ImageDraw.Draw(window)
    u = k * S
    if system == "mac" and buttons:
        for n, color in enumerate(((255, 95, 87), (254, 188, 46), (40, 200, 64))):
            cx, cy = ((26 if buttons == 26 else 20) + n * 20) * u, buttons * u
            dot(window, cx, cy, 6 * u, color)
    elif system == "linux":
        for n in range(3):
            cx, cy = window.width - (24 + (2 - n) * 36) * u, 23 * u
            dot(window, cx, cy, 12 * u, (58, 58, 64))
            line, r = max(1, round(1.4 * u)), 4 * u
            if n == 0:
                pen.line((cx - r, cy + r * .8, cx + r, cy + r * .8), (255, 255, 255), line)
            elif n == 1:
                pen.rectangle((cx - r, cy - r, cx + r, cy + r), outline=(255, 255, 255), width=line)
            else:
                pen.line((cx - r, cy - r, cx + r, cy + r), (255, 255, 255), line)
                pen.line((cx - r, cy + r, cx + r, cy - r), (255, 255, 255), line)
    picture.paste(window, (left, top), mask)
    # A thin light line around it, as dark windows have on every system.
    edge = Image.new("RGBA", window.size)
    ImageDraw.Draw(edge).rounded_rectangle((0, 0, window.width - 1, window.height - 1), radius * u, outline=(255, 255, 255, 52), width=S)
    picture.alpha_composite(edge, (max(0, left), max(0, top)), (max(0, -left), max(0, -top)))
    return window.height / S


CLEAN = {}


def picture_without_shadow(picture):
    size = (picture.width // S, picture.height // S)
    if size not in CLEAN:
        CLEAN[size] = ground(*size)
    return CLEAN[size]


def dot(picture, x, y, r, color):
    size = int(r * 8)
    big = Image.new("L", (size, size))
    ImageDraw.Draw(big).ellipse((0, 0, size - 1, size - 1), fill=255)
    small = big.resize((round(r * 2), round(r * 2)), Image.LANCZOS)
    picture.paste(color + (255,), (round(x - r), round(y - r)), small)


def pointer(picture, x, y, height=46):
    """The big black pointer with a white edge."""
    shape = [(0, 0), (0, 17), (4, 13.4), (6.6, 19.4), (9.4, 18.2), (6.9, 12.3), (12.2, 12.1)]
    k = height * S / 19.4
    points = [(x * S + a * k, y * S + b * k) for a, b in shape]
    shadow = Image.new("L", picture.size)
    ImageDraw.Draw(shadow).polygon([(a, b + 4 * S) for a, b in points], fill=110)
    picture.paste((0, 0, 0, 255), (0, 0), shadow.filter(ImageFilter.GaussianBlur(4 * S)))
    pen = ImageDraw.Draw(picture)
    pen.line(points + points[:2], (255, 255, 255), round(k * 2.4), joint="curve")
    pen.polygon(points, (0, 0, 0))


def save(picture, folder, name):
    os.makedirs(folder, exist_ok=True)
    small = picture.convert("RGB").resize((picture.width // S, picture.height // S), Image.LANCZOS)
    small.save(os.path.join(folder, name + ".webp"), quality=88, method=6)


def main():
    source, target = sys.argv[1], sys.argv[2]

    def window(look, name):
        return Image.open(os.path.join(source, f"{look}-dark-{name}.png")).convert("RGBA")

    def has(look, name):
        return os.path.exists(os.path.join(source, f"{look}-dark-{name}.png"))

    # name: the window, where it is, how wide it is, and where the pointer is
    for name, (room, x, y, width, at) in {
        "folders": ("ExplorerGrid", 60, 56, 1080, None),
        "two-sides": ("ExplorerFull", 60, 56, 1080, None),
        "columns": ("ExplorerColumns", 60, 56, 1080, None),
        "copying": ("ExplorerJobs", -120, 56, 1240, None),
        "search": ("Search", 110, 110, 980, None),
        "preview": ("QuickPicture", 200, 90, 800, None),
        "rename": ("RenameMany", 150, 90, 900, None),
        "duplicates": ("SpaceDuplicates", 130, 90, 940, None),
        "settings": ("Settings", 100, 60, 1000, None),
    }.items():
        if not has("mac", room):
            continue
        picture = ground(1200, 800)
        put(picture, with_title(window("mac", room), TITLES[room]) if room in TITLES else window("mac", room), x, y, width, "mac", buttons=None if room in ("Search", "QuickPicture") else 16 if room in TITLES else 26)
        if at:
            pointer(picture, *at)
        save(picture, target, name)
    if all(has(look, "Settings") for look in ("windows", "linux", "mac")):
        # The same places and sizes as in OddSnap's picture, which is 2400 wide.
        picture = ground(1600, 827)
        for look, x, y, width in (("windows", 70, 70, 1060), ("linux", 1270, 70, 1060), ("mac", 645, 291, 1109)):
            put(picture, window(look, "Settings"), x / 1.5, y / 1.5, width / 1.5, look)
        save(picture, target, "all-three")


if __name__ == "__main__":
    main()
