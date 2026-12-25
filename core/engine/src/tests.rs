//! The walk on made-up folders in the temp folder, without C#.

use crate::list::{FOLDER, LEFT_OUT, NO_ENTER, State};
use crate::rules::{Rules, Units};
use crate::scan;
use std::collections::HashMap;
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Mutex;

fn units(path: &Path) -> Units {
    path.to_str().unwrap().encode_utf16().collect()
}

fn text(units: &[u16]) -> String {
    String::from_utf16_lossy(units)
}

/// A folder with 40 folders of 25 files, 3 deep, that goes away again.
struct Tree(PathBuf);

impl Tree {
    fn new(name: &str) -> Self {
        let root = std::env::temp_dir().join(format!("odd-engine-{name}-{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        for i in 0..40 {
            let folder = root.join(format!("a{}/b{}/c{i}", i % 3, i % 7));
            fs::create_dir_all(&folder).unwrap();
            (0..25).for_each(|j| fs::write(folder.join(format!("{j}.txt")), vec![b'x'; j]).unwrap());
        }
        Self(root)
    }
}

impl Drop for Tree {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

/// Everything the walk tells: folder, then (name, flags, size, time) of what is in it.
type Seen = Vec<(String, State, i64, Vec<(String, u16, i64, i64)>)>;

fn walk(roots: &[&Path], rules: &Rules, threads: usize) -> Seen {
    let seen = Mutex::new(Vec::new());
    scan::walk(roots.iter().map(|root| units(root)).collect(), rules, threads, |path, state, listing| {
        let inside = listing.items.iter().filter(|item| item.flags & LEFT_OUT == 0);
        let inside = inside
            .map(|item| (text(&item.units(&listing.names).collect::<Vec<_>>()), item.flags, item.size, item.changed));
        seen.lock().unwrap().push((text(path), state, listing.changed, inside.collect()));
        Ok::<_, ()>(())
    })
    .unwrap();
    seen.into_inner().unwrap()
}

#[test]
fn finds_everything_once_and_a_folder_before_what_is_in_it() {
    let tree = Tree::new("all");
    for threads in [1, 8] {
        let seen = walk(&[&tree.0], &Rules::default(), threads);
        let mut place = HashMap::new();
        for (at, (folder, state, changed, _)) in seen.iter().enumerate() {
            assert_eq!(*state, State::Read);
            // After the year 2020, in ticks.
            assert!(*changed > 637_134_336_000_000_000, "{folder} {changed}");
            assert!(place.insert(folder.clone(), at).is_none(), "{folder} came twice");
        }
        let mut files = Vec::new();
        for (folder, _, _, inside) in &seen {
            for (name, flags, size, changed) in inside {
                let path = Path::new(folder).join(name);
                if flags & FOLDER != 0 {
                    assert!(place[path.to_str().unwrap()] > place[folder], "{name} came before {folder}");
                    assert_eq!(*size, 0);
                } else {
                    assert!(*changed > 637_134_336_000_000_000);
                    files.push((path, *size));
                }
            }
        }
        // 1 root, 3 of a, 21 of b, 40 of c.
        assert_eq!(seen.len(), 65);
        assert_eq!(files.iter().map(|file| file.1).sum::<i64>(), 40 * (0..25).sum::<i64>());
        files.sort();
        files.dedup();
        assert_eq!(files.len(), 1000);
    }
}

#[test]
fn the_rules_keep_folders_closed() {
    let tree = Tree::new("rules");
    let inside = |rest: &str| units(&tree.0.join(rest.replace('/', std::path::MAIN_SEPARATOR_STR)));
    let excluded: Vec<Units> = vec!["b3".encode_utf16().collect(), "c1?".encode_utf16().collect(), inside("a1/b1")];
    // Capitals only count where the system minds them.
    let rules = Rules::new(false, &excluded, vec![inside("a2/b2")], &[inside("a0/b0")]);
    let seen = walk(&[&tree.0], &rules, 4);
    let entered = |rest: &str| seen.iter().any(|(folder, ..)| *folder == text(&inside(rest)));
    let flags = |folder: &str, name: &str| {
        let (.., items) = seen.iter().find(|(path, ..)| *path == text(&inside(folder))).unwrap();
        items.iter().find(|item| item.0 == name).map(|item| item.1)
    };
    // By name, by pattern, by path, as a mount: listed, but closed.
    for (folder, name) in [("a0", "b3"), ("a1/b6", "c13"), ("a1", "b1"), ("a2", "b2")] {
        assert_eq!(flags(folder, name), Some(FOLDER | NO_ENTER), "{folder}/{name}");
        assert!(!entered(&format!("{folder}/{name}")), "{folder}/{name}");
    }
    // A root of its own: not even listed.
    assert_eq!(flags("a0", "b0"), None);
    assert!(!entered("a0/b0"));
    // The others are open.
    assert_eq!(flags("a2", "b5"), Some(FOLDER));
    assert!(entered("a2/b5/c5"));
    assert!(entered("a1/b4/c4"));
}

#[test]
fn a_folder_that_is_missing_is_reported_gone() {
    let missing = std::env::temp_dir().join(format!("odd-engine-not-here-{}", std::process::id()));
    let seen = walk(&[&missing], &Rules::default(), 2);
    assert_eq!(seen.len(), 1);
    assert_eq!(seen[0].1, State::Gone);
    assert!(walk(&[], &Rules::default(), 2).is_empty());
    // A file where a folder should be is gone as a folder too.
    let tree = Tree::new("file");
    let seen = walk(&[&tree.0.join("a0/b0/c0/1.txt")], &Rules::default(), 1);
    assert_eq!((seen.len(), seen[0].1), (1, State::Gone));
}

#[test]
fn an_error_ends_it() {
    let tree = Tree::new("error");
    let result = scan::walk(vec![units(&tree.0)], &Rules::default(), 4, |_, _, _| Err("enough"));
    assert_eq!(result, Err("enough"));
}

#[test]
#[should_panic(expected = "on purpose")]
fn a_panic_ends_it_too() {
    let tree = Tree::new("panic");
    let _ = scan::walk(vec![units(&tree.0)], &Rules::default(), 4, |path, _, _| {
        if text(path).ends_with("c5") {
            panic!("on purpose")
        }
        Ok::<_, ()>(())
    });
}

#[cfg(windows)]
#[test]
fn a_dot_or_a_blank_at_the_end_belongs_to_the_name() {
    let tree = Tree::new("dot");
    let raw = |name: &str| PathBuf::from(format!(r"\\?\{}\{name}", tree.0.display()));
    for (folder, file) in [("foo", "right"), ("foo.", "dot"), ("foo ", "blank")] {
        fs::create_dir(raw(folder)).unwrap();
        fs::write(raw(folder).join(file), "").unwrap();
    }
    let seen = walk(&[&tree.0], &Rules::default(), 2);
    for (folder, file) in [("foo", "right"), ("foo.", "dot"), ("foo ", "blank")] {
        let path = format!(r"{}\{folder}", tree.0.display());
        let (.., inside) =
            seen.iter().find(|(seen, ..)| *seen == path).unwrap_or_else(|| panic!("{folder} was not entered"));
        assert_eq!(inside.iter().map(|item| item.0.as_str()).collect::<Vec<_>>(), [file]);
    }
    ["foo", "foo.", "foo "].iter().for_each(|name| fs::remove_dir_all(raw(name)).unwrap());
}

#[cfg(unix)]
#[test]
fn links_are_listed_but_not_followed() {
    let tree = Tree::new("link");
    std::os::unix::fs::symlink(&tree.0, tree.0.join("round")).unwrap();
    std::os::unix::fs::symlink(tree.0.join("a0/b0/c0/1.txt"), tree.0.join("to a file")).unwrap();
    std::os::unix::fs::symlink(tree.0.join("nowhere"), tree.0.join("dead")).unwrap();
    fs::write(tree.0.join(".hidden"), "").unwrap();
    let seen = walk(&[&tree.0], &Rules::default(), 4);
    assert_eq!(seen.len(), 65);
    let root = &seen.iter().find(|(folder, ..)| Path::new(folder) == tree.0).unwrap().3;
    let flags = |name: &str| root.iter().find(|item| item.0 == name).unwrap().1;
    use crate::list::LINK;
    assert_eq!(flags("round"), FOLDER | LINK | NO_ENTER);
    assert_eq!(flags("to a file"), LINK);
    assert_eq!(flags("dead"), LINK);
    assert_eq!(flags(".hidden"), crate::list::HIDDEN);
}
