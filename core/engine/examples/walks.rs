//! Measures our walk beside the shared one of odd-suite (core/walk), on made-up files, in turns:
//!
//!   cargo run --release -p odd-engine --example walks -- <temp folder>/oddexplorer-speedtree
//!
//! Only reads a folder directly in the temp folder whose name starts with "oddexplorer-", like the C# measuring
//! program that makes it (`OddExplorer.Bench speed tree`). Both walks get the size and time of every file and do
//! nothing with them but count, so the time is the reading alone.

use odd_engine::list::State;
use odd_engine::rules::Rules;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering::Relaxed};
use std::time::Instant;

fn main() {
    let Some(folder) = std::env::args().nth(1).map(PathBuf::from) else {
        eprintln!("walks <a folder directly in the temp folder, named oddexplorer-...>");
        std::process::exit(2);
    };
    let temp = std::env::temp_dir();
    let named_right = folder.file_name().is_some_and(|name| name.to_string_lossy().starts_with("oddexplorer-"));
    if !named_right || folder.parent().map(same) != Some(same(&temp)) {
        eprintln!("Only a folder directly in {} whose name starts with oddexplorer- is read.", temp.display());
        std::process::exit(2);
    }
    println!("| walk | threads | entries | middle of 5 | fastest | slowest |");
    println!("|---|---:|---:|---:|---:|---:|");
    for threads in [1, 8] {
        let (mut ours, mut shared) = (Vec::new(), Vec::new());
        let (mut ours_found, mut shared_found) = (0, 0);
        // The first round only warms the disk's cache for both.
        for round in 0..6 {
            let start = Instant::now();
            shared_found = walk_shared(&folder, threads);
            let between = Instant::now();
            ours_found = walk_ours(&folder, threads);
            if round > 0 {
                shared.push((between - start).as_secs_f64());
                ours.push(between.elapsed().as_secs_f64());
            }
        }
        row("the engine's (one open for each folder)", threads, ours_found, &mut ours);
        row("the shared one of odd-suite", threads, shared_found, &mut shared);
    }
}

fn same(path: &Path) -> String {
    // GitHub's Windows gives the temp folder with a short name of old times: RUNNER~1.
    let path = path.canonicalize().unwrap_or_else(|_| path.to_path_buf());
    let text = path.to_string_lossy().trim_end_matches(['/', '\\']).to_string();
    if cfg!(windows) { text.to_lowercase() } else { text }
}

fn row(name: &str, threads: usize, entries: u64, seconds: &mut [f64]) {
    seconds.sort_by(f64::total_cmp);
    println!(
        "| {name} | {threads} | {entries} | {:.3} s | {:.3} s | {:.3} s |",
        seconds[seconds.len() / 2],
        seconds[0],
        seconds[seconds.len() - 1]
    );
}

fn walk_ours(folder: &Path, threads: usize) -> u64 {
    let found = AtomicU64::new(0);
    let root = folder.to_string_lossy().encode_utf16().collect();
    odd_engine::scan::walk(vec![root], &Rules::default(), threads, |_, state, listing| {
        assert_eq!(state, State::Read);
        found.fetch_add(listing.items.len() as u64, Relaxed);
        Ok::<_, ()>(())
    })
    .expect("no error is given");
    found.into_inner()
}

fn walk_shared(folder: &Path, threads: usize) -> u64 {
    let found = AtomicU64::new(0);
    let options = odd_walk::Options { threads, ..odd_walk::Options::default() };
    odd_walk::walk(vec![folder.to_path_buf()], &options, |folder| {
        assert!(folder.trouble.is_none());
        found.fetch_add(folder.entries.len() as u64, Relaxed);
        Ok::<_, ()>(())
    })
    .expect("no error is given");
    found.into_inner()
}
