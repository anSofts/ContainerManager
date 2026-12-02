#!/usr/bin/env python3
"""Checks that every localizable text of the macOS app has a translation.

Usage: check-translations.py <stringsdata folder> <Localizable.strings> [<keys.txt>]

The folder holds the .stringsdata files written by `swiftc -emit-localized-strings`:
the exact keys (with %@ / %lld placeholders) that SwiftUI and String(localized:) look up.
The translation file is read with plutil. Missing and unused keys are printed; the exit
status is 1 when a key is missing. With a third argument, all keys are written there.
"""
import json
import pathlib
import subprocess
import sys


def extracted_keys(folder: pathlib.Path) -> set[str]:
    keys: set[str] = set()
    for file in folder.rglob("*.stringsdata"):
        data = json.loads(file.read_text(encoding="utf-8"))
        for entry in data.get("tables", {}).get("Localizable", []):
            keys.add(entry["key"])
    return keys


def translated_keys(strings: pathlib.Path) -> dict[str, str]:
    result = subprocess.run(["plutil", "-convert", "json", "-o", "-", str(strings)], capture_output=True, text=True)
    if result.returncode != 0:
        # A file with only a comment has no entries; anything else is a syntax error.
        body = strings.read_text(encoding="utf-8")
        if "=" in body:
            print(result.stderr.strip())
            sys.exit(1)
        return {}
    return json.loads(result.stdout) if result.stdout.strip() else {}


def main() -> int:
    folder, strings = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
    keys = extracted_keys(folder)
    if not keys:
        print("No localizable strings extracted: check the -emit-localized-strings build.")
        return 1
    translations = translated_keys(strings)
    if len(sys.argv) > 3:
        pathlib.Path(sys.argv[3]).write_text("\n".join(sorted(keys)) + "\n", encoding="utf-8")
    missing = sorted(keys - translations.keys())
    unused = sorted(translations.keys() - keys)
    for key in missing:
        print(f"missing: {key!r}")
    for key in unused:
        print(f"unused:  {key!r}")
    print(f"{len(keys)} keys, {len(translations)} translations, {len(missing)} missing, {len(unused)} unused")
    return 1 if missing else 0


if __name__ == "__main__":
    sys.exit(main())
