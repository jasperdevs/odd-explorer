import { useState, type ReactNode } from "react";
import HowTo from "./HowTo";
import { HeroBursts } from "./Patterns";
import { PlaybackButton, usePlayback } from "./Playback";
import { useSeen } from "./useSeen";
import ExplorerDemo from "../demo/ExplorerDemo";
import { t } from "../i18n";

/** What it is, and the app at work below. It can be used: the first click or key stops the film. */
export default function HeroDemo({ children }: { children: ReactNode }) {
  const { playing, toggle } = usePlayback();
  const [taken, setTaken] = useState(false);
  const { ref, seen } = useSeen<HTMLDivElement>();

  return (
    <section className={`desktop ${playing && !taken ? "" : "paused"}`}>
      <div className="desktop-scene selected">
        <HeroBursts />
        <div className="desktop-text on-blue">{children}</div>
        <div ref={ref} className="demo">
          <ExplorerDemo playing={playing && seen} onTaken={() => setTaken(true)} />
          <div className="demo-line on-blue">
            <p>{t("d.hint")}</p>
            {!taken && <PlaybackButton playing={playing} toggle={toggle} about={t("d.label")} />}
          </div>
        </div>
        <HowTo />
      </div>
    </section>
  );
}
