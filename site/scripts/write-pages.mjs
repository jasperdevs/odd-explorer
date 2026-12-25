// Runs after the build. Gives every page its own address, like downloads/, with its own title and description, so links
// and search results open there. Also writes the text of the page into it, because search engines and AI assistants
// often do not run the script that draws the page, and 404.html, llms.txt, robots.txt, sitemap.xml and the blog's feed.
// With more languages (src/i18n/languages.json), each gets its pages too, like de/downloads/.
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { base, discord, facts as shownFacts, files, newest, oddSnap, oddSuite, released, repo, site, speed } from "../site.config.mjs";
import { dateText, questionsIn, readPosts } from "./blog.mjs";

const here = path.dirname(fileURLToPath(import.meta.url));
const dist = path.resolve(here, "../dist"), i18nDir = path.resolve(here, "../src/i18n");
const rightToLeft = ["ar", "he"];

const readJson = async (file) => JSON.parse(await readFile(path.join(i18nDir, file), "utf8"));
const en = await readJson("en.json"), languages = await readJson("languages.json"), strings = { en };
for (const { code } of languages) if (code !== "en") strings[code] = await readJson(`locales/${code}.json`);

const { apps, rows, home, windows, others, about: described } = await readJson("../data/comparison.json");
const commands = await readJson("../data/commands.json");
const posts = await readPosts();
const escape = (text) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");
const attribute = (text) => escape(text).replace(/"/g, "&quot;");
const paragraphs = (texts) => texts.map((text) => `<p>${escape(text.replace(/[[\]]/g, ""))}</p>`).join("");

/** What the home page says, in the order it says it. */
function contents(s) {
  const pairs = (start, first, second) => Object.keys(en).filter((key) => key.startsWith(start) && key.endsWith(first)).map((key) => [s[key], s[key.slice(0, -first.length) + second]]);
  const plain = (list) => list.map((texts) => texts.map((text) => text.replace(/[[\]]/g, "")));
  const facts = shownFacts.map((name) => [s[`fact.${name}.t`], name === "fast" ? speed[0].fact : s[`fact.${name}.d`]]);
  return { features: pairs("f.", ".t", ".d"), facts: plain(facts), questions: plain(pairs("q.", ".q", ".a")) };
}
const compared = (s, shown) => [["", ...shown.map((app) => apps[app])], ...rows.map(([feature, ...cells]) => [s[feature], ...shown.map((app) => cells[app]).map(([mark, note]) => [mark && s[`c.${mark}`], note && (s[note] ?? note)].filter(Boolean).join(": "))])];
const table = (lines) => `<table>${lines.map((cells, i) => `<tr>${cells.map((cell) => `<${i ? "td" : "th"}>${escape(cell)}</${i ? "td" : "th"}>`).join("")}</tr>`).join("")}</table>`;
const note = (s) => paragraphs([`${s["home.compareNote"]}${released ? "" : ` ${s["home.compareSoon"]}`}`]);

function homeText(s) {
  const { features, facts, questions } = contents(s);
  const list = (items) => `<dl>${items.map(([a, b]) => `<dt>${escape(a)}</dt><dd>${escape(b)}</dd>`).join("")}</dl>`;
  return `<h1>OddExplorer: ${escape(s["home.tagline"])}</h1><p>${escape(s["home.desc"])} ${escape(s[speed.length ? "home.wordsFast" : "home.words"])}</p>`
    + `<p><a href="${base}downloads/">${escape(s["nav.downloads"])}</a> <a href="${repo}">GitHub</a> <a href="${discord}">Discord</a></p>${released ? "" : paragraphs([s["home.works"]])}`
    + `<h2>${escape(s["home.everything"])}</h2>${released ? "" : paragraphs([s["home.planned"]])}${list(features)}<h2>${escape(s["home.good"])}</h2>${list(facts)}`
    + `<h2>${escape(s["term.t"])}</h2>${paragraphs([`${s["term.d"]}${released ? "" : ` ${s["term.soon"]}`}`])}<dl>${commands.map(({ what, line }) => `<dt>${escape(what)}</dt><dd><code>${escape(line)}</code></dd>`).join("")}</dl>`
    + `<h2>${escape(s["home.compare"])}</h2>${table(compared(s, home))}${note(s)}<h2>${escape(s["home.questions"])}</h2>${list(questions)}`;
}

/** Every page: its address, and what it says in a language. */
const pages = [
  { path: "", title: (s) => s["meta.title"], about: (s) => s["meta.desc"], text: homeText },
  {
    path: "downloads/", title: (s) => `${s["nav.downloads"]} - OddExplorer`, about: (s) => s[released ? "dl.intro" : "dl.introSoon"],
    text: (s) => `<h1>${escape(s["nav.downloads"])}</h1>${paragraphs([...(released ? [s["dl.intro"]] : [s["dl.introSoon"], s["dl.soon.1"], s["dl.soon.2"]]), s["dl.windows"], s["dl.mac"], s["dl.linux"]])}`
      + `<ul>${files.map((name) => `<li>${released ? `<a href="${newest}${name}">${name}</a>` : name}</li>`).join("")}</ul>`
      + `<h2>${escape(s["dl.warn.t"])}</h2>${paragraphs(["1", "2", "windows", "mac", "linux"].map((key) => s[`dl.warn.${key}`]))}<h2>${escape(s["dl.check.t"])}</h2>${paragraphs(["1", "2", "3"].map((key) => s[`dl.check.${key}`]))}`,
  },
  {
    path: "compare/", title: (s) => `${s["nav.compare"]} - OddExplorer`, about: (s) => s["cp.intro"],
    text: (s) => `<h1>${escape(s["nav.compare"])}</h1>${paragraphs([s["cp.intro"]])}<h2>${escape(s["cp.windows"])}</h2>${table(compared(s, windows))}<h2>${escape(s["cp.others"])}</h2>${table(compared(s, others))}${note(s)}`
      + described.map(({ id, app, sources }) => `<h2>${escape(apps[app])}</h2>${paragraphs([s[`cp.${id}.1`], s[`cp.${id}.2`]])}<p>${escape(s["cp.sources"])}: ${sources.map(([name, address]) => `<a href="${attribute(address)}">${escape(name)}</a>`).join(", ")}</p>`).join(""),
  },
  {
    path: "donate/", title: (s) => `${s["nav.donate"]} - OddExplorer`, about: (s) => s["dn.intro"],
    text: (s) => `<h1>${escape(s["nav.donate"])}</h1>${paragraphs([s["dn.intro"], s["dn.kofi.d"], s["dn.paypal.d"], s["dn.star.d"], s["dn.discord.d"]])}<p><a href="${repo}">GitHub</a> <a href="${discord}">Discord</a></p>`,
  },
  {
    path: "privacy/", title: (s) => `${s["foot.privacy"]} - OddExplorer`, about: (s) => s["pv.intro"],
    text: (s) => `<h1>${escape(s["foot.privacy"])}</h1>${paragraphs([s["pv.intro"]])}`
      + Object.keys(en).filter((key) => /^pv\.\w+\./.test(key)).map((key) => (key.endsWith(".t") ? `<h2>${escape(s[key])}</h2>` : paragraphs([s[key]]))).join(""),
  },
];

// English is at the base and not at en/ too, or search engines see the same page twice.
const address = (code, page) => `${site}${code === "en" ? "" : `${code.toLowerCase()}/`}${page}`;

/** What the app is, in a form that search engines read. */
function structured(code) {
  const s = strings[code], { features, questions } = contents(s);
  return [
    { "@type": "WebSite", "@id": `${site}#website`, name: "OddExplorer", url: site, inLanguage: languages.map((language) => language.code) },
    {
      "@type": "SoftwareApplication", "@id": `${site}#app`, name: "OddExplorer", url: address(code, ""), inLanguage: code, description: s["meta.desc"],
      applicationCategory: "UtilitiesApplication", operatingSystem: "Windows 10, Windows 11, macOS 13, Linux", ...(released ? { downloadUrl: `${site}downloads/` } : {}),
      license: "https://www.gnu.org/licenses/gpl-3.0.html", isAccessibleForFree: true, offers: { "@type": "Offer", price: "0", priceCurrency: "USD", ...(released ? {} : { availability: "https://schema.org/PreOrder" }) },
      image: `${site}assets/site/icon-512.png`, featureList: features.map(([name]) => name), sameAs: [repo], author: { "@type": "Person", name: "jasperdevs", url: "https://github.com/jasperdevs" },
    },
    { "@type": "FAQPage", "@id": `${address(code, "")}#questions`, inLanguage: code, mainEntity: questions.map(([name, text]) => ({ "@type": "Question", name, acceptedAnswer: { "@type": "Answer", text } })) },
  ];
}
const graph = (items) => `  <script type="application/ld+json">${JSON.stringify({ "@context": "https://schema.org", "@graph": items }).replace(/</g, "\\u003c")}</script>\n  </head>`;

const html = (await readFile(path.join(dist, "index.html"), "utf8")).replace(/\r\n/g, "\n");
const swap = (text, from, to) => {
  if (!text.includes(from)) throw new Error(`The page has no ${from}`);
  return text.replaceAll(from, () => to);
};
const root = '<div id="root"></div>', canonical = `<link rel="canonical" href="${site}" />`, openGraphUrl = `<meta property="og:url" content="${site}" />`;

// The files of the font and of the language are asked for right away, not after the script has found out it needs them.
const built = await readdir(path.join(dist, "assets"));
const fonts = [/^onest-latin-wght-normal-.*\.woff2$/, /^Oddface-Regular-.*\.woff2$/].map((name) => built.find((file) => name.test(file)));
if (fonts.includes(undefined)) throw new Error("The site has no Onest or no Oddface.");
const systemFont = /const systemFont = \[([^\]]*)\]/.exec(await readFile(path.join(i18nDir, "index.ts"), "utf8"))[1];
function early(code) {
  const words = built.find((name) => name.startsWith(`${code}-`) && /^-[\w-]{8}\.js$/.test(name.slice(code.length)));
  if (code !== "en" && !words) throw new Error(`The site has no file for ${code}`);
  return [
    ...(systemFont.includes(`"${code}"`) ? [] : fonts.map((font) => `<link rel="preload" href="${base}assets/${font}" as="font" type="font/woff2" crossorigin />`)),
    words && code !== "en" ? `<link rel="modulepreload" crossorigin href="${base}assets/${words}" />` : "",
  ].filter(Boolean);
}

