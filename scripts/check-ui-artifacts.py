#!/usr/bin/env python3
"""Require the complete design matrix for a local UI audit; zero screenshots must never look like a successful audit."""
from pathlib import Path
import argparse
import itertools
import xml.etree.ElementTree as ET


def expected_files(repo: Path) -> set[str]:
    expected = set()
    for view in (repo / "src/Branches.App/Views").glob("*.axaml"):
        fixed_size = ET.parse(view).getroot().get("CanResize", "").lower() == "false"
        sizes = ("default",) if fixed_size else ("default", "min")
        for density, size in itertools.product(("normal", "compact"), sizes):
            expected.add(f"design/{view.stem}-{density}-{size}.png")
    expected.update(
        f"components/{accent}-{density}-{scale}.png"
        for accent, density, scale in itertools.product(
            ("green", "blue", "teal", "indigo", "orange", "pink"), ("normal", "compact"), ("1", "1.25", "1.5", "2")
        )
    )
    expected.update(
        f"scenarios/main-{language}-{density}-{size}-{mode}.png"
        for language, density, size, mode in itertools.product(
            ("ru", "en", "de", "es", "zh"), ("normal", "compact"),
            ("760x480", "780x500", "1024x640", "1280x720", "1360x780"), ("Branches", "Commit", "Stash")
        )
    )
    return expected


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args()
    expected = expected_files(Path(__file__).resolve().parents[1])
    missing = [name for name in sorted(expected) if not (args.directory / name).is_file()]
    if missing:
        parser.exit(1, "Missing UI evidence:\n" + "\n".join(missing) + "\n")
    invalid = [name for name in expected if not (args.directory / name).read_bytes().startswith(b"\x89PNG\r\n\x1a\n")]
    if invalid:
        parser.exit(1, "Invalid PNG evidence:\n" + "\n".join(sorted(invalid)) + "\n")
    print(f"UI audit evidence: {len(expected)} / {len(expected)} PNGs")


if __name__ == "__main__":
    main()
