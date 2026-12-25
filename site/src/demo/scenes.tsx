import type { ReactNode } from "react";
import type { AppIcon as IconName } from "../components/appIcons";
import { Play } from "./Play";
import AppWindow, { WindowButtons } from "./AppWindow";
import { AppIcon, Photo } from "./Drawings";
import { look } from "./ExplorerDemo";
import { files, HOME, inFolder, pathOf, roots, sizeIn } from "./files";
import { film, grow, type Step } from "./film";
import { noFilters } from "./search";
import { sorted, start, type View } from "./view";
import { dateText, sizeText, wholeDate } from "./words";
import { language, t, type Key } from "../i18n";

export type SceneProps = { playing: boolean };
const lake = "Pictures/2026 Lake trip", taxes = "Documents/Taxes";
const get = (path: string) => files.find((file) => pathOf(file) === path)!;
const type = (words: string): Step<View> => ({ type: words, into: "query", also: { at: -1 } });

/** A scene of the window itself, and maybe something that lies over it. */
function scene<T extends object>(from: T, steps: Step<T>[], draw: (now: T) => ReactNode) {
  const whole = film(from, steps);
  return ({ playing }: SceneProps) => <Play film={whole} playing={playing} draw={draw} />;
}
const window = (from: Partial<View>, steps: Step<View>[]) => scene<View>({ ...start, ...from }, steps, (view) => <AppWindow view={view} look={look} />);

const Panel = ({ className = "", children }: { className?: string; children: ReactNode }) => <div className={`app-panel ${className}`}>{children}</div>;
const Bar = ({ part }: { part: number }) => <div className="app-progress"><i style={{ width: `${Math.min(1, part) * 100}%` }} /></div>;
const button = (name: Key, main = false, hot = false) => <span className={`${main ? "app-open" : "app-answer"} ${hot ? "hot" : ""}`}>{t(name)}</span>;

type Copy = { done: number; step: "copy" | "paused" | "ask" | "check" | "end"; hot?: string; waits?: boolean };
const copyView: View = { ...start, tabs: ["Pictures"], other: "Backup", preview: false };
const photo = get(`${lake}/IMG_4821.jpg`);
/** The answers stand in the order that the system has. */
const Answers = ({ children }: { children: ReactNode }) => <div className="app-answers">{children}</div>;
const copying = (steps: Step<Copy>[], from: Copy = { done: 0.08, step: "copy" }) => scene<Copy>(from, steps, ({ done, step, hot, waits }) => (
  <AppWindow view={step === "end" ? { ...copyView, note: t("a.copied", { n: 213, place: "Backup" }), undo: true } : copyView} look={look} over={step === "ask" ? (
    <div className="app-over">
      <Panel className="wide">
        <strong>{t("a.exists", { name: photo.name, place: "Backup" })}</strong>
        <div className="app-both">
          <div><small>{t("a.brought")}</small><b>{wholeDate(photo)}, {t("a.newer")}</b><b>{sizeText(photo.size)}, {t("a.larger")}</b></div>
          <div><small>{t("a.there")}</small><span>{wholeDate({ ...photo, hours: photo.hours + 50 })}</span><span>{sizeText(photo.size * 0.7)}</span></div>
        </div>
        <span className="app-check"><i />{t("a.rest", { n: 4 })}</span>
        <Answers>{button("a.both", true, hot === "both")}{button("a.replace", false, hot === "replace")}{button("a.skip")}</Answers>
      </Panel>
    </div>
  ) : (
    <Panel className="corner">
      {step === "end" ? (
        <>
          <div className="app-row-of"><span>{t("a.failed")}</span><AppIcon of="close" /></div>
          <div className="app-problem"><b>Harbour.mov</b><small>{t("a.locked")}</small></div>
          <div>{button("a.again", false, hot === "again")}</div>
        </>
      ) : (
        <>
          <div className="app-row-of"><span>{t("a.copying", { n: 214, place: "Backup" })}</span><AppIcon of={step === "paused" ? "play" : "pause"} className={hot === "pause" ? "hot" : ""} /><AppIcon of="close" /></div>
          <Bar part={done} />
          <small className="app-left">{step === "paused" ? t("a.paused") : step === "check" ? t("a.checking") : `${t("a.of", { done: `${(done * 3.4).toLocaleString(language, { minimumFractionDigits: 1, maximumFractionDigits: 1 })} GB`, all: "3.4 GB" })}`}{step === "copy" && <span>{t(done > 0.6 ? "a.left1" : "a.left2")}</span>}</small>
          {waits && <><div className="app-row-of next"><span>{t("a.moving", { n: 2, place: "Backup" })}</span><AppIcon of="close" /></div><Bar part={0} /><small>{t("a.waiting")}</small></>}
        </>
      )}
    </Panel>
  )} />
));