/** A page with its own title, description and links in its head. */
function head(page, title, about, links, items) {
  let out = swap(html, canonical, [`<link rel="canonical" href="${page}" />`, ...links].join("\n    "));
  out = swap(out, openGraphUrl, `<meta property="og:url" content="${page}" />`);
  out = swap(out, en["meta.title"], attribute(title));
  out = swap(out, en["meta.desc"], attribute(about));
  return items ? swap(out, "</head>", graph(items)) : out;
}

function write(code, { path: page, title, about, text }) {
  const s = strings[code];
  const alternates = languages.length < 2 ? [] : [
    `<link rel="alternate" hreflang="x-default" href="${address("en", page)}" />`,
    ...languages.map((language) => `<link rel="alternate" hreflang="${language.code}" href="${address(language.code, page)}" />`),
  ];
  const out = head(address(code, page), title(s), about(s), [...alternates, ...early(code)], page ? undefined : structured(code));
  return swap(swap(out, '<html lang="en"', `<html lang="${code}"${rightToLeft.includes(code) ? ' dir="rtl"' : ""}`), root, `${root}\n    <noscript>${text(s)}</noscript>`);
}

const save = async (folder, text) => {
  await mkdir(path.join(dist, folder), { recursive: true });
  await writeFile(path.join(dist, folder, "index.html"), text);
};
for (const page of pages) for (const { code } of languages) await save(`${code === "en" ? "" : `${code.toLowerCase()}/`}${page.path}`, write(code, page));

