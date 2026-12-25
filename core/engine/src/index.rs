//! All names in memory, as columns and not as one thing for each file. An entry is a number, and its row is the
//! same place in every column. The names lie in two blocks of bytes: as written (to show them) and folded (to
//! search them, each followed by a zero byte, in the order of the entries).
//!
//! A number never changes while the engine runs: an entry that is removed is only marked, and one that gets
//! another name gets a new number at the end. `compact` presses the holes out and counts `epoch` up, which
//! tells everybody who still holds old numbers that they are void.
//!
//! It holds, entry for entry, what the index in C# held that was there first (NameIndex.cs, deleted when the
//! engine switched to this one).

use crate::fold;
use std::collections::HashMap;

pub const FOLDER: u16 = 1;
pub const HIDDEN: u16 = 2;
pub const SYSTEM: u16 = 4;
pub const LINK: u16 = 8;
pub const CLOUD: u16 = 16;
/// Removed. The row stays until the next `compact`, so that the numbers of a running search stay true.
pub const DELETED: u16 = 32;
pub const ROOT: u16 = 64;
pub const OFFLINE: u16 = 128;
/// A folder that is an entry but is never opened: a link, left out by the user, another disk, only in a cloud.
pub const NO_ENTER: u16 = 256;
/// What is in the folder was read at least once.
pub const LISTED: u16 = 512;
/// The folder had changed only a moment before it was read. The clock that stamps folders goes in steps, so what
/// changed right after may have left the same time on it: the next catching up reads it again whatever its time says.
pub const JUST_CHANGED: u16 = 1024;
/// What a listing of a folder decides. The rest is the index's own.
pub const FROM_DISK: u16 = FOLDER | HIDDEN | SYSTEM | LINK | CLOUD;

const NO_PARENT: i32 = -1;
const EMPTY: i32 = -1;
const WAS_USED: i32 = -2;
const SLASH: u16 = b'/' as u16;
const BACK: u16 = b'\\' as u16;
const SEPARATOR: u16 = std::path::MAIN_SEPARATOR as u16;

pub struct Index {
    pub case_sensitive: bool,
    /// -1 for a root.
    pub(crate) parent: Vec<i32>,
    /// Where each name begins in `raw`, and one more for the end of the last.
    pub(crate) raw_at: Vec<u32>,
    pub(crate) folded_at: Vec<u32>,
    /// Files: bytes. Folders: how many entries are directly in them.
    pub(crate) size: Vec<i64>,
    /// When it was last written, in the ticks of .NET.
    pub(crate) changed: Vec<i64>,
    pub(crate) flags: Vec<u16>,
    pub(crate) extension: Vec<u16>,
    /// How likely somebody wants what lies here, see `place_of`.
    pub(crate) place: Vec<i8>,
    pub(crate) depth: Vec<u8>,
    /// The names as written. A name that is written exactly as it is searched (small plain letters, as most are)
    /// is not here a second time: its part of this block is empty.
    pub(crate) raw: Vec<u8>,
    pub(crate) folded: Vec<u8>,
    /// Finds "this name in this folder" without a list for every folder: the numbers of the entries, placed by
    /// folder and folded name. -1 is empty, -2 was used.
    pub(crate) slots: Vec<i32>,
    pub(crate) slots_used: usize,
    pub(crate) live: usize,
    pub(crate) folders: usize,
    pub(crate) roots: Vec<(i32, Vec<u16>)>,
    pub(crate) extensions: Extensions,
    /// Goes up with every change.
    pub version: u64,
    /// Goes up when the entries got new numbers.
    pub epoch: u32,
    /// True as long as every folder has a smaller number than what is in it.
    pub(crate) ordered: bool,
}

/// A name, ready for the index: as written (UTF-8 that also holds half pairs) and as searched.
#[derive(Clone, Copy)]
pub struct Name<'a> {
    pub raw: &'a [u8],
    pub folded: &'a [u8],
}

/// Makes names ready, with memory that is used again for the next one.
#[derive(Default)]
pub struct Ready {
    raw: Vec<u8>,
    folded: Vec<u8>,
}

impl Ready {
    pub fn name(&mut self, units: &[u16]) -> Name<'_> {
        self.raw.clear();
        self.folded.clear();
        wtf8(units, &mut self.raw);
        fold::fold(units, &mut self.folded);
        Name { raw: &self.raw, folded: &self.folded }
    }
}

/// One entry, for whoever compares or shows it.
pub struct Row<'a> {
    pub parent: i32,
    pub raw: &'a [u8],
    pub folded: &'a [u8],
    pub size: i64,
    pub changed: i64,
    pub flags: u16,
    pub extension: &'a str,
    pub place: i8,
    pub depth: u8,
}

impl Index {
    pub fn new(case_sensitive: bool) -> Self {
        Self {
            case_sensitive,
            parent: Vec::new(),
            raw_at: vec![0],
            folded_at: vec![0],
            size: Vec::new(),
            changed: Vec::new(),
            flags: Vec::new(),
            extension: Vec::new(),
            place: Vec::new(),
            depth: Vec::new(),
            raw: Vec::new(),
            folded: Vec::new(),
            slots: vec![EMPTY; 64],
            slots_used: 0,
            live: 0,
            folders: 0,
            roots: Vec::new(),
            extensions: Extensions::default(),
            version: 0,
            epoch: 0,
            ordered: true,
        }
    }

    // ---- reading ----

