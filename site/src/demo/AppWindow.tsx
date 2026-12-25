import { useEffect, useId, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode, type RefObject } from "react";
import type { AppIcon as IconName } from "../components/appIcons";
import { language, t, type Key } from "../i18n";
import { AppIcon, Photo } from "./Drawings";
import { inFolder, pathOf, sizeIn, type File, type Kind } from "./files";
import { excerpt, isPlain, noFilters, type Filters, type Row } from "./search";
import { above, folderOf, goBack, goForward, goTo, isSearch, modeOf, rowsOf, type Menu, type Mode, type View } from "./view";
import { dateText, kindText, sizeText, wholeDate } from "./words";

/** What a visitor can do. Without it the window is only a picture. */
export type Hands = {
  box: RefObject<HTMLInputElement | null>;
  change: (part: Partial<View>) => void;
  /** The keys of the search box and of the list of files. */
  keys: (event: KeyboardEvent, inBox: boolean) => void;
  open: (file: File) => void;
  /** Nobody has touched it yet: it moves by itself. */
  alone: boolean;
};
export type Look = "windows" | "mac" | "linux";

const places: [Key, [string, Key | undefined, IconName][]][] = [
  ["a.favorites", [["", "a.home", "home"], ["Documents", undefined, "document"], ["Downloads", undefined, "download"], ["Pictures", undefined, "picture"], ["Music", undefined, "audio"], ["Videos", undefined, "video"], ["Projects", undefined, "code"]]],
  ["a.drives", [["Backup", undefined, "disk"]]],
  ["a.network", [["Studio", undefined, "network"]]],
  ["a.cloud", [["Cloud", undefined, "cloud"]]],
];
const modes: Mode[] = ["list", "details", "grid", "columns"];
const shown: (Kind | undefined)[] = [undefined, "folder", "document", "picture", "video"];
const underMore: Kind[] = ["audio", "app", "archive", "code"];
const kindName = (kind?: Kind) => t(`a.${kind ?? "all"}` as Key);
const choices = { when: ["any", "today", "week", "month", "year", "older"], big: ["any", "small", "medium", "large", "huge"] } as const;
const nameOf = (folder: string) => folder.split("/").pop() || t("a.home");

/** The name with the letters that were typed in bold. */
function Name({ row }: { row: Row }) {
  const parts: ReactNode[] = [], { name } = row.file;
  let from = 0;
  for (const [at, length] of row.matches) {
    parts.push(name.slice(from, at), <b key={at}>{name.slice(at, at + length)}</b>);
    from = at + length;
  }
  return <>{parts}{name.slice(from)}</>;
}

const Thumb = ({ file }: { file: File }) => <span className={`app-tile is-${file.kind}`}>{file.picture ? <Photo of={file.picture} /> : <AppIcon of={file.kind} />}</span>;

type PaneProps = { rows: Row[]; mode: Mode; at: number; found?: boolean; id?: string; hands?: Hands; choose?: (at: number) => void; sizes?: boolean; label?: string };

/** Smaller, larger and close, as each system draws them. */
export const WindowButtons = () => <span className="app-window-buttons" aria-hidden="true"><i /><i /><i><AppIcon of="close" /></i></span>;

