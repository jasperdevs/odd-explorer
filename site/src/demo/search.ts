import { changed, files, type File, type Kind } from "./files";

/**
 * A small copy of how OddExplorer searches, for the made-up files: words in any order, typing mistakes, "phrases",
 * -without, wildcards and the filters that can be typed. The app itself does this in C#, in the engine.
 */
type When = "any" | "today" | "week" | "month" | "year" | "older";
type Big = "any" | "small" | "medium" | "large" | "huge";
export type Filters = { kind?: Kind; when: When; big: Big; inside?: boolean };
export type Row = { file: File; matches: [number, number][] };
export type Results = { rows: Row[]; close: boolean };

export const noFilters: Filters = { when: "any", big: "any" };
export const isPlain = (f: Filters) => !f.kind && f.when === "any" && f.big === "any";

const MB = 1024 * 1024, DAY = 86_400_000;
const fold = (text: string) => text.normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase();
const kindWords: Record<string, Kind> = {
  folder: "folder", folders: "folder", document: "document", documents: "document", doc: "document", docs: "document", picture: "picture", pictures: "picture",
  image: "picture", images: "picture", photo: "picture", photos: "picture", video: "video", videos: "video", movie: "video", audio: "audio", music: "audio",
  sound: "audio", archive: "archive", archives: "archive", zip: "archive", code: "code", app: "app", apps: "app", program: "app",
};
const units: Record<string, number> = { "": 1, b: 1, kb: 1024, mb: MB, gb: 1024 * MB };

type Test = (file: File) => boolean;
const startOfToday = () => new Date().setHours(0, 0, 0, 0);
const since = (days: number): Test => (file) => changed(file).getTime() >= startOfToday() - days * DAY;
const whenTests: Record<When, Test> = {
  any: () => true, today: since(0), week: since(6), month: since(30), year: since(365), older: (file) => !since(365)(file),
};
const bigTests: Record<Big, Test> = {
  any: () => true, small: (f) => f.size <= MB, medium: (f) => f.size >= MB && f.size <= 100 * MB, large: (f) => f.size >= 100 * MB && f.size <= 1024 * MB, huge: (f) => f.size >= 1024 * MB,
};

/** A typed filter such as kind:picture, or nothing when it is only a word with a colon in it. */
function typedFilter(key: string, value: string): Test | undefined {
  if (key === "kind" || key === "type") {
    const kinds = value.split(",").map((word) => kindWords[word]);
    return kinds.every(Boolean) ? (file) => kinds.includes(file.kind) : undefined;
  }
  if (key === "ext") return (file) => value.split(",").some((end) => fold(file.name).endsWith(`.${end.replace(/^\./, "")}`));
  if (key === "in") return (file) => fold(file.folder).split("/").includes(value) || `${fold(file.folder)}/`.startsWith(`${value}/`);
  if (key === "date" || key === "modified") {
    if (value === "yesterday") return (file) => since(1)(file) && !since(0)(file);
    if (value in whenTests && value !== "any") return whenTests[value as When];
    return /^20\d\d$/.test(value) ? (file) => changed(file).getFullYear() === Number(value) : undefined;
  }
  if (key === "size") {
    const [, sign, count, unit] = /^([<>]?)=?(\d+(?:\.\d+)?)\s*(b|kb|mb|gb|)$/.exec(value) ?? [];
    if (!count) return undefined;
    const size = Number(count) * units[unit];
    return (file) => file.kind !== "folder" && (sign === "<" ? file.size < size : sign === ">" ? file.size > size : Math.abs(file.size - size) <= size * 0.05);
  }
}

type Term = { text: string; without: boolean; wild?: RegExp; phrase: boolean };

