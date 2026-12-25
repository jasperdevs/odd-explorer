# Plan

Kept current, so that anyone can go on from the repository alone. The short form of the rules: free, open, private, looks
like OddSnap, never loses a file, only true claims. It never replaces the explorer of the system by itself.

## Where it stands (24 December 2026)

| Part | State |
| --- | --- |
| Research | Done: [RESEARCH.md](RESEARCH.md) |
| Logo and wordmark | Done: `assets/logo`, made from `logo.json`. A folder in the burst of the family, teal `#067A94` and white |
| Explorer window | Works: tabs, two sides, four views, search, preview, jobs, undo, renaming many, settings |
| Copying, moving, deleting, undo | Works, also when it is stopped at any step. How: [FILES-NOTES.md](FILES-NOTES.md) |
| Quick preview | Works on Windows and Linux. Playing on a Mac is tested in Actions |
| Search engine | Works. Measured in [SPEED.md](SPEED.md), notes in [ENGINE-NOTES.md](ENGINE-NOTES.md). Next: the same in Rust, in `core/`, and the better one stays |
| Command line, `oddexplorer` | Being built: every feature as a command |
| Design of the family | Windows, website and README follow it. What we do differently is in [SHARED-CODE.md](SHARED-CODE.md) |
| Pictures of the app | `tools/site_pictures.py`, from windows that `site-pictures.yml` draws on the three systems |
| Menus, icons, "Open with", default for folders | Work on Windows, [SHELL-NOTES.md](SHELL-NOTES.md) says what has not run |
| Checks in Actions | `check.yml` runs on every push |
| Packages | Windows and Linux are made, installed, used, updated and removed by `packages.yml`. The Mac ones are waiting for a machine |
| Website | Live and says that the app is coming. The new one is committed |

## Before the first release

- [ ] Every test green on Windows, Linux and macOS
- [ ] Pictures of every window looked at, light and dark, on all three
- [ ] Six packages made, and installed, used, updated and removed by `packages.yml`
- [x] Download size, memory and search measured, and written on the website. The start time is not on it: a runner takes 0.9 seconds, and a real computer was not measured
- [ ] README and website with the pictures from a real Mac, every claim on the website checked against the app
- [x] Somebody who did not build it looked for faults: 30 found, and 12 the second time. Those that matter are fixed

## After it

- A tree of folders, going into archives like into folders, other languages
- Dropping attachments from Outlook and pictures from a browser, which come without a file
- "Get Info" of a Mac, deleting a single thing from the bin
- A program of its own for the menu entries of others, so that one that crashes does not take the window along
- Signing, winget, Homebrew, Flathub and the Microsoft Store: these need the owner
