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
- [ ] Somebody new does everyday jobs with it and does not get stuck. The first one found 19 things (25 December), the second one 20, all of them fixed or left out with a reason. The third one found 7 larger things and 12 small ones (a menu on Linux that stayed for good, clicks on Windows that came to nothing), fixed or left out as well. The fourth one found that slow disks and drives held the window, and more: what matters is fixed, the rest is below. No fifth one. How: [TRY.md](TRY.md)
- [ ] Every test green on Windows, Linux and macOS
- [ ] Pictures of every window looked at, light and dark, on all three
- [ ] Six packages made, and installed, used, updated and removed by `packages.yml`
- [x] Download size, memory and search measured, and written on the website. The start time is not on it: a runner takes 0.9 seconds, and a real computer was not measured
- [ ] README and website with the pictures from a real Mac, every claim on the website checked against the app
- [x] Somebody who did not build it looked for faults: 30 found, and 12 the second time. Those that matter are fixed

## For the next version

What the fourth tester found and what we know ourselves. None of it damages a file that this app wrote, except where it says so.

Files (more in [FILES-NOTES.md](FILES-NOTES.md), "Not certain, or not done"):

- Linux and macOS: who writes into a copy that went wrong, in the last microseconds before it is replaced by a good one, can lose what they wrote
- After a crash while a folder made room for a file out of itself, a hidden `.oddexplorer-part` file can stay. Nothing is lost
- What another program writes into a copy that was already named as perhaps not complete can be lost when the power goes away

The window:

- Undo after another program deleted the copies: the panel of what did not work is long
- With one conflict left "Only newer" goes away, and the buttons move
- Changing the settings of the search can wait for the index
- Dragging out of a ZIP unpacks up to 64 MB when the drag begins
- On the Windows test computer menus took about 0.3 s and the start 3.8 s. A real computer was not measured
- Linux: what was found is not bold in the list on the test computer, probably because it has no bold font. The ticks in menus were not looked at in a picture. Choosing another app when none is found

Search:

- macOS: after thousands of changes at the same moment the index was still not the same as the disk a minute later. Seen once in two runs of the same commit on GitHub's Intel Mac
  (`A_burst_that_overflows_the_watcher_is_caught_up`, run 51858371986). The cause is not known. No file is touched by it, but search can miss new files or show ones that are gone

A test that fails now and then on the owner's PC when all of them run one after another, and passes alone and on GitHub:
`CloudTests.EachStateHasItsSignAndWhatIsOnItsWayIsAskedAgain` (Desktop.Tests). The made-up cloud was asked 8 times and not 6. Whether the app asks once too often or the test
counts too early is not known.

Never tried by anybody: Mac and Linux with a real person, network drives, real cloud files, real phones, ReFS, a drive that is really pulled out, a real power cut, a screen
reader on a Mac, dragging from Outlook and browsers, Win+E on a real computer, printing and sharing, Wayland, GNOME and KDE, several screens, hard disks.

## After it

- Other languages
- A program of its own for the menu entries of others, so that one that crashes does not take the window along
- Signing, winget, Homebrew, Flathub and the Microsoft Store: these need the owner
