import { type CSSProperties, type ReactNode } from "react";
import { Play } from "./Play";
import AppWindow, { Pane, WindowButtons } from "./AppWindow";
import { AppIcon, Photo } from "./Drawings";
import { look } from "./ExplorerDemo";
import { files, inFolder, pathOf, sizeIn, type File } from "./files";
import { film, grow, type Step } from "./film";
import { noFilters } from "./search";
import { start, type View } from "./view";
import { sizeText } from "./words";
import { t, type Key } from "../i18n";

export type SceneProps = { playing: boolean };
const lake = "Pictures/2026 Lake trip", taxes = "Documents/Taxes";
const get = (path: string) => files.find((file) => pathOf(file) === path)!;
const type = (words: string): Step<View> => ({ type: words, into: "query", also: { at: 0 } });
const plain = (paths: File[]) => paths.map((file) => ({ file, matches: [] as [number, number][] }));

/** A scene of the window itself, and maybe something that lies over it. */
function scene<T extends object>(from: T, steps: Step<T>[], draw: (now: T) => ReactNode) {
  const whole = film(from, steps);
  return ({ playing }: SceneProps) => <Play film={whole} playing={playing} draw={draw} />;
}
const window = (from: Partial<View>, steps: Step<View>[]) => scene<View>({ ...start, ...from }, steps, (view) => <AppWindow view={view} look={look} />);

const Panel = ({ className = "", children }: { className?: string; children: ReactNode }) => <div className={`app-panel ${className}`}>{children}</div>;
const Bar = ({ part }: { part: number }) => <div className="app-progress"><i style={{ width: `${Math.min(1, part) * 100}%` }} /></div>;
const button = (name: Key, main = false, hot = false) => <span className={`${main ? "app-open" : "app-answer"} ${hot ? "hot" : ""}`}>{t(name)}</span>;

type Copy = { done: number; step: "copy" | "paused" | "ask" | "check" | "end"; hot?: string };
const copyView: View = { ...start, tabs: ["Pictures"], other: "Backup", preview: false, modes: { Pictures: "list" } };
const copying = (steps: Step<Copy>[], from: Copy = { done: 0.08, step: "copy" }) => scene<Copy>(from, steps, ({ done, step, hot }) => (
  <AppWindow view={copyView} look={look} over={step === "ask" ? (
    <div className="app-over">
      <Panel className="wide">
        <strong>{t("a.exists", { name: "IMG_4821.jpg" })}</strong>
        <div className="app-both">
          {(["a.newer", "a.older"] as const).map((name, i) => <div key={name}><Photo of={i ? "boat" : "meadow"} /><b>{t(name)}</b><small>{sizeText(get(`${lake}/IMG_4821.jpg`).size * (i ? 0.7 : 1))}</small></div>)}
        </div>
        <span className="app-check"><i />{t("a.rest")}</span>
        <div className="app-answers">{button("a.replace", false, hot === "replace")}{button("a.both", true, hot === "both")}{button("a.skip", false, hot === "skip")}</div>
      </Panel>
    </div>
  ) : (
    <Panel className="corner">
      {step === "end" ? (
        <>
          <strong><AppIcon of="check" />{t("a.checked", { n: 213 })}</strong><small>{t("a.missing")}</small>
          <div className="app-answers">{button("a.again", true, hot === "again")}{button("a.undo")}</div>
        </>
      ) : (
        <>
          <strong>{step === "check" ? t("a.checking") : t("a.copying", { n: 214, place: "Backup" })}</strong><Bar part={done} />
          <div className="app-row-of"><small>{step === "paused" ? t("a.paused") : t("a.waiting", { name: "Videos" })}</small>{button(step === "paused" ? "a.goOn" : "a.pause", false, hot === "pause")}</div>
        </>
      )}
    </Panel>
  )} />
));

type Batch = { find: string; put: string; field: "find" | "put"; done?: boolean };
const photos = inFolder(lake).filter((file) => file.name.startsWith("IMG"));
const Rename = scene<Batch>({ find: "", put: "", field: "find" }, [
  { wait: 900 }, { type: "IMG_", into: "find" }, { wait: 500 }, { set: { field: "put" } }, { type: "Lake trip ", into: "put" }, { still: true }, { wait: 2000 }, { set: { done: true } }, { wait: 1500 },
], ({ find, put, field, done }) => (
  <AppWindow view={{ ...start, tabs: [lake] }} look={look} over={
    <div className="app-over">
      <Panel className="wide">
        <strong>{t("a.batch", { n: photos.length })}</strong>
        <div className="app-fields">
          {(["find", "put"] as const).map((name) => <label key={name}><small>{t(name === "find" ? "a.replaceWord" : "a.with")}</small><span className={`app-field ${field === name ? "on" : ""}`}>{name === "find" ? find : put}{field === name && <i className="app-line" />}</span></label>)}
        </div>
        <ul className="app-names">
          {photos.map((file) => {
            const matches = find && file.name.startsWith(find);
            return <li key={file.name}><span>{file.name}</span><AppIcon of="forward" className="small" /><span>{matches ? <><mark>{put}</mark>{file.name.slice(find.length)}</> : file.name}</span></li>;
          })}
        </ul>
        <div className="app-answers">{button("a.rename", true, done)}{button("a.cancel")}</div>
      </Panel>
    </div>
  } />
));

