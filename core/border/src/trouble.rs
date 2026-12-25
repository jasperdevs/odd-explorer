use crate::Answer;
use std::io::{self, ErrorKind};
use std::path::{Path, PathBuf};

pub type Result<T> = std::result::Result<T, Trouble>;

/// What the app has to tell apart. The numbers are the same as in `EngineException.cs`.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(i32)]
pub enum Kind {
    Canceled = 1,
    NotFound = 2,
    NoAccess = 3,
    /// Another program has the file open.
    InUse = 4,
    /// The disk has no room left.
    Full = 5,
    Exists = 6,
    /// A file, or a question, is not what it should be.
    Damaged = 7,
    /// A panic: a bug in the engine.
    Crashed = 8,
    Other = 9,
}

/// Why a function has no answer. The app finds its own words for the kind. The detail is for the log.
#[derive(Debug)]
pub struct Trouble {
    pub kind: Kind,
    pub path: Option<PathBuf>,
    pub detail: String,
}

impl Trouble {
    pub fn new(kind: Kind, detail: impl Into<String>) -> Self {
        Self { kind, path: None, detail: detail.into() }
    }
    pub(crate) fn into_answer(self) -> Answer {
        Answer::new().path(self.path.unwrap_or_default()).text(&self.detail)
    }
}

impl From<&io::Error> for Kind {
    fn from(error: &io::Error) -> Self {
        // Windows: sharing violation and lock violation.
        if cfg!(windows) && matches!(error.raw_os_error(), Some(32 | 33)) {
            return Kind::InUse;
        }
        match error.kind() {
            ErrorKind::NotFound | ErrorKind::NotADirectory => Kind::NotFound,
            ErrorKind::PermissionDenied | ErrorKind::ReadOnlyFilesystem => Kind::NoAccess,
            ErrorKind::ResourceBusy | ErrorKind::ExecutableFileBusy => Kind::InUse,
            ErrorKind::StorageFull | ErrorKind::QuotaExceeded => Kind::Full,
            ErrorKind::AlreadyExists => Kind::Exists,
            ErrorKind::InvalidData | ErrorKind::UnexpectedEof => Kind::Damaged,
            _ => Kind::Other,
        }
    }
}

impl From<io::Error> for Trouble {
    fn from(error: io::Error) -> Self {
        Self::new(Kind::from(&error), error.to_string())
    }
}

/// `File::open(path).at(path)?` also says which file it was.
pub trait At<T> {
    fn at(self, path: &Path) -> Result<T>;
}

impl<T> At<T> for io::Result<T> {
    fn at(self, path: &Path) -> Result<T> {
        self.map_err(|error| Trouble { path: Some(path.into()), ..error.into() })
    }
}
