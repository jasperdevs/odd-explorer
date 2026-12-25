//! The index as a file: a head, then the columns as they are in memory, each with a sum over its bytes, then a
//! mark for the end. Loading is reading the columns back, so a million files are there in a fraction of a second.
//! A file that is cut short, has a wrong sum, another version, or makes no sense is not used. Then the engine
//! reads the disk again, which costs time and nothing else.

use crate::index::{DELETED, Extensions, FOLDER, Index, ROOT, units_of};
use std::fs::{self, File, OpenOptions};
use std::io::{self, Write};
use std::path::Path;

const MAGIC: &[u8; 8] = b"ODDEXIDX";
const END: &[u8; 8] = b"ODDEXEND";
/// 1 was the file of the engine in C#. Another number here makes an older program read the disk again and not
/// this file, and the other way round.
pub const VERSION: u32 = 2;
const HEAD: usize = 48;
const PART_HEAD: usize = 24;

// The parts, in the order in which they are written.
const PARENT: u32 = 1;
const RAW_AT: u32 = 2;
const FOLDED_AT: u32 = 3;
const SIZE: u32 = 4;
const CHANGED: u32 = 5;
const FLAGS: u32 = 6;
const EXTENSION: u32 = 7;
const PLACE: u32 = 8;
const DEPTH: u32 = 9;
const RAW: u32 = 10;
const FOLDED: u32 = 11;
const SLOTS: u32 = 12;
const EXTENSIONS: u32 = 13;
const META: u32 = 14;
const PARTS: u32 = 14;

/// The bytes of a number, the low one first, whatever this machine does itself.
trait Number: Copy {
    const BYTES: usize;
    fn write(self, to: &mut [u8]);
    fn read(from: &[u8]) -> Self;
}

macro_rules! number {
    ($($kind:ty),*) => {$(
        impl Number for $kind {
            const BYTES: usize = size_of::<$kind>();
            fn write(self, to: &mut [u8]) {
                to.copy_from_slice(&self.to_le_bytes());
            }
            fn read(from: &[u8]) -> Self {
                <$kind>::from_le_bytes(from.try_into().expect("as many bytes as the number has"))
            }
        }
    )*};
}
number!(i32, u32, i64, u16, i8, u8);

/// The whole file in memory, without the sums. Those are made by `sums`, when the index is not held any more.
pub struct Image {
    bytes: Vec<u8>,
    /// Where each part's data begins.
    parts: Vec<usize>,
}

impl Image {
    /// Copies the index. Hold it for reading meanwhile. `meta` is whatever the app wants back with it.
    pub fn of(index: &Index, meta: &[u8], ticks: i64) -> Self {
        let slots = index.slots.len() * 4;
        let columns = index.count() * (4 + 4 + 4 + 8 + 8 + 2 + 2 + 1 + 1) + 8;
        let all =
            HEAD + PARTS as usize * PART_HEAD + columns + index.raw.len() + index.folded.len() + slots + meta.len();
        let mut image = Self { bytes: Vec::with_capacity(all + 4096), parts: Vec::new() };
        let bytes = &mut image.bytes;
        bytes.extend_from_slice(MAGIC);
        bytes.extend_from_slice(&VERSION.to_le_bytes());
        bytes.extend_from_slice(&u32::from(index.case_sensitive).to_le_bytes());
        bytes.extend_from_slice(&(index.count() as u32).to_le_bytes());
        bytes.extend_from_slice(&PARTS.to_le_bytes());
        bytes.extend_from_slice(&ticks.to_le_bytes());
        bytes.resize(HEAD, 0);

        image.part(PARENT, &index.parent);
        image.part(RAW_AT, &index.raw_at);
        image.part(FOLDED_AT, &index.folded_at);
        image.part(SIZE, &index.size);
        image.part(CHANGED, &index.changed);
        image.part(FLAGS, &index.flags);
        image.part(EXTENSION, &index.extension);
        image.part(PLACE, &index.place);
        image.part(DEPTH, &index.depth);
        image.part(RAW, &index.raw);
        image.part(FOLDED, &index.folded);
        image.part(SLOTS, &index.slots);
        let mut names = Vec::new();
        for name in index.extensions.names() {
            names.push(name.len() as u8);
            names.extend_from_slice(name.as_bytes());
        }
        image.part(EXTENSIONS, &names);
        image.part(META, meta);
        image.bytes.extend_from_slice(END);
        image
    }

