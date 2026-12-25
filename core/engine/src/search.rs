//! Finding entries for what somebody typed. There is no tree: the longest word is looked for in the one block of
//! all folded names, on several threads, and each place found is mapped back to its entry. Everything else (the
//! other words, the filters, how good a hit is) is then looked at for that one entry.
//!
//! Only as many of the best hits are kept as somebody can look at. The rest are counted and thrown away, so a
//! single letter that is in half a million names costs no memory and no sorting of half a million.

use crate::fill::Children;
use crate::fold;
use crate::fold_table::{LETTERS, NUMBERS};
use crate::index::{DELETED, FOLDER, Index, ROOT};
use memchr::memmem::Finder;
use odd_border::Crew;
use std::cmp::Ordering;
use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering as Atomic};
use std::sync::{Arc, Mutex, PoisonError};

/// The threads that search beside the one that asks.
static THREADS: Crew = Crew::new();

/// Points that every exact hit has ahead of every hit with a typing mistake.
const EXACT: i32 = 1_000_000;
/// More hits than this are put in the order of their paths through the place of every entry among all paths.
const RANKS_FROM: usize = 4096;
/// Below this many entries one thread is faster than starting several.
const ONE_THREAD_BELOW: usize = 20_000;
const SLASH: u16 = b'/' as u16;
const BACK: u16 = b'\\' as u16;
/// The kinds of files as C# numbers them (FileKind): only the three that the search itself has to know.
const KIND_OTHER: u8 = 0;
const KIND_FOLDER: u8 = 1;
const KIND_APP: u8 = 8;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Sort {
    Relevance,
    Name,
    Path,
    Size,
    Modified,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum TermKind {
    Word,
    Phrase,
    Wildcard,
    Path,
}

pub struct Term {
    pub text: Vec<u16>,
    pub kind: TermKind,
    pub negated: bool,
}

/// What was typed, already taken apart by the app: words and filters.
#[derive(Default)]
pub struct Query {
    pub terms: Vec<Term>,
    /// Kinds of files asked for, and which kind every extension is that has one. Empty: any kind.
    pub kinds: Vec<u8>,
    pub kind_of: HashMap<String, u8>,
    pub extensions: Vec<String>,
    /// Bytes, both counted in.
    pub smallest: Option<i64>,
    pub biggest: Option<i64>,
    /// Ticks. `from` is counted in, `before` is not.
    pub from: Option<i64>,
    pub before: Option<i64>,
    pub inside: Vec<Vec<u16>>,
    pub path_holds: Vec<Vec<u16>>,
    /// Paths of the files that hold the text asked for, when text inside files was asked for.
    pub holding: Option<Vec<Vec<u16>>>,
    /// Filters that cannot both hold: nothing is found.
    pub impossible: bool,
    /// Nothing typed and no filter: nothing is found, not everything.
    pub empty: bool,
}

pub struct Options {
    pub sort: Sort,
    pub descending: bool,
    pub typos: bool,
    pub threads: usize,
    /// Now, in ticks: newer files count a little more.
    pub now: i64,
    /// As many of the best as this are kept and given, in their order.
    pub keep: usize,
}

/// What ranking knows about use: a bit for every entry that was ever opened, and how much each is worth now.
pub struct Used<'a> {
    pub bits: &'a [u64],
    pub boost: &'a HashMap<i32, i32>,
}

pub struct Found {
    /// All that fit, also those that are not among the best.
    pub total: usize,
    /// How many of them hold the words exactly as typed. 0 when only look-alikes were found.
    pub exact: usize,
    pub typos: bool,
    /// The best, the best first.
    pub best: Vec<i32>,
}

/// What costs too much to make again for every search and stays true until the index changes.
#[derive(Default)]
pub struct Cache {
    ranks: Mutex<Option<(u64, Arc<Vec<u32>>)>>,
}

impl Cache {
    /// The place of every entry in the order of all paths.
    fn ranks(&self, index: &Index, threads: usize) -> Arc<Vec<u32>> {
        let mut kept = self.ranks.lock().unwrap_or_else(PoisonError::into_inner);
        match &*kept {
            Some((version, ranks)) if *version == index.version && ranks.len() >= index.count() => Arc::clone(ranks),
            _ => {
                let ranks = Arc::new(path_ranks(index, threads));
                *kept = Some((index.version, Arc::clone(&ranks)));
                ranks
            }
        }
    }
}

/// Searches. `stop` is asked between pieces of work and ends it early with None: somebody typed the next letter.
pub fn search(
    index: &Index,
    query: &Query,
    options: &Options,
    used: Option<Used>,
    cache: &Cache,
    stop: &(dyn Fn() -> bool + Sync),
) -> Option<Found> {
    let mut found = Found { total: 0, exact: 0, typos: false, best: Vec::new() };
    let mut pass = Pass::new(index, query, options);
    if query.impossible || query.empty || index.count() == 0 || !pass.prepare(query, options, used) {
        return Some(found);
    }
    // By path, the order is only known when it is known how many there are. Then all are kept until the end.
    let keep = if options.sort == Sort::Path { usize::MAX } else { options.keep.max(1) };
    let order = Order { index, sort: options.sort, reversed: options.descending && options.sort != Sort::Relevance };
    let mut bests = pass.run(false, keep, options.threads, &order, stop)?;
    found.exact = bests.iter().map(|best| best.count).sum();
    // Typing mistakes are only a second try for a search that found nothing as it was typed. As soon as one name
    // holds the words exactly, look-alikes stay out: next to "Invoice 2026-03" nobody wants "Invoice 2026-02",
    // and in a list by name or date they could not be told apart.
    if options.typos && found.exact == 0 && pass.can_do_typos {
        bests = pass.run(true, keep, options.threads, &order, stop)?;
        found.typos = bests.iter().any(|best| best.count > 0);
    }
    found.total = bests.iter().map(|best| best.count).sum();
    let mut all: Vec<Hit> = bests.into_iter().flat_map(|best| best.kept).collect();
    let keep = options.keep.max(1).min(all.len());
    let order = if options.sort == Sort::Path && all.len() > RANKS_FROM {
        let ranks = cache.ranks(index, options.threads);
        for hit in &mut all {
            hit.0 = u64::from(ranks[hit.1 as usize]);
        }
        Order { sort: Sort::Size, ..order } // the keys alone say it now
    } else {
        order
    };
    if keep < all.len() {
        all.select_nth_unstable_by(keep, |a, b| order.of(a, b));
        all.truncate(keep);
    }
    if stop() {
        return None;
    }
    all.sort_unstable_by(|a, b| order.of(a, b));
    found.best = all.into_iter().map(|hit| hit.1 as i32).collect();
    Some(found)
}

