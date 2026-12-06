#!/usr/bin/env python3
"""Build local compatibility fonts from fingerprinted TrueType inputs."""
import argparse
import copy
import hashlib
import json
from pathlib import Path
import re
from struct import error as InvalidFontData
import sys
import xml.etree.ElementTree as ET
from io import BytesIO
from zipfile import ZIP_DEFLATED, ZipFile

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.recordingPen import DecomposingRecordingPen
from fontTools.pens.transformPen import TransformPen
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTFont
from fontTools.ttLib.scaleUpem import scale_upem

HERE = Path(__file__).resolve().parent


def digest(data):
    return hashlib.sha256(data).hexdigest()


def input_path(folder, name):
    if Path(name).name != name or "/" in name or "\\" in name or name in (".", ".."):
        raise ValueError(f"Expected an input filename, got {name!r}")
    return folder / name


def open_font(folder, name, expected):
    data = input_path(folder, name).read_bytes()
    if digest(data) != expected.lower():
        raise ValueError(f"Wrong version of {name} (SHA-256 {digest(data)})")
    font = TTFont(BytesIO(data), recalcTimestamp=False)
    if "glyf" not in font or "fvar" in font:
        font.close()
        raise ValueError(f"{name} must be a static TrueType font")
    return font


def rename(font, family):
    postscript = "".join(c for c in family if c.isascii() and c.isalnum())
    if not postscript:
        raise ValueError("The output family needs an ASCII letter or digit")
    values = {1: family, 2: "Regular", 3: postscript + "-2.000", 4: family,
              5: "Version 2.000", 6: postscript, 16: family, 17: "Regular",
              18: family, 20: postscript, 21: family, 22: "Regular"}
    names = font["name"]
    for entry in list(names.names):
        if entry.nameID in values:
            names.setName(values[entry.nameID], entry.nameID, entry.platformID, entry.platEncID, entry.langID)
    for name_id in (1, 2, 3, 4, 5, 6):
        names.setName(values[name_id], name_id, 3, 1, 1033)


def append_outlines(base, patches, original):
    cmap = dict(base.getBestCmap())
    order = list(base.getGlyphOrder())
    added = {}
    for target, source_name in patches.items():
        if source_name not in added:
            name = f"Legacy{len(added):04X}"
            if name in order:
                raise ValueError(f"The base font already has a glyph called {name}")
            glyph = copy.deepcopy(original["glyf"][source_name])
            if glyph.isComposite():
                glyph, _ = draw_glyph(original, source_name, 1)
            base["glyf"][name] = glyph
            base["hmtx"][name] = original["hmtx"][source_name]
            if "vmtx" in base:
                base["vmtx"][name] = base["vmtx"][cmap[32]]
            order.append(name)
            added[source_name] = name
        cmap[target] = added[source_name]
    base.setGlyphOrder(order)
    for table in base["cmap"].tables:
        if table.isUnicode() and table.format in (4, 12):
            table.cmap = {code: name for code, name in cmap.items() if table.format == 12 or code <= 0xffff}
    if "post" in base:
        base["post"].formatType = 3.0
    for tag in ("DSIG", "STAT"):
        if tag in base:
            del base[tag]
    base["OS/2"].recalcUnicodeRanges(base)
    return cmap


def draw_glyph(font, name, ratio):
    glyph_set = font.getGlyphSet()
    recorded = DecomposingRecordingPen(glyph_set)
    glyph_set[name].draw(recorded)
    target = TTGlyphPen(None)
    recorded.replay(TransformPen(target, (ratio, 0, 0, ratio, 0, 0)))
    return target.glyph(), font["hmtx"][name]


