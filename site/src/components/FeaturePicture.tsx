import { base, pictures } from "../../site.config.mjs";
import { PlaybackButton, usePlayback } from "./Playback";
import { useSeen } from "./useSeen";
import { featureText, type Feature } from "../data/features";
import { scenes } from "../demo/scenes";

/** Where a small picture shows a part of the window that it leaves out otherwise. */
const keeps: Record<string, string | undefined> = { sidebar: "keeps-side", inside: "keeps-preview", address: "keeps-address" };

/** The app at work: a picture from site.config.mjs if there is one, or the app drawn by src/demo. */
export default function FeaturePicture({ feature, playback }: { feature: Feature; playback?: ReturnType<typeof usePlayback> }) {
  const own = usePlayback();
  const { playing, toggle } = playback ?? own;
  const { ref, seen } = useSeen<HTMLDivElement>();
  const title = featureText(feature, "t"), file = pictures[feature.id], Scene = scenes[feature.id];

  return (
    <div ref={ref} className="picture">
      {file ? <img src={`${base}assets/site/${file}`} alt={title} width={1200} height={800} loading="lazy" decoding="async" />
        : <div className={`scene ${keeps[feature.id] ?? ""}`} role="img" aria-label={title}><Scene playing={playing && seen} /></div>}
      {(playback || (!file && feature.id !== "looks")) && <PlaybackButton playing={playing} toggle={toggle} about={title} />}
    </div>
  );
}
