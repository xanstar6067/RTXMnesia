"""Import the local Amnesia Steam achievement schema and its public CDN artwork."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import json
from pathlib import Path
import re
import subprocess
from urllib.request import urlopen


ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "UnityProj/UMnesiaRTX/Assets/AmnesiaImported/Resources/HplAchievements"
CDN = "https://shared.fastly.steamstatic.com/community_assets/images/apps/57300/"


def read_schema(data):
    offset = 0

    def string():
        nonlocal offset
        end = data.index(0, offset)
        value = data[offset:end].decode("utf-8")
        offset = end + 1
        return value

    def section():
        nonlocal offset
        values = {}
        while offset < len(data):
            kind = data[offset]
            offset += 1
            if kind in (8, 11):
                return values
            key = string()
            if kind == 0:
                values[key] = section()
            elif kind == 1:
                values[key] = string()
            elif kind == 2:
                values[key] = int.from_bytes(data[offset:offset + 4], "little", signed=True)
                offset += 4
            else:
                raise ValueError(f"Unknown Steam schema value type {kind} for {key}")
        return values

    return section()["57300"]["stats"]["1"]["bits"]


def fetch_icon(filename):
    if not re.fullmatch(r"[a-f0-9]{40}\.jpg", filename):
        raise ValueError(f"Unexpected Steam icon name: {filename!r}")
    path = OUTPUT / filename
    if path.is_file():
        image = path.read_bytes()
        if image.startswith(b"\xff\xd8") and image.endswith(b"\xff\xd9"):
            return
    with urlopen(CDN + filename, timeout=30) as response:
        image = response.read()
    if not image.startswith(b"\xff\xd8") or not image.endswith(b"\xff\xd9"):
        raise ValueError(f"Steam did not return a complete JPEG for {filename}")
    temporary = path.with_suffix(".tmp")
    temporary.write_bytes(image)
    temporary.replace(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("schema", type=Path, help="Steam appcache/stats/UserGameStatsSchema_57300.bin")
    args = parser.parse_args()
    subprocess.run(
        ["git", "check-ignore", "-q", "--", str(OUTPUT.relative_to(ROOT) / "Catalog.json")],
        cwd=ROOT, check=True,
    )
    entries, icons = [], set()
    for bit in read_schema(args.schema.read_bytes()).values():
        display = bit["display"]
        names, descriptions = display["name"], display["desc"]
        languages = {"brazilian": "brazilian_portuguese", "schinese": "chinese"}
        entries.append({
            "id": bit["name"],
            "hidden": bool(display.get("hidden", 0)),
            "icon": Path(display["icon"]).stem,
            "lockedIcon": Path(display["icon_gray"]).stem,
            "texts": [
                {"language": languages.get(key, key), "title": title, "description": descriptions.get(key, "")}
                for key, title in names.items() if key != "token"
            ],
        })
        icons.update((display["icon"], display["icon_gray"]))
    if len(entries) != 18 or len(icons) != 36:
        raise ValueError(f"Expected 18 achievements and 36 icons, found {len(entries)} and {len(icons)}")
    OUTPUT.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(fetch_icon, sorted(icons)))
    catalog = OUTPUT / "Catalog.json"
    temporary = catalog.with_suffix(".tmp")
    temporary.write_text(json.dumps({"entries": entries}, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    temporary.replace(catalog)
    print(f"Imported {len(entries)} achievements and {len(icons)} icons to {OUTPUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