def typing(source, donor, recipe):
    if donor["head"].unitsPerEm != source["head"].unitsPerEm:
        scale_upem(donor, source["head"].unitsPerEm)
    rename(donor, recipe["family"])
    retained = {code: name for code, name in source.getBestCmap().items()
                if recipe["script"] != "ARABIC" or not 0x600 <= code <= 0x8ff}
    cmap = append_outlines(donor, retained, source)
    for field in ("ascent", "descent", "lineGap"):
        setattr(donor["hhea"], field, getattr(source["hhea"], field))
    for field in ("sTypoAscender", "sTypoDescender", "sTypoLineGap", "usWinAscent", "usWinDescent"):
        value = getattr(source["OS/2"], field)
        setattr(donor["OS/2"], field, max(getattr(donor["OS/2"], field), value) if field.startswith("usWin") else value)
    return donor, sorted(c for c in retained if c <= 0xffff and not chr(c).isspace()), sorted(cmap)


def coverage(source, donor, recipe, mappings):
    # These recipes select only original slots verified by the audit.
    encoding = mappings[recipe["encoding"]]
    required = {ord(c) for _, target in encoding["rules"] for c in target if not c.isspace()}
    verified = {int(c, 16) for c in recipe["verified_source_slots"]}
    if not required:
        raise ValueError("Coverage repair requires an encoding with explicit output slots")
    upem = source["head"].unitsPerEm
    glyphs = {".notdef": TTGlyphPen(None).glyph(), "space": TTGlyphPen(None).glyph()}
    metrics = {".notdef": (upem // 2, 0), "space": (upem // 4, 0)}
    cmap = {32: "space", 160: "space"}
    source_cmap, donor_cmap = source.getBestCmap(), donor.getBestCmap()
    for code in sorted(required):
        candidates = [(donor, donor_cmap)]
        if code in verified:
            candidates.insert(0, (source, source_cmap))
        for owner, glyph_cmap in candidates:
            glyph_name = glyph_cmap.get(code)
            if not glyph_name or glyph_name == ".notdef":
                continue
            ratio = upem / owner["head"].unitsPerEm
            try:
                glyph, (width, left) = draw_glyph(owner, glyph_name, ratio)
            except (AssertionError, IndexError, KeyError, ValueError, InvalidFontData):
                continue
            if glyph.numberOfContours > 0:
                break
        else:
            raise ValueError(f"No verified outline available for slot U+{code:04X}")
        name = f"glyph{code:04X}"
        glyphs[name] = glyph
        metrics[name] = (round(width * ratio), round(left * ratio))
        cmap[code] = name
    builder = FontBuilder(upem, isTTF=True)
    builder.setupGlyphOrder(list(glyphs))
    builder.setupCharacterMap(cmap)
    builder.setupGlyf(glyphs)
    builder.setupHorizontalMetrics(metrics)
    builder.setupHorizontalHeader(ascent=source["hhea"].ascent, descent=source["hhea"].descent)
    family = recipe["family"]
    psname = re.sub("[^A-Za-z0-9]", "", family)
    builder.setupNameTable({"familyName": family, "styleName": "Regular", "fullName": family,
                            "psName": psname, "uniqueFontIdentifier": psname})
    # Preserve notices from both inputs in the rebuilt compatibility font.
    for font in (source, donor):
        for name_id in (0, 13, 14):
            value = font["name"].getDebugName(name_id)
            if value:
                prior = builder.font["name"].getDebugName(name_id)
                if value != prior:
                    builder.font["name"].setName("\n".join(filter(None, (prior, value))), name_id, 3, 1, 1033)
    builder.setupOS2()
    builder.setupPost()
    builder.font.recalcTimestamp = False
    builder.font["head"].created = source["head"].created
    builder.font["head"].modified = source["head"].modified
    return builder.font, [], sorted(cmap)


def patch_slots(source, donor, recipe):
    if donor["head"].unitsPerEm != source["head"].unitsPerEm:
        scale_upem(donor, source["head"].unitsPerEm)
    donor_cmap = donor.getBestCmap()
    patches = {}
    for target_hex, donor_hex in recipe["slots"].items():
        target, donor_code = int(target_hex, 16), int(donor_hex, 16)
        if not 0x20 <= target <= 0xffff or 0xd800 <= target <= 0xdfff:
            raise ValueError(f"Invalid BMP target slot U+{target:04X}")
        name = donor_cmap.get(donor_code)
        if not name or name == ".notdef":
            raise ValueError(f"The donor has no glyph at U+{donor_code:04X}")
        glyph, _ = draw_glyph(donor, name, 1)
        if glyph.numberOfContours <= 0:
            raise ValueError(f"The donor glyph at U+{donor_code:04X} is empty")
        patches[target] = name
    if not patches:
        raise ValueError("A slot patch requires at least one explicit assignment")
    if recipe["family"].casefold() == source["name"].getBestFamilyName().casefold():
        raise ValueError("Use a new family name for the repaired copy")
    rename(source, recipe["family"])
    cmap = append_outlines(source, patches, donor)
    for name_id in (0, 13, 14):
        value = donor["name"].getDebugName(name_id)
        prior = source["name"].getDebugName(name_id)
        if value and value != prior:
            source["name"].setName("\n".join(filter(None, (prior, value))), name_id, 3, 1, 1033)
    return source, [], sorted(cmap)


def repair(recipe, inputs, output, mappings):
    with open_font(inputs, recipe["source"], recipe["source_sha256"]) as source, \
            open_font(inputs, recipe["donor"], recipe["donor_sha256"]) as donor:
        source_family = "".join(c for c in (source["name"].getBestFamilyName() or "") if ord(c) >= 0x20)
        if recipe["kind"] == "typing":
            result, keys, slots = typing(source, donor, recipe)
        elif recipe["kind"] == "coverage":
            result, keys, slots = coverage(source, donor, recipe, mappings)
        elif recipe["kind"] == "slot-patch":
            result, keys, slots = patch_slots(source, donor, recipe)
        else:
            raise ValueError(f"Unknown repair kind {recipe['kind']!r}")
        data = BytesIO()
        result.save(data)
    contents = data.getvalue()
    suffix = input_path(output, recipe["output"])
    if suffix.suffix.lower() != ".ttf":
        raise ValueError("Repair output filenames must end in .ttf")
    with suffix.open("xb") as stream:
        stream.write(contents)
    result_hash = digest(contents)
    return {"id": recipe["id"], "file": suffix.name, "family": recipe["family"],
            "script": recipe["script"], "encoding": recipe.get("encoding"),
            "source_family": source_family,
            "sha256": result_hash, "matches_release": result_hash == recipe.get("expected_sha256"),
            "legacy_keys": [f"{code:04X}" for code in keys], "supported_slots": [f"{code:04X}" for code in slots]}


def pack_fonts(output, results):
    catalog = ET.Element("fonts")
    with ZipFile(output / "fonts.zip", "x", ZIP_DEFLATED) as pack:
        for font in results:
            filename = font["file"]
            item = ET.SubElement(catalog, "font", file=filename, label=font["family"], sha256=font["sha256"])
            ET.SubElement(item, "registration", name=font["family"] + " (TrueType)")
            pack.write(output / filename, "fonts/" + filename)
        pack.writestr("GlyphInstallFonts.xml", ET.tostring(catalog, encoding="utf-8", xml_declaration=True))


def prepare_install(output, results, recipes):
    catalog = ET.Element("fonts")
    overlay = ET.Element("profiles")
    shipped = ET.parse(HERE.parent / "GlyphFontProfiles.xml").getroot()
    specs = {recipe["id"]: recipe for recipe in recipes}
    for font in results:
        spec = specs[font["id"]]
        if spec["kind"] == "typing":
            profile = next((node for node in shipped.findall("typing")
                            if node.get("file") == font["file"] and node.get("sha256") == font["sha256"]), None)
            if profile is None:
                print(f"Skipping {font['family']}: repair differs from the verified release", file=sys.stderr)
                continue
            registration = profile.attrib["registration"]
        else:
            registration = font["family"]
            ET.SubElement(
                overlay, "legacy", script=font["script"], family=font["family"],
                registration=registration, file=font["file"], sha256=font["sha256"],
                encoding=font["encoding"], default="false", localRepair="true",
                originalFamily=font["source_family"], verifiedSlots=" ".join(font["supported_slots"])
            )
        asset = ET.SubElement(catalog, "font", file=font["file"], label=font["family"],
                              registration=registration + " (TrueType)", sha256=font["sha256"])
        if spec["kind"] == "typing":
            asset.set("previousFile", spec["source"])
            asset.set("previousSha256", spec["source_sha256"])
    for name, element in (("font-install.xml", catalog), ("font-profiles.xml", overlay)):
        ET.ElementTree(element).write(output / name, encoding="utf-8", xml_declaration=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", type=Path, default=Path("font-input"))
    parser.add_argument("--output", type=Path, default=Path("font-output"))
    parser.add_argument("--recipes", type=Path, default=HERE / "font-recipes.json")
    parser.add_argument("--only", action="append", help="Run one recipe ID. Repeat to select several.")
    parser.add_argument("--list", action="store_true")
    parser.add_argument("--pack", action="store_true", help="Also create a local fonts.zip after successful repairs.")
    parser.add_argument("--prepare-install", action="store_true", help="Scan built-in repairs and write Windows setup plans.")
    args = parser.parse_args()
    try:
        if args.prepare_install and args.recipes.resolve() != (HERE / "font-recipes.json").resolve():
            raise ValueError("Automatic setup uses only the built-in verified recipes")
        recipes = json.loads(args.recipes.read_text(encoding="utf-8"))
        if args.only:
            ids = set(args.only)
            recipes = [item for item in recipes if item["id"] in ids]
            if ids != {item["id"] for item in recipes}:
                raise ValueError("Unknown recipe ID. Run --list to see the available IDs.")
        if args.list:
            for spec in recipes:
                print(f"{spec['id']}\t{spec['source']} + {spec['donor']} -> {spec['output']}")
            return
        if args.input.resolve() == args.output.resolve():
            raise ValueError("Use separate input and output directories")
        mapping = (HERE.parent / "GlyphOrderMappings.js").read_text(encoding="utf-8").strip()
        mappings = json.loads(mapping.split(" = ", 1)[1].removesuffix(";"))["encodings"]
        args.output.mkdir(parents=True, exist_ok=True)
        report = args.output / "repair-results.json"
        if report.exists():
            raise ValueError("Choose a fresh output directory")
        results, failed = [], []
        inputs_by_hash = {}
        if args.prepare_install and args.input.is_dir():
            for path in sorted(args.input.iterdir()):
                if path.is_file() and path.suffix.lower() == ".ttf":
                    inputs_by_hash.setdefault(digest(path.read_bytes()), path.name)
        for spec in recipes:
            resolved = dict(spec)
            if args.prepare_install:
                for key in ("source", "donor"):
                    resolved[key] = inputs_by_hash.get(spec[key + "_sha256"])
            missing = [spec[key] for key in ("source", "donor")
                       if not resolved[key] or not input_path(args.input, resolved[key]).is_file()]
            if missing:
                if args.only:
                    failed.append(f"{spec['id']}: missing {', '.join(missing)}")
                continue
            try:
                result = repair(resolved, args.input, args.output, mappings)
                results.append(result)
                print(f"Built {result['file']} ({result['sha256']})")
            except (OSError, ValueError, KeyError, AssertionError) as error:
                failed.append(f"{spec['id']}: {error}")
        if results:
            report.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
        if args.prepare_install:
            prepare_install(args.output, results, recipes)
            if not results and not failed:
                print("No complete repair recipes in the font input folder. Check source and donor names with --list.")
        for error in failed:
            print(error, file=sys.stderr)
        if failed or (not results and not args.prepare_install):
            parser.exit(1, f"{len(results)} fonts built. Check recipe inputs with --list.\n")
        if args.pack:
            pack_fonts(args.output, results)
    except (OSError, KeyError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
