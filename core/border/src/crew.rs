//! Threads that wait for work. A search wants several threads for a few thousandths of a second, many times in
//! a row, and starting a thread takes about as long as such a search (more inside a big program, where every
//! library is told of each new thread). So the threads are started once and then wait.
//!
//! The work is borrowed: `run` lends a closure to the waiting threads and comes back only when every one of
//! them has let go of it. The standard library can only promise that for threads it starts and ends inside one
//! call (`std::thread::scope`), so the promise is made here, with one `unsafe`.

use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError};
use std::thread::JoinHandle;

type Job = &'static (dyn Fn() + Sync);

struct State {
    /// The work of the caller that has its turn. It only looks as if it lived forever, see `run`.
    job: Option<Job>,
    /// How many more threads may begin with it.
    open: usize,
    /// How many are in it right now.
    running: usize,
    /// The threads that there are.
    threads: Vec<JoinHandle<()>>,
    /// Whether one of them ended in a panic.
    failed: bool,
    /// Whether they are to go home.
    closing: bool,
}

/// Threads that wait for work. One for the whole program is enough: `static CREW: Crew = Crew::new();`
pub struct Crew {
    /// Who has the threads. A second caller waits: what runs here is short.
    turn: Mutex<()>,
    state: Mutex<State>,
    work: Condvar,
    ended: Condvar,
}

impl Default for Crew {
    fn default() -> Self {
        Self::new()
    }
}

impl Crew {
    pub const fn new() -> Self {
        Self {
            turn: Mutex::new(()),
            state: Mutex::new(State {
                job: None,
                open: 0,
                running: 0,
                threads: Vec::new(),
                failed: false,
                closing: false,
            }),
            work: Condvar::new(),
            ended: Condvar::new(),
        }
    }

    fn state(&self) -> MutexGuard<'_, State> {
        self.state.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Runs `work` on this thread and on up to `helpers` others at the same time, and comes back when all of them
    /// have ended. The work has to share itself out, for example by taking pieces off a counter: every thread
    /// calls the same closure once. False when a helper ended in a panic: then what they made is not whole.
    pub fn run(&'static self, helpers: usize, work: &(dyn Fn() + Sync)) -> bool {
        if helpers == 0 {
            work();
            return true;
        }
        let _turn = self.turn.lock().unwrap_or_else(PoisonError::into_inner);
        {
            let mut state = self.state();
            while state.threads.len() < helpers {
                let started = std::thread::Builder::new().name("search".to_owned()).spawn(move || self.wait_and_work());
                // No more threads to be had: the ones that are there do it.
                let Ok(started) = started else { break };
                state.threads.push(started);
            }
            // SAFETY: only the lifetime changes. A helper takes the job out of `state` while `open` is above zero
            // and counts itself in `running` in the same step. `Leave` below, which is dropped before this function
            // returns, also when `work` panics on this thread, sets `open` to zero, waits until `running` is zero and
            // then takes the job away. So nobody holds or can get the reference once this function has returned,
            // which is when the borrow ends.
            state.job = Some(unsafe { std::mem::transmute::<&(dyn Fn() + Sync), Job>(work) });
            state.open = helpers.min(state.threads.len());
            state.failed = false;
        }
        self.work.notify_all();
        let leave = Leave(self);
        work();
        drop(leave);
        !self.state().failed
    }

    /// Ends the threads and waits until they are gone. The next `run` starts new ones. A program does not need it:
    /// waiting threads cost nothing and end with it.
    pub fn stop(&'static self) {
        let _turn = self.turn.lock().unwrap_or_else(PoisonError::into_inner);
        let threads = {
            let mut state = self.state();
            state.closing = true;
            std::mem::take(&mut state.threads)
        };
        self.work.notify_all();
        for thread in threads {
            // They catch every panic of the work, so there is nothing to hear from them.
            let _ = thread.join();
        }
        self.state().closing = false;
    }

    fn wait_and_work(&self) {
        let mut state = self.state();
        while !state.closing {
            let job = match state.job {
                Some(job) if state.open > 0 => job,
                _ => {
                    state = self.work.wait(state).unwrap_or_else(PoisonError::into_inner);
                    continue;
                }
            };
            state.open -= 1;
            state.running += 1;
            drop(state);
            // A panic must not end the thread with the count still up: the caller would wait for ever.
            let whole = catch_unwind(AssertUnwindSafe(job)).is_ok();
            state = self.state();
            state.running -= 1;
            state.failed |= !whole;
            if state.running == 0 {
                self.ended.notify_all();
            }
        }
    }
}

/// Ends a job: nobody new begins, and it waits for those who are in it.
struct Leave<'a>(&'a Crew);