/// A hit: what it is sorted by, and the number of its entry.
type Hit = (u64, u32);

/// Which of two hits comes first. The number of the entry settles what is the same otherwise, so every order is
/// whole and the same every time.
struct Order<'a> {
    index: &'a Index,
    sort: Sort,
    reversed: bool,
}

impl Order<'_> {
    fn of(&self, a: &Hit, b: &Hit) -> Ordering {
        let by_key = a.0.cmp(&b.0);
        let order = match self.sort {
            // The key is the beginning of the name: only when two begin the same are the names looked at. What fits
            // equally well comes by name too: in the order of the disk "Beach 16" stood before "Beach 03".
            Sort::Name | Sort::Relevance => by_key.then_with(|| names(self.index, a.1 as i32, b.1 as i32)),
            Sort::Path => paths(self.index, a.1 as i32, b.1 as i32),
            _ => by_key,
        };
        let order = order.then(a.1.cmp(&b.1));
        if self.reversed { order.reverse() } else { order }
    }
}

/// The first bytes of a name. Read as one number, they sort as the bytes do.
fn first<const N: usize>(name: &[u8]) -> [u8; N] {
    let mut first = [0; N];
    let length = name.len().min(N);
    first[..length].copy_from_slice(&name[..length]);
    first
}

/// Names in the order of the bytes they are searched by, then of the bytes they are written with.
fn names(index: &Index, a: i32, b: i32) -> Ordering {
    index.folded(a).cmp(index.folded(b)).then_with(|| index.raw(a).cmp(index.raw(b)))
}

/// Paths, folder by folder from the root down. A folder comes before what is in it.
fn paths(index: &Index, a: i32, b: i32) -> Ordering {
    if a == b {
        return Ordering::Equal;
    }
    let chain = |mut at: i32| {
        let mut chain = Vec::with_capacity(16);
        // The limit only counts for a broken index with a circle in it: never hang.
        while at >= 0 && chain.len() < 4096 {
            chain.push(at);
            at = index.parent(at);
        }
        chain
    };
    let (one, other) = (chain(a), chain(b));
    for (&up, &down) in one.iter().rev().zip(other.iter().rev()) {
        if up == down {
            continue;
        }
        let order = names(index, up, down);
        if order != Ordering::Equal {
            return order;
        }
    }
    one.len().cmp(&other.len())
}

/// The place of every entry when all are put in the order of their paths: every folder's entries by name, and
/// a folder right before what is in it.
fn path_ranks(index: &Index, threads: usize) -> Vec<u32> {
    let mut children = Children::new(index);
    children.sort(threads, |&a, &b| names(index, a, b));
    let mut ranks = vec![0u32; index.count()];
    let mut roots: Vec<i32> = index.roots().map(|(id, _)| id).collect();
    roots.sort_by(|&a, &b| names(index, a, b));
    let mut waiting: Vec<i32> = roots.into_iter().rev().collect();
    let mut next = 0;
    while let Some(id) = waiting.pop() {
        ranks[id as usize] = next;
        next += 1;
        waiting.extend(children.of(id).iter().rev());
    }
    ranks
}

/// The best hits of one thread, and how many it saw. When twice as many as wanted have come together, the worse
/// half goes, and from then on a hit that is worse than the worst kept is not even put in.
struct Best {
    kept: Vec<Hit>,
    count: usize,
    keep: usize,
    worst: Option<Hit>,
}

impl Best {
    fn new(keep: usize) -> Self {
        Self { kept: Vec::new(), count: 0, keep, worst: None }
    }

    fn add(&mut self, hit: Hit, order: &Order) {
        self.count += 1;
        if self.worst.is_some_and(|worst| order.of(&hit, &worst) != Ordering::Less) {
            return;
        }
        self.kept.push(hit);
        if self.kept.len() / 2 >= self.keep {
            self.kept.select_nth_unstable_by(self.keep - 1, |a, b| order.of(a, b));
            self.kept.truncate(self.keep);
            self.worst = Some(self.kept[self.keep - 1]);
        }
    }
}

/// One query made ready: the words as bytes, the filters as tables and as a bit for every entry.
struct Pass<'a> {
    index: &'a Index,
    sort: Sort,
    needles: Vec<Vec<u8>>,
    fuzzy: Vec<Option<Fuzzy>>,
    negatives: Vec<Vec<u8>>,
    globs: Vec<Vec<u8>>,
    negative_globs: Vec<Vec<u8>>,
    path_terms: Vec<(&'a [u16], bool)>,
    /// The word that is looked for in the block of all names. The others are checked for each place found.
    anchor: Option<Finder<'static>>,
    anchor_needle: Option<usize>,
    allow: Option<Vec<u64>>,
    /// For every extension: whether a file with it fits, and whether a folder with it does.
    extensions: Option<(Vec<bool>, Vec<bool>)>,
    sizes: Option<(i64, i64)>,
    dates: Option<(i64, i64)>,
    day_ago: i64,
    week_ago: i64,
    month_ago: i64,
    year_ago: i64,
    used: Option<Used<'a>>,
    /// Extensions of the entries in the menus with programs.
    programs: Vec<bool>,
    can_do_typos: bool,
}

impl<'a> Pass<'a> {
    /// The words to bytes. Needs nothing of the index.
    fn new(index: &'a Index, query: &'a Query, options: &Options) -> Self {
        let mut pass = Pass {
            index,
            sort: options.sort,
            needles: Vec::new(),
            fuzzy: Vec::new(),
            negatives: Vec::new(),
            globs: Vec::new(),
            negative_globs: Vec::new(),
            path_terms: Vec::new(),
            anchor: None,
            anchor_needle: None,
            allow: None,
            extensions: None,
            sizes: None,
            dates: None,
            day_ago: 0,
            week_ago: 0,
            month_ago: 0,
            year_ago: 0,
            used: None,
            programs: Vec::new(),
            can_do_typos: false,
        };
        for term in &query.terms {
            if term.kind == TermKind::Path {
                pass.path_terms.push((&term.text, term.negated));
                continue;
            }
            let mut folded = Vec::new();
            fold::fold(&term.text, &mut folded);
            if folded.is_empty() {
                continue;
            }
            if term.kind == TermKind::Wildcard {
                if term.negated {
                    pass.negative_globs.push(folded)
                } else {
                    pass.globs.push(folded)
                }
                continue;
            }
            if term.negated {
                pass.negatives.push(folded);
                continue;
            }
            let pattern = if term.kind == TermKind::Word { Fuzzy::of(&folded) } else { None };
            pass.can_do_typos |= pattern.is_some();
            pass.fuzzy.push(pattern);
            pass.needles.push(folded);
        }
        // The longest word is the rarest: that one is looked for in the block, the others for each place found.
        let mut longest: Option<&[u8]> = None;
        for (at, needle) in pass.needles.iter().enumerate() {
            if longest.is_none_or(|longest| needle.len() > longest.len()) {
                longest = Some(needle);
                pass.anchor_needle = Some(at);
            }
        }
        if longest.is_none() {
            for glob in &pass.globs {
                let literal = longest_literal(glob);
                if literal.len() >= 2 && longest.is_none_or(|longest| literal.len() > longest.len()) {
                    longest = Some(literal);
                }
            }
        }
        pass.anchor = longest.map(|anchor| Finder::new(anchor).into_owned());
        pass
    }

