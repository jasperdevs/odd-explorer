//! Windows: looking at the disk without standing in anybody's way.
//!
//! Windows refuses to give a folder another name while anything below it is open, no matter how briefly and for what.
//! Installers, unpackers and git fill a folder and rename it right after, which is just when a search engine
//! looks at what is new in it. Two things help:
//! - `look` asks about a path without opening it. It also takes an eighth of the time, because the virus scanner
//!   looks at everything that is opened.
//! - A folder that has to be listed has to be open. `Courtesy` tells Windows (with an "oplock") that whoever wants
//!   it, or a folder above it, may wait until it is closed here, instead of being refused.
//!
//! It is here because it needs calls to the system that the standard library doesn't offer, and `unsafe` lives
//! only in this crate.

use std::ffi::c_void;
use std::fs::File;
use std::io;
use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
use std::ptr::null_mut;
use std::sync::OnceLock;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleHandleW(name: *const u16) -> *mut c_void;
    fn GetProcAddress(module: *mut c_void, name: *const u8) -> *mut c_void;
    fn CreateEventW(security: *mut c_void, by_hand: i32, set: i32, name: *const u16) -> *mut c_void;
    fn WaitForSingleObject(handle: *mut c_void, milliseconds: u32) -> u32;
    fn DeviceIoControl(
        file: *mut c_void,
        code: u32,
        question: *const c_void,
        question_size: u32,
        answer: *mut c_void,
        answer_size: u32,
        done: *mut u32,
        state: *mut State,
    ) -> i32;
}

/// UNICODE_STRING
#[repr(C)]
struct Text {
    length: u16,
    room: u16,
    start: *const u16,
}

/// OBJECT_ATTRIBUTES
#[repr(C)]
struct Object {
    length: u32,
    root: *mut c_void,
    name: *const Text,
    attributes: u32,
    security: *mut c_void,
    quality: *mut c_void,
}

type QueryByName = unsafe extern "system" fn(*const Object, *mut [usize; 2], *mut c_void, u32, i32) -> i32;

/// What the system says about a path, of a link itself and not of what it leads to.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Known {
    /// FILE_ATTRIBUTE_...
    pub attributes: u32,
    /// In bytes.
    pub size: i64,
    /// When it was last written, in steps of 100 ns since the year 1601.
    pub written: i64,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Look {
    There(Known),
    /// The system says clearly that nothing has this name.
    NotThere,
    /// It can only be told by opening it: an old Windows, a file system or a server that does not know this question,
    /// a path that is not written in full, or an error.
    Unsure,
}

/// Asks about a path without opening it. `path` is written in full: C:\..., \\server\..., or with \\?\ in front.
pub fn look(path: &[u16]) -> Look {
    static QUERY: OnceLock<Option<QueryByName>> = OnceLock::new();
    let query = *QUERY.get_or_init(|| {
        let name: Vec<u16> = "ntdll.dll\0".encode_utf16().collect();
        // SAFETY: both names end in a zero. ntdll is in every process and never leaves it.
        let found =
            unsafe { GetProcAddress(GetModuleHandleW(name.as_ptr()), c"NtQueryInformationByName".as_ptr().cast()) };
        // SAFETY: a null pointer becomes None, and the function by this name has this shape since Windows 10 1703.
        unsafe { std::mem::transmute::<*mut c_void, Option<QueryByName>>(found) }
    });
    let (Some(query), Some(path)) = (query, as_the_kernel_writes_it(path)) else { return Look::Unsure };
    let Ok(length) = u16::try_from(path.len() * 2) else { return Look::Unsure };
    let name = Text { length, room: length, start: path.as_ptr() };
    let object = Object {
        length: size_of::<Object>() as u32,
        root: null_mut(),
        name: &name,
        attributes: 0x40, // capitals do not count
        security: null_mut(),
        quality: null_mut(),
    };
    // FILE_STAT_INFORMATION: number, made, read, written, changed, room, size (8 bytes each), attributes, tag, links,
    // rights (4 bytes each).
    let mut found = [0u64; 9];
    let mut status = [0usize; 2];
    // SAFETY: everything pointed to lives until the call is over, and the size is the one of `found`.
    let code = unsafe { query(&object, &mut status, found.as_mut_ptr().cast(), 72, 68) };
    match code.cast_unsigned() {
        0 => Look::There(Known {
            attributes: found[7] as u32,
            size: found[6].cast_signed(),
            written: found[3].cast_signed(),
        }),
        // "Object name not found", "object path not found".
        0xC000_0034 | 0xC000_003A => Look::NotThere,
        _ => Look::Unsure,
    }
}