// The blog is only in English. Its text is in the page itself, where it can be read before the script has drawn the rest.
const blogAbout = "Guides about files: finding them, naming them, and copying them safely, on Windows, Mac, and Linux.";
const card = ({ about }) => `<article class="post-card"><img src="${base}assets/site/${about.picture}.webp" alt="" width="1200" height="800" loading="lazy" /><div><p class="kind">${about.group}</p><h2><a href="${base}blog/${about.slug}/">${escape(about.title)}</a></h2><p>${escape(about.description)}</p><p class="when">${dateText(about.updated)}</p></div></article>`;
const writeEnglish = (page, title, about, items, body) => swap(
  head(site + page, title, about, [`<link rel="alternate" type="application/rss+xml" title="OddExplorer" href="${site}blog/feed.xml" />`, ...early("en")], items),
  root, `<div id="root"><header class="nav"><div class="wrap"><a class="brand" href="${base}">OddExplorer</a></div></header><main>${body}</main></div>`);
const crumbs = (...parts) => ({ "@type": "BreadcrumbList", itemListElement: parts.map(([name, page], i) => ({ "@type": "ListItem", position: i + 1, name, item: `${site}${page}` })) });
const publisher = { "@type": "Organization", name: "OddExplorer", url: site, logo: `${site}assets/site/icon-512.png` };
await save("blog", writeEnglish("blog/", "Blog - OddExplorer", blogAbout,
  [{ "@type": "Blog", name: "OddExplorer blog", url: `${site}blog/`, description: blogAbout, publisher, blogPost: posts.map(({ about }) => ({ "@type": "BlogPosting", headline: about.title, url: `${site}blog/${about.slug}/`, datePublished: about.date })) }, crumbs(["OddExplorer", ""], ["Blog", "blog/"])],
  `<div class="wrap blog"><header class="blog-header"><h1>Blog</h1><p>${blogAbout}</p></header><div class="posts">${posts.map(card).join("")}</div></div>`));