type Batch = { find: string; put: string; field: "find" | "put"; done?: boolean };
const photos = sorted(inFolder(lake)).map(({ file }) => file), numbered = photos.filter((file) => file.name.startsWith("IMG"));
const Rename = scene<Batch>({ find: "", put: "", field: "find" }, [
  { wait: 900 }, { type: "IMG_", into: "find" }, { wait: 500 }, { set: { field: "put" } }, { type: "Lake trip ", into: "put" }, { still: true }, { wait: 2000 }, { set: { done: true } }, { wait: 1500 },
], ({ find, put, field, done }) => {
  const count = find && put ? numbered.length : 0;
  return (
    <AppWindow view={{ ...start, tabs: [lake], at: 0, also: [1, 2] }} look={look} over={
      <div className="app-over">
        <Panel className="rename">
          <strong>{t("a.batch", { n: numbered.length })}</strong>
          <div className="app-batch">
            <div className="app-rules">
              {(["find", "put"] as const).map((name) => <label key={name}><small>{t(name === "find" ? "a.replaceWord" : "a.with")}</small><span className={`app-field ${field === name ? "on" : ""}`}>{name === "find" ? find : put}{field === name && <i className="app-line" />}</span></label>)}
              {(["a.capitalsCount", "a.regex"] as const).map((name) => <span key={name} className="app-check"><i />{t(name)}</span>)}
              {(["a.front", "a.end"] as const).map((name) => <label key={name}><small>{t(name)}</small><span className="app-field" /></label>)}
              <label><small>{t("a.capitals")}</small><span className="app-field">{t("a.asTheyAre")}<AppIcon of="down" className="small" /></span></label>
              <span className="app-check"><i />{t("a.number")}</span>
            </div>
            <ul className="app-names">
              {numbered.map((file) => {
                const name = find && file.name.startsWith(find) ? put + file.name.slice(find.length) : file.name;
                return <li key={file.name}><span>{file.name}</span><AppIcon of="right" className="small" /><span className={name === file.name ? "same" : ""}>{name}</span></li>;
              })}
            </ul>
          </div>
          <div className="app-row-of"><small>{t(count ? "a.getNames" : "a.noNames", { n: count })}</small><Answers>{button("a.rename", true, done)}{button("a.cancel")}</Answers></div>
        </Panel>
      </div>
    } />
  );
});

