"""Create a large synthetic repository for performance testing (git fast-import).

Usage: python scripts/make-perf-repo.py <directory> [commits] [branches]
Then: BRANCHES_PERF_REPO=<directory> dotnet test --filter PerformanceTests

The history contains merges (every 50th main commit merges a short side branch), 1,000 branches grouped into folders,
and tags. This is an approximate but realistic workload for the log, graph, and branch tree.
"""
import random
import subprocess
import sys
from pathlib import Path


def main() -> None:
    target = Path(sys.argv[1]).resolve()
    commits = int(sys.argv[2]) if len(sys.argv) > 2 else 100_000
    branches = int(sys.argv[3]) if len(sys.argv) > 3 else 1_000
    target.mkdir(parents=True, exist_ok=True)
    subprocess.run(["git", "init", "-b", "main", str(target)], check=True, capture_output=True)

    rng = random.Random(42)
    authors = [("Dmitry", "dmitry@example.invalid"), ("Борис", "boris@example.invalid"), ("Ann", "ann@example.invalid")]
    base_time = 1_700_000_000
    out: list[bytes] = []
    mark = 0
    main_marks: list[int] = []

    def commit(ref: str, message: str, when: int, file_index: int, merge_mark: int | None = None, from_mark: int | None = None) -> int:
        nonlocal mark
        mark += 1
        name, email = authors[mark % len(authors)]
        content = f"content {mark}\n".encode()
        body = message.encode()
        out.append(f"commit {ref}\nmark :{mark}\nauthor {name} <{email}> {when} +0000\ncommitter {name} <{email}> {when} +0000\n".encode())
        out.append(b"data " + str(len(body)).encode() + b"\n" + body + b"\n")
        if from_mark is not None:
            out.append(f"from :{from_mark}\n".encode())
        if merge_mark is not None:
            out.append(f"merge :{merge_mark}\n".encode())
        out.append(f"M 100644 inline f{file_index % 50}.txt\ndata {len(content)}\n".encode() + content + b"\n")
        return mark

    for i in range(commits):
        when = base_time + i * 60
        if i > 0 and i % 50 == 0:
            side_parent = main_marks[-5]
            side = commit("refs/heads/side", f"side work {i}", when - 30, i + 1, from_mark=side_parent)
            main_marks.append(commit("refs/heads/main", f"Merge side {i}", when, i, merge_mark=side))
        else:
            main_marks.append(commit("refs/heads/main", f"commit {i}: изменение номер {i}", when, i))

    groups = ["feature", "bugfix", "release", "hotfix", "RFS", "experiment"]
    for n in range(branches):
        target_mark = main_marks[rng.randrange(len(main_marks))]
        out.append(f"reset refs/heads/{groups[n % len(groups)]}/team{n % 20}/branch-{n}\nfrom :{target_mark}\n\n".encode())
    for n in range(200):
        target_mark = main_marks[rng.randrange(len(main_marks))]
        out.append(f"reset refs/tags/v{n // 10}.{n % 10}.0\nfrom :{target_mark}\n\n".encode())

    stream = b"".join(out)
    print(f"stream: {len(stream) / 1024 / 1024:.1f} MB, commits: {mark}")
    subprocess.run(["git", "fast-import", "--quiet", "--force"], cwd=target, input=stream, check=True)
    subprocess.run(["git", "checkout", "-f", "main"], cwd=target, check=True, capture_output=True)
    print(f"готово: {target}")


if __name__ == "__main__":
    main()