    /// The filters to tables and bits. False when nothing can fit.
    fn prepare(&mut self, query: &Query, options: &Options, used: Option<Used<'a>>) -> bool {
        let index = self.index;
        let names = || std::iter::once("").chain(index.extensions.names());
        if !query.kinds.is_empty() || !query.extensions.is_empty() {
            let (mut files, mut folders) = (Vec::new(), Vec::new());
            for name in names() {
                let fits = query.extensions.is_empty() || query.extensions.iter().any(|wanted| wanted == name);
                let kind = query.kind_of.get(name).copied().unwrap_or(KIND_OTHER);
                let as_folder = if name == "app" { KIND_APP } else { KIND_FOLDER };
                files.push(fits && (query.kinds.is_empty() || query.kinds.contains(&kind)));
                folders.push(fits && (query.kinds.is_empty() || query.kinds.contains(&as_folder)));
            }
            if !files.iter().chain(&folders).any(|&fits| fits) {
                return false;
            }
            self.extensions = Some((files, folders));
        }
        if query.smallest.is_some() || query.biggest.is_some() {
            self.sizes = Some((query.smallest.unwrap_or(0), query.biggest.unwrap_or(i64::MAX)));
        }
        if query.from.is_some() || query.before.is_some() {
            self.dates = Some((query.from.unwrap_or(i64::MIN), query.before.unwrap_or(i64::MAX)));
        }
        for folder in &query.inside {
            if !self.narrow(place::inside(index, folder), false) {
                return false;
            }
        }
        for text in &query.path_holds {
            if !self.narrow(place::path_holds(index, text), false) {
                return false;
            }
        }
        for (text, negated) in self.path_terms.clone() {
            if !self.narrow(place::path_holds(index, text), negated) {
                return false;
            }
        }
        if let Some(paths) = &query.holding {
            let mut bits = new_bits(index);
            let mut any = false;
            for id in paths.iter().filter_map(|path| index.find_path(path)) {
                set(&mut bits, id);
                any = true;
            }
            if !any || !self.narrow(Some(bits), false) {
                return false;
            }
        }
        if self.sort == Sort::Relevance {
            const DAY: i64 = 864_000_000_000;
            self.day_ago = options.now - DAY;
            self.week_ago = options.now - 7 * DAY;
            self.month_ago = options.now - 31 * DAY;
            self.year_ago = options.now - 365 * DAY;
            self.used = used;
            // Not every .exe: an installer in Downloads must not be what Enter starts.
            self.programs = names().map(|name| matches!(name, "lnk" | "desktop" | "app")).collect();
        }
        true
    }

    /// None means "this filter lets everything through".
    fn narrow(&mut self, bits: Option<Vec<u64>>, negated: bool) -> bool {
        let Some(mut bits) = bits else { return !negated };
        if negated {
            bits.iter_mut().for_each(|word| *word = !*word);
        }
        match &mut self.allow {
            Some(allow) => allow.iter_mut().zip(&bits).for_each(|(allow, bits)| *allow &= bits),
            None => self.allow = Some(bits),
        }
        true
    }

    /// Goes over all entries, in pieces that the threads take one after the other. None when it was stopped.
    fn run(
        &self,
        typos: bool,
        keep: usize,
        threads: usize,
        order: &Order,
        stop: &(dyn Fn() -> bool + Sync),
    ) -> Option<Vec<Best>> {
        let count = self.index.count();
        let workers = if count < ONE_THREAD_BELOW { 1 } else { threads.clamp(1, 64) };
        let piece = (count / (workers * 8) + 1).max(4096);
        let pieces = count.div_ceil(piece);
        let next = AtomicUsize::new(0);
        let work = || {
            let mut best = Best::new(keep);
            loop {
                let at = next.fetch_add(1, Atomic::Relaxed);
                if at >= pieces {
                    return Some(best);
                }
                if stop() {
                    return None;
                }
                let (from, to) = (at * piece, ((at + 1) * piece).min(count));
                if typos {
                    (from..to).for_each(|entry| self.consider(entry, None, true, &mut best, order));
                } else {
                    self.exact(from, to, &mut best, order);
                }
            }
        };
        if workers == 1 {
            return Some(vec![work()?]);
        }
        // The threads wait between searches (see `Crew`): starting them anew each time took about as long as a
        // search for a common word.
        let bests = Mutex::new(Vec::with_capacity(workers));
        let stopped = AtomicBool::new(false);
        let whole = THREADS.run(workers - 1, &|| match work() {
            Some(best) => bests.lock().unwrap_or_else(PoisonError::into_inner).push(best),
            None => stopped.store(true, Atomic::Relaxed),
        });
        // A thread that ended with a panic counts as stopped: the search gives nothing rather than half.
        (whole && !stopped.load(Atomic::Relaxed)).then(|| bests.into_inner().unwrap_or_else(PoisonError::into_inner))
    }

    fn exact(&self, from: usize, to: usize, best: &mut Best, order: &Order) {
        let Some(anchor) = &self.anchor else {
            (from..to).for_each(|entry| self.consider(entry, None, false, best, order));
            return;
        };
        let at = &self.index.folded_at;
        let block = &self.index.folded;
        let end = at[to] as usize;
        let mut entry = from;
        let mut place = at[from] as usize;
        while place < end {
            let Some(hit) = anchor.find(&block[place..end]) else { break };
            let hit = place + hit;
            if at[entry + 1] as usize <= hit {
                entry = locate(at, entry + 1, to, hit);
            }
            self.consider(entry, Some(hit - at[entry] as usize), false, best, order);
            entry += 1;
            if entry >= to {
                break;
            }
            place = at[entry] as usize;
        }
    }

