#!/usr/bin/env bash
set -euo pipefail

python3 scripts/sync-docs-runtime.py --check

test -s _site/index.html
test -s _site/USER_GUIDE.html
test -s _site/assets/css/style.css
grep -q 'USER_GUIDE.html' _site/index.html
grep -Fq 'href="/merconiq/assets/css/style.css?' _site/index.html
if grep -Eq '(href|src)="\.\./' _site/*.html; then
    echo "A rendered top-level page contains a resource path escaping the GitHub Pages project site." >&2
    exit 1
fi

test -s _site/assets/js/docs.js
grep -Fq 'Powered by .NET.' _site/index.html
for page in QUICKSTART FRAMEWORK ERP ARCHITECTURE DEVELOPERS API DEPLOYMENT ROADMAP CONTRIBUTING PARITY_DASHBOARD; do
    test -s "_site/${page}.html"
    grep -Fq "href=\"/merconiq/${page}.html\"" _site/index.html
done

python3 - <<'PY'
from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import unquote, urljoin, urlsplit

root = Path("_site").resolve()
base = "https://example.invalid/merconiq/"
prefix = "/merconiq/"

class Markup(HTMLParser):
    def __init__(self):
        super().__init__()
        self.refs = []
        self.ids = set()

    def handle_starttag(self, tag, attrs):
        values = dict(attrs)
        if values.get("id"):
            self.ids.add(values["id"])
        if tag in {"a", "link", "script", "img"}:
            ref = values.get("href") or values.get("src")
            if ref:
                self.refs.append(ref)

pages = {}
for page in root.rglob("*.html"):
    parser = Markup()
    parser.feed(page.read_text(encoding="utf-8"))
    pages[page.relative_to(root).as_posix()] = parser

issues = []
for page, parser in pages.items():
    for ref in parser.refs:
        original = urlsplit(ref)
        if original.scheme or original.netloc:
            continue
        link = urlsplit(urljoin(base + page, ref))
        path = unquote(link.path)
        if not path.startswith(prefix):
            issues.append(f"{page}: path escapes project site: {ref}")
            continue
        dest = path[len(prefix):]
        if not dest or dest.endswith("/"):
            dest += "index.html"
        if not (root / dest).resolve().is_relative_to(root) or not (root / dest).is_file():
            issues.append(f"{page}: missing generated target: {ref}")
        elif link.fragment and dest in pages and unquote(link.fragment) not in pages[dest].ids:
            issues.append(f"{page}: missing anchor: {ref}")

if issues:
    raise SystemExit("\n".join(sorted(set(issues))))
print(f"Validated local links, assets, and anchors across {len(pages)} rendered pages.")
PY
