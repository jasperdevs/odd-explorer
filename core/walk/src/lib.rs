//! Lists everything in a folder, with several threads. The base for a search, an index, a size count, or a pile of
//! files to pack. Links are listed but never followed, so there are no circles.

use std::borrow::Cow;
use std::ffi::OsString;
use std::io;
use std::path::{Path, PathBuf};
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};
use std::time::UNIX_EPOCH;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    File,
    Folder,
    /// A symbolic link, or a junction on Windows.
    Link,
    /// Something else, like a socket.
    Other,
}

#[derive(Debug)]
pub struct Entry {
    pub name: OsString,
    pub kind: Kind,
    /// In bytes. 0 without `details`, and for everything that is no file.
    pub size: u64,
    /// When it was changed, in milliseconds since 1970. 0 without `details`.
    pub changed: i64,
}

pub struct Folder {
    pub path: PathBuf,
    pub entries: Vec<Entry>,
    /// Set when the folder could not be read, or not to its end.
    pub trouble: Option<io::Error>,
}

pub struct Options {
    /// Size and time. On Windows they come for free, on Mac and Linux each file costs a call.
    pub details: bool,
    /// Whether to look into this folder too.
    pub enter: fn(&Path) -> bool,
    pub threads: usize,
}

impl Default for Options {
    fn default() -> Self {
        // More threads than this only wait for the disk.
        let threads = std::thread::available_parallelism().map_or(4, |n| n.get().min(8));
        Self { details: true, enter: |_| true, threads }
    }
}

/// Calls `visit` once for every folder, from several threads and in no fixed order. An error from `visit` ends it.
pub fn walk<E: Send>(
    roots: Vec<PathBuf>,
    options: &Options,
    visit: impl Fn(Folder) -> Result<(), E> + Sync,
) -> Result<(), E> {
    let pile =
        Pile { state: Mutex::new(State { open: roots.len(), folders: roots, error: None }), more: Condvar::new() };
    let work = || {
        while let Some(path) = pile.next() {
            let _done = Done(&pile);
            let folder = list(path, options.details);
            let inner = folder.entries.iter().filter(|entry| entry.kind == Kind::Folder);
            let inner: Vec<_> =
                inner.map(|entry| folder.path.join(&entry.name)).filter(|p| (options.enter)(p)).collect();
            pile.add(inner);
            if let Err(error) = visit(folder) {
                pile.stop(Some(error));
            }
        }
    };
    std::thread::scope(|scope| {
        let others: Vec<_> = (1..options.threads).map(|_| scope.spawn(work)).collect();
        work();
        for other in others {
            // With its own message. Without this it would only be "a scoped thread panicked".
            other.join().unwrap_or_else(|payload| std::panic::resume_unwind(payload));
        }
    });
    let state = pile.state.into_inner().unwrap_or_else(PoisonError::into_inner);
    state.error.map_or(Ok(()), Err)
}

/// Lists one folder.
pub fn list(path: PathBuf, details: bool) -> Folder {
    let mut folder = Folder { path, entries: Vec::new(), trouble: None };
    let reader = match std::fs::read_dir(real(&folder.path)) {
        Ok(reader) => reader,
        Err(error) => return Folder { trouble: Some(error), ..folder },
    };
    for entry in reader {
        match entry.and_then(|entry| read(&entry, details)) {
            Ok(entry) => folder.entries.push(entry),
            // Deleted since it was listed.
            Err(error) if error.kind() == io::ErrorKind::NotFound => {}
            Err(error) => folder.trouble = Some(error),
        }
    }
    folder
}

