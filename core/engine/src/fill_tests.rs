//! The scan into the index on made-up folders in the temp folder, without C#.

use crate::fill::{self, Counts, Mode, Seed};
use crate::index::{FOLDER, Index, JUST_CHANGED, LISTED, NO_ENTER, OFFLINE};
use crate::rules::{Rules, Units};
use std::collections::BTreeMap;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::RwLock;
use std::sync::atomic::Ordering;

fn units(path: &Path) -> Units {
    path.to_str().unwrap().encode_utf16().collect()
}

/// A folder in the temp folder that goes away again.
struct Tree(PathBuf);

impl Tree {
    /// 12 folders of 20 files, 3 deep: a0 to a2, in each four of b0 to b4, in each of those one of c0 to c11.
    fn new(name: &str) -> Self {
        let root = std::env::temp_dir().join(format!("odd-engine-fill-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        for i in 0..12 {
            let folder = root.join(format!("a{}/b{}/c{i}", i % 3, i % 5));
            fs::create_dir_all(&folder).unwrap();
            (0..20).for_each(|j| fs::write(folder.join(format!("File {j}.txt")), vec![b'x'; j]).unwrap());
        }
        Self(root)
    }
}

impl Drop for Tree {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn scan(index: &RwLock<Index>, root: &Path, mode: Mode, threads: usize, rules: &Rules) -> Counts {
    let id = index.write().unwrap().add_root(&units(root));
    let counts = Counts::default();
    let seeds = vec![Seed { id, path: units(root), list: mode != Mode::CatchUp }];
    fill::scan(index, seeds, mode, threads, rules, &counts, |_| Ok::<_, ()>(())).unwrap();
    counts
}

/// Every living entry by its path below the root, with size and flags. Folders also say whether they were listed.
/// Which of them had just changed is left out: that is a matter of how fast the test is.
fn all(index: &RwLock<Index>, root: &Path) -> BTreeMap<String, (i64, u16)> {
    let index = index.read().unwrap();
    let mut found = BTreeMap::new();
    for id in 0..index.count() as i32 {
        if !index.is_valid(id) || index.parent(id) < 0 {
            continue;
        }
        let mut path = Vec::new();
        index.path(id, &mut path);
        let path = String::from_utf16_lossy(&path);
        let below = path.strip_prefix(root.to_str().unwrap()).expect("everything lies below the root");
        let below = below.trim_start_matches(std::path::MAIN_SEPARATOR).replace(std::path::MAIN_SEPARATOR, "/");
        assert!(
            found.insert(below, (index.size(id), index.flags(id) & !JUST_CHANGED)).is_none(),
            "{path} is there twice"
        );
    }
    found
}

#[test]
fn a_whole_tree_comes_into_the_index_with_one_thread_and_with_many() {
    let tree = Tree::new("whole");
    let mut before = None;
    for threads in [1, 8] {
        let index = RwLock::new(Index::new(cfg!(target_os = "linux")));
        let counts = scan(&index, &tree.0, Mode::Full, threads, &Rules::default());
        let found = all(&index, &tree.0);
        // 3 + 12 + 12 folders and 240 files.
        assert_eq!(found.values().filter(|(_, flags)| flags & FOLDER != 0).count(), 27);
        let folders = found.values().filter(|(_, flags)| flags & FOLDER != 0).count();
        assert_eq!((found.len() - folders, counts.entries.load(Ordering::Relaxed) as usize), (240, found.len()));
        assert!(found.values().all(|(_, flags)| flags & FOLDER == 0 || flags & LISTED != 0));
        assert_eq!(found["a1/b1/c1/File 7.txt"], (7, 0));
        assert_eq!(found["a0/b0/c0"], (20, FOLDER | LISTED));
        {
            let index = index.read().unwrap();
            assert_eq!((index.live(), index.folders()), (found.len() + 1, folders + 1));
            let file = index.find_path(&units(&tree.0.join("a2").join("b2").join("c2").join("file 19.TXT")));
            assert_eq!(file.is_some(), !index.case_sensitive);
        }
        if let Some(before) = &before {
            assert_eq!(before, &found);
        }
        before = Some(found);
    }
}

#[test]
fn a_second_scan_finds_what_came_went_and_changed() {
    let tree = Tree::new("again");
    for mode in [Mode::Full, Mode::CatchUp] {
        let _ = fs::remove_dir_all(tree.0.join("new"));
        let index = RwLock::new(Index::new(cfg!(target_os = "linux")));
        scan(&index, &tree.0, Mode::Full, 4, &Rules::default());
        let before = all(&index, &tree.0);

        let kept = tree.0.join("a0/b0/c0");
        fs::remove_file(kept.join("File 3.txt")).unwrap();
        fs::write(kept.join("File 4.txt"), b"now much longer than before").unwrap();
        fs::write(kept.join("fresh.txt"), b"1").unwrap();
        fs::remove_dir_all(tree.0.join("a1/b1")).unwrap();
        fs::create_dir_all(tree.0.join("new/deeper")).unwrap();
        fs::write(tree.0.join("new/deeper/inside.txt"), b"22").unwrap();
        // A file where a folder was, and a folder where a file was.
        fs::remove_dir_all(tree.0.join("a2/b2/c2")).unwrap();
        fs::write(tree.0.join("a2/b2/c2"), b"333").unwrap();
        fs::remove_file(tree.0.join("a2/b0/c5/File 0.txt")).unwrap();
        fs::create_dir(tree.0.join("a2/b0/c5/File 0.txt")).unwrap();

        scan(&index, &tree.0, mode, 4, &Rules::default());
        let after = all(&index, &tree.0);
        let fresh = RwLock::new(Index::new(cfg!(target_os = "linux")));
        scan(&fresh, &tree.0, Mode::Full, 1, &Rules::default());
        assert_eq!(after, all(&fresh, &tree.0), "{mode:?}: the index is not what a new one would be");
        assert!(before.contains_key("a0/b0/c0/File 3.txt") && !after.contains_key("a0/b0/c0/File 3.txt"));
        assert_eq!(
            (after["a0/b0/c0/File 4.txt"].0, after["new/deeper/inside.txt"].0, after["a2/b2/c2"]),
            (27, 2, (3, 0))
        );
        assert!(!after.keys().any(|path| path.starts_with("a1/b1") || path.starts_with("a2/b2/c2/")));
        assert_eq!(after["a2/b0/c5/File 0.txt"].1 & FOLDER, FOLDER);

        // Put back for the next round.
        fs::remove_file(tree.0.join("a2/b2/c2")).unwrap();
        fs::remove_dir(tree.0.join("a2/b0/c5/File 0.txt")).unwrap();
        for folder in ["a1/b1/c1", "a2/b2/c2"] {
            fs::create_dir_all(tree.0.join(folder)).unwrap();
            (0..20).for_each(|j| fs::write(tree.0.join(folder).join(format!("File {j}.txt")), vec![b'x'; j]).unwrap());
        }
        fs::write(kept.join("File 3.txt"), b"xxx").unwrap();
        fs::write(kept.join("File 4.txt"), b"xxxx").unwrap();
        fs::write(tree.0.join("a2/b0/c5/File 0.txt"), b"").unwrap();
        fs::remove_file(kept.join("fresh.txt")).unwrap();
    }
}

#[test]
fn a_shallow_scan_lists_one_folder_and_only_goes_into_new_ones() {
    let tree = Tree::new("shallow");
    let index = RwLock::new(Index::new(cfg!(target_os = "linux")));
    scan(&index, &tree.0, Mode::Full, 2, &Rules::default());
    // One change the shallow scan has to see, and one deeper that is not its business.
    fs::write(tree.0.join("top.txt"), b"1").unwrap();
    fs::create_dir_all(tree.0.join("fresh/deeper")).unwrap();
    fs::write(tree.0.join("fresh/deeper/in.txt"), b"1").unwrap();
    fs::write(tree.0.join("a0/b0/c0/unseen.txt"), b"1").unwrap();
    let counts = scan(&index, &tree.0, Mode::Shallow, 2, &Rules::default());
    let found = all(&index, &tree.0);
    assert!(found.contains_key("top.txt") && found.contains_key("fresh/deeper/in.txt"));
    assert!(!found.contains_key("a0/b0/c0/unseen.txt") && found.contains_key("a0/b0/c0/File 1.txt"));
    // The root (3 + 2 entries), the new folder and the one in it.
    assert_eq!(counts.entries.load(Ordering::Relaxed), 5 + 1 + 1);
}

#[test]
fn folders_that_are_kept_out_are_entries_that_nobody_enters() {
    let tree = Tree::new("rules");
    let own = tree.0.join("a2").join("b2");
    let text = |text: &str| text.encode_utf16().collect::<Units>();
    let rules = Rules::new(false, &[text("b1"), text("c1?")], Vec::new(), &[units(&own)]);
    let index = RwLock::new(Index::new(true));
    scan(&index, &tree.0, Mode::Full, 4, &rules);
    let found = all(&index, &tree.0);
    assert_eq!(found["a1/b1"], (0, FOLDER | NO_ENTER));
    assert_eq!(found["a1/b0/c10"], (0, FOLDER | NO_ENTER));
    assert!(!found.keys().any(|path| path.starts_with("a1/b1/") || path.starts_with("a2/b2")));
    // A root of its own is no entry of the folder it lies in: of the four in a2 three are left.
    assert_eq!(found["a2"].0, 3);

    // Kept out from now on: what was below it leaves. Let in again: it comes back.
    let index = RwLock::new(Index::new(true));
    scan(&index, &tree.0, Mode::Full, 4, &Rules::default());
    assert!(all(&index, &tree.0).contains_key("a1/b1/c1/File 1.txt"));
    scan(&index, &tree.0, Mode::Full, 4, &rules);
    assert_eq!(all(&index, &tree.0), found);
    scan(&index, &tree.0, Mode::Full, 4, &Rules::default());
    let back = all(&index, &tree.0);
    assert_eq!((back["a1/b1"], back["a1/b1/c1/File 1.txt"]), ((1, FOLDER | LISTED), (1, 0)));
}

#[test]
fn a_root_that_is_gone_stays_and_a_folder_that_is_gone_leaves() {
    let tree = Tree::new("gone");
    let index = RwLock::new(Index::new(true));
    scan(&index, &tree.0, Mode::Full, 2, &Rules::default());
    let live = index.read().unwrap().live();
    let inner = index.read().unwrap().find_path(&units(&tree.0.join("a0"))).expect("it was read");
    // Nothing where the index does not have the folder: it was moved since, and is not gone.
    let seeds = |path: &str| vec![Seed { id: inner, path: units(&tree.0.join(path)), list: true }];
    let look =
        |seeds| fill::scan(&index, seeds, Mode::Full, 1, &Rules::default(), &Counts::default(), |_| Ok::<_, ()>(()));
    look(seeds("not there")).unwrap();
    assert_eq!(index.read().unwrap().live(), live);
    fs::remove_dir_all(tree.0.join("a0")).unwrap();
    look(seeds("a0")).unwrap();
    assert!(!index.read().unwrap().is_valid(inner) && index.read().unwrap().live() < live);

    let live = index.read().unwrap().live();
    let seeds = vec![Seed { id: 0, path: units(&tree.0.join("not there")), list: true }];
    fill::scan(&index, seeds, Mode::Full, 1, &Rules::default(), &Counts::default(), |_| Ok::<_, ()>(())).unwrap();
    let index = index.read().unwrap();
    assert_eq!((index.live(), index.flags(0) & OFFLINE), (live, OFFLINE));
}

#[test]
fn folders_of_a_root_that_went_away_stay() {
    // The scan that is already below a root when the root goes (a stick pulled out; here: moved away): every
    // folder it comes to "is not there". Nothing of it may leave the index.
    let tree = Tree::new("away");
    let index = RwLock::new(Index::new(true));
    scan(&index, &tree.0, Mode::Full, 2, &Rules::default());
    let before = all(&index, &tree.0);
    let seeds = || {
        let index = index.read().unwrap();
        let seed = |below: &str, list: bool| {
            let path = units(&tree.0.join(below));
            Seed { id: index.find_path(&path).expect("it was read"), path, list }
        };
        vec![seed("a0", true), seed("a1/b1", true), seed("a2/b2/c2", false)]
    };
    let elsewhere = tree.0.with_extension("moved away");
    fs::rename(&tree.0, &elsewhere).unwrap();
    let counts = Counts::default();
    for mode in [Mode::Full, Mode::CatchUp, Mode::Shallow] {
        fill::scan(&index, seeds(), mode, 2, &Rules::default(), &counts, |_| Ok::<_, ()>(())).unwrap();
    }
    fs::rename(&elsewhere, &tree.0).unwrap();
    assert_eq!(all(&index, &tree.0), before);
    assert_eq!(counts.unreadable.load(Ordering::Relaxed), 9);

    // Back, and one folder really went, another is a file now: those leave, with what was in them.
    fs::remove_dir_all(tree.0.join("a1/b1")).unwrap();
    fs::remove_dir_all(tree.0.join("a2/b2/c2")).unwrap();
    fs::write(tree.0.join("a2/b2/c2"), b"a file now").unwrap();
    fill::scan(&index, seeds(), Mode::Full, 2, &Rules::default(), &Counts::default(), |_| Ok::<_, ()>(())).unwrap();
    let after = all(&index, &tree.0);
    assert!(!after.keys().any(|path| path.starts_with("a1/b1") || path.starts_with("a2/b2/c2")));
    // Two folders with 20 files each, and the one folder between them. The new file is for a scan of its folder to find.
    assert_eq!(after.len(), before.len() - 3 - 40);
    assert!(after.contains_key("a0/b0/c0/File 1.txt"));
}

#[test]
fn an_error_ends_the_scan_and_keeps_what_is_in() {
    let tree = Tree::new("stop");
    let index = RwLock::new(Index::new(true));
    let id = index.write().unwrap().add_root(&units(&tree.0));
    let seeds = vec![Seed { id, path: units(&tree.0), list: true }];
    let asked = std::sync::atomic::AtomicUsize::new(0);
    let stopped = fill::scan(&index, seeds, Mode::Full, 4, &Rules::default(), &Counts::default(), |_| {
        if asked.fetch_add(1, Ordering::Relaxed) < 5 { Ok(()) } else { Err("enough") }
    });
    assert_eq!(stopped, Err("enough"));
    let live = index.read().unwrap().live();
    assert!(live > 1 && live < 267, "{live}");
}

/// On Linux a name is any bytes. Two names that only differ in a byte that is no text are two files, and what is in
/// a folder with such a name is found.
#[cfg(target_os = "linux")]
#[test]
fn names_that_are_no_text_stay_whole_and_their_folders_are_read() {
    use std::ffi::OsStr;
    use std::os::unix::ffi::OsStrExt;
    let tree = Tree::new("bytes");
    let at = |name: &[u8]| tree.0.join(OsStr::from_bytes(name));
    fs::create_dir_all(at(b"f\xFCr \xE2\x82/deep")).unwrap();
    for file in [&b"one \xFF.txt"[..], b"one \xFE.txt", "one \u{1F44D}.txt".as_bytes(), b"f\xFCr \xE2\x82/deep/\xFF"] {
        fs::write(at(file), "123").unwrap();
    }
    let index = RwLock::new(Index::new(true));
    for mode in [Mode::Full, Mode::CatchUp, Mode::Full] {
        let counts = scan(&index, &tree.0, mode, 2, &Rules::default());
        assert_eq!(counts.unreadable.load(Ordering::Relaxed), 0);
        let index = index.read().unwrap();
        assert_eq!(index.live(), 1 + 27 + 240 + 6);
        let mut path = units(&tree.0);
        path.extend("/one ".encode_utf16().chain([0xDCFF]).chain(".txt".encode_utf16()));
        let one = index.find_path(&path).expect("the file with the byte 255");
        assert_eq!(index.size(one), 3);
        assert_eq!(crate::list::look(&path).map(|(flags, size, _)| (flags, size)), Ok((0, 3)));
        let mut path = units(&tree.0);
        path.extend([u16::from(b'/'), u16::from(b'f'), 0xDCFC, u16::from(b'r'), u16::from(b' '), 0xDCE2, 0xDC82]);
        path.extend("/deep/".encode_utf16().chain([0xDCFF]));
        assert!(index.find_path(&path).is_some());
        *path.last_mut().unwrap() = 0xDCFE;
        assert_eq!(crate::list::look(&path), Err(true));
    }
}