/** The files, as a list, with details, or as a grid. */
export function Pane({ rows, mode, at, found, id, hands, choose, sizes, label }: PaneProps) {
  const list = useRef<HTMLDivElement>(null);
  // The chosen row stays in sight, without moving the page.
  useLayoutEffect(() => {
    const box = list.current, item = box?.querySelector<HTMLElement>("[aria-selected=true]");
    if (!box) return;
    if (!item) box.scrollTop = 0;
    else if (item.offsetTop < box.scrollTop) box.scrollTop = at ? item.offsetTop : 0;
    else if (item.offsetTop + item.offsetHeight > box.scrollTop + box.clientHeight) box.scrollTop = item.offsetTop + item.offsetHeight - box.clientHeight;
  }, [at, rows]);
  const size = (file: File) => (file.kind !== "folder" ? sizeText(file.size) : sizes ? sizeText(sizeIn(pathOf(file))) : "");
  const largest = sizes ? Math.max(...rows.map(({ file }) => (file.kind === "folder" ? sizeIn(pathOf(file)) : file.size))) : 1;
  return (
    <div className={`app-pane ${found ? "found" : mode}`}>
      {mode === "details" && !found && <div className="app-heads" aria-hidden="true"><span>{t("a.name")}</span><span>{t("a.date")}</span><span>{t("a.type")}</span><span>{t("a.size")}</span></div>}
      <div
        ref={list} className="app-list" id={id} role={rows.length ? "listbox" : undefined} aria-label={rows.length ? label : undefined} tabIndex={hands && rows.length ? 0 : undefined}
        aria-activedescendant={hands && rows[at] ? `${id}${at}` : undefined} onKeyDown={hands && ((event) => { if (event.target === event.currentTarget) hands.keys(event, false); })}
      >
        {rows.map((row, i) => (
          <div
            key={pathOf(row.file)} id={id && `${id}${i}`} role="option" aria-selected={i === at} className="app-row"
            onClick={() => choose?.(i)} onDoubleClick={() => hands?.open(row.file)} onPointerUp={(event) => { if (event.pointerType === "touch" && (i === at || row.file.kind === "folder")) hands?.open(row.file); }}
          >
            <Thumb file={row.file} />
            <span className="app-name"><span><Name row={row} /></span>{found && <small>{row.file.folder.replaceAll("/", " › ") || t("a.home")}</small>}</span>
            {mode === "details" || found ? (
              <>
                <small className="app-date">{dateText(row.file)}</small>
                {!found && <small className="app-type">{kindText(row.file)}</small>}
                <small className="app-size">{size(row.file)}{sizes && <i style={{ width: `${((row.file.kind === "folder" ? sizeIn(pathOf(row.file)) : row.file.size) / largest) * 100}%` }} />}</small>
              </>
            ) : null}
          </div>
        ))}
      </div>
    </div>
  );
}

/** Each folder on the way next to the one before it. */
function Columns({ view, hands, id }: { view: View; hands?: Hands; id: string }) {
  const folder = folderOf(view), parts = folder ? folder.split("/") : [];
  const way = parts.map((_, i) => parts.slice(0, i + 1).join("/")).slice(-2);
  const { rows } = rowsOf(view), row = rows[view.at];
  const next = row?.file.kind === "folder" ? pathOf(row.file) : undefined;
  return (
    <div className="app-columns">
      {(way.length > 1 ? way.slice(0, -1) : parts.length ? [""] : []).map((place) => {
        const items = inFolder(place).map((file) => ({ file, matches: [] })), at = items.findIndex(({ file }) => pathOf(file) === (way.length > 1 ? way[1] : folder));
        return <Pane key={`before ${place}`} rows={items} mode="columns" at={at} choose={(i) => { const { file } = items[i]; if (file.kind === "folder") hands?.change(goTo(view, pathOf(file))); }} />;
      })}
      <Pane rows={rows} mode="columns" at={view.at} id={id} hands={hands} label={t("a.results")} choose={(at) => hands?.change({ at, quick: false })} />
      {next !== undefined && <Pane rows={inFolder(next).map((file) => ({ file, matches: [] }))} mode="columns" at={-1} choose={() => hands?.change(goTo(view, next))} />}
    </div>
  );
}

/** What is in the chosen file, and where the words are in it. */
function Content({ file, words = "" }: { file: File; words?: string }) {
  const found = words.trim().length > 2 ? excerpt(file, words) : undefined;
  const around = found && <p className="app-found">… {found.before}<mark>{found.found}</mark>{found.after} …</p>;
  if (file.picture) return <><Photo of={file.picture} />{around}</>;
  if (found) return around;
  return file.text ? <pre>{file.text}</pre> : <AppIcon of={file.kind} className="large" />;
}

type Props = {
  view: View; hands?: Hands; look?: string;
  /** Something that lies over the window: a question, a menu. */
  over?: ReactNode;
  sizes?: boolean;
};

