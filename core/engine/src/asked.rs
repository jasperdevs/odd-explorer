//! What the app asks an index besides searching: where a path is, what a look at the disk says about entries, the
//! biggest files and folders, files of one size, files that can be read. The C# side of each function is in
//! src/OddExplorer.Engine/CoreIndex.cs.

use crate::fill::{read, write};
use crate::index::{CLOUD, DELETED, FOLDER, Index, LINK, LISTED, NO_ENTER, OFFLINE, ROOT};
use crate::kept::{Held, INDEXES, flags, rows};
use crate::rules::{Rules, Units};
use crate::{bytes_of, list, store, units};
use odd_border::{Answer, Ask, Call, Result};
use std::cmp::Reverse;
use std::collections::{BinaryHeap, HashSet};
use std::sync::{Arc, PoisonError};

/// The bytes and the files below every folder. Kept until the index changes.
pub struct Totals {
    version: u64,
    epoch: u32,
    bytes: Vec<i64>,
    files: Vec<i64>,
}

fn totals(kept: &Held, index: &Index, call: &Call) -> Result<Arc<Totals>> {
    let mut held = kept.totals.lock().unwrap_or_else(PoisonError::into_inner);
    if let Some(totals) = &*held
        && totals.version == index.version
        && totals.epoch == index.epoch
    {
        return Ok(Arc::clone(totals));
    }
    let count = index.count();
    let (mut bytes, mut files) = (vec![0i64; count], vec![0i64; count]);
    if index.ordered {
        // Every folder has a smaller number than what is in it: from the end, each one gives what it holds to
        // the folder above, which is complete by the time its own turn comes.
        for at in (0..count).rev() {
            if at & 0xFFFF == 0 {
                call.check()?;
            }
            let above = index.parent[at];
            if index.flags[at] & DELETED != 0 || above < 0 {
                continue;
            }
            let folder = index.flags[at] & FOLDER != 0;
            let (more, many) = if folder { (bytes[at], files[at]) } else { (index.size[at], 1) };
            bytes[above as usize] += more;
            files[above as usize] += many;
        }
    } else {
        for at in 0..count {
            if at & 0xFFFF == 0 {
                call.check()?;
            }
            if index.flags[at] & (DELETED | FOLDER) != 0 {
                continue;
            }
            let mut above = index.parent[at];
            // The limit only counts for a broken index with a circle in it: never hang.
            for _ in 0..4096 {
                if above < 0 {
                    break;
                }
                bytes[above as usize] += index.size[at];
                files[above as usize] += 1;
                above = index.parent[above as usize];
            }
        }
    }
    let totals = Arc::new(Totals { version: index.version, epoch: index.epoch, bytes, files });
    *held = Some(Arc::clone(&totals));
    Ok(totals)
}

/// Everything below these folders, marked, and the folders themselves, which are marked too. None when none of
/// them is a folder of the index.
fn below(index: &Index, folders: &[Units]) -> Option<(Vec<bool>, Vec<i32>)> {
    let mut marked = vec![false; index.count()];
    let mut tops = Vec::new();
    for folder in folders {
        if let Some(id) = index.find_path(folder).filter(|&id| index.is_folder(id)) {
            marked[id as usize] = true;
            tops.push(id);
        }
    }
    if tops.is_empty() {
        return None;
    }
    index.below(&mut marked, 0);
    Some((marked, tops))
}

fn path_of(index: &Index, id: i32) -> Vec<u8> {
    let mut path = Vec::new();
    index.path(id, &mut path);
    bytes_of(&path)
}

fn name_of(index: &Index, id: i32) -> Vec<u16> {
    let mut name = Vec::new();
    index.name(id, &mut name);
    name
}

fn many(number: i64) -> usize {
    usize::try_from(number).unwrap_or(0)
}

/// A path that may be left out: yes and the path, or no and an empty one.
fn maybe_path(ask: &mut Ask) -> Result<Option<Units>> {
    let there = ask.yes()?;
    let path = units(ask)?;
    Ok(there.then_some(path))
}

/// Entries and folders, and every root: its number, its path, its flags.
pub fn index_roots(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let index = read(&kept.index);
    let answer = Answer::new().number(index.live() as i64).number(index.folders() as i64);
    let roots: Vec<_> = index.roots().collect();
    Ok(answer.list(roots.into_iter(), |to, (id, path)| {
        to.number(id.into()).bytes(&bytes_of(path)).count(index.flags(id).into())
    }))
}

