//! OddExplorer's engine. A function reads its question in the order in which C# wrote it, and gives an answer.
//! The C# side of every function here is in src/OddExplorer.Engine/Core.cs.
#![forbid(unsafe_code)]

pub mod fill;
pub mod fold;
mod fold_table;
pub mod index;
mod kept;
pub mod list;
pub mod rules;
pub mod scan;
pub mod search;
pub mod store;

use kept::{
    index_change, index_close, index_facts, index_load, index_new, index_rows, index_save, index_scan, index_search,
    index_show, index_usage,
};
use list::{LEFT_OUT, Lister, Listing, State};
use odd_border::{Answer, Ask, Call, Kind, Result, Trouble, engine};
use rules::{Rules, Units};
use std::cell::RefCell;
use std::collections::VecDeque;
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};
use std::time::{Duration, Instant};

engine! {
    walk, list, fold, index_new, index_close, index_facts, index_change, index_rows, index_scan, index_save,
    index_load, index_usage, index_search, index_show
}

/// A name or a path, as UTF-16 with the low byte first. Not as `path`, because that would first make a string of
/// the system's kind out of it, for every single file.
fn units(ask: &mut Ask) -> Result<Units> {
    Ok(ask.bytes()?.chunks_exact(2).map(|unit| u16::from_le_bytes([unit[0], unit[1]])).collect())
}

fn bytes_of(units: &[u16]) -> Vec<u8> {
    units.iter().flat_map(|unit| unit.to_le_bytes()).collect()
}

/// Names as they are searched: a list of names in UTF-16, and for each its folded bytes. For questions, and for
/// the test that compares the folding with the one in C#.
fn fold(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let names = ask.list(|ask| Ok(ask.bytes()?.to_vec()))?;
    call.check()?;
    let mut folded = Vec::new();
    Ok(Answer::new().list(names.iter(), |to, name| {
        folded.clear();
        fold::fold_bytes(name, &mut folded);
        to.bytes(&folded)
    }))
}

/// Everything below these folders. Gives each folder as a part: its path, its time, whether it could be read, and
/// what is in it. A folder always comes before the folders inside it.
fn walk(ask: &mut Ask, call: &Call) -> Result<Answer> {
    let roots = ask.list(units)?;
    let threads = usize::try_from(ask.number()?).unwrap_or(1).clamp(1, 64);
    let ignore_case = ask.yes()?;
    let (excluded, mounts, other_roots) = (ask.list(units)?, ask.list(units)?, ask.list(units)?);
    let rules = Rules::new(ignore_case, &excluded, mounts, &other_roots);
    let parts = InOrder::new(call);
    scan::walk(roots, &rules, threads, |path, state, listing| {
        call.done(listing.items.len() as u64);
        parts.add(|to| folder(to, Some(path), state, listing))
    })?;
    parts.end()?;
    Ok(Answer::new())
}

/// What is in one folder, without the folders inside it and without any rules. With the folder's time, when the
/// one who asks knows it already (not above 0 when not).
fn list(ask: &mut Ask, call: &Call) -> Result<Answer> {
    thread_local! { static LISTER: RefCell<Lister> = RefCell::default(); }
    let path = units(ask)?;
    let known = ask.number()?;
    call.check()?;
    LISTER.with_borrow_mut(|lister| {
        let state = lister.list(&path, (known > 0).then_some(known));
        Ok(folder(Written::default(), None, state, &lister.listing).answer)
    })
}

/// An answer, and how long it is by now.
#[derive(Default)]
struct Written {
    answer: Answer,
    length: usize,
}

impl Written {
    fn bytes(self, bytes: &[u8]) -> Self {
        Self { answer: self.answer.bytes(bytes), length: self.length + 4 + bytes.len() }
    }
    fn number(self, number: i64) -> Self {
        Self { answer: self.answer.number(number), length: self.length + 8 }
    }
    fn count(self, count: usize) -> Self {
        Self { answer: self.answer.count(count), length: self.length + 4 }
    }
}

