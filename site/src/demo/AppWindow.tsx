import { Fragment, useEffect, useId, useLayoutEffect, useRef, type KeyboardEvent, type ReactNode, type RefObject } from "react";
import type { AppIcon as IconName } from "../components/appIcons";
import { language, t, type Key } from "../i18n";
import { AppIcon, FileIcon, Photo } from "./Drawings";
import { BIN, drives, HOME, nameOf, OWN, pathOf, inFolder, sizeIn, standard, type File, type Kind } from "./files";
import { excerpt, type Filters, type Row } from "./search";
import { above, folderOf, goBack, goForward, goTo, isSearch, modeOf, noSearch, placeOf, rowsOf, sorted, wayTo, type Menu, type Mode, type Sort, type View } from "./view";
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

const ownIcons: IconName[] = ["person", "desktop", "document", "download", "picture", "audio", "video"];
const modes: Mode[] = ["details", "list", "grid", "columns"];
const sorts: Sort[] = ["name", "date", "type", "size"];
const kinds: (Kind | undefined)[] = [undefined, "folder", "document", "picture", "video", "audio", "archive", "code", "app"];
const kindName = (kind?: Kind) => t(`a.${kind ?? "all"}` as Key);
const choices = { when: ["any", "today", "week", "month", "year", "older"], big: ["any", "small", "medium", "large", "huge"] } as const;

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

const Thumb = ({ file, look }: { file: File; look: string }) => <span className={`app-tile is-${file.kind}`}>{file.picture ? <Photo of={file.picture} /> : <FileIcon of={file.kind} look={look} />}</span>;

type PaneProps = {
  rows: Row[]; mode: Mode; at: number; look: string; also?: number[]; found?: boolean; id?: string; hands?: Hands; choose?: (at: number) => void; label?: string;
  sort?: { by: Sort; down: boolean; set: (by: Sort) => void };
};

/** Smaller, larger and close, as each system draws them. */
export const WindowButtons = () => <span className="app-window-buttons" aria-hidden="true"><i /><i /><i><AppIcon of="close" /></i></span>;

/** The files, as a list, with details, or as a grid. */
function Pane({ rows, mode, at, look, also, found, id, hands, choose, label, sort }: PaneProps) {
  const list = useRef<HTMLDivElement>(null);
  // The chosen row stays in sight, without moving the page.
  useLayoutEffect(() => {
    const box = list.current, item = box?.querySelector<HTMLElement>(`[data-at="${at}"]`);
    if (!box) return;
    if (!item) box.scrollTop = 0;
    else if (item.offsetTop < box.scrollTop) box.scrollTop = at ? item.offsetTop : 0;
    else if (item.offsetTop + item.offsetHeight > box.scrollTop + box.clientHeight) box.scrollTop = item.offsetTop + item.offsetHeight - box.clientHeight;
  }, [at, rows]);
  const heads: [Key, Sort?][] = found ? [["a.name"], ["a.folder1"], ["a.date1"], ["a.size"]] : [["a.name", "name"], ["a.date1", "date"], ["a.type", "type"], ["a.size", "size"]];
  return (
    <div className={`app-pane ${found ? "found" : mode}`}>
      {mode === "details" && (
        <div className="app-heads">
          {heads.map(([name, by]) => {
            const text = <>{t(name)}{by && by === sort?.by && <AppIcon of="down" className={`small ${sort.down ? "" : "turned"}`} />}</>;
            return by && sort ? <button key={name} type="button" tabIndex={-1} onClick={() => sort.set(by)}>{text}</button> : <span key={name}>{text}</span>;
          })}
        </div>
      )}
      <div
        ref={list} className="app-list" id={id} role={rows.length ? "listbox" : undefined} aria-label={rows.length ? label : undefined} tabIndex={hands && rows.length ? 0 : undefined}
        aria-activedescendant={hands && rows[at] ? `${id}${at}` : undefined} onKeyDown={hands && ((event) => { if (event.target === event.currentTarget) hands.keys(event, false); })}
      >
        {rows.map((row, i) => {
          const { file } = row, isNew = file.group && file.group !== rows[i - 1]?.file.group;
          return (
            <Fragment key={file.to ?? pathOf(file)}>
              {isNew && <div className="app-group" role="presentation">{t(file.group!)}<span>{rows.filter((other) => other.file.group === file.group).length}</span></div>}
              <div
                id={id && `${id}${i}`} data-at={i} role="option" aria-selected={i === at || !!also?.includes(i)} className="app-row"
                onClick={() => choose?.(i)} onDoubleClick={() => hands?.open(file)} onPointerUp={(event) => { if (event.pointerType === "touch" && (i === at || file.kind === "folder")) hands?.open(file); }}
              >
                <Thumb file={file} look={look} />
                <span className="app-name"><span><Name row={row} /></span>{file.note && <small>{file.note}</small>}</span>
                {mode === "details" && (
                  <>
                    {found && <small className="app-where">{file.folder.replaceAll("/", " › ") || nameOf(OWN)}</small>}
                    <small className="app-date">{dateText(file)}</small>
                    {!found && <small className="app-type">{kindText(file)}</small>}
                    <small className="app-size">{file.kind !== "folder" && sizeText(file.size)}</small>
                  </>
                )}
              </div>
            </Fragment>
          );
        })}
      </div>
    </div>
  );
}