    /// Does this entry fit, and how well? `anchor_at` is where the anchor word was found in its name, if known.
    fn consider(&self, entry: usize, anchor_at: Option<usize>, typos: bool, best: &mut Best, order: &Order) {
        let index = self.index;
        let flags = index.flags[entry];
        if flags & DELETED != 0 {
            return;
        }
        if self.allow.as_ref().is_some_and(|allow| allow[entry >> 6] & (1 << (entry & 63)) == 0) {
            return;
        }
        let folder = flags & FOLDER != 0;
        let extension = usize::from(index.extension[entry]);
        if let Some((files, folders)) = &self.extensions
            && !(if folder { folders } else { files })[extension]
        {
            return;
        }
        if let Some((smallest, biggest)) = self.sizes
            && (folder || index.size[entry] < smallest || index.size[entry] > biggest)
        {
            return;
        }
        if let Some((from, before)) = self.dates
            && (index.changed[entry] < from || index.changed[entry] >= before)
        {
            return;
        }

        let id = entry as i32;
        let name = index.folded(id);
        let rank = self.sort == Sort::Relevance;
        let (mut tiers, mut errors, mut any_typo) = (0, 0, false);
        for (at, needle) in self.needles.iter().enumerate() {
            let known = if !typos && self.anchor_needle == Some(at) { anchor_at } else { None };
            if let Some(found) = known.or_else(|| find(name, needle)) {
                if rank {
                    tiers += self.tier(id, name, needle, found);
                }
                continue;
            }
            if !typos {
                return;
            }
            let Some(found) = self.fuzzy[at].as_ref().and_then(|pattern| pattern.errors(name)) else { return };
            errors += found;
            any_typo = true;
        }
        if typos && !any_typo {
            return; // the exact pass has this one already
        }
        if self.negatives.iter().any(|negative| find(name, negative).is_some())
            || self.globs.iter().any(|glob| !glob_fits(glob, name))
            || self.negative_globs.iter().any(|glob| glob_fits(glob, name))
        {
            return;
        }

        let key = match self.sort {
            Sort::Relevance => {
                let mut score = if self.needles.is_empty() { 0 } else { tiers * 1000 / self.needles.len() as i32 };
                score += if typos { -300 * errors } else { EXACT };
                score += i32::from(index.place[entry]) * 50 - i32::from(index.depth[entry]) * 8;
                score -= name.len().min(120) as i32 * 2;
                let changed = index.changed[entry];
                if changed > self.year_ago {
                    score += match changed {
                        _ if changed > self.day_ago => 120,
                        _ if changed > self.week_ago => 80,
                        _ if changed > self.month_ago => 50,
                        _ => 20,
                    };
                }
                if !folder && self.programs[extension] {
                    score += 100;
                }
                if let Some(used) = &self.used
                    && used.bits.get(entry >> 6).is_some_and(|word| word & (1 << (entry & 63)) != 0)
                    && let Some(boost) = used.boost.get(&id)
                {
                    score += *boost;
                }
                // The smaller the key, the better.
                u64::from(i32::MAX.wrapping_sub(score) as u32) << 32 | u64::from(u32::from_be_bytes(first(name)))
            }
            Sort::Name => u64::from_be_bytes(first(name)),
            Sort::Path => 0,
            // A folder has no size and comes before every file.
            Sort::Size => signed(if folder { -1 } else { index.size[entry] }),
            Sort::Modified => signed(index.changed[entry]),
        };
        best.add((key, entry as u32), order);
    }

    /// 4 = the whole name (without its extension) is the word, 3 = the name begins with it, 2 = a word in the
    /// name begins with it, 1 = it is somewhere in the name.
    fn tier(&self, id: i32, name: &[u8], needle: &[u8], mut at: usize) -> i32 {
        let index = self.index;
        if at == 0 {
            let extension = index.extensions.name(index.extension[id as usize]).len();
            let stem = if extension > 0 { name.len().wrapping_sub(extension + 1) } else { name.len() };
            return if needle.len() == stem || needle.len() == name.len() { 4 } else { 3 };
        }
        // camelCase needs the letters as written. They line up with the folded ones when both are as long.
        let raw = Some(index.raw(id)).filter(|raw| raw.len() == name.len());
        for tries in 0.. {
            if is_word_start(name, raw, at) {
                return 2;
            }
            if tries == 3 {
                break;
            }
            match find(&name[at + 1..], needle) {
                Some(next) => at += 1 + next,
                None => break,
            }
        }
        1
    }
}

/// A number with a sign as one without, in the same order.
fn signed(number: i64) -> u64 {
    (number as u64) ^ (1 << 63)
}

fn find(name: &[u8], needle: &[u8]) -> Option<usize> {
    memchr::memmem::find(name, needle)
}

pub fn is_word_start(name: &[u8], raw: Option<&[u8]>, at: usize) -> bool {
    if at == 0 {
        return true;
    }
    let (before, here) = (name[at - 1], name[at]);
    if before < 0x80 && !before.is_ascii_digit() && !before.is_ascii_lowercase() {
        return true; // space - _ . ( and so on
    }
    if before.is_ascii_digit() != here.is_ascii_digit() {
        return true;
    }
    raw.is_some_and(|raw| raw[at].is_ascii_uppercase() && raw[at - 1].is_ascii_lowercase())
}

/// The entry whose name holds place `hit` of the block: the last one in [low, high) that begins at or before it.
/// Hits are mostly close together, so it steps out from the last entry before it looks in between.
fn locate(at: &[u32], mut low: usize, high: usize, hit: usize) -> usize {
    let mut step = 1;
    while low + step < high && at[low + step] as usize <= hit {
        low += step;
        step <<= 1;
    }
    let mut top = (low + step).min(high);
    while top - low > 1 {
        let middle = (low + top) / 2;
        if at[middle] as usize <= hit {
            low = middle;
        } else {
            top = middle;
        }
    }
    low
}

fn longest_literal(glob: &[u8]) -> &[u8] {
    glob.split(|&byte| byte == b'*' || byte == b'?')
        .fold(&[][..], |best, part| if part.len() > best.len() { part } else { best })
}

/// `*` and `?` against a whole folded name. `?` is one letter, also when that is several bytes.
pub fn glob_fits(pattern: &[u8], text: &[u8]) -> bool {
    let (mut p, mut t) = (0, 0);
    let mut star: Option<(usize, usize)> = None;
    while t < text.len() {
        if p < pattern.len() && pattern[p] == b'?' {
            t += 1;
            while t < text.len() && text[t] & 0xC0 == 0x80 {
                t += 1;
            }
            p += 1;
        } else if p < pattern.len() && pattern[p] == b'*' {
            star = Some((p, t));
            p += 1;
        } else if p < pattern.len() && pattern[p] == text[t] {
            p += 1;
            t += 1;
        } else if let Some((at, mark)) = star {
            p = at + 1;
            t = mark + 1;
            star = Some((at, mark + 1));
        } else {
            return false;
        }
    }
    pattern[p..].iter().all(|&byte| byte == b'*')
}