/// Where a path is. Gives no, or yes with its number, its flags, the path of its root, and when asked for
/// (1) its row, or (2) its row and, for a folder, the bytes and the files below it.
pub fn index_find(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let path = units(ask)?;
    let more = ask.count()?;
    call.check()?;
    let index = read(&kept.index);
    let Some(id) = index.find_path(&path) else {
        return Ok(Answer::new().yes(false));
    };
    let root = index.root_path_of(id).unwrap_or_default();
    let answer = Answer::new().yes(true).number(id.into()).count(index.flags(id).into()).bytes(&bytes_of(root));
    let (bytes, files) = if more >= 2 && index.is_folder(id) {
        let totals = totals(&kept, &index, call)?;
        (totals.bytes[id as usize], totals.files[id as usize])
    } else {
        (0, 0)
    };
    let shown = if more >= 1 { vec![id] } else { Vec::new() };
    Ok(rows(&index, answer, shown).number(bytes).number(files))
}

/// Rows for paths. A path that the index does not have gives the row that says "gone".
pub fn index_paths(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let paths = ask.list(units)?;
    call.check()?;
    let index = read(&kept.index);
    let ids = paths.iter().map(|path| index.find_path(path).unwrap_or(-1)).collect();
    Ok(rows(&index, Answer::new(), ids))
}

/// What the disk says about one path right now.
struct Seen {
    size: i64,
    changed: i64,
    flags: u16,
    /// A folder that may be looked into, as far as the disk says: no link, not only in a cloud.
    enter: bool,
}

fn seen(ask: &mut Ask) -> Result<Option<Seen>> {
    let there = ask.yes()?;
    let (size, changed) = (ask.number()?, ask.number()?);
    let seen = Seen { size, changed, flags: flags(ask)?, enter: ask.yes()? };
    Ok(there.then_some(seen))
}

/// What the disk says about one path right now, in the order in which `seen` reads it, and whether the disk says
/// clearly that nothing has this name (`list::look`).
pub fn disk_look(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let path = units(ask)?;
    call.check()?;
    let found = list::look(&path);
    let (flags, size, changed) = found.unwrap_or_default();
    let enter = flags & (FOLDER | NO_ENTER) == FOLDER;
    let answer = Answer::new().yes(found.is_ok()).number(size).number(changed);
    Ok(answer.count((flags & !NO_ENTER).into()).yes(enter).yes(found == Err(true)))
}

/// The names in a folder as the disk spells them, all or only those that are `like` this one but for capitals. Only
/// asked on Windows, because the folder is then open in a way that nobody is refused for (`odd_border::quiet`). Gives
/// no when the folder cannot be read.
pub fn disk_names(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let (folder, like) = (units(ask)?, maybe_path(ask)?);
    call.check()?;
    let mut lister = list::Lister::default();
    let read = lister.list(&folder, None) == list::State::Read;
    let listing = &lister.listing;
    let names = listing.items.iter().map(|item| item.units(&listing.names).collect::<Units>());
    let names: Vec<_> =
        names.filter(|name| like.as_ref().is_none_or(|like| crate::fold::same_without_capitals(name, like))).collect();
    Ok(Answer::new().yes(read).list(names.iter(), |to, name| to.bytes(&bytes_of(name))))
}

/// One entry was looked at on the disk, and the index is brought in line with what came back: it is there (its
/// size, time and flags are taken), it is gone (it leaves the index, unless it is a root), or there was no clear
/// answer (it stays as it is, and its root is marked as away when that did not answer either). Gives its row, if
/// it is still an entry, and whether anything changed.
pub fn index_refresh(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let path = units(ask)?;
    let now = seen(ask)?;
    let (gone, root_away) = (ask.yes()?, ask.yes()?);
    call.check()?;
    let mut index = write(&kept.index);
    let Some(id) = index.find_path(&path) else {
        return Ok(Answer::new().count(0).yes(false));
    };
    let before = index.version;
    let root = index.root_above(id);
    let mut shown = vec![id];
    match now {
        None if gone && index.flags(id) & ROOT == 0 => {
            index.remove(id);
            shown.clear();
        }
        // Kept as it is, and everything below it too. The next scan of the root says more.
        None if root_away => index.set_flag(root, OFFLINE, true),
        None => {}
        Some(now) => {
            let folder = index.is_folder(id);
            if folder == (now.flags & FOLDER != 0) {
                // A folder's time is the one its last listing was made against. A look at it is no listing.
                let changed = if folder { index.changed(id) } else { now.changed };
                index.set_info(id, now.size, changed, now.flags);
            }
            // It answered, so its root is there again.
            index.set_flag(root, OFFLINE, false);
        }
    }
    let changed = index.version != before;
    Ok(rows(&index, Answer::new(), shown).yes(changed))
}

