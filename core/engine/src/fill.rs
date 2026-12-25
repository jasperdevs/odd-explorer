//! Brings the index in line with the disk: reads folders with several threads and puts what they hold into the
//! index, takes out what is gone. Reading and making the names ready (folding them) happens on every thread at
//! once. Only the short moment in which a folder's entries go into the index is one after the other.

use crate::fold;
use crate::index::{
    self, CLOUD, DELETED, FOLDER, FROM_DISK, Index, JUST_CHANGED, LISTED, NO_ENTER, Name, OFFLINE, ROOT,
};
use crate::list::{self, LEFT_OUT, Lister, Listing, State};
use crate::rules::{Rules, Units};
use crate::scan::{Done, Pile};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Mutex, PoisonError, RwLock, RwLockReadGuard, RwLockWriteGuard};
use std::time::Duration;

const SEPARATOR: u16 = std::path::MAIN_SEPARATOR as u16;
/// Only while one folder is put in: an entry that the disk still has. Never leaves `apply`.
const SEEN: u16 = 0x4000;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Mode {
    /// List every folder and compare it with the index.
    Full,
    /// Only list folders whose own time changed or that were never listed. Of the others only the time is asked.
    CatchUp,
    /// List the given folders. Go into folders only when they are new.
    Shallow,
}

/// Where a scan begins.
pub struct Seed {
    pub id: i32,
    pub path: Units,
    /// List it, or only look whether its time changed.
    pub list: bool,
}

/// What a scan counts on the way, for whoever shows it.
#[derive(Default)]
pub struct Counts {
    /// Entries that were read from the disk.
    pub entries: AtomicU64,
    /// Folders that are there but may not be read.
    pub unreadable: AtomicU64,
    /// Folders that are only in a cloud. Looking into them would fetch them.
    pub cloud_folders: AtomicU64,
}

/// What one folder holds, ready for the index: every name as written and as searched, all in two blocks.
#[derive(Default)]
pub struct Found {
    raw: Vec<u8>,
    folded: Vec<u8>,
    items: Vec<FoundItem>,
    units: Vec<u16>,
}

struct FoundItem {
    raw: (usize, usize),
    folded: (usize, usize),
    size: i64,
    changed: i64,
    /// What the disk says, and NO_ENTER for a folder that nobody looks into.
    flags: u16,
    /// Which entry of the listing it is.
    at: usize,
}

impl Found {
    pub fn clear(&mut self) {
        self.raw.clear();
        self.folded.clear();
        self.items.clear();
    }

    pub fn add(&mut self, name: impl Iterator<Item = u16>, size: i64, changed: i64, flags: u16, at: usize) {
        self.units.clear();
        self.units.extend(name);
        let (raw, folded) = (self.raw.len(), self.folded.len());
        index::wtf8(&self.units, &mut self.raw);
        fold::fold(&self.units, &mut self.folded);
        let flags = flags & (FROM_DISK | NO_ENTER);
        let (raw, folded) = ((raw, self.raw.len()), (folded, self.folded.len()));
        self.items.push(FoundItem { raw, folded, size, changed, flags, at });
    }

    /// Everything of a listing that the rules did not leave out.
    pub fn take(&mut self, listing: &Listing) {
        self.clear();
        for (at, item) in listing.items.iter().enumerate() {
            if item.flags & LEFT_OUT == 0 {
                self.add(item.units(&listing.names), item.size, item.changed, item.flags, at);
            }
        }
    }

    fn name(&self, item: &FoundItem) -> Name<'_> {
        Name { raw: &self.raw[item.raw.0..item.raw.1], folded: &self.folded[item.folded.0..item.folded.1] }
    }
}

/// What is in every folder, made in two passes, for a scan that compares many folders with the disk. It is a
/// picture of one moment: entries that are added later are not in it. The scan adds those itself and knows them.
pub struct Children {
    start: Vec<u32>,
    children: Vec<i32>,
}