/** The window of OddExplorer, drawn like the real one, with files that nobody has. */
export default function AppWindow({ view, hands, look = "windows", over, sizes }: Props) {
  const id = useId();
  const { query, filters, at, menu, hot, note, other, typed } = view;
  const folder = folderOf(view), mode = modeOf(view), searching = isSearch(view);
  const { rows, close } = rowsOf(view), row = rows[at] as Row | undefined;
  const change = (part: Partial<View>) => hands?.change(part);
  const is = (name: string, on = false) => `${on ? "on" : ""} ${hot === name ? "hot" : ""}`;
  const set = (part: Partial<Filters>) => change({ filters: { ...filters, ...part }, at: 0, menu: undefined });

  const opener = (kind: Menu, name: string, on: boolean) => (
    <span className={`app-place at-${kind}`}>
      <button type="button" className={`app-chip ${is(kind, on)}`} aria-haspopup="menu" aria-expanded={menu === kind} onClick={() => change({ menu: menu === kind ? undefined : kind })}>{name}<AppIcon of="down" className="small" /></button>
      {menu === kind && (
        <Choices
          items={kind === "more" ? underMore.map((item) => ({ name: kindName(item), on: filters.kind === item, run: () => set({ kind: item }) }))
            : choices[kind].map((value) => ({ name: t(`a.${kind}.${value}` as Key), on: filters[kind] === value, run: () => set({ [kind]: value }) }))}
          hot={hot} live={!!hands} close={() => change({ menu: undefined })}
        />
      )}
    </span>
  );
  const status = note ?? (!searching ? (rows.length === 1 ? t("a.oneItem") : t("a.items", { n: rows.length.toLocaleString(language) })) : close ? t("a.close") : rows.length === 1 ? t("a.one") : t("a.count", { n: rows.length.toLocaleString(language) }));
  const path = folder ? folder.split("/") : [];

  return (
    <div className={`app ${look}`} inert={!hands} dir="ltr">
      <div className="app-top">
        <div className="app-tabs" role="group" aria-label={t("a.tabs")}>
          {view.tabs.map((item, i) => (
            <span key={i} className={`app-tab ${is(`tab-${i}`, i === view.tab)}`}>
              <button type="button" aria-pressed={i === view.tab} onClick={() => change({ tab: i, at: 0, query: "", filters: noFilters, quick: false, past: [], next: [] })}><AppIcon of="folder" />{nameOf(item)}</button>
              {view.tabs.length > 1 && <button type="button" className="app-shut" aria-label={`${t("a.closeTab")}: ${nameOf(item)}`} onClick={() => change({ tabs: view.tabs.filter((_, n) => n !== i), tab: Math.max(0, view.tab - Number(i <= view.tab)), at: 0, past: [], next: [] })}><AppIcon of="close" /></button>}
            </span>
          ))}
          <button type="button" className={`app-press ${is("new")}`} aria-label={t("a.newTab")} onClick={() => { if (view.tabs.length < 5) change({ tabs: [...view.tabs, ""], tab: view.tabs.length, at: 0, query: "", filters: noFilters, past: [], next: [] }); }}><AppIcon of="add" /></button>
        </div>
        <WindowButtons />
      </div>

      <div className="app-bar">
        <button type="button" className="app-press" aria-label={t("a.back")} disabled={!view.past.length} onClick={() => change(goBack(view))}><AppIcon of="back" /></button>
        <button type="button" className="app-press app-forward" aria-label={t("a.forward")} disabled={!view.next.length} onClick={() => change(goForward(view))}><AppIcon of="forward" /></button>
        <button type="button" className={`app-press ${is("up")}`} aria-label={t("a.up")} disabled={!folder} onClick={() => change(goTo(view, above(folder)))}><AppIcon of="up" /></button>
        <div className={`app-address ${typed === undefined ? "" : "typing"}`} role="group" aria-label={t("a.address")}>
          {typed !== undefined ? <span className="app-typed">{typed}<i className="app-line" /></span> : (
            <>
              {["", ...path].map((part, i) => {
                const place = path.slice(0, i).join("/");
                return <span key={place}>{i > 0 && <AppIcon of="right" className="small" />}<button type="button" className={is(`way-${i}`)} onClick={() => change(goTo(view, place))}>{part || t("a.home")}</button></span>;
              })}
            </>
          )}
        </div>
        <div className={`app-search ${hands?.alone === false ? "" : query ? "focus" : ""}`}>
          <AppIcon of="search" />
          <div>
            {hands ? (
              <input
                ref={hands.box} type="text" role="combobox" aria-expanded={searching && rows.length > 0} aria-controls={`${id}list`} aria-autocomplete="list" aria-label={t("d.label")}
                aria-activedescendant={searching && row && !hands.alone ? `${id}list${at}` : undefined} autoComplete="off" autoCapitalize="none" spellCheck={false} enterKeyHint="go"
                placeholder={t(filters.inside ? "a.searchInside" : "a.search")} value={query} onFocus={() => change({})}
                onChange={(event) => change({ query: event.target.value, at: 0, menu: undefined, quick: false })} onKeyDown={(event) => hands.keys(event, true)}
              />
            ) : <span className={query ? "" : "app-hint"}>{query || t(filters.inside ? "a.searchInside" : "a.search")}</span>}
            {(!hands || hands.alone) && query && <span className="app-caret" aria-hidden="true"><span>{query}</span><i className="app-line" /></span>}
          </div>
          {query && <button type="button" className="app-press" aria-label={t("a.clear")} onClick={() => { change({ query: "", at: 0, quick: false }); hands?.box.current?.focus(); }}><AppIcon of="close" /></button>}
        </div>
      </div>

      <div className="app-tools">
        {searching ? (
          <>
            <div className="app-kinds">
              {[...shown, ...underMore].map((kind) => <button key={kind ?? "all"} type="button" className={`app-chip ${is(kind ?? "all", filters.kind === kind)} ${kind && underMore.includes(kind) ? "extra" : ""}`} aria-pressed={filters.kind === kind} onClick={() => set({ kind })}>{kindName(kind)}</button>)}
              {opener("more", filters.kind && underMore.includes(filters.kind) ? kindName(filters.kind) : t("a.more"), !!filters.kind && underMore.includes(filters.kind))}
            </div>
            <div className="app-filters">
              <button type="button" className={`app-chip ${is("inside", !!filters.inside)}`} aria-pressed={!!filters.inside} onClick={() => set({ inside: !filters.inside })}>{t("a.inside")}</button>
              {opener("when", filters.when === "any" ? t("a.date") : t(`a.when.${filters.when}`), filters.when !== "any")}
              {opener("big", filters.big === "any" ? t("a.size") : t(`a.big.${filters.big}`), filters.big !== "any")}
            </div>
          </>
        ) : (
          <>
            <div className="app-modes" role="group" aria-label={t("a.view")}>
              {modes.map((item) => <button key={item} type="button" className={`app-chip ${is(item, item === mode)}`} aria-pressed={item === mode} onClick={() => change({ modes: { ...view.modes, [folder]: item } })}><AppIcon of={item} /><span>{t(`a.mode.${item}`)}</span></button>)}
            </div>
            <div className="app-filters">
              <button type="button" className={`app-chip app-split ${is("split", other !== undefined)}`} aria-pressed={other !== undefined} onClick={() => change({ other: other === undefined ? "Backup" : undefined })}><AppIcon of="split" /><span>{t("a.split")}</span></button>
              <button type="button" className={`app-chip ${is("pane", view.preview)}`} aria-pressed={view.preview} onClick={() => change({ preview: !view.preview })}><AppIcon of="pane" /><span>{t("a.preview")}</span></button>
            </div>
          </>
        )}
      </div>

      <div className="app-main">
        <nav className="app-side" aria-label={t("a.places")}>
          {places.map(([title, items]) => (
            <div key={title}>
              <small>{t(title)}</small>
              {items.map(([place, name, icon]) => <button key={place} type="button" className={is(place || "home", place === folder && !searching)} aria-current={place === folder && !searching ? "true" : undefined} onClick={() => change(goTo(view, place))}><AppIcon of={icon} />{name ? t(name) : place}</button>)}
            </div>
          ))}
        </nav>
        {!rows.length ? <Empty view={view} hands={hands} />
          : mode === "columns" && !searching ? <Columns view={view} hands={hands} id={`${id}list`} />
          : <Pane rows={rows} mode={mode} at={at} found={searching} id={`${id}list`} hands={hands} choose={(i) => change({ at: i, quick: false })} sizes={sizes} label={hands ? t("d.list") : t("a.results")} />}
        {other !== undefined && !searching && (
          <div className="app-other">
            <small className="app-other-name"><AppIcon of={other === "Backup" ? "disk" : "folder"} />{other.replaceAll("/", " › ")}</small>
            <Pane rows={inFolder(other).map((file) => ({ file, matches: [] }))} mode="list" at={-1} />
          </div>
        )}
        {view.preview && row && (other === undefined || searching) && (
          <div className="app-preview">
            <div className="app-frame"><Content file={row.file} words={filters.inside ? query : ""} /></div>
            <div className="app-facts">
              <strong>{row.file.name}</strong>
              <small>{kindText(row.file)}, {sizeText(row.file.kind === "folder" ? sizeIn(pathOf(row.file)) : row.file.size)}</small>
              <small className="app-changed">{t("a.changed", { date: wholeDate(row.file) })}</small>
            </div>
            <button type="button" className="app-open" onClick={() => hands?.open(row.file)}>{t("a.open")}</button>
          </div>
        )}
        {view.quick && row && (
          <div className="app-over" onClick={() => change({ quick: false })}>
            <div className="app-quick"><strong>{row.file.name}</strong><div className="app-frame"><Content file={row.file} /></div></div>
          </div>
        )}
      </div>

      <div className="app-foot"><span role={hands && !hands.alone ? "status" : undefined}>{status}</span>{!note && row && row.file.kind !== "folder" && <span>{sizeText(row.file.size)}</span>}</div>
      {over}
    </div>
  );
}