/// A path as the app took it apart: all of it, the folder it lies in (empty for none) and its last part.
struct Place {
    path: Units,
    folder: Units,
    name: Units,
}

fn place(ask: &mut Ask) -> Result<Place> {
    Ok(Place { path: units(ask)?, folder: units(ask)?, name: units(ask)? })
}

/// The folder a new entry would lie in, when the index reads that folder.
fn open_folder(index: &Index, place: &Place) -> Option<i32> {
    if place.folder.is_empty() {
        return None;
    }
    index.find_path(&place.folder).filter(|&folder| index.flags(folder) & (NO_ENTER | FOLDER) == FOLDER)
}

/// Before the disk is asked about paths that the system reported: which of them the index cares about at all.
/// For each a count (1: it is an entry, or lies directly in a folder that is read; 2: it is an entry and no root;
/// 4: that entry is written differently than the path says) and the path of the root it lies below, empty for none.
pub fn index_look(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let places = ask.list(place)?;
    call.check()?;
    let index = read(&kept.index);
    Ok(Answer::new().list(places.iter(), |to, place| {
        let mut what = 0;
        match index.find_path(&place.path) {
            Some(id) => {
                what |= 1;
                if index.flags(id) & ROOT == 0 {
                    what |= 2;
                    if name_of(&index, id) != place.name {
                        what |= 4;
                    }
                }
            }
            None if open_folder(&index, place).is_some() => what |= 1,
            None => {}
        }
        let root = index.root_of(&place.path).and_then(|(root, _)| index.root_path_of(root));
        to.count(what).bytes(&bytes_of(root.unwrap_or_default()))
    }))
}

/// One path that changed, with what the disk said about it afterwards.
struct Step {
    place: Place,
    now: Option<Seen>,
    /// Nothing came back for the path, and the disk says clearly that it is gone.
    gone: bool,
    /// How the disk spells the name, when that was in doubt.
    spelled: Option<Units>,
    /// A rename: where it was before.
    old: Option<(Place, Option<Seen>, bool)>,
}

/// Paths that changed, as the system reported them, each with what the disk says now: the index is made to agree,
/// in one go with nobody in between. Gives whether anything changed, the new folders that have to be read, and the
/// folders with a new name or place that have to be caught up with: what changed in them shortly before was
/// reported with their old path, where the disk has nothing any more, and a scan may have looked there too.
pub fn index_apply(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let steps = ask.list(|ask| {
        let place = place(ask)?;
        let now = seen(ask)?;
        let gone = ask.yes()?;
        let spelled = maybe_path(ask)?;
        let old = if ask.yes()? { Some((self::place(ask)?, seen(ask)?, ask.yes()?)) } else { None };
        Ok(Step { place, now, gone, spelled, old })
    })?;
    let (excluded, mounts): (Vec<Units>, Vec<Units>) = (ask.list(units)?, ask.list(units)?);
    call.check()?;
    let mut index = write(&kept.index);
    let index = &mut *index;
    let rules = Rules::new(!index.case_sensitive, &excluded, mounts, &[]);
    let before = index.version;
    let (mut new_folders, mut moved) = (Vec::new(), Vec::new());
    for step in &steps {
        if let Some((old, old_now, old_gone)) = &step.old {
            if let Some(id) = renamed(index, &rules, step, old, old_now.is_some()) {
                if index.flags(id) & (FOLDER | NO_ENTER) == FOLDER {
                    moved.push(path_of(index, id));
                }
                continue;
            }
            agree(index, &rules, old, old_now.as_ref(), *old_gone, None, &mut new_folders);
        }
        agree(index, &rules, &step.place, step.now.as_ref(), step.gone, step.spelled.as_deref(), &mut new_folders);
    }
    let changed = index.version != before;
    let answer = Answer::new().yes(changed).list(new_folders.iter(), |to, path| to.bytes(&bytes_of(path)));
    Ok(answer.list(moved.iter(), |to, path| to.bytes(path)))
}

