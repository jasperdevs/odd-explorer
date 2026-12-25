//! The index as C# has it: a number for an index that stays here, and the functions that take that number.
//! The C# side of each is in src/OddExplorer.Engine/CoreIndex.cs. More of them are in asked.rs.

use crate::asked::Totals;
use crate::fill::{self, Counts, Mode, Seed, read, write};
use crate::index::{CLOUD, FOLDER, HIDDEN, Index, LINK, SYSTEM};
use crate::rules::{Rules, Units};
use crate::search::{self, Query, Sort, Term, TermKind, Used};
use crate::store;
use crate::{bytes_of, units};
use odd_border::{Answer, Ask, Call, Kind, Result, Shelf, Trouble};
use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex, PoisonError, RwLock};

/// An index and what belongs to it but is no entry.
pub struct Held {
    pub index: RwLock<Index>,
    usage: Mutex<Usage>,
    cache: search::Cache,
    pub totals: Mutex<Option<Arc<Totals>>>,
}

impl Held {
    fn of(index: Index) -> Self {
        Self {
            index: RwLock::new(index),
            usage: Mutex::default(),
            cache: search::Cache::default(),
            totals: Mutex::default(),
        }
    }
}

/// What the app knows about files that were opened before, for ranking: paths, and what each is worth. The app
/// gives the whole list anew when it changes. Which entry each path is, is found here and kept until the index
/// changes.
#[derive(Default)]
struct Usage {
    version: i64,
    /// A path, and its points if it was opened. None: it was only chosen for some typed text, and what that is
    /// worth the search says itself.
    paths: Vec<(Units, Option<i32>)>,
    known: Option<Arc<Known>>,
}

struct Known {
    version: u64,
    epoch: u32,
    /// The entry of each path, in the order of the paths. -1: not in the index.
    ids: Vec<i32>,
    bits: Vec<u64>,
    boost: HashMap<i32, i32>,
}

impl Usage {
    /// Which entries the paths are, for the index as it is now.
    fn known(&mut self, index: &Index) -> Arc<Known> {
        match &self.known {
            Some(known) if known.version == index.version && known.epoch == index.epoch => Arc::clone(known),
            _ => {
                let mut known = Known {
                    version: index.version,
                    epoch: index.epoch,
                    ids: Vec::with_capacity(self.paths.len()),
                    bits: vec![0; index.count().div_ceil(64) + 1],
                    boost: HashMap::new(),
                };
                for (path, points) in &self.paths {
                    let id = index.find_path(path).unwrap_or(-1);
                    known.ids.push(id);
                    if let (true, Some(points)) = (id >= 0, points) {
                        known.boost.insert(id, *points);
                        known.bits[id as usize >> 6] |= 1 << (id & 63);
                    }
                }
                let known = Arc::new(known);
                self.known = Some(Arc::clone(&known));
                known
            }
        }
    }
}

pub static INDEXES: Shelf<Held> = Shelf::new();

fn wrong(what: &str) -> Trouble {
    Trouble::new(Kind::Damaged, what.to_owned())
}

/// A number of an entry that C# gave. It may be anything, so it is looked at before it is used.
fn entry(ask: &mut Ask, index: &Index) -> Result<i32> {
    let id = ask.number()?;
    let fits = i32::try_from(id).ok().filter(|&id| id >= 0 && (id as usize) < index.count());
    fits.ok_or_else(|| wrong("there is no entry with this number"))
}

fn folder(ask: &mut Ask, index: &Index) -> Result<i32> {
    let id = entry(ask, index)?;
    if index.is_valid(id) && index.is_folder(id) { Ok(id) } else { Err(wrong("this entry is no folder")) }
}

pub fn flags(ask: &mut Ask) -> Result<u16> {
    u16::try_from(ask.count()?).map_err(|_| wrong("these are no flags"))
}

/// A new, empty index. Says whether "A" and "a" are two names in it.
pub fn index_new(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let case_sensitive = ask.yes()?;
    Ok(Answer::new().number(INDEXES.put(Held::of(Index::new(case_sensitive)))))
}

pub fn index_close(ask: &mut Ask, _: &Call) -> Result<Answer> {
    INDEXES.remove(ask.number()?);
    Ok(Answer::new())
}

/// How big it is: entries with the removed ones, entries, folders, bytes of memory, version, epoch.
pub fn index_facts(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let index = read(&kept.index);
    let answer = Answer::new().number(index.count() as i64).number(index.live() as i64).number(index.folders() as i64);
    Ok(answer.number(index.memory() as i64).number(index.version as i64).number(i64::from(index.epoch)))
}

