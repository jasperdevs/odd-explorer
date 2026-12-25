import type { ReactNode } from "react";
import data from "../data/comparison.json";
import Logo from "./Logo";
import { NoIcon, PartlyIcon, YesIcon } from "./Icons";
import { t, type Key } from "../i18n";

type Mark = "yes" | "partly" | "no";
/** Without a mark it is just a fact. A note is a string to translate, or what is the same everywhere: a price, or a name. */
type Cell = [Mark | null, string?];
const isKey = (note: string): note is Key => /^c\./.test(note);

// Checked in December 2026 on each maker's own pages, which the comparison page links to. The build writes it out too.
const rows = data.rows as unknown as [Key, ...Cell[]][];
const marks: Record<Mark, ReactNode> = { yes: <YesIcon />, partly: <PartlyIcon />, no: <NoIcon /> };

/** OddExplorer next to some of the others: the best known ones, those on Windows, or those on Mac and Linux. */
export default function Comparison({ of, label }: { of: "home" | "windows" | "others"; label: string }) {
  const shown = data[of];
  return (
    <div className="comparison-place" tabIndex={0} role="group" aria-label={label}>
      <table className="comparison">
        <thead>
          <tr>
            <td />
            {shown.map((app) => <th key={app} scope="col">{app === 0 && <Logo />}{data.apps[app]}</th>)}
          </tr>
        </thead>
        <tbody>
          {rows.map(([feature, ...cells]) => (
            <tr key={feature}>
              <th scope="row">{t(feature)}</th>
              {shown.map((app) => {
                const [mark, note] = cells[app];
                return (
                  <td key={app}>
                    <span className={mark ?? (note === "c.unknown" ? "unknown" : "fact")}>
                      {mark && marks[mark]}
                      <span className="note" dir={note && !isKey(note) ? "ltr" : undefined}>{note ? (isKey(note) ? t(note) : note) : mark && t(`c.${mark}`)}</span>
                    </span>
                  </td>
                );
              })}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
