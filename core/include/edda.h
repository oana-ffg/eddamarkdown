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
    EDDA_CHANGED = 1,   // Another program changed the file. Nothing was written.
    EDDA_NOT_TEXT = 2,  // Not UTF-8, so editing could damage it.
    EDDA_FAILED = 3,
};

typedef struct { uint32_t start, end, kind, a, b, align; } EddaSpan;
typedef struct { uint16_t *data; size_t length; } EddaText;
typedef struct { EddaSpan *spans; size_t count; EddaText strings; } EddaAnalysis;
typedef struct { EddaText text; uint64_t stamp; bool bom; } EddaDocument;

// `out` is set only when these return EDDA_OK. Free it with the matching function, once.
// `error` is set only when they do not. Free it with edda_text_free. Paths are UTF-8.
int32_t edda_analyze(const uint16_t *text, size_t length, EddaAnalysis *out);
void edda_analysis_free(EddaAnalysis analysis);
int32_t edda_read(const char *path, EddaDocument *out, EddaText *error);
// `expected` is the stamp of the last read or write. NULL creates a file that must not exist.
int32_t edda_write(const char *path, const uint16_t *text, size_t length, bool bom,
                   const uint64_t *expected, uint64_t *stamp, EddaText *error);
void edda_text_free(EddaText text);