/// A rename keeps what the index knows below a folder. Only done when the disk agrees that it happened: then the
/// number of the entry comes back.
fn renamed(index: &mut Index, rules: &Rules, step: &Step, old: &Place, old_is_there: bool) -> Option<i32> {
    let now = step.now.as_ref()?;
    // Where capitals don't count, a rename that only changes them leaves the old path "there".
    let only_capitals = !index.case_sensitive && crate::fold::same_without_capitals(&old.path, &step.place.path);
    if old_is_there && !only_capitals {
        return None;
    }
    let mut id = index.find_path(&old.path).filter(|&id| index.flags(id) & ROOT == 0)?;
    let folder = index.is_folder(id);
    if folder != (now.flags & FOLDER != 0) {
        return None;
    }
    let above = open_folder(index, &step.place)?;
    let name = step.spelled.as_deref().unwrap_or(&step.place.name);
    if name.is_empty() {
        return None;
    }
    if let Some(other) = index.find(above, name).filter(|&other| other != id) {
        index.remove(other); // it was written over
    }
    if !index.is_valid(id) {
        return None; // it lay below what was written over
    }
    let enter = !folder || (now.enter && !rules.keeps_out(name, &step.place.path));
    if index.parent(id) != above {
        index.move_to(id, above);
    }
    if name_of(index, id) != name {
        id = index.rename(id, name);
    }
    let changed = if folder { index.changed(id) } else { now.changed };
    index.set_info(id, now.size, changed, now.flags);
    if folder && !enter && index.flags(id) & NO_ENTER == 0 {
        index.remove_inside(id);
        index.set_flag(id, NO_ENTER, true);
        index.set_flag(id, LISTED, false);
    }
    Some(id)
}

/// Makes the index say about one path what the disk says.
fn agree(
    index: &mut Index,
    rules: &Rules,
    place: &Place,
    now: Option<&Seen>,
    gone: bool,
    spelled: Option<&[u16]>,
    new_folders: &mut Vec<Units>,
) {
    let mut id = index.find_path(&place.path);
    let Some(now) = now else {
        // Only what the disk clearly says is gone. When its root is away, everything on it gives an error.
        if let Some(id) = id.filter(|&id| gone && index.flags(id) & ROOT == 0) {
            index.remove(id);
        }
        return;
    };
    let folder = now.flags & FOLDER != 0;
    if id.is_some_and(|id| index.flags(id) & ROOT != 0) {
        return;
    }
    if let Some(other) = id.filter(|&id| index.is_folder(id) != folder) {
        index.remove(other);
        id = None;
    }
    if let Some(mut id) = id {
        // The same entry, written differently on the disk (capitals; on macOS also the form of letters with marks).
        if let Some(spelled) = spelled
            && name_of(index, id) != spelled
            && index.find(index.parent(id), spelled) == Some(id)
        {
            id = index.rename(id, spelled);
        }
        // A folder's time is the one its last listing was made against. A change that was reported is no listing.
        let changed = if folder { index.changed(id) } else { now.changed };
        index.set_info(id, now.size, changed, now.flags);
        return;
    }
    let Some(above) = open_folder(index, place) else { return };
    if place.name.is_empty() || index.root_of_path(&place.path).is_some() {
        return;
    }
    let enter = folder && now.enter && !rules.keeps_out(&place.name, &place.path);
    // Time 0 for a new folder: whatever happens, the next catch-up lists it.
    let changed = if folder { 0 } else { now.changed };
    let closed = if folder && !enter { NO_ENTER } else { 0 };
    index.add(above, &place.name, now.size, changed, now.flags | closed);
    if enter {
        new_folders.push(place.path.clone());
    }
}