    /// Entries, the removed ones too.
    pub fn count(&self) -> usize {
        self.parent.len()
    }
    pub fn live(&self) -> usize {
        self.live
    }
    pub fn folders(&self) -> usize {
        self.folders
    }
    pub fn is_valid(&self, id: i32) -> bool {
        usize::try_from(id).is_ok_and(|at| at < self.count() && self.flags[at] & DELETED == 0)
    }
    pub fn is_folder(&self, id: i32) -> bool {
        self.flags[id as usize] & FOLDER != 0
    }
    pub fn flags(&self, id: i32) -> u16 {
        self.flags[id as usize]
    }
    pub fn parent(&self, id: i32) -> i32 {
        self.parent[id as usize]
    }
    pub fn changed(&self, id: i32) -> i64 {
        self.changed[id as usize]
    }
    /// How many entries are directly in a folder.
    pub fn inside(&self, id: i32) -> i64 {
        if self.is_folder(id) { self.size[id as usize] } else { 0 }
    }
    /// The name as it is searched, without the zero byte after it.
    pub fn folded(&self, id: i32) -> &[u8] {
        let at = id as usize;
        &self.folded[self.folded_at[at] as usize..self.folded_at[at + 1] as usize - 1]
    }
    /// The name as the system wrote it, as UTF-8 that also holds half pairs. For a root its whole path.
    pub fn raw(&self, id: i32) -> &[u8] {
        let at = id as usize;
        let raw = &self.raw[self.raw_at[at] as usize..self.raw_at[at + 1] as usize];
        if raw.is_empty() { self.folded(id) } else { raw }
    }
    pub fn size(&self, id: i32) -> i64 {
        self.size[id as usize]
    }
    pub fn row(&self, id: i32) -> Row<'_> {
        let at = id as usize;
        Row {
            parent: self.parent[at],
            raw: self.raw(id),
            folded: self.folded(id),
            size: self.size[at],
            changed: self.changed[at],
            flags: self.flags[at],
            extension: self.extensions.name(self.extension[at]),
            place: self.place[at],
            depth: self.depth[at],
        }
    }
    pub fn roots(&self) -> impl Iterator<Item = (i32, &[u16])> {
        self.roots.iter().map(|(id, path)| (*id, path.as_slice()))
    }

    /// The name as somebody reads it. For a root that is the last part of its path.
    pub fn name(&self, id: i32, to: &mut Vec<u16>) {
        let from = to.len();
        units_of(self.raw(id), to);
        if self.flags[id as usize] & ROOT != 0 {
            let leaf = last_part(&to[from..]).to_vec();
            to.truncate(from);
            to.extend(leaf);
        }
    }

    /// The path of the folder that an entry lies in, without a separator at its end, but for a drive.
    pub fn folder_path(&self, id: i32, to: &mut Vec<u16>) {
        let parent = self.parent[id as usize];
        if parent >= 0 {
            return self.path(parent, to);
        }
        let mut path = Vec::new();
        units_of(self.raw(id), &mut path);
        let either = |unit: &u16| *unit == SLASH || *unit == BACK;
        let end = path.iter().rposition(|unit| !either(unit)).map_or(0, |last| last + 1);
        match path[..end].iter().rposition(either) {
            None => {}
            Some(0) => to.push(path[0]),
            Some(cut) => {
                to.extend(&path[..cut]);
                if path[cut - 1] == u16::from(b':') {
                    to.push(SEPARATOR);
                }
            }
        }
    }

    /// The root that an entry lies in. For a root itself.
    pub fn root_above(&self, id: i32) -> i32 {
        let mut at = id;
        // The limit only counts for a broken index with a circle in it: never hang.
        for _ in 0..4096 {
            match self.parent[at as usize] {
                parent if parent >= 0 => at = parent,
                _ => break,
            }
        }
        at
    }

    /// Whether the root that an entry lies in is not there right now.
    pub fn is_away(&self, id: i32) -> bool {
        self.flags[self.root_above(id) as usize] & OFFLINE != 0
    }

    /// The extension of an entry as it is searched, without the dot. Empty when it has none.
    pub fn extension(&self, id: i32) -> &str {
        self.extensions.name(self.extension[id as usize])
    }

    /// The path of the root that an entry lies in. For a root its own.
    pub fn root_path_of(&self, id: i32) -> Option<&[u16]> {
        let at = self.root_above(id);
        self.roots.iter().find(|(root, _)| *root == at).map(|(_, path)| path.as_slice())
    }

    /// The whole path of an entry, in UTF-16.
    pub fn path(&self, id: i32, to: &mut Vec<u16>) {
        let mut chain = Vec::new();
        let mut at = id;
        // The limit only counts for a broken index with a circle in it: never hang.
        while at >= 0 && chain.len() < 4096 {
            chain.push(at);
            at = self.parent[at as usize];
        }
        for (place, &part) in chain.iter().rev().enumerate() {
            if place > 0 && !matches!(to.last(), Some(&last) if last == SEPARATOR || last == SLASH) {
                to.push(SEPARATOR);
            }
            units_of(self.raw(part), to);
        }
    }

    /// The memory all of it takes, also what is kept free for growing.
    pub fn memory(&self) -> usize {
        self.parent.capacity() * 4
            + (self.raw_at.capacity() + self.folded_at.capacity()) * 4
            + (self.size.capacity() + self.changed.capacity()) * 8
            + (self.flags.capacity() + self.extension.capacity()) * 2
            + self.place.capacity()
            + self.depth.capacity()
            + self.raw.capacity()
            + self.folded.capacity()
            + self.slots.capacity() * 4
    }

    /// The entry with this name directly in this folder.
    pub fn find(&self, parent: i32, name: &[u16]) -> Option<i32> {
        self.find_name(parent, Ready::default().name(name))
    }

    pub fn find_name(&self, parent: i32, name: Name) -> Option<i32> {
        let mut at = self.slot_for(hash(parent, name.folded));
        for _ in 0..self.slots.len() {
            let id = self.slots[at];
            if id == EMPTY {
                return None;
            }
            if id >= 0 && self.parent[id as usize] == parent && self.is_named(id, name) {
                return Some(id);
            }
            at += 1;
            if at == self.slots.len() {
                at = 0;
            }
        }
        None
    }

    fn is_named(&self, id: i32, name: Name) -> bool {
        if self.folded(id) != name.folded {
            return false;
        }
        // Folding also drops accents, which a file system does not: "résumé" and "resume" are two files.
        let stored = self.raw(id);
        if stored == name.raw {
            return true;
        }
        if self.case_sensitive {
            return false;
        }
        let (mut one, mut other) = (Vec::new(), Vec::new());
        units_of(stored, &mut one);
        units_of(name.raw, &mut other);
        fold::same_without_capitals(&one, &other) || any_form(&one, &other)
    }

    /// The root that a path lies in, the longest one, and what of the path comes after it.
    pub fn root_of<'a>(&self, path: &'a [u16]) -> Option<(i32, &'a [u16])> {
        let mut best: Option<(i32, usize)> = None;
        for (id, root) in &self.roots {
            let Some(start) = path.get(..root.len()) else { continue };
            if best.is_some_and(|(_, length)| root.len() <= length) || !self.same(start, root) {
                continue;
            }
            if path.len() == root.len() || root.last().is_some_and(is_slash) || is_slash(&path[root.len()]) {
                best = Some((*id, root.len()));
            }
        }
        best.map(|(id, length)| (id, &path[length..]))
    }

    /// The entry for a whole path.
    pub fn find_path(&self, path: &[u16]) -> Option<i32> {
        let (mut id, rest) = self.root_of(path)?;
        let mut ready = Ready::default();
        for part in rest.split(is_slash).filter(|part| !part.is_empty()) {
            id = self.find_name(id, ready.name(part))?;
        }
        Some(id)
    }

    /// Two paths or names, the way this system takes them for the same.
    fn same(&self, one: &[u16], other: &[u16]) -> bool {
        if self.case_sensitive { one == other } else { fold::same_without_capitals(one, other) }
    }

    /// Entries directly in a folder that are not removed. A pass over the whole column of parents.
    pub fn children(&self, folder: i32, to: &mut Vec<i32>) {
        // Mostly there is none among the next ones, and to see that, many are compared at once.
        const AT_ONCE: usize = 64;
        for (block, parents) in self.parent.chunks(AT_ONCE).enumerate() {
            if parents.iter().fold(false, |any, &parent| any | (parent == folder)) {
                let from = block * AT_ONCE;
                let found = parents
                    .iter()
                    .enumerate()
                    .filter(|&(at, &parent)| parent == folder && self.flags[from + at] & DELETED == 0);
                to.extend(found.map(|(at, _)| (from + at) as i32));
            }
        }
    }

    /// Everything below the folders that are marked in `marked`, parents before what is in them. It is marked too.
    pub fn below(&self, marked: &mut [bool], from: usize) -> Vec<i32> {
        let mut found = Vec::new();
        loop {
            let mut again = false;
            for at in from..self.count() {
                let parent = self.parent[at];
                if parent < 0 || !marked[parent as usize] || marked[at] || self.flags[at] & DELETED != 0 {
                    continue;
                }
                marked[at] = true;
                found.push(at as i32);
                // Only a folder that is marked after what is in it was passed makes another round necessary.
                again |= !self.ordered && self.flags[at] & FOLDER != 0;
            }
            if !again {
                return found;
            }
        }
    }

    fn below_one(&self, id: i32) -> Vec<i32> {
        let mut marked = vec![false; self.count()];
        marked[id as usize] = true;
        self.below(&mut marked, if self.ordered { id as usize + 1 } else { 0 })
    }

    // ---- changing ----

    /// A folder that is searched. Its name is its whole path, and it is found by the last part of it.
    pub fn add_root(&mut self, path: &[u16]) -> i32 {
        if let Some(id) = self.root_of_path(path) {
            return id;
        }
        let (mut raw, mut folded) = (Vec::new(), Vec::new());
        wtf8(path, &mut raw);
        fold::fold(last_part(path), &mut folded);
        let id = self.add_name(NO_PARENT, Name { raw: &raw, folded: &folded }, 0, 0, FOLDER | ROOT);
        self.roots.push((id, path.to_vec()));
        id
    }

    pub fn root_of_path(&self, path: &[u16]) -> Option<i32> {
        self.roots.iter().find(|(_, root)| self.same(root, path)).map(|(id, _)| *id)
    }

    /// Adds an entry without looking whether it is there already.
    pub fn add(&mut self, parent: i32, name: &[u16], size: i64, changed: i64, flags: u16) -> i32 {
        self.add_name(parent, Ready::default().name(name), size, changed, flags)
    }

    pub fn add_name(&mut self, parent: i32, name: Name, size: i64, changed: i64, flags: u16) -> i32 {
        let id = i32::try_from(self.count()).expect("the index is full");
        if name.raw != name.folded {
            self.raw.extend_from_slice(name.raw);
        }
        self.raw_at.push(end_of(&self.raw));
        self.folded.extend_from_slice(name.folded);
        self.folded.push(0);
        self.folded_at.push(end_of(&self.folded));

        let folder = flags & FOLDER != 0;
        self.parent.push(parent);
        self.size.push(if folder { 0 } else { size });
        self.changed.push(changed);
        self.flags.push(flags);
        self.extension.push(self.extensions.of_name(name.folded));
        self.place.push(0);
        self.depth.push(0);
        self.live += 1;
        self.folders += usize::from(folder);
        self.place_of(id);
        if parent >= 0 {
            self.size[parent as usize] += 1;
            self.put_in_slot(id);
        }
        self.version += 1;
        id
    }

    /// Where a file lies says how likely somebody wants it: Documents before node_modules. Each entry keeps one
    /// small number, the one of its folder plus its own, so that ranking a result costs nothing.
    fn place_of(&mut self, id: i32) {
        let at = id as usize;
        let parent = self.parent[at];
        if parent < 0 {
            let mut path = Vec::new();
            units_of(self.raw(id), &mut path);
            let (mut place, mut depth) = (0, 0);
            for part in path.split(|&unit| unit == SLASH || unit == BACK).filter(|part| !part.is_empty()) {
                if part.last() == Some(&(b':' as u16)) {
                    continue; // the letter of a drive
                }
                depth += 1;
                let mut folded = Vec::new();
                fold::fold(part, &mut folded);
                place += adjust(&folded, true, false, depth);
            }
            self.place[at] = place.clamp(-100, 100) as i8;
            self.depth[at] = depth.min(200) as u8;
            return;
        }
        let depth = (i32::from(self.depth[parent as usize]) + 1).min(255);
        self.depth[at] = depth as u8;
        let flags = self.flags[at];
        let own = adjust(self.folded(id), flags & FOLDER != 0, flags & (HIDDEN | SYSTEM) != 0, depth);
        self.place[at] = (i32::from(self.place[parent as usize]) + own).clamp(-100, 100) as i8;
    }

    fn slot_for(&self, hash: u32) -> usize {
        ((u64::from(hash) * self.slots.len() as u64) >> 32) as usize
    }

    fn put_in_slot(&mut self, id: i32) {
        if (self.slots_used + 1) * 4 > self.slots.len() * 3 {
            // The new table is made from all entries, and this one is among them already.
            self.new_slots(slots_for(self.live.max(16) + self.live / 4));
            return;
        }
        self.put_in_free_slot(id);
    }

    fn put_in_free_slot(&mut self, id: i32) {
        let mut at = self.slot_for(hash(self.parent[id as usize], self.folded(id)));
        while self.slots[at] >= 0 {
            at += 1;
            if at == self.slots.len() {
                at = 0;
            }
        }
        self.slots_used += usize::from(self.slots[at] == EMPTY);
        self.slots[at] = id;
    }

    fn take_from_slot(&mut self, id: i32) {
        let mut at = self.slot_for(hash(self.parent[id as usize], self.folded(id)));
        for _ in 0..self.slots.len() {
            match self.slots[at] {
                EMPTY => return,
                found if found == id => {
                    self.slots[at] = WAS_USED;
                    return;
                }
                _ => {}
            }
            at += 1;
            if at == self.slots.len() {
                at = 0;
            }
        }
    }

    fn new_slots(&mut self, many: usize) {
        self.slots = vec![EMPTY; many.max(16)];
        self.slots_used = 0;
        for at in 0..self.count() {
            if self.flags[at] & DELETED == 0 && self.parent[at] >= 0 {
                self.put_in_free_slot(at as i32);
            }
        }
    }

    /// New size, time and attributes from the disk. Keeps the index's own flags. Says whether anything changed.
    pub fn set_info(&mut self, id: i32, size: i64, changed: i64, from_disk: u16) -> bool {
        let at = id as usize;
        let flags = (self.flags[at] & !FROM_DISK) | (from_disk & FROM_DISK) | (self.flags[at] & FOLDER);
        let folder = flags & FOLDER != 0;
        if (folder || self.size[at] == size) && self.changed[at] == changed && self.flags[at] == flags {
            return false;
        }
        if !folder {
            self.size[at] = size;
        }
        self.changed[at] = changed;
        self.flags[at] = flags;
        self.version += 1;
        true
    }

    pub fn set_flag(&mut self, id: i32, flag: u16, on: bool) {
        let at = id as usize;
        let now = if on { self.flags[at] | flag } else { self.flags[at] & !flag };
        if now != self.flags[at] {
            self.flags[at] = now;
            self.version += 1;
        }
    }

    /// Removes an entry and everything below it.
    pub fn remove(&mut self, id: i32) {
        if !self.is_valid(id) {
            return;
        }
        self.remove_inside(id);
        self.mark_removed(id);
    }

    /// Removes everything below a folder and keeps the folder.
    pub fn remove_inside(&mut self, id: i32) {
        if !self.is_valid(id) || self.inside(id) == 0 {
            return;
        }
        // What is inside first, so that every folder's count ends at zero.
        for below in self.below_one(id).into_iter().rev() {
            self.mark_removed(below);
        }
    }

    fn mark_removed(&mut self, id: i32) {
        let at = id as usize;
        let flags = self.flags[at];
        if flags & DELETED != 0 {
            return;
        }
        let parent = self.parent[at];
        if parent >= 0 {
            self.take_from_slot(id);
            let inside = &mut self.size[parent as usize];
            *inside = (*inside - 1).max(0);
        } else {
            self.roots.retain(|(root, _)| *root != id);
        }
        self.flags[at] = flags | DELETED;
        self.live -= 1;
        self.folders -= usize::from(flags & FOLDER != 0);
        self.version += 1;
    }

    /// Gives an entry another name. It gets a new number, which comes back, because the folded names lie in the
    /// order of the numbers. What was in a folder hangs below the new number afterwards.
    pub fn rename(&mut self, id: i32, name: &[u16]) -> i32 {
        let at = id as usize;
        let parent = self.parent[at];
        if parent < 0 {
            return id;
        }
        let inside = self.inside(id);
        let new = self.add(parent, name, self.size[at], self.changed[at], self.flags[at]);
        if inside > 0 {
            for child in 0..self.count() {
                if self.parent[child] != id || self.flags[child] & DELETED != 0 {
                    continue;
                }
                self.take_from_slot(child as i32);
                self.parent[child] = new;
                self.put_in_slot(child as i32);
            }
            self.size[new as usize] = inside;
            self.size[at] = 0;
            self.ordered = false;
            self.place_below(new);
        }
        self.mark_removed(id);
        new
    }

    /// Hangs an entry below another folder. It keeps its number and what is below it.
    pub fn move_to(&mut self, id: i32, folder: i32) {
        let at = id as usize;
        let old = self.parent[at];
        if old < 0 || old == folder {
            return;
        }
        self.take_from_slot(id);
        let inside = &mut self.size[old as usize];
        *inside = (*inside - 1).max(0);
        self.parent[at] = folder;
        self.size[folder as usize] += 1;
        self.put_in_slot(id);
        self.ordered &= folder < id;
        self.place_of(id);
        if self.inside(id) > 0 {
            self.place_below(id);
        }
        self.version += 1;
    }

    /// Place and depth of everything below a folder hang on the folder: again after it moved or was renamed.
    fn place_below(&mut self, folder: i32) {
        let mut marked = vec![false; self.count()];
        marked[folder as usize] = true;
        for id in self.below(&mut marked, 0) {
            self.place_of(id);
        }
    }

    /// Presses out the removed entries and gives the others new numbers, a folder always before what is in it.
    /// Every number somebody still holds is void afterwards: `epoch` says so. False when there was nothing to do.
    pub fn compact(&mut self) -> bool {
        if self.live == self.count() && self.ordered {
            return false;
        }
        let count = self.count();
        let mut order = Vec::with_capacity(self.live);
        let mut new_id = vec![NO_PARENT; count];
        // Go round until everything is placed whose folder is placed.
        let mut again = true;
        while order.len() < self.live && again {
            again = false;
            for at in 0..count {
                if new_id[at] >= 0 || self.flags[at] & DELETED != 0 {
                    continue;
                }
                let parent = self.parent[at];
                if parent >= 0 && new_id[parent as usize] < 0 {
                    continue;
                }
                new_id[at] = order.len() as i32;
                order.push(at as i32);
                again = true;
            }
        }
        // What is left has no living root above it, which should not happen. It is dropped.
        let mut pressed = Index::new(self.case_sensitive);
        pressed.reserve(order.len(), self.raw.len(), self.folded.len());
        for &old in &order {
            let at = old as usize;
            let parent = self.parent[at];
            let name = Name { raw: self.raw(old), folded: self.folded(old) };
            let size = if self.is_folder(old) { 0 } else { self.size[at] };
            let parent = if parent < 0 { NO_PARENT } else { new_id[parent as usize] };
            let id = pressed.add_name(parent, name, size, self.changed[at], self.flags[at]);
            if parent < 0 {
                let mut path = Vec::new();
                units_of(name.raw, &mut path);
                pressed.roots.push((id, path));
            }
        }
        self.take(pressed);
        true
    }

    /// Forgets everything.
    pub fn clear(&mut self) {
        self.take(Index::new(self.case_sensitive));
    }

    /// Becomes another index, as after loading one from a file. Every number somebody still holds is void.
    pub fn take(&mut self, other: Index) {
        let (version, epoch) = (self.version, self.epoch);
        *self = other;
        self.version = version + 1;
        self.epoch = epoch + 1;
    }

    /// Makes room for so many entries and so many bytes of names, so that nothing has to grow on the way.
    pub fn reserve(&mut self, entries: usize, raw: usize, folded: usize) {
        self.parent.reserve(entries);
        self.raw_at.reserve(entries);
        self.folded_at.reserve(entries);
        self.size.reserve(entries);
        self.changed.reserve(entries);
        self.flags.reserve(entries);
        self.extension.reserve(entries);
        self.place.reserve(entries);
        self.depth.reserve(entries);
        self.raw.reserve(raw);
        self.folded.reserve(folded);
    }

    /// Gives back the memory that growing left unused, once a scan is over. A little stays for what comes next.
    pub fn trim(&mut self) {
        let spare = (self.count() / 64).max(256);
        let entries = self.count() + spare;
        if self.parent.capacity() > entries + entries / 16 {
            self.parent.shrink_to(entries);
            self.raw_at.shrink_to(entries + 1);
            self.folded_at.shrink_to(entries + 1);
            self.size.shrink_to(entries);
            self.changed.shrink_to(entries);
            self.flags.shrink_to(entries);
            self.extension.shrink_to(entries);
            self.place.shrink_to(entries);
            self.depth.shrink_to(entries);
        }
        for names in [&mut self.raw, &mut self.folded] {
            let bytes = names.len() + (names.len() / 64).max(4096);
            if names.capacity() > bytes + bytes / 16 {
                names.shrink_to(bytes);
            }
        }
        let slots = slots_for(self.live);
        if self.slots.len() > slots + slots / 4 {
            self.new_slots(slots);
        }
    }
}