const copies = ["Downloads/Lake in the morning (1).png", `${lake}/Lake in the morning.png`].map(get);
const Duplicates = scene<{ picked: boolean; gone: boolean }>({ picked: false, gone: false }, [{ wait: 1500 }, { set: { picked: true } }, { still: true }, { wait: 1500 }, { set: { gone: true } }, { wait: 2000 }], ({ picked, gone }) => (
  <AppWindow view={{ ...start, tabs: ["Pictures"] }} look={look} over={
    <div className="app-over">
      <Panel className="wide">
        <strong>{t("a.duplicates")}</strong>
        <small>{t("a.copies", { n: 2, size: sizeText(copies[0].size) })}</small>
        <ul className="app-twins">{copies.map((file, i) => <li key={pathOf(file)} className={gone && !i ? "gone" : ""}><i className={picked && !i ? "app-box-on" : ""}>{picked && !i && <AppIcon of="check" />}</i><span className="app-tile"><Photo of="lake" /></span><span><b>{file.name}</b><small>{file.folder.replaceAll("/", " › ")}</small></span></li>)}</ul>
        <div className="app-answers">{button("a.delete", picked, gone)}{button("a.cancel")}</div>
      </Panel>
    </div>
  } />
));

const large = files.filter((file) => file.kind !== "folder" && !file.folder.startsWith("Backup")).sort((a, b) => b.size - a.size).slice(0, 8);
const Sizes = scene<{ at: number }>({ at: 0 }, [{ wait: 1400 }, { set: { at: 1 } }, { wait: 900 }, { set: { at: 2 } }, { wait: 900 }, { set: { at: 0 } }, { wait: 1200 }], ({ at }) => (
  <div className={`app ${look} app-sizes`} inert>
    <div className="app-top"><span className="app-title">{t("a.sizes")}</span><WindowButtons /></div>
    <div className="app-shares">{["Videos", "Pictures", "Downloads", "Music", "Documents"].map((name) => <div key={name} style={{ "--part": sizeIn(name) } as CSSProperties}><b>{name}</b><small>{sizeText(sizeIn(name))}</small></div>)}</div>
    <div className="app-main"><Pane rows={plain(large)} mode="details" found at={at} sizes /></div>
  </div>
));