/// Changes, one after the other, with nobody else in between. Each gives one number back: the entry it made or
/// found (-1 for none), or whether it changed anything.
pub fn index_change(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    call.check()?;
    let mut index = write(&kept.index);
    let index = &mut *index;
    let found = |id: Option<i32>| i64::from(id.unwrap_or(-1));
    let answers = ask.list(|ask| {
        Ok(match ask.count()? {
            1 => i64::from(index.add_root(&units(ask)?)),
            2 => {
                let parent = folder(ask, index)?;
                let name = units(ask)?;
                let (size, changed) = (ask.number()?, ask.number()?);
                i64::from(index.add(parent, &name, size, changed, flags(ask)?))
            }
            3 => {
                let parent = entry(ask, index)?;
                found(index.find(parent, &units(ask)?))
            }
            4 => {
                let id = entry(ask, index)?;
                let (size, changed) = (ask.number()?, ask.number()?);
                i64::from(index.set_info(id, size, changed, flags(ask)?))
            }
            5 => {
                let id = entry(ask, index)?;
                let flag = flags(ask)?;
                index.set_flag(id, flag, ask.yes()?);
                0
            }
            6 => {
                let id = entry(ask, index)?;
                index.remove(id);
                0
            }
            7 => {
                let id = entry(ask, index)?;
                index.remove_inside(id);
                0
            }
            8 => {
                let id = entry(ask, index)?;
                let name = units(ask)?;
                if index.is_valid(id) { i64::from(index.rename(id, &name)) } else { -1 }
            }
            9 => {
                let id = entry(ask, index)?;
                let to = folder(ask, index)?;
                if index.is_valid(id) && id != to {
                    index.move_to(id, to);
                }
                0
            }
            10 => i64::from(index.compact()),
            11 => {
                index.clear();
                0
            }
            12 => found(index.find_path(&units(ask)?)),
            13 => {
                index.trim();
                0
            }
            _ => return Err(wrong("there is no such change")),
        })
    })?;
    Ok(Answer::new().list(answers.into_iter(), Answer::number))
}

/// Entries as they are, from one number on: for the test that compares this index with the one in C#, and for
/// showing. Each: folder above, name as written, name as searched, size, time, flags, extension, place, depth.
pub fn index_rows(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let (from, many) = (ask.number()?.max(0) as usize, ask.number()?.max(0) as usize);
    call.check()?;
    let index = read(&kept.index);
    let end = from.saturating_add(many).min(index.count());
    Ok(Answer::new().list(from.min(end)..end, |to, id| {
        let row = index.row(id as i32);
        let to = to.number(row.parent.into()).bytes(row.raw).bytes(row.folded).number(row.size).number(row.changed);
        to.count(row.flags.into()).text(row.extension).number(row.place.into()).number(row.depth.into())
    }))
}

/// Brings the index in line with the disk below the given folders. Counts what it read as it goes, and gives at
/// the end: entries read, folders that may not be read, folders that are only in a cloud.
pub fn index_scan(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let seeds = ask.list(|ask| Ok(Seed { id: ask.number()? as i32, path: units(ask)?, list: ask.yes()? }))?;
    let mode = match ask.count()? {
        0 => Mode::Full,
        1 => Mode::CatchUp,
        2 => Mode::Shallow,
        _ => return Err(wrong("there is no such way to scan")),
    };
    let threads = usize::try_from(ask.number()?).unwrap_or(1).clamp(1, 64);
    let (excluded, mounts): (Vec<Units>, Vec<Units>) = (ask.list(units)?, ask.list(units)?);
    let (ignore_case, roots) = {
        let index = read(&kept.index);
        (!index.case_sensitive, index.roots().map(|(_, path)| path.to_vec()).collect::<Vec<_>>())
    };
    let rules = Rules::new(ignore_case, &excluded, mounts, &roots);
    let counts = Counts::default();
    let told = AtomicU64::new(0);
    let scanned = fill::scan(&kept.index, seeds, mode, threads, &rules, &counts, |_| {
        // Several threads come here at once: only the one that knows of more than was told tells the rest.
        let entries = counts.entries.load(Ordering::Relaxed);
        let before = told.fetch_max(entries, Ordering::Relaxed);
        if entries > before {
            call.done(entries - before);
        }
        call.check()
    });
    // Stopped on purpose: what is in so far stays and is told, as when it ends by itself.
    match scanned {
        Err(trouble) if trouble.kind != Kind::Canceled => return Err(trouble),
        _ => {}
    }
    write(&kept.index).trim();
    let count = |counted: &AtomicU64| counted.load(Ordering::Relaxed) as i64;
    Ok(Answer::new()
        .number(count(&counts.entries))
        .number(count(&counts.unreadable))
        .number(count(&counts.cloud_folders)))
}

