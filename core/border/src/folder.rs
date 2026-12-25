//! Windows: lists a folder through one handle, and asks that same handle for the folder's own time.
//!
//! Opening a folder is the expensive part of reading a disk: every open passes the virus scanner. The standard
//! library opens a folder once to list it (`read_dir`) and once more for its time (`metadata`), and the time that
//! the folder above has noted for it is old until somebody opens it. With this, one open gives both. Open the folder
//! with `OpenOptions` (access 1 to list, share with everybody, `FILE_FLAG_BACKUP_SEMANTICS`), which is safe code.
//!
//! It is here because it needs a call to the system that the standard library doesn't offer, and `unsafe` lives
//! only in this crate.

use std::ffi::c_void;
use std::fs::File;
use std::io;
use std::os::windows::io::AsRawHandle;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetFileInformationByHandleEx(file: *mut c_void, class: i32, to: *mut c_void, size: u32) -> i32;
}

// Which information to give, as Windows numbers it.
const BASIC: i32 = 0;
const ENTRIES: i32 = 14;
const ENTRIES_FROM_THE_START: i32 = 15;

const FILE_NOT_FOUND: i32 = 2;
const NO_MORE_FILES: i32 = 18;

/// The fixed part of FILE_FULL_DIR_INFO, up to the name.
const NAME_AT: usize = 68;

/// One file or folder in a listing.
pub struct Entry<'a> {
    /// UTF-16 with the low byte first, as it lies in the system's answer. It may be no proper text.
    pub name: &'a [u8],
    /// FILE_ATTRIBUTE_...
    pub attributes: u32,
    /// In bytes.
    pub size: u64,
    /// When it was last written, in steps of 100 ns since the year 1601. Not positive when the system doesn't know.
    pub written: i64,
}

/// The memory that the system fills with entries, 64 KB. Keep one for each thread and use it again.
pub struct Block(Vec<u64>);

impl Default for Block {
    fn default() -> Self {
        // Whole numbers of 8 bytes, because the system wants the memory to start at such a border.
        Self(vec![0; 8 * 1024])
    }
}

impl Block {
    pub fn new() -> Self {
        Self::default()
    }

    /// Calls `each` for everything in the folder, in the system's order, without "." and "..".
    pub fn list(&mut self, folder: &File, mut each: impl FnMut(Entry<'_>)) -> io::Result<()> {
        let mut class = ENTRIES_FROM_THE_START;
        loop {
            let size = u32::try_from(self.0.len() * 8).expect("64 KB");
            // SAFETY: the memory is ours, that long, and stays where it is during the call. The handle is open as
            // long as `folder` is borrowed.
            let ok = unsafe {
                GetFileInformationByHandleEx(folder.as_raw_handle(), class, self.0.as_mut_ptr().cast(), size)
            };
            if ok == 0 {
                let error = io::Error::last_os_error();
                return match error.raw_os_error() {
                    Some(NO_MORE_FILES) => Ok(()),
                    // An empty drive has not even "." in it.
                    Some(FILE_NOT_FOUND) if class == ENTRIES_FROM_THE_START => Ok(()),
                    _ => Err(error),
                };
            }
            class = ENTRIES;
            // SAFETY: the same memory seen as bytes. Every byte of it was written, by `vec!` or by the system, and
            // a byte can have any value.
            let bytes: &[u8] = unsafe { std::slice::from_raw_parts(self.0.as_ptr().cast(), self.0.len() * 8) };
            // From here on nothing is trusted: every place in the block is checked before it is read.
            let mut rest = bytes;
            loop {
                let (Some(next), Some(written), Some(size), Some(attributes), Some(length)) = (
                    number::<4>(rest, 0),
                    number::<8>(rest, 24),
                    number::<8>(rest, 40),
                    number::<4>(rest, 56),
                    number::<4>(rest, 60),
                ) else {
                    return Err(damaged());
                };
                let name = usize::try_from(u32::from_le_bytes(length))
                    .ok()
                    .and_then(|length| rest.get(NAME_AT..NAME_AT.checked_add(length)?));
                let name = name.ok_or_else(damaged)?;
                if name != [b'.', 0] && name != [b'.', 0, b'.', 0] {
                    each(Entry {
                        name,
                        attributes: u32::from_le_bytes(attributes),
                        size: u64::from_le_bytes(size),
                        written: i64::from_le_bytes(written),
                    });
                }
                let next = u32::from_le_bytes(next) as usize;
                if next == 0 {
                    break;
                }
                rest = rest.get(next..).ok_or_else(damaged)?;
            }
        }
    }
}

fn number<const N: usize>(bytes: &[u8], at: usize) -> Option<[u8; N]> {
    bytes.get(at..at + N)?.try_into().ok()
}

fn damaged() -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, "the system's list of a folder is not what it should be")
}