const actions: [Key, string?][] = [["a.open", "Enter"], ["a.openWith"], ["a.cut", "Ctrl+X"], ["a.copy", "Ctrl+C"], ["a.copyPath"], ["a.rename", "F2"], ["a.delete", "Del"], ["a.properties", "Alt+Enter"]];
const Menu = scene<{ hot: number }>({ hot: -1 }, [{ wait: 1000 }, { set: { hot: 0 } }, { wait: 500 }, { set: { hot: 1 } }, { still: true }, { wait: 2800 }], ({ hot }) => (
  <AppWindow view={{ ...start, tabs: [lake], modes: { [lake]: "details" }, at: 3 }} look={look} over={
    <div className="app-context">
      <div className="app-menu">{actions.map(([name, key], i) => <span key={name} className={i === hot ? "hot" : ""}>{t(name)}<small>{name === "a.openWith" ? "›" : look === "mac" ? "" : key}</small></span>)}</div>
      {hot === 1 && <div className="app-menu second">{["Photos", "Paint", "Browser"].map((name) => <span key={name}>{name}</span>)}</div>}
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

const Undo = scene<{ gone: boolean; hot?: boolean; back?: boolean }>({ gone: false }, [{ wait: 1100 }, { set: { gone: true } }, { still: true }, { wait: 1700 }, { set: { hot: true } }, { wait: 450 }, { set: { gone: false, hot: false, back: true } }, { wait: 2000 }], ({ gone, hot, back }) => (
  <AppWindow view={{ ...start, tabs: [gone ? "Documents/Recipes" : taxes], at: 0 }} look={look} over={(gone || back) && <Panel className="corner"><div className="app-row-of"><strong>{t(gone ? "a.moved" : "a.back3")}</strong>{gone && button("a.undo", true, hot)}</div></Panel>} />
));

/** The same window as each system draws it, in dark and light. */
const three = [["windows", "dark"], ["mac", "light"], ["linux", "dark"]] as const;
export const ThreeLooks = () => <div className="app-three">{three.map(([system, shade]) => <AppWindow key={system} view={{ ...start, tabs: ["Pictures"], preview: false }} look={`${system} ${shade}`} />)}</div>;

export const scenes: Record<string, (props: SceneProps) => ReactNode> = {
  tabs: window({ tabs: ["Documents", lake, "Downloads"] }, [{ wait: 1600 }, { set: { tab: 1 } }, { still: true }, { wait: 1800 }, { set: { tab: 2 } }, { wait: 1600 }]),
  panes: window({ tabs: ["Pictures"], modes: { Pictures: "list" }, preview: false }, [{ wait: 900 }, { set: { hot: "split" } }, { wait: 500 }, { set: { hot: undefined, other: "Backup" } }, { still: true }, { wait: 1300 }, { set: { at: 1 } }, { wait: 700 }, { set: { at: 2 } }, { wait: 1500 }]),
  address: window({ tabs: ["Projects/weather-station/src"] }, [{ wait: 1300 }, { set: { hot: "way-1" } }, { wait: 500 }, { set: { hot: undefined, tabs: ["Projects"] } }, { wait: 1200 }, { set: { typed: "" } }, { wait: 300 }, { type: "Documents/Taxes", into: "typed" }, { still: true }, { wait: 500 }, { set: { typed: undefined, tabs: [taxes] } }, { wait: 1500 }]),
  sidebar: window({ tabs: ["Downloads"] }, [{ wait: 1100 }, ...["Pictures", "Backup", "Studio", "Cloud"].flatMap((place): Step<View>[] => [{ set: { hot: place } }, { wait: 350 }, { set: { hot: undefined, tabs: [place] } }, ...(place === "Studio" ? [{ still: true } as const] : []), { wait: 1150 }])]),
  views: window({ tabs: [lake], modes: { [lake]: "list" } }, (["details", "grid", "columns", "list"] as const).flatMap((mode): Step<View>[] => [{ wait: 1300 }, { set: { hot: mode } }, { wait: 350 }, { set: { hot: undefined, modes: { [lake]: mode } } }, ...(mode === "grid" ? [{ still: true } as const] : [])])),
  quick: window({ tabs: [lake], modes: { [lake]: "grid" }, preview: false }, [{ wait: 900 }, { set: { at: 4 } }, { wait: 500 }, { set: { quick: true } }, { still: true }, { wait: 1500 }, { set: { at: 3 } }, { wait: 1300 }, { set: { at: 0 } }, { wait: 1300 }, { set: { quick: false } }]),
  typing: window({}, [{ wait: 700 }, type("ferry"), { wait: 1300 }, { set: { query: "" } }, { wait: 300 }, type("invoice"), { still: true }, { wait: 1900 }]),
  typos: window({}, [{ wait: 700 }, type("invocie"), { still: true }, { wait: 1900 }, { set: { query: "" } }, { wait: 300 }, type("trip lake"), { wait: 1900 }]),
  filters: window({ query: "lake" }, [{ wait: 1200 }, { set: { hot: "picture" } }, { wait: 400 }, { set: { hot: undefined, filters: { ...noFilters, kind: "picture" } } }, { wait: 1500 }, { set: { query: "", filters: noFilters } }, { wait: 300 }, type("size:>100mb"), { still: true }, { wait: 1900 }]),
  inside: window({ filters: { ...noFilters, inside: true } }, [{ wait: 800 }, type("deposit"), { still: true }, { wait: 2100 }, { set: { query: "" } }, { wait: 300 }, type("harbour"), { wait: 1900 }]),
  queue: copying([...grow<Copy>("done", 0.08, 0.42, 9, 170), { still: true }, { set: { hot: "pause" } }, { wait: 350 }, { set: { step: "paused", hot: undefined } }, { wait: 1500 }, { set: { hot: "pause" } }, { wait: 350 }, { set: { step: "copy", hot: undefined } }, ...grow<Copy>("done", 0.42, 0.95, 12, 150)]),
  exists: copying([{ wait: 700 }, { set: { step: "ask" } }, { still: true }, { wait: 1700 }, { set: { hot: "both" } }, { wait: 700 }, { set: { step: "copy", hot: undefined } }, ...grow<Copy>("done", 0.4, 0.7, 7, 170)], { done: 0.4, step: "copy" }),
  checked: copying([{ wait: 500 }, ...grow<Copy>("done", 0, 1, 12, 130), { set: { step: "end" } }, { still: true }, { wait: 2600 }], { done: 0, step: "check" }),
  undo: Undo, rename: Rename, sizes: Sizes, duplicates: Duplicates, menu: Menu, commands: Commands,
  looks: () => <ThreeLooks />,
};