impl Children {
    pub fn new(index: &Index) -> Self {
        let count = index.count();
        let mut start = vec![0u32; count + 2];
        let living = |at: usize| index.parent[at] >= 0 && index.flags[at] & DELETED == 0;
        for at in (0..count).filter(|&at| living(at)) {
            start[index.parent[at] as usize + 2] += 1;
        }
        for at in 2..start.len() {
            start[at] += start[at - 1];
        }
        let mut children = vec![0; start[count + 1] as usize];
        for at in (0..count).filter(|&at| living(at)) {
            let place = &mut start[index.parent[at] as usize + 1];
            children[*place as usize] = at as i32;
            *place += 1;
        }
        Self { start, children }
    }

    /// Puts what is in every folder into an order, on several threads when there is much.
    pub fn sort(&mut self, threads: usize, order: impl Fn(&i32, &i32) -> std::cmp::Ordering + Sync) {
        let start = &self.start;
        let folders = start.len() - 1;
        let parts = if self.children.len() < 50_000 { 1 } else { threads.clamp(1, 16) };
        // Each thread gets a row of folders, and with it the piece of the list that holds what is in them.
        let mut rest = &mut self.children[..];
        let (mut first, mut taken) = (0, 0);
        std::thread::scope(|scope| {
            for part in 1..=parts {
                let wanted = (start[folders] as usize * part / parts) as u32;
                let end = if part == parts { folders } else { start.partition_point(|&at| at < wanted).min(folders) };
                let (mine, others) = std::mem::take(&mut rest).split_at_mut(start[end] as usize - taken);
                rest = others;
                let (from, base) = (first, taken);
                let order = &order;
                let mut work = move || {
                    for folder in from..end {
                        let inside = &mut mine[start[folder] as usize - base..start[folder + 1] as usize - base];
                        if inside.len() > 1 {
                            inside.sort_unstable_by(order);
                        }
                    }
                };
                first = end;
                taken = start[end] as usize;
                if part == parts {
                    work()
                } else {
                    scope.spawn(work);
                }
            }
        });
    }

    /// Empty for an entry that was added after this was made.
    pub fn of(&self, folder: i32) -> &[i32] {
        let at = folder as usize;
        if at + 1 < self.start.len() {
            &self.children[self.start[at] as usize..self.start[at + 1] as usize]
        } else {
            &[]
        }
    }
}

impl Index {
    /// Puts what a folder holds on disk into the index, and takes out what is no longer there. `go_on` hears of
    /// every folder inside that the scan has to look at next: which entry of the listing, its number, and whether
    /// to list it or only to look at its time.
    pub fn apply(
        &mut self,
        folder: i32,
        found: &Found,
        (folder_changed, just_changed): (i64, bool),
        mode: Mode,
        children: Option<&Children>,
        mut go_on: impl FnMut(usize, i32, bool),
    ) {
        if !self.is_valid(folder) || !self.is_folder(folder) {
            return;
        }
        let fresh = self.inside(folder) == 0;
        let mut seen = Vec::new();
        for item in &found.items {
            let name = found.name(item);
            let is_folder = item.flags & FOLDER != 0;
            let enter = is_folder && item.flags & NO_ENTER == 0;
            let mut known = if fresh { None } else { self.find_name(folder, name) };
            if let Some(id) = known
                && self.is_folder(id) != is_folder
            {
                self.remove(id); // a file became a folder, or the other way round
                known = None;
            }
            let Some(id) = known else {
                let id = self.add_name(folder, name, item.size, item.changed, item.flags);
                if !fresh {
                    self.flags[id as usize] |= SEEN;
                    seen.push(id);
                }
                if enter {
                    go_on(item.at, id, true);
                }
                continue;
            };
            if self.flags[id as usize] & SEEN == 0 {
                self.flags[id as usize] |= SEEN;
                seen.push(id);
            }
            // A folder's time is set when it is listed itself: until then the old one says "not looked at yet". One
            // that nobody enters is never listed.
            self.set_info(id, item.size, if enter { self.changed(id) } else { item.changed }, item.flags);
            if !is_folder {
                continue;
            }
            if !enter {
                if self.flags(id) & NO_ENTER == 0 {
                    // Newly left out, or turned into a link: what was below it leaves the index.
                    self.remove_inside(id);
                    self.set_flag(id, NO_ENTER, true);
                    self.set_flag(id, LISTED, false);
                }
                continue;
            }
            self.set_flag(id, NO_ENTER, false);
            if mode != Mode::Shallow {
                go_on(item.at, id, mode == Mode::Full || children.is_none());
            }
        }
        if !fresh {
            // What the index has in this folder and the disk does not is gone.
            let mut all = Vec::new();
            let before = match children {
                Some(children) => children.of(folder),
                None => {
                    self.children(folder, &mut all);
                    &all
                }
            };
            for &child in before {
                if self.is_valid(child) && self.parent(child) == folder && self.flags(child) & SEEN == 0 {
                    self.remove(child);
                }
            }
            for id in seen {
                self.flags[id as usize] &= !SEEN;
            }
        }
        self.set_flag(folder, LISTED, true);
        self.set_flag(folder, JUST_CHANGED, just_changed);
        self.set_info(folder, 0, folder_changed, self.flags(folder) & FROM_DISK);
    }

