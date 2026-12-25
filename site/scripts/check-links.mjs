// Checks the finished site in dist: every link, picture, style and script of its own is there and under the right base,
// every #part exists, and nothing says what it must not (a download before there is one, old names, long dashes).
import { readdir, readFile, stat } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { base, origin, released, site } from "../site.config.mjs";
import { readPosts } from "./blog.mjs";

const here = path.dirname(fileURLToPath(import.meta.url)), dist = path.resolve(here, "../dist");
const wrong = [];
const files = (await readdir(dist, { recursive: true, withFileTypes: true })).filter((item) => item.isFile()).map((item) => path.join(item.parentPath, item.name));
const pages = new Map();
for (const file of files) if (file.endsWith(".html")) pages.set(file, await readFile(file, "utf8"));

/** The file behind an address of this site, or nothing. */
async function fileOf(address) {
  let file = path.join(dist, decodeURIComponent(address.slice(base.length)));
  const found = await stat(file).catch(() => undefined);
  if (found?.isDirectory()) file = path.join(file, "index.html");
  return (await stat(file).catch(() => undefined))?.isFile() ? file : undefined;
}
let checked = 0;
async function check(address, from) {
  const where = path.relative(dist, from).replaceAll("\\", "/");
  const page = `${origin}${base}${where.replace(/index\.html$/, "")}`;
  const url = new URL(address, page);
  if (url.origin !== origin || !/^https?:/.test(url.protocol)) return;
  checked++;
  if (!url.pathname.startsWith(base)) return wrong.push(`${where}: ${address} is not under ${base}`);
  const file = await fileOf(url.pathname);
  if (!file) return wrong.push(`${where}: ${address} is not there`);
  if (file.endsWith("index.html") && !url.pathname.endsWith("/")) wrong.push(`${where}: ${address} needs a / at its end`);
  if (url.hash && url.hash.length > 1 && !pages.get(file)?.includes(`id="${url.hash.slice(1)}"`)) wrong.push(`${where}: ${address} points at a part that is not there`);
}

for (const [file, html] of pages) {
  for (const [, , address] of html.matchAll(/\s(href|src|srcset)="([^"]+)"/g)) await check(address, file);
  for (const [, address] of html.matchAll(/content="(https?:[^"]+)"/g)) await check(address, file);
}
for (const file of files) {
  const name = path.basename(file), text = /\.(html|css|js|txt|xml|webmanifest|svg)$/.test(name) ? await readFile(file, "utf8") : undefined;
  if (text === undefined) continue;
  if (name.endsWith(".css")) for (const [, address] of text.matchAll(/url\(["']?(?!data:)([^)"']+)/g)) await check(address, file);
  if (name === "sitemap.xml") for (const [, address] of text.matchAll(/<loc>([^<]+)/g)) await check(address, file);
  if (name === "llms.txt" || name === "robots.txt" || name === "feed.xml") for (const [address] of text.matchAll(new RegExp(`${site.replace(/[.]/g, "\\.")}[^\\s)<"]*`, "g"))) await check(address, file);
  if (name.endsWith(".webmanifest")) for (const { src } of JSON.parse(text).icons) await check(src, file);
  // Addresses that the script puts together itself: written out as base + path.
  if (name.endsWith(".js")) for (const [, address] of text.matchAll(new RegExp(`["\`](${base}assets/[\\w./-]+\\.\\w+)["\`]`, "g"))) await check(address, file);
  const at = path.relative(dist, file);
  if (/odd-?(search|find|morph|page|clip|gone|talk|grab)\b/i.test(text)) wrong.push(`${at} has an old name in it`);
  if (/\u2014/.test(text) && !name.endsWith(".js")) wrong.push(`${at} has a long dash`);
  if (!released && !name.endsWith(".js") && text.includes("releases/latest")) wrong.push(`${at} links to a release, but there is none yet`);
}
if (/\u2014/.test(await readFile(path.resolve(here, "../src/i18n/en.json"), "utf8"))) wrong.push("en.json has a long dash");
for (const { about } of await readPosts()) {
  if (about.description.length > 160) wrong.push(`${about.slug} has a description of ${about.description.length} characters`);
  if (!files.some((file) => path.basename(file) === `${about.picture}.webp`)) wrong.push(`${about.slug} has no picture ${about.picture}.webp`);
}

if (released) for (const [file, html] of pages) if (/not out yet|still being built/i.test(html)) wrong.push(`${path.relative(dist, file)} still says that it is not out`);

if (wrong.length) {
  console.error([...new Set(wrong)].join("\n"));
  process.exit(1);
}
console.log(`${pages.size} pages, ${checked} links and files of the site: all there.`);