/// The biggest files, everywhere or below one folder. Gives no when that folder is not in the index, else their
/// rows, in no order. Of files of one size, those with the smaller numbers are taken.
pub fn index_biggest_files(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let wanted = many(ask.number()?);
    let folder = maybe_path(ask)?;
    call.check()?;
    let index = read(&kept.index);
    let marked = match folder.map(|folder| below(&index, &[folder])) {
        Some(None) => return Ok(Answer::new().yes(false)),
        Some(Some((marked, _))) => Some(marked),
        None => None,
    };
    let files = (0..index.count()).filter(|&at| index.flags[at] & (DELETED | FOLDER) == 0);
    let ids = biggest(files, wanted, marked.as_deref(), call, |at| index.size[at])?;
    Ok(rows(&index, Answer::new().yes(true), ids))
}

/// The folders with the most bytes below them, everywhere or below one folder. Gives no when that folder is not
/// in the index, else for each its name, its path, the bytes and the files below it, in no order.
pub fn index_biggest_folders(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let wanted = many(ask.number()?);
    let folder = maybe_path(ask)?;
    call.check()?;
    let index = read(&kept.index);
    let marked = match folder.map(|folder| below(&index, &[folder])) {
        Some(None) => return Ok(Answer::new().yes(false)),
        Some(Some((mut marked, tops))) => {
            // The folder that was asked about is not one of the folders in it.
            tops.iter().for_each(|&top| marked[top as usize] = false);
            Some(marked)
        }
        None => None,
    };
    let totals = totals(&kept, &index, call)?;
    let folders = (0..index.count()).filter(|&at| index.flags[at] & (DELETED | FOLDER) == FOLDER);
    let ids = biggest(folders, wanted, marked.as_deref(), call, |at| totals.bytes[at])?;
    Ok(Answer::new().yes(true).list(ids.into_iter(), |to, id| {
        let at = id as usize;
        let to = to.bytes(&bytes_of(&name_of(&index, id))).bytes(&path_of(&index, id));
        to.number(totals.bytes[at]).number(totals.files[at])
    }))
}

/// The `wanted` entries with the most of something. Of those with as much, the ones with the smaller numbers.
fn biggest(
    entries: impl Iterator<Item = usize>,
    wanted: usize,
    marked: Option<&[bool]>,
    call: &Call,
    size: impl Fn(usize) -> i64,
) -> Result<Vec<i32>> {
    let mut best: BinaryHeap<Reverse<(i64, Reverse<i32>)>> = BinaryHeap::new();
    for (seen, at) in entries.enumerate() {
        if seen & 0xFFFF == 0 {
            call.check()?;
        }
        if wanted == 0 || marked.is_some_and(|marked| !marked[at]) {
            continue;
        }
        let one = (size(at), Reverse(at as i32));
        if best.len() < wanted {
            best.push(Reverse(one));
        } else if best.peek().is_some_and(|Reverse(least)| one > *least) {
            best.pop();
            best.push(Reverse(one));
        }
    }
    Ok(best.into_iter().map(|Reverse((_, Reverse(id)))| id).collect())
}

/// What is directly in a folder, for a list of what takes the room: no when the folder is not in the index, else
/// for each its name, its path, its bytes (a folder: all below it), its files, and whether it is a folder.
pub fn index_inside(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let folder = units(ask)?;
    call.check()?;
    let index = read(&kept.index);
    let Some(id) = index.find_path(&folder).filter(|&id| index.is_folder(id)) else {
        return Ok(Answer::new().yes(false));
    };
    let totals = totals(&kept, &index, call)?;
    let mut inside = Vec::new();
    index.children(id, &mut inside);
    Ok(Answer::new().yes(true).list(inside.into_iter(), |to, id| {
        let at = id as usize;
        let folder = index.is_folder(id);
        let (bytes, files) = if folder { (totals.bytes[at], totals.files[at]) } else { (index.size[at], 1) };
        let to = to.bytes(&bytes_of(&name_of(&index, id))).bytes(&path_of(&index, id));
        to.number(bytes).number(files).yes(folder)
    }))
}