for (const { about, html: text } of posts) {
  const page = `blog/${about.slug}/`, asked = questionsIn(text);
  await save(`blog/${about.slug}`, writeEnglish(page, `${about.title} - OddExplorer`, about.description, [
    { "@type": "BlogPosting", headline: about.title, description: about.description, url: `${site}${page}`, mainEntityOfPage: `${site}${page}`, datePublished: about.date, dateModified: about.updated, inLanguage: "en", image: `${site}assets/site/${about.picture}.webp`, author: publisher, publisher },
    crumbs(["OddExplorer", ""], ["Blog", "blog/"], [about.title, page]),
    ...(asked.length ? [{ "@type": "FAQPage", mainEntity: asked.map(([name, answer]) => ({ "@type": "Question", name, acceptedAnswer: { "@type": "Answer", text: answer } })) }] : []),
  ], `<article class="wrap post"><header class="post-header"><p class="kind"><a href="${base}blog/">Blog</a> / ${about.group}</p><h1>${escape(about.title)}</h1><p class="intro">${escape(about.description)}</p><p class="by">OddExplorer<span>${dateText(about.updated)}</span><span>${about.minutes} min read</span></p></header><div class="post-text">${text}</div></article>`));
}
await writeFile(path.join(dist, "blog/feed.xml"), `<?xml version="1.0" encoding="UTF-8"?>
<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom"><channel>
<title>OddExplorer blog</title><link>${site}blog/</link><description>${blogAbout}</description><language>en</language>
<atom:link href="${site}blog/feed.xml" rel="self" type="application/rss+xml" />
${posts.map(({ about }) => `<item><title>${escape(about.title)}</title><link>${site}blog/${about.slug}/</link><guid>${site}blog/${about.slug}/</guid><pubDate>${new Date(`${about.date}T12:00:00Z`).toUTCString()}</pubDate><description>${escape(about.description)}</description></item>`).join("\n")}
</channel></rss>
`);

// An address that does not exist: the site itself says so, and search engines leave it out.
const lost = swap(swap(html, canonical, '<meta name="robots" content="noindex" />'), en["meta.title"], "404 - OddExplorer");
await writeFile(path.join(dist, "404.html"), swap(lost, root, `${root}\n    <noscript><p>${escape(en["nf.text"])} <a href="${base}">${escape(en["nf.back"])}</a></p></noscript>`));

const { features, facts, questions } = contents(en);
const items = (list) => list.map(([a, b]) => `- **${a}**: ${b}`).join("\n");
const lines = compared(en, apps.map((_, app) => app)).map((cells) => `| ${cells.join(" | ")} |`);
await writeFile(path.join(dist, "llms.txt"), `# OddExplorer

> OddExplorer is a free, open-source file explorer for Windows 10 and 11, macOS, and Linux. ${en["home.desc"]}${released ? "" : `\n\n${en["home.planned"]} There is no download yet.`}

- [Website](${site})
- [Downloads](${site}downloads/)
- [Compared with other file managers](${site}compare/)
- [Privacy](${site}privacy/)
- [Blog](${site}blog/)
- [Source code, GPL-3.0](${repo})
- [Discord, one server for all apps of the family](${discord})
- [OddSuite, all apps of the family](${oddSuite})
- [OddSnap, the screenshot app from the same maker](${oddSnap})
${released ? `\nNewest version:\n\n${files.map((name) => `- [${name}](${newest}${name})`).join("\n")}\n` : ""}
## Features

${items(features)}

## Good to know

${items(facts)}

## In the terminal

${en["term.d"]}${released ? "" : ` ${en["term.soon"]}`}

${commands.map(({ what, line }) => `- ${what}: \`${line}\``).join("\n")}

## Compared with other file managers (December 2026)

${[lines[0], `|${" --- |".repeat(apps.length + 1)}`, ...lines.slice(1)].join("\n")}

## Guides

${posts.map(({ about }) => `- [${about.title}](${site}blog/${about.slug}/): ${about.description}`).join("\n")}

## Questions

${questions.map(([q, a]) => `### ${q}\n\n${a}`).join("\n\n")}
`);
await writeFile(path.join(dist, "robots.txt"), `User-agent: *\nAllow: /\n\nSitemap: ${site}sitemap.xml\n`);
await writeFile(path.join(dist, "sitemap.xml"), `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${pages.flatMap((page) => languages.map(({ code }) => address(code, page.path))).map((url) => `  <url><loc>${url}</loc></url>`).join("\n")}
  <url><loc>${site}blog/</loc></url>
${posts.map(({ about }) => `  <url><loc>${site}blog/${about.slug}/</loc><lastmod>${about.updated}</lastmod></url>`).join("\n")}
</urlset>
`);