fn in_rows(rows: &[(u32, u32)], letter: u32) -> bool {
    rows.binary_search_by(|&(first, last)| {
        if last < letter {
            Ordering::Less
        } else if first > letter {
            Ordering::Greater
        } else {
            Ordering::Equal
        }
    })
    .is_ok()
}

fn is_letter(letter: u32) -> bool {
    if letter < 0x80 { (letter as u8).is_ascii_alphabetic() } else { in_rows(LETTERS, letter) }
}

fn is_number(letter: u32) -> bool {
    if letter < 0x80 { (letter as u8).is_ascii_digit() } else { in_rows(NUMBERS, letter) }
}

/// A word that may be found with typing mistakes: one wrong, missing, extra or swapped letter for 4 to 7 letters,
/// two from 8 on. Counted in letters, not bytes. Only words in Latin, Greek or Cyrillic: in Chinese or Japanese
/// one other sign is another word.
/// Only letters can be mistakes. A digit never is: "2026-03" is not "2026-02", and "IMG_2041" is not "IMG_2014".
/// So digits and signs of the typed word must be in the name as typed, no digit of the name may be skipped or
/// taken for a letter, and how many mistakes are allowed follows from the number of letters alone.
pub struct Fuzzy {
    ascii: [u64; 128],
    /// The word's letters beyond ASCII, each with the places where it stands.
    others: Vec<(u32, u64)>,
    last: u64,
    /// A bit for each place of the word: a letter stands there, so it may be a mistake.
    free: u64,
    /// This place and the next both hold letters: they may be swapped.
    swap: u64,
    two: bool,
}

impl Fuzzy {
    pub fn of(folded: &[u8]) -> Option<Self> {
        let mut pattern = Fuzzy { ascii: [0; 128], others: Vec::new(), last: 0, free: 0, swap: 0, two: false };
        let (mut places, mut letters) = (0, 0);
        for letter in String::from_utf8_lossy(folded).chars().map(u32::from) {
            let alphabet = letter < 0x530 || (0x1E00..=0x1FFF).contains(&letter);
            if !alphabet || places == 64 {
                return None;
            }
            if is_letter(letter) {
                pattern.free |= 1 << places;
                letters += 1;
            }
            if letter < 128 {
                pattern.ascii[letter as usize] |= 1 << places;
            } else if let Some(other) = pattern.others.iter_mut().find(|other| other.0 == letter) {
                other.1 |= 1 << places;
            } else {
                pattern.others.push((letter, 1 << places));
            }
            places += 1;
        }
        if letters < 4 {
            return None;
        }
        pattern.two = letters >= 8;
        pattern.last = 1 << (places - 1);
        pattern.swap = pattern.free & (pattern.free >> 1);
        Some(pattern)
    }

    /// With how many mistakes the word is somewhere in the text (folded UTF-8), or None. It stops at the first
    /// place that needs only one, so 1 can also mean "it is in there exactly, further on".
    pub fn errors(&self, text: &[u8]) -> Option<i32> {
        let (last, free, swap) = (self.last, self.free, self.swap);
        // What is reached before any text: the word's first letters left out (when they are letters).
        let mut r0 = 0u64;
        let mut r1 = 1 & free;
        let mut r2 = r1 | ((r1 << 1) & free);
        let (mut t1, mut t2) = (0u64, 0u64);
        let mut best = None;
        let mut at = 0;
        while at < text.len() {
            let byte = u32::from(text[at]);
            at += 1;
            // `letter` is all ones when this sign of the name may be a mistake, and nothing for a digit.
            let (m, letter) = if byte < 0x80 {
                (self.ascii[byte as usize], if (byte as u8).is_ascii_digit() { 0 } else { u64::MAX })
            } else {
                // The block only holds UTF-8 that the engine wrote itself, so the bytes that follow are there.
                let six = |from: usize| u32::from(text[from]) & 0x3F;
                let sign = if byte < 0xE0 && at < text.len() {
                    at += 1;
                    ((byte & 0x1F) << 6) | six(at - 1)
                } else if byte < 0xF0 && at + 1 < text.len() {
                    at += 2;
                    ((byte & 0x0F) << 12) | (six(at - 2) << 6) | six(at - 1)
                } else if at + 2 < text.len() {
                    at += 3;
                    ((byte & 0x07) << 18) | (six(at - 3) << 12) | (six(at - 2) << 6) | six(at - 1)
                } else {
                    0xFFFD
                };
                let m = self.others.iter().find(|other| other.0 == sign).map_or(0, |other| other.1);
                (m, if is_number(sign) { 0 } else { u64::MAX })
            };
            let s0 = (r0 << 1) | 1; // one more sign may fit after what fitted so far
            let n0 = s0 & m;
            let s1 = (r1 << 1) | 1;
            // fits | a sign too many in the name | a wrong letter | a missing letter | a swapped pair
            let n1 = (s1 & m) | (r0 & letter) | (s0 & free & letter) | (((n0 << 1) | 1) & free) | ((t1 & m) << 1);
            if self.two {
                let s2 = (r2 << 1) | 1;
                let n2 = (s2 & m) | (r1 & letter) | (s1 & free & letter) | (((n1 << 1) | 1) & free) | ((t2 & m) << 1);
                t2 = s1 & (m >> 1) & swap;
                r2 = n2;
            }
            t1 = s0 & (m >> 1) & swap;
            r0 = n0;
            r1 = n1;
            if r0 & last != 0 {
                return Some(0);
            }
            if r1 & last != 0 {
                return Some(1);
            }
            if self.two && r2 & last != 0 {
                best = Some(2);
            }
        }
        best
    }
}

fn new_bits(index: &Index) -> Vec<u64> {
    vec![0; index.count().div_ceil(64) + 1]
}

fn set(bits: &mut [u64], id: i32) {
    bits[id as usize >> 6] |= 1 << (id & 63);
}

fn is_set(bits: &[u64], id: i32) -> bool {
    bits[id as usize >> 6] & (1 << (id & 63)) != 0
}

/// A bit for every entry, for the filters that are about where something lies.
mod place {
    use super::*;

    #[derive(Clone, Copy, PartialEq)]
    enum Fits {
        Holds,
        BeginsWith,
        EndsWith,
        Is,
    }

    fn either(unit: &u16) -> bool {
        *unit == SLASH || *unit == BACK
    }

    fn trimmed(path: &[u16]) -> &[u16] {
        let end = path.iter().rposition(|unit| !either(unit)).map_or(0, |last| last + 1);
        &path[..end]
    }

