"""Check the final release downloads without executing packaged code."""

import hashlib
import json
from pathlib import Path
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]


def validate_release(directory: Path) -> None:
    plugin = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))["version"]
    bridge = (ROOT / "windows-native/version.txt").read_text().strip()
    archive = f"wake-pc-v{plugin}.zip"
    installer = f"wake-pc-sleep-bridge-v{bridge}-setup.exe"
    pairs = {
        archive: "wake-pc-latest.zip",
        installer: "wake-pc-sleep-bridge-latest-setup.exe",
    }
    downloads = set(pairs) | set(pairs.values())
    expected = downloads | {name + ".sha256" for name in downloads}
    actual = {path.name for path in directory.glob("wake-pc-*")}
    if actual != expected:
        raise SystemExit(
            f"Release files missing: {sorted(expected - actual)}. "
            f"Unexpected files: {sorted(actual - expected)}"
        )

    for versioned, latest in pairs.items():
        digest = hashlib.sha256((directory / versioned).read_bytes()).hexdigest()
        if hashlib.sha256((directory / latest).read_bytes()).hexdigest() != digest:
            raise SystemExit(f"{latest} does not match {versioned}")
        for name in (versioned, latest):
            sidecar = (directory / (name + ".sha256")).read_text(encoding="ascii")
            if sidecar != f"{digest}  {name}\n":
                raise SystemExit(f"Incorrect checksum or filename for {name}")

    subprocess.run([
        sys.executable, str(ROOT / "scripts/validate_package.py"), "--static",
        str(directory / archive), str(directory / installer), bridge,
    ], check=True)
    print(f"Validated all eight downloads for plugin {plugin} and companion {bridge}.")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: validate_release.py <release directory>")
    validate_release(Path(sys.argv[1]))