/** Each folder on the way next to the one before it. */
function Columns({ view, hands, id, look }: { view: View; hands?: Hands; id: string; look: string }) {
  const folder = folderOf(view), { rows } = rowsOf(view), row = rows[view.at] as Row | undefined;
  const before = above(folder) === HOME || folder === OWN ? undefined : above(folder);
  const next = row?.file.kind === "folder" ? placeOf(row.file) : undefined;
  const beside = before === undefined ? [] : sorted(inFolder(before));
  return (
    <div className="app-columns">
      {before !== undefined && <Pane key={`before ${before}`} rows={beside} mode="columns" look={look} at={beside.findIndex(({ file }) => pathOf(file) === folder)} choose={(i) => { const { file } = beside[i]; if (file.kind === "folder") hands?.change(goTo(view, pathOf(file))); }} />}
      <Pane rows={rows} mode="columns" at={view.at} id={id} hands={hands} look={look} label={t("a.results")} choose={(at) => hands?.change({ at, quick: false })} />
      {next !== undefined ? <Pane rows={sorted(inFolder(next))} mode="columns" at={-1} look={look} choose={() => hands?.change(goTo(view, next))} /> : <div className="app-pane app-blank" />}
    </div>
  );
}

/** What is in the chosen file, and where the words are in it. */
function Content({ file, look, words = "" }: { file: File; look: string; words?: string }) {
  const found = words.trim().length > 2 ? excerpt(file, words) : undefined;
  const around = found && <p className="app-found">… {found.before}<mark>{found.found}</mark>{found.after} …</p>;
  if (file.picture) return <><Photo of={file.picture} />{around}</>;
  if (found) return around;
  return file.text ? <pre>{file.text}</pre> : <span className="app-large"><FileIcon of={file.kind} look={look} /></span>;
}

type Item = { name: string; on?: boolean; run?: () => void; line?: boolean; hot?: string };
type Props = {
  view: View; hands?: Hands; look?: string;
  /** Something that lies over the window: a question, a menu. */
  over?: ReactNode;
};