/// Files below the folders that have the same size as another one there, as the first step of looking for files
/// with the same content: for each size its files. No folders, no links, nothing that is only in a cloud (its
/// data must not be read), nothing smaller than asked. The sizes come in the order of their first file.
pub fn index_same_size(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let folders = ask.list(units)?;
    let smallest = ask.number()?;
    call.check()?;
    let index = read(&kept.index);
    let Some((marked, _)) = below(&index, &folders) else {
        return Ok(Answer::new().count(0));
    };
    let fits = |at: &usize| {
        marked[*at] && index.flags[*at] & (DELETED | FOLDER | LINK | CLOUD) == 0 && index.size[*at] >= smallest
    };
    let mut files: Vec<(i64, i32)> = (0..index.count()).filter(fits).map(|at| (index.size[at], at as i32)).collect();
    call.check()?;
    files.sort_unstable();
    let mut groups: Vec<&[(i64, i32)]> =
        files.chunk_by(|one, other| one.0 == other.0).filter(|group| group.len() > 1).collect();
    groups.sort_unstable_by_key(|group| group[0].1);
    call.check()?;
    Ok(Answer::new().list(groups.into_iter(), |to, group| {
        to.number(group[0].0).list(group.iter(), |to, &(_, id)| to.bytes(&path_of(&index, id)))
    }))
}

/// Every extension that a name in the index has, as it is searched. The app says which of them it can read.
pub fn index_extensions(ask: &mut Ask, _: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let index = read(&kept.index);
    let names: Vec<&str> = index.extensions.names().collect();
    Ok(Answer::new().list(names.into_iter(), Answer::text))
}

/// The files below the folders whose text can be read: with one of the given extensions, not empty, no link, and
/// not only in a cloud (reading such a file would fetch it). Each with its path, size and time. Taken in pieces,
/// so that a change to the index never waits long for this. Gives no when the entries got new numbers meanwhile.
pub fn index_readable(ask: &mut Ask, call: &Call) -> Result<Answer> {
    const PIECE: usize = 16384;
    let kept = INDEXES.get(ask.number()?)?;
    let folders = ask.list(units)?;
    let readable: HashSet<String> = ask.list(|ask| Ok(ask.text()?.to_owned()))?.into_iter().collect();
    call.check()?;
    let (epoch, count, marked, wanted) = {
        let index = read(&kept.index);
        let Some((marked, _)) = below(&index, &folders) else {
            return Ok(Answer::new().yes(true).count(0));
        };
        // The numbers of extensions begin at 1: 0 is a name without one, which nobody reads.
        let wanted: Vec<bool> =
            std::iter::once(false).chain(index.extensions.names().map(|name| readable.contains(name))).collect();
        (index.epoch, index.count(), marked, wanted)
    };
    let mut found = Vec::new();
    for from in (0..count).step_by(PIECE) {
        call.check()?;
        let index = read(&kept.index);
        if index.epoch != epoch {
            return Ok(Answer::new().yes(false));
        }
        let end = count.min(index.count()).min(from + PIECE);
        for (at, &inside) in marked.iter().enumerate().take(end).skip(from) {
            if !inside || index.flags[at] & (DELETED | FOLDER | LINK | CLOUD) != 0 || index.size[at] == 0 {
                continue;
            }
            // An extension that came after the list was made is one the app was not asked about.
            if wanted.get(usize::from(index.extension[at])) == Some(&true) {
                found.push((path_of(&index, at as i32), index.size[at], index.changed[at]));
            }
        }
    }
    Ok(Answer::new()
        .yes(true)
        .list(found.iter(), |to, (path, size, changed)| to.bytes(path).number(*size).number(*changed)))
}

/// Fills this index from a file. Gives yes and what the app gave along when it saved, or no and why not. A file
/// that can't be used is no error: the app then reads the disk again.
pub fn index_read(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let kept = INDEXES.get(ask.number()?)?;
    let path = ask.path()?;
    call.check()?;
    let loaded = match std::fs::read(&path) {
        Ok(bytes) => store::read(&bytes).map_err(str::to_owned),
        Err(error) => Err(error.to_string()),
    };
    let mut index = write(&kept.index);
    Ok(match loaded {
        Ok((loaded, _)) if loaded.case_sensitive != index.case_sensitive => {
            Answer::new().yes(false).text("it is from a system with other rules about capitals")
        }
        Ok((loaded, meta)) => {
            index.take(loaded);
            Answer::new().yes(true).bytes(&meta)
        }
        Err(why) => Answer::new().yes(false).text(&why),
    })
}
