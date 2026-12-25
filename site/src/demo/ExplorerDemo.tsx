import { useMemo, useRef, useState, type KeyboardEvent } from "react";
import { here } from "../data/systems";
import { t } from "../i18n";
import AppWindow, { type Hands, type Look } from "./AppWindow";
import { HOME, type File } from "./files";
import { film, useFilm } from "./film";
import { above, folderOf, goTo, isSearch, modeOf, noSearch, placeOf, rowsOf, start, type View } from "./view";

const lake = "Pictures/2026 Lake trip";
/** Somebody looks for an invoice in a folder, then everywhere, looks into it, and goes through the photos of a trip. */
const story = film<View>(start, [
  { wait: 1500 }, { type: "invoice", into: "query" }, { wait: 1300 }, { set: { hot: "everywhere" } }, { wait: 450 }, { set: { wide: true, hot: undefined } }, { wait: 1100 },
  { set: { hot: "pane" } }, { wait: 450 }, { set: { preview: true, hot: undefined, at: 0 } }, { wait: 900 }, { set: { at: 3 } }, { still: true }, { wait: 1300 }, { set: { quick: true } }, { wait: 1900 }, { set: { quick: false } }, { wait: 500 },
  { set: { hot: HOME } }, { wait: 450 }, { change: (now) => ({ ...goTo(now, HOME), hot: undefined }) }, { wait: 900 }, { type: "lake", into: "query" }, { wait: 900 },
  { change: (now) => ({ at: rowsOf(now).rows.findIndex(({ file }) => placeOf(file) === lake) }) }, { wait: 700 }, { change: (now) => goTo(now, lake) }, { wait: 900 }, { set: { at: 1 } }, { wait: 900 },
  { set: { menu: "view" } }, { wait: 500 }, { set: { hot: "columns" } }, { wait: 500 }, { set: { modes: { [HOME]: "grid", [lake]: "columns" }, menu: undefined, hot: undefined } }, { wait: 1700 },
  { set: { hot: "Documents" } }, { wait: 450 }, { change: (now) => ({ ...goTo(now, "Documents"), hot: undefined }) }, { wait: 700 },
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
      setMine((now) => ({ ...(now ?? { ...view, hot: undefined, past: [], next: [] }), note: undefined, undo: undefined, ...part }));
      if (!mine) {
        onTaken();
        // What was typed by itself is easy to replace.
        requestAnimationFrame(() => { if (document.activeElement === box.current) box.current?.select(); });
      }
    };
    const open = (file: File) => change(file.kind === "folder" ? goTo(view, placeOf(file)) : { note: t("d.open", { name: file.name }) });
    const keys = (event: KeyboardEvent, inBox: boolean) => {
      if (event.ctrlKey || event.metaKey || event.altKey || event.nativeEvent.isComposing) return;
      const { rows } = rowsOf(view), at = Math.max(0, view.at), row = rows[at];
      const move = (by: number) => change({ at: view.at < 0 ? 0 : Math.max(0, Math.min(rows.length - 1, view.at + by)) });
      const grid = modeOf(view) === "grid", list = document.getElementById(event.currentTarget.getAttribute("aria-controls") ?? "") ?? event.currentTarget;
      const inRow = grid ? Math.max(1, getComputedStyle(list).gridTemplateColumns.split(" ").length) : 1;
      const deeds: Record<string, (() => void) | undefined> = {
        ArrowDown: () => move(inRow), ArrowUp: () => move(-inRow), PageDown: () => move(6), PageUp: () => move(-6), Enter: row && (() => open(row.file)),
        Escape: view.quick ? () => change({ quick: false }) : view.query ? () => change(noSearch) : undefined,
        ...(inBox ? {} : {
          ArrowRight: grid ? () => move(1) : undefined, ArrowLeft: grid ? () => move(-1) : undefined, Home: () => move(-rows.length), End: () => move(rows.length),
          " ": row && (() => change({ quick: !view.quick, at })), Backspace: folderOf(view) !== HOME && !isSearch(view) ? () => change(goTo(view, above(folderOf(view)))) : undefined,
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