    fn part<T: Number>(&mut self, id: u32, column: &[T]) {
        let length = column.len() * T::BYTES;
        self.bytes.extend_from_slice(&id.to_le_bytes());
        self.bytes.extend_from_slice(&[0; 4]);
        self.bytes.extend_from_slice(&(length as u64).to_le_bytes());
        self.bytes.extend_from_slice(&[0; 8]); // the sum, later
        let start = self.bytes.len();
        self.parts.push(start);
        self.bytes.resize(start + length, 0);
        for (to, &number) in self.bytes[start..].chunks_exact_mut(T::BYTES).zip(column) {
            number.write(to);
        }
    }

    /// Writes the sums in. The costly half of saving, and nobody waits for it.
    pub fn sums(mut self) -> Vec<u8> {
        let head = sum(&self.bytes[..HEAD - 8]);
        self.bytes[HEAD - 8..HEAD].copy_from_slice(&head.to_le_bytes());
        for &start in &self.parts {
            let length = u64::read(&self.bytes[start - 16..start - 8]) as usize;
            let part = sum(&self.bytes[start..start + length]);
            self.bytes[start - 8..start].copy_from_slice(&part.to_le_bytes());
        }
        self.bytes
    }
}

impl Number for u64 {
    const BYTES: usize = 8;
    fn write(self, to: &mut [u8]) {
        to.copy_from_slice(&self.to_le_bytes());
    }
    fn read(from: &[u8]) -> Self {
        u64::from_le_bytes(from.try_into().expect("eight bytes"))
    }
}

/// Writes beside the file, lets the disk have it, and moves it into place: after a crash the old file is there
/// or the new one, never half of one. The names of all of somebody's files are in it, so only they may read it.
pub fn write(path: &Path, bytes: &[u8]) -> io::Result<()> {
    let mut beside = path.as_os_str().to_owned();
    beside.push(".tmp");
    let mut options = OpenOptions::new();
    options.write(true).create(true).truncate(true);
    #[cfg(unix)]
    std::os::unix::fs::OpenOptionsExt::mode(&mut options, 0o600);
    let mut file: File = options.open(&beside)?;
    // In pieces: Windows took twice as long for all of it in one call (docs-internal/SPEED.md).
    for piece in bytes.chunks(1 << 20) {
        file.write_all(piece)?;
    }
    file.sync_all()?;
    drop(file);
    // On Windows a virus scanner opens a file that was just written, and for that moment nobody can replace it.
    let mut wait = 10;
    loop {
        match fs::rename(&beside, path) {
            Err(error) if cfg!(windows) && wait < 700 && error.kind() == io::ErrorKind::PermissionDenied => {
                std::thread::sleep(std::time::Duration::from_millis(wait));
                wait *= 2;
            }
            done => return done,
        }
    }
}

/// Why a file is not used. Only for whoever looks for the reason: the engine reads the disk again either way.
pub type Why = &'static str;

/// The index out of the bytes of a file, and what the app gave along when it was saved.
pub fn read(bytes: &[u8]) -> Result<(Index, Vec<u8>), Why> {
    if bytes.len() < HEAD + END.len() || &bytes[..8] != MAGIC {
        return Err("it is not an index");
    }
    if u32::read(&bytes[8..12]) != VERSION {
        return Err("it is of another version");
    }
    if u64::read(&bytes[HEAD - 8..HEAD]) != sum(&bytes[..HEAD - 8]) || &bytes[bytes.len() - 8..] != END {
        return Err("it is cut short or damaged");
    }
    let case_sensitive = u32::read(&bytes[12..16]) != 0;
    let count = u32::read(&bytes[16..20]) as usize;
    if u32::read(&bytes[20..24]) != PARTS || i32::try_from(count).is_err() {
        return Err("it makes no sense");
    }
    let mut at = HEAD;
    let mut part = |id: u32| -> Result<&[u8], Why> {
        let head = bytes.get(at..at + PART_HEAD).ok_or("it is cut short")?;
        let length = usize::try_from(u64::read(&head[8..16])).map_err(|_| "it makes no sense")?;
        let data = at.checked_add(PART_HEAD + length).and_then(|end| bytes.get(at + PART_HEAD..end));
        let data = data.ok_or("it is cut short")?;
        if u32::read(&head[..4]) != id || u32::read(&head[4..8]) != 0 || u64::read(&head[16..24]) != sum(data) {
            return Err("it is damaged");
        }
        at += PART_HEAD + length;
        Ok(data)
    };
    fn column<T: Number>(data: &[u8], many: usize) -> Result<Vec<T>, Why> {
        if data.len() != many * T::BYTES {
            return Err("it makes no sense");
        }
        Ok(data.chunks_exact(T::BYTES).map(T::read).collect())
    }

    let mut index = Index::new(case_sensitive);
    index.parent = column(part(PARENT)?, count)?;
    index.raw_at = column(part(RAW_AT)?, count + 1)?;
    index.folded_at = column(part(FOLDED_AT)?, count + 1)?;
    index.size = column(part(SIZE)?, count)?;
    index.changed = column(part(CHANGED)?, count)?;
    index.flags = column(part(FLAGS)?, count)?;
    index.extension = column(part(EXTENSION)?, count)?;
    index.place = column(part(PLACE)?, count)?;
    index.depth = column(part(DEPTH)?, count)?;
    index.raw = part(RAW)?.to_vec();
    index.folded = part(FOLDED)?.to_vec();
    let slots = part(SLOTS)?;
    index.slots = column(slots, slots.len() / 4)?;
    let mut names = part(EXTENSIONS)?;
    let mut extensions = Vec::new();
    while let Some((&length, rest)) = names.split_first() {
        let name = rest.get(..usize::from(length)).and_then(|name| std::str::from_utf8(name).ok());
        extensions.push(name.ok_or("it makes no sense")?.to_owned());
        names = &rest[usize::from(length)..];
    }
    index.extensions = Extensions::of(extensions).ok_or("it makes no sense")?;
    let meta = part(META)?.to_vec();
    if at + END.len() != bytes.len() {
        return Err("it makes no sense");
    }
    if makes_sense(&mut index) { Ok((index, meta)) } else { Err("it makes no sense") }
}