impl Drop for Leave<'_> {
    fn drop(&mut self) {
        let mut state = self.0.state();
        state.open = 0;
        while state.running > 0 {
            state = self.0.ended.wait(state).unwrap_or_else(PoisonError::into_inner);
        }
        state.job = None;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::atomic::{AtomicUsize, Ordering};

    /// Ends the threads with the test, also when it fails: a thread that is left when the program ends is an error
    /// to Miri, which cannot know that it only waits.
    struct Home(&'static Crew);

    impl Drop for Home {
        fn drop(&mut self) {
            self.0.stop();
        }
    }

    #[test]
    fn every_piece_is_done_once_by_whoever_is_there() {
        static CREW: Crew = Crew::new();
        let _home = Home(&CREW);
        for round in 0..300 {
            let pieces = 1 + round % 97;
            let next = AtomicUsize::new(0);
            let done: Vec<AtomicUsize> = (0..pieces).map(|_| AtomicUsize::new(0)).collect();
            let callers = AtomicUsize::new(0);
            let whole = CREW.run(round % 6, &|| {
                callers.fetch_add(1, Ordering::Relaxed);
                loop {
                    let piece = next.fetch_add(1, Ordering::Relaxed);
                    if piece >= pieces {
                        break;
                    }
                    done[piece].fetch_add(1, Ordering::Relaxed);
                }
            });
            assert!(whole);
            assert!(done.iter().all(|times| times.load(Ordering::Relaxed) == 1));
            // This thread always, the others when they woke up in time.
            assert!((1..=1 + round % 6).contains(&callers.load(Ordering::Relaxed)));
        }
    }

    #[test]
    fn a_panic_in_a_helper_is_told_and_the_next_work_runs() {
        static CREW: Crew = Crew::new();
        let _home = Home(&CREW);
        let main = std::thread::current().id();
        let entered = AtomicUsize::new(0);
        // The work waits until a helper is in it, so that one of them panics for sure.
        let whole = CREW.run(3, &|| {
            if std::thread::current().id() != main {
                entered.fetch_add(1, Ordering::SeqCst);
                panic!("made up");
            }
            let patience = std::time::Instant::now();
            while entered.load(Ordering::SeqCst) == 0 && patience.elapsed().as_secs() < 30 {
                std::thread::yield_now();
            }
        });
        assert!(!whole);
        let sum = AtomicUsize::new(0);
        let add = || {
            sum.fetch_add(1, Ordering::SeqCst);
        };
        assert!(CREW.run(3, &add));
        assert!(sum.load(Ordering::SeqCst) >= 1);
    }

    #[test]
    fn a_panic_on_the_calling_thread_still_waits_for_the_helpers() {
        static CREW: Crew = Crew::new();
        let _home = Home(&CREW);
        let main = std::thread::current().id();
        let (inside, left) = (AtomicUsize::new(0), AtomicUsize::new(0));
        let caught = catch_unwind(AssertUnwindSafe(|| {
            CREW.run(2, &|| {
                if std::thread::current().id() == main {
                    let patience = std::time::Instant::now();
                    while inside.load(Ordering::SeqCst) == 0 && patience.elapsed().as_secs() < 30 {
                        std::thread::yield_now();
                    }
                    panic!("made up");
                }
                inside.fetch_add(1, Ordering::SeqCst);
                std::thread::sleep(std::time::Duration::from_millis(30));
                left.fetch_add(1, Ordering::SeqCst);
            })
        }));
        assert!(caught.is_err());
        // Every helper that got in was out again before `run` let the panic go on.
        assert_eq!(inside.load(Ordering::SeqCst), left.load(Ordering::SeqCst));
    }

    #[test]
    fn two_callers_at_once_take_turns() {
        static CREW: Crew = Crew::new();
        let _home = Home(&CREW);
        let total = AtomicUsize::new(0);
        std::thread::scope(|scope| {
            for _ in 0..4 {
                scope.spawn(|| {
                    for _ in 0..50 {
                        let next = AtomicUsize::new(0);
                        assert!(CREW.run(3, &|| {
                            while next.fetch_add(1, Ordering::Relaxed) < 100 {
                                total.fetch_add(1, Ordering::Relaxed);
                            }
                        }));
                    }
                });
            }
        });
        assert_eq!(total.load(Ordering::Relaxed), 4 * 50 * 100);
    }

    #[test]
    fn after_a_stop_nobody_is_left_and_the_next_work_starts_new_threads() {
        static CREW: Crew = Crew::new();
        let _home = Home(&CREW);
        CREW.stop(); // with nobody there it does no harm
        for _ in 0..3 {
            let main = std::thread::current().id();
            let helped = AtomicUsize::new(0);
            assert!(CREW.run(2, &|| {
                if std::thread::current().id() != main {
                    helped.fetch_add(1, Ordering::SeqCst);
                }
                let patience = std::time::Instant::now();
                while helped.load(Ordering::SeqCst) == 0 && patience.elapsed().as_secs() < 30 {
                    std::thread::yield_now();
                }
            }));
            assert!(helped.load(Ordering::SeqCst) >= 1);
            CREW.stop();
            assert!(CREW.state().threads.is_empty());
        }
    }
}
