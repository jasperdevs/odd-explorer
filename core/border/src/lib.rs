//! The border between C# and Rust. The same in every app, so change it only in odd-suite.
//!
//! There is one way across: C# gives the name of a function and one block of bytes with the question, and gets
//! one block with the answer or the trouble. Everything `unsafe` is in this crate. An engine has none.

mod block;
mod call;
mod crew;
#[cfg(windows)]
pub mod folder;
#[cfg(windows)]
pub mod quiet;
mod shelf;
mod trouble;

pub use block::{Answer, Ask};
pub use call::{Call, Parts, Signal};
pub use crew::Crew;
pub use shelf::Shelf;
pub use trouble::{At, Kind, Result, Trouble};

use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind, resume_unwind};
use std::sync::{Mutex, Once, PoisonError};

/// Goes up when the two sides no longer fit together. C# asks for it once, see `Engine.Version`.
pub const VERSION: u32 = 1;

/// What every function of an engine looks like.
pub type Work = fn(&mut Ask, &Call) -> Result<Answer>;

/// A block that belongs to Rust. C# reads it and gives it back with `odd_free`.
#[repr(C)]
pub struct Block {
    start: *mut u8,
    length: usize,
    capacity: usize,
}

/// What C# keeps ready while a call runs. Each part may be missing.
#[repr(C)]
pub struct Link {
    signal: *const Signal,
    /// Takes one part of the answer. Gives 0 when it wants no more.
    take: Option<unsafe extern "C" fn(state: *mut c_void, start: *const u8, length: usize) -> i32>,
    state: *mut c_void,
}

/// Lets the way to C# go to the engine's other threads.
struct Taker<'a>(&'a Link);
// SAFETY: C# promises that `take` can be called from every thread with this `state`, one call at a time.
// `Call` keeps that by holding a lock while it calls.
unsafe impl Send for Taker<'_> {}

impl Taker<'_> {
    fn give(&self, part: &[u8]) -> bool {
        let Some(take) = self.0.take else { return true };
        // SAFETY: `state` came with `take`, and `part` stays where it is until `take` is back.
        unsafe { take(self.0.state, part.as_ptr(), part.len()) != 0 }
    }
}

/// Runs one function of an engine. Gives 0, or the number of the trouble's `Kind`. Never panics.
///
/// # Safety
/// `name` and `ask` have to point to that many bytes, `link` to a `Link` that stays until this is back, and
/// `out` to a place for a `Block`.
pub unsafe fn enter(
    works: &[(&str, Work)],
    name: (*const u8, usize),
    ask: (*const u8, usize),
    link: *const Link,
    out: *mut Block,
) -> i32 {
    keep_panics_quiet();
    let run = || {
        // SAFETY: promised by whoever calls.
        let (name, ask, link) = unsafe { (bytes(name), bytes(ask), &*link) };
        let work = works.iter().find(|(known, _)| known.as_bytes() == name);
        let (_, work) = work.ok_or_else(|| {
            Trouble::new(Kind::Damaged, format!("the engine has no function \"{}\"", String::from_utf8_lossy(name)))
        })?;
        let own = Signal::default();
        // SAFETY: promised by whoever calls. Both sides only use it atomically.
        let signal = unsafe { link.signal.as_ref() }.unwrap_or(&own);
        let taker = Taker(link);
        let mut ask = Ask::new(ask);
        let answer = work(&mut ask, &Call::new(signal, move |part| taker.give(part)))?;
        ask.end()?;
        Ok(answer)
    };
    let result = catch_unwind(AssertUnwindSafe(run)).unwrap_or_else(|payload| {
        let text = text_of(&*payload);
        // Dropping it could panic once more.
        if let Err(again) = catch_unwind(AssertUnwindSafe(|| drop(payload))) {
            std::mem::forget(again);
        }
        Err(Trouble::new(Kind::Crashed, text))
    });
    let (code, answer) = match result {
        Ok(answer) => (0, answer),
        Err(trouble) => (trouble.kind as i32, trouble.into_answer()),
    };
    let mut bytes = std::mem::ManuallyDrop::new(answer.into_bytes());
    let block = Block { start: bytes.as_mut_ptr(), length: bytes.len(), capacity: bytes.capacity() };
    // SAFETY: promised by whoever calls.
    unsafe { out.write(block) };
    code
}

/// # Safety
/// `block` has to come from `enter`, and may be given back only once.
pub unsafe fn free(block: Block) {
    // SAFETY: these three came out of a `Vec<u8>` in `enter`.
    drop(unsafe { Vec::from_raw_parts(block.start, block.length, block.capacity) });
}

/// # Safety
/// Has to point to that many bytes. Without any, the pointer doesn't matter.
unsafe fn bytes<'a>((start, length): (*const u8, usize)) -> &'a [u8] {
    if length == 0 {
        return &[];
    }
    // SAFETY: promised by whoever calls.
    unsafe { std::slice::from_raw_parts(start, length) }
}

static LAST_PANIC: Mutex<String> = Mutex::new(String::new());

/// The message of a panic. Also with its place in the code, unless another call has crashed since.
fn text_of(payload: &(dyn std::any::Any + Send)) -> String {
    let text = payload.downcast_ref::<&str>().copied().or_else(|| payload.downcast_ref::<String>().map(String::as_str));
    let last = LAST_PANIC.lock().unwrap_or_else(PoisonError::into_inner);
    match text {
        Some(text) if !last.contains(text) => text.into(),
        _ => last.clone(),
    }
}

