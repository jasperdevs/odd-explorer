import { t, type Key } from "../i18n";

/** Each has a scene with its name in src/demo/scenes.tsx, which takes this many milliseconds. */
export type Feature = { id: string; ms: number };

const show = (id: string, ms = 5000): Feature => ({ id, ms });

export const featureGroups: { name: Key; features: Feature[] }[] = [
  { name: "g.browse", features: [show("panes"), show("tabs"), show("address", 6800), show("sidebar", 7200), show("views", 6600), show("quick", 6000)] },
  { name: "g.find", features: [show("typing", 5200), show("typos", 6500), show("filters", 6800), show("inside", 6300)] },
  { name: "g.copy", features: [show("queue", 6000), show("exists"), show("checked"), show("undo")] },
  { name: "g.tidy", features: [show("rename", 6700), show("sizes", 4400), show("duplicates")] },
  { name: "g.yours", features: [show("looks", 4500), show("menu", 4300), show("commands", 6500)] },
];

/** All of them, by name. */
export const features = Object.fromEntries(featureGroups.flatMap((group) => group.features).map((feature) => [feature.id, feature]));

export const highlights = ["panes", "typing", "exists", "quick", "rename"].map((id) => features[id]);

/** A feature's title (t) or description (d). */
export const featureText = (feature: Feature, part: "t" | "d") => t(`f.${feature.id}.${part}` as Key);
