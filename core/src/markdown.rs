//! Finds what a live-preview editor has to style, hide or draw. The source text is never
//! changed: every result is a range into it, in UTF-16 units as both platforms count them.
use pulldown_cmark::{
    Alignment, Event, HeadingLevel, Options, Parser, Tag, TagEnd, TextMergeWithOffset,
};
use std::ops::Range;

/// What a [`Span`] covers. The numbers are part of the C interface (`include/edda.h`).
#[repr(u32)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    /// Syntax to hide while the caret is on another line.
    Marker = 0,
    /// `a` is the level, 1 to 6.
    Heading = 1,
    Strong = 2,
    Emphasis = 3,
    Strikethrough = 4,
    Code = 5,
    CodeBlock = 6,
    /// The `>` signs that start a quoted line. `a` is the nesting depth.
    QuoteMarker = 7,
    /// The destination is `strings[a..a + b]`.
    Link = 8,
    /// The destination is `strings[a..a + b]`.
    Image = 9,
    /// A list bullet or number. `a` is 1 for numbers. `b` is 1 for a task, which draws a checkbox.
    ListMarker = 10,
    /// `[ ]` or `[x]`. `a` is 1 when checked.
    Task = 11,
    Rule = 12,
    Frontmatter = 13,
    /// `a` rows, including the header, and `b` columns. Its cells follow it.
    Table = 14,
    /// `a` is the row and `b` the column. The alignment is in `align`.
    TableCell = 15,
    /// `<br>`, the only way to break a line inside a table cell.
    LineBreak = 16,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Span {
    pub start: u32,
    pub end: u32,
    pub kind: Kind,
    pub a: u32,
    pub b: u32,
    /// Table cells only: 0 left, 1 center, 2 right.
    pub align: u32,
}

#[derive(Debug, Default)]
pub struct Analysis {
    pub spans: Vec<Span>,
    pub strings: Vec<u16>,
}

/// Converts byte offsets to UTF-16 offsets. Stores one entry per non-ASCII character.
struct Offsets(Vec<(usize, usize)>);

impl Offsets {
    fn new(text: &str) -> Self {
        let mut saved = 0;
        Self(
            text.char_indices()
                .filter(|(_, c)| !c.is_ascii())
                .map(|(at, c)| {
                    saved += c.len_utf8() - c.len_utf16();
                    (at + c.len_utf8(), saved)
                })
                .collect(),
        )
    }

    fn utf16(&self, byte: usize) -> u32 {
        let index = self.0.partition_point(|(end, _)| *end <= byte);
        let saved = index.checked_sub(1).map_or(0, |i| self.0[i].1);
        (byte - saved) as u32
    }
}

/// An inline element or heading whose syntax is whatever surrounds its children.
struct Open {
    range: Range<usize>,
    content: Option<Range<usize>>,
}

struct Builder<'a> {
    text: &'a str,
    offsets: Offsets,
    out: Analysis,
    open: Vec<Open>,
    links: usize,
    quotes: usize,
    code: bool,
    aligns: Vec<Alignment>,
    table: Option<usize>,
    row: u32,
    /// Where the text of the current row ends.
    row_end: usize,
    column: u32,
}

/// Analyzes a document. Lone surrogates count as one unit, so offsets stay exact.
pub fn analyze(utf16: &[u16]) -> Analysis {
    let text = String::from_utf16_lossy(utf16);
    let options = Options::ENABLE_TABLES
        | Options::ENABLE_STRIKETHROUGH
        | Options::ENABLE_TASKLISTS
        | Options::ENABLE_WIKILINKS
        | Options::ENABLE_YAML_STYLE_METADATA_BLOCKS;
    let mut builder = Builder {
        text: &text,
        offsets: Offsets::new(&text),
        out: Analysis::default(),
        open: Vec::new(),
        links: 0,
        quotes: 0,
        code: false,
        aligns: Vec::new(),
        table: None,
        row: 0,
        row_end: 0,
        column: 0,
    };
    let events = Parser::new_ext(&text, options).into_offset_iter();
    for (event, range) in TextMergeWithOffset::new(events) {
        builder.event(event, range);
    }
    builder.out
}