/// A panic becomes the detail of the trouble instead of text in a console that nobody sees.
fn keep_panics_quiet() {
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        std::panic::set_hook(Box::new(|panic| {
            *LAST_PANIC.lock().unwrap_or_else(PoisonError::into_inner) = panic.to_string();
        }));
    });
}

/// Waits for a thread, and lets its panic go on here, so that it reaches the border.
pub fn join<T>(thread: std::thread::ScopedJoinHandle<'_, T>) -> T {
    thread.join().unwrap_or_else(|payload| resume_unwind(payload))
}

/// Writes the three functions that C# finds in the library: `engine! { walk, find }`.
#[macro_export]
macro_rules! engine {
    ($($work:ident),* $(,)?) => {
        #[unsafe(no_mangle)]
        extern "C" fn odd_version() -> u32 {
            $crate::VERSION
        }

        /// # Safety
        /// See `odd_border::enter`.
        #[unsafe(no_mangle)]
        unsafe extern "C" fn odd_run(
            name: *const u8,
            name_length: usize,
            ask: *const u8,
            ask_length: usize,
            link: *const $crate::Link,
            out: *mut $crate::Block,
        ) -> i32 {
            const WORKS: &[(&str, $crate::Work)] = &[$((stringify!($work), $work)),*];
            // SAFETY: C# keeps the promises, see Engine.cs.
            unsafe { $crate::enter(WORKS, (name, name_length), (ask, ask_length), link, out) }
        }

        /// # Safety
        /// See `odd_border::free`.
        #[unsafe(no_mangle)]
        unsafe extern "C" fn odd_free(block: $crate::Block) {
            // SAFETY: C# keeps the promises, see Engine.cs.
            unsafe { $crate::free(block) }
        }
    };
}

#[cfg(test)]
mod tests {
    use super::*;

    fn double(ask: &mut Ask, _: &Call) -> Result<Answer> {
        let number = ask.number()?;
        Ok(Answer::new().number(number * 2))
    }
    fn crash(_: &mut Ask, _: &Call) -> Result<Answer> {
        panic!("on purpose")
    }
    fn crash_beside(_: &mut Ask, _: &Call) -> Result<Answer> {
        std::thread::scope(|scope| join(scope.spawn(|| panic!("beside"))))
    }
    fn parts(_: &mut Ask, call: &Call) -> Result<Answer> {
        for i in 0..5 {
            call.send(Answer::new().number(i))?;
        }
        Ok(Answer::new())
    }
    const WORKS: &[(&str, Work)] =
        &[("double", double), ("crash", crash), ("crash_beside", crash_beside), ("parts", parts)];

    /// Does what C# does.
    fn run(name: &str, ask: &[u8], link: &Link) -> (i32, Vec<u8>) {
        let mut out = Block { start: std::ptr::null_mut(), length: 0, capacity: 0 };
        // SAFETY: all of it lives until `enter` is back.
        let code = unsafe { enter(WORKS, (name.as_ptr(), name.len()), (ask.as_ptr(), ask.len()), link, &mut out) };
        // SAFETY: the block just came from `enter` and is given back once.
        unsafe {
            let copy = bytes((out.start, out.length)).to_vec();
            free(out);
            (code, copy)
        }
    }
    const ALONE: Link = Link { signal: std::ptr::null(), take: None, state: std::ptr::null_mut() };

    #[test]
    fn a_call_gives_its_answer() {
        let (code, answer) = run("double", &Answer::new().number(21).into_bytes(), &ALONE);
        assert_eq!((code, Ask::new(&answer).number().unwrap()), (0, 42));
    }

    #[test]
    fn a_wrong_question_is_a_trouble() {
        for ask in [vec![], vec![1, 2, 3], Answer::new().number(1).yes(true).into_bytes()] {
            assert_eq!(run("double", &ask, &ALONE).0, Kind::Damaged as i32);
        }
        assert_eq!(run("nothing", &[], &ALONE).0, Kind::Damaged as i32);
    }

    #[test]
    fn a_panic_stays_here() {
        for (name, text) in [("crash", "on purpose"), ("crash_beside", "beside")] {
            let (code, answer) = run(name, &[], &ALONE);
            let mut answer = Ask::new(&answer);
            answer.path().unwrap();
            assert_eq!(code, Kind::Crashed as i32);
            assert!(answer.text().unwrap().contains(text));
        }
        assert_eq!(run("double", &Answer::new().number(1).into_bytes(), &ALONE).0, 0);
    }

    #[test]
    fn parts_arrive_until_nobody_wants_them() {
        unsafe extern "C" fn take(state: *mut c_void, start: *const u8, length: usize) -> i32 {
            // SAFETY: `state` is the list below, and only one call runs at a time.
            let got = unsafe { &mut *state.cast::<Vec<i64>>() };
            // SAFETY: promised by `Taker::give`.
            got.push(Ask::new(unsafe { bytes((start, length)) }).number().unwrap());
            (got.len() < 3).into()
        }
        let mut got: Vec<i64> = Vec::new();
        let link = Link { signal: std::ptr::null(), take: Some(take), state: (&raw mut got).cast() };
        assert_eq!(run("parts", &[], &link).0, Kind::Canceled as i32);
        assert_eq!(got, [0, 1, 2]);
    }
}