/// Writes the index into a file, with what the app wants back when it is loaded. Gives the bytes written.
pub fn index_save(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let path = ask.path()?;
    let meta = ask.bytes()?;
    let ticks = ask.number()?;
    call.check()?;
    // Held only as long as copying takes. The sums and the disk come after.
    let image = store::Image::of(&read(&kept.index), meta, ticks);
    let bytes = image.sums();
    store::write(&path, &bytes)?;
    Ok(Answer::new().number(bytes.len() as i64))
}

/// An index out of a file. Gives yes, its number and what the app gave along, or no and why not. A file that
/// can't be used is no error: the app then reads the disk again.
pub fn index_load(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let path = ask.path()?;
    call.check()?;
    let loaded = match std::fs::read(&path) {
        Ok(bytes) => store::read(&bytes).map_err(str::to_owned),
        Err(error) => Err(error.to_string()),
    };
    Ok(match loaded {
        Ok((index, meta)) => Answer::new().yes(true).number(INDEXES.put(Held::of(index))).bytes(&meta),
        Err(why) => Answer::new().yes(false).text(&why),
    })
}

/// What was opened before, for ranking: every path with its points, or without when it was only chosen for some
/// typed text. The number says which list this is, so that a search that names another one goes without.
pub fn index_usage(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let version = ask.number()?;
    let paths = ask.list(|ask| {
        let path = units(ask)?;
        let opened = ask.yes()?;
        let points = ask.number()? as i32;
        Ok((path, opened.then_some(points)))
    })?;
    *kept.usage.lock().unwrap_or_else(PoisonError::into_inner) = Usage { version, paths, known: None };
    Ok(Answer::new())
}

fn maybe(ask: &mut Ask) -> Result<Option<i64>> {
    let there = ask.yes()?;
    let number = ask.number()?;
    Ok(there.then_some(number))
}

fn small(ask: &mut Ask) -> Result<u8> {
    u8::try_from(ask.count()?).map_err(|_| wrong("there is no such kind"))
}