    /// `in:value`: everything below a folder with that path or name. None lets everything through.
    pub fn inside(index: &Index, value: &[u16]) -> Option<Vec<u64>> {
        let without_end = trimmed(value);
        let exact = index
            .find_path(if without_end.is_empty() { value } else { without_end })
            .or_else(|| index.find_path(value));
        let mut seeds = new_bits(index);
        match exact {
            Some(exact) if index.is_folder(exact) => set(&mut seeds, exact),
            _ => {
                let mut parts = split(value);
                while parts.last().is_some_and(Vec::is_empty) {
                    parts.pop();
                }
                if parts.is_empty() {
                    return None;
                }
                seed(index, &parts, Fits::Is, true, &mut seeds);
            }
        }
        Some(below(index, seeds))
    }

    /// `path:text`, or a typed word with a slash in it: the text is somewhere in the whole path.
    pub fn path_holds(index: &Index, text: &[u16]) -> Option<Vec<u64>> {
        let mut parts = split(text);
        if parts.iter().all(Vec::is_empty) {
            return None;
        }
        let mut seeds = new_bits(index);
        if parts.len() == 1 {
            seed(index, &parts, Fits::Holds, false, &mut seeds);
            // A root is found by the last part of its path only. The text may be further up.
            for (id, path) in index.roots() {
                if find(&root_folded(path), &parts[0]).is_some() {
                    set(&mut seeds, id);
                }
            }
            mark_below(index, &mut seeds);
            return Some(seeds);
        }
        if parts.last().is_some_and(Vec::is_empty) {
            // "docs/": what is in a folder whose name ends like that, not the folder.
            while parts.last().is_some_and(Vec::is_empty) {
                parts.pop();
            }
            seed(index, &parts, if parts.len() == 1 { Fits::EndsWith } else { Fits::Is }, true, &mut seeds);
            return Some(below(index, seeds));
        }
        seed(index, &parts, Fits::BeginsWith, false, &mut seeds);
        mark_below(index, &mut seeds);
        Some(seeds)
    }

    fn split(text: &[u16]) -> Vec<Vec<u8>> {
        text.split(either)
            .map(|part| {
                let mut folded = Vec::new();
                fold::fold(part, &mut folded);
                folded
            })
            .collect()
    }

    fn root_folded(path: &[u16]) -> Vec<u8> {
        let slashes: Vec<u16> = path.iter().map(|&unit| if unit == BACK { SLASH } else { unit }).collect();
        let end = slashes.iter().rposition(|&unit| unit != SLASH).map_or(0, |last| last + 1);
        let mut folded = Vec::new();
        fold::fold(&slashes[..end], &mut folded);
        folded
    }

    /// Marks everything that lies in a marked folder, however deep.
    fn mark_below(index: &Index, bits: &mut [u64]) {
        loop {
            let mut again = false;
            for at in 0..index.count() {
                let parent = index.parent[at];
                if parent < 0 || !is_set(bits, parent) || is_set(bits, at as i32) || index.flags[at] & DELETED != 0 {
                    continue;
                }
                set(bits, at as i32);
                // Only a folder that is marked after what is in it was passed makes another round necessary.
                again |= !index.ordered && index.flags[at] & FOLDER != 0;
            }
            if !again {
                return;
            }
        }
    }

    /// Everything below the seed folders, without the seeds themselves (unless one lies in another).
    fn below(index: &Index, mut seeds: Vec<u64>) -> Vec<u64> {
        mark_below(index, &mut seeds);
        let mut result = new_bits(index);
        for at in 0..index.count() {
            let parent = index.parent[at];
            if parent >= 0 && is_set(&seeds, parent) && index.flags[parent as usize] & FOLDER != 0 {
                set(&mut result, at as i32);
            }
        }
        result
    }

    /// Marks the entries whose name fits the last part and whose folders above fit the parts before it: the same
    /// for those in the middle, "ends with" for the first, because the text may begin inside a name.
    fn seed(index: &Index, parts: &[Vec<u8>], last_fits: Fits, folders_only: bool, seeds: &mut [u64]) {
        let last = &parts[parts.len() - 1];
        if last.is_empty() {
            return;
        }
        let finder = Finder::new(last);
        let at = &index.folded_at;
        let block = &index.folded[..at[index.count()] as usize];
        let (mut entry, mut place) = (0, 0);
        while place < block.len() && entry < index.count() {
            let Some(hit) = finder.find(&block[place..]) else { break };
            entry = locate(at, entry, index.count(), place + hit);
            let flags = index.flags[entry];
            if flags & DELETED == 0 && (!folders_only || flags & FOLDER != 0) {
                let name = index.folded(entry as i32);
                let fits = match last_fits {
                    Fits::Holds => true,
                    Fits::BeginsWith => name.starts_with(last),
                    Fits::EndsWith => name.ends_with(last),
                    Fits::Is => name == last.as_slice(),
                };
                if fits && chain_fits(index, entry as i32, parts, last_fits) {
                    set(seeds, entry as i32);
                }
            }
            entry += 1;
            place = at[entry] as usize;
        }
    }

