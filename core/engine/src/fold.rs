//! Turns a name into the bytes that are searched: small letters, and accents taken off Latin, Greek and Cyrillic
//! letters, as UTF-8. Questions go through the same code, so "resume" finds "résumé". Other scripts keep their
//! marks. Nothing here writes a zero byte: the index puts one between names.
//!
//! It gives exactly the bytes of Folding in src/OddExplorer.Engine/Text.cs, which was there first. Both have the
//! same table (fold_table.rs here, FoldTable.cs there), which is part of the program: nothing asks the system the
//! app runs on, so a name folds to the same bytes everywhere and an index file fits on every system. FoldTests
//! compares both sides letter by letter.

use crate::fold_table::{CAPITAL_ONE_UNIT, CAPITAL_TWO_UNITS, ONE_UNIT, TWO_UNITS};
use std::sync::LazyLock;

/// Below this a letter can lose its accent.
const WITH_ACCENTS: u32 = 0x2000;

/// What every UTF-16 unit folds to. 128 KB, made once.
static FOLDED: LazyLock<Box<[u16]>> = LazyLock::new(|| {
    let mut folded: Box<[u16]> = (0..=u16::MAX).collect();
    for &(letter, to) in ONE_UNIT {
        folded[usize::from(letter)] = to;
    }
    folded
});

/// The capital of every UTF-16 unit, as .NET compares without minding capitals.
static CAPITALS: LazyLock<Box<[u16]>> = LazyLock::new(|| {
    let mut capitals: Box<[u16]> = (0..=u16::MAX).collect();
    for letter in b'a'..=b'z' {
        capitals[usize::from(letter)] = u16::from(letter.to_ascii_uppercase());
    }
    for &(letter, capital) in CAPITAL_ONE_UNIT {
        capitals[usize::from(letter)] = capital;
    }
    capitals
});

/// One unit as a capital, the way .NET does it for names (OrdinalIgnoreCase).
pub fn capital(unit: u16) -> u16 {
    CAPITALS[usize::from(unit)]
}

/// macOS takes "é" as one letter and as "e" with an accent after it for the same name, and different programs hand
/// out the one or the other for the same file. Windows and Linux keep them apart. So only for macOS: whether two
/// names are the same once both are written the composed way (NFC), capitals not counting. It says what
/// `NameRules.SameInAnyForm` says in C# (DiskNow.cs), also where that gives up.
#[cfg(any(target_os = "macos", test))]
pub fn same_in_any_form(one: &[u16], other: &[u16]) -> bool {
    use unicode_normalization::UnicodeNormalization;
    // Plain letters have one form only.
    if one.iter().chain(other).all(|&unit| unit < 0x80) {
        return false;
    }
    let composed = |name: &[u16]| {
        // Half a letter of two units in a name: no form to compare. .NET says the same of U+FFFE.
        if name.contains(&0xFFFE) {
            return None;
        }
        let letters = char::decode_utf16(name.iter().copied()).collect::<Result<Vec<char>, _>>().ok()?;
        let mut units = Vec::with_capacity(name.len());
        for letter in letters.into_iter().nfc() {
            units.extend_from_slice(letter.encode_utf16(&mut [0; 2]));
        }
        Some(units)
    };
    match (composed(one), composed(other)) {
        (Some(one), Some(other)) => same_without_capitals(&one, &other),
        _ => false,
    }
}

/// Whether two names are the same when capitals don't count: letter by letter, nothing else is the same, also
/// not a letter with and without its accent. This is how Windows and macOS take two names for one, and exactly
/// what .NET's OrdinalIgnoreCase says.
pub fn same_without_capitals(one: &[u16], other: &[u16]) -> bool {
    if one.len() != other.len() {
        return false;
    }
    let capitals = &**CAPITALS;
    let pair = |name: &[u16], at: usize| match (name[at], name.get(at + 1)) {
        (high @ 0xD800..0xDC00, Some(&low @ 0xDC00..0xE000)) => {
            let pair = 0x10000 + ((u32::from(high) - 0xD800) << 10) + (u32::from(low) - 0xDC00);
            Some(
                CAPITAL_TWO_UNITS
                    .binary_search_by_key(&pair, |&(from, _)| from)
                    .map_or(pair, |found| CAPITAL_TWO_UNITS[found].1),
            )
        }
        _ => None,
    };
    let mut at = 0;
    while at < one.len() {
        // A letter of two units has its capital as a whole. Half of one is only the same as itself.
        if let (0xD800..0xDC00, Some(a), Some(b)) = (one[at], pair(one, at), pair(other, at)) {
            if a != b {
                return false;
            }
            at += 2;
            continue;
        }
        if one[at] != other[at] && capitals[usize::from(one[at])] != capitals[usize::from(other[at])] {
            return false;
        }
        at += 1;
    }
    true
}

