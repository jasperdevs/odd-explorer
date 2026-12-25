// node scripts/make-pictures.mjs  Draws the picture for links again, with a piece of the real app out of folders.webp. Needs
// a build in dist. Run it when folders.webp changed. The icons come from the tools of OddSuite, see assets/logo.
import { readdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { base } from "../site.config.mjs";
import { openBrowser, serve } from "./browser.mjs";

const here = path.dirname(fileURLToPath(import.meta.url)), out = path.resolve(here, "../public/assets/site");
const { LOGO, LOGO_BOX, NAME, NAME_BOX, NAME_LETTERS, NAME_LOGO } = await import("../src/components/Logo.data.ts");
const en = JSON.parse(await readFile(path.resolve(here, "../src/i18n/en.json"), "utf8"));
const built = await readdir(path.resolve(here, "../dist/assets")), style = built.find((name) => /^index-.*\.css$/.test(name));

/** The picture for links: the color of the app, its name, one sentence, and a piece of the app. */
const social = `<!doctype html><html lang="en" data-app="OddExplorer"><link rel="stylesheet" href="${base}assets/${style}"><style>
body { width: 1280px; height: 640px; background: var(--brand-solid); position: relative; overflow: hidden; color: #fff; }
.back { position: absolute; width: 620px; fill: var(--brand-light); rotate: 14deg; }
.name { position: absolute; left: 72px; top: 92px; width: 500px; height: auto; transform: none; }
h1 { position: absolute; left: 72px; top: 262px; width: 470px; font-size: 62px; line-height: 1.08; }
/* The window alone, without the ground it was taken on: 1080 x 669 at 60, 57 of a picture of 1200 x 800. */
.app { position: absolute; left: 610px; top: 78px; width: 1080px; height: 669px; overflow: hidden; border-radius: 14px; box-shadow: 0 30px 80px rgb(0 0 0 / 0.35); }
img { position: absolute; left: -60px; top: -57px; width: 1200px; max-width: none; }
</style><svg class="back" style="right:-200px;top:-200px" viewBox="${LOGO_BOX}"><path fill-rule="evenodd" d="${LOGO}"/></svg><svg class="back" style="left:-210px;bottom:-250px" viewBox="${LOGO_BOX}"><path fill-rule="evenodd" d="${LOGO}"/></svg>
<svg class="name" viewBox="${NAME_BOX}" fill="#fff"><g transform="${NAME_LOGO}"><path fill-rule="evenodd" d="${LOGO}"/></g><path transform="${NAME_LETTERS}" fill-rule="evenodd" d="${NAME}"/></svg><h1>${en["home.tagline"]}</h1><div class="app"><img src="${base}assets/site/folders.webp"></div>`;

const server = await serve({ "/social": social }), browser = await openBrowser();
try {
  const card = await browser.open({ width: 1280, height: 640 });
  await card.go(`${server.address}/social`, 500);
  await writeFile(path.join(out, "social.png"), await card.picture());
} finally {
  await browser.close();
  server.close();
}
console.log("Done. Build again, so that dist has them.");
