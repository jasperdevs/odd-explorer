import { files } from "../../site.config.mjs";

export type System = "Windows" | "Mac" | "Linux";

const agent = navigator.userAgent;

/** The visitor's system, or nothing on a phone. */
export const here: System | undefined = /Android|iPhone|iPad/i.test(agent) ? undefined
  : /Windows/i.test(agent) ? "Windows" : /Macintosh/i.test(agent) && navigator.maxTouchPoints < 2 ? "Mac" : /Linux|X11/i.test(agent) ? "Linux" : undefined;

export const systems = ["Windows", "Mac", "Linux"] as const;

export const isPortable = (name: string) => /\.zip$/i.test(name);
export const systemOf = (name: string): System => (/-Mac-/.test(name) ? "Mac" : /-Linux-/.test(name) ? "Linux" : "Windows");
const processorOf = (name: string) => (/arm64/i.test(name) ? "arm64" : "x64");

/** Every Mac tells websites it has Intel, so there both are. */
export const isForThisComputer = (name: string) => systemOf(name) === here && (here === "Mac" || processorOf(name) === (/arm64|aarch64/i.test(agent) ? "arm64" : "x64"));

/** The system and processor a file is for, like "Windows (x64)". */
export function kindOf(name: string) {
  const system = systemOf(name), processor = processorOf(name);
  if (system === "Mac") return processor === "arm64" ? "Mac (Apple silicon)" : "Mac (Intel)";
  return `${system} (${processor === "arm64" ? "Arm64" : "x64"})`;
}

/** The file to offer right away. A Mac doesn't say which kind it is, and Linux needs a word of help, so they get the page with all of them. */
export const mine = here === "Windows" ? files.find((name) => isForThisComputer(name) && !isPortable(name)) : undefined;
