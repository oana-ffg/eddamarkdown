//! Reads and saves documents without losing bytes or overwriting somebody else's change.
use std::{
    fmt, fs,
    hash::{DefaultHasher, Hasher},
    io::{self, Write},
    path::Path,
};
use tempfile::TempDir;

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
    /// The file is not what the caller last saw, or exists already. Nothing was written.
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
/// bytes. Without it, the file must not exist yet. The file appears or changes in one step, so
/// a crash leaves either the old or the new version.
pub fn write(path: &Path, text: &str, bom: bool, expected: Option<u64>) -> Result<u64, FileError> {
    if text.contains('\0') {
        // [`read`] would refuse the result.
        return Err(io::Error::other("The text contains a NUL character.").into());
    }
    let mut bytes = Vec::with_capacity(text.len() + BOM.len());
    if bom {
        bytes.extend_from_slice(BOM);
    }
    bytes.extend_from_slice(text.as_bytes());

    // Replace what a link points to, not the link.
    let path = match expected {
        Some(_) => fs::canonicalize(path)?,
        None => path.to_owned(),
    };
    // Everything temporary happens in a new folder of our own, on the same disk.
    let mut work = tempfile::Builder::new()
        .prefix(".edda-")
        .tempdir_in(path.parent().unwrap_or(&path))?;
    let saved = match expected {
        Some(expected) => overwrite(&mut work, &path, &bytes, expected),
        None => create(&work, &path, &bytes),
    };
    let folder = work.path().to_owned();
    match (saved, work.close()) {
        (Ok(()), Ok(())) => Ok(stamp(&bytes)),
        (Err(error), Ok(())) => Err(error),
        (saved, Err(cleanup)) => {
            let outcome = saved.map_or_else(|e| e.to_string(), |()| "The file was saved.".into());
            Err(FileError::Io(io::Error::other(format!(
                "{outcome} The temporary folder {} could not be removed: {cleanup}",
                folder.display()
            ))))
        }
    }
}

fn create(work: &TempDir, path: &Path, bytes: &[u8]) -> Result<(), FileError> {
    let new = work.path().join("new");
    let mut file = fs::File::create_new(&new)?;
    file.write_all(bytes)?;
    file.sync_all()?;
    drop(file);
    match platform::rename_new(&new, path) {
        Err(error) if error.kind() == io::ErrorKind::AlreadyExists => Err(FileError::Changed),
        result => Ok(result?),
    }
}

fn overwrite(
    work: &mut TempDir,
    path: &Path,
    bytes: &[u8],
    expected: u64,
) -> Result<(), FileError> {
    let new = work.path().join("new");
    // Starting from a copy keeps the permissions and, on macOS, the Finder tags.
    fs::copy(path, &new)?;
    let mut file = fs::OpenOptions::new()
        .write(true)
        .truncate(true)
        .open(&new)?;
    file.write_all(bytes)?;
    file.sync_all()?;
    drop(file);
    if stamp(&fs::read(path)?) != expected {
        return Err(FileError::Changed);
    }
    swap_in(work, &new, path, expected)
}

/// Puts `new` at `path`, unless the file that was there turns out not to be the expected one.
fn swap_in(work: &mut TempDir, new: &Path, path: &Path, expected: u64) -> Result<(), FileError> {
    let Some(old) = platform::exchange(new, path, &work.path().join("old"))? else {
        return Ok(());
    };
    if fs::read(&old).is_ok_and(|bytes| stamp(&bytes) == expected) {
        return Ok(());
    }
    // Another program saved after the last look. Its version goes back.
    platform::exchange(&old, path, &work.path().join("mine")).map_err(|error| {
        work.disable_cleanup(true);
        io::Error::other(format!(
            "Another program changed the file at the same moment. Its version is now {}. {error}",
            old.display()
        ))
    })?;
    Err(FileError::Changed)
}

#[cfg(unix)]
mod platform {
    use rustix::{
        fs::{CWD, RenameFlags, renameat_with},
        io::Errno,
    };
    use std::{
        fs, io,
        path::{Path, PathBuf},
    };

    /// Not every file system can do this, for example those of many USB sticks.
    fn is_unsupported(error: Errno) -> bool {
        [Errno::NOTSUP, Errno::OPNOTSUPP, Errno::INVAL, Errno::NOSYS].contains(&error)
    }

    /// Moves a file to a path that must not exist.
    pub fn rename_new(from: &Path, to: &Path) -> io::Result<()> {
        match renameat_with(CWD, from, CWD, to, RenameFlags::NOREPLACE) {
            Err(error) if is_unsupported(error) => {
                fs::File::create_new(to)?;
                fs::rename(from, to)
            }
            result => Ok(result?),
        }
    }

