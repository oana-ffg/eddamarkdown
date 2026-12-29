use super::*;

fn run(source: &str) -> (Vec<u16>, Analysis) {
    let text: Vec<u16> = source.encode_utf16().collect();
    let analysis = analyze(&text);
    (text, analysis)
}

/// The source text of every span of one kind.
fn found(source: &str, kind: Kind) -> Vec<String> {
    let (text, analysis) = run(source);
    let spans = analysis.spans.iter().filter(|s| s.kind == kind);
    spans
        .map(|s| String::from_utf16(&text[s.start as usize..s.end as usize]).unwrap())
        .collect()
}

fn links(source: &str) -> Vec<String> {
    let (_, analysis) = run(source);
    let spans = analysis.spans.iter().filter(|s| s.kind == Kind::Link);
    spans
        .map(|s| {
            let start = s.a as usize;
            String::from_utf16(&analysis.strings[start..start + s.b as usize]).unwrap()
        })
        .collect()
}

#[test]
fn hides_inline_syntax() {
    let markers = |source| found(source, Kind::Marker);
    assert_eq!(markers("**bold** and *it*"), ["**", "**", "*", "*"]);
    assert_eq!(markers("~~gone~~"), ["~~", "~~"]);
    assert_eq!(markers("``a ` b``"), ["``", "``"]);
    assert_eq!(markers("[text](https://x.dev)"), ["[", "](https://x.dev)"]);
    assert_eq!(markers("***both***").concat().len(), 6);
    assert!(markers("snake_case_name 2 * 3 * 4").is_empty());
}

#[test]
fn hides_heading_syntax_without_line_breaks() {
    assert_eq!(found("## Two\n\ntext", Kind::Marker), ["## "]);
    assert_eq!(found("## Two\n\ntext", Kind::Heading), ["## Two"]);
    assert_eq!(found("Title\r\n===\r\n", Kind::Marker), ["==="]);
    assert!(found("#", Kind::Marker).is_empty());
}

#[test]
fn counts_utf16_units() {
    assert_eq!(found("🐈 æøå **kat 🐈** x", Kind::Strong), ["**kat 🐈**"]);
    let lone = [0xD83D, b'*'.into(), b'a'.into(), b'*'.into()];
    let spans = analyze(&lone).spans;
    assert_eq!((spans[0].start, spans[0].end), (1, 4));
}

#[test]
fn describes_tables() {
    let source = "| Cat | kg |\n|:--|--:|\n| **Mia** | 4,2 |\n| Bo | |\n\nafter";
    let (_, analysis) = run(source);
    let table = analysis.spans.iter().find(|s| s.kind == Kind::Table);
    assert_eq!(table.map(|s| (s.a, s.b)), Some((3, 2)));
    let cells = ["Cat", "kg", "**Mia**", "4,2", "Bo", ""];
    assert_eq!(found(source, Kind::TableCell), cells);
    let places: Vec<_> = analysis
        .spans
        .iter()
        .filter(|s| s.kind == Kind::TableCell)
        .map(|s| (s.a, s.b, s.align))
        .collect();
    let expected = [
        (0, 0, 0),
        (0, 1, 2),
        (1, 0, 0),
        (1, 1, 2),
        (2, 0, 0),
        (2, 1, 2),
    ];
    assert_eq!(places, expected);
    assert!(!found(source, Kind::Table)[0].ends_with('\n'));
}

#[test]
fn keeps_missing_cells_on_their_row() {
    for end in ["\n", "\r\n"] {
        let source = ["|a|b|", "|-|-|", "|x|", "| y | |", "", "after"].join(end);
        let row = source.find("|x|").unwrap() as u32;
        let (_, analysis) = run(&source);
        let cells = analysis.spans.iter().filter(|s| s.kind == Kind::TableCell);
        let places: Vec<_> = cells.map(|s| (s.start, s.end)).collect();
        assert_eq!(places[2..4], [(row + 1, row + 2), (row + 3, row + 3)]);
        assert_eq!(places.len(), 6);
    }
}