/** The window that shows what takes the most room. */
const Space = ({ page, hot, about, children, ready = true }: { page: "large" | "folders" | "duplicates"; hot?: string; about: string; children: ReactNode; ready?: boolean }) => (
  <div className={`app ${look} app-space`} inert>
    <div className="app-title"><span>{t("a.space")}</span><WindowButtons /></div>
    <div className="app-pages">{(["large", "folders", "duplicates"] as const).map((name) => <span key={name} className={`app-chip ${name === page ? "on" : ""} ${name === hot ? "hot" : ""}`}>{t(name === "folders" ? "a.largeFolders" : `a.${name}`)}</span>)}<span className="app-answer">{t("a.everywhere")}</span></div>
    <div className="app-space-list">{children}</div>
    <div className="app-row-of"><small>{about}</small><span className={`app-answer ${ready ? "" : "off"}`}>{t("a.delete")}</span></div>
  </div>
);
const large = files.filter((file) => file.kind !== "folder" && pathOf(file).split("/")[0] !== "Backup").sort((a, b) => b.size - a.size).slice(0, 9);
const folders = files.filter((file) => file.kind === "folder" && !roots.includes(pathOf(file).split("/")[0])).map((file) => ({ ...file, size: sizeIn(pathOf(file)) })).sort((a, b) => b.size - a.size).slice(0, 9);
const Sizes = scene<{ at: number; page: "large" | "folders"; hot?: string }>({ at: 0, page: "large" }, [{ wait: 1100 }, { set: { at: 1 } }, { still: true }, { wait: 800 }, { set: { hot: "folders" } }, { wait: 450 }, { set: { page: "folders", hot: undefined, at: 0 } }, { wait: 2000 }], ({ at, page, hot }) => {
  const rows = page === "large" ? large : folders;
  return (
    <Space page={page} hot={hot} about={page === "large" ? t("a.take", { n: rows.length, size: sizeText(rows.reduce((sum, file) => sum + file.size, 0)) }) : t("a.each")}>
      {rows.map((file, i) => <div key={pathOf(file)} className={`app-big ${i === at ? "on" : ""}`}><span className="app-tile">{file.picture ? <Photo of={file.picture} /> : <AppIcon of={file.kind} />}</span><span><b>{file.name}</b><small>{file.folder.replaceAll("/", " › ") || t("a.own")}</small></span><small>{page === "large" && <>{dateText(file)}<br /></>}{sizeText(file.size)}</small></div>)}
    </Space>
  );
});

const copies = ["Downloads/Lake in the morning (1).png", `${lake}/Lake in the morning.png`].map(get);
const Duplicates = scene<{ picked: boolean; gone: boolean }>({ picked: false, gone: false }, [{ wait: 1500 }, { set: { picked: true } }, { still: true }, { wait: 1500 }, { set: { gone: true } }, { wait: 2000 }], ({ picked, gone }) => (
  <Space page="duplicates" ready={picked && !gone} about={gone ? t("a.noTwins") : t("a.twins", { size: sizeText(copies[0].size) })}>
    {!gone && <><strong>{t("a.copies", { n: 2, size: sizeText(copies[0].size) })}</strong>{copies.map((file, i) => <div key={pathOf(file)} className="app-big"><i className={picked && !i ? "app-box-on" : ""}>{picked && !i && <AppIcon of="check" />}</i><span><b>{file.name}</b><small>{file.folder.replaceAll("/", " › ")}</small></span><AppIcon of="folder" /></div>)}</>}
  </Space>
));

const mac = look === "mac";
type Action = [name: Key, key?: string, icon?: IconName, line?: boolean];
const actions: Action[] = [["a.open", mac ? "⌘↓" : "Enter", "open"], ["a.openWith"], ["a.quick", "Space"], ["a.cut", mac ? "⌘X" : "Ctrl+X", undefined, true], ["a.copy", mac ? "⌘C" : "Ctrl+C", "copy"], ["a.copyPath", mac ? "⇧⌘C" : "Ctrl+Shift+C"], ["a.rename", mac ? "Enter" : "F2", "rename", true], ["a.delete", mac ? "⌘⌫" : "Del", "delete"], ...(mac ? [] : [["a.properties", "Alt+Enter", undefined, true]] as Action[]), ...(look === "windows" ? [["a.fromWindows", undefined, "more"]] as Action[] : [])];
const under: Partial<Record<Key, string[]>> = { "a.openWith": ["Photos", "Paint", t("a.otherApp")], "a.fromWindows": ["Rotate right", "Print", "Share"] };
const Menu = scene<{ hot?: Key }>({}, [{ wait: 900 }, { set: { hot: "a.open" } }, { wait: 400 }, { set: { hot: "a.openWith" } }, { still: true }, { wait: 1700 }, ...(look === "windows" ? [{ set: { hot: "a.properties" as Key } }, { wait: 300 }, { set: { hot: "a.fromWindows" as Key } }] : []), { wait: 1700 }], ({ hot }) => (
  <AppWindow view={{ ...start, tabs: [lake], modes: { [lake]: "details" }, at: 3, preview: false }} look={look} over={
    <div className="app-context">
      <div className="app-menu">
        {actions.map(([name, key, icon, line]) => (
          <span key={name} className={`${name === hot ? "hot" : ""} ${line ? "line" : ""}`}>
            <AppIcon of={icon ?? "open"} className={icon ? "" : "off"} />{t(name)}<small>{under[name] ? "›" : key}</small>
            {name === hot && under[name] && <span className="app-menu second">{under[name].map((item) => <span key={item}>{item}</span>)}</span>}
          </span>
        ))}
      </div>
    </div>
  } />
));

