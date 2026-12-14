#!/usr/bin/env python3
"""Generate the GitHub Pages toolchain table from checked-in source pins."""
import argparse
import json
import re
from pathlib import Path
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "docs/_data/runtime.json"

def package(project, name):
    path = ROOT / "src" / project / f"{project}.csproj"
    return next(node.attrib["Version"] for node in ET.parse(path).iter("PackageReference")
                if node.attrib.get("Include") == name)

def expected():
    sdk = json.loads((ROOT / "global.json").read_text())["sdk"]["version"]
    web = ET.parse(ROOT / "src/Merconiq.Web/Merconiq.Web.csproj")
    db = re.search(r"(?m)^\s*image:\s*(postgres:[\w.-]+)\s*$",
                   (ROOT / "docker-compose.yml").read_text()).group(1)
    return json.dumps({
        "sdk": sdk,
        "target_framework": web.findtext(".//TargetFramework"),
        "csharp": web.findtext(".//LangVersion"),
        "postgres_image": db,
        "ef_core": package("Merconiq.Infrastructure", "Microsoft.EntityFrameworkCore"),
        "npgsql_provider": package("Merconiq.Infrastructure", "Npgsql.EntityFrameworkCore.PostgreSQL"),
        "mudblazor": package("Merconiq.Web", "MudBlazor"),
    }, indent=2) + "\n"

if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--check", action="store_true")
    data = expected()
    if cli.parse_args().check:
        if not OUTPUT.is_file() or OUTPUT.read_text() != data:
            raise SystemExit("Runtime documentation pins changed; run python3 scripts/sync-docs-runtime.py.")
    else:
        OUTPUT.write_text(data)
