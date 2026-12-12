"""Run the local Avalonia UI matrix and validate only this run's screenshots."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-restore", action="store_true", help="Reuse previously restored NuGet packages")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    base = root / "artifacts" / "ui-audit"
    base.mkdir(parents=True, exist_ok=True)
    output = Path(tempfile.mkdtemp(prefix="run-", dir=base))
    print(f"UI audit output: {output}", flush=True)
    # Six main-window smoke cases also run in Core. They complete the 150-image scenario matrix.
    command = [
        "dotnet", "test", "Branches.sln", "-c", "Release",
        "--filter", "TestTier=UiAudit|FullyQualifiedName~DesignScenarioTests",
        "--results-directory", str(output), "--logger", "trx;LogFileName=ui.trx",
    ]
    if args.no_restore:
        command.append("--no-restore")
    test = subprocess.run(command, cwd=root, env={**os.environ, "BRANCHES_SCREENSHOT_DIR": str(output)})
    if test.returncode:
        return test.returncode
    return subprocess.run([sys.executable, "scripts/check-ui-artifacts.py", str(output)], cwd=root).returncode


if __name__ == "__main__":
    sys.exit(main())