/// Windows drops a dot or a space at the end of a name, and then "foo." would show what is in "foo". Folders like
/// that come from Linux, a Mac, or an archive. With \\?\ in front it takes the path as it is.
#[cfg(windows)]
fn real(path: &Path) -> Cow<'_, Path> {
    use std::path::{Component, Prefix};
    let ends = |part| matches!(part, Component::Normal(name) if name.as_encoded_bytes().ends_with(b".") || name.as_encoded_bytes().ends_with(b" "));
    let mut parts = path.components();
    if !path.is_absolute() || !path.components().any(ends) || path.components().any(|part| part == Component::ParentDir)
    {
        return path.into();
    }
    let mut real = OsString::from(r"\\?\");
    match parts.next() {
        Some(Component::Prefix(prefix)) => match prefix.kind() {
            Prefix::Disk(_) => real.push(prefix.as_os_str()),
            Prefix::UNC(server, share) => {
                [r"UNC\".as_ref(), server, r"\".as_ref(), share].iter().for_each(|p| real.push(p))
            }
            _ => return path.into(),
        },
        _ => return path.into(),
    }
    for part in parts {
        if let Component::Normal(name) = part {
            real.push(r"\");
            real.push(name);
        }
    }
    PathBuf::from(real).into()
}
#[cfg(not(windows))]
fn real(path: &Path) -> Cow<'_, Path> {
    path.into()
}

fn read(entry: &std::fs::DirEntry, details: bool) -> io::Result<Entry> {
    let kind = entry.file_type()?;
    let kind = match kind {
        _ if kind.is_symlink() => Kind::Link,
        _ if kind.is_dir() => Kind::Folder,
        _ if kind.is_file() => Kind::File,
        _ => Kind::Other,
    };
    let (mut size, mut changed) = (0, 0);
    if details {
        let data = entry.metadata()?;
        size = if kind == Kind::File { data.len() } else { 0 };
        changed = data.modified().map_or(0, |time| match time.duration_since(UNIX_EPOCH) {
            Ok(after) => after.as_millis() as i64,
            Err(before) => -(before.duration().as_millis() as i64),
        });
    }
    Ok(Entry { name: entry.file_name(), kind, size, changed })
}

/// The folders that still have to be listed.
struct Pile<E> {
    state: Mutex<State<E>>,
    more: Condvar,
}

struct State<E> {
    folders: Vec<PathBuf>,
    /// How many are on the pile or being listed. At 0 everything is done.
    open: usize,
    error: Option<E>,
}

impl<E> Pile<E> {
    fn lock(&self) -> MutexGuard<'_, State<E>> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }
    fn next(&self) -> Option<PathBuf> {
        let mut state = self.lock();
        loop {
            if state.open == 0 {
                return None;
            }
            // The last one first: that keeps the pile small.
            if let Some(folder) = state.folders.pop() {
                return Some(folder);
            }
            state = self.more.wait(state).unwrap_or_else(PoisonError::into_inner);
        }
    }
    fn add(&self, folders: Vec<PathBuf>) {
        let mut state = self.lock();
        if state.open == 0 {
            return; // stopped
        }
        state.open += folders.len();
        let many = folders.len();
        state.folders.extend(folders);
        drop(state);
        (0..many).for_each(|_| self.more.notify_one());
    }
    fn stop(&self, error: Option<E>) {
        let mut state = self.lock();
        state.open = 0;
        state.folders.clear();
        state.error = state.error.take().or(error);
        self.more.notify_all();
    }
}

/// Counts a folder as done, also when `visit` panics. Otherwise the other threads would wait forever.
struct Done<'a, E>(&'a Pile<E>);

