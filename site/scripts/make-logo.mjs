// node scripts/make-logo.mjs  Writes src/components/Logo.data.ts from assets/logo/logo.svg and wordmark.svg, which are made
// with the tools of OddSuite (see assets/logo/README.md). Run it after the logo has changed.
import { readFile, writeFile } from "node:fs/promises";

const read = (name) => readFile(new URL(`../../assets/logo/${name}`, import.meta.url), "utf8");
const [logo, wordmark] = await Promise.all([read("logo.svg"), read("wordmark.svg")]);
const burst = /<path fill="#fff"[^>]* d="([^"]+)"/.exec(logo)[1], inName = /<path class="burst"[^>]* d="([^"]+)"/.exec(wordmark)[1];
const [, move, letters] = /<path transform="translate\(([^)]+)\)" d="([^"]+)"/.exec(wordmark);

/** The longest straight line. It is the same one in both, so it says how large the logo is in the name, and where. */
function longest(path) {
  let at = [0, 0], start = at, best = { length: 0 };
  const line = (to) => { const length = Math.hypot(to[0] - at[0], to[1] - at[1]); if (length > best.length) best = { length, at, to }; at = to; };
  for (const [, letter, rest] of path.matchAll(/([MLAZ])([^MLAZ]*)/g)) {
    const numbers = rest.trim().split(/[\s,]+/).filter(Boolean).map(Number);
    if (letter === "M") start = at = numbers;
    else if (letter === "L") line(numbers);
    else if (letter === "A") at = numbers.slice(5);
    else line(start);
  }
  return best;
}
const small = longest(burst), large = longest(inName), scale = large.length / small.length;
const [x, y] = [0, 1].map((i) => large.at[i] - small.at[i] * scale);
const off = Math.hypot(...[0, 1].map((i) => small.to[i] * scale + [x, y][i] - large.to[i]));
if (off > 0.5) throw new Error("The logo in the wordmark is not the one in logo.svg.");

await writeFile(new URL("../src/components/Logo.data.ts", import.meta.url), `// Made by scripts/make-logo.mjs from assets/logo.
/** The logo's shape on its tile of 1024. Its middle is at 512, 526, and its hole is a folder. */
export const LOGO = "${burst}";
/** Tight around the shape, and a square around it. */
export const LOGO_BOX = "107 170 810 713";
export const LOGO_SQUARE = "107 121 810 810";

/** The name in Oddface: the logo is its O, and these are the letters after it. */
export const NAME_BOX = "${/viewBox="([^"]+)"/.exec(wordmark)[1]}";
export const NAME_LOGO = "translate(${x.toFixed(1)} ${y.toFixed(1)}) scale(${scale.toFixed(4)})";
export const NAME_LETTERS = "translate(${move})";
export const NAME = "${letters}";
`);
