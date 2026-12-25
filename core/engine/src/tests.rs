//! The walk on made-up folders in the temp folder, without C#.

use crate::list::{FOLDER, LEFT_OUT, NO_ENTER, State};
use crate::rules::{Rules, Units};
use crate::scan;
use odd_border::{Answer, Ask, Call, Kind, Signal};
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

/// Does what C# does: asks a function and reads its parts and its answer.
fn ask(
    function: fn(&mut Ask, &Call) -> odd_border::Result<Answer>,
    question: Answer,
    signal: &Signal,
) -> (Vec<Vec<u8>>, odd_border::Result<Vec<u8>>) {
    let parts = Mutex::new(Vec::new());
    let question = question.into_bytes();
    let answer = {
        let call = Call::new(signal, |part| {
            parts.lock().unwrap().push(part.to_vec());
            true
        });
        function(&mut Ask::new(&question), &call)
    };
    (parts.into_inner().unwrap(), answer.map(Answer::into_bytes))
}

fn wide(text: &str) -> Vec<u8> {
    text.encode_utf16().flat_map(u16::to_le_bytes).collect()
}

fn question(root: &Path) -> Answer {
    let none: [&str; 0] = [];
    let mut to = Answer::new().count(1).bytes(&wide(root.to_str().unwrap())).number(4).yes(false);
    for _ in 0..3 {
        to = to.list(none.iter(), |to, text| to.bytes(&wide(text)));
    }
    to
}

#[test]
fn the_app_gets_every_folder_as_a_part() {
    let tree = Tree::new("parts");
    let (parts, answer) = ask(crate::walk, question(&tree.0), &Signal::default());
    assert!(answer.unwrap().is_empty());
    let (mut folders, mut entries) = (0, 0);
    for part in &parts {
        let mut part = Ask::new(part);
        // A part holds folders one after the other, to its end.
        while let Ok(path) = part.bytes() {
            assert!(path.len() >= wide(tree.0.to_str().unwrap()).len());
            let (time, state, count) = (part.number().unwrap(), part.count().unwrap(), part.count().unwrap());
            assert!(time > 0);
            assert_eq!(state, State::Read as usize);
            folders += 1;
            for _ in 0..count {
                let (name, _size, _time, _flags) =
                    (part.bytes().unwrap(), part.number().unwrap(), part.number().unwrap(), part.count().unwrap());
                assert!(!name.is_empty());
                entries += 1;
            }
        }
    }
    assert_eq!((folders, entries), (65, 64 + 1000));

    // One folder alone: time, state, count, entries.
    let (parts, answer) =
        ask(crate::list, Answer::new().bytes(&wide(tree.0.join("a0").to_str().unwrap())).number(0), &Signal::default());
    assert!(parts.is_empty());
    let answer = answer.unwrap();
    let mut answer = Ask::new(&answer);
    assert!(answer.number().unwrap() > 0);
    assert_eq!((answer.count().unwrap(), answer.count().unwrap()), (State::Read as usize, 7));
}

#[test]
fn canceling_stops_the_walk() {
    let tree = Tree::new("cancel");
    let signal = Signal::default();
    signal.cancel();
    let (parts, answer) = ask(crate::walk, question(&tree.0), &signal);
    assert!(parts.is_empty());
    assert_eq!(answer.unwrap_err().kind, Kind::Canceled);
}

/// The paths of the folders in one part, in the order in which they stand there.
fn folders_in(part: &[u8]) -> Vec<String> {
    let mut part = Ask::new(part);
    let mut folders = Vec::new();
    while let Ok(path) = part.bytes() {
        folders
            .push(text(&path.chunks_exact(2).map(|unit| u16::from_le_bytes([unit[0], unit[1]])).collect::<Vec<_>>()));
        let (_time, _state, count) = (part.number().unwrap(), part.count().unwrap(), part.count().unwrap());
        for _ in 0..count {
            let _name = part.bytes().unwrap();
            let _size_time_flags = (part.number().unwrap(), part.number().unwrap(), part.count().unwrap());
        }
    }
    folders
}

#[test]
fn a_slow_app_still_hears_of_a_folder_before_what_is_in_it() {
    // While the app is busy with a part, the other threads read on and their blocks wait in a line.
    let tree = Tree::new("slow");
    let root = tree.0.to_str().unwrap().to_string();
    let heard = Mutex::new(Vec::new());
    let signal = Signal::default();
    let question = question(&tree.0).into_bytes();
    let answer = {
        let call = Call::new(&signal, |part| {
            std::thread::sleep(std::time::Duration::from_millis(3));
            heard.lock().unwrap().extend(folders_in(part));
            true
        });
        crate::walk(&mut Ask::new(&question), &call).map(Answer::into_bytes)
    };
    assert!(answer.unwrap().is_empty());
    let heard = heard.into_inner().unwrap();
    assert_eq!(heard.len(), 65);
    for (at, folder) in heard.iter().enumerate() {
        if *folder != root {
            let above = Path::new(folder).parent().unwrap().to_str().unwrap();
            assert!(heard[..at].iter().any(|earlier| earlier == above), "{folder} came before {above}");
        }
    }
}

#[test]
fn an_app_that_takes_no_more_ends_the_walk() {
    let tree = Tree::new("refused");
    let signal = Signal::default();
    let question = question(&tree.0).into_bytes();
    let mut taken = 0;
    let answer = {
        let call = Call::new(&signal, |_| {
            taken += 1;
            std::thread::sleep(std::time::Duration::from_millis(60));
            taken < 2
        });
        crate::walk(&mut Ask::new(&question), &call).map(Answer::into_bytes)
    };
    assert_eq!(answer.unwrap_err().kind, Kind::Canceled);
    assert_eq!(taken, 2);
}