/// When a name in the folder last came, went or changed, in steps of 100 ns since the year 1601.
pub fn written(folder: &File) -> io::Result<i64> {
    // FILE_BASIC_INFO: four times of 8 bytes (made, read, written, changed), then the attributes.
    let mut info = [0u64; 5];
    // SAFETY: the memory is ours and 40 bytes long. The handle is open as long as `folder` is borrowed.
    let ok = unsafe { GetFileInformationByHandleEx(folder.as_raw_handle(), BASIC, info.as_mut_ptr().cast(), 40) };
    if ok == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(info[2].cast_signed())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::os::windows::ffi::OsStrExt;
    use std::os::windows::fs::OpenOptionsExt;
    use std::path::Path;

    fn open(path: &Path) -> File {
        fs::OpenOptions::new().access_mode(1).share_mode(7).custom_flags(0x0200_0000).open(path).unwrap()
    }

    fn units(name: &str) -> Vec<u8> {
        Path::new(name).as_os_str().encode_wide().flat_map(u16::to_le_bytes).collect()
    }

    #[test]
    fn lists_more_than_one_block_and_knows_the_time() {
        let root = std::env::temp_dir().join(format!("odd-folder-{}", std::process::id()));
        fs::create_dir_all(root.join("inside")).unwrap();
        // Long names, so that 64 KB are not enough for all of them.
        let long = "x".repeat(180);
        for i in 0..400 {
            fs::write(root.join(format!("{i:03} {long}.txt")), vec![b'a'; i]).unwrap();
        }
        let folder = open(&root);
        let mut found = Vec::new();
        Block::new()
            .list(&folder, |entry| {
                found.push((entry.name.to_vec(), entry.size, entry.attributes & 0x10 != 0, entry.written))
            })
            .unwrap();
        let time = written(&folder).unwrap();
        drop(folder);
        let empty = open(&root.join("inside"));
        let mut inside = 0;
        Block::new().list(&empty, |_| inside += 1).unwrap();
        drop(empty);
        fs::remove_dir_all(&root).unwrap();

        assert_eq!(found.len(), 401);
        assert_eq!(inside, 0);
        assert!(found.contains(&(units("inside"), 0, true, found.iter().find(|f| f.2).unwrap().3)));
        for i in [0, 7, 399] {
            let name = units(&format!("{i:03} {long}.txt"));
            let file = found.iter().find(|f| f.0 == name).unwrap();
            assert_eq!((file.1, file.2), (i as u64, false));
            assert!(file.3 > 0);
        }
        // The year 2020 in this count, and a time that is not in the future by more than a day.
        assert!(time > 132_223_104_000_000_000);
    }

    #[test]
    fn a_file_is_no_folder() {
        let file = std::env::temp_dir().join(format!("odd-folder-file-{}", std::process::id()));
        fs::write(&file, "x").unwrap();
        let opened = open(&file);
        let result = Block::new().list(&opened, |_| panic!("a file has nothing in it"));
        drop(opened);
        fs::remove_file(&file).unwrap();
        assert!(result.is_err());
    }
}
