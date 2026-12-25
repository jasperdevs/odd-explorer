//! Which folders are listed as an entry but not looked into: the user's list, places where another disk begins,
//! and folders that are searched as a root of their own. The same rules as ExcludeList in Platform.cs.

use std::collections::HashSet;

pub type Units = Vec<u16>;

const SLASH: u16 = b'/' as u16;
const BACK: u16 = b'\\' as u16;
const STAR: u16 = b'*' as u16;
const ANY: u16 = b'?' as u16;

#[derive(Default)]
pub struct Rules {
    /// Windows and Mac take "Photos" and "photos" for the same folder.
    ignore_case: bool,
    names: HashSet<Units>,
    patterns: Vec<Units>,
    paths: HashSet<Units>,
    /// Where another file system begins. Always compared as written.
    mounts: HashSet<Units>,
    /// Folders that are roots themselves. They are left out entirely: their own scan lists them.
    roots: HashSet<Units>,
}

impl Rules {
    pub fn new(ignore_case: bool, excluded: &[Units], mounts: Vec<Units>, roots: &[Units]) -> Self {
        let mut rules = Self { ignore_case, mounts: mounts.into_iter().collect(), ..Self::default() };
        for pattern in excluded {
            let pattern = trim_blanks(pattern);
            if pattern.is_empty() {
                continue;
            }
            if pattern.iter().any(|&unit| unit == SLASH || unit == BACK) {
                rules.paths.insert(rules.key(without_end(pattern)));
            } else if pattern.iter().any(|&unit| unit == STAR || unit == ANY) {
                rules.patterns.push(rules.key(pattern));
            } else {
                rules.names.insert(rules.key(pattern));
            }
        }
        rules.roots = roots.iter().map(|root| rules.key(root)).collect();
        rules
    }

    fn key(&self, text: &[u16]) -> Units {
        if self.ignore_case { text.iter().map(|&unit| upper(unit)).collect() } else { text.to_vec() }
    }

    /// A root of its own inside this one.
    pub fn is_root(&self, path: &[u16]) -> bool {
        !self.roots.is_empty() && self.roots.contains(&self.key(path))
    }

    /// Listed as an entry, but nobody looks into it.
    pub fn keeps_out(&self, name: &[u16], path: &[u16]) -> bool {
        if !self.names.is_empty() || !self.patterns.is_empty() {
            let name = self.key(name);
            if self.names.contains(&name) || self.patterns.iter().any(|pattern| fits(pattern, &name)) {
                return true;
            }
        }
        (!self.paths.is_empty() && self.paths.contains(&self.key(without_end(path)))) || self.mounts.contains(path)
    }
}

/// One letter as a capital, the way .NET compares without minding capitals: letter by letter, and a letter whose
/// capital is more than one letter stays as it is.
fn upper(unit: u16) -> u16 {
    if unit < 0x80 {
        return if (b'a' as u16..=b'z' as u16).contains(&unit) { unit - 32 } else { unit };
    }
    let Some(letter) = char::from_u32(unit.into()) else { return unit };
    let mut capitals = letter.to_uppercase();
    match (capitals.next(), capitals.next()) {
        (Some(capital), None) => u16::try_from(u32::from(capital)).unwrap_or(unit),
        _ => unit,
    }
}

fn trim_blanks(text: &[u16]) -> &[u16] {
    let blank = |unit: &u16| char::from_u32((*unit).into()).is_some_and(char::is_whitespace);
    let start = text.iter().position(|unit| !blank(unit)).unwrap_or(text.len());
    let end = text.iter().rposition(|unit| !blank(unit)).map_or(start, |last| last + 1);
    &text[start..end]
}

/// Without the slashes at its end, unless nothing would be left.
fn without_end(path: &[u16]) -> &[u16] {
    if path.len() <= 1 {
        return path;
    }
    let end = path.iter().rposition(|&unit| unit != SLASH && unit != BACK).map_or(0, |last| last + 1);
    if end == 0 { path } else { &path[..end] }
}

/// `*` stands for any letters, also none, and `?` for exactly one.
fn fits(pattern: &[u16], name: &[u16]) -> bool {
    let (mut p, mut n) = (0, 0);
    // Where the last `*` was, and how much of the name it has taken so far.
    let mut star: Option<(usize, usize)> = None;
    while n < name.len() {
        if p < pattern.len() && pattern[p] == STAR {
            star = Some((p, n));
            p += 1;
        } else if p < pattern.len() && (pattern[p] == ANY || pattern[p] == name[n]) {
            p += 1;
            n += 1;
        } else if let Some((at, taken)) = star {
            // Let the `*` take one letter more and try again from there.
            star = Some((at, taken + 1));
            p = at + 1;
            n = taken + 1;
        } else {
            return false;
        }
    }
    pattern[p..].iter().all(|&unit| unit == STAR)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn units(text: &str) -> Units {
        text.encode_utf16().collect()
    }

    #[test]
    fn stars_and_question_marks() {
        for (pattern, name, expected) in [
            ("*.tmp", "a.tmp", true),
            ("*.tmp", ".tmp", true),
            ("*.tmp", "a.tmp2", false),
            ("cache*", "cache", true),
            ("cache*", "caches old", true),
            ("ca?he", "cache", true),
            ("ca?he", "cahe", false),
            ("*a*b*", "xxaxxbxx", true),
            ("*a*b*", "xxbxxaxx", false),
            ("?", "", false),
            ("*", "", true),
            ("a*a", "a", false),
            ("a*a", "aa", true),
            ("a*a", "aba", true),
        ] {
            assert_eq!(fits(&units(pattern), &units(name)), expected, "{pattern} on {name}");
        }
    }

    #[test]
    fn names_patterns_paths_mounts_and_roots() {
        let excluded = [units(" node_modules "), units("*.Tmp"), units("/data/Private/"), units(""), units("  ")];
        let rules = Rules::new(true, &excluded, vec![units("/data/mnt")], &[units("/data/Other")]);
        assert!(rules.keeps_out(&units("NODE_MODULES"), &units("/data/a/NODE_MODULES")));
        assert!(rules.keeps_out(&units("x.tmp"), &units("/data/x.tmp")));
        assert!(rules.keeps_out(&units("private"), &units("/data/private")));
        assert!(rules.keeps_out(&units("mnt"), &units("/data/mnt")));
        assert!(!rules.keeps_out(&units("Mnt"), &units("/data/Mnt")));
        assert!(!rules.keeps_out(&units("private"), &units("/data/a/private")));
        assert!(!rules.keeps_out(&units("node_modules2"), &units("/data/node_modules2")));
        assert!(rules.is_root(&units("/data/other")));
        assert!(!rules.is_root(&units("/data/other2")));

        let strict = Rules::new(false, &excluded, Vec::new(), &[units("/data/Other")]);
        assert!(!strict.keeps_out(&units("NODE_MODULES"), &units("/data/NODE_MODULES")));
        assert!(strict.keeps_out(&units("node_modules"), &units("/data/node_modules")));
        assert!(strict.keeps_out(&units("x.Tmp"), &units("/data/x.Tmp")));
        assert!(!strict.keeps_out(&units("x.tmp"), &units("/data/x.tmp")));
        assert!(!strict.is_root(&units("/data/other")));
    }

    #[test]
    fn capitals_as_dot_net_makes_them() {
        assert_eq!(upper('ä' as u16), 'Ä' as u16);
        assert_eq!(upper('я' as u16), 'Я' as u16);
        assert_eq!(upper('ß' as u16), 'ß' as u16);
        assert_eq!(upper(0xD800), 0xD800);
    }
}