/// Latin, Greek and Cyrillic letters: after one of them a mark is dropped.
fn loses_marks(letter: u32) -> bool {
    matches!(letter, 0xC0..=0x24F | 0x370..=0x3FF | 0x400..=0x52F | 0x1E00..=0x1FFF)
}

/// The most bytes that so many UTF-16 units can fold to.
pub const fn most_bytes(units: usize) -> usize {
    units * 3
}

/// Folds a name given as UTF-16 and adds the bytes to `to`.
pub fn fold(name: &[u16], to: &mut Vec<u8>) {
    fold_each(name.len(), |at| name[at], to);
}

/// The same for UTF-16 as the system hands it over: two bytes for each unit, the low one first.
pub fn fold_bytes(name: &[u8], to: &mut Vec<u8>) {
    fold_each(name.len() / 2, |at| u16::from_le_bytes([name[2 * at], name[2 * at + 1]]), to);
}

fn fold_each(length: usize, unit: impl Fn(usize) -> u16, to: &mut Vec<u8>) {
    to.reserve(most_bytes(length));
    let folded = &**FOLDED;
    // Whether the letter before is one whose marks are dropped.
    let mut strip = false;
    let mut at = 0;
    while at < length {
        let mut letter = u32::from(unit(at));
        at += 1;
        if letter < 0x80 {
            if letter == 0 {
                continue;
            }
            if (u32::from(b'A')..=u32::from(b'Z')).contains(&letter) {
                letter |= 0x20;
            }
            to.push(letter as u8);
            strip = true;
            continue;
        }
        if letter < WITH_ACCENTS {
            if (0x300..0x370).contains(&letter) {
                if strip {
                    continue; // a mark after a Latin, Greek or Cyrillic letter
                }
            } else {
                letter = u32::from(folded[letter as usize]);
                strip = letter < 0x80 || loses_marks(letter);
            }
            if letter < 0x80 {
                to.push(letter as u8);
            } else if letter < 0x800 {
                to.extend_from_slice(&[0xC0 | (letter >> 6) as u8, 0x80 | (letter & 0x3F) as u8]);
            } else {
                three(letter, to);
            }
            continue;
        }
        strip = false;
        if (0xD800..0xDC00).contains(&letter) && at < length && (0xDC00..0xE000).contains(&unit(at)) {
            let pair = 0x10000 + ((letter - 0xD800) << 10) + (u32::from(unit(at)) - 0xDC00);
            let pair =
                TWO_UNITS.binary_search_by_key(&pair, |&(from, _)| from).map_or(pair, |found| TWO_UNITS[found].1);
            to.extend_from_slice(&[
                0xF0 | (pair >> 18) as u8,
                0x80 | ((pair >> 12) & 0x3F) as u8,
                0x80 | ((pair >> 6) & 0x3F) as u8,
                0x80 | (pair & 0x3F) as u8,
            ]);
            at += 1;
            continue;
        }
        // Half of a pair can't be written as UTF-8: it is searched as the sign for "no letter".
        letter = if (0xD800..0xE000).contains(&letter) { 0xFFFD } else { u32::from(folded[letter as usize]) };
        // Always three bytes, also for the few signs whose small letter would fit in fewer (the Kelvin sign K
        // becomes k in three bytes). C# wrote them so, and a search for the sign itself still finds it.
        three(letter, to);
    }
}

