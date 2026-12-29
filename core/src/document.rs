//! Reads and saves documents without losing bytes or overwriting somebody else's change.
use std::{
    ffi::OsString,
    fmt, fs,
    hash::{DefaultHasher, Hasher},
    io::{self, Write},
    path::{Path, PathBuf},
};

const BOM: &[u8] = b"\xEF\xBB\xBF";

#[derive(Debug, PartialEq, Eq)]
pub struct Document {
    /// Exactly what the file holds, line endings included, without the byte order mark.
    pub text: String,
    pub bom: bool,
    /// Identifies the bytes that were read or written. Pass it back to [`write`].
    pub stamp: u64,
}

#[derive(Debug)]
pub enum FileError {
    /// The file no longer holds what the caller last saw. Nothing was written.
    Changed,
    /// Saving this file could damage it, because it is not UTF-8 text.
    NotText,
    Io(io::Error),
}

impl fmt::Display for FileError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Changed => write!(f, "The file was changed by another program."),
            Self::NotText => write!(f, "The file is not UTF-8 text."),
            Self::Io(error) => error.fmt(f),
        }
    }
}

impl std::error::Error for FileError {}

impl From<io::Error> for FileError {
    fn from(error: io::Error) -> Self {
        Self::Io(error)
    }
}

fn stamp(bytes: &[u8]) -> u64 {
    let mut hasher = DefaultHasher::new();
    hasher.write(bytes);
    hasher.finish()
}

pub fn read(path: &Path) -> Result<Document, FileError> {
    let bytes = fs::read(path)?;
    let stamp = stamp(&bytes);
    let bom = bytes.starts_with(BOM);
    let text = std::str::from_utf8(&bytes[if bom { BOM.len() } else { 0 }..])
        .map_err(|_| FileError::NotText)?;
    if text.contains('\0') {
        return Err(FileError::NotText);
    }
    Ok(Document {
        text: text.to_owned(),
        bom,
        stamp,
    })
}

/// Saves `text` and returns the new stamp. With `expected`, the file must still hold those
/// bytes. Without it, the file must not exist yet. The file is replaced in one step, so a
/// crash leaves either the old or the new version.
pub fn write(path: &Path, text: &str, bom: bool, expected: Option<u64>) -> Result<u64, FileError> {
    let mut bytes = Vec::with_capacity(text.len() + BOM.len());
    if bom {
        bytes.extend_from_slice(BOM);
    }
    bytes.extend_from_slice(text.as_bytes());

    let Some(expected) = expected else {
        let mut file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(path)?;
        file.write_all(&bytes)?;
        file.sync_all()?;
        return Ok(stamp(&bytes));
    };

    // Replace what a link points to, not the link.
    let path = fs::canonicalize(path)?;
    if stamp(&fs::read(&path)?) != expected {
        return Err(FileError::Changed);
    }
    let temporary = temporary_path(&path);
    let saved = prepare(&path, &temporary, &bytes).and_then(|()| {
        // Preparing takes time on slow disks, so look again right before replacing.
        if stamp(&fs::read(&path)?) != expected {
            return Err(FileError::Changed);
        }
        Ok(replace(&temporary, &path)?)
    });
    if let Err(error) = saved {
        return Err(match fs::remove_file(&temporary) {
            Err(cleanup) if cleanup.kind() != io::ErrorKind::NotFound => {
                FileError::Io(io::Error::other(format!(
                    "{error} The temporary file {} is still there: {cleanup}",
                    temporary.display()
                )))
            }
            _ => error,
        });
    }
    Ok(stamp(&bytes))
}

fn temporary_path(path: &Path) -> PathBuf {
    let mut name = OsString::from(".");
    name.push(path.file_name().unwrap_or_default());
    name.push(format!(".edda-{}.tmp", std::process::id()));
    path.with_file_name(name)
}

