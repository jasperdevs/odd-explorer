import { numbers } from "../../site.config.mjs";
import { language, t, type Key } from "../i18n";

const units = { size: "megabyte", start: "second", memory: "megabyte" } as const;

/** What was measured, with how. Nothing at all until site.config.mjs has real numbers. */
export default function Numbers() {
  const measured = (Object.keys(units) as (keyof typeof units)[]).filter((name) => numbers[name].value !== null);
  return measured.length > 0 && (
    <dl className="numbers">
      {measured.map((name) => (
        <div key={name}>
          <dt>
            {t(`about.${name}` as Key)}
            <span className="why">
              <button type="button" aria-label={t("about.why")} aria-describedby={`${name}-why`}>?</button>
              <span role="tooltip" id={`${name}-why`}>{numbers[name].how}</span>
            </span>
          </dt>
          <dd>{numbers[name].value!.toLocaleString(language, { style: "unit", unit: units[name], unitDisplay: name === "start" ? "narrow" : "short" })}</dd>
        </div>
      ))}
    </dl>
  );
}