    /// A folder that was in the index is not on the disk any more. A root stays, marked: its disk may only be
    /// unplugged, and then its entries are wanted again when it comes back. `path` is where nothing was found: a
    /// folder that was moved or renamed since the scan came to know its path is not gone. Whoever moved it in the
    /// index has it looked at again (`index_apply`).
    pub fn gone(&mut self, folder: i32, path: &[u16]) {
        if !self.is_valid(folder) {
            return;
        }
        if self.flags(folder) & ROOT == 0 && self.find_path(path) != Some(folder) {
            return;
        }
        if self.flags(folder) & ROOT != 0 { self.set_flag(folder, OFFLINE, true) } else { self.remove(folder) }
    }
}

/// A folder that waits to be looked at.
struct Waiting {
    id: i32,
    path: Units,
    list: bool,
    /// Its own time, where the folder above already knows it.
    changed: Option<i64>,
    /// Windows: something may be going on in it. Whether it is so is asked before it is opened. Not for the folders the
    /// scan starts with: that one of them is open only bothers who renames a folder above it.
    maybe_busy: bool,
}

/// While something below a folder is open, Windows lets nobody rename that folder, and who fills a folder often does
/// that right after. So a folder in which something happened within this time is read last, when that is over.
const BUSY: i64 = 250 * 10_000;
/// How often that is looked at again, a tenth of a second apart, before the folder is read all the same.
const ROUNDS: usize = 10;

fn is_busy(changed: i64) -> bool {
    (list::now() - changed).abs() < BUSY
}

/// Looks at the seeds and at everything below them, from several threads, and brings the index in line. `check`
/// is asked before every folder, with its path. An error from it ends the scan, and what is in by then stays.
pub fn scan<E: Send>(
    index: &RwLock<Index>,
    seeds: Vec<Seed>,
    mode: Mode,
    threads: usize,
    rules: &Rules,
    counts: &Counts,
    check: impl Fn(&[u16]) -> Result<(), E> + Sync,
) -> Result<(), E> {
    // Only worth making when there is something to compare with.
    let children = {
        let index = read(index);
        (mode != Mode::Shallow && index.live() > seeds.len()).then(|| Children::new(&index))
    };
    let first: Vec<_> = seeds
        .into_iter()
        .map(|seed| Waiting {
            list: seed.list || children.is_none(),
            id: seed.id,
            path: seed.path,
            changed: None,
            maybe_busy: false,
        })
        .collect();
    let mut scan =
        Scan { index, mode, rules, counts, children: children.as_ref(), wait: cfg!(windows), busy: Mutex::default() };
    scan.all(first, threads, &check)?;
    for round in 1..=ROUNDS {
        let busy = std::mem::take(scan.busy.get_mut().unwrap_or_else(PoisonError::into_inner));
        let Some(one) = busy.first() else { break };
        check(&one.path)?;
        std::thread::sleep(Duration::from_millis(100));
        scan.wait = round < ROUNDS;
        scan.all(busy, threads, &check)?;
    }
    Ok(())
}