/// One folder: [path,] time, state, how many entries, and for each its name, size, time and flags.
fn folder(mut to: Written, path: Option<&[u16]>, state: State, listing: &Listing) -> Written {
    if let Some(path) = path {
        to = to.bytes(&bytes_of(path));
    }
    let shown = listing.items.iter().filter(|item| item.flags & LEFT_OUT == 0);
    to = to.number(listing.changed).count(state as usize).count(shown.clone().count());
    shown.fold(to, |to, item| {
        to.bytes(item.name(&listing.names)).number(item.size).number(item.changed).count(item.flags.into())
    })
}

/// Collects folders and sends them together: the first at once, then after 64 KB or 50 ms. Unlike `Parts` it keeps
/// them in the order in which they were added, because the app must hear of a folder before it hears of the
/// folders inside it. Whoever fills a block while nobody sends becomes the one who sends, and goes on until
/// nothing waits. The others read on meanwhile, so reading and the app's work on what was read overlap.
struct InOrder<'a, 'c> {
    call: &'a Call<'c>,
    line: Mutex<Line>,
    moved: Condvar,
}

#[derive(Default)]
struct Line {
    /// The block that is being filled.
    block: Written,
    /// When the last block was closed.
    closed: Option<Instant>,
    /// Closed blocks that wait to be sent, the oldest first.
    full: VecDeque<Answer>,
    sending: bool,
    /// The app took a part badly or it was canceled: nothing more is sent.
    over: bool,
}

/// So many blocks may wait. More would only fill memory when the app is slower than the reading.
const WAITING_BLOCKS: usize = 32;

impl<'a, 'c> InOrder<'a, 'c> {
    fn new(call: &'a Call<'c>) -> Self {
        Self { call, line: Mutex::default(), moved: Condvar::new() }
    }

    fn lock(&self) -> MutexGuard<'_, Line> {
        self.line.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn add(&self, write: impl FnOnce(Written) -> Written) -> Result<()> {
        self.call.check()?;
        let mut line = self.lock();
        line.block = write(std::mem::take(&mut line.block));
        let late = line.closed.is_none_or(|closed| closed.elapsed() > Duration::from_millis(50));
        if !late && line.block.length < 64 * 1024 {
            return Ok(());
        }
        line.closed = Some(Instant::now());
        let block = std::mem::take(&mut line.block).answer;
        line.full.push_back(block);
        while line.sending && !line.over && line.full.len() > WAITING_BLOCKS {
            line = self.moved.wait(line).unwrap_or_else(PoisonError::into_inner);
        }
        if line.over {
            return Err(Trouble::new(Kind::Canceled, String::new()));
        }
        if line.sending {
            return Ok(());
        }
        line.sending = true;
        // Also when sending panics, the others must not wait forever.
        let mut sender = Sender { order: self, good: false };
        while let Some(next) = line.full.pop_front() {
            drop(line);
            self.call.send(next)?;
            self.moved.notify_all();
            line = self.lock();
        }
        line.sending = false;
        sender.good = true;
        Ok(())
    }

    /// Sends what is left. Without it the last folders are missing. Only when nobody adds any more.
    fn end(self) -> Result<()> {
        let Line { block, full, over, .. } = self.line.into_inner().unwrap_or_else(PoisonError::into_inner);
        if over {
            return Err(Trouble::new(Kind::Canceled, String::new()));
        }
        for waiting in full {
            self.call.send(waiting)?;
        }
        if block.length == 0 { Ok(()) } else { self.call.send(block.answer) }
    }
}

/// The one who sends right now. Leaving without `good` means a part was not taken.
struct Sender<'o, 'a, 'c> {
    order: &'o InOrder<'a, 'c>,
    good: bool,
}

impl Drop for Sender<'_, '_, '_> {
    fn drop(&mut self) {
        if self.good {
            return;
        }
        let mut line = self.order.lock();
        line.sending = false;
        line.over = true;
        line.full.clear();
        drop(line);
        self.order.moved.notify_all();
    }
}

#[cfg(test)]
mod fill_tests;
#[cfg(test)]
mod tests;
