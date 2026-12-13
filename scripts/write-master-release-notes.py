"""Render commit notes for an exact Merconiq master build."""
import argparse
import re
import subprocess
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sha", required=True)
    parser.add_argument("--digest", required=True)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9a-f]{40}", args.sha):
        parser.error("--sha must be a full commit SHA")
    if not re.fullmatch(r"sha256:[0-9a-f]{64}", args.digest):
        parser.error("--digest must be a SHA-256 manifest digest")
    log = subprocess.check_output(
        ["git", "log", "--topo-order", "--format=%H%x09%cs%x09%s", args.sha, "--"],
        encoding="utf-8", errors="replace",
    )
    commits = [line.split("\t", 2) for line in log.split("\n") if line]
    if not commits or commits[0][0] != args.sha:
        raise SystemExit("history does not start at the exact build commit")

    repo = "https://github.com/nirzaf/merconiq"
    image = "ghcr.io/nirzaf/merconiq"
    history = [f"# Complete commit history: {args.sha}", ""]
    for sha, date, subject in commits:
        # Text in a code span cannot create GitHub links, mentions or HTML.
        subject = re.sub(r"[\x00-\x1f\x7f]", " ", subject).replace("`", "'").strip()
        history.append(f"- {date} [`{sha[:12]}`]({repo}/commit/{sha}) — `{subject or '(no subject)'}`")
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "commit-history.md").write_text("\n".join(history) + "\n", encoding="utf-8")
    lines = [
        "Automated prerelease for a verified `master` build. This is a package publication, not a deployment.",
        "", f"Source: [`{args.sha}`]({repo}/commit/{args.sha})",
        f"Package: [GitHub Container Registry]({repo}/pkgs/container/merconiq) (Linux amd64 and arm64)",
        "", "```bash", f"docker pull {image}@{args.digest}", "```", "",
        f"## Commit history ({len(commits)} commits)", "",
        "The attached `commit-history.md` contains every commit reachable from this build, including merges.", "",
    ]
    budget = 100_000 - len("\n".join(lines).encode("utf-8"))
    for entry in history[2:]:
        size = len(entry.encode("utf-8")) + 1
        if size > budget:
            lines.append("\nFurther entries are in the complete history attachment.")
            break
        lines.append(entry)
        budget -= size
    (args.output / "release-notes.md").write_text("\n".join(lines) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
