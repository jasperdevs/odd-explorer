//! OddExplorer's engine. A function reads its question in the order in which C# wrote it, and gives an answer.
//! The C# side of every function here is in src/OddExplorer.Engine/CoreIndex.cs. The functions for an index that
//! is kept here are in kept.rs and asked.rs.
#![forbid(unsafe_code)]

mod asked;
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

use asked::{
    disk_look, disk_names, index_apply, index_biggest_files, index_biggest_folders, index_extensions, index_find,
    index_inside, index_look, index_paths, index_read, index_readable, index_refresh, index_roots, index_same_size,
};
use kept::{
    index_change, index_close, index_facts, index_load, index_new, index_rows, index_save, index_scan, index_search,
    index_show, index_usage,
};
use odd_border::{Answer, Ask, Call, Result, engine};
use rules::Units;

engine! {
    fold, index_new, index_close, index_facts, index_change, index_rows, index_scan, index_save,
    index_load, index_usage, index_search, index_show, index_roots, index_find, index_paths, index_refresh,
    index_look, index_apply, index_biggest_files, index_biggest_folders, index_inside, index_same_size,
    index_extensions, index_readable, index_read, disk_look, disk_names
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

#[cfg(test)]
mod fill_tests;
#[cfg(test)]
mod tests;
