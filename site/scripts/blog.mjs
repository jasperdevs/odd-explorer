// Reads the posts of the blog, which are Markdown files in src/blog. The site (through vite.config.ts) and the pages for
// search engines (write-pages.mjs) both get them from here.
import { readdir, readFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { Marked } from "marked";
import { base, released } from "../site.config.mjs";

export const blogDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../src/blog");
const escape = (text) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const plain = (html) => html.replace(/<[^>]+>/g, "").replace(/&amp;/g, "&").replace(/&lt;/g, "<").replace(/&gt;/g, ">").replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/\s+/g, " ").trim();
const idOf = (text) => plain(text).toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-|-$/g, "");

const marked = new Marked({
  extensions: [{
    // [[Win+Shift+S]] is keys to press, and BRACKET is the key with [ on it.
    name: "keys", level: "inline",
    start: (text) => text.indexOf("[["),
    tokenizer(text) {
      const found = /^\[\[([^\]]+)\]\]/.exec(text);
      if (found) return { type: "keys", raw: found[0], keys: found[1].split("+").map((key) => (key === "BRACKET" ? "[" : key)) };
    },
    renderer: ({ keys }) => `<span class="press">${keys.map((key) => `<kbd>${escape(key)}</kbd>`).join("+")}</span>`,
  }],
  renderer: {
    heading({ tokens, depth }) {
      const text = this.parser.parseInline(tokens);
      return `<h${depth} id="${idOf(text)}">${text}</h${depth}>\n`;
    },
    // ![What it shows](blog-rename) is one of the site's pictures.
    image: ({ href, text }) => `<picture><img src="${base}assets/site/${href}.webp" alt="${escape(text)}" width="1200" height="800" loading="lazy" decoding="async" /></picture>`,
    link({ href, tokens }) {
      const outside = /^https?:/.test(href) ? ' target="_blank" rel="noopener noreferrer"' : "";
      // /compare/ is a page of this site, wherever that is.
      return `<a href="${href.replace(/^\//, base)}"${outside}>${this.parser.parseInline(tokens)}</a>`;
    },
  },
  hooks: { postprocess: (html) => html.replace(/<table>/g, '<div class="wide"><table>').replace(/<\/table>/g, "</table></div>").replace(/<h2 id="sources">[\s\S]*$/, (part) => `<footer class="sources">${part}</footer>`) },
});

/** What is above the text: "title: ...", one on a line between two ---. "order" is for posts of the same day. */
export function readPost(slug, file) {
  const [, head, body] = /^---\n([\s\S]*?)\n---\n([\s\S]*)$/.exec(file.replace(/\r\n/g, "\n")) ?? [];
  if (!head) throw new Error(`${slug} has nothing above its text`);
  const { title, description, date, updated = date, order = "99", group, picture } = Object.fromEntries(head.split("\n").map((line) => [line.slice(0, line.indexOf(":")), line.slice(line.indexOf(":") + 1).trim()]));
  for (const [name, value] of Object.entries({ title, description, date, group, picture })) if (!value) throw new Error(`${slug} has no ${name}`);
  // The posts say that the app is not out yet, until it is.
  const html = marked.parse(released ? body.replaceAll("It is [not out yet](/downloads/).", "You can [get it here](/downloads/).") : body);
  const minutes = Math.max(1, Math.round(plain(html).split(" ").length / 220));
  return { about: { slug, title, description, date, updated, group, picture, minutes }, order: Number(order), html };
}

/** The questions with their answers under "Questions", for search engines. */
export function questionsIn(html) {
  const part = /<h2 id="questions">[\s\S]*?(?=<h2|$)/.exec(html)?.[0] ?? "";
  return [...part.matchAll(/<h3[^>]*>(.*?)<\/h3>([\s\S]*?)(?=<h3|$)/g)].map(([, question, answer]) => [plain(question), plain(answer)]);
}

/** Every post, the newest first. */
export async function readPosts() {
  const files = (await readdir(blogDir)).filter((name) => name.endsWith(".md")).sort();
  const posts = await Promise.all(files.map(async (name) => readPost(name.slice(0, -3), await readFile(path.join(blogDir, name), "utf8"))));
  return posts.sort((a, b) => b.about.date.localeCompare(a.about.date) || a.order - b.order || a.about.title.localeCompare(b.about.title));
}

export const dateText = (date) => new Date(`${date}T12:00:00Z`).toLocaleDateString("en-US", { year: "numeric", month: "long", day: "numeric", timeZone: "UTC" });