pub fn read(index: &RwLock<Index>) -> RwLockReadGuard<'_, Index> {
    index.read().unwrap_or_else(PoisonError::into_inner)
}

pub fn write(index: &RwLock<Index>) -> RwLockWriteGuard<'_, Index> {
    index.write().unwrap_or_else(PoisonError::into_inner)
}

/// What every thread of one scan shares.
struct Scan<'a> {
    index: &'a RwLock<Index>,
    mode: Mode,
    rules: &'a Rules,
    counts: &'a Counts,
    children: Option<&'a Children>,
    /// Whether a folder in which something is going on is left for later, in `busy`.
    wait: bool,
    busy: Mutex<Vec<Waiting>>,
}

/// What one thread keeps from folder to folder, so that it asks for memory only at the start.
#[derive(Default)]
struct Worker {
    lister: Lister,
    found: Found,
    /// The paths of the folders in the listing, with their place in it.
    paths: Vec<(usize, Units)>,
    /// Folders that this folder adds to the pile.
    inside: Vec<Waiting>,
}

impl Scan<'_> {
    /// Goes through these folders and everything below them, on several threads.
    fn all<E: Send>(
        &self,
        first: Vec<Waiting>,
        threads: usize,
        check: &(impl Fn(&[u16]) -> Result<(), E> + Sync),
    ) -> Result<(), E> {
        let pile = Pile::new(first);
        let work = || {
            let mut worker = Worker::default();
            while let Some(folder) = pile.next() {
                let _done = Done(&pile);
                if let Err(error) = check(&folder.path) {
                    pile.stop(Some(error));
                    break;
                }
                if folder.list {
                    self.list(&mut worker, folder);
                } else {
                    self.look(&mut worker, folder);
                }
                pile.add(&mut worker.inside);
            }
        };
        std::thread::scope(|scope| {
            let others: Vec<_> = (1..threads.max(1)).map(|_| scope.spawn(work)).collect();
            // One of them is the thread that asked, so with one thread no other is started and its priority counts.
            work();
            for other in others {
                odd_border::join(other);
            }
        });
        pile.end()
    }

    /// Reads a folder and puts what it holds into the index.
    fn list(&self, worker: &mut Worker, folder: Waiting) {
        if self.wait && folder.maybe_busy && is_busy(worker.lister.time(&folder.path)) {
            return self.later(folder);
        }
        let Worker { lister, found, paths, inside } = worker;
        // Asked before the listing: what changes later than this has a later time, or this one says "just changed".
        let asked = list::now();
        match lister.list(&folder.path, folder.changed) {
            State::Read => {}
            State::Gone => return self.gone(&folder),
            State::Unreadable => {
                self.counts.unreadable.fetch_add(1, Ordering::Relaxed);
                return;
            }
        }
        // Which folders will be looked into is decided here, not while the index is held: it needs whole paths.
        let Listing { names, items, changed } = &mut lister.listing;
        let changed = *changed;
        paths.clear();
        let mut cloud_folders = 0;
        for (at, item) in items.iter_mut().enumerate() {
            if item.flags & FOLDER == 0 {
                continue;
            }
            let mut path = Units::with_capacity(folder.path.len() + 1 + item.name(names).len() / 2);
            path.extend_from_slice(&folder.path);
            if !matches!(path.last(), Some(&last) if last == SEPARATOR || last == b'/' as u16) {
                path.push(SEPARATOR);
            }
            let name_at = path.len();
            path.extend(item.units(names));
            if self.rules.is_root(&path) {
                item.flags |= LEFT_OUT; // a root of its own: it is listed there, not twice
                continue;
            }
            if item.flags & NO_ENTER == 0 && self.rules.keeps_out(&path[name_at..], &path) {
                item.flags |= NO_ENTER;
            }
            cloud_folders += u64::from(item.flags & CLOUD != 0);
            if item.flags & NO_ENTER == 0 {
                paths.push((at, path));
            }
        }
        if cloud_folders > 0 {
            self.counts.cloud_folders.fetch_add(cloud_folders, Ordering::Relaxed);
        }
        found.take(&lister.listing);
        let times = (changed, list::just_changed(changed, asked));
        let items = &lister.listing.items;
        let mut next = paths.drain(..).peekable();
        write(self.index).apply(folder.id, found, times, self.mode, self.children, |at, id, list| {
            // Both come in the order of the listing.
            while next.next_if(|(path_at, _)| *path_at < at).is_some() {}
            if let Some((_, path)) = next.next_if(|(path_at, _)| *path_at == at) {
                // On Windows the time that a folder has noted for a folder inside it is old until somebody opens
                // that one, so there it is asked from the folder itself.
                let known = items[at].changed;
                let changed = if cfg!(windows) || known == 0 { None } else { Some(known) };
                // But when it says that the folder is new, it is.
                let maybe_busy = !list || list::just_changed(known, asked);
                inside.push(Waiting { id, path, list, changed, maybe_busy });
            }
        });
        self.counts.entries.fetch_add(items.len() as u64, Ordering::Relaxed);
    }

    /// A folder could not be listed because it is not there. A root stays and is marked. Any other folder leaves
    /// the index, but only when the disk clearly says that it is gone while its root still answers.
    fn gone(&self, folder: &Waiting) {
        let root = {
            let index = read(self.index);
            if !index.is_valid(folder.id) {
                return;
            }
            let is_root = index.flags(folder.id) & ROOT != 0;
            index.root_path_of(folder.id).filter(|_| !is_root).map(<[u16]>::to_vec)
        };
        // The disk is asked with the index free again.
        match root {
            Some(root) if !list::really_gone(&folder.path, &root) => {
                self.counts.unreadable.fetch_add(1, Ordering::Relaxed);
            }
            _ => write(self.index).gone(folder.id, &folder.path),
        }
    }

    /// Catching up: one question says whether the names in a folder changed since it was last listed. If not,
    /// nothing in it is read, and the folders inside it are looked at the same way.
    fn look(&self, worker: &mut Worker, folder: Waiting) {
        let now = worker.lister.time(&folder.path);
        {
            let index = read(self.index);
            if !index.is_valid(folder.id) {
                return;
            }
            let same = now != 0
                && index.flags(folder.id) & (LISTED | JUST_CHANGED) == LISTED
                && index.changed(folder.id) == now;
            if same {
                for &child in self.children.map_or(&[][..], |children| children.of(folder.id)) {
                    let flags = index.flags(child);
                    if flags & (DELETED | NO_ENTER) != 0 || flags & FOLDER == 0 || index.parent(child) != folder.id {
                        continue;
                    }
                    let mut path = Units::with_capacity(folder.path.len() + 1 + index.raw(child).len());
                    path.extend_from_slice(&folder.path);
                    if !matches!(path.last(), Some(&last) if last == SEPARATOR || last == b'/' as u16) {
                        path.push(SEPARATOR);
                    }
                    index::units_of(index.raw(child), &mut path);
                    worker.inside.push(Waiting { id: child, path, list: false, changed: None, maybe_busy: true });
                }
                return;
            }
        }
        if self.wait && folder.maybe_busy && is_busy(now) {
            return self.later(folder);
        }
        self.list(worker, Waiting { changed: (now != 0).then_some(now), maybe_busy: false, ..folder });
    }

    fn later(&self, folder: Waiting) {
        self.busy.lock().unwrap_or_else(PoisonError::into_inner).push(folder);
    }
}
