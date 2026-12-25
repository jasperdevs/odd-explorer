# Plan

Kept current, so that anyone can go on from the repository alone. The short form of the rules: free, open, private, looks
like OddSnap, never loses a file, only true claims. It never replaces the explorer of the system by itself.

## Where it stands (25 December 2026)

| Part | State |
| --- | --- |
| Research | Done: [RESEARCH.md](RESEARCH.md) |
| Logo and wordmark | Done: `assets/logo`, made from `logo.json`. A folder in the burst of the family, teal `#067A94` and white |
| Explorer window | Works: tabs, two sides, four views, search, preview, jobs, undo, renaming many, settings |
| Copying, moving, deleting, undo | Works, also when it is stopped at any step. How: [FILES-NOTES.md](FILES-NOTES.md) |
| Quick preview | Works on Windows and Linux. Playing on a Mac is tested in Actions |
| Search engine | Works. Measured in [SPEED.md](SPEED.md), notes in [ENGINE-NOTES.md](ENGINE-NOTES.md). Folders are read, kept and searched in Rust (`core/`), with C# around it |
| Command line, `oddexplorer` | Works: every feature as a command, [COMMANDS.md](../docs/COMMANDS.md). It shares undo with the window |
| Design of the family | Windows, website and README follow it. What we do differently is in [SHARED-CODE.md](SHARED-CODE.md) |
| Pictures of the app | `tools/site_pictures.py`, from windows that `site-pictures.yml` draws on the three systems |
| Menus, icons, "Open with", default for folders | Work on Windows, [SHELL-NOTES.md](SHELL-NOTES.md) says what has not run |
| Checks in Actions | `check.yml` runs on every push |
| Packages | Windows and Linux are made, installed, used, updated and removed by `packages.yml`. Those for Macs are made and started on real ones, both kinds |
| Website | Live, and says that the app is coming |

## Before the first release

The owner wants more than "finished": as good to use as the best others. What that means is in [COMPARE.md](COMPARE.md): 34 points to build, and what is left out with a reason.

- [x] The points of COMPARE.md
- [ ] The real app filmed on Windows and Linux while a mouse and keys use it (`film.yml`), and every flash, jump and dead button fixed
- [x] The first start of the family: two pages, and the second one is used, not read
- [ ] Somebody new does everyday jobs with it and does not get stuck. The first one found 19 things (25 December), the second one 20, all of them fixed or left out with a reason. The third one found 7 larger things and 12 small ones (a menu on Linux that stayed for good, clicks on Windows that came to nothing), fixed or left out as well. A fourth one follows. How: [TRY.md](TRY.md)
- [ ] Every test green on Windows, Linux and macOS
- [ ] Pictures of every window looked at, light and dark, on all three
- [ ] Six packages made, and installed, used, updated and removed by `packages.yml`
- [x] Download size, memory and search measured, and written on the website. The start time is not on it: a runner takes 0.9 seconds, and a real computer was not measured
- [ ] README and website with the pictures from a real Mac, every claim on the website checked against the app
- [x] Somebody who did not build it looked for faults: 30 found, and 12 the second time. Those that matter are fixed

## After it

- Other languages
- A program of its own for the menu entries of others, so that one that crashes does not take the window along
- Signing, winget, Homebrew, Flathub and the Microsoft Store: these need the owner
