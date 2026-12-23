#!/usr/bin/env python3
"""Build the release .unitypackage without Unity.

    python tools/pack.py 2.0.1      -> dist/ShoeHeightSync-2.0.1.unitypackage

Only Assets/ShoeHeightSync goes in. The Dev folder (tests, mannequin) stays out.
Every file must have its .meta: the ids in there are what lets a new version replace an old one.
"""
import gzip
import io
import pathlib
import re
import sys
import tarfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
PLUGIN = ROOT / "Assets" / "ShoeHeightSync"


def main() -> None:
    if len(sys.argv) != 2 or not re.fullmatch(r"\d+\.\d+\.\d+", sys.argv[1]):
        sys.exit(__doc__)
    version = sys.argv[1]
    if f"## {version}" not in (ROOT / "CHANGELOG.md").read_text(encoding="utf-8"):
        sys.exit(f"CHANGELOG.md has no entry for {version}")

    items = [PLUGIN, *sorted(p for p in PLUGIN.rglob("*") if p.suffix != ".meta")]
    seen: dict[str, pathlib.Path] = {}
    out = ROOT / "dist" / f"ShoeHeightSync-{version}.unitypackage"
    out.parent.mkdir(exist_ok=True)
    with open(out, "wb") as raw, gzip.GzipFile("", "wb", mtime=0, fileobj=raw) as zipped, tarfile.open(fileobj=zipped, mode="w") as tar:
        def add(name: str, data: bytes) -> None:
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))

        for item in items:
            meta = item.with_name(item.name + ".meta")
            if not meta.exists():
                sys.exit(f"missing {meta.relative_to(ROOT)}: open the project in Unity once to create it")
            guid = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(encoding="utf-8"), re.M)[1]
            if guid in seen:
                sys.exit(f"{item} and {seen[guid]} share an id")
            seen[guid] = item
            if item.is_file():
                add(f"{guid}/asset", item.read_bytes())
            add(f"{guid}/asset.meta", meta.read_bytes())
            add(f"{guid}/pathname", item.relative_to(ROOT).as_posix().encode("utf-8"))
    print(f"{out.relative_to(ROOT)}  {out.stat().st_size} bytes, {len(items)} items")


if __name__ == "__main__":
    main()
