import { useMemo, useRef, useState, type KeyboardEvent } from "react";
import { here } from "../data/systems";
import { t } from "../i18n";
import AppWindow, { type Hands, type Look } from "./AppWindow";
import { pathOf, type File } from "./files";
import { film, useFilm } from "./film";
import { above, folderOf, goTo, isSearch, modeOf, rowsOf, start, type View } from "./view";

const lake = "Pictures/2026 Lake trip";
/** Somebody looks for an invoice, looks into it, and then goes through the photos of a trip. */
const story = film<View>(start, [
  { wait: 1500 }, { type: "invoice", into: "query", also: { at: 0 } }, { wait: 900 }, { set: { at: 1 } }, { wait: 450 }, { set: { at: 0 } }, { still: true }, { wait: 1300 },
  { set: { quick: true } }, { wait: 1900 }, { set: { quick: false } }, { wait: 600 }, { set: { query: "" } }, { wait: 300 },
  { type: "lake", into: "query", also: { at: 0 } }, { wait: 900 }, { change: (now) => ({ at: rowsOf(now).rows.findIndex(({ file }) => pathOf(file) === lake) }) }, { wait: 700 }, { change: (now) => goTo(now, lake) }, { wait: 1300 },
  { set: { at: 2 } }, { wait: 700 }, { set: { hot: "columns" } }, { wait: 350 }, { set: { modes: { [lake]: "columns" } } }, { wait: 1500 },
  { set: { hot: "details" } }, { wait: 350 }, { set: { modes: { [lake]: "details" } } }, { wait: 1500 }, { set: { hot: "Documents" } }, { wait: 400 }, { change: (now) => goTo(now, "Documents") }, { set: { hot: undefined } }, { wait: 600 },
]);

export const look: Look = here === "Mac" ? "mac" : here === "Linux" ? "linux" : "windows";

/** The app at work, until a visitor takes over: then everything in it can be used. */
export default function ExplorerDemo({ playing, onTaken }: { playing: boolean; onTaken: () => void }) {
  const [mine, setMine] = useState<View>();
  const shown = useFilm(story, playing && !mine);
  const view = mine ?? shown;
  const box = useRef<HTMLInputElement>(null);

  const hands = useMemo<Hands>(() => {
    const change = (part: Partial<View>) => {
      setMine((now) => ({ ...(now ?? { ...view, hot: undefined, past: [], next: [] }), note: undefined, ...part }));
      if (!mine) {
        onTaken();
        // What was typed by itself is easy to replace.
        requestAnimationFrame(() => { if (document.activeElement === box.current) box.current?.select(); });
      }
    };
    const open = (file: File) => change(file.kind === "folder" ? goTo(view, pathOf(file)) : { note: t("d.open", { name: file.name }) });
    const keys = (event: KeyboardEvent, inBox: boolean) => {
      if (event.ctrlKey || event.metaKey || event.altKey || event.nativeEvent.isComposing) return;
      const { rows } = rowsOf(view), row = rows[view.at], move = (by: number) => change({ at: Math.max(0, Math.min(rows.length - 1, view.at + by)), note: undefined });
      const grid = modeOf(view) === "grid" && !isSearch(view), list = document.getElementById(event.currentTarget.getAttribute("aria-controls") ?? "") ?? event.currentTarget;
      const inRow = grid ? Math.max(1, getComputedStyle(list).gridTemplateColumns.split(" ").length) : 1;
      const deeds: Record<string, (() => void) | undefined> = {
        ArrowDown: () => move(inRow), ArrowUp: () => move(-inRow), PageDown: () => move(6), PageUp: () => move(-6), Enter: row && (() => open(row.file)),
        Escape: view.quick ? () => change({ quick: false }) : view.query ? () => change({ query: "", at: 0 }) : undefined,
        ...(inBox ? {} : {
          ArrowRight: grid ? () => move(1) : undefined, ArrowLeft: grid ? () => move(-1) : undefined, Home: () => move(-rows.length), End: () => move(rows.length),
          " ": () => change({ quick: !view.quick }), Backspace: folderOf(view) && !isSearch(view) ? () => change(goTo(view, above(folderOf(view)))) : undefined,
        }),
      };
      const deed = Object.hasOwn(deeds, event.key) ? deeds[event.key] : undefined;
      if (!deed) return;
      event.preventDefault();
      deed();
    };
    return { box, change, open, keys, alone: !mine };
  }, [view, mine, onTaken]);

  return <AppWindow view={view} hands={hands} look={look} />;
}
