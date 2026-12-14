"""Require evidence that the full CI invocation exercised PostgreSQL migrations."""

import argparse
from pathlib import Path
import xml.etree.ElementTree as ET

SUITE = "Merconiq.Tests.Integration.ChartOfAccountsPostgreSqlIntegrationTests"
REQUIRED = {
    (SUITE, "Migration_preserves_companies_and_adds_no_default_chart"),
    (SUITE, "Migration_downgrade_serializes_concurrent_account_insert_and_preserves_catalog_and_migration_state"),
}


def verify(path):
    seen = set()
    for report in sorted(path.rglob("*.trx")):
        root = ET.parse(report).getroot()
        tests = {
            entry.attrib["id"]: (method.attrib["className"], method.attrib["name"])
            for entry in root.findall("./{*}TestDefinitions/{*}UnitTest")
            for method in entry.findall("./{*}TestMethod")
        }
        for result in root.findall("./{*}Results/{*}UnitTestResult"):
            key = tests.get(result.get("testId"))
            if key in REQUIRED:
                if result.get("outcome") != "Passed":
                    raise ValueError(f"{key[1]} did not pass in {report.name}")
                seen.add(key)
    if missing := REQUIRED - seen:
        raise ValueError("missing PostgreSQL migration evidence: " + ", ".join(sorted(name for _, name in missing)))
    return len(seen)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    args = parser.parse_args()
    try:
        passed = verify(args.results)
    except (ValueError, KeyError, OSError, ET.ParseError) as error:
        parser.exit(1, f"{error}\n")
    print(f"Required PostgreSQL migration evidence passed: {passed}/{len(REQUIRED)}")


if __name__ == "__main__":
    main()