#[test]
fn finds_lists_tasks_and_quotes() {
    let source = "- [x] done\n- [ ] open\n- plain\n\n12. twelve";
    assert_eq!(found(source, Kind::Task), ["[x]", "[ ]"]);
    assert_eq!(found(source, Kind::ListMarker), ["-", "-", "-", "12."]);
    let (_, analysis) = run(source);
    let markers = analysis
        .spans
        .iter()
        .filter(|s| s.kind == Kind::ListMarker)
        .map(|s| (s.a, s.b));
    assert_eq!(
        markers.collect::<Vec<_>>(),
        [(0, 1), (0, 1), (0, 0), (1, 0)]
    );
    let quote = found("> one\n> > two\nlazy", Kind::QuoteMarker);
    assert_eq!(quote, ["> ", "> > "]);
}

#[test]
fn hides_code_fences_but_not_code() {
    let source = "```rust\nlet a = \"**no**\";\n```\n";
    assert_eq!(found(source, Kind::Marker), ["```rust", "```"]);
    assert_eq!(found("```\nunfinished", Kind::Marker), ["```"]);
    assert!(found(source, Kind::Strong).is_empty());
}

#[test]
fn links_plain_addresses() {
    assert_eq!(
        links("See https://a.dev/x_y(z), or (http://b.dev)."),
        ["https://a.dev/x_y(z)", "http://b.dev"]
    );
    assert_eq!(links("[x](https://a.dev) <https://b.dev>").len(), 2);
    assert!(links("`https://a.dev` xhttps://a.dev https://").is_empty());
}

#[test]
fn recognizes_frontmatter_only_at_the_top() {
    assert_eq!(found("---\na: 1\n---\ntext", Kind::Frontmatter).len(), 1);
    assert_eq!(found("text\n\n---\n\nmore", Kind::Rule), ["---"]);
}

fn check(source: &str) {
    let (text, analysis) = run(source);
    for span in &analysis.spans {
        assert!(span.start <= span.end && span.end as usize <= text.len());
        if span.kind == Kind::Marker {
            let hidden = &text[span.start as usize..span.end as usize];
            assert!(!hidden.contains(&(b'\n'.into())), "{span:?} hides a line");
        }
    }
}

/// Every prefix is a document somebody could be in the middle of typing.
#[test]
fn survives_unfinished_documents() {
    let source = "---\na: b\n---\n# T *x*\n> - [ ] a **b\n> ```\n> c\n\n| a | b |\n|--|:-:|\n| `x|y` | [l](u) <br> |\n![i](p.png) [[w|n]] æ🐈\n===\n1) x\n   > y\n";
    for (end, _) in source.char_indices() {
        check(&source[..end]);
    }
    check(source);
    check(&source.replace('\n', "\r\n"));
}

/// Set EDDA_CORPUS to a folder to check real notes. Reports the slowest one.
#[test]
fn survives_a_corpus() {
    let Some(root) = std::env::var_os("EDDA_CORPUS") else {
        return;
    };
    let (mut folders, mut count) = (vec![std::path::PathBuf::from(root)], 0);
    let mut slowest = (std::time::Duration::ZERO, std::path::PathBuf::new());
    while let Some(folder) = folders.pop() {
        for entry in std::fs::read_dir(folder).unwrap() {
            let entry = entry.unwrap();
            let path = entry.path();
            if entry.file_name().to_string_lossy().starts_with('.') {
                continue;
            } else if entry.file_type().unwrap().is_dir() {
                folders.push(path);
            } else if path.extension().is_some_and(|e| e == "md") {
                let source = std::fs::read_to_string(&path).unwrap();
                let started = std::time::Instant::now();
                check(&source);
                slowest = slowest.max((started.elapsed(), path));
                count += 1;
            }
        }
    }
    println!("{count} notes, slowest {slowest:?}");
}
