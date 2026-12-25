//! Reads whole trees of folders with several threads. Every folder is opened once. Links are entries but are never
//! entered, so there are no circles.

use crate::list::{FOLDER, LEFT_OUT, Lister, Listing, NO_ENTER, State};
use crate::rules::{Rules, Units};
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};

const SEPARATOR: u16 = std::path::MAIN_SEPARATOR as u16;

/// A folder that waits to be read.
struct Waiting {
    path: Units,
    /// Its own time, where the folder above already knows it.
    changed: Option<i64>,
}

/// Calls `visit` once for every folder under the roots, from several threads. A folder is always visited before
/// the folders inside it. What `visit` gets has the rules applied: folders that nobody enters are marked, and
/// roots of their own are marked as left out. An error from `visit` ends everything.
pub fn walk<E: Send>(
    roots: Vec<Units>,
    rules: &Rules,
    threads: usize,
    visit: impl Fn(&[u16], State, &Listing) -> Result<(), E> + Sync,
) -> Result<(), E> {
    let pile = Pile::new(roots.into_iter().map(|path| Waiting { path, changed: None }).collect());
    let work = || {
        let mut lister = Lister::default();
        let mut inside = Vec::new();
        while let Some(folder) = pile.next() {
            let _done = Done(&pile);
            let state = lister.list(&folder.path, folder.changed);
            let Listing { names, items, .. } = &mut lister.listing;
            for item in items {
                if item.flags & FOLDER == 0 {
                    continue;
                }
                let mut path = Units::with_capacity(folder.path.len() + 1 + 64);
                path.extend_from_slice(&folder.path);
                if !matches!(path.last(), Some(&last) if last == SEPARATOR || last == b'/' as u16) {
                    path.push(SEPARATOR);
                }
                let name_at = path.len();
                path.extend(item.units(names));
                if rules.is_root(&path) {
                    item.flags |= LEFT_OUT; // also a link: a root of its own is listed there, not twice
                } else if item.flags & NO_ENTER != 0 {
                    // A link, or only in a cloud.
                } else if rules.keeps_out(&path[name_at..], &path) {
                    item.flags |= NO_ENTER;
                } else {
                    // On Windows the time that a folder has noted for a folder inside it is old until somebody
                    // opens that one, so there it is asked from the folder itself.
                    let changed = if cfg!(windows) || item.changed == 0 { None } else { Some(item.changed) };
                    inside.push(Waiting { path, changed });
                }
            }
            // First tell, then hand out the folders inside: so nobody hears of a folder before the one above it.
            if let Err(error) = visit(&folder.path, state, &lister.listing) {
                pile.stop(Some(error));
            }
            pile.add(&mut inside);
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

/// The folders that still have to be read, for all threads of one walk.
pub(crate) struct Pile<T, E> {
    state: Mutex<Left<T, E>>,
    more: Condvar,
}

struct Left<T, E> {
    folders: Vec<T>,
    /// How many are on the pile or being read. At 0 everything is done.
    open: usize,
    error: Option<E>,
}

impl<T, E> Pile<T, E> {
    pub(crate) fn new(first: Vec<T>) -> Self {
        Self { state: Mutex::new(Left { open: first.len(), folders: first, error: None }), more: Condvar::new() }
    }
    /// When all threads are through: the error that ended it early, if one did.
    pub(crate) fn end(self) -> Result<(), E> {
        self.state.into_inner().unwrap_or_else(PoisonError::into_inner).error.map_or(Ok(()), Err)
    }
    fn lock(&self) -> MutexGuard<'_, Left<T, E>> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }
    pub(crate) fn next(&self) -> Option<T> {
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
    pub(crate) fn add(&self, folders: &mut Vec<T>) {
        if folders.is_empty() {
            return;
        }
        let mut state = self.lock();
        if state.open == 0 {
            folders.clear();
            return; // stopped
        }
        let many = folders.len();
        state.open += many;
        state.folders.append(folders);
        drop(state);
        if many == 1 { self.more.notify_one() } else { self.more.notify_all() }
    }
    pub(crate) fn stop(&self, error: Option<E>) {
        let mut state = self.lock();
        state.open = 0;
        state.folders.clear();
        state.error = state.error.take().or(error);
        self.more.notify_all();
    }
}

/// Counts a folder as done, also when its thread panics. Otherwise the other threads would wait forever.
pub(crate) struct Done<'a, T, E>(pub(crate) &'a Pile<T, E>);

impl<T, E> Drop for Done<'_, T, E> {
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
