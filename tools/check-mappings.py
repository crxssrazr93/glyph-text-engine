#!/usr/bin/env python3
"""Check the shared mapping data and render the font support inventory."""
import argparse
import collections
import csv
import json
from pathlib import Path
import re
import unicodedata
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
FONT_HASH = re.compile(r"[a-f0-9]{64}")
PREFIX = "window.GlyphOrderMappings = "


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate JSON property {key!r}")
        result[key] = value
    return result


def read_mappings():
    text = (ROOT / "GlyphOrderMappings.js").read_text(encoding="utf-8").strip()
    if not text.startswith(PREFIX) or not text.endswith(";"):
        raise ValueError("Expected the versioned JavaScript mapping assignment")
    data = json.loads(text[len(PREFIX):-1], object_pairs_hook=unique_object)
    if data["version"] != 1 or not data["encodings"]:
        raise ValueError("Expected version 1 mappings")
    for name, encoding in data["encodings"].items():
        known = set()
        for source, target in encoding["rules"]:
            if not source or source != unicodedata.normalize("NFC", source) or source in known:
                raise ValueError(f"Empty, duplicate or non-NFC source in {name}: {source!r}")
            if any(0xd800 <= ord(c) <= 0xdfff for c in source + target):
                raise ValueError(f"Invalid Unicode surrogate in {name}")
            known.add(source)
        if "contextual" in encoding:
            for source, forms in encoding["contextual"].items():
                if not source or len(forms) != 4 or any(not isinstance(value, str) for value in forms):
                    raise ValueError(f"Invalid contextual forms in {name}: {source!r}")
        elif not known:
            raise ValueError(f"Empty encoding {name}")
    return data["encodings"]


def inventory(encodings):
    profiles = ET.parse(ROOT / "GlyphFontProfiles.xml").getroot()
    records = collections.defaultdict(list)
    with (ROOT / "GlyphOrder-Font-Coverage.tsv").open(encoding="utf-8", newline="") as stream:
        packed = {row["ZIP file"].casefold(): row["SHA-256"].lower()
                  for row in csv.DictReader(stream, delimiter="\t")}
    for script in profiles.findall("script"):
        script_id = script.attrib["id"]
        for kind in ("legacy", "native"):
            for face in script.findall(kind):
                encoding = face.get("encoding", script_id) if kind == "legacy" else "Native Unicode"
                if kind == "legacy" and encoding not in encodings:
                    raise ValueError(f"Unknown encoding {encoding} for {face.get('family')}")
                records[encoding].append(face)
    records["Native keyboard typing"].extend(profiles.findall("typing"))
    for faces in records.values():
        for face in faces:
            if not FONT_HASH.fullmatch(face.get("sha256", "")):
                raise ValueError(f"Invalid fingerprint for {face.get('family')}")
    return records, packed


def markdown(records, packed):
    output = ["# Mapped and repaired font support", "",
              "Generated from the font profiles. The file fingerprint identifies the verified revision.",
              "**Private pack** indicates an exact match in the separate 1,100-file local font inventory.",
              "**Separate source** identifies a known revision whose bytes are absent from that pack.",
              "A face can appear under conversion and native typing.", ""]
    for encoding, faces in records.items():
        output += [f"## {encoding}", "",
                   "| Face | Verified filename | Replaces | Availability |",
                   "| --- | --- | --- | --- |"]
        for face in sorted(faces, key=lambda item: (item.attrib["family"].casefold(), item.attrib["file"])):
            filename = face.attrib["file"]
            availability = ("Private pack" if packed.get(filename.casefold()) == face.get("sha256") else "Separate source")
            row = [face.attrib["family"], filename, face.get("originalFamily", ""), availability]
            output.append("| " + " | ".join(value.replace("|", "\\|") for value in row) + " |")
        output.append("")
    output += ["The [full font audit](GlyphOrder-Font-Coverage.tsv) includes font hashes,",
               "files without a verified legacy map, and notes on keyboard and glyph coverage.", ""]
    return "\n".join(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--write-inventory", action="store_true")
    args = parser.parse_args()
    encodings = read_mappings()
    records, packed = inventory(encodings)
    report = ROOT / "FONT-SUPPORT.md"
    expected = markdown(records, packed)
    if args.write_inventory:
        report.write_text(expected, encoding="utf-8")
    elif report.read_text(encoding="utf-8") != expected:
        raise SystemExit("Font inventory changed. Run tools/check-mappings.py --write-inventory.")
    print(f"Checked {len(encodings)} encodings and {sum(map(len, records.values()))} font profile records.")


if __name__ == "__main__":
    main()
