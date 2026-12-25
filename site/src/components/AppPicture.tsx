import { base } from "../../site.config.mjs";
import { t, type Key } from "../i18n";

/** A picture of the real app from public/assets/site. It brings its own ground and shadow. */
export default function AppPicture({ name, first = false }: { name: string; first?: boolean }) {
  const [width, height] = name === "all-three" ? [1600, 827] : [1200, 800];
  return <img className={name} src={`${base}assets/site/${name}.webp`} alt={t(`alt.${name}` as Key)} width={width} height={height} loading={first ? "eager" : "lazy"} fetchPriority={first ? "high" : undefined} decoding="async" />;
}
