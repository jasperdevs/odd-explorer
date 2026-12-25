import { useState } from "react";
import { allCommands } from "../../site.config.mjs";
import { Out } from "./Get";
import lines from "../data/commands.json";
import { t } from "../i18n";

/** Commands to copy, from src/data/commands.json. From OddSuite: "On the website" in design/command-line.md. */
export default function Terminal() {
  const [copied, setCopied] = useState("");
  const copy = (line: string) => navigator.clipboard.writeText(line).then(() => { setCopied(line); setTimeout(() => setCopied(""), 1400); }, () => {});
  return (
    <div className="terminal-plate on-color">
      <ul>
        {lines.map(({ what, line }) => (
          <li key={line}>
            <span>{what}</span>
            <code tabIndex={0} dir="ltr">{line}</code>
            <button type="button" className="button" onClick={() => copy(line)} aria-label={`${t("dl.copy")} ${line}`}><span aria-live="polite">{t(copied === line ? "dl.copied" : "dl.copy")}</span></button>
          </li>
        ))}
      </ul>
      {allCommands && <Out to={allCommands}>{t("term.all")}</Out>}
    </div>
  );
}
