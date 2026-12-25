import { changed, HOME, inFolder, OWN, pathOf, roots, type File } from "./files";
import { noFilters, search, type Filters, type Row } from "./search";

export type Mode = "details" | "list" | "grid" | "columns";
export type Sort = "name" | "date" | "type" | "size";
export type Menu = "view" | "sort" | "more" | "kind" | "when" | "big";

/** Everything that the window shows at one moment. */
export type View = {
  /** The folder in each tab, and which tab is in front. */
  tabs: string[]; tab: number;
  past: string[]; next: string[];
  /** How a folder is shown, remembered for each. */
  modes: Record<string, Mode>;
  sort: Sort; down: boolean;
  /** What was found has its own order, the best first, and its own view. */
  foundBy?: Sort; foundAs?: Mode;
  /** A search looks below the open folder first, and everywhere when it is asked to. */
  query: string; wide: boolean; filters: Filters;
  /** The chosen row, or -1. */
  at: number;
  /** More chosen rows, and names that were deleted. Only in the scenes. */
  also?: number[]; gone?: string[];
  /** The folder next to it, when there are two. */
  other?: string;
  preview: boolean; quick: boolean;
  menu?: Menu;
  /** What the pointer is on, by the name of the button. */
  hot?: string;
  /** What is typed in the address instead of clicked. */
  typed?: string;
  /** What just happened, in the line at the bottom. */
  note?: string; undo?: boolean;
};

/** Nothing is searched, chosen or open. */
const calm = { query: "", foundBy: undefined, wide: false, filters: noFilters, at: -1, menu: undefined, quick: false, note: undefined, undo: undefined, typed: undefined };
export const noSearch: Partial<View> = calm;

export const start: View = { ...calm, tabs: ["Documents"], tab: 0, past: [], next: [], modes: { "Pictures/2026 Lake trip": "grid", [HOME]: "grid" }, sort: "name", down: false, preview: false };

export const folderOf = (view: View) => view.tabs[view.tab];
export const isSearch = (view: View) => !!view.query.trim();
export const modeOf = (view: View): Mode => (isSearch(view) ? view.foundAs ?? "details" : view.modes[folderOf(view)] ?? "details");
export const placeOf = (file: File) => file.to ?? pathOf(file);

const names = new Intl.Collator("en", { numeric: true });
const orders: Record<Sort, (a: File, b: File) => number> = {
  name: (a, b) => names.compare(a.name, b.name),
  date: (a, b) => changed(b).getTime() - changed(a).getTime(),
  type: (a, b) => a.kind.localeCompare(b.kind) || names.compare(a.name, b.name),
  size: (a, b) => b.size - a.size,
};
/** The folders stay first, whatever it is sorted by. */
const inOrder = (rows: Row[], by: Sort, down: boolean) => [...rows].sort(({ file: a }, { file: b }) => Number(b.kind === "folder") - Number(a.kind === "folder") || orders[by](a, b) * (down ? -1 : 1));
export const sorted = (files: File[], by: Sort = "name", down = false) => inOrder(files.map((file) => ({ file, matches: [] })), by, down);

/** The rows of the window: what was found, or what is in the folder. */
export function rowsOf(view: View): { rows: Row[]; close: boolean } {
  const folder = folderOf(view);
  if (isSearch(view)) {
    const found = search(view.query, view.filters, view.wide ? undefined : folder);
    return view.foundBy ? { ...found, rows: inOrder(found.rows, view.foundBy, view.down) } : found;
  }
  const files = inFolder(folder).filter((file) => !view.gone?.includes(file.name));
  return { rows: folder === HOME ? files.map((file) => ({ file, matches: [] })) : sorted(files, view.sort, view.down), close: false };
}

/** Another folder in this tab. */
export function goTo(view: View, folder: string): Partial<View> {
  if (folder === folderOf(view)) return calm;
  return { ...calm, tabs: view.tabs.map((item, i) => (i === view.tab ? folder : item)), past: [...view.past, folderOf(view)], next: [] };
}
export function goBack(view: View): Partial<View> {
  if (isSearch(view)) return calm;
  const folder = view.past[view.past.length - 1];
  return folder === undefined ? {} : { ...goTo(view, folder), past: view.past.slice(0, -1), next: [folderOf(view), ...view.next] };
}
export function goForward(view: View): Partial<View> {
  const [folder, ...next] = view.next;
  return folder === undefined ? {} : { ...goTo(view, folder), next };
}
export const above = (folder: string) => (folder === OWN ? "System/Users" : folder.includes("/") ? folder.split("/").slice(0, -1).join("/") : roots.includes(folder) ? HOME : OWN);

/** The folders on the way to it, each with its name in the address. */
export function wayTo(folder: string): string[] {
  if (folder === HOME) return [HOME];
  const parts = folder.split("/"), way = parts.map((_, i) => parts.slice(0, i + 1).join("/"));
  return folder === OWN ? [OWN] : above(way[0]) === OWN ? [OWN, ...way] : way;
}
