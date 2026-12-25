//! How long the index takes by itself, without C# and the way to it: filling, finding names, the file.
//!
//!     cargo run --release -p odd-engine --example index -- <file with entries> [rounds]
//!
//! The file comes from the bench in C#, which measures its own index on the same entries:
//! `OddExplorer.Bench speed index <count> [rounds] <temp folder>/oddexplorer-entries/entries.bin`.
//! Made-up names only. Prints the middle of the rounds, with the lowest and the highest.

use odd_engine::index::{FOLDER, Index, Ready};
use odd_engine::store;
use std::time::Instant;

struct Entry {
    parent: i32,
    size: i64,
    changed: i64,
    flags: u16,
    name: Vec<u16>,
}

struct Reader<'a>(&'a [u8]);

impl Reader<'_> {
    fn take<const N: usize>(&mut self) -> [u8; N] {
        let (now, rest) = self.0.split_at(N);
        self.0 = rest;
        now.try_into().expect("as many bytes as asked for")
    }
    fn name(&mut self) -> Vec<u16> {
        let length = u16::from_le_bytes(self.take());
        (0..length).map(|_| u16::from_le_bytes(self.take())).collect()
    }
}

fn row(name: &str, mut values: Vec<f64>, unit: &str) {
    values.sort_by(f64::total_cmp);
    let middle = values[values.len() / 2];
    println!(
        "| {name} | {middle:.3}  ({:.3} to {:.3}, {} runs) | {unit} |",
        values[0],
        values[values.len() - 1],
        values.len()
    );
}

fn main() {
    let mut arguments = std::env::args().skip(1);
    let file = arguments.next().expect("the file with the entries");
    let rounds: usize = arguments.next().and_then(|rounds| rounds.parse().ok()).unwrap_or(5);
    let bytes = std::fs::read(&file).expect("the file can be read");
    let mut reader = Reader(&bytes);
    let count = u32::from_le_bytes(reader.take()) as usize;
    let root = reader.name();
    let entries: Vec<Entry> = (0..count)
        .map(|_| Entry {
            parent: i32::from_le_bytes(reader.take()),
            size: i64::from_le_bytes(reader.take()),
            changed: i64::from_le_bytes(reader.take()),
            flags: u16::from_le_bytes(reader.take()),
            name: reader.name(),
        })
        .collect();
    let case_sensitive = cfg!(target_os = "linux");

    let fill = || {
        let mut index = Index::new(case_sensitive);
        index.reserve(count + count / 10, 0, 0);
        index.add_root(&root);
        let mut ready = Ready::default();
        for entry in &entries {
            index.add_name(entry.parent, ready.name(&entry.name), entry.size, entry.changed, entry.flags);
        }
        index.trim();
        index
    };
    let mut index = fill();
    let mut times = Vec::new();
    for _ in 0..rounds {
        drop(index);
        let start = Instant::now();
        index = fill();
        times.push(start.elapsed().as_secs_f64());
    }
    println!("| what | value | unit |\n|---|---|---|");
    println!("| entries | {} | |", index.live());
    row("filling the index", times, "s");
    println!("| memory of the index per entry | {:.1} | bytes |", index.memory() as f64 / index.live() as f64);

    let mut times = Vec::new();
    for _ in 0..rounds {
        let start = Instant::now();
        let mut ready = Ready::default();
        let asked = entries.iter().step_by(10);
        let found =
            asked.clone().filter(|entry| index.find_name(entry.parent, ready.name(&entry.name)).is_some()).count();
        times.push(start.elapsed().as_secs_f64() * 1e9 / found as f64);
        assert_eq!(found, asked.count());
    }
    row("finding a name in its folder", times, "ns");

    let folder = std::env::temp_dir().join(format!("oddexplorer-bench-rust-{}", std::process::id()));
    std::fs::create_dir_all(&folder).expect("the temp folder takes a folder");
    let path = folder.join("index.odx");
    let (mut copies, mut sums, mut writes, mut reads) = (Vec::new(), Vec::new(), Vec::new(), Vec::new());
    let mut length = 0;
    for _ in 0..rounds {
        let start = Instant::now();
        let image = store::Image::of(&index, b"", 0);
        copies.push(start.elapsed().as_secs_f64() * 1000.0);
        let start = Instant::now();
        let bytes = image.sums();
        sums.push(start.elapsed().as_secs_f64() * 1000.0);
        let start = Instant::now();
        store::write(&path, &bytes).expect("the file can be written");
        writes.push(start.elapsed().as_secs_f64() * 1000.0);
        length = bytes.len();
        let start = Instant::now();
        let back = std::fs::read(&path).expect("the file can be read");
        let (loaded, _) = store::read(&back).expect("the file is good");
        reads.push(start.elapsed().as_secs_f64() * 1000.0);
        assert_eq!(loaded.live(), index.live());
    }
    let _ = std::fs::remove_dir_all(&folder);
    row("saving: copying the index, while it is held", copies, "ms");
    row("saving: the sums", sums, "ms");
    row("saving: writing the file and waiting for the disk", writes, "ms");
    println!("| index file per entry | {:.1} | bytes |", length as f64 / index.live() as f64);
    row("loading the index file (in the system's cache, sums checked)", reads, "ms");

    let start = Instant::now();
    for (at, entry) in entries.iter().enumerate().step_by(10) {
        if entry.flags & FOLDER == 0 {
            index.remove(at as i32 + 1);
        }
    }
    println!("| removing every tenth file | {:.0} | ms |", start.elapsed().as_secs_f64() * 1000.0);
    let start = Instant::now();
    index.compact();
    println!("| pressing out the removed ones | {:.0} | ms |", start.elapsed().as_secs_f64() * 1000.0);
}
