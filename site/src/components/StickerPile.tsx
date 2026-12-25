import { useEffect, useRef } from "react";
import { FolderBack, FolderFront } from "./Patterns";
import { Pile } from "./pile";
import { makeStickers } from "./stickers";
import { t } from "../i18n";

/** How much bigger a sticker is than the circle it rolls as, so they lie over each other. */
const OVERLAP = 1.3;

/** A folder at the bottom of the section around it, which opens once it is seen and lets stickers out. They can be grabbed, thrown and clicked, and the folder has more. */
export default function StickerPile() {
  const ref = useRef<HTMLCanvasElement>(null), folder = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const canvas = ref.current!, section = canvas.parentElement!, button = folder.current!, text = section.lastElementChild as HTMLElement, g = canvas.getContext("2d")!;
    const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
    const pile = new Pile();
    let art: CanvasImageSource[] = [], waiting = 0, r = 0, frame = 0, last = 0, quiet = 0, next = 0, seen = false, down = { x: 0, y: 0 };

    const draw = () => {
      const scale = canvas.width / pile.width;
      g.setTransform(1, 0, 0, 1, 0, 0);
      g.clearRect(0, 0, canvas.width, canvas.height);
      for (const body of pile.bodies) {
        const picture = art[body.art % art.length], half = body.r * OVERLAP;
        // It rolls, but only leans a little, so the logo can always be recognized.
        const lean = Math.sin(body.angle) * 0.18, turnX = Math.cos(lean) * scale, turnY = Math.sin(lean) * scale;
        g.setTransform(turnX, turnY, -turnY, turnX, body.x * scale, body.y * scale);
        g.drawImage(picture, -half, -half, half * 2, half * 2);
      }
    };

    const add = () => {
      // Out of the folder, but not so high that they are behind the title. When the folder is full they come from above, at
      // the sides, and where nothing moves too, but more in the middle. Never into one that is still there, because it would be shot away.
      const up = !still && Math.random() > 0.02, side = Math.random() - 0.5;
      const x = pile.width * 0.5 + (up ? Math.sign(side) * button.offsetWidth * 0.2 : still ? pile.width * (Math.random() + Math.random() + Math.random() - 1.5) * 0.5 : Math.sign(side) * pile.width * (0.32 + Math.random() * 0.14));
      const y = up ? pile.height - button.offsetHeight * 0.75 : -r * 2;
      if (pile.bodies.some((body) => Math.hypot(body.x - x, body.y - y) < r * 2.4)) return;
      waiting--;
      pile.drop(x, y, r * (0.86 + Math.random() * 0.3), next++);
      if (up) Object.assign(pile.bodies[pile.bodies.length - 1], { vx: Math.sign(side) * (0.25 + Math.random() * 0.75) * Math.min(1900, pile.width * 1.1), vy: -Math.sqrt(4800 * Math.max(60, y - text.offsetTop - text.offsetHeight - r)) * (0.85 + Math.random() * 0.15) });
    };

    const run = (now: number) => {
      const seconds = Math.min(0.032, (now - last) / 1000 || 0.016);
      last = now;
      if (waiting > 0) for (let n = Math.ceil(pile.width / 500); n > 0 && waiting > 0; n--) add();
      const speed = pile.step(seconds);
      draw();
      quiet = speed < 14 && !waiting && !pile.held ? quiet + 1 : 0;
      frame = seen && quiet < 30 ? requestAnimationFrame(run) : 0;
    };
    const wake = () => {
      quiet = 0;
      if (!frame && seen) {
        last = 0;
        frame = requestAnimationFrame(run);
      }
    };

    const fit = () => {
      const { width, height } = section.getBoundingClientRect();
      if (width === pile.width && height === pile.height) return;
      const first = !pile.width, sharp = Math.min(devicePixelRatio, 2);
      const lower = height - pile.height;
      Object.assign(pile, { width, height });
      canvas.width = Math.round(width * sharp);
      canvas.height = Math.round(height * sharp);
      if (first) {
        r = width < 700 ? 25 : 38;
        art = makeStickers(Math.round(r * 1.2 * OVERLAP * 2 * sharp));
        waiting = Math.min(130, Math.round((width * (width < 700 ? 150 : 215)) / (4 * r * r)));
        if (still) {
          while (waiting) {
            add();
            for (let n = 0; n < 3; n++) pile.step(0.016);
          }
          for (let n = 0; n < 240; n++) pile.step(0.016);
        }
      } else for (const body of pile.bodies) body.y += lower;
      draw();
      wake();
    };

    const point = (e: PointerEvent) => {
      const box = canvas.getBoundingClientRect();
      return { x: e.clientX - box.left, y: e.clientY - box.top };
    };
    const press = (e: PointerEvent) => {
      if (e.button) return;
      pile.hand = down = point(e);
      // A finger scrolls the page, so it taps stickers but does not carry them.
      if (e.pointerType !== "touch") {
        pile.held = pile.at(down.x, down.y);
        if (pile.held) {
          e.preventDefault();
          canvas.setPointerCapture(e.pointerId);
        }
      }
      wake();
    };
    const move = (e: PointerEvent) => {
      const at = point(e);
      if (pile.held) pile.hand = { x: Math.max(r, Math.min(pile.width - r, at.x)), y: Math.min(pile.height - r, at.y) };
      canvas.style.cursor = pile.held ? "grabbing" : pile.at(at.x, at.y) ? "grab" : "";
    };
    const release = (e: PointerEvent) => {
      const at = point(e);
      pile.held = null;
      canvas.style.cursor = "";
      if (e.type === "pointerup" && Math.hypot(at.x - down.x, at.y - down.y) < 6 && pile.at(at.x, at.y)) pile.burst(at.x, at.y + r, r * 7);
      wake();
    };

    const more = () => {
      waiting = Math.min(14, 190 - pile.bodies.length);
      if (still) for (let n = 0; n < 400; n++) {
        if (waiting > 0) add();
        pile.step(0.016);
      }
      draw();
      wake();
    };

    const watcher = new IntersectionObserver(([entry]) => {
      seen = entry.isIntersecting;
      section.classList.toggle("seen", seen || section.classList.contains("seen"));
      if (seen) fit();
      wake();
    }, { threshold: 0.35 });
    const sizes = new ResizeObserver(() => pile.width && fit());
    watcher.observe(section);
    sizes.observe(section);
    canvas.addEventListener("pointerdown", press);
    canvas.addEventListener("pointermove", move);
    canvas.addEventListener("pointerup", release);
    canvas.addEventListener("pointercancel", release);
    button.addEventListener("click", more);
    return () => {
      cancelAnimationFrame(frame);
      watcher.disconnect();
      sizes.disconnect();
      button.removeEventListener("click", more);
    };
  }, []);

  return (
    <>
      <FolderBack />
      <canvas ref={ref} className="pile" aria-hidden="true" />
      <button ref={folder} type="button" className="big-folder" aria-label={t("last.more")} title={t("last.more")}><FolderFront /></button>
    </>
  );
}
