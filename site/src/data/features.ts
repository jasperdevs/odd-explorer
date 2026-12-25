import { t, type Key } from "../i18n";

/** Each has a scene with its name in src/demo/scenes.tsx, which takes this many milliseconds. */
export type Feature = { id: string; ms: number };

const show = (id: string, ms = 5000): Feature => ({ id, ms });

export const featureGroups: { name: Key; features: Feature[] }[] = [
  { name: "g.browse", features: [show("panes", 4900), show("tabs"), show("address", 7295), show("sidebar", 7100), show("views", 6600), show("quick", 5500)] },
  { name: "g.find", features: [show("typing", 5318), show("typos", 6798), show("filters", 7160), show("inside", 8475)] },
  { name: "g.copy", features: [show("queue", 5530), show("exists", 4290), show("checked", 5370), show("undo", 5400)] },
  { name: "g.tidy", features: [show("rename", 6748), show("sizes", 4350), show("duplicates")] },
  { name: "g.yours", features: [show("looks", 4500), show("menu"), show("commands", 7615)] },
];

/** All of them, by name. */
export const features = Object.fromEntries(featureGroups.flatMap((group) => group.features).map((feature) => [feature.id, feature]));

export const highlights = ["panes", "typing", "exists", "quick", "rename"].map((id) => features[id]);

/** A feature's title (t) or description (d). */
export const featureText = (feature: Feature, part: "t" | "d") => t(`f.${feature.id}.${part}` as Key);