/// Copies the original first, which keeps its permissions and, on macOS, its Finder tags.
fn prepare(path: &Path, temporary: &Path, bytes: &[u8]) -> Result<(), FileError> {
    fs::copy(path, temporary)?;
    let mut file = fs::OpenOptions::new()
        .write(true)
        .truncate(true)
        .open(temporary)?;
    file.write_all(bytes)?;
    file.sync_all()?;
    Ok(())
}

#[cfg(not(windows))]
fn replace(temporary: &Path, path: &Path) -> io::Result<()> {
    fs::rename(temporary, path)
}

#[cfg(windows)]
fn replace(temporary: &Path, path: &Path) -> io::Result<()> {
    use std::{os::windows::ffi::OsStrExt, ptr};
    let wide = |p: &Path| -> Vec<u16> { p.as_os_str().encode_wide().chain([0]).collect() };
    let (to, from) = (wide(path), wide(temporary));
    // SAFETY: both paths are null-terminated and outlive the call. Null optional arguments are
    // allowed. ReplaceFileW keeps the original's access rules, unlike a rename.
    let done = unsafe {
        windows_sys::Win32::Storage::FileSystem::ReplaceFileW(
            to.as_ptr(),
            from.as_ptr(),
            ptr::null(),
            0,
            ptr::null(),
            ptr::null(),
        )
    };
    if done == 0 {
        Err(io::Error::last_os_error())
    } else {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn keeps_every_byte() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        let original = b"\xEF\xBB\xBFone\r\ntwo\n\n  three \xF0\x9F\x90\x88".to_vec();
        fs::write(&path, &original).unwrap();
        let note = read(&path).unwrap();
        write(&path, &note.text, note.bom, Some(note.stamp)).unwrap();
        assert_eq!(fs::read(&path).unwrap(), original);
        assert_eq!(fs::read_dir(dir.path()).unwrap().count(), 1);
    }

    #[test]
    fn never_overwrites_a_newer_version() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        fs::write(&path, "mine").unwrap();
        let note = read(&path).unwrap();
        fs::write(&path, "theirs").unwrap();
        let result = write(&path, "edited", false, Some(note.stamp));
        assert!(matches!(result, Err(FileError::Changed)));
        assert_eq!(fs::read_to_string(&path).unwrap(), "theirs");
        assert!(write(&path, "new", false, None).is_err());
        assert_eq!(fs::read_to_string(&path).unwrap(), "theirs");
        assert_eq!(fs::read_dir(dir.path()).unwrap().count(), 1);
    }

    #[test]
    fn returned_stamp_allows_the_next_save() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        let first = write(&path, "one", false, None).unwrap();
        let second = write(&path, "two", false, Some(first)).unwrap();
        assert_eq!(read(&path).unwrap().stamp, second);
    }

    #[test]
    fn refuses_files_it_could_damage() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        for bytes in [&b"caf\xE9"[..], b"a\0b"] {
            fs::write(&path, bytes).unwrap();
            assert!(matches!(read(&path), Err(FileError::NotText)));
        }
    }

    #[cfg(unix)]
    #[test]
    fn saves_through_links_and_keeps_permissions() {
        use std::os::unix::fs::{PermissionsExt, symlink};
        let dir = tempfile::tempdir().unwrap();
        let (real, link) = (dir.path().join("real.md"), dir.path().join("link.md"));
        fs::write(&real, "one").unwrap();
        fs::set_permissions(&real, fs::Permissions::from_mode(0o600)).unwrap();
        symlink(&real, &link).unwrap();
        let note = read(&link).unwrap();
        write(&link, "two", false, Some(note.stamp)).unwrap();
        assert!(fs::symlink_metadata(&link).unwrap().is_symlink());
        assert_eq!(fs::read_to_string(&real).unwrap(), "two");
        assert_eq!(
            fs::metadata(&real).unwrap().permissions().mode() & 0o777,
            0o600
        );
    }
}
