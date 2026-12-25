use crate::{Kind, Result, Trouble};
use std::ffi::OsString;
use std::path::{Path, PathBuf};

/// Writes a block, one thing after the other. The reader has to take them in the same order.
///
/// Numbers have their low byte first. Text is UTF-8 with its length before it. A path is UTF-16, like in C# and in
/// Windows, so that also names which are not proper text come through whole.
#[derive(Default)]
pub struct Answer(Vec<u8>);

impl Answer {
    pub fn new() -> Self {
        Self::default()
    }
    pub fn yes(mut self, yes: bool) -> Self {
        self.0.push(yes.into());
        self
    }
    pub fn number(mut self, number: i64) -> Self {
        self.0.extend(number.to_le_bytes());
        self
    }
    pub fn decimal(mut self, decimal: f64) -> Self {
        self.0.extend(decimal.to_le_bytes());
        self
    }
    pub fn text(self, text: &str) -> Self {
        self.bytes(text.as_bytes())
    }
    pub fn bytes(self, bytes: &[u8]) -> Self {
        let mut me = self.count(bytes.len());
        me.0.extend_from_slice(bytes);
        me
    }
    pub fn path(self, path: impl AsRef<Path>) -> Self {
        let mut me = self.count(0);
        let start = me.0.len();
        wide(path.as_ref(), &mut me.0);
        let units = u32::try_from((me.0.len() - start) / 2).expect("a path is too long");
        me.0[start - 4..start].copy_from_slice(&units.to_le_bytes());
        me
    }
    /// How many things of a list follow.
    pub fn count(mut self, count: usize) -> Self {
        self.0.extend(u32::try_from(count).expect("a list is too long").to_le_bytes());
        self
    }
    /// A list: how many, then each of them.
    pub fn list<T>(self, things: impl ExactSizeIterator<Item = T>, mut each: impl FnMut(Self, T) -> Self) -> Self {
        let me = self.count(things.len());
        things.fold(me, &mut each)
    }
    pub fn into_bytes(self) -> Vec<u8> {
        self.0
    }
    pub(crate) fn len(&self) -> usize {
        self.0.len()
    }
}

#[cfg(windows)]
fn wide(path: &Path, to: &mut Vec<u8>) {
    use std::os::windows::ffi::OsStrExt;
    to.extend(path.as_os_str().encode_wide().flat_map(u16::to_le_bytes));
}
/// A name that is no proper text gets the same "?" marks here that .NET gives it.
#[cfg(not(windows))]
fn wide(path: &Path, to: &mut Vec<u8>) {
    to.extend(path.to_string_lossy().encode_utf16().flat_map(u16::to_le_bytes));
}

#[cfg(windows)]
fn narrow(units: Vec<u16>) -> OsString {
    std::os::windows::ffi::OsStringExt::from_wide(&units)
}
#[cfg(not(windows))]
fn narrow(units: Vec<u16>) -> OsString {
    String::from_utf16_lossy(&units).into()
}

/// Reads a block that C# wrote.
pub struct Ask<'a>(&'a [u8]);

impl<'a> Ask<'a> {
    pub fn new(bytes: &'a [u8]) -> Self {
        Self(bytes)
    }
    fn take(&mut self, length: usize) -> Result<&'a [u8]> {
        let (taken, rest) = self.0.split_at_checked(length).ok_or_else(|| wrong("shorter"))?;
        self.0 = rest;
        Ok(taken)
    }
    fn array<const N: usize>(&mut self) -> Result<[u8; N]> {
        Ok(self.take(N)?.try_into().expect("take gives that many"))
    }
    pub fn yes(&mut self) -> Result<bool> {
        Ok(self.array::<1>()? != [0])
    }
    pub fn number(&mut self) -> Result<i64> {
        Ok(i64::from_le_bytes(self.array()?))
    }
    pub fn decimal(&mut self) -> Result<f64> {
        Ok(f64::from_le_bytes(self.array()?))
    }
    pub fn text(&mut self) -> Result<&'a str> {
        std::str::from_utf8(self.bytes()?).map_err(|e| Trouble::new(Kind::Damaged, e.to_string()))
    }
    pub fn bytes(&mut self) -> Result<&'a [u8]> {
        let length = self.count()?;
        self.take(length)
    }
    pub fn path(&mut self) -> Result<PathBuf> {
        let length = self.count()?.checked_mul(2).ok_or_else(|| wrong("shorter"))?;
        let units = self.take(length)?.chunks_exact(2).map(|unit| u16::from_le_bytes([unit[0], unit[1]]));
        Ok(narrow(units.collect()).into())
    }
    pub fn count(&mut self) -> Result<usize> {
        Ok(u32::from_le_bytes(self.array()?) as usize)
    }
    pub fn list<T>(&mut self, mut each: impl FnMut(&mut Self) -> Result<T>) -> Result<Vec<T>> {
        // Not all at once: a wrong count must not ask for all memory.
        (0..self.count()?).map(|_| each(self)).collect()
    }
    /// Notices when C# wrote more than the function read, which means that the two don't fit together.
    pub(crate) fn end(&self) -> Result<()> {
        if self.0.is_empty() { Ok(()) } else { Err(wrong("longer")) }
    }
}

fn wrong(how: &str) -> Trouble {
    Trouble::new(Kind::Damaged, format!("the question is {how} than the function expects"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn everything_comes_back() {
        let block = Answer::new()
            .yes(true)
            .number(i64::MIN)
            .decimal(-0.1)
            .text("Größe 🙂\0")
            .bytes(&[0, 255])
            .path("Bilder/süß 🙂.png")
            .list(["a", ""].iter(), |to, text| to.text(text))
            .into_bytes();
        let mut ask = Ask::new(&block);
        assert!(ask.yes().unwrap());
        assert_eq!(ask.number().unwrap(), i64::MIN);
        assert_eq!(ask.decimal().unwrap(), -0.1);
        assert_eq!(ask.text().unwrap(), "Größe 🙂\0");
        assert_eq!(ask.bytes().unwrap(), [0, 255]);
        assert_eq!(ask.path().unwrap(), Path::new("Bilder/süß 🙂.png"));
        assert_eq!(ask.list(|a| a.text()).unwrap(), ["a", ""]);
        ask.end().unwrap();
        for cut in 0..block.len() {
            let mut ask = Ask::new(&block[..cut]);
            let all = (|| {
                let _ = (ask.yes()?, ask.number()?, ask.decimal()?, ask.text()?, ask.bytes()?, ask.path()?);
                ask.list(|a| a.text())
            })();
            assert_eq!(all.unwrap_err().kind, Kind::Damaged);
        }
    }

    #[test]
    fn a_wrong_count_takes_no_memory() {
        assert!(Ask::new(&[255; 8]).list(|a| a.number()).is_err());
        assert!(Ask::new(&[255; 8]).text().is_err());
        assert!(Ask::new(&[255; 8]).path().is_err());
    }

    #[cfg(windows)]
    #[test]
    fn a_name_that_is_no_text_stays_whole() {
        let odd = narrow(vec![0x61, 0xD800, 0x62]);
        let block = Answer::new().path(&odd).into_bytes();
        assert_eq!(Ask::new(&block).path().unwrap(), PathBuf::from(odd));
    }
}
