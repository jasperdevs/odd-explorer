import { t, type Key } from "../i18n";

/** Each has a picture in site.config.mjs or a scene in src/demo/scenes.tsx, and is shown for this many milliseconds. */
export type Feature = { id: string; ms: number };

const show = (id: string, ms = 5000): Feature => ({ id, ms });

export const featureGroups: { name: Key; features: Feature[] }[] = [
  { name: "g.browse", features: [show("panes"), show("tabs"), show("address", 7295), show("sidebar"), show("views"), show("quick")] },
  { name: "g.find", features: [show("typing"), show("typos", 6798), show("filters", 7160), show("inside", 8475)] },
  { name: "g.copy", features: [show("queue", 5530), show("exists", 4290), show("checked"), show("undo", 5400)] },
  { name: "g.tidy", features: [show("rename"), show("sizes", 4350), show("duplicates")] },
  { name: "g.yours", features: [show("looks"), show("settings"), show("menu", 4700), show("commands", 9054)] },
];

/** All of them, by name. */
export const features = Object.fromEntries(featureGroups.flatMap((group) => group.features).map((feature) => [feature.id, feature]));

export const highlights = ["panes", "typing", "checked", "quick", "rename"].map((id) => features[id]);

/** A feature's title (t) or description (d). */
export const featureText = (feature: Feature, part: "t" | "d") => t(`f.${feature.id}.${part}` as Key);
