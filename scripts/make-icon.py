#!/usr/bin/env python3
"""Package app-source.png for every platform (requires: python -m pip install Pillow).

Run from any directory: python scripts/make-icon.py
The source artwork is kept separately so regeneration preserves its design.
"""

import io
from pathlib import Path
import struct

from PIL import Image


ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "Branches.App" / "Assets"
ICONS = ROOT / "packaging" / "icons"
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
ICNS_TYPES = {16: b"icp4", 32: b"icp5", 64: b"icp6", 128: b"ic07",
              256: b"ic08", 512: b"ic09", 1024: b"ic10"}


def main():
    with Image.open(ICONS / "app-source.png") as source:
        source.load()
        if source.width != source.height or source.width < 1024:
            raise ValueError("app-source.png must be square and at least 1024 pixels wide")
        artwork = source.convert("RGBA")

    def png(size):
        frame = artwork.resize((size, size), Image.Resampling.LANCZOS)
        buffer = io.BytesIO()
        frame.save(buffer, format="PNG", optimize=True)
        return buffer.getvalue()

    ASSETS.mkdir(parents=True, exist_ok=True)
    ICONS.mkdir(parents=True, exist_ok=True)
    frames = {size: png(size) for size in sorted(set(ICO_SIZES) | set(ICNS_TYPES))}
    (ASSETS / "app.png").write_bytes(frames[256])
    for size in (128, 256, 512, 1024):
        (ICONS / f"app-{size}.png").write_bytes(frames[size])

    # Explicit small frames keep Windows taskbar, title-bar and tray icons crisp.
    directory = bytearray(struct.pack("<HHH", 0, 1, len(ICO_SIZES)))
    offset = 6 + 16 * len(ICO_SIZES)
    for size in ICO_SIZES:
        data = frames[size]
        directory.extend(struct.pack("<BBBBHHII", size % 256, size % 256,
                                     0, 0, 1, 32, len(data), offset))
        offset += len(data)
    (ASSETS / "app.ico").write_bytes(bytes(directory) + b"".join(frames[s] for s in ICO_SIZES))

    # macOS ICNS contains lossless PNG frames, including 512@2x (ic10).
    entries = b"".join(kind + struct.pack(">I", len(frames[size]) + 8) + frames[size]
                       for size, kind in ICNS_TYPES.items())
    (ICONS / "app.icns").write_bytes(b"icns" + struct.pack(">I", len(entries) + 8) + entries)
    print("Updated application PNG, Windows ICO, Linux PNGs and macOS ICNS.")


if __name__ == "__main__":
    main()