impl Builder<'_> {
    fn push(&mut self, range: Range<usize>, kind: Kind, a: u32, b: u32) {
        if range.start < range.end {
            self.out.spans.push(Span {
                start: self.offsets.utf16(range.start),
                end: self.offsets.utf16(range.end),
                kind,
                a,
                b,
                align: 0,
            });
        }
    }

    /// Marks syntax line by line, so hiding it never hides a line break.
    fn marker(&mut self, range: Range<usize>) {
        let mut at = range.start;
        for line in self.text[range].split_inclusive('\n') {
            let body = line.trim_end_matches(['\n', '\r']);
            self.push(at..at + body.len(), Kind::Marker, 0, 0);
            at += line.len();
        }
    }

    fn trim_end(&self, range: Range<usize>) -> Range<usize> {
        range.start..range.start + self.text[range.clone()].trim_end().len()
    }

    fn with_string(&mut self, range: Range<usize>, kind: Kind, value: &str) {
        let start = self.out.strings.len();
        self.out.strings.extend(value.encode_utf16());
        let length = self.out.strings.len() - start;
        self.push(range, kind, start as u32, length as u32);
    }

    /// Widens the content of the element being read by one of its children.
    fn child(&mut self, range: &Range<usize>) {
        if let Some(open) = self.open.last_mut() {
            let content = open.content.get_or_insert_with(|| range.clone());
            content.end = content.end.max(range.end);
        }
    }

    fn start_inline(&mut self, range: Range<usize>) {
        self.child(&range);
        self.open.push(Open {
            range,
            content: None,
        });
    }

    fn end_inline(&mut self) {
        let Some(Open { range, content }) = self.open.pop() else {
            return;
        };
        // Without content, hiding the syntax would make the element unreachable.
        if let Some(content) = content {
            self.marker(range.start..content.start);
            self.marker(content.end..range.end);
        }
    }

    fn event(&mut self, event: Event<'_>, range: Range<usize>) {
        match event {
            Event::Start(tag) => self.start(tag, range),
            Event::End(tag) => self.end(tag),
            Event::Text(_) => {
                self.child(&range);
                if !self.code && self.links == 0 {
                    self.bare_links(range);
                }
            }
            Event::Code(_) => {
                self.child(&range);
                let source = &self.text[range.clone()];
                let ticks = source.len() - source.trim_start_matches('`').len();
                self.push(range.clone(), Kind::Code, 0, 0);
                // Inside a wikilink the range can be bare text without backticks.
                if ticks > 0 && ticks * 2 < source.len() {
                    self.marker(range.start..range.start + ticks);
                    self.marker(range.end - ticks..range.end);
                }
            }
            Event::InlineHtml(html) => {
                self.child(&range);
                let tag = html.trim_matches(['<', '>', '/', ' ']);
                if tag.eq_ignore_ascii_case("br") {
                    self.push(range, Kind::LineBreak, 0, 0);
                }
            }
            Event::Rule => {
                let range = self.trim_end(range);
                self.push(range, Kind::Rule, 0, 0);
            }
            Event::TaskListMarker(checked) => {
                if let Some(item) = self
                    .out
                    .spans
                    .iter_mut()
                    .rfind(|s| s.kind == Kind::ListMarker)
                {
                    item.b = 1;
                }
                self.push(range, Kind::Task, checked.into(), 0);
            }
            _ => self.child(&range),
        }
    }

    fn start(&mut self, tag: Tag<'_>, range: Range<usize>) {
        match tag {
            Tag::Heading { level, .. } => {
                let range = self.trim_end(range);
                self.push(range.clone(), Kind::Heading, heading(level), 0);
                self.start_inline(range);
            }
            Tag::Strong => {
                self.push(range.clone(), Kind::Strong, 0, 0);
                self.start_inline(range);
            }
            Tag::Emphasis => {
                self.push(range.clone(), Kind::Emphasis, 0, 0);
                self.start_inline(range);
            }
            Tag::Strikethrough => {
                self.push(range.clone(), Kind::Strikethrough, 0, 0);
                self.start_inline(range);
            }
            Tag::Link { dest_url, .. } => {
                self.links += 1;
                self.with_string(range.clone(), Kind::Link, &dest_url);
                self.start_inline(range);
            }
            Tag::Image { dest_url, .. } => {
                self.links += 1;
                self.with_string(range.clone(), Kind::Image, &dest_url);
                self.start_inline(range);
            }
            Tag::CodeBlock(kind) => {
                self.code = true;
                let range = self.trim_end(range);
                self.push(range.clone(), Kind::CodeBlock, 0, 0);
                if matches!(kind, pulldown_cmark::CodeBlockKind::Fenced(_)) {
                    self.fences(range);
                }
            }
            Tag::BlockQuote(_) => {
                if self.quotes == 0 {
                    self.quote_markers(range);
                }
                self.quotes += 1;
            }
            Tag::Item => self.list_marker(range),
            Tag::MetadataBlock(_) => {
                self.code = true;
                let range = self.trim_end(range);
                self.push(range, Kind::Frontmatter, 0, 0);
            }
            Tag::Table(aligns) => {
                let range = self.trim_end(range);
                self.table = Some(self.out.spans.len());
                self.push(range, Kind::Table, 0, aligns.len() as u32);
                self.aligns = aligns;
                self.row = 0;
            }
            Tag::TableHead | Tag::TableRow => {
                self.column = 0;
                self.row_end = self.trim_end(range).end;
            }
            Tag::TableCell => self.cell(range),
            _ => {}
        }
    }

    fn end(&mut self, tag: TagEnd) {
        match tag {
            TagEnd::Heading(_) | TagEnd::Strong | TagEnd::Emphasis | TagEnd::Strikethrough => {
                self.end_inline();
            }
            TagEnd::Link | TagEnd::Image => {
                self.links -= 1;
                self.end_inline();
            }
            TagEnd::CodeBlock | TagEnd::MetadataBlock(_) => self.code = false,
            TagEnd::BlockQuote(_) => self.quotes -= 1,
            TagEnd::TableHead | TagEnd::TableRow => self.row += 1,
            TagEnd::Table => {
                if let Some(index) = self.table.take() {
                    self.out.spans[index].a = self.row;
                }
            }
            _ => {}
        }
    }

    /// Cells are kept even when empty or missing, so a row always has all its columns.
    fn cell(&mut self, range: Range<usize>) {
        let range = range.start.min(self.row_end)..range.end.min(self.row_end);
        let source = &self.text[range.clone()];
        let start = range.end - source.trim_start().len();
        let end = start + source.trim().len();
        let align = match self.aligns.get(self.column as usize) {
            Some(Alignment::Center) => 1,
            Some(Alignment::Right) => 2,
            _ => 0,
        };
        self.out.spans.push(Span {
            start: self.offsets.utf16(start),
            end: self.offsets.utf16(end),
            kind: Kind::TableCell,
            a: self.row,
            b: self.column,
            align,
        });
        self.column += 1;
    }

    /// Hides the fence lines. An unfinished block has no closing fence yet.
    fn fences(&mut self, range: Range<usize>) {
        let source = &self.text[range.clone()];
        let first = source.lines().next().unwrap_or("");
        self.marker(range.start..range.start + first.len());
        let fence = first.chars().next().unwrap_or('`');
        let length = first.chars().take_while(|c| *c == fence).count();
        let last = source.rsplit('\n').next().unwrap_or("");
        let body = last.trim_start_matches([' ', '\t', '>']);
        if source.len() > first.len() && body.len() >= length && body.chars().all(|c| c == fence) {
            self.marker(range.end - body.len()..range.end);
        }
    }

    fn quote_markers(&mut self, range: Range<usize>) {
        let mut at = range.start;
        for line in self.text[range].split_inclusive('\n') {
            let rest = line.trim_start_matches([' ', '\t', '>']);
            let prefix = &line[..line.len() - rest.len()];
            if let (Some(first), Some(last)) = (prefix.find('>'), prefix.rfind('>')) {
                // One space after the last sign belongs to it; more is the author's indentation.
                let end = last + 1 + usize::from(prefix[last + 1..].starts_with(' '));
                let depth = prefix.matches('>').count() as u32;
                self.push(at + first..at + end, Kind::QuoteMarker, depth, 0);
            }
            at += line.len();
        }
    }

    fn list_marker(&mut self, range: Range<usize>) {
        let source = &self.text[range.clone()];
        let digits = source.len()
            - source
                .trim_start_matches(|c: char| c.is_ascii_digit())
                .len();
        self.push(
            range.start..range.start + digits + 1,
            Kind::ListMarker,
            (digits > 0).into(),
            0,
        );
    }

    /// Makes plain `https://` addresses clickable, as GitHub does.
    fn bare_links(&mut self, range: Range<usize>) {
        let text = self.text;
        let mut at = range.start;
        while let Some(found) = text[at..range.end].find("http") {
            let start = at + found;
            let rest = &text[start..range.end];
            let scheme = ["https://", "http://"]
                .into_iter()
                .find(|s| rest.starts_with(s));
            let in_word = text[..start]
                .chars()
                .next_back()
                .is_some_and(char::is_alphanumeric);
            let Some(scheme) = scheme.filter(|_| !in_word) else {
                at = start + 4;
                continue;
            };
            let end = rest
                .find(|c: char| c.is_whitespace() || matches!(c, '<' | '>' | '|' | '"' | '`'))
                .unwrap_or(rest.len());
            let url = trim_url(&rest[..end]);
            if url.len() > scheme.len() {
                self.with_string(start..start + url.len(), Kind::Link, url);
            }
            at = start + end;
        }
    }
}

/// Drops sentence punctuation after an address, and a `)` that it did not open.
fn trim_url(mut url: &str) -> &str {
    loop {
        let shorter = url.trim_end_matches(['.', ',', ';', ':', '!', '?', '\'', '*', '_', ']']);
        let shorter = match shorter.strip_suffix(')') {
            Some(inner) if shorter.matches(')').count() > shorter.matches('(').count() => inner,
            _ => shorter,
        };
        if shorter.len() == url.len() {
            return url;
        }
        url = shorter;
    }
}

fn heading(level: HeadingLevel) -> u32 {
    level as u32
}

#[cfg(test)]
mod tests;
