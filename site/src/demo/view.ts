import { inFolder, type File } from "./files";
import { isPlain, noFilters, search, type Filters, type Row } from "./search";

export type Mode = "list" | "details" | "grid" | "columns";
export type Menu = "more" | "when" | "big";

/** Everything that the window shows at one moment. */
export type View = {
  /** The folder in each tab, and which tab is in front. */
  tabs: string[]; tab: number;
  past: string[]; next: string[];
  /** How a folder is shown, remembered for each. */
  modes: Record<string, Mode>;
  query: string; filters: Filters;
  /** The chosen row, or none. */
  at: number;
  /** The folder next to it, when there are two. */
  other?: string;
  preview: boolean; quick: boolean;
  menu?: Menu;
  /** What the pointer is on, by the name of the button. */
  hot?: string;
  /** What is typed in the address instead of clicked. */
  typed?: string;
  note?: string;
};

export const start: View = { tabs: ["Documents"], tab: 0, past: [], next: [], modes: { "Pictures/2026 Lake trip": "grid" }, query: "", filters: noFilters, at: 0, preview: true, quick: false };

export const folderOf = (view: View) => view.tabs[view.tab];
export const modeOf = (view: View): Mode => view.modes[folderOf(view)] ?? "details";
export const isSearch = (view: View) => !!view.query.trim() || !isPlain(view.filters);

/** The rows of the window: what was found, or what is in the folder. */
export function rowsOf(view: View): { rows: Row[]; close: boolean } {
  return isSearch(view) ? search(view.query, view.filters) : { rows: inFolder(folderOf(view)).map((file: File) => ({ file, matches: [] })), close: false };
}

/** Another folder in this tab. */
export function goTo(view: View, folder: string): Partial<View> {
  const calm = { query: "", filters: noFilters, at: 0, menu: undefined, quick: false, note: undefined, typed: undefined };
  if (folder === folderOf(view)) return calm;
  return { ...calm, tabs: view.tabs.map((item, i) => (i === view.tab ? folder : item)), past: [...view.past, folderOf(view)], next: [] };
}
export function goBack(view: View): Partial<View> {
  const folder = view.past[view.past.length - 1];
  return folder === undefined ? {} : { ...goTo(view, folder), past: view.past.slice(0, -1), next: [folderOf(view), ...view.next] };
}
export function goForward(view: View): Partial<View> {
  const [folder, ...next] = view.next;
  return folder === undefined ? {} : { ...goTo(view, folder), next };
}
export const above = (folder: string) => folder.split("/").slice(0, -1).join("/");