/** The window of OddExplorer, drawn like the real one, with files that nobody has. */
export default function AppWindow({ view, hands, look = "windows", over }: Props) {
  const id = useId();
  const { query, wide, filters, at, menu, hot, note, other, typed } = view;
  const folder = folderOf(view), mode = modeOf(view), searching = isSearch(view), isHome = folder === HOME;
  const { rows, close } = rowsOf(view), row = rows[at] as Row | undefined;
  const change = (part: Partial<View>) => hands?.change(part);
  const is = (name: string, on = false) => `${on ? "on" : ""} ${hot === name ? "hot" : ""}`;
  const set = (part: Partial<Filters>) => change({ filters: { ...filters, ...part }, at: -1, menu: undefined });
  const split = () => change({ other: other === undefined ? "Backup" : undefined, menu: undefined });
  const title = (place: string) => nameOf(place, look);

  const list = (kind: Menu, items: Item[]) => menu === kind && <Choices items={items} hot={hot} live={!!hands} close={() => change({ menu: undefined })} />;
  const toggle = (kind: Menu) => () => change({ menu: menu === kind ? undefined : kind });
  const chip = (kind: "kind" | "when" | "big", name: string, on: boolean, items: Item[]) => (
    <span className={`app-place at-${kind}`}>
      <button type="button" className={`app-chip ${is(kind, on)}`} aria-haspopup="menu" aria-expanded={menu === kind} onClick={toggle(kind)}>{name}<AppIcon of="down" className="small" /></button>
      {list(kind, items)}
    </span>
  );
  const tool = (kind: "view" | "sort" | "more", name: Key, icon: IconName, items: Item[], disabled = false) => (
    <span className={`app-place at-${kind}`}>
      <button type="button" className={`app-press ${is(kind, menu === kind)}`} aria-label={t(name)} title={hands && t(name)} aria-haspopup="menu" aria-expanded={menu === kind} disabled={disabled} onClick={toggle(kind)}><AppIcon of={icon} /></button>
      {list(kind, items)}
    </span>
  );
  const order = searching ? view.foundBy : view.sort;
  const sortBy = (by: Sort) => change({ [searching ? "foundBy" : "sort"]: by, down: order === by && !view.down, menu: undefined, at: -1 });
  const only = (name: Key): Item => ({ name: t(name), run: () => change({ menu: undefined, note: t("d.only", { name: t(name) }) }) });

  const chosen = row ? 1 + (view.also?.length ?? 0) : 0;
  const weight = row ? [at, ...(view.also ?? [])].reduce((sum, i) => sum + (rows[i]?.file.size ?? 0), 0) : 0;
  const count = searching ? (!rows.length ? "" : close ? t("a.close") : rows.length === 1 ? t("a.one") : t("a.count", { n: rows.length.toLocaleString(language) }))
    : isHome ? "" : rows.length === 1 ? t("a.oneItem") : t("a.items", { n: rows.length.toLocaleString(language) });
  const status = [count, chosen > 0 && [t("a.chosen", { n: chosen }), weight > 0 && sizeText(weight)].filter(Boolean).join(", ")].filter(Boolean);
  const hint = isHome ? t("a.search") : t("a.searchIn", { name: title(folder) });

  const line = (place: string, icon: IconName, full?: number) => (
    <button key={place} type="button" className={`${is(place || "Ada", place === folder && !searching)} ${full ? "drive" : ""}`} aria-current={place === folder && !searching ? "true" : undefined} onClick={() => change(goTo(view, place))}>
      <AppIcon of={icon} /><span>{title(place)}{full && <i className={full > 0.9 ? "full" : ""}><i style={{ width: `${full * 100}%` }} /></i>}</span>
    </button>
  );

  return (
    <div className={`app ${look}`} inert={!hands} dir="ltr">
      <div className="app-top">
        <div className="app-tabs" role="group" aria-label={t("a.tabs")}>
          {view.tabs.map((item, i) => {
            const name = i === view.tab && searching ? `“${query.trim()}”` : title(item);
            return (
              <span key={i} className={`app-tab ${is(`tab-${i}`, i === view.tab)}`}>
                <button type="button" aria-pressed={i === view.tab} onClick={() => change({ ...noSearch, tab: i, past: [], next: [] })}>{name}</button>
                {view.tabs.length > 1 && i === view.tab && <button type="button" className="app-shut" aria-label={`${t("a.closeTab")}: ${name}`} onClick={() => change({ ...noSearch, tabs: view.tabs.filter((_, n) => n !== i), tab: Math.max(0, i - 1), past: [], next: [] })}><AppIcon of="close" /></button>}
              </span>
            );
          })}
          <button type="button" className={`app-press ${is("new")}`} aria-label={t("a.newTab")} onClick={() => { if (view.tabs.length < 4) change({ ...noSearch, tabs: [...view.tabs, HOME], tab: view.tabs.length, past: [], next: [] }); }}><AppIcon of="add" /></button>
        </div>
        <WindowButtons />
      </div>

      <div className="app-bar">
        <div className="app-go">
          <button type="button" className="app-press" aria-label={t("a.back")} disabled={!view.past.length && !searching} onClick={() => change(goBack(view))}><AppIcon of="back" /></button>
          <button type="button" className="app-press app-forward" aria-label={t("a.forward")} disabled={!view.next.length} onClick={() => change(goForward(view))}><AppIcon of="forward" /></button>
          <button type="button" className={`app-press ${is("up")}`} aria-label={t("a.up")} disabled={isHome} onClick={() => change(goTo(view, above(folder)))}><AppIcon of="up" /></button>
        </div>
        <div className={`app-address ${typed === undefined ? "" : "typing"}`} role="group" aria-label={t("a.address")}>
          {typed !== undefined ? <span className="app-typed">{typed}<i className="app-line" /></span>
            : wayTo(folder).map((place, i) => <span key={place}><button type="button" className={is(`way-${i}`)} onClick={() => change(goTo(view, place))}>{title(place)}</button>{!isHome && <AppIcon of="right" className="small" />}</span>)}
        </div>
        <div className={`app-search ${query && (!hands || hands.alone) ? "focus" : ""}`}>
          <AppIcon of="search" />
          <div>
            {hands ? (
              <input
                ref={hands.box} type="text" role="combobox" aria-expanded={searching && rows.length > 0} aria-controls={`${id}list`} aria-autocomplete="list" aria-label={t("d.label")}
                aria-activedescendant={searching && row && !hands.alone ? `${id}list${at}` : undefined} autoComplete="off" autoCapitalize="none" spellCheck={false} enterKeyHint="go"
                placeholder={hint} value={query} onFocus={() => change({})}
                onChange={(event) => change(event.target.value.trim() ? { query: event.target.value, at: -1, menu: undefined, quick: false } : { ...noSearch, query: event.target.value })} onKeyDown={(event) => hands.keys(event, true)}
              />
            ) : <span className={query ? "" : "app-hint"}>{query || hint}</span>}
            {(!hands || hands.alone) && query && <span className="app-caret" aria-hidden="true"><span>{query}</span><i className="app-line" /></span>}
          </div>
          {query && <button type="button" className="app-press" aria-label={t("a.clear")} onClick={() => { change(noSearch); hands?.box.current?.focus(); }}><AppIcon of="close" /></button>}
        </div>
        <div className="app-tools">
          {tool("view", "a.view", mode, modes.filter((item) => !searching || item !== "columns").map((item) => ({ name: t(`a.mode.${item}`), hot: item, on: item === mode, run: () => change({ ...(searching ? { foundAs: item } : { modes: { ...view.modes, [folder]: item } }), menu: undefined }) })), isHome && !searching)}
          {tool("sort", "a.sort", "sort", [...sorts.map((by) => ({ name: t(({ name: "a.name", date: "a.date1", type: "a.type", size: "a.size" } as const)[by]), on: order === by, run: () => sortBy(by) })), { name: t("a.turned"), on: view.down, line: true, run: () => change({ down: !view.down, menu: undefined }) }], isHome && !searching)}
          <button type="button" className={`app-press app-split ${is("split", other !== undefined)}`} aria-label={t("a.split")} title={hands && t("a.split")} aria-pressed={other !== undefined} onClick={split}><AppIcon of={look.startsWith("windows") ? "half" : "split"} /></button>
          <button type="button" className={`app-press app-pane-button ${is("pane", view.preview)}`} aria-label={t("a.preview")} title={hands && t("a.preview")} aria-pressed={view.preview} onClick={() => change({ preview: !view.preview })}><AppIcon of="pane" /></button>
          {tool("more", "a.more", "more", [only("a.newFolder"), { name: t(other === undefined ? "a.split" : "a.one1"), line: true, run: split }, { name: t("a.preview"), on: view.preview, run: () => change({ preview: !view.preview, menu: undefined }) }, { ...only("a.large"), line: true }, only("a.duplicates"), { ...only("a.settings"), line: true }])}
        </div>
      </div>

      <div className="app-main">
        <nav className="app-side" aria-label={t("a.places")}>
          {line(HOME, "home")}
          <small>{t("a.favorites")}</small>
          {standard.map((place, i) => line(place, ownIcons[i]))}
          {line(BIN, "delete")}
          <small>{t("a.drives")}</small>
          {drives.map(([place, full]) => line(place, place === "Camera card" ? "usb" : "disk", full))}
          <small>{t("a.cloud")}</small>
          {line("Nextcloud", "cloud")}
          <small>{t("a.network")}</small>
          {line("Studio", "network")}
        </nav>
        <div className="app-files">
          {searching && (
            <div className="app-filters">
              {!isHome && (
                <>
                  <button type="button" className={`app-chip ${is("here", !wide)}`} aria-pressed={!wide} onClick={() => change({ wide: false, at: -1 })}>{title(folder)}</button>
                  <button type="button" className={`app-chip ${is("everywhere", wide)}`} aria-pressed={wide} onClick={() => change({ wide: true, at: -1 })}>{t("a.everywhere")}</button>
                  <i />
                </>
              )}
              {chip("kind", filters.kind ? kindName(filters.kind) : t("a.type"), !!filters.kind, kinds.map((kind) => ({ name: kindName(kind), hot: kind, on: filters.kind === kind, run: () => set({ kind }) })))}
              {chip("when", filters.when === "any" ? t("a.date") : t(`a.when.${filters.when}`), filters.when !== "any", choices.when.map((when) => ({ name: t(`a.when.${when}`), on: filters.when === when, run: () => set({ when }) })))}
              {chip("big", filters.big === "any" ? t("a.size") : t(`a.big.${filters.big}`), filters.big !== "any", choices.big.map((big) => ({ name: t(`a.big.${big}`), on: filters.big === big, run: () => set({ big }) })))}
              <button type="button" className={`app-chip ${is("inside", !!filters.inside)}`} aria-pressed={!!filters.inside} onClick={() => set({ inside: !filters.inside })}>{t("a.inside")}</button>
            </div>
          )}
          <div className="app-sides">
            <div className="app-one">
              {other !== undefined && !searching && <div className="app-side-name"><b>{title(folder)}</b>{hands && <button type="button" className="app-press" aria-label={`${t("a.closeSide")}: ${title(folder)}`} onClick={() => change({ ...goTo(view, other), other: undefined })}><AppIcon of="close" /></button>}</div>}
              {!rows.length ? <div className="app-empty"><strong>{t(searching ? "a.nothing" : "a.empty")}</strong>{searching && <p>{t("a.nothing.d")}</p>}</div>
                : mode === "columns" ? <Columns view={view} hands={hands} id={`${id}list`} look={look} />
                : <Pane rows={rows} mode={mode} at={at} also={view.also} found={searching} id={`${id}list`} hands={hands} look={look} choose={(i) => change({ at: i, quick: false, also: undefined })} label={hands ? t("d.list") : t("a.results")} sort={isHome || searching ? undefined : { by: view.sort, down: view.down, set: sortBy }} />}
            </div>
            {other !== undefined && !searching && (
              <div className="app-other">
                <div className="app-side-name">{title(other)}{hands && <button type="button" className="app-press" aria-label={`${t("a.closeSide")}: ${title(other)}`} onClick={split}><AppIcon of="close" /></button>}</div>
                <Pane rows={sorted(inFolder(other))} mode="details" at={-1} look={look} />
              </div>
            )}
          </div>
        </div>
        {view.preview && (
          <div className="app-preview">
            {row && (
              <>
                <div className="app-frame"><Content file={row.file} look={look} words={filters.inside ? query : ""} /></div>
                <div className="app-facts">
                  <strong>{row.file.name}</strong>
                  <dl>
                    <dt>{t("a.type")}</dt><dd>{kindText(row.file)}</dd>
                    {row.file.note ? <><dt>{t("a.room")}</dt><dd>{row.file.note}</dd></> : row.file.kind !== "folder" || sizeIn(placeOf(row.file)) > 0 ? <><dt>{t("a.size")}</dt><dd>{sizeText(row.file.kind === "folder" ? sizeIn(placeOf(row.file)) : row.file.size)}</dd></> : null}
                    {!row.file.group && <><dt>{t("a.date1")}</dt><dd>{wholeDate(row.file)}</dd></>}
                  </dl>
                </div>
              </>
            )}
          </div>
        )}
      </div>

      <div className="app-foot">
        {status.map((part) => <span key={String(part)}>{part}</span>)}
        <span role={hands && !hands.alone ? "status" : undefined} className="app-said">{note}</span>
        {view.undo && <span className={`app-undo ${hot === "undo" ? "hot" : ""}`}>{t("a.undo")}</span>}
      </div>
      {view.quick && row && (
        <div className="app-over" onClick={() => change({ quick: false })}>
          <div className="app-quick" onClick={(event) => event.stopPropagation()}>
            <div>
              <span><strong>{row.file.name}</strong><small>{kindText(row.file)}{row.file.kind !== "folder" && <span>{sizeText(row.file.size)}</span>}<span className="app-changed">{t("a.changed", { date: wholeDate(row.file) })}</span></small></span>
              <button type="button" className="app-answer" onClick={() => hands?.open(row.file)}>{t("a.open")}</button>
              <button type="button" className="app-press" aria-label={t("a.closeIt")} onClick={() => change({ quick: false })}><AppIcon of="close" /></button>
            </div>
            <div className="app-frame"><Content file={row.file} look={look} /></div>
          </div>
        </div>
      )}
      {over}
    </div>
  );
}

/** A menu that opens from a button. The arrow keys go through it, and Escape goes back. */
function Choices({ items, hot, live, close }: { items: Item[]; hot?: string; live: boolean; close: () => void }) {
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
      {items.map((item) => (
        <button key={item.name} type="button" tabIndex={-1} role={item.on === undefined ? "menuitem" : "menuitemradio"} aria-checked={item.on} className={`${item.line ? "line" : ""} ${hot && (hot === item.hot || hot === item.name) ? "hot" : ""}`} onClick={() => { back(); item.run?.(); }}>
          <AppIcon of="check" className={item.on ? "" : "off"} />{item.name}
        </button>
      ))}
    </div>
  );
}
