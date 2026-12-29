// C interface of edda-core. Keep it in step with src/ffi.rs and the Kind enum in src/markdown.rs.
// All offsets and lengths count UTF-16 units.
#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

enum {
    EDDA_MARKER = 0,        // Syntax to hide while the caret is on another line.
    EDDA_HEADING = 1,       // a: level, 1 to 6
    EDDA_STRONG = 2,
    EDDA_EMPHASIS = 3,
    EDDA_STRIKETHROUGH = 4,
    EDDA_CODE = 5,
    EDDA_CODE_BLOCK = 6,
    EDDA_QUOTE_MARKER = 7,  // a: nesting depth
    EDDA_LINK = 8,          // destination: strings[a, a + b)
    EDDA_IMAGE = 9,         // destination: strings[a, a + b)
    EDDA_LIST_MARKER = 10,  // a: 1 for a number. b: 1 for a task
    EDDA_TASK = 11,         // a: 1 when checked
    EDDA_RULE = 12,
    EDDA_FRONTMATTER = 13,
    EDDA_TABLE = 14,        // a: rows with the header. b: columns
    EDDA_TABLE_CELL = 15,   // a: row. b: column. align: 0 left, 1 center, 2 right
    EDDA_LINE_BREAK = 16,   // <br>
};

enum {
    EDDA_OK = 0,
    EDDA_CHANGED = 1,   // The file is not the expected one, or exists already. Nothing was written.
    EDDA_NOT_TEXT = 2,  // Not UTF-8, so editing could damage it.
    EDDA_FAILED = 3,
    EDDA_MISSING = 4,   // The file or its folder does not exist.
    // Another program saved at the same moment, and its version is only in the folder that the
    // message names. Show the message until the user has seen it, then read the file again.
    EDDA_RESCUED = 5,
};

typedef struct { uint32_t start, end, kind, a, b, align; } EddaSpan;
typedef struct { uint16_t *data; size_t length; } EddaText;
typedef struct { EddaSpan *spans; size_t count; EddaText strings; } EddaAnalysis;
typedef struct { EddaText text; uint64_t stamp; bool bom; } EddaDocument;

// Text goes in as an aligned, readable buffer of `length` units, which may be NULL when `length`
// is 0. Paths are null-terminated UTF-8. `out`, `stamp` and `error` must be writable; what they
// hold before the call is ignored. Only `expected` may be NULL.
//
// `out` and `stamp` are set only when a function returns EDDA_OK, `error` only when it does not.
// The caller owns what they receive: pass a result to its free function once, unchanged, also when
// it is empty. Buffers may be used from any thread, and the functions keep no state.
int32_t edda_analyze(const uint16_t *text, size_t length, EddaAnalysis *out);
void edda_analysis_free(EddaAnalysis analysis);
int32_t edda_read(const char *path, EddaDocument *out, EddaText *error);
// `expected` is the stamp of the last read or write. NULL creates a file that must not exist.
// Text with a NUL character or half of a surrogate pair is refused.
int32_t edda_write(const char *path, const uint16_t *text, size_t length, bool bom,
                   const uint64_t *expected, uint64_t *stamp, EddaText *error);
void edda_text_free(EddaText text);
#ifdef _WIN32
// Whether the owner of this Ed25519 key signed exactly these bytes. No pointer may be NULL.
bool edda_is_signed(const uint8_t *data, size_t length, const uint8_t signature[64], const uint8_t key[32]);
#endif