function read(typed: string) {
  const terms: Term[] = [], tests: Test[] = [];
  let content = "";
  for (const [token] of typed.matchAll(/(?:"[^"]*"?|[^\s"])+/g)) {
    const without = token.length > 1 && token[0] === "-";
    const body = without ? token.slice(1) : token;
    const phrase = body.includes('"');
    const plain = fold(body.replace(/"/g, "")).trim();
    const [, key, value] = /^([a-z]+):(.+)$/.exec(plain) ?? [];
    if (key === "content" && !without) { content = value; continue; }
    const test = key && !without && !body.startsWith('"') ? typedFilter(key, value) : undefined;
    if (test) tests.push(test);
    else if (plain) {
      const wild = !phrase && /[*?]/.test(plain) ? new RegExp(`^${plain.replace(/[.+^${}()|[\]\\]/g, "\\$&").replace(/\*/g, ".*").replace(/\?/g, ".")}$`) : undefined;
      terms.push({ text: plain, without, wild, phrase });
    }
  }
  return { terms, tests, content };
}

/** How many letters are wrong, missing, too much or swapped, at least. */
function mistakes(a: string, b: string) {
  const d = Array.from({ length: a.length + 1 }, (_, i) => [i, ...Array<number>(b.length).fill(0)]);
  for (let j = 1; j <= b.length; j++) d[0][j] = j;
  for (let i = 1; i <= a.length; i++) {
    for (let j = 1; j <= b.length; j++) {
      d[i][j] = Math.min(d[i - 1][j] + 1, d[i][j - 1] + 1, d[i - 1][j - 1] + Number(a[i - 1] !== b[j - 1]));
      if (i > 1 && j > 1 && a[i - 1] === b[j - 2] && a[i - 2] === b[j - 1]) d[i][j] = Math.min(d[i][j], d[i - 2][j - 2] + 1);
    }
  }
  return d[a.length][b.length];
}

/** Where a word is in a name: exactly, or with a typing mistake. */
function find(name: string, term: Term, typos: boolean): [number, number] | undefined {
  if (term.wild) return term.wild.test(name) ? [0, 0] : undefined;
  const at = name.indexOf(term.text);
  if (at >= 0) return [at, term.text.length];
  const allowed = term.phrase || term.text.length < 4 ? 0 : term.text.length < 8 ? 1 : 2;
  if (!typos || !allowed) return undefined;
  for (const word of name.matchAll(/[\p{L}\p{N}]+/gu)) {
    for (let length = Math.min(word[0].length, term.text.length + allowed); length >= Math.max(3, term.text.length - allowed); length--) {
      if (mistakes(term.text, word[0].slice(0, length)) <= allowed) return [word.index, length];
    }
  }
}

/** The best first: the whole name, its beginning, the beginning of a word in it, anywhere. Then the newest. */
function score(name: string, terms: Term[], file: File) {
  const first = terms.find((term) => !term.without)?.text ?? "";
  const at = first ? name.indexOf(first) : -1;
  const match = !first ? 0 : name.replace(/\.[^.]*$/, "") === first ? 4 : at === 0 ? 3 : at > 0 && /[\s\-_.]/.test(name[at - 1]) ? 2.6 : at > 0 ? 1 : 0;
  return match * 1000 - Math.min(900, file.hours / 24);
}

export function search(typed: string, filters: Filters): Results {
  const { terms, tests, content } = read(typed);
  const inside = filters.inside ? fold(typed).trim() : content;
  const pool = files.filter((file) => (!filters.kind || file.kind === filters.kind) && whenTests[filters.when](file)
    && (filters.big === "any" || (file.kind !== "folder" && bigTests[filters.big](file))) && (filters.inside || tests.every((test) => test(file))));

  if (inside) {
    const written = (file: File) => fold(`${file.text ?? ""} ${file.words ?? ""}`).replace(/\s+/g, " ");
    return { rows: inside.length < 3 ? [] : pool.filter((file) => written(file).includes(inside)).map((file) => ({ file, matches: [] })), close: false };
  }

  const pass = (typos: boolean) => pool.flatMap((file): Row[] => {
    const name = fold(file.name), matches: [number, number][] = [];
    for (const term of terms) {
      const found = find(name, term, typos && !term.without);
      if (term.without ? found : !found) return [];
      if (found && found[1] && !term.without) matches.push(found);
    }
    return [{ file, matches: matches.sort((a, b) => a[0] - b[0]).filter(([at], i, all) => !i || at >= all[i - 1][0] + all[i - 1][1]) }];
  });
  let rows = pass(false), close = false;
  if (!rows.length && terms.length) [rows, close] = [pass(true), true];
  rows.sort((a, b) => score(fold(b.file.name), terms, b.file) - score(fold(a.file.name), terms, a.file) || a.file.hours - b.file.hours);
  return { rows, close: close && rows.length > 0 };
}

/** What is around the found words in a file. */
export function excerpt(file: File, words: string) {
  const text = (file.text ?? file.words ?? "").replace(/\s+/g, " ").trim(), at = fold(text).indexOf(fold(words).trim());
  if (at < 0) return undefined;
  const from = Math.max(0, at - 40), to = Math.min(text.length, at + words.length + 50);
  return { before: text.slice(from, at), found: text.slice(at, at + words.trim().length), after: text.slice(at + words.trim().length, to) };
}
