"""Update the method index in docs/test-inventory.md from matching Linux Core and full TRX runs."""
import argparse
import re
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / "tests/Branches.Tests"
MARKER = "<!-- generated test inventory -->"
# Match declarations at the indentation used by this project. Nested fixture helpers
# do not introduce a new top-level test class.
DECLARATION = re.compile(
    r"^public (?:(?:sealed|partial|abstract|static) )*class (?P<cls>\w+)"
    r"|^    \[\w*(?:Fact|Theory)\b"
    r"|^    public (?:async )?(?:Task|void) (?P<method>\w+)\s*\("
)


def find_sources():
    sources = {}
    for path in sorted(PROJECT.rglob("*.cs")):
        if {"bin", "obj"}.intersection(path.relative_to(PROJECT).parts):
            continue
        cls = None
        test_attribute = False
        for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
            match = DECLARATION.match(line)
            if not match:
                continue
            if match["cls"]:
                cls = match["cls"]
            elif match["method"]:
                if test_attribute:
                    key = (cls, match["method"])
                    if key in sources:
                        raise ValueError(f"Ambiguous test declaration {key} in {path}")
                    sources[key] = (path, number)
                test_attribute = False
            else:
                test_attribute = True
    return sources


def read_run(path):
    root = ET.parse(path)
    definitions = {}
    for test in root.findall(".//{*}UnitTest"):
        method = test.find("{*}TestMethod")
        definitions[test.get("id")] = (method.get("className").split(".")[-1], method.get("name"))
    cases = {}
    for result in root.findall(".//{*}UnitTestResult"):
        name = result.get("testName")
        if name in cases or result.get("outcome") not in {"Passed", "NotExecuted"}:
            raise ValueError(f"Duplicate or unsuccessful case in {path}: {name}")
        cases[name] = definitions[result.get("testId")], result.get("outcome")
    return cases, root.find(".//{*}Times").get("start")[:10]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("core", type=Path)
    parser.add_argument("full", type=Path)
    args = parser.parse_args()
    core, _ = read_run(args.core)
    full, date = read_run(args.full)
    sources = find_sources()
    methods = {method for method, _ in full.values()}
    if methods != sources.keys():
        raise ValueError(f"Test methods differ between the full run and the source tree: {methods ^ sources.keys()}")
    if not core or not core.keys() < full.keys():
        raise ValueError("Expected a Core run and a full run with additional UiAudit cases")
    counts = defaultdict(Counter)
    for case, (method, outcome) in full.items():
        counts[method]["core" if case in core else "audit"] += 1
        if outcome == "NotExecuted":
            counts[method]["skipped"] += 1

    groups = defaultdict(list)
    for method, (path, number) in sources.items():
        groups[path.parent.name].append((method, path, number))
    lines = [
        f"Срез на {date}. Методов — **{len(methods)}**, файлов с тестами — **{len({p for p, _ in sources.values()})}**. "
        f"Случаев в полном прогоне Linux — **{len(full)}**, из них Core — **{len(core)}**, UiAudit — **{len(full) - len(core)}**.",
        "",
    ]
    for group, tests in sorted(groups.items()):
        total = sum((counts[method] for method, _, _ in tests), Counter())
        lines.extend([
            f"### {group}", "",
            f"Методов — {len(tests)}, случаев Core — {total['core']}, UiAudit — {total['audit']}. "
            f"[Папка с тестами](../tests/Branches.Tests/{group})", "",
            "| Класс | Метод | Core | UiAudit | Пропуск |", "|---|---|---:|---:|---:|",
        ])
        for method, path, number in sorted(tests, key=lambda row: (row[0][0], row[2])):
            cls, name = method
            target = path.relative_to(ROOT).as_posix()
            count = counts[method]
            lines.append(f"| {cls} | [{name}](../{target}#L{number}) | {count['core'] or '—'} "
                         f"| {count['audit'] or '—'} | {count['skipped'] or '—'} |")
        lines.append("")
    inventory = ROOT / "docs/test-inventory.md"
    introduction, marker, _ = inventory.read_text(encoding="utf-8").partition(MARKER)
    if not marker:
        raise ValueError(f"Missing index marker in {inventory}")
    inventory.write_text(introduction + marker + "\n\n" + "\n".join(lines), encoding="utf-8")


if __name__ == "__main__":
    main()
