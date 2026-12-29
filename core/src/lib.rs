//! Markdown analysis and safe file access shared by the macOS and Windows apps.
mod document;
mod ffi;
mod markdown;

pub use document::{Document, FileError, read, write};
pub use markdown::{Analysis, Kind, Span, analyze};
