import { LOGO } from "./Logo";

const WHITE = "#fff";

function sticker(size: number, own: string, color: string, logo: string) {
  const canvas = document.createElement("canvas");
  canvas.width = canvas.height = size;
  const g = canvas.getContext("2d")!;
  const disc = (r: number, fill: string) => {
    g.beginPath();
    g.arc(size / 2, size / 2, size * r, 0, Math.PI * 2);
    g.fillStyle = fill;
    g.fill();
  };
  // White around it like a cut out sticker, and a thin line in the color of the app so two white ones stay apart.
  disc(0.5, own);
  disc(0.488, WHITE);
  disc(0.445, color);
  g.setTransform(size / 1114, 0, 0, size / 1114, size / 2, size / 2);
  g.translate(-512, -526);
  g.fillStyle = logo;
  g.fill(new Path2D(LOGO), "evenodd");
  return canvas;
}

/** The logo as a round sticker this many pixels wide, white on the color of the app twice as often as the other way around. */
export function makeStickers(size: number) {
  const own = getComputedStyle(document.documentElement).getPropertyValue("--brand-solid");
  const colored = sticker(size, own, own, WHITE);
  return [colored, sticker(size, own, WHITE, own), colored];
}