fn is_slash(unit: &u16) -> bool {
    *unit == SEPARATOR || *unit == SLASH
}

fn end_of(block: &[u8]) -> u32 {
    u32::try_from(block.len()).expect("the names of the index are full")
}

/// So many places for so many entries: half as many more, so that a search for a free one stays short.
fn slots_for(live: usize) -> usize {
    live * 3 / 2 + 64
}

/// Where "this name in this folder" is looked for. Eight bytes at a time, multiplied and turned, and mixed once
/// more at the end so that names that differ in one letter land far apart.
fn hash(parent: i32, folded: &[u8]) -> u32 {
    const MIX: u64 = 0x9FB2_1C65_1E98_DF25;
    let mut hash = (u64::from(parent as u32) ^ 0x9E37_79B9_7F4A_7C15).wrapping_mul(0xD6E8_FEB8_6659_FD93);
    let mut eights = folded.chunks_exact(8);
    for eight in &mut eights {
        let eight = u64::from_le_bytes(eight.try_into().expect("eight bytes"));
        hash = (hash.rotate_left(27) ^ eight).wrapping_mul(MIX);
    }
    let rest = eights.remainder();
    let mut last = [0; 8];
    last[..rest.len()].copy_from_slice(rest);
    hash = (hash.rotate_left(27) ^ u64::from_le_bytes(last) ^ ((folded.len() as u64) << 56)).wrapping_mul(MIX);
    hash ^= hash >> 32;
    hash = hash.wrapping_mul(0xD6E8_FEB8_6659_FD93);
    hash ^= hash >> 29;
    (hash >> 32) as u32
}

