//! The index as C# has it: a number for an index that stays here, and the functions that take that number.
//! The C# side of each is in src/OddExplorer.Engine/Core.cs.

use crate::fill::{self, Counts, Mode, Seed, read, write};
use crate::index::Index;
use crate::rules::{Rules, Units};
use crate::store;
use crate::units;
use odd_border::{Answer, Ask, Call, Kind, Result, Shelf, Trouble};
use std::sync::RwLock;
use std::sync::atomic::{AtomicU64, Ordering};

static INDEXES: Shelf<RwLock<Index>> = Shelf::new();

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

fn flags(ask: &mut Ask) -> Result<u16> {
    u16::try_from(ask.count()?).map_err(|_| wrong("these are no flags"))
}

/// A new, empty index. Says whether "A" and "a" are two names in it.
pub fn index_new(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let case_sensitive = ask.yes()?;
    Ok(Answer::new().number(INDEXES.put(RwLock::new(Index::new(case_sensitive)))))
}

pub fn index_close(ask: &mut Ask, _: &Call) -> Result<Answer> {
    INDEXES.remove(ask.number()?);
    Ok(Answer::new())
}

/// How big it is: entries with the removed ones, entries, folders, bytes of memory, version, epoch.
pub fn index_facts(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let index = read(&kept);
    let answer = Answer::new().number(index.count() as i64).number(index.live() as i64).number(index.folders() as i64);
    Ok(answer.number(index.memory() as i64).number(index.version as i64).number(i64::from(index.epoch)))
}

/// Changes, one after the other, with nobody else in between. Each gives one number back: the entry it made or
/// found (-1 for none), or whether it changed anything.
pub fn index_change(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    call.check()?;
    let mut index = write(&kept);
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
    let index = read(&kept);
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
        let index = read(&kept);
        (!index.case_sensitive, index.roots().map(|(_, path)| path.to_vec()).collect::<Vec<_>>())
    };
    let rules = Rules::new(ignore_case, &excluded, mounts, &roots);
    let counts = Counts::default();
    let told = AtomicU64::new(0);
    let scanned = fill::scan(&kept, seeds, mode, threads, &rules, &counts, |_| {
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
    write(&kept).trim();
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
    let image = store::Image::of(&read(&kept), meta, ticks);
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
        Ok((index, meta)) => Answer::new().yes(true).number(INDEXES.put(RwLock::new(index))).bytes(&meta),
        Err(why) => Answer::new().yes(false).text(&why),
    })
}
