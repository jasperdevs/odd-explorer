use crate::{Answer, Kind, Result, Trouble};
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::Relaxed};
use std::sync::{Mutex, PoisonError};
use std::time::{Duration, Instant};

/// Memory that both sides look at while a call runs. C# writes the first, Rust the other two.
#[repr(C)]
#[derive(Default)]
pub struct Signal {
    canceled: AtomicU32,
    done: AtomicU64,
    total: AtomicU64,
}

impl Signal {
    /// For tests. In the app this is C#'s part.
    pub fn cancel(&self) {
        self.canceled.store(1, Relaxed);
    }
}

type Take<'a> = dyn FnMut(&[u8]) -> bool + Send + 'a;

/// What a function has of the one who called it. All threads of the function can share it.
pub struct Call<'a> {
    signal: &'a Signal,
    take: Mutex<Box<Take<'a>>>,
}

impl<'a> Call<'a> {
    /// `take` gets the parts of the answer, and gives false when it wants no more. Tests can make a call this way.
    pub fn new(signal: &'a Signal, take: impl FnMut(&[u8]) -> bool + Send + 'a) -> Self {
        Self { signal, take: Mutex::new(Box::new(take)) }
    }

    /// Ask this often, best with a `?` in every loop: it stops the function when nobody waits for it any more.
    pub fn check(&self) -> Result<()> {
        if self.signal.canceled.load(Relaxed) == 0 { Ok(()) } else { Err(canceled()) }
    }

    /// How much there is to do, if that is known: files, bytes, whatever fits.
    pub fn total(&self, total: u64) {
        self.signal.total.store(total, Relaxed);
    }

    /// This much more is done. C# looks at it 10 times a second, so it costs next to nothing.
    pub fn done(&self, more: u64) {
        self.signal.done.fetch_add(more, Relaxed);
    }

    /// Gives C# a part of the answer at once. Waits until C# has taken it. For many small ones use `Parts`.
    pub fn send(&self, part: Answer) -> Result<()> {
        self.check()?;
        let mut take = self.take.lock().unwrap_or_else(PoisonError::into_inner);
        self.check()?; // It may have been canceled while others were sending.
        if take(&part.into_bytes()) { Ok(()) } else { Err(canceled()) }
    }
}

fn canceled() -> Trouble {
    Trouble::new(Kind::Canceled, String::new())
}

/// Collects small parts and sends them together: the first at once, then after 64 KB or 50 ms. It has no clock of its
/// own, so call its `check` in the loop. Otherwise a part waits until the next one is found.
pub struct Parts<'a, 'c> {
    call: &'a Call<'c>,
    waiting: Mutex<(Answer, Option<Instant>)>,
}

impl<'a, 'c> Parts<'a, 'c> {
    pub fn new(call: &'a Call<'c>) -> Self {
        Self { call, waiting: Mutex::default() }
    }

    pub fn add(&self, write: impl FnOnce(Answer) -> Answer) -> Result<()> {
        self.call.check()?;
        let ready = {
            let mut waiting = self.waiting.lock().unwrap_or_else(PoisonError::into_inner);
            let (block, sent) = &mut *waiting;
            *block = write(std::mem::take(block));
            if !late(sent) && block.len() < 64 * 1024 {
                return Ok(());
            }
            *sent = Some(Instant::now());
            std::mem::take(block)
        };
        self.call.send(ready)
    }

    /// The same as `call.check()`. It also sends what has waited for 50 ms.
    pub fn check(&self) -> Result<()> {
        self.call.check()?;
        let ready = {
            let mut waiting = self.waiting.lock().unwrap_or_else(PoisonError::into_inner);
            if waiting.0.len() == 0 || !late(&waiting.1) {
                return Ok(());
            }
            waiting.1 = Some(Instant::now());
            std::mem::take(&mut waiting.0)
        };
        self.call.send(ready)
    }

    /// Sends what is left. Without it the last parts are missing.
    pub fn end(self) -> Result<()> {
        let (rest, _) = self.waiting.into_inner().unwrap_or_else(PoisonError::into_inner);
        if rest.len() == 0 { Ok(()) } else { self.call.send(rest) }
    }
}

fn late(sent: &Option<Instant>) -> bool {
    sent.is_none_or(|sent| sent.elapsed() > Duration::from_millis(50))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::Ask;

    const EACH: i64 = if cfg!(miri) { 25 } else { 10_000 };

    #[test]
    fn small_parts_travel_together() {
        let (signal, mut trips, mut sum) = (Signal::default(), 0, 0);
        let call = Call::new(&signal, |part| {
            trips += 1;
            for _ in 0..part.len() / 8 {
                sum += Ask::new(&part[..8]).number().unwrap();
            }
            true
        });
        let parts = Parts::new(&call);
        std::thread::scope(|scope| {
            for _ in 0..4 {
                scope.spawn(|| (0..EACH).try_for_each(|_| parts.add(|to| to.number(1))).unwrap());
            }
        });
        parts.end().unwrap();
        drop(call);
        assert_eq!(sum, 4 * EACH);
        // Miri is so slow that the time runs out on nearly every one.
        assert!(cfg!(miri) || trips < 1_000, "{trips} trips");
    }

    #[test]
    #[cfg_attr(miri, ignore = "it is about time, and Miri has none")]
    fn a_part_does_not_wait_for_the_next_one() {
        let (signal, got) = (Signal::default(), AtomicU64::new(0));
        let call = Call::new(&signal, |_| got.fetch_add(1, Relaxed) < 9);
        let parts = Parts::new(&call);
        parts.add(|to| to.number(1)).unwrap();
        parts.add(|to| to.number(2)).unwrap();
        parts.check().unwrap();
        assert_eq!(got.load(Relaxed), 1);
        std::thread::sleep(Duration::from_millis(60));
        parts.check().unwrap();
        parts.check().unwrap();
        assert_eq!(got.load(Relaxed), 2);
        parts.end().unwrap();
        assert_eq!(got.load(Relaxed), 2);
    }

    #[test]
    fn canceling_stops_the_next_step() {
        let signal = Signal::default();
        let call = Call::new(&signal, |_| true);
        call.check().unwrap();
        signal.cancel();
        assert_eq!(call.check().unwrap_err().kind, Kind::Canceled);
        assert_eq!(call.send(Answer::new()).unwrap_err().kind, Kind::Canceled);
    }
}