/// A file can have all its sums right and still be nonsense, by a mistake of the program that wrote it. Everything
/// the rest of the engine relies on is looked at here, so that nothing in it can run out of a column later.
fn makes_sense(index: &mut Index) -> bool {
    let count = index.count();
    let Index { parent, raw_at, folded_at, flags, raw, folded, slots, .. } = &*index;
    if raw_at[0] != 0
        || folded_at[0] != 0
        || raw_at[count] as usize != raw.len()
        || folded_at[count] as usize != folded.len()
    {
        return false;
    }
    if slots.len() < 16 || i32::try_from(slots.len()).is_err() {
        return false;
    }
    let extensions = index.extensions.names().count();
    let (mut live, mut folders, mut ordered) = (0, 0, true);
    let mut roots = Vec::new();
    for at in 0..count {
        if raw_at[at + 1] < raw_at[at]
            || folded_at[at + 1] <= folded_at[at]
            || folded[folded_at[at + 1] as usize - 1] != 0
        {
            return false;
        }
        let above = parent[at];
        if above < -1
            || above as i64 >= count as i64
            || above == at as i32
            || usize::from(index.extension[at]) > extensions
        {
            return false;
        }
        if flags[at] & DELETED != 0 {
            continue;
        }
        if above >= 0 && flags[above as usize] & (FOLDER | DELETED) != FOLDER {
            return false;
        }
        if (flags[at] & ROOT != 0) != (above < 0) || (above < 0 && flags[at] & FOLDER == 0) {
            return false;
        }
        live += 1;
        folders += usize::from(flags[at] & FOLDER != 0);
        ordered &= above < at as i32;
        if above < 0 {
            roots.push(at as i32);
        }
    }
    let mut used = 0;
    for &slot in slots {
        if slot < -2 || slot as i64 >= count as i64 {
            return false;
        }
        used += usize::from(slot != -1);
    }
    if used >= slots.len() {
        return false;
    }
    index.live = live;
    index.folders = folders;
    index.ordered = ordered;
    index.slots_used = used;
    index.roots = roots
        .into_iter()
        .map(|id| {
            let mut path = Vec::new();
            units_of(index.raw(id), &mut path);
            (id, path)
        })
        .collect();
    true
}

