//! Reads and saves documents without losing bytes or overwriting somebody else's change.
use std::{
    fmt, fs,
    hash::{DefaultHasher, Hasher},
    io::{self, Write},
    path::Path,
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
    /// The file is not what the caller last saw, or exists already. Nothing was written.
    Changed,
    /// Saving this file could damage it, because it is not UTF-8 text.
    NotText,
    /// Two programs saved at the same moment, and one version is only in the folder that this
    /// message names. The file itself holds one of the others.
    Rescued(String),
    Io(io::Error),
}

impl fmt::Display for FileError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Changed => write!(f, "The file was changed by another program."),
            Self::NotText => write!(f, "The file is not UTF-8 text."),
            Self::Rescued(message) => message.fmt(f),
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
    if expected.is_some() {
        // Find out about missing permission before anything happens on the disk.
        fs::OpenOptions::new().write(true).open(&path)?;
    }
    // Everything temporary happens in a new folder of our own, on the same disk.
    let work = tempfile::Builder::new()
        .prefix(".edda-")
        .tempdir_in(path.parent().unwrap_or(&path))?;
    let saved = match expected {
        Some(expected) => overwrite(work.path(), &path, &bytes, expected),
        None => create(work.path(), &path, &bytes),
    };
    let folder = work.path().display().to_string();
    let outcome = match saved {
        Err(Failure::Rescue(problem)) => {
            let folder = work.keep();
            return Err(FileError::Rescued(format!(
                "{problem} It is in {}.",
                folder.display()
            )));
        }
        Err(Failure::Clean(error)) => Err(error),
        Ok(()) => Ok(stamp(&bytes)),
    };
    match (work.close(), outcome) {
        (Ok(()), outcome) => outcome,
        (Err(cleanup), outcome) => {
            let outcome = outcome.map_or_else(|e| e.to_string(), |_| "The file was saved.".into());
            Err(FileError::Io(io::Error::other(format!(
                "{outcome} The temporary folder {folder} could not be removed: {cleanup}"
            ))))
        }
    }
}

enum Failure {
    /// Nothing changed.
    Clean(FileError),
    /// The temporary folder holds the only copy of another program's version, so it has to stay.
    Rescue(String),
}

impl<E: Into<FileError>> From<E> for Failure {
    fn from(error: E) -> Self {
        Self::Clean(error.into())
    }
}

fn create(work: &Path, path: &Path, bytes: &[u8]) -> Result<(), Failure> {
    let new = work.join("new");
    let mut file = fs::File::create_new(&new)?;
    file.write_all(bytes)?;
    file.sync_all()?;
    drop(file);
    match platform::rename_new(&new, path) {
        Err(error) if error.kind() == io::ErrorKind::AlreadyExists => {
            Err(FileError::Changed.into())
        }
        result => Ok(result?),
    }
}

fn overwrite(work: &Path, path: &Path, bytes: &[u8], expected: u64) -> Result<(), Failure> {
    let new = work.join("new");
    // Starting from a copy keeps the permissions and, on macOS, the Finder tags.
    fs::copy(path, &new)?;
    let mut file = fs::OpenOptions::new()
        .write(true)
        .truncate(true)
        .open(&new)?;
    file.write_all(bytes)?;
    file.sync_all()?;
    drop(file);
    if stamp(&platform::read_finished(path)?) != expected {
        return Err(FileError::Changed.into());
    }
    swap(work, &new, path, stamp(bytes), expected)
}

/// Replaces the file by `new`, which has the stamp `ours`, unless that would lose anything.
fn swap(work: &Path, new: &Path, path: &Path, ours: u64, expected: u64) -> Result<(), Failure> {
    match platform::exchange(new, path, &work.join("old"))? {
        // Another program saved after the last look, or is about to.
        Some(old) if !holds(&old, expected) => put_back(work, &old, path, ours),
        _ => Ok(()),
    }
}

