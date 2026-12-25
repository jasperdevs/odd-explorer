//! Reads one folder: every name in it with its kind, size and time, and the folder's own time.
//!
//! Names stay UTF-16 here, as Windows has them and as C# wants them, so that a name which is no proper text comes
//! through whole. On Linux a name is any bytes: one that is no proper text comes through whole too, see `system`
//! there. Times are the ticks of .NET: steps of 100 ns since the year 1.

use std::io;
use std::time::{SystemTime, UNIX_EPOCH};

// What an entry is. The same bits as `F` in src/OddExplorer.Engine/DiskNow.cs.
pub const FOLDER: u16 = 1;
pub const HIDDEN: u16 = 2;
pub const SYSTEM: u16 = 4;
/// A symbolic link, or a junction on Windows. Never entered, so there are no circles.
pub const LINK: u16 = 8;
/// Only in the cloud. Reading it would fetch it from the network.
pub const CLOUD: u16 = 16;
/// A folder that is an entry, but that nobody looks into.
pub const NO_ENTER: u16 = 256;
/// Not passed on at all: a folder that is listed as a root of its own. Only used in here.
pub const LEFT_OUT: u16 = 0x8000;

#[derive(Clone, Copy)]
pub struct Item {
    start: usize,
    length: usize,
    pub flags: u16,
    /// In bytes. 0 for folders.
    pub size: i64,
    /// In ticks. 0 when the system doesn't say.
    pub changed: i64,
}

impl Item {
    /// The name as UTF-16 with the low byte first, out of the listing's `names`.
    pub fn name<'a>(&self, names: &'a [u8]) -> &'a [u8] {
        &names[self.start..self.start + self.length]
    }

    pub fn units<'a>(&self, names: &'a [u8]) -> impl Iterator<Item = u16> + 'a {
        self.name(names).chunks_exact(2).map(|unit| u16::from_le_bytes([unit[0], unit[1]]))
    }
}

/// What is in one folder. One for each thread, used again for every folder, so nothing is asked from memory per file.
#[derive(Default)]
pub struct Listing {
    /// All names, one after the other. An item knows where its own is.
    pub names: Vec<u8>,
    pub items: Vec<Item>,
    /// When a name in the folder last came, went or changed, in ticks. 0 when the system doesn't say.
    pub changed: i64,
}

impl Listing {
    pub fn clear(&mut self) {
        self.names.clear();
        self.items.clear();
        self.changed = 0;
    }