/// What a folder or a file adds to the number of the folder it is in.
fn adjust(folded: &[u8], folder: bool, hidden_or_system: bool, depth: i32) -> i32 {
    let dot = folded.first() == Some(&b'.');
    if !folder {
        return if hidden_or_system || dot { -2 } else { 0 };
    }
    let known = match folded {
        b"desktop" | b"documents" | b"downloads" | b"pictures" | b"music" | b"videos" | b"movies" => 4,
        b"applications" | b"program files" | b"program files (x86)" | b"start menu" => 2,
        b"node_modules"
        | b".git"
        | b"appdata"
        | b"site-packages"
        | b"__pycache__"
        | b"temp"
        | b"tmp"
        | b"cache"
        | b"caches"
        | b".cache"
        | b"$recycle.bin"
        | b"windows"
        | b"winsxs"
        | b"system32"
        | b"programdata"
        | b"system volume information"
        | b".svn"
        | b".hg"
        | b".venv"
        | b"venv"
        | b".nuget"
        | b".npm"
        | b".cargo"
        | b".gradle"
        | b".m2"
        | b".trash"
        | b"library" => -8,
        _ => return if hidden_or_system || dot { -6 } else { 0 },
    };
    // "Documents" deep inside a project is not the user's Documents.
    if known > 0 && depth > 3 { 0 } else { known }
}