const answers = ["Documents/Taxes/Invoice 2026-03 Lindner.txt", "Documents/Taxes/Invoice 2026-02 Lindner.txt", "Documents/Taxes/Invoices overview.csv"];
const Commands = scene<{ typed: string; lines: number }>({ typed: "", lines: 0 }, [{ wait: 700 }, { type: "oddex invoice --limit 3", into: "typed" }, { wait: 500 }, { set: { lines: 3 } }, { still: true }, { wait: 3200 }], ({ typed, lines }) => (
  <div className="app terminal" inert>
    <div className="app-top"><span className="app-title">Terminal</span></div>
    <pre><b>~ $ </b>{typed}{!lines && <i className="app-line" />}{"\n"}{answers.slice(0, lines).map((line) => `~/${line}\n`)}{lines > 0 && <><b>~ $ </b><i className="app-line" /></>}</pre>
  </div>
));

const Undo = scene<Partial<View>>({ at: 0, also: [1, 2] }, [{ wait: 1200 }, { set: { at: -1, also: undefined, gone: numbered.map((file) => file.name), note: t("a.deleted", { n: 3 }), undo: true } }, { still: true }, { wait: 1800 }, { set: { hot: "undo" } }, { wait: 500 }, { set: { gone: undefined, note: t("a.undone"), undo: undefined, hot: undefined } }, { wait: 1900 }], (view) => (
  <AppWindow view={{ ...start, tabs: [lake], ...view }} look={look} />
));

/** The same window as each system draws it, in dark and light. */
const three = [["windows", "dark"], ["mac", "light"], ["linux", "dark"]] as const;
export const ThreeLooks = () => <div className="app-three">{three.map(([system, shade]) => <AppWindow key={system} view={{ ...start, tabs: ["Pictures"], at: 0, preview: false }} look={`${system} ${shade}`} />)}</div>;