/// \\?\C:\x and C:\x are \??\C:\x inside of Windows, and \\server\x is \??\UNC\server\x.
fn as_the_kernel_writes_it(path: &[u16]) -> Option<Vec<u16>> {
    const BACK: u16 = b'\\' as u16;
    let text = |text: &str| text.encode_utf16().collect::<Vec<u16>>();
    let (front, rest) = if let Some(rest) = path.strip_prefix(text(r"\\?\").as_slice()) {
        (r"\??\", rest)
    } else if let Some(rest) = path.strip_prefix(&[BACK, BACK]) {
        (r"\??\UNC\", rest)
    } else if path.len() >= 3 && path[1] == u16::from(b':') && path[2] == BACK {
        (r"\??\", path)
    } else {
        return None;
    };
    if rest.contains(&u16::from(b'/')) || rest.contains(&0) || rest.starts_with(&text(r".\")) {
        return None;
    }
    let mut whole = text(front);
    whole.extend_from_slice(rest);
    Some(whole)
}

/// Something that the system tells when it happened.
#[derive(Debug)]
pub(crate) struct Event(OwnedHandle);

impl Event {
    pub(crate) fn new() -> io::Result<Self> {
        // SAFETY: no security, no name.
        let handle = unsafe { CreateEventW(null_mut(), 1, 0, null_mut()) };
        if handle.is_null() {
            return Err(io::Error::last_os_error());
        }
        // SAFETY: it was just made, and nobody else has it.
        Ok(Self(unsafe { OwnedHandle::from_raw_handle(handle) }))
    }

    pub(crate) fn raw(&self) -> *mut c_void {
        self.0.as_raw_handle()
    }

    /// Whether it happened within this time. Without a limit when there is none.
    pub(crate) fn wait(&self, milliseconds: Option<u32>) -> bool {
        // SAFETY: the handle is open as long as we are.
        unsafe { WaitForSingleObject(self.raw(), milliseconds.unwrap_or(u32::MAX)) == 0 }
    }
}

/// OVERLAPPED
#[repr(C)]
struct State {
    inside: [usize; 2],
    at: u64,
    event: *mut c_void,
}

/// All that belongs to the system from the question to the answer.
#[repr(C)]
struct Request {
    state: State,
    /// REQUEST_OPLOCK_INPUT_BUFFER: version 1, 12 bytes; others may read, and we are asked first; a request.
    question: [u32; 3],
    /// REQUEST_OPLOCK_OUTPUT_BUFFER
    answer: [u32; 6],
    event: Event,
}

/// A folder (or file) that is open here, and that nobody is refused because of that: who wants to rename or delete
/// it, or a folder above it, waits until this is dropped. So keep it for a moment only. Not every drive can do it:
/// servers and some sticks refuse, and then the folder is simply open.
pub struct Courtesy {
    file: Option<File>,
    request: Option<Box<Request>>,
}

impl Courtesy {
    /// `file` has to be opened with FILE_FLAG_OVERLAPPED, or this would wait until somebody wants the file.
    pub fn new(file: File) -> Self {
        let request = Self::ask(&file);
        Self { file: Some(file), request }
    }

    /// The question and the answer are given up only when the system is through with them (see `drop`).
    fn ask(file: &File) -> Option<Box<Request>> {
        let event = Event::new().ok()?;
        let state = State { inside: [0; 2], at: 0, event: event.raw() };
        let mut request = Box::new(Request { state, question: [1 | 12 << 16, 1 | 2, 1], answer: [0; 6], event });
        let all: *mut Request = &mut *request;
        let mut done = 0;
        // SAFETY: the pointers lead into the box, which stays where it is until the event says that the system has
        // answered, or for ever.
        let over = unsafe {
            DeviceIoControl(
                file.as_raw_handle(),
                0x0009_0240, // FSCTL_REQUEST_OPLOCK
                (&raw const (*all).question).cast(),
                12,
                (&raw mut (*all).answer).cast(),
                24,
                &mut done,
                &raw mut (*all).state,
            )
        };
        const PENDING: i32 = 997;
        // Pending is what we want: the answer comes when somebody wants the folder.
        (over == 0 && io::Error::last_os_error().raw_os_error() == Some(PENDING)).then_some(request)
    }

    pub fn file(&self) -> &File {
        self.file.as_ref().expect("it is only taken when this is dropped")
    }

    /// Whether the system took the question.
    pub fn is_granted(&self) -> bool {
        self.request.is_some()
    }
}

impl Drop for Courtesy {
    fn drop(&mut self) {
        // Closing it is the answer to whoever waits, and ends the question.
        drop(self.file.take());
        if let Some(request) = self.request.take()
            && !request.event.wait(Some(5000))
        {
            Box::leak(request); // the system may still write there
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use std::os::windows::ffi::OsStrExt;
    use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
    use std::path::{Path, PathBuf};
    use std::time::Duration;

    struct Tree(PathBuf);

    impl Tree {
        fn new(name: &str) -> Self {
            let root = std::env::temp_dir().join(format!("odd-quiet-{name}-{}", std::process::id()));
            fs::create_dir_all(root.join("a/in")).unwrap();
            fs::write(root.join("a/in/file.txt"), "123").unwrap();
            Self(root)
        }
    }

    impl Drop for Tree {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn units(path: &Path) -> Vec<u16> {
        path.as_os_str().encode_wide().collect()
    }

    #[test]
    fn a_look_says_what_an_opened_file_says() {
        let tree = Tree::new("look");
        // Right after every change, too: a folder's time must not be an old one.
        for round in 0..200 {
            fs::write(tree.0.join(format!("a/in/{round}.txt")), vec![b'x'; round]).unwrap();
            for path in ["a", "a/in", "a/in/file.txt", &format!("a/in/{round}.txt")] {
                let path = tree.0.join(path.replace('/', "\\"));
                let Look::There(known) = look(&units(&path)) else { return }; // not every file system can tell
                let data = fs::symlink_metadata(&path).unwrap();
                assert_eq!(
                    (known.attributes, known.written),
                    (data.file_attributes(), data.last_write_time().cast_signed()),
                    "{path:?}"
                );
                assert!(data.is_dir() || known.size == data.len().cast_signed());
            }
        }
        assert_eq!(look(&units(&tree.0.join("not there"))), Look::NotThere);
        assert_eq!(look(&units(&tree.0.join("not\\there"))), Look::NotThere);
        assert_eq!(look(&units(Path::new("a\\in"))), Look::Unsure);
    }

    #[test]
    fn a_folder_that_is_open_here_can_be_renamed_with_what_is_above_it() {
        let tree = Tree::new("courtesy");
        let open = || {
            let folder = fs::OpenOptions::new()
                .access_mode(1)
                .share_mode(7)
                .custom_flags(0x0200_0000 | 0x4000_0000)
                .open(tree.0.join("a\\in"))
                .unwrap();
            Courtesy::new(folder)
        };
        let folder = open();
        if !folder.is_granted() {
            return; // not every file system can do it
        }
        std::thread::scope(|scope| {
            let renaming = scope.spawn(|| fs::rename(tree.0.join("a"), tree.0.join("b")));
            std::thread::sleep(Duration::from_millis(50));
            assert!(!renaming.is_finished(), "it waits for us");
            drop(folder);
            renaming.join().unwrap().unwrap();
        });
        // Nobody wanted it: that ends just as well.
        fs::rename(tree.0.join("b"), tree.0.join("a")).unwrap();
        drop(open());
    }
}