/// The last part of a path, which is the name a root is found by. A path that is only a drive stays whole.
fn last_part(path: &[u16]) -> &[u16] {
    let either = |unit: &u16| *unit == SLASH || *unit == BACK;
    let end = path.iter().rposition(|unit| !either(unit)).map_or(0, |last| last + 1);
    let trimmed = &path[..end];
    let part = trimmed.iter().rposition(either).map_or(trimmed, |cut| &trimmed[cut + 1..]);
    if part.is_empty() { path } else { part }
}

/// UTF-16 as UTF-8. Half of a pair, which Windows allows in a name and UTF-8 can't say, is written in three bytes
/// (the way WTF-8 does it), so that every name comes back exactly as the system gave it.
pub fn wtf8(name: &[u16], to: &mut Vec<u8>) {
    let mut at = 0;
    while at < name.len() {
        let unit = u32::from(name[at]);
        at += 1;
        if unit < 0x80 {
            to.push(unit as u8);
        } else if unit < 0x800 {
            to.extend_from_slice(&[0xC0 | (unit >> 6) as u8, 0x80 | (unit & 0x3F) as u8]);
        } else if (0xD800..0xDC00).contains(&unit) && at < name.len() && (0xDC00..0xE000).contains(&name[at]) {
            let pair = 0x10000 + ((unit - 0xD800) << 10) + (u32::from(name[at]) - 0xDC00);
            at += 1;
            to.extend_from_slice(&[
                0xF0 | (pair >> 18) as u8,
                0x80 | ((pair >> 12) & 0x3F) as u8,
                0x80 | ((pair >> 6) & 0x3F) as u8,
                0x80 | (pair & 0x3F) as u8,
            ]);
        } else {
            to.extend_from_slice(&[
                0xE0 | (unit >> 12) as u8,
                0x80 | ((unit >> 6) & 0x3F) as u8,
                0x80 | (unit & 0x3F) as u8,
            ]);
        }
    }
}