/// Searches. The question is what somebody typed, taken apart by the app, and how to sort. The answer: how many
/// fit, how many of them as typed, whether typing mistakes were allowed for, the epoch of the index, the numbers
/// of the best, and rows for the part of them that was asked for.
pub fn index_search(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let terms = ask.list(|ask| {
        let text = units(ask)?;
        let kind = match ask.count()? {
            0 => TermKind::Word,
            1 => TermKind::Phrase,
            2 => TermKind::Wildcard,
            3 => TermKind::Path,
            _ => return Err(wrong("there is no such kind of word")),
        };
        Ok(Term { text, kind, negated: ask.yes()? })
    })?;
    let kinds = ask.list(small)?;
    let kind_of = ask.list(|ask| Ok((ask.text()?.to_owned(), small(ask)?)))?.into_iter().collect();
    let extensions = ask.list(|ask| Ok(ask.text()?.to_owned()))?;
    let (smallest, biggest, from, before) = (maybe(ask)?, maybe(ask)?, maybe(ask)?, maybe(ask)?);
    let (inside, path_holds) = (ask.list(units)?, ask.list(units)?);
    let asked_for_text = ask.yes()?;
    let holding = Some(ask.list(units)?).filter(|_| asked_for_text);
    let (impossible, empty) = (ask.yes()?, ask.yes()?);
    let query = Query {
        terms,
        kinds,
        kind_of,
        extensions,
        smallest,
        biggest,
        from,
        before,
        inside,
        path_holds,
        holding,
        impossible,
        empty,
    };
    let sort = match ask.count()? {
        0 => Sort::Relevance,
        1 => Sort::Name,
        2 => Sort::Path,
        3 => Sort::Size,
        4 => Sort::Modified,
        _ => return Err(wrong("there is no such order")),
    };
    let (descending, typos) = (ask.yes()?, ask.yes()?);
    let threads = usize::try_from(ask.number()?).unwrap_or(1).clamp(1, 64);
    let now = ask.number()?;
    let size = |number: i64| usize::try_from(number).unwrap_or(0);
    let (keep, first, count) = (size(ask.number()?), size(ask.number()?), size(ask.number()?));
    let usage = ask.number()?;
    let chosen = ask.list(|ask| Ok((size(ask.number()?), ask.number()? as i32)))?;
    call.check()?;

    let index = read(&kept.index);
    // What was opened before only counts when the best are asked for.
    let known = (sort == Sort::Relevance && usage >= 0)
        .then(|| {
            let mut usage_now = kept.usage.lock().unwrap_or_else(PoisonError::into_inner);
            (usage_now.version == usage && !usage_now.paths.is_empty()).then(|| usage_now.known(&index))
        })
        .flatten();
    // What was chosen for exactly this text counts on top, each entry once, with its most points.
    let mut more: HashMap<i32, i32> = HashMap::new();
    if let Some(known) = &known {
        for (at, points) in chosen {
            if let Some(&id) = known.ids.get(at).filter(|&&id| id >= 0) {
                let had = more.entry(id).or_insert(points);
                *had = (*had).max(points);
            }
        }
    }
    let merged = known.as_ref().filter(|_| !more.is_empty()).map(|known| {
        let (mut bits, mut boost) = (known.bits.clone(), known.boost.clone());
        for (id, points) in more {
            *boost.entry(id).or_insert(0) += points;
            bits[id as usize >> 6] |= 1 << (id & 63);
        }
        (bits, boost)
    });
    let used = match (&merged, &known) {
        (Some((bits, boost)), _) => Some(Used { bits, boost }),
        (None, Some(known)) => Some(Used { bits: &known.bits, boost: &known.boost }),
        _ => None,
    };
    let options =
        search::Options { sort, descending, typos, threads, now, keep: keep.max(first.saturating_add(count)) };
    let stopped = || call.check().is_err();
    let Some(found) = search::search(&index, &query, &options, used, &kept.cache, &stopped) else {
        call.check()?;
        return Err(Trouble::new(Kind::Canceled, String::new()));
    };
    let answer = Answer::new().number(found.total as i64).number(found.exact as i64).yes(found.typos);
    let numbers: Vec<u8> = found.best.iter().flat_map(|id| id.to_le_bytes()).collect();
    let answer = answer.number(i64::from(index.epoch)).bytes(&numbers);
    let shown = found.best.iter().skip(first).take(count);
    Ok(rows(&index, answer, shown.copied().collect()))
}

/// Rows for entries by their numbers, as they are now: for a part of a result that somebody scrolls to. An entry
/// that is gone, or any number after the entries got new ones, gives an empty row that says so.
pub fn index_show(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let epoch = ask.number()?;
    let ids: Vec<i32> =
        ask.bytes()?.chunks_exact(4).map(|id| i32::from_le_bytes([id[0], id[1], id[2], id[3]])).collect();
    call.check()?;
    let index = read(&kept.index);
    let still = i64::from(index.epoch) == epoch;
    let ids = ids.into_iter().map(|id| if still && index.is_valid(id) { id } else { -1 }).collect();
    Ok(rows(&index, Answer::new(), ids))
}

/// Each row: whether it is there, then the folder it lies in, its name, bytes, time, what it is, whether its root
/// is away, and its extension.
pub fn rows(index: &Index, answer: Answer, ids: Vec<i32>) -> Answer {
    let (mut folder, mut name) = (Vec::new(), Vec::new());
    let mut before = None;
    answer.list(ids.into_iter(), |to, id| {
        if id < 0 {
            return to.yes(false);
        }
        // Rows that lie in the same folder follow each other in most lists: its path is made once.
        let parent = index.parent(id);
        if before != Some(parent) || parent < 0 {
            folder.clear();
            index.folder_path(id, &mut folder);
            before = Some(parent);
        }
        name.clear();
        index.name(id, &mut name);
        let flags = index.flags(id);
        let size = if flags & FOLDER != 0 { 0 } else { index.size(id) };
        let to = to.yes(true).bytes(&bytes_of(&folder)).bytes(&bytes_of(&name)).number(size).number(index.changed(id));
        let shown = flags & (FOLDER | HIDDEN | SYSTEM | LINK | CLOUD);
        to.count(shown.into()).yes(index.is_away(id)).text(index.extension(id))
    })
}