/// A sum over bytes that changes when any of them changes: against a file that is cut short or that a disk
/// spoiled, not against somebody who wants to fool it. Four rows at once, so that it is as fast as memory.
pub fn sum(bytes: &[u8]) -> u64 {
    const ONE: u64 = 0x9E37_79B1_85EB_CA87;
    const TWO: u64 = 0xC2B2_AE3D_27D4_EB4F;
    let mut rows = [ONE, TWO, 0, ONE.wrapping_neg()];
    let mut blocks = bytes.chunks_exact(32);
    for block in &mut blocks {
        for (row, eight) in rows.iter_mut().zip(block.chunks_exact(8)) {
            let eight = u64::from_le_bytes(eight.try_into().expect("eight bytes"));
            *row = row.wrapping_add(eight.wrapping_mul(TWO)).rotate_left(31).wrapping_mul(ONE);
        }
    }
    let mut all = rows[0].rotate_left(1) ^ rows[1].rotate_left(7) ^ rows[2].rotate_left(12) ^ rows[3].rotate_left(18);
    all = all.wrapping_add(bytes.len() as u64);
    for &byte in blocks.remainder() {
        all = (all ^ u64::from(byte).wrapping_mul(TWO)).rotate_left(11).wrapping_mul(ONE);
    }
    all ^= all >> 33;
    all = all.wrapping_mul(TWO);
    all ^= all >> 29;
    all = all.wrapping_mul(ONE);
    all ^ (all >> 32)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::index::LISTED;

    fn units(text: &str) -> Vec<u16> {
        text.encode_utf16().collect()
    }

    fn sample() -> Index {
        let mut index = Index::new(false);
        let root = index.add_root(&units("/home/me"));
        let documents = index.add(root, &units("Documents"), 0, 7, FOLDER);
        index.add(documents, &units("Résumé FINAL.PDF"), 1234, 99, 0);
        let gone = index.add(documents, &units("gone.txt"), 1, 1, 0);
        for number in 0..300 {
            index.add(documents, &units(&format!("note {number}.txt")), number, 5, 0);
        }
        index.remove(gone);
        index.set_flag(documents, LISTED, true);
        index
    }

    #[test]
    fn an_index_comes_back_as_it_was_saved() {
        let index = sample();
        let bytes = Image::of(&index, b"what the app wants back", 42).sums();
        let (back, meta) = read(&bytes).expect("a file that was just written is good");
        assert_eq!(meta, b"what the app wants back");
        assert_eq!((back.count(), back.live(), back.folders()), (index.count(), index.live(), index.folders()));
        for id in 0..index.count() as i32 {
            let (one, other) = (index.row(id), back.row(id));
            assert_eq!(
                (one.parent, one.raw, one.folded, one.size),
                (other.parent, other.raw, other.folded, other.size)
            );
            assert_eq!((one.changed, one.flags, one.extension), (other.changed, other.flags, other.extension));
            assert_eq!((one.place, one.depth), (other.place, other.depth));
        }
        let root = back.roots().next().expect("the root came back").0;
        let documents = back.find(root, &units("documents")).expect("found");
        assert!(
            back.find(documents, &units("NOTE 299.TXT")).is_some()
                && back.find(documents, &units("gone.txt")).is_none()
        );
        assert_eq!(back.find_path(&units("/home/me/Documents/résumé final.pdf")), Some(documents + 1));
    }

    #[test]
    fn a_spoiled_file_is_not_used() {
        let bytes = Image::of(&sample(), b"", 42).sums();
        assert!(read(&bytes).is_ok());
        // Any single byte that is different is noticed, wherever it is, and a file that ends anywhere before its end.
        for at in 0..bytes.len() {
            let mut spoiled = bytes.clone();
            spoiled[at] ^= 0x10;
            assert!(read(&spoiled).is_err(), "the byte at {at} was changed and nobody noticed");
            assert!(read(&bytes[..at]).is_err(), "cut after {at} bytes and nobody noticed");
        }
    }

    #[test]
    fn a_file_with_right_sums_and_wrong_content_is_not_used() {
        let spoil = |change: fn(&mut Index)| {
            let mut index = sample();
            change(&mut index);
            read(&Image::of(&index, b"", 1).sums()).is_err()
        };
        assert!(spoil(|index| index.parent[5] = 999));
        assert!(spoil(|index| index.parent[5] = 5));
        assert!(spoil(|index| index.parent[5] = 2)); // a file as the folder of another
        assert!(spoil(|index| index.flags[1] |= ROOT));
        assert!(spoil(|index| index.slots[0] = 100_000));
        assert!(spoil(|index| index.extension[2] = 77));
        assert!(spoil(|index| index.folded_at[3] = index.folded_at[2]));
        assert!(spoil(|index| *index.folded.last_mut().expect("there are names") = b'x'));
        assert!(!spoil(|_| {}));
    }

    #[test]
    fn the_sum_notices_small_differences() {
        let text = b"what is in a folder, and in which order";
        assert_ne!(sum(text), sum(&text[1..]));
        assert_ne!(sum(&[0; 64]), sum(&[0; 65]));
        assert_ne!(sum(&[0; 32]), sum(&[0; 0]));
        let mut other = text.to_vec();
        other.swap(3, 4);
        assert_ne!(sum(text), sum(&other));
    }
}
