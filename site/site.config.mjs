// Everything about the website that changes from outside: where it is, whether the app is out, its files, its measured
// numbers and its final pictures. The pages, the scripts and the check all read it from here.

/** Where the website is. For a domain of its own: its address as origin, "/" as base, and a file public/CNAME with the domain. */
export const origin = "https://jasperdevs.github.io";
export const base = "/odd-explorer/";
export const site = origin + base;

export const repo = "https://github.com/jasperdevs/odd-explorer";
export const oddSnap = "https://getoddsnap.com/";
export const oddSuite = "https://jasperdevs.github.io/odd-suite/";
/** One server for all apps of the family. Bugs still go to the issues on GitHub. */
export const discord = "https://discord.gg/SbqR2C2wBC";
export const issues = `${repo}/issues`;
/** The commands on the home page are in src/data/commands.json. `${repo}/blob/main/docs/COMMANDS.md` once that page is on GitHub: without it there is no link. */
export const allCommands = "";

/** false: a button "Coming soon" that does nothing. true: real downloads everywhere. */
export const released = false;

/** The files of a release. The names stay the same in every version, so these links always give the newest one. */
export const newest = `${repo}/releases/latest/download/`;
export const files = [
  "App-OddExplorer-Setup-x64.exe",
  "App-OddExplorer-Setup-arm64.exe",
  "App-OddExplorer-Portable-x64.zip",
  "App-OddExplorer-Portable-arm64.zip",
  "App-OddExplorer-Mac-arm64.dmg",
  "App-OddExplorer-Mac-x64.dmg",
  "App-OddExplorer-Linux-x64.AppImage",
  "App-OddExplorer-Linux-arm64.AppImage",
];

/**
 * MEASURED NUMBERS GO HERE. Only real ones, from a run that can be repeated. What is null is not shown anywhere, and
 * while all of them are null the home page has no numbers at all. "how" says in a sentence how it was measured.
 */
export const numbers = {
  /** The Windows installer, in MB. */
  size: { value: 24, how: "The installer for Windows, 64-bit. Setup also gets .NET from Microsoft when the computer does not have it." },
  /** From the click to a window that shows a folder, in seconds. */
  start: { value: null, how: "" },
  /** Memory while it waits, in MB. */
  memory: { value: 33, how: "On Windows, waiting in the background with a few hundred files in the list. A million files add about 78 MB." },
};

/**
 * MEASURED TIMES GO HERE, from between the two marks in docs-internal/SPEED.md, the most important one first. As soon as
 * there is one, the home page says "Fast" in its first sentence and in its first fact, and has a race for each of them.
 *
 * {
 *   what: "Finding a name among 1,000,000 files",
 *   runs: [{ name: "OddExplorer 1.0.0", ms: 8 }, { name: "Other App 3.2", ms: 1400 }],  // OddExplorer first
 *   how: "Measured on December 24, 2026, on an Intel Core Ultra 7 265K with an SSD and Windows 11. The middle of 5 runs.",
 *   source: `${repo}/blob/main/docs-internal/SPEED.md`,
 *   fact: "Finds a name among a million files in 8 ms.",  // only in the first one
 * }
 */
export const speed = [];

/** "Good to know": six of them, in this order. Their texts are fact.<name> in src/i18n/en.json. */
export const facts = [...(speed.length ? ["fast"] : []), "free", "open", "modern", "local", "account", "portable"].slice(0, 6);

/**
 * The pictures of the real app, by feature: public/assets/site/<name>.webp, 1200 x 800, and "all-three" 1600 x 827. They
 * have their ground and shadow in them. What each shows is alt.<name> in src/i18n/en.json. A feature without one is drawn
 * by src/demo/scenes.tsx. The build stops when a picture is missing, has another size, or is used nowhere.
 */
export const pictures = {
  panes: "two-sides", tabs: "folders", sidebar: "folders", views: "columns", quick: "preview",
  typing: "search",
  checked: "copying",
  rename: "rename", duplicates: "duplicates",
  looks: "all-three", settings: "settings",
};