/// Only macOS takes a letter with its accent in one part and in two parts for the same name.
#[cfg(target_os = "macos")]
fn any_form(one: &[u16], other: &[u16]) -> bool {
    fold::same_in_any_form(one, other)
}

#[cfg(not(target_os = "macos"))]
fn any_form(_: &[u16], _: &[u16]) -> bool {
    false
}

/// The way back. Bytes that are nothing become the sign for "no letter", never an error.
pub fn units_of(raw: &[u8], to: &mut Vec<u16>) {
    let mut at = 0;
    while at < raw.len() {
        let first = u32::from(raw[at]);
        if first < 0x80 {
            to.push(first as u16);
            at += 1;
            continue;
        }
        let more = match first {
            0xF0.. => 3,
            0xE0.. => 2,
            0xC0.. => 1,
            _ => 0,
        };
        let rest =
            raw.get(at + 1..at + 1 + more).filter(|rest| more > 0 && rest.iter().all(|byte| byte & 0xC0 == 0x80));
        let letter = rest.map(|rest| {
            let start = first & [0, 0x1F, 0x0F, 0x07][more];
            rest.iter().fold(start, |letter, &byte| (letter << 6) | u32::from(byte & 0x3F))
        });
        match letter {
            Some(letter @ 0x10000..=0x10_FFFF) => {
                to.extend_from_slice(&[
                    (0xD800 + ((letter - 0x10000) >> 10)) as u16,
                    (0xDC00 + ((letter - 0x10000) & 0x3FF)) as u16,
                ]);
                at += more + 1;
            }
            Some(letter) if letter < 0x10000 => {
                to.push(letter as u16);
                at += more + 1;
            }
            _ => {
                to.push(0xFFFD);
                at += 1;
            }
        }
    }
}

/// Every extension that was seen gets a small number, so that an entry keeps two bytes instead of text, and a
/// question for a kind of file is one look into a table for each file.
#[derive(Default)]
pub(crate) struct Extensions {
    names: Vec<String>,
    numbers: HashMap<String, u16>,
}

impl Extensions {
    pub(crate) fn name(&self, number: u16) -> &str {
        if number == 0 { "" } else { &self.names[usize::from(number) - 1] }
    }

    /// All of them, in the order of their numbers, which begin at 1.
    pub(crate) fn names(&self) -> impl Iterator<Item = &str> {
        self.names.iter().map(String::as_str)
    }

    /// Out of a saved index: the numbers must come back as they were. None when the names can't be right.
    pub(crate) fn of(names: Vec<String>) -> Option<Self> {
        if names.len() + 1 >= usize::from(u16::MAX) {
            return None;
        }
        let numbers: HashMap<String, u16> =
            names.iter().zip(1..).map(|(name, number)| (name.clone(), number)).collect();
        (numbers.len() == names.len()).then_some(Self { names, numbers })
    }