fn three(letter: u32, to: &mut Vec<u8>) {
    to.extend_from_slice(&[
        0xE0 | (letter >> 12) as u8,
        0x80 | ((letter >> 6) & 0x3F) as u8,
        0x80 | (letter & 0x3F) as u8,
    ]);
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folded(text: &str) -> Vec<u8> {
        let units: Vec<u16> = text.encode_utf16().collect();
        let mut to = Vec::new();
        fold(&units, &mut to);
        let mut same = Vec::new();
        fold_bytes(&units.iter().flat_map(|unit| unit.to_le_bytes()).collect::<Vec<_>>(), &mut same);
        assert_eq!(to, same);
        to
    }

    #[test]
    fn small_letters_and_no_accents() {
        assert_eq!(folded("Résumé FINAL.PDF"), b"resume final.pdf");
        assert_eq!(folded("Grüße ØL Łódź"), "gruße ol lodz".as_bytes());
        assert_eq!(folded("ΑΘΉΝΑ Ёлка"), "αθηνα елка".as_bytes());
        // A mark of its own after a Latin letter goes, after a Japanese one it stays.
        assert_eq!(folded("cafe\u{301}"), b"cafe");
        assert_eq!(folded("か\u{3099}"), "か\u{3099}".as_bytes());
        assert_eq!(folded("a\0b"), b"ab");
    }

    #[test]
    fn pairs_and_halves() {
        assert_eq!(folded("👍"), "👍".as_bytes());
        // Deseret has capitals outside of the first 65,536 letters.
        assert_eq!(folded("\u{10400}"), "\u{10428}".as_bytes());
        let mut to = Vec::new();
        fold(&[0xD83D, u16::from(b'x'), 0xDC00], &mut to);
        assert_eq!(to, "\u{FFFD}x\u{FFFD}".as_bytes());
    }

    #[test]
    fn capitals_do_not_count_and_accents_do() {
        let same = |a: &str, b: &str| {
            same_without_capitals(&a.encode_utf16().collect::<Vec<_>>(), &b.encode_utf16().collect::<Vec<_>>())
        };
        assert!(
            same("Readme.TXT", "README.txt")
                && same("ÄÖÜ Ёлка ΑΘΉΝΑ", "äöü ёЛКА αθήνα")
                && same("\u{10400}", "\u{10428}")
        );
        assert!(!same("résumé", "resume") && !same("a", "ab") && !same("ß", "SS"));
        // The dotless i of Turkish has I as its capital elsewhere, but not for file names.
        assert!(!same("ı", "I") && !same("K", "\u{212A}"));
        assert!(same_without_capitals(&[0xD83D], &[0xD83D]) && !same_without_capitals(&[0xD83D], &[0xD83E]));
    }

    #[test]
    fn on_a_mac_a_letter_with_its_accent_is_one_name_in_one_part_and_in_two() {
        let units = |name: &str| name.encode_utf16().collect::<Vec<_>>();
        let same = |a: &str, b: &str| same_in_any_form(&units(a), &units(b));
        assert!(same("caf\u{e9}.txt", "cafe\u{301}.txt") && same("cafe\u{301}.txt", "CAF\u{c9}.TXT"));
        // Two accents on one letter, written in another order; a letter of Korean in one part and in three.
        assert!(same("a\u{323}\u{302}", "a\u{302}\u{323}") && same("\u{ac00}", "\u{1100}\u{1161}"));
        // With and without the accent stay two names, and plain letters have one form only, whatever the capitals.
        assert!(!same("r\u{e9}sum\u{e9}", "resume") && !same("Readme", "README") && !same("a", "a"));
        assert!(same("\u{e9}", "\u{e9}") && !same("\u{e9}", "\u{e8}"));
        // Half a letter of two units has no form, and .NET says the same of U+FFFE.
        assert!(!same_in_any_form(&[0xD83D, 0xE9], &[0xD83D, 0x65, 0x301]));
        assert!(!same_in_any_form(&[0xFFFE, 0xE9], &[0xFFFE, 0x65, 0x301]));
    }

    #[test]
    fn the_kelvin_sign_keeps_three_bytes() {
        assert_eq!(folded("\u{212A}"), [0xE0, 0x81, 0xAB]);
    }
}
