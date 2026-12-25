// node scripts/make-pictures.mjs  Draws the logo files, the icons, the social picture and the pictures of the blog again:
// from src/components/Logo.data.ts and the app as the site draws it. Needs a build in dist (it can lack the pictures).
import { readdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { base } from "../site.config.mjs";
import { openBrowser, serve } from "./browser.mjs";

const here = path.dirname(fileURLToPath(import.meta.url)), out = path.resolve(here, "../public/assets/site");
const { LOGO, LOGO_BOX, NAME, NAME_BOX, NAME_LOGO } = await import("../src/components/Logo.data.ts");
const tagline = JSON.parse(await readFile(path.resolve(here, "../src/i18n/en.json"), "utf8"))["home.tagline"];
const font = (await readdir(path.resolve(here, "../dist/assets"))).find((name) => /^onest-latin-wght-normal-.*\.woff2$/.test(name));
const save = (name, data) => writeFile(path.join(out, name), data);

const svg = (box, inside) => `<svg xmlns="http://www.w3.org/2000/svg" viewBox="${box}">${inside}</svg>`;
const mark = (color) => `<path fill="${color}" fill-rule="evenodd" d="${LOGO}"/>`;
const tile = (round) => svg("0 0 512 512", `<rect width="512" height="512" rx="${round}" fill="#0b2fb8"/>${mark("#fff")}`);
const outline = `<path fill="none" stroke="#3a63f0" stroke-width="7" d="${LOGO}"/>`;
await save("logo.svg", tile(116));
await save("burst.svg", svg("16 16 480 480", mark("#1b44d2")));
await save("ring.svg", svg("-4 16 520 480", outline));

const social = `<!doctype html><style>
@font-face { font-family: Onest; src: url(${base}assets/${font}); font-weight: 100 900; }
body { margin: 0; width: 1280px; height: 640px; background: #08228a; position: relative; overflow: hidden; font-family: Onest; color: #fff; }
.in { position: absolute; inset: 40px; border: 3px solid #fff; background: #0b2fb8; overflow: hidden; display: grid; place-content: center; justify-items: center; }
.in > .back { position: absolute; width: 620px; fill: #1b44d2; }
i { position: absolute; width: 18px; height: 18px; border-radius: 50%; background: #fff; }
.name { width: 860px; position: relative; overflow: visible; } p { position: relative; margin: 44px 0 0; font-size: 38px; font-weight: 550; }
</style><div class="in"><svg class="back" style="right:-190px;top:-170px" viewBox="${LOGO_BOX}"><path fill-rule="evenodd" d="${LOGO}"/></svg><svg class="back" style="left:-210px;bottom:-190px" viewBox="${LOGO_BOX}"><path fill-rule="evenodd" d="${LOGO}"/></svg>
<svg class="name" viewBox="${NAME_BOX}" fill="#fff"><g transform="${NAME_LOGO}"><path fill-rule="evenodd" d="${LOGO}"/></g><path fill-rule="evenodd" d="${NAME}"/></svg><p>${tagline}</p></div>
${[[33, 33], [1232, 33], [33, 592], [1232, 592]].map(([x, y]) => `<i style="left:${x}px;top:${y}px"></i>`).join("")}`;
const icon = (round) => `<!doctype html><style>body{margin:0;background:none}svg{display:block;width:100vw}</style>${tile(round)}`;

const server = await serve({ "/social": social, "/icon": icon(116), "/icon-full": icon(0) }), browser = await openBrowser();
try {
  const iconOf = async (size, page = "/icon") => {
    const tab = await browser.open({ width: size, height: size });
    await tab.tab("Emulation.setDefaultBackgroundColorOverride", { color: { r: 0, g: 0, b: 0, a: 0 } });
    await tab.go(server.address + page, 100);
    const data = await tab.picture({ clip: { x: 0, y: 0, width: size, height: size, scale: 1 } });
    await tab.close();
    return data;
  };
  await save("icon-192.png", await iconOf(192));
  await save("icon-512.png", await iconOf(512));
  await save("icon-180.png", await iconOf(180, "/icon-full")); // an iPhone rounds it itself

  const sizes = [16, 32, 48], images = [];
  for (const size of sizes) images.push(await iconOf(size));
  const header = Buffer.alloc(6 + 16 * sizes.length);
  header.writeUInt16LE(1, 2);
  header.writeUInt16LE(sizes.length, 4);
  let at = header.length;
  images.forEach((data, i) => {
    header.set([sizes[i], sizes[i], 0, 0, 1, 0, 32, 0], 6 + 16 * i);
    header.writeUInt32LE(data.length, 14 + 16 * i);
    header.writeUInt32LE(at, 18 + 16 * i);
    at += data.length;
  });
  await save("favicon.ico", Buffer.concat([header, ...images]));

  const card = await browser.open({ width: 1280, height: 640 });
  await card.go(`${server.address}/social`, 300);
  await save("social.png", await card.picture());

  // The scenes of the home page, where they stand still.
  const home = await browser.open({ width: 1300, height: 1000, scale: 2, still: true });
  await home.go(server.address + base);
  await home.run(`document.head.insertAdjacentHTML("beforeend", "<style>.nav,.playback{display:none!important}.feature-shown .picture{border-radius:0!important;width:900px}.picture::after{content:none!important}</style>")`);
  const features = { "blog-sizes": "sizes", "blog-rename": "rename", "blog-copy": "checked", "blog-quick": "quick" };
  const en = JSON.parse(await readFile(path.resolve(here, "../src/i18n/en.json"), "utf8"));
  const press = (name) => home.run(`[...document.querySelectorAll(".browser button")].find((item) => item.textContent === ${JSON.stringify(name)}).click()`);
  for (const [file, id] of Object.entries(features)) {
    await press(en[{ sizes: "g.tidy", rename: "g.tidy", checked: "g.copy", quick: "g.browse" }[id]]);
    await home.wait(150);
    await press(en[`f.${id}.t`]);
    await home.wait(400);
    const { x, y, width, height } = await home.run(`(() => { const box = document.querySelector(".feature-shown .picture").getBoundingClientRect(); return { x: box.x + scrollX, y: box.y + scrollY, width: box.width, height: box.height }; })()`);
    await save(`${file}.webp`, await home.picture({ format: "webp", quality: 88, captureBeyondViewport: true, clip: { x, y, width, height, scale: 1200 / width / 2 } }));
  }
} finally {
  await browser.close();
  server.close();
}
console.log("Done. Build again, so that dist has them.");