/// Whether a file that was just replaced has this stamp, and will keep it.
fn holds(path: &Path, expected: u64) -> bool {
    platform::read_finished(path).is_ok_and(|bytes| stamp(&bytes) == expected)
}

/// Undoes an exchange: `theirs` replaces our version at `path`, which has the stamp `ours`.
fn put_back(work: &Path, theirs: &Path, path: &Path, ours: u64) -> Result<(), Failure> {
    let rescue = "Another program saved this file at the same moment, and its version could not stay in place.";
    match platform::exchange(theirs, path, &work.join("ours")) {
        Ok(Some(replaced)) if !holds(&replaced, ours) => Err(Failure::Rescue(rescue.into())),
        Ok(_) => Err(FileError::Changed.into()),
        Err(Failure::Clean(error)) => Err(Failure::Rescue(format!("{rescue} {error}"))),
        Err(rescue) => Err(rescue),
    }
}

#[cfg(unix)]
mod platform {
    use super::Failure;
    use rustix::{
        fs::{CWD, RenameFlags, renameat_with},
        io::Errno,
    };
    use std::{
        fs, io,
        path::{Path, PathBuf},
    };

    /// Reads a file. Nothing here can tell whether another program still has it open for writing.
    pub fn read_finished(path: &Path) -> io::Result<Vec<u8>> {
        fs::read(path)
    }

    /// Not every file system can do this, for example those of many USB sticks.
    fn is_unsupported(error: Errno) -> bool {
        [Errno::NOTSUP, Errno::OPNOTSUPP, Errno::INVAL, Errno::NOSYS].contains(&error)
    }

    /// Moves a file to a path that must not exist.
    pub fn rename_new(from: &Path, to: &Path) -> io::Result<()> {
        match renameat_with(CWD, from, CWD, to, RenameFlags::NOREPLACE) {
            Err(error) if is_unsupported(error) => match fs::hard_link(from, to) {
                Err(error) if error.kind() == io::ErrorKind::AlreadyExists => Err(error),
                // Without links either, all that is left is to look first.
                Err(_) if to.try_exists()? => Err(io::ErrorKind::AlreadyExists.into()),
                Err(_) => fs::rename(from, to),
                Ok(()) => Ok(()),
            },
            result => Ok(result?),
        }
    }

    /// Replaces an existing file. Returns where the replaced one is now, if it still exists.
    pub fn exchange(new: &Path, path: &Path, _aside: &Path) -> Result<Option<PathBuf>, Failure> {
        match renameat_with(CWD, new, CWD, path, RenameFlags::EXCHANGE) {
            Ok(()) => Ok(Some(new.to_owned())),
            Err(error) if is_unsupported(error) => {
                fs::rename(new, path)?;
                Ok(None)
            }
            Err(error) => Err(io::Error::from(error).into()),
        }
    }
}

#[cfg(windows)]
mod platform {
    use super::Failure;
    use std::{
        fs,
        io::{self, Read},
        os::windows::{ffi::OsStrExt, fs::OpenOptionsExt},
        path::{Path, PathBuf},
        ptr,
    };
    use windows_sys::Win32::{
        Foundation::ERROR_UNABLE_TO_MOVE_REPLACEMENT_2,
        Storage::FileSystem::{
            FILE_SHARE_DELETE, FILE_SHARE_READ, MOVEFILE_WRITE_THROUGH, MoveFileExW, ReplaceFileW,
        },
    };

    /// Reads a file. Fails if another program has it open for writing, because that program would
    /// go on writing to the same file after it was replaced.
    pub fn read_finished(path: &Path) -> io::Result<Vec<u8>> {
        let mut bytes = Vec::new();
        fs::OpenOptions::new()
            .read(true)
            .share_mode(FILE_SHARE_READ | FILE_SHARE_DELETE)
            .open(path)?
            .read_to_end(&mut bytes)?;
        Ok(bytes)
    }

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
    pub fn exchange(new: &Path, path: &Path, aside: &Path) -> Result<Option<PathBuf>, Failure> {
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
            rename_new(aside, path).map_err(|second| {
                Failure::Rescue(format!(
                    "The file could not be replaced, and could not be put back. {error} {second}"
                ))
            })?;
        }
        Err(error.into())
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