export const scenes: Record<string, (props: SceneProps) => ReactNode> = {
  tabs: window({ tabs: ["Documents", lake, "Downloads"], preview: true }, [{ wait: 1600 }, { set: { tab: 1, at: 0 } }, { still: true }, { wait: 1800 }, { set: { tab: 2, at: -1 } }, { wait: 1600 }]),
  panes: window({ tabs: ["Pictures"], preview: false }, [{ wait: 900 }, { set: { hot: "split" } }, { wait: 500 }, { set: { hot: undefined, other: "Backup" } }, { still: true }, { wait: 1300 }, { set: { at: 0 } }, { wait: 700 }, { set: { at: 1 } }, { wait: 1500 }]),
  address: window({ tabs: ["Projects/weather-station/src"] }, [{ wait: 1300 }, { set: { hot: "way-1" } }, { wait: 500 }, { set: { hot: undefined, tabs: ["Projects"] } }, { wait: 1200 }, { set: { typed: "" } }, { wait: 300 }, { type: "Documents/Taxes", into: "typed" }, { still: true }, { wait: 500 }, { set: { typed: undefined, tabs: [taxes] } }, { wait: 1500 }]),
  sidebar: window({ tabs: ["Downloads"] }, [{ wait: 1100 }, ...["Pictures", "Backup", HOME, "Studio"].flatMap((place): Step<View>[] => [{ set: { hot: place } }, { wait: 350 }, { set: { hot: undefined, tabs: [place] } }, ...(place === HOME ? [{ still: true } as const] : []), { wait: 1150 }])]),
  views: window({ tabs: [lake], preview: true, modes: { [lake]: "list" }, at: 1 }, (["details", "grid", "columns", "list"] as const).flatMap((mode): Step<View>[] => [{ wait: 1000 }, { set: { menu: "view" } }, { wait: 300 }, { set: { hot: mode } }, { wait: 350 }, { set: { hot: undefined, menu: undefined, modes: { [lake]: mode } } }, ...(mode === "grid" ? [{ still: true } as const] : [])])),
  quick: window({ tabs: [lake], preview: false }, [{ wait: 900 }, { set: { at: 4 } }, { wait: 500 }, { set: { quick: true } }, { still: true }, { wait: 1500 }, { set: { at: 3 } }, { wait: 1300 }, { set: { at: 0 } }, { wait: 1300 }, { set: { quick: false } }]),
  typing: window({}, [{ wait: 700 }, type("invoice"), { wait: 1300 }, { set: { hot: "everywhere" } }, { wait: 450 }, { set: { wide: true, hot: undefined } }, { still: true }, { wait: 2000 }]),
  typos: window({ tabs: [HOME] }, [{ wait: 700 }, type("invocie"), { still: true }, { wait: 1900 }, { set: { query: "" } }, { wait: 300 }, type("trip lake"), { wait: 1900 }]),
  filters: window({ tabs: [HOME], query: "lake" }, [{ wait: 1100 }, { set: { menu: "kind" } }, { wait: 400 }, { set: { hot: "picture" } }, { wait: 450 }, { set: { hot: undefined, menu: undefined, filters: { ...noFilters, kind: "picture" } } }, { wait: 1500 }, { set: { query: "", filters: noFilters } }, { wait: 300 }, type("size:>100mb"), { still: true }, { wait: 1900 }]),
  inside: window({ tabs: [HOME], preview: true }, [{ wait: 800 }, type("deposit"), { wait: 600 }, { set: { hot: "inside" } }, { wait: 400 }, { set: { hot: undefined, filters: { ...noFilters, inside: true } } }, { wait: 500 }, { set: { at: 0 } }, { still: true }, { wait: 2100 }, { set: { query: "", at: -1 } }, { wait: 300 }, type("harbour"), { set: { at: 1 } }, { wait: 1900 }]),
  queue: copying([...grow<Copy>("done", 0.08, 0.42, 9, 170), { still: true }, { set: { hot: "pause" } }, { wait: 350 }, { set: { step: "paused", hot: undefined } }, { wait: 1500 }, { set: { hot: "pause" } }, { wait: 350 }, { set: { step: "copy", hot: undefined } }, ...grow<Copy>("done", 0.42, 0.95, 12, 150)], { done: 0.08, step: "copy", waits: true }),
  exists: copying([{ wait: 700 }, { set: { step: "ask" } }, { still: true }, { wait: 1700 }, { set: { hot: "both" } }, { wait: 700 }, { set: { step: "copy", hot: undefined } }, ...grow<Copy>("done", 0.4, 0.7, 7, 170)], { done: 0.4, step: "copy" }),
  checked: copying([{ wait: 500 }, ...grow<Copy>("done", 0.4, 1, 9, 130), { set: { step: "check" } }, { wait: 1100 }, { set: { step: "end" } }, { still: true }, { wait: 2600 }], { done: 0.4, step: "copy" }),
  undo: Undo, rename: Rename, sizes: Sizes, duplicates: Duplicates, menu: Menu, commands: Commands,
  looks: () => <ThreeLooks />,
};
