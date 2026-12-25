# Research: what OddSearch has to be

Written on 24 December 2026. The long version with every source is [RESEARCH-competition.md](RESEARCH-competition.md).

## Why OddSnap works

- **One job, one first action.** You press a key and take a screenshot. Everything else comes after.
- **Nothing in the way.** No account, no ads, no window at the start that wants something.
- **Small and quick.** 19 MB to download, about 35 MB of memory, ready in 0.1 seconds.
- **It looks like it came with the computer**, on each of the three systems, and says things in everyday words.
- **Sensible from the start.** The settings are there for the few who look. Nobody has to.
- **It keeps what you have.** Settings and pictures survive crashes and full disks.

For a search app this means: one shortcut, one box, the right file on top, Enter. No question about what to index, no
progress bar to wait for, no explanation needed.

## What others do

| | What people like | What they miss |
| --- | --- | --- |
| [Everything](https://www.voidtools.com/faq/) (Windows, free, closed) | Finds every name at once, small | A table of names, no order by what you probably want, no typing mistakes, needs a service or administrator rights |
| [Windows Search](https://www.windowscentral.com/microsoft/windows-11/microsoft-broke-windows-11-search-by-trying-to-fix-it) | It is there | Slow, web results |
| [Spotlight](https://discussions.apple.com/thread/256178172) | It is there, looks inside files | Files that are not found, an index that has to be built again |
| Alfred, Raycast | Quick to use | [Rely on the index of Spotlight](https://dev.to/pickuma/raycast-vs-alfred-which-macos-productivity-launcher-wins-in-2026-2d5k), the full version costs money |
| [Cling](https://github.com/FuzzyIdeas/Cling) (Mac) | Own index, quick, open | The free version stops at 500 results, only names |
| [FSearch](https://linuxiac.com/fsearch-returns-after-a-three-year-hiatus-with-version-0-3/) (Linux) | Everything for Linux | Only names |
| [Baloo](https://bugs.kde.org/show_bug.cgi?id=500665), [LocalSearch](https://discourse.gnome.org/t/localsearch-3-is-eating-my-battery-in-gnome-51/40445) (Linux) | Built in | People turn them off because of the load |

**Every good one must** find all files and not most of them, answer while you type, stay current by itself, and cost
nothing while you do something else.

**They all get wrong** at least one of these: names or contents but not both well, no order that helps, no tolerance for
typing mistakes, an index of somebody else, a load nobody asked for, or a price for the part that matters.

**Someone switches** for the same free app on all their computers, a first result that is the right one, and search inside
files that only runs where they asked for it.

## What this decides for the first version

1. Our own list of names on all three systems, never the index of the system.
2. Order before completeness: how well it matches, what was opened from here often or lately, what is new. Names that are
   close come when nothing fits exactly.
3. No administrator rights. Reading the table of the disk directly is quicker, but [Windows allows it only to
   administrators](https://learn.microsoft.com/en-us/windows/win32/fileio/using-the-change-journal-identifier). It is used
   when OddSearch happens to have them, and never asked for.
4. Inside files only in folders that someone chose, one file at a time, with low priority. This is what people hate most
   about the built in ones.
5. Files that are only in the cloud are listed and never opened, so nothing is downloaded.
6. Large files and duplicates, because the list already knows the sizes. The person decides what goes, and it goes to the
   Recycle Bin.
7. Not in the first version: starting programs, a calculator, plugins, web search, tags, moving files around. Others do
   these well, and each would cost the simple first action.