    /// Another program saved between the last look and the exchange, and maybe once more.
    #[test]
    fn gives_back_a_version_saved_at_the_last_moment() {
        for (found, rescued) in [(Some("ours"), false), (Some("third"), true), (None, true)] {
            let dir = tempfile::tempdir().unwrap();
            let work = tempfile::tempdir_in(dir.path()).unwrap();
            let (path, theirs) = (dir.path().join("note.md"), work.path().join("new"));
            fs::write(&theirs, "theirs").unwrap();
            if let Some(found) = found {
                fs::write(&path, found).unwrap();
            }
            let result = put_back(work.path(), &theirs, &path, stamp(b"ours"));
            assert_eq!(matches!(result, Err(Failure::Rescue(_))), rescued);
            if found.is_some() {
                assert_eq!(fs::read_to_string(&path).unwrap(), "theirs");
            }
            if rescued {
                let kept = fs::read_dir(work.path()).unwrap();
                let kept: Vec<_> = kept
                    .map(|entry| fs::read_to_string(entry.unwrap().path()).unwrap())
                    .collect();
                assert_eq!(kept, [found.unwrap_or("theirs")]);
            }
        }
    }

    #[test]
    fn missing_permission_is_noticed_before_touching_the_folder() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        let note = write(&path, "one", false, None).unwrap();
        let folder_time = || fs::metadata(dir.path()).unwrap().modified().unwrap();
        let before = folder_time();
        let mut permissions = fs::metadata(&path).unwrap().permissions();
        permissions.set_readonly(true);
        fs::set_permissions(&path, permissions).unwrap();
        assert!(write(&path, "two", false, Some(note)).is_err());
        assert_eq!(folder_time(), before);
        assert_eq!(fs::read_to_string(&path).unwrap(), "one");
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

    #[cfg(windows)]
    #[test]
    fn waits_for_a_program_that_is_still_writing() {
        let dir = tempfile::tempdir().unwrap();
        let path = dir.path().join("note.md");
        let note = write(&path, "one", false, None).unwrap();
        let mut writer = fs::OpenOptions::new().append(true).open(&path).unwrap();
        assert!(write(&path, "mine", false, Some(note)).is_err());
        writer.write_all(b" and theirs").unwrap();
        drop(writer);
        assert_eq!(fs::read_to_string(&path).unwrap(), "one and theirs");
        let theirs = read(&path).unwrap().stamp;
        write(&path, "mine", false, Some(theirs)).unwrap();
        assert_eq!(fs::read_dir(dir.path()).unwrap().count(), 1);
    }

    /// Between the last look and the exchange, a file with the same text took the place of ours,
    /// and the program that made it is not done with it. Windows does not move such a file back.
    #[cfg(windows)]
    #[test]
    fn keeps_a_file_that_is_still_being_written() {
        let dir = tempfile::tempdir().unwrap();
        let work = tempfile::tempdir_in(dir.path()).unwrap();
        let (path, new) = (dir.path().join("note.md"), work.path().join("new"));
        fs::write(&new, "mine").unwrap();
        let mut writer = fs::File::create_new(&path).unwrap();
        writer.write_all(b"one").unwrap();
        let result = swap(work.path(), &new, &path, stamp(b"mine"), stamp(b"one"));
        assert!(matches!(result, Err(Failure::Rescue(_))));
        writer.write_all(b" and theirs").unwrap();
        drop(writer);
        let kept = fs::read_to_string(work.path().join("old")).unwrap();
        assert_eq!(kept, "one and theirs");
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