impl<E> Drop for Done<'_, E> {
    fn drop(&mut self) {
        if std::thread::panicking() {
            return self.0.stop(None);
        }
        let mut state = self.0.lock();
        state.open = state.open.saturating_sub(1);
        if state.open == 0 {
            self.0.more.notify_all();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    /// A folder with 40 folders of 25 files, 3 deep, that goes away again.
    struct Tree(PathBuf);
    impl Tree {
        fn new(name: &str) -> Self {
            let root = std::env::temp_dir().join(format!("odd-walk-{name}-{}", std::process::id()));
            for i in 0..40 {
                let folder = root.join(format!("a{}/b{}/c{i}", i % 3, i % 7));
                fs::create_dir_all(&folder).unwrap();
                (0..25).for_each(|j| fs::write(folder.join(format!("{j}.txt")), vec![b'x'; j]).unwrap());
            }
            Self(root)
        }
    }
    impl Drop for Tree {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn finds_everything_once() {
        let tree = Tree::new("all");
        for threads in [1, 8] {
            let files = Mutex::new(Vec::new());
            let options = Options { threads, ..Options::default() };
            walk(vec![tree.0.clone()], &options, |folder| {
                assert!(folder.trouble.is_none());
                let inside = folder.entries.iter().filter(|e| e.kind == Kind::File);
                files.lock().unwrap().extend(inside.map(|e| (folder.path.join(&e.name), e.size, e.changed)));
                Ok::<_, ()>(())
            })
            .unwrap();
            let mut files = files.into_inner().unwrap();
            assert_eq!(files.iter().map(|f| f.1).sum::<u64>(), 40 * (0..25).sum::<u64>());
            assert!(files.iter().all(|f| f.2 > 1_600_000_000_000));
            files.sort();
            files.dedup();
            assert_eq!(files.len(), 1000);
        }
    }

    #[test]
    fn a_folder_that_is_missing_is_reported() {
        let seen = Mutex::new(0);
        walk(vec!["/odd/not/here".into()], &Options::default(), |folder| {
            *seen.lock().unwrap() += 1;
            assert_eq!(folder.trouble.unwrap().kind(), io::ErrorKind::NotFound);
            Ok::<_, ()>(())
        })
        .unwrap();
        assert_eq!(seen.into_inner().unwrap(), 1);
        walk(vec![], &Options::default(), |_| Err("not called")).unwrap();
    }

    #[test]
    fn an_error_ends_it() {
        let tree = Tree::new("error");
        assert_eq!(walk(vec![tree.0.clone()], &Options::default(), |_| Err("enough")), Err("enough"));
    }

    #[test]
    #[should_panic(expected = "on purpose")]
    fn a_panic_ends_it_too() {
        let tree = Tree::new("panic");
        let _ = walk(vec![tree.0.clone()], &Options::default(), |folder| {
            if folder.path.ends_with("c5") {
                panic!("on purpose")
            }
            Ok::<_, ()>(())
        });
    }

    #[cfg(windows)]
    #[test]
    fn a_dot_at_the_end_belongs_to_the_name() {
        let tree = Tree::new("dot");
        let inside = |name: &str| PathBuf::from(format!(r"\\?\{}\{name}", tree.0.display()));
        for (folder, file) in [("foo", "right"), ("foo.", "dot"), ("foo ", "space")] {
            fs::create_dir(inside(folder)).unwrap();
            fs::write(inside(folder).join(file), "").unwrap();
            let found = list(tree.0.join(folder), true).entries;
            assert_eq!(found.iter().map(|e| e.name.to_str().unwrap()).collect::<Vec<_>>(), [file]);
        }
        assert_eq!(real(Path::new(r"\\server\share\a.\b")), Path::new(r"\\?\UNC\server\share\a.\b"));
        ["foo", "foo.", "foo "].iter().for_each(|name| fs::remove_dir_all(inside(name)).unwrap());
    }

    #[cfg(unix)]
    #[test]
    fn links_are_not_followed() {
        let tree = Tree::new("link");
        std::os::unix::fs::symlink(&tree.0, tree.0.join("round")).unwrap();
        let links = Mutex::new(0);
        walk(vec![tree.0.clone()], &Options::default(), |folder| {
            *links.lock().unwrap() += folder.entries.iter().filter(|e| e.kind == Kind::Link).count();
            Ok::<_, ()>(())
        })
        .unwrap();
        assert_eq!(links.into_inner().unwrap(), 1);
    }
}