function Empty({ view, hands }: { view: View; hands?: Hands }) {
  const { query, filters } = view;
  const short = filters.inside && query.trim().length < 3, plain = isPlain(filters);
  const about: Key = short ? "a.three.d" : filters.inside ? "a.nothing.inside" : plain ? "a.nothing.d" : "a.nothing.filter";
  return (
    <div className="app-empty">
      <strong>{t(short ? "a.three" : "a.nothing")}</strong>
      <p>{t(about)}</p>
      {!plain && <button type="button" className="app-answer" onClick={() => { hands?.change({ filters: noFilters, at: 0 }); hands?.box.current?.focus(); }}>{t("a.nothing.all")}</button>}
    </div>
  );
}

/** A menu that opens from a button. The arrow keys go through it, and Escape goes back. */
function Choices({ items, hot, live, close }: { items: { name: string; on: boolean; run: () => void }[]; hot?: string; live: boolean; close: () => void }) {
  const ref = useRef<HTMLDivElement>(null), closing = useRef(close);
  useEffect(() => { closing.current = close; });
  useEffect(() => {
    if (!live) return;
    const place = ref.current!.parentElement!;
    (ref.current!.querySelector<HTMLElement>("[aria-checked=true]") ?? ref.current!.querySelector<HTMLElement>("button"))?.focus({ preventScroll: true });
    const elsewhere = (event: PointerEvent) => { if (!place.contains(event.target as Node)) closing.current(); };
    document.addEventListener("pointerdown", elsewhere);
    return () => document.removeEventListener("pointerdown", elsewhere);
  }, [live]);
  const back = () => ref.current?.parentElement?.querySelector<HTMLElement>("[aria-haspopup]")?.focus({ preventScroll: true });
  const press = (event: KeyboardEvent) => {
    const all = [...ref.current!.querySelectorAll<HTMLElement>("button")], at = all.indexOf(document.activeElement as HTMLElement);
    const to = { ArrowDown: at + 1, ArrowUp: at - 1, Home: 0, End: all.length - 1 }[event.key];
    if (to !== undefined) { event.preventDefault(); all[(to + all.length) % all.length].focus({ preventScroll: true }); }
    else if (event.key === "Escape") { event.preventDefault(); back(); close(); }
    else if (event.key === "Tab") close();
  };
  return (
    <div ref={ref} className="app-menu" role="menu" onKeyDown={press}>
      {items.map((item) => <button key={item.name} type="button" tabIndex={-1} role="menuitemradio" aria-checked={item.on} className={hot === item.name ? "hot" : ""} onClick={() => { back(); item.run(); }}><AppIcon of="check" className={item.on ? "" : "off"} />{item.name}</button>)}
    </div>
  );
}
