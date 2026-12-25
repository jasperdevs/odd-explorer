export const origin: string;
export const base: string;
export const site: string;
export const repo: string;
export const oddSnap: string;
export const oddSuite: string;
export const discord: string;
export const issues: string;
export const allCommands: string;
export const released: boolean;
export const newest: string;
export const files: string[];
export type Measured = { value: number | null; how: string };
export const numbers: Record<"size" | "start" | "memory", Measured>;
export type Speed = { what: string; runs: { name: string; ms: number }[]; how: string; source: string; fact?: string };
export const speed: Speed[];
export const facts: string[];
/** A file, or one that moves and one that stands still. */
export const pictures: Record<string, string | undefined>;
