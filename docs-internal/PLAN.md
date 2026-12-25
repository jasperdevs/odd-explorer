# Plan

Kept current, so that anyone can go on from the repository alone. The short form of the rules: free, open, private, looks
like OddSnap, never loses a file, only true claims. It never replaces the explorer of the system by itself.

## Where it stands (24 December 2026)

| Part | State |
| --- | --- |
| Research | Done: [RESEARCH.md](RESEARCH.md) |
| Logo and wordmark | Done: `assets/logo`, drawn by `draw.py`. A folder in the burst of the family, `#0B2FB8` and white |
| Explorer window | Works: tabs, two sides, four views, search, preview, jobs, undo, renaming many, settings |
| Copying, moving, deleting, undo | Works. The tests that kill it at every step still find cases on Linux, see [FILES-SPEC.md](FILES-SPEC.md) |
| Search engine and `oddex` | Works, measured in [ENGINE-NOTES.md](ENGINE-NOTES.md) |
| Menus, icons, "Open with", default for folders | Work on Windows, [SHELL-NOTES.md](SHELL-NOTES.md) says what has not run |
| Checks in Actions | `check.yml` runs on every push |
| Packages | Scripts and `packages.yml` are written, not run yet |
| Website | Live and says that the app is coming |

## Before the first release

- [ ] Every test green on Windows, Linux and macOS
- [ ] Pictures of every window looked at, light and dark, on all three
- [ ] Six packages made, and installed, used, updated and removed by `packages.yml`
- [ ] Download size, memory, start time and search measured and written into the README and the website
- [ ] README with pictures, every claim on the website checked against the app
- [ ] Somebody who did not build it looked for faults

## After it

- A tree of folders, looking into archives, other languages
- A program of its own for the menu entries of others, so that one that crashes does not take the window along
- Signing, winget, Homebrew, Flathub and the Microsoft Store: these need the owner
