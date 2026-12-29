//! The C interface in `include/edda.h`.
use crate::{FileError, Kind, Span, analyze, read, write};
use std::{
    ffi::{CStr, c_char},
    io::ErrorKind,
    panic::{AssertUnwindSafe, catch_unwind},
    path::Path,
    ptr, slice,
};

const OK: i32 = 0;
const CHANGED: i32 = 1;
const NOT_TEXT: i32 = 2;
const FAILED: i32 = 3;
const MISSING: i32 = 4;
const RESCUED: i32 = 5;

/// UTF-16 text owned by this library.
#[repr(C)]
pub struct EddaText {
    data: *mut u16,
    length: usize,
}

#[repr(C)]
pub struct EddaAnalysis {
    spans: *mut Span,
    count: usize,
    strings: EddaText,
}

#[repr(C)]
pub struct EddaDocument {
    text: EddaText,
    stamp: u64,
    bom: bool,
}

fn into_raw<T>(items: Vec<T>) -> (*mut T, usize) {
    let length = items.len();
    (Box::into_raw(items.into_boxed_slice()).cast(), length)
}

/// # Safety
/// `data` and `length` must come from [`into_raw`] and not have been freed.
unsafe fn free_raw<T>(data: *mut T, length: usize) {
    if !data.is_null() {
        // SAFETY: guaranteed by the caller.
        drop(unsafe { Box::from_raw(ptr::slice_from_raw_parts_mut(data, length)) });
    }
}

fn text(value: Vec<u16>) -> EddaText {
    let (data, length) = into_raw(value);
    EddaText { data, length }
}

/// # Safety
/// `data` must be readable for `length` units, or `length` must be 0.
unsafe fn units<'a>(data: *const u16, length: usize) -> &'a [u16] {
    if length == 0 {
        &[]
    } else {
        // SAFETY: guaranteed by the caller.
        unsafe { slice::from_raw_parts(data, length) }
    }
}

/// Runs a file operation. On failure, stores a message for the user in `error`.
///
/// # Safety
/// `path` must be a null-terminated string and `error` must be writable.
unsafe fn file_call(
    path: *const c_char,
    error: *mut EddaText,
    run: impl FnOnce(&Path) -> Result<(), FileError>,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        // SAFETY: guaranteed by the caller.
        let path = unsafe { CStr::from_ptr(path) };
        let path = path
            .to_str()
            .map_err(|e| FileError::Io(std::io::Error::other(e)))?;
        run(Path::new(path))
    }));
    let (status, message) = match result {
        Ok(Ok(())) => return OK,
        Ok(Err(e @ FileError::Changed)) => (CHANGED, e.to_string()),
        Ok(Err(e @ FileError::NotText)) => (NOT_TEXT, e.to_string()),
        Ok(Err(e @ FileError::Rescued(_))) => (RESCUED, e.to_string()),
        Ok(Err(FileError::Io(e))) if e.kind() == ErrorKind::NotFound => (MISSING, e.to_string()),
        Ok(Err(e @ FileError::Io(_))) => (FAILED, e.to_string()),
        Err(_) => (FAILED, "Internal error in edda-core.".to_owned()),
    };
    // SAFETY: guaranteed by the caller.
    unsafe { error.write(text(message.encode_utf16().collect())) };
    status
}

/// # Safety
/// See `include/edda.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_analyze(
    data: *const u16,
    length: usize,
    out: *mut EddaAnalysis,
) -> i32 {
    // SAFETY: the header requires a readable buffer.
    let source = unsafe { units(data, length) };
    let Ok(analysis) = catch_unwind(|| analyze(source)) else {
        return FAILED;
    };
    let (spans, count) = into_raw(analysis.spans);
    let strings = text(analysis.strings);
    // SAFETY: the header requires a writable result.
    unsafe {
        out.write(EddaAnalysis {
            spans,
            count,
            strings,
        });
    }
    OK
}

/// # Safety
/// See `include/edda.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_analysis_free(analysis: EddaAnalysis) {
    // SAFETY: the header requires an unfreed result of `edda_analyze`.
    unsafe {
        free_raw(analysis.spans, analysis.count);
        free_raw(analysis.strings.data, analysis.strings.length);
    }
}

/// # Safety
/// See `include/edda.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_read(
    path: *const c_char,
    out: *mut EddaDocument,
    error: *mut EddaText,
) -> i32 {
    // SAFETY: the header has the same requirements.
    unsafe {
        file_call(path, error, |path| {
            let document = read(path)?;
            out.write(EddaDocument {
                text: text(document.text.encode_utf16().collect()),
                stamp: document.stamp,
                bom: document.bom,
            });
            Ok(())
        })
    }
}

/// # Safety
/// See `include/edda.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_write(
    path: *const c_char,
    data: *const u16,
    length: usize,
    bom: bool,
    expected: *const u64,
    stamp: *mut u64,
    error: *mut EddaText,
) -> i32 {
    // SAFETY: the header has the same requirements.
    unsafe {
        file_call(path, error, |path| {
            // Half of a surrogate pair has no UTF-8 form. Saving it would change the text.
            let content = String::from_utf16(units(data, length)).map_err(|_| {
                FileError::Io(std::io::Error::other(
                    "The text contains half of a character, such as a broken emoji.",
                ))
            })?;
            stamp.write(write(path, &content, bom, expected.as_ref().copied())?);
            Ok(())
        })
    }
}

/// # Safety
/// See `include/edda.h`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_text_free(value: EddaText) {
    // SAFETY: the header requires unfreed text from this library.
    unsafe { free_raw(value.data, value.length) };
}

// The header repeats these layouts by hand.
const _: () = {
    assert!(size_of::<Span>() == 24);
    assert!(size_of::<Kind>() == 4);
    assert!(size_of::<EddaAnalysis>() == 32);
    assert!(size_of::<EddaDocument>() == 32);
};

/// # Safety
/// See `include/edda.h`.
#[cfg(windows)]
#[unsafe(no_mangle)]
pub unsafe extern "C" fn edda_is_signed(
    data: *const u8,
    length: usize,
    signature: *const [u8; 64],
    key: *const [u8; 32],
) -> bool {
    // SAFETY: the header has the same requirements.
    let (data, signature, key) =
        unsafe { (slice::from_raw_parts(data, length), &*signature, &*key) };
    crate::signature::is_signed(data, signature, key)
}
