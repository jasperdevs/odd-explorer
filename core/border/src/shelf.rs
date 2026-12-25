use crate::{Kind, Result, Trouble};
use std::collections::BTreeMap;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

/// Things that stay in Rust between two calls, like an index or an open archive. C# only has their number.
///
/// `static OPEN: Shelf<Index> = Shelf::new();` On the C# side a `Kept` gives the number back.
pub struct Shelf<T>(Mutex<(i64, BTreeMap<i64, Arc<T>>)>);

impl<T> Shelf<T> {
    #[expect(clippy::new_without_default, reason = "it is made for a static, and there Default can't be used")]
    pub const fn new() -> Self {
        Self(Mutex::new((0, BTreeMap::new())))
    }
    fn open(&self) -> MutexGuard<'_, (i64, BTreeMap<i64, Arc<T>>)> {
        self.0.lock().unwrap_or_else(PoisonError::into_inner)
    }
    pub fn put(&self, thing: T) -> i64 {
        let mut shelf = self.open();
        shelf.0 += 1;
        let number = shelf.0;
        shelf.1.insert(number, Arc::new(thing));
        number
    }
    /// It stays usable until you drop it, also when C# gives the number back in between.
    pub fn get(&self, number: i64) -> Result<Arc<T>> {
        let found = self.open().1.get(&number).cloned();
        found.ok_or_else(|| Trouble::new(Kind::Damaged, format!("number {number} is not on the shelf")))
    }
    pub fn remove(&self, number: i64) {
        let removed = self.open().1.remove(&number);
        drop(removed); // here, with the shelf open again for others: it can take a while
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_thing_outlives_its_number() {
        static SHELF: Shelf<String> = Shelf::new();
        let number = SHELF.put("index".into());
        let thing = SHELF.get(number).unwrap();
        SHELF.remove(number);
        SHELF.remove(number);
        assert_eq!(*thing, "index");
        assert!(SHELF.get(number).is_err());
        assert_ne!(SHELF.put("other".into()), number);
    }
}