    /// The number for the extension of a folded name. 0 when it has none, or when the table is full.
    fn of_name(&mut self, folded: &[u8]) -> u16 {
        let Some(dot) = folded.iter().rposition(|&byte| byte == b'.') else { return 0 };
        let extension = &folded[dot + 1..];
        if dot == 0 || extension.is_empty() || extension.len() > 16 || extension.contains(&b' ') {
            return 0;
        }
        let extension = String::from_utf8_lossy(extension);
        if let Some(&number) = self.numbers.get(extension.as_ref()) {
            return number;
        }
        if self.names.len() + 1 >= usize::from(u16::MAX) {
            return 0;
        }
        self.names.push(extension.into_owned());
        let number = self.names.len() as u16;
        self.numbers.insert(self.names[self.names.len() - 1].clone(), number);
        number
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn units(text: &str) -> Vec<u16> {
        text.encode_utf16().collect()
    }

    fn path(index: &Index, id: i32) -> String {
        let mut to = Vec::new();
        index.path(id, &mut to);
        String::from_utf16_lossy(&to)
    }

    fn sample() -> (Index, i32, i32, i32) {
        let mut index = Index::new(false);
        let root = index.add_root(&units(if cfg!(windows) { r"C:\Users\me" } else { "/home/me" }));
        let documents = index.add(root, &units("Documents"), 0, 7, FOLDER);
        let file = index.add(documents, &units("Résumé FINAL.PDF"), 1234, 99, 0);
        (index, root, documents, file)
    }

    #[test]
    fn an_entry_keeps_what_it_was_given() {
        let (index, root, documents, file) = sample();
        let row = index.row(file);
        assert_eq!((row.parent, row.size, row.changed, row.flags), (documents, 1234, 99, 0));
        assert_eq!(
            (row.raw, row.folded, row.extension),
            ("Résumé FINAL.PDF".as_bytes(), &b"resume final.pdf"[..], "pdf")
        );
        // Documents directly in the home folder counts, and what is in it inherits that.
        assert_eq!((index.row(documents).place, index.row(documents).depth, row.place, row.depth), (4, 3, 4, 4));
        assert_eq!((index.inside(root), index.inside(documents), index.live(), index.folders()), (1, 1, 3, 2));
        let separator = std::path::MAIN_SEPARATOR;
        assert!(path(&index, file).ends_with(&format!("me{separator}Documents{separator}Résumé FINAL.PDF")));
        assert_eq!(index.folded(root), b"me");
    }

    #[test]
    fn a_name_is_found_in_its_folder_only() {
        let (index, root, documents, file) = sample();
        assert_eq!(index.find(documents, &units("résumé final.pdf")), Some(file));
        // Without the accents it is another file, although it is searched the same way.
        assert_eq!(index.find(documents, &units("resume final.pdf")), None);
        assert_eq!(index.find(root, &units("Résumé FINAL.PDF")), None);
        assert_eq!(index.find(root, &units("DOCUMENTS")), Some(documents));
        let mut exact = Index::new(true);
        let root = exact.add_root(&units("/r"));
        let upper = exact.add(root, &units("README"), 1, 1, 0);
        let lower = exact.add(root, &units("readme"), 1, 1, 0);
        assert_eq!(
            (exact.find(root, &units("README")), exact.find(root, &units("readme"))),
            (Some(upper), Some(lower))
        );
        assert_eq!(exact.find(root, &units("Readme")), None);
    }

    #[test]
    fn many_names_are_all_found_and_removed_ones_are_not() {
        let mut index = Index::new(false);
        let root = index.add_root(&units("/r"));
        let ids: Vec<i32> = (0..5000).map(|i| index.add(root, &units(&format!("file {i}.txt")), i, 0, 0)).collect();
        for (i, &id) in ids.iter().enumerate() {
            assert_eq!(index.find(root, &units(&format!("FILE {i}.TXT"))), Some(id));
        }
        for &id in ids.iter().step_by(2) {
            index.remove(id);
        }
        for (i, &id) in ids.iter().enumerate() {
            assert_eq!(index.find(root, &units(&format!("file {i}.txt"))), (i % 2 == 1).then_some(id));
        }
        assert_eq!((index.live(), index.inside(root), index.count()), (2501, 2500, 5001));
    }

    #[test]
    fn removing_a_folder_takes_what_is_in_it() {
        let (mut index, root, documents, file) = sample();
        let deeper = index.add(documents, &units("old"), 0, 0, FOLDER);
        let deepest = index.add(deeper, &units("a.txt"), 1, 0, 0);
        index.remove_inside(deeper);
        assert!(index.is_valid(deeper) && !index.is_valid(deepest));
        index.remove(documents);
        assert!(!index.is_valid(documents) && !index.is_valid(file) && !index.is_valid(deeper));
        assert_eq!((index.live(), index.folders(), index.inside(root)), (1, 1, 0));
        let mut inside = Vec::new();
        index.children(root, &mut inside);
        assert!(inside.is_empty());
        index.remove(root);
        assert_eq!((index.live(), index.roots().count()), (0, 0));
    }

    #[test]
    fn new_information_keeps_what_the_index_knows_itself() {
        let (mut index, _, documents, file) = sample();
        index.set_flag(documents, LISTED, true);
        assert!(index.set_info(documents, 55, 8, HIDDEN | LISTED));
        // A folder stays a folder, its size stays the count of what is in it, and LISTED is not the disk's to take.
        assert_eq!(
            (index.flags(documents), index.inside(documents), index.changed(documents)),
            (FOLDER | HIDDEN | LISTED, 1, 8)
        );
        assert!(!index.set_info(file, 1234, 99, 0));
        assert!(index.set_info(file, 1235, 99, 0));
    }

    #[test]
    fn a_plain_name_is_kept_once() {
        let mut index = Index::new(false);
        let root = index.add_root(&units("/r"));
        let plain = index.add(root, &units("notes.txt"), 1, 1, 0);
        let before = index.raw.len();
        let written = index.add(root, &units("Notes 2.TXT"), 1, 1, 0);
        assert_eq!((index.raw(plain), before, index.raw.len() - before), (&b"notes.txt"[..], 2, 11));
        assert_eq!((index.raw(written), index.folded(written)), (&b"Notes 2.TXT"[..], &b"notes 2.txt"[..]));
        assert_eq!(
            (index.find(root, &units("NOTES.TXT")), index.find(root, &units("notes 2.txt"))),
            (Some(plain), Some(written))
        );
    }

    #[test]
    fn a_renamed_folder_keeps_what_is_in_it() {
        let (mut index, root, documents, file) = sample();
        let renamed = index.rename(documents, &units("node_modules"));
        assert!(!index.is_valid(documents) && index.is_valid(file));
        assert_eq!((index.parent(file), index.inside(renamed), index.inside(root)), (renamed, 1, 1));
        assert_eq!(
            (index.find(root, &units("Documents")), index.find(root, &units("NODE_MODULES"))),
            (None, Some(renamed))
        );
        assert_eq!(index.find(renamed, &units("Résumé FINAL.PDF")), Some(file));
        // The place counts again: what was in Documents now lies in a folder nobody wants.
        assert_eq!((index.row(renamed).place, index.row(file).place), (-8, -8));
        assert!(path(&index, file).contains("node_modules"));
        let plain = index.rename(file, &units("cv.pdf"));
        assert_eq!(
            (index.find(renamed, &units("cv.pdf")), index.row(plain).size, index.live()),
            (Some(plain), 1234, 3)
        );
        assert_eq!(index.rename(root, &units("x")), root);
    }

    #[test]
    fn a_moved_folder_keeps_its_number() {
        let (mut index, root, documents, file) = sample();
        let other = index.add(root, &units(".cache"), 0, 0, FOLDER);
        index.move_to(documents, other);
        assert_eq!((index.parent(documents), index.inside(root), index.inside(other)), (other, 1, 1));
        assert_eq!(
            (index.find(root, &units("documents")), index.find(other, &units("documents"))),
            (None, Some(documents))
        );
        assert_eq!((index.row(documents).depth, index.row(file).depth, index.row(file).place), (4, 5, -8));
        // Removing still finds everything, although a folder now has a bigger number than what is in it.
        index.remove(other);
        assert_eq!((index.live(), index.is_valid(file)), (1, false));
    }

    #[test]
    fn pressing_out_keeps_everything_that_lives() {
        let (mut index, root, documents, file) = sample();
        assert!(!index.compact());
        let gone = index.add(root, &units("gone"), 0, 0, FOLDER);
        index.add(gone, &units("a"), 1, 1, 0);
        let moved = index.add(root, &units("z"), 0, 0, FOLDER);
        index.move_to(documents, moved);
        index.remove(gone);
        index.set_flag(documents, LISTED, true);
        let (before, epoch) = (path(&index, file), index.epoch);
        assert!(index.compact());
        assert_eq!((index.count(), index.live(), index.folders(), index.epoch), (4, 4, 3, epoch + 1));
        let root = index.roots().next().expect("the root is still there").0;
        let moved = index.find(root, &units("Z")).expect("found");
        let documents = index.find(moved, &units("documents")).expect("found");
        let file = index.find(documents, &units("résumé final.pdf")).expect("found");
        assert!(moved < documents && documents < file);
        assert_eq!((path(&index, file), index.row(file).size, index.row(file).extension), (before, 1234, "pdf"));
        assert_eq!((index.flags(documents), index.inside(root), index.inside(moved)), (FOLDER | LISTED, 1, 1));
        assert!(!index.compact());
        index.clear();
        assert_eq!((index.count(), index.roots().count(), index.epoch), (0, 0, epoch + 2));
    }

    #[test]
    fn a_whole_path_is_found() {
        let (mut index, root, documents, file) = sample();
        let inner =
            index.add_root(&units(if cfg!(windows) { r"C:\Users\me\Documents\own" } else { "/home/me/Documents/own" }));
        let deep = index.add(inner, &units("deep.txt"), 1, 1, 0);
        // Asked with the lines of this system, and with other capitals where the system does not mind them.
        let at = |rest: &str| {
            let start = if cfg!(windows) { r"c:\users\ME" } else { "/home/me" };
            units(&format!("{start}{}", rest.replace('/', std::path::MAIN_SEPARATOR_STR)))
        };
        assert_eq!(index.find_path(&at("")), Some(root));
        assert_eq!(index.find_path(&at("/Documents")), Some(documents));
        assert_eq!(index.find_path(&at("/documents/résumé final.pdf")), Some(file));
        assert_eq!(index.find_path(&at("/Documents/own/DEEP.txt")), Some(deep));
        assert_eq!((index.find_path(&at("/Documents/none")), index.find_path(&at("x/Documents"))), (None, None));
        assert_eq!(index.find_path(&units("/elsewhere/Documents")), None);
    }

    #[test]
    fn names_come_back_as_they_were_given() {
        for name in [vec![0xD83D, 0x61, 0xDC00], units("👍 ok"), units("日本語"), vec![0xDC00], units("")] {
            let mut bytes = Vec::new();
            wtf8(&name, &mut bytes);
            let mut back = Vec::new();
            units_of(&bytes, &mut back);
            assert_eq!(back, name);
        }
        let mut broken = Vec::new();
        units_of(&[b'a', 0xFF, 0xE2, 0x82, b'b', 0xC3], &mut broken);
        assert_eq!(broken, [0x61, 0xFFFD, 0xFFFD, 0xFFFD, 0x62, 0xFFFD]);
    }

    #[test]
    fn extensions_and_places() {
        let mut extensions = Extensions::default();
        assert_eq!(extensions.of_name(b"a.txt"), 1);
        assert_eq!(extensions.of_name(b"b.tar.gz"), 2);
        assert_eq!(extensions.of_name(b"c.txt"), 1);
        for none in [&b".gitignore"[..], b"readme", b"a.", b"a.with blank", b"a.muchtoolongforanextension"] {
            assert_eq!(extensions.of_name(none), 0);
        }
        assert_eq!((extensions.name(2), extensions.name(0)), ("gz", ""));
        assert_eq!((adjust(b"node_modules", true, false, 9), adjust(b"documents", true, false, 4)), (-8, 0));
        assert_eq!(
            (adjust(b".config", true, false, 1), adjust(b".env", false, false, 1), adjust(b"a", false, true, 1)),
            (-6, -2, -2)
        );
    }
}
