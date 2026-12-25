# Plan

Kept current, so that anyone can go on from the repository alone. The rules are in the brief of the owner; the short form:
free, open, private, looks like OddSnap, only true claims.

## Where it stands

| Step | State |
| --- | --- |
| Research | Done: [RESEARCH.md](RESEARCH.md) |
| Skeleton on all three systems | Done. Builds and starts on Windows and Linux in Actions. The Mac job got no machine from GitHub so far |
| Logo and wordmark | Done: `assets/logo`, drawn by `draw.py` |
| Engine and command line | In work: `src/OddExplorer.Engine`, after [ENGINE-SPEC.md](ENGINE-SPEC.md) |
| Search, settings, setup, space | Made, tested in memory with pictures. Waits for the last parts of the engine |
| Packages | Scripts and workflows are written, not run yet |
| Website | In work: `site` |
| Release | After everything below |

## Before the first release

- [ ] Engine: inside files, sizes, duplicates, the pipe for `oddex`
- [ ] Speed on a million made-up files, memory, start, download size
- [ ] All tests green on the three systems, pictures of every window looked at
- [ ] All six packages installed, used, updated and removed by `packages.yml`
- [ ] README with pictures, website live and looked at
- [ ] Somebody who did not build it looked for faults

## Later

- Other languages, once the texts have settled
- Signing, winget, Homebrew, Flathub and the Microsoft Store: these need the owner
