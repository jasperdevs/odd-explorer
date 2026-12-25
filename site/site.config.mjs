// Everything about the website that changes from outside: where it is, whether the app is out, its files, its measured
// numbers and its final pictures. The pages, the scripts and the check all read it from here.

/** Where the website is. For a domain of its own: its address as origin, "/" as base, and a file public/CNAME with the domain. */
export const origin = "https://jasperdevs.github.io";
export const base = "/odd-explorer/";
export const site = origin + base;

export const repo = "https://github.com/jasperdevs/odd-explorer";
export const oddSnap = "https://getoddsnap.com/";

/** false: "coming soon", with links to the source code. true: real downloads everywhere. */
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
 * FINAL PICTURES GO HERE. Put the file in public/assets/site and its name after the feature, like
 * rename: "rename.webp" (3 by 2, such as 1200 x 800). It then takes the place of the drawn copy of the app. The names
 * of the features are in src/data/features.ts. "all-three" is a wide picture (2400 x 1240) for the downloads page.
 */
export const pictures = {
  "all-three": null,
};