    fn add(&mut self, name: &[u8], flags: u16, size: i64, changed: i64) {
        self.items.push(Item { start: self.names.len(), length: name.len(), flags, size, changed });
        self.names.extend_from_slice(name);
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum State {
    Read = 0,
    /// It is not there any more.
    Gone = 1,
    /// It is there, but may not be read.
    Unreadable = 2,
}

/// Reads folders, one after the other. Keeps the memory for it.
#[derive(Default)]
pub struct Lister {
    pub listing: Listing,
    #[cfg(windows)]
    block: odd_border::folder::Block,
}

impl Lister {
    /// Fills `listing` with what is in the folder. `changed` is the folder's time if it is already known from the
    /// folder above. Only Mac and Linux use it: on Windows that time is old until somebody opens the folder.
    pub fn list(&mut self, path: &[u16], changed: Option<i64>) -> State {
        self.listing.clear();
        let result = system::read(self, path, changed);
        match result {
            Ok(()) => State::Read,
            Err(error) => {
                self.listing.clear();
                if error.kind() == io::ErrorKind::NotFound || !system::is_folder(path) {
                    State::Gone
                } else {
                    State::Unreadable
                }
            }
        }
    }

    /// Only the folder's own time: when a name in it last came, went or changed. 0 when it can't be told.
    pub fn time(&self, path: &[u16]) -> i64 {
        system::time(path)
    }
}

/// What the disk says about one path right now: its flags, size and time, as a listing gives them. An error says
/// whether nothing has this name (true) or there was no clear answer (false). On Mac and Linux only asked about names
/// that .NET cannot ask with. On Windows about every path, because nothing is opened for it (`odd_border::quiet`);
/// not every drive can answer that, and then it is "no clear answer".
pub fn look(path: &[u16]) -> Result<(u16, i64, i64), bool> {
    system::look(path)
}

/// True only when the disk says clearly that this folder is gone (nothing has its name any more, or a file
/// has), and the root it lies in is there and answers. A stick that is pulled out, a computer on the network
/// that is off or a root that was moved away give an error for everything in them. That is no reason to forget
/// their files: a later catching up would not bring them back, because the times of their folders did not change.
pub fn really_gone(folder: &[u16], root: &[u16]) -> bool {
    // A link where the folder was is left to the listing of the folder above, which sees what it is now.
    let gone = match look(folder) {
        Ok((flags, ..)) => flags & (FOLDER | LINK) == 0,
        Err(true) => true,
        Err(false) => match std::fs::symlink_metadata(system::as_written(folder)) {
            Ok(now) => !(now.is_dir() || now.file_type().is_symlink()),
            Err(error) => system::not_found(&error),
        },
    };
    gone && system::is_folder(root)
}

/// The time right now, as folders are stamped with it.
pub fn now() -> i64 {
    let since = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default();
    TICKS_1970 + (since.as_nanos() / 100) as i64
}

/// Whether a folder with this time had changed only a moment before `now` (see JUST_CHANGED). Two seconds are far
/// more than a step of any clock whose folder times are trusted. A time that lies ahead of the clock counts too.
pub fn just_changed(changed: i64, now: i64) -> bool {
    changed > now - 2 * 10_000_000
}

/// The year 1970 in ticks.
const TICKS_1970: i64 = 621_355_968_000_000_000;
/// The year 1601 in ticks.
#[cfg(windows)]
const TICKS_1601: i64 = 504_911_232_000_000_000;

#[cfg(windows)]
mod system {
    use super::*;
    use odd_border::{folder, quiet};
    use std::ffi::OsString;
    use std::fs::OpenOptions;
    use std::os::windows::ffi::OsStringExt;
    use std::os::windows::fs::OpenOptionsExt;

    // FILE_ATTRIBUTE_...
    const A_HIDDEN: u32 = 0x2;
    const A_SYSTEM: u32 = 0x4;
    const A_FOLDER: u32 = 0x10;
    const A_REPARSE: u32 = 0x400;
    const A_OFFLINE: u32 = 0x1000;
    const A_RECALL_ON_OPEN: u32 = 0x4_0000;
    const A_PINNED: u32 = 0x8_0000;
    const A_UNPINNED: u32 = 0x10_0000;
    const A_RECALL_ON_DATA: u32 = 0x40_0000;
    const A_ANY_RECALL: u32 = A_OFFLINE | A_RECALL_ON_OPEN | A_RECALL_ON_DATA;

    /// Windows changes a path before it opens it: it drops a dot or a blank at the end of a name, and stops at 260
    /// letters. With \\?\ in front it takes the path as it is written.
    pub fn as_written(path: &[u16]) -> OsString {
        const BACK: u16 = b'\\' as u16;
        let wide = |text: &str| text.encode_utf16().collect::<Vec<u16>>();
        let mut real = Vec::with_capacity(path.len() + 8);
        if path.starts_with(&wide(r"\\?\")) || path.contains(&(b'/' as u16)) {
            // Already so, or written in a way that only Windows itself can make sense of.
        } else if path.starts_with(&[BACK, BACK]) {
            real.extend(wide(r"\\?\UNC\"));
            real.extend_from_slice(&path[2..]);
            return OsString::from_wide(&real);
        } else if path.len() >= 3 && path[1] == b':' as u16 && path[2] == BACK {
            real.extend(wide(r"\\?\"));
        }
        real.extend_from_slice(path);
        OsString::from_wide(&real)
    }

    pub fn is_folder(path: &[u16]) -> bool {
        std::fs::metadata(as_written(path)).is_ok_and(|data| data.is_dir())
    }

    /// "There is no such file" and "there is no such path", and nothing else: Rust also calls a computer on the
    /// network that does not answer "not found".
    pub fn not_found(error: &io::Error) -> bool {
        matches!(error.raw_os_error(), Some(2 | 3))
    }

    pub fn look(path: &[u16]) -> Result<(u16, i64, i64), bool> {
        match quiet::look(path) {
            quiet::Look::There(known) => {
                let flags = what_it_is(known.attributes);
                let size = if flags & FOLDER != 0 { 0 } else { known.size };
                Ok((flags, size, ticks(known.written)))
            }
            quiet::Look::NotThere => Err(true),
            quiet::Look::Unsure => Err(false),
        }
    }

    pub fn time(path: &[u16]) -> i64 {
        // Mostly without opening it: that takes an eighth of the time and stands in nobody's way.
        match quiet::look(path) {
            quiet::Look::There(known) => return ticks(known.written),
            quiet::Look::NotThere => return 0,
            quiet::Look::Unsure => {}
        }
        // 0x80: only to ask about it. The flag is what opens a folder.
        let folder =
            OpenOptions::new().access_mode(0x80).share_mode(7).custom_flags(0x0200_0000).open(as_written(path));
        folder.and_then(|folder| folder::written(&folder)).map_or(0, ticks)
    }

    pub fn read(lister: &mut Lister, path: &[u16], _changed: Option<i64>) -> io::Result<()> {
        // 1: the right to list. 7: others may read, write and delete meanwhile. The flags are what opens a folder, and
        // what the courtesy needs: who wants to rename a folder above this one waits for us and is not refused.
        let folder =
            OpenOptions::new().access_mode(1).share_mode(7).custom_flags(0x4200_0000).open(as_written(path))?;
        let folder = quiet::Courtesy::new(folder);
        let folder = folder.file();
        // The time first: if the folder changes while it is listed, the time is then older than what was seen, and
        // the next catching up lists it again.
        let listing = &mut lister.listing;
        listing.changed = folder::written(folder).map_or(0, ticks);
        lister.block.list(folder, |entry| {
            let flags = what_it_is(entry.attributes);
            let is_folder = flags & FOLDER != 0;
            let size = if is_folder { 0 } else { i64::try_from(entry.size).unwrap_or(i64::MAX) };
            listing.add(entry.name, flags, size, ticks(entry.written));
        })
    }

    /// The flags of an entry with these attributes.
    fn what_it_is(attributes: u32) -> u16 {
        let is_folder = attributes & A_FOLDER != 0;
        let mut flags = if is_folder { FOLDER } else { 0 };
        if attributes & A_HIDDEN != 0 {
            flags |= HIDDEN;
        }
        if attributes & A_SYSTEM != 0 {
            flags |= SYSTEM;
        }
        let mut enter = is_folder;
        // Files of a cloud are reparse points too, but they are no links.
        let of_a_cloud = attributes & (A_ANY_RECALL | A_PINNED | A_UNPINNED) != 0;
        if attributes & A_REPARSE != 0 && !of_a_cloud {
            flags |= LINK;
            enter = false;
        }
        if is_folder {
            // Listing a folder that is not fetched yet would fetch it.
            if attributes & (A_RECALL_ON_OPEN | A_OFFLINE) != 0 {
                flags |= CLOUD;
                enter = false;
            }
        } else if attributes & A_ANY_RECALL != 0 {
            flags |= CLOUD;
        }
        if is_folder && !enter {
            flags |= NO_ENTER;
        }
        flags
    }

    fn ticks(since_1601: i64) -> i64 {
        if since_1601 >= 0 { since_1601.saturating_add(TICKS_1601) } else { 0 }
    }
}

#[cfg(not(windows))]
mod system {
    use super::*;
    use std::ffi::{OsStr, OsString};
    use std::fs;
    use std::os::unix::ffi::{OsStrExt, OsStringExt};
    use std::os::unix::fs::MetadataExt;
    use std::path::Path;

    /// A name here is any bytes. A byte that is no proper text (128 to 255) is kept as half a sign, 0xDC00 and the
    /// byte, which no proper text has. So two such names stay two, and a folder with one can be opened. The app
    /// does the same when it lists a folder and when it opens a file (`Libc` in src/OddExplorer.Files).
    pub fn units(name: &OsStr, mut each: impl FnMut(u16)) {
        for part in name.as_bytes().utf8_chunks() {
            part.valid().encode_utf16().for_each(&mut each);
            part.invalid().iter().for_each(|&byte| each(0xDC00 + u16::from(byte)));
        }
    }

    /// The way back from `units`: the path as the system knows it.
    pub fn as_written(path: &[u16]) -> OsString {
        let mut bytes = Vec::with_capacity(path.len() + path.len() / 2);
        for letter in char::decode_utf16(path.iter().copied()) {
            match letter.map_err(|half| half.unpaired_surrogate()) {
                Ok(letter) => bytes.extend_from_slice(letter.encode_utf8(&mut [0; 4]).as_bytes()),
                Err(half @ 0xDC80..=0xDCFF) => bytes.push(half as u8),
                // Cannot come from a name here. The sign for "no text" makes it a path that is not there.
                Err(_) => bytes.extend_from_slice("\u{FFFD}".as_bytes()),
            }
        }
        OsString::from_vec(bytes)
    }

    pub fn is_folder(path: &[u16]) -> bool {
        fs::metadata(as_written(path)).is_ok_and(|data| data.is_dir())
    }

    pub fn not_found(error: &io::Error) -> bool {
        matches!(error.kind(), io::ErrorKind::NotFound | io::ErrorKind::NotADirectory)
    }

    pub fn time(path: &[u16]) -> i64 {
        fs::symlink_metadata(as_written(path)).map_or(0, |data| ticks(&data))
    }

    pub fn read(lister: &mut Lister, path: &[u16], changed: Option<i64>) -> io::Result<()> {
        let path = as_written(path);
        let listing = &mut lister.listing;
        // The time first, see the Windows side. Of the folder itself, not of what a link points to.
        listing.changed = match changed {
            Some(changed) => changed,
            None => fs::symlink_metadata(&path).map_or(0, |data| ticks(&data)),
        };
        let mut name = Vec::new();
        for entry in fs::read_dir(&path)? {
            // Gone since the list was made, or the list breaks off: what was read so far still counts.
            let Ok(entry) = entry else { continue };
            let raw = entry.file_name();
            name.clear();
            units(&raw, |unit| name.extend_from_slice(&unit.to_le_bytes()));
            let (flags, size, changed) =
                what_it_is(&raw, entry.file_type().ok(), entry.metadata().ok(), || is_a_folder(&entry.path()));
            listing.add(&name, flags, size, changed);
        }
        Ok(())
    }

    pub fn look(path: &[u16]) -> Result<(u16, i64, i64), bool> {
        ask(path).map_err(|error| not_found(&error))
    }

    fn ask(path: &[u16]) -> io::Result<(u16, i64, i64)> {
        let path = as_written(path);
        let data = fs::symlink_metadata(&path)?;
        let name = Path::new(&path).file_name().unwrap_or_default();
        Ok(what_it_is(name, Some(data.file_type()), Some(data), || is_a_folder(Path::new(&path))))
    }

    fn is_a_folder(path: &Path) -> bool {
        fs::metadata(path).is_ok_and(|target| target.is_dir())
    }

    /// Flags, size and time of an entry. `data` is of the entry itself, never of what a link points to.
    fn what_it_is(
        name: &OsStr,
        kind: Option<fs::FileType>,
        data: Option<fs::Metadata>,
        leads_to_a_folder: impl Fn() -> bool,
    ) -> (u16, i64, i64) {
        let link = kind.is_some_and(|kind| kind.is_symlink());
        // A link to a folder is a folder that nobody enters.
        let is_folder = if link { leads_to_a_folder() } else { kind.is_some_and(|kind| kind.is_dir()) };
        let mut flags = if link { LINK } else { 0 };
        if is_folder {
            flags |= FOLDER;
        }
        let mut hidden = name.as_bytes().first() == Some(&b'.');
        let mut enter = is_folder && !link;
        let (mut size, mut changed) = (0, 0);
        if let Some(data) = data {
            if !is_folder {
                size = i64::try_from(data.len()).unwrap_or(i64::MAX);
            }
            changed = ticks(&data);
            let (also_hidden, of_a_cloud) = mac(&data);
            hidden |= also_hidden;
            if of_a_cloud && !link && (is_folder || size > 0) {
                flags |= CLOUD;
                enter = false;
            }
        }
        if hidden {
            flags |= HIDDEN;
        }
        if is_folder && !enter {
            flags |= NO_ENTER;
        }
        (flags, size, changed)
    }

    /// Whether Finder hides it, and whether its content is only in iCloud.
    #[cfg(target_os = "macos")]
    fn mac(data: &fs::Metadata) -> (bool, bool) {
        use std::os::macos::fs::MetadataExt;
        const UF_HIDDEN: u32 = 0x8000;
        const SF_DATALESS: u32 = 0x4000_0000;
        (data.st_flags() & UF_HIDDEN != 0, data.st_flags() & SF_DATALESS != 0)
    }
    #[cfg(not(target_os = "macos"))]
    fn mac(_: &fs::Metadata) -> (bool, bool) {
        (false, false)
    }

    fn ticks(data: &fs::Metadata) -> i64 {
        // As .NET counts it: whole seconds, plus the part of a second cut down to 100 ns.
        data.mtime()
            .checked_mul(10_000_000)
            .and_then(|ticks| ticks.checked_add(data.mtime_nsec() / 100)?.checked_add(TICKS_1970))
            .unwrap_or(0)
    }
}