    fn chain_fits(index: &Index, entry: i32, parts: &[Vec<u8>], last_fits: Fits) -> bool {
        if parts.len() == 1 {
            return true;
        }
        let root = |id: i32| root_folded(index.root_path_of(id).unwrap_or_default());
        if index.flags(entry) & ROOT != 0 {
            // The folders above a root are only in the text of its path.
            let (whole, wanted) = (root(entry), parts.join(&b'/'));
            return if last_fits == Fits::Is { whole.ends_with(&wanted) } else { find(&whole, &wanted).is_some() };
        }
        let mut at = index.parent(entry);
        for k in (0..parts.len() - 1).rev() {
            if at < 0 {
                return false;
            }
            if index.flags(at) & ROOT != 0 {
                return root(at).ends_with(&parts[..=k].join(&b'/'));
            }
            let name = index.folded(at);
            if if k == 0 { !name.ends_with(&parts[k]) } else { name != parts[k].as_slice() } {
                return false;
            }
            at = index.parent(at);
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folded(text: &str) -> Vec<u8> {
        let mut folded = Vec::new();
        fold::fold(&text.encode_utf16().collect::<Vec<_>>(), &mut folded);
        folded
    }

    fn errors(word: &str, name: &str) -> Option<i32> {
        Fuzzy::of(&folded(word)).and_then(|pattern| pattern.errors(&folded(name)))
    }

    #[test]
    fn a_letter_may_be_a_mistake_and_a_digit_never() {
        // It is in there as typed, but one letter earlier it was already there with its last letter missing.
        assert_eq!(errors("readme", "the readme file"), Some(1));
        assert_eq!(errors("photos_2041", "my photos_2041"), Some(0));
        assert_eq!(errors("raedme", "readme.txt"), Some(1));
        assert_eq!(errors("redme", "readme.txt"), Some(1));
        assert_eq!(errors("readmme", "readme.txt"), Some(1));
        assert_eq!(errors("reedme", "readme.txt"), Some(1));
        assert_eq!(errors("readme", "nothing like it"), None);
        // Two mistakes only from eight letters on.
        assert_eq!(errors("raedmi", "readme.txt"), None);
        assert_eq!(errors("dokumantation", "documentation"), Some(2));
        // Three letters are too few for any mistake, and digits do not count as letters.
        assert!(Fuzzy::of(&folded("cat")).is_none() && Fuzzy::of(&folded("ab12")).is_none());
        assert_eq!(errors("invoice2026", "invoice2025"), None);
        assert_eq!(errors("invoice2026", "invioce2026"), Some(1));
        assert_eq!(errors("img_2041", "img_2014"), None);
        // Greek and Cyrillic words can have mistakes, a word in Japanese can not.
        assert_eq!(errors("файлы", "фалйы.txt"), Some(1));
        assert_eq!(errors("файлы", "фуйлю.txt"), None);
        assert_eq!(errors("κειμενο", "κείμνεο"), Some(1));
        assert!(Fuzzy::of(&folded("ファイルです")).is_none());
    }

    #[test]
    fn how_many_mistakes_between_a_word_and_a_name() {
        let cases = [
            ("report", "reprot", Some(1)),
            ("report", "rep-ort", Some(1)), // a sign too many in the name is a mistake, a digit is not
            ("report", "rep1ort", None),
            ("report", "rep0rt", None),
            ("report", "eport", Some(1)),
            ("report1", "eport1", Some(1)),
            ("report1", "report2", None),
            ("report1", "report", None),
            ("report12", "report21", None),
            ("report-a", "report_a", None), // signs of the typed word must be there as typed
            ("1report", "report", None),
            ("1report", "1eport", Some(1)),
            ("documentation", "dokumentatoin", Some(2)),
            ("documentation9", "dokumentatoin9", Some(2)),
            ("documentation9", "dokumentatoin8", None),
            ("documentation", "d0kumentation", None),
        ];
        for (word, name, expected) in cases {
            assert_eq!(errors(word, name), expected, "{word} in {name}");
        }
        // Words that get no mistakes at all: too few letters, whatever else is in them. And very long ones.
        for word in ["2026-03", "IMG_2041", "12345678", "a1b2c3", "cat", "v2024", "がっこう"] {
            assert!(Fuzzy::of(&folded(word)).is_none(), "{word}");
        }
        assert!(Fuzzy::of(&[b'a'; 64]).is_some() && Fuzzy::of(&[b'a'; 65]).is_none());
        assert!(Fuzzy::of(b"cats").is_some_and(|pattern| !pattern.two));
        assert!(Fuzzy::of(b"reports").is_some_and(|pattern| !pattern.two));
        assert!(Fuzzy::of(b"reported").is_some_and(|pattern| pattern.two));
        assert!(Fuzzy::of(&folded("plan2024")).is_some());
    }

    /// The plain textbook way: the fewest changes (a letter wrong, missing, too many, two neighbours swapped) that
    /// make the word one piece of the text.
    #[allow(clippy::needless_range_loop)] // written as the textbook has it
    fn slow(word: &[u8], text: &[u8]) -> usize {
        let distance = |a: &[u8], b: &[u8]| {
            let mut d = vec![vec![0usize; b.len() + 1]; a.len() + 1];
            for i in 0..=a.len() {
                d[i][0] = i;
            }
            for j in 0..=b.len() {
                d[0][j] = j;
            }
            for i in 1..=a.len() {
                for j in 1..=b.len() {
                    let cost = usize::from(a[i - 1] != b[j - 1]);
                    d[i][j] = (d[i - 1][j] + 1).min(d[i][j - 1] + 1).min(d[i - 1][j - 1] + cost);
                    if i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1] {
                        d[i][j] = d[i][j].min(d[i - 2][j - 2] + 1);
                    }
                }
            }
            d[a.len()][b.len()]
        };
        let mut best = usize::MAX;
        for start in 0..=text.len() {
            for end in start..=text.len() {
                best = best.min(distance(word, &text[start..end]));
            }
        }
        best
    }

    #[test]
    fn mistakes_are_counted_as_the_textbook_counts_them() {
        // Made-up words of few letters, so that they are often nearly in the text. The same every time.
        let mut seed = 12345u64;
        let mut next = |below: usize| {
            seed = seed.wrapping_mul(6_364_136_223_846_793_005).wrapping_add(1_442_695_040_888_963_407);
            (seed >> 33) as usize % below
        };
        let mut found = [0, 0, 0, 0];
        for round in 0..4000 {
            let word: Vec<u8> = (0..4 + next(7)).map(|_| b"abcde"[next(5)]).collect();
            let mut text: Vec<u8> = (0..next(16)).map(|_| b"abcde"[next(5)]).collect();
            if round % 2 == 1 {
                // Every second time the word is in the text, with up to three changes made to it.
                let mut inside = word.clone();
                for _ in 0..next(4) {
                    let (at, last) = (next(inside.len()), inside.len() - 1);
                    match next(4) {
                        0 => inside[at] = b"abcde"[next(5)],
                        1 => inside.insert(at, b"abcde"[next(5)]),
                        2 if last > 0 => {
                            inside.remove(at);
                        }
                        _ => inside.swap(at, (at + 1).min(last)),
                    }
                }
                let at = next(text.len() + 1);
                text.splice(at..at, inside);
            }
            let pattern = Fuzzy::of(&word).expect("it has four letters or more");
            let slow = slow(&word, &text);
            let expected = (slow <= if word.len() >= 8 { 2 } else { 1 }).then_some(slow as i32);
            let fast = pattern.errors(&text);
            // It stops at the first place that needs one mistake, even if the word is there exactly further on.
            assert!(
                expected == fast || (expected == Some(0) && fast == Some(1)),
                "{} in {}: the textbook says {expected:?}, the pattern {fast:?}",
                String::from_utf8_lossy(&word),
                String::from_utf8_lossy(&text)
            );
            found[fast.map_or(3, |errors| errors as usize)] += 1;
        }
        // And all of it happened: with one mistake (or none, which often counts as one), with two, and not found.
        assert!(found[1] > 500 && found[2] > 100 && found[3] > 500, "{found:?}");
    }

    #[test]
    fn stars_and_question_marks() {
        let fits = |glob: &str, name: &str| glob_fits(&folded(glob), &folded(name));
        assert!(fits("*.txt", "readme.txt") && fits("re*me.t?t", "readme.txt") && fits("*", "") && fits("**", "a"));
        assert!(!fits("*.txt", "readme.md") && !fits("?", "") && !fits("a?", "a") && !fits("readme", "readme.txt"));
        // One question mark is one letter, however many bytes it takes.
        assert!(fits("?.txt", "я.txt") && fits("??", "日本") && !fits("?", "日本"));
        assert_eq!(longest_literal(b"ab*cdef?g"), b"cdef");
        assert_eq!(longest_literal(b"*"), b"");
    }

    #[test]
    fn where_a_word_begins() {
        let begins = |name: &str, at: usize| is_word_start(&folded(name), Some(name.as_bytes()), at);
        assert!(begins("my file", 3) && begins("my_file", 3) && begins("myFile", 2) && begins("file2", 4));
        assert!(begins("2file", 1) && begins("x", 0));
        assert!(!begins("myfile", 2) && !begins("MYFILE", 2) && !begins("file22", 5));
    }

    fn index(names: &[&str]) -> Index {
        let units = |text: &str| text.encode_utf16().collect::<Vec<_>>();
        let mut index = Index::new(false);
        let root = index.add_root(&units("/made up/root"));
        let mut folders = HashMap::from([(String::new(), root)]);
        for (number, name) in names.iter().enumerate() {
            let (folder, leaf) = name.rsplit_once('/').unwrap_or(("", name));
            let mut parent = root;
            let mut so_far = String::new();
            for part in folder.split('/').filter(|part| !part.is_empty()) {
                so_far = format!("{so_far}/{part}");
                parent =
                    *folders.entry(so_far.clone()).or_insert_with(|| index.add(parent, &units(part), 0, 0, FOLDER));
            }
            index.add(parent, &units(leaf), number as i64 * 10, 1000 - number as i64, 0);
        }
        index
    }

    fn ask(index: &Index, text: &str, sort: Sort, descending: bool, keep: usize) -> (usize, Vec<String>) {
        let terms: Vec<Term> = text
            .split(' ')
            .filter(|word| !word.is_empty())
            .map(|word| {
                let (negated, word) = word.strip_prefix('-').map_or((false, word), |word| (true, word));
                let kind = if word.contains(['*', '?']) {
                    TermKind::Wildcard
                } else if word.contains('/') {
                    TermKind::Path
                } else {
                    TermKind::Word
                };
                Term { text: word.encode_utf16().collect(), kind, negated }
            })
            .collect();
        let query = Query { empty: terms.is_empty(), terms, ..Query::default() };
        let options = Options { sort, descending, typos: true, threads: 3, now: 0, keep };
        let found = search(index, &query, &options, None, &Cache::default(), &|| false).expect("nobody stopped it");
        let name = |&id: &i32| String::from_utf8_lossy(index.folded(id)).into_owned();
        (found.total, found.best.iter().map(name).collect())
    }

    #[test]
    fn the_best_come_first_and_the_rest_are_counted() {
        let index =
            index(&["notes/report.txt", "Report", "old report 2.txt", "my reports/x.txt", "raport.txt", "a/b/c/d.txt"]);
        let (total, best) = ask(&index, "report", Sort::Relevance, false, 10);
        // The whole name, then a name that begins with it, then a word in a name; the folder "my reports" too.
        assert_eq!((total, &best[..2]), (4, &["report".to_owned(), "report.txt".to_owned()][..]));
        // Only the two best are kept, all four are counted.
        assert_eq!(ask(&index, "report", Sort::Relevance, false, 2), (4, best[..2].to_vec()));
        // Nothing holds "raport" but one name, so nothing is looked for with mistakes.
        assert_eq!(ask(&index, "raport", Sort::Relevance, false, 10), (1, vec!["raport.txt".to_owned()]));
        // A mistake is only found when nothing fits as typed.
        assert_eq!(ask(&index, "repotr", Sort::Name, false, 10).0, 4);
        assert_eq!(ask(&index, "txt -report", Sort::Name, false, 10).1, ["d.txt", "raport.txt", "x.txt"]);
        assert_eq!(ask(&index, "*.txt", Sort::Name, true, 2), (5, vec!["x.txt".to_owned(), "report.txt".to_owned()]));
        assert_eq!(ask(&index, "b/c", Sort::Path, false, 10).1, ["c", "d.txt"]);
        assert_eq!(ask(&index, "txt", Sort::Size, true, 1).1, ["d.txt"]);
        assert_eq!(ask(&index, "txt", Sort::Modified, true, 1).1, ["report.txt"]);
        assert_eq!(ask(&index, "", Sort::Name, false, 10), (0, vec![]));
    }

    #[test]
    fn what_fits_equally_well_comes_by_name() {
        let index = index(&["b/beach 16.jpg", "b/beach 03.jpg", "b/beach 11.jpg", "b/beach 07.jpg", "b/beach 02.jpg"]);
        let names = ["beach 02.jpg", "beach 03.jpg", "beach 07.jpg", "beach 11.jpg", "beach 16.jpg"];
        assert_eq!(ask(&index, "beach", Sort::Relevance, false, 10).1, names);
        assert_eq!(ask(&index, "beach", Sort::Relevance, false, 2).1, names[..2]);
    }

    #[test]
    fn many_hits_come_in_the_same_order_however_many_are_kept_and_however_many_threads_look() {
        let names: Vec<String> =
            (0..60_000).map(|at| format!("f{}/d{}/file {at} x{}.dat", at % 7, at % 211, at % 13)).collect();
        let index = index(&names.iter().map(String::as_str).collect::<Vec<_>>());
        for sort in [Sort::Relevance, Sort::Name, Sort::Path, Sort::Size, Sort::Modified] {
            for descending in [false, true] {
                let (total, all) = ask(&index, "file x1", sort, descending, usize::MAX);
                // x1, x10, x11 and x12.
                let fitting = (0..60_000).filter(|at| matches!(at % 13, 1 | 10 | 11 | 12)).count();
                assert_eq!((total, all.len()), (fitting, fitting), "{sort:?}");
                for keep in [1, 50, 4097] {
                    assert_eq!(
                        ask(&index, "file x1", sort, descending, keep),
                        (total, all[..keep].to_vec()),
                        "{sort:?}"
                    );
                }
            }
        }
        // Stopped: nothing, not half.
        let query = Query {
            terms: vec![Term { text: vec![b'f' as u16], kind: TermKind::Word, negated: false }],
            ..Query::default()
        };
        let options = Options { sort: Sort::Relevance, descending: false, typos: true, threads: 4, now: 0, keep: 10 };
        assert!(search(&index, &query, &options, None, &Cache::default(), &|| true).is_none());
    }
}
