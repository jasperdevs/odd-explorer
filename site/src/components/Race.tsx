import { useEffect, useState } from "react";
import type { Speed } from "../../site.config.mjs";
import { Out } from "./Get";
import { useSeen } from "./useSeen";
import { t } from "../i18n";

const PANES = 24;
const say = (ms: number) => (ms < 100 ? `${+ms.toPrecision(2)} ms` : ms < 60_000 ? `${(ms / 1000).toFixed(1)} s` : `${+(ms / 60_000).toFixed(1)} min`);

/** Plays measured times against each other, as long as they really took. From OddSuite: "Speed" in design/website.md. */
export default function Race({ speed }: { speed: Speed }) {
  const { ref, seen } = useSeen<HTMLElement>(0.4);
  const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
  const longest = Math.max(...speed.runs.map((run) => run.ms));
  // Nobody sees 20 ms, and nobody waits for 3 minutes. Then it runs at another speed, and says so.
  const factor = longest > 10_000 ? 10 ** Math.ceil(Math.log10(longest / 10_000)) : longest < 500 ? 1 / 10 ** Math.ceil(Math.log10(500 / longest)) : 1;
  const [round, setRound] = useState(0);
  const [now, setNow] = useState(Infinity);

  useEffect(() => {
    if (!seen || still) return;
    let frame = 0, start = 0;
    const step = (time: number) => {
      start ||= time;
      const at = (time - start) * factor;
      setNow(at);
      if (at < longest) frame = requestAnimationFrame(step);
    };
    frame = requestAnimationFrame(step);
    return () => cancelAnimationFrame(frame);
  }, [seen, still, round, factor, longest]);

  return (
    <figure className="race on-color" ref={ref}>
      <figcaption>{speed.what}</figcaption>
      <dl>
        {speed.runs.map((run, lane) => {
          const at = Math.min(now, run.ms), lit = Math.floor((at / run.ms) * PANES);
          return (
            <div key={run.name} className={lane ? undefined : "ours"}>
              <dt>{run.name}</dt>
              <dd><span className="lane" aria-hidden="true">{Array.from({ length: PANES }, (_, i) => <i key={i} className={i < lit ? "lit" : undefined} />)}</span><b aria-label={say(run.ms)}>{say(at)}</b></dd>
            </div>
          );
        })}
      </dl>
      <p>{speed.how} {factor !== 1 && t(factor > 1 ? "race.faster" : "race.slower", { n: Math.round(factor > 1 ? factor : 1 / factor) })} <Out to={speed.source}>{t("race.repeat")}</Out></p>
      {!still && <button type="button" className="button" disabled={now < longest} onClick={() => setRound(round + 1)}>{t("race.again")}</button>}
    </figure>
  );
}