    /// Replaces an existing file. Returns where the replaced one is now, if it still exists.
    pub fn exchange(new: &Path, path: &Path, _aside: &Path) -> io::Result<Option<PathBuf>> {
        match renameat_with(CWD, new, CWD, path, RenameFlags::EXCHANGE) {
            Ok(()) => Ok(Some(new.to_owned())),
            Err(error) if is_unsupported(error) => fs::rename(new, path).map(|()| None),
            Err(error) => Err(error.into()),
        }
    }
}

#[cfg(windows)]
mod platform {
    use std::{
        fs, io,
        os::windows::ffi::OsStrExt,
        path::{Path, PathBuf},
        ptr,
    };
    use windows_sys::Win32::{
        Foundation::ERROR_UNABLE_TO_MOVE_REPLACEMENT_2,
        Storage::FileSystem::{MOVEFILE_WRITE_THROUGH, MoveFileExW, ReplaceFileW},
    };

    fn wide(path: &Path) -> Vec<u16> {
        path.as_os_str().encode_wide().chain([0]).collect()
    }

    /// Moves a file to a path that must not exist.
    pub fn rename_new(from: &Path, to: &Path) -> io::Result<()> {
        let (from, to) = (wide(from), wide(to));
        // SAFETY: both paths are null-terminated and outlive the call.
        match unsafe { MoveFileExW(from.as_ptr(), to.as_ptr(), MOVEFILE_WRITE_THROUGH) } {
            0 => Err(io::Error::last_os_error()),
            _ => Ok(()),
        }
    }

    /// Replaces an existing file, which moves to `aside`. Unlike a rename, this keeps the
    /// original's access rules.
    pub fn exchange(new: &Path, path: &Path, aside: &Path) -> io::Result<Option<PathBuf>> {
        let (to, from, backup) = (wide(path), wide(new), wide(aside));
        // SAFETY: the paths are null-terminated and outlive the call. The last two are reserved.
        let done = unsafe {
            ReplaceFileW(
                to.as_ptr(),
                from.as_ptr(),
                backup.as_ptr(),
                0,
                ptr::null(),
                ptr::null(),
            )
        };
        if done != 0 {
            return Ok(Some(aside.to_owned()));
        }
        let error = io::Error::last_os_error();
        // Only this failure leaves the original at its new place.
        if error.raw_os_error() == Some(ERROR_UNABLE_TO_MOVE_REPLACEMENT_2 as i32) {
            fs::rename(aside, path)?;
        }
        Err(error)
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
        let result = write(&path, "new", false, None);
        assert!(matches!(result, Err(FileError::Changed)));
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
        let note = write(&dir.path().join("new.md"), "a", false, None).unwrap();
        assert!(write(&dir.path().join("new.md"), "a\0", false, Some(note)).is_err());
        assert_eq!(fs::read(dir.path().join("new.md")).unwrap(), b"a");
    }

    #[test]
    fn gives_back_a_version_saved_at_the_last_moment() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        let mut work = tempfile::tempdir_in(dir.path()).unwrap();
        let new = work.path().join("new");
        fs::write(&new, "mine").unwrap();
        fs::write(&path, "theirs").unwrap();
        let result = swap_in(&mut work, &new, &path, stamp(b"original"));
        assert!(matches!(result, Err(FileError::Changed)));
        assert_eq!(fs::read_to_string(&path).unwrap(), "theirs");
        fs::remove_file(&path).unwrap();
        fs::write(&new, "mine").unwrap();
        assert!(swap_in(&mut work, &new, &path, stamp(b"theirs")).is_err());
        assert!(!path.exists());
    }

    #[test]
    fn a_failed_save_leaves_nothing_behind() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("folder.md");
        fs::create_dir(&path).unwrap();
        assert!(write(&path, "text", false, Some(0)).is_err());
        assert!(write(&path, "text", false, None).is_err());
        assert_eq!(fs::read_dir(dir.path()).unwrap().count(), 1);
    }

    /// Set EDDA_FOLDER to a folder on another file system to save there.
    #[test]
    fn saves_on_other_file_systems() {
        let Some(folder) = std::env::var_os("EDDA_FOLDER") else {
            return;
        };
        let dir = tempfile::tempdir_in(folder).unwrap();
        let path = dir.path().join("note.md");
        let first = write(&path, "one", false, None).unwrap();
        let again = write(&path, "new", false, None);
        assert!(matches!(again, Err(FileError::Changed)));
        write(&path, "two", false, Some(first)).unwrap();
        assert_eq!(fs::read_to_string(&path).unwrap(), "two");
        // macOS keeps attributes in a second file where the file system has no place for them.
        let names = fs::read_dir(dir.path())
            .unwrap()
            .map(|e| e.unwrap().file_name());
        let names: Vec<_> = names.filter(|name| name != "._note.md").collect();
        assert_eq!(names, ["note.md"]);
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
