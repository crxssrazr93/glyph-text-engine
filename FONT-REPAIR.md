# Repair fonts you have obtained

The repair tool works from local static TrueType files. It checks the source and donor SHA-256 values, writes to a separate output folder, and keeps the original input files intact.

## Repair and install during setup

Create `font-input` beside the installer and put the original and donor TTFs there. After installing Python and the dependency below, run `Install-GlyphOrder.ps1` with CorelDRAW closed. Setup matches complete built-in recipes by SHA-256 rather than filename. It prompts for Windows permission only when there are fonts to install or upgrade. Unknown files remain in the input folder.

Typing upgrades replace the system registration only for the verified older revision. Setup preserves the older TTF and records its registration in the setup backup. Coverage repairs install under a separate family name and add a local conversion profile. A conflicting font registration is skipped. Use `-SkipFonts` to bypass automatic font repair and installation.

## Use the recipes

1. Install Python 3.10 or later and the font tooling.

   ```text
   python -m pip install -r tools/requirements-fonts.txt
   ```

2. Create `font-input` in the project folder. Run the recipe listing and put the source and donor files you are entitled to use in that folder, with the listed filenames. Check the exact input hashes in [font-recipes.json](tools/font-recipes.json).

   ```text
   python tools/repair-fonts.py --list
   ```

3. Build the matching recipes. The script uses all recipes for which both inputs exist, or the recipes you specify with `--only`. Use a fresh output directory for each run.

   ```text
   python tools/repair-fonts.py --input font-input --output font-output
   ```

The output contains the repaired TrueType fonts and `repair-results.json`, which lists the output hashes and verified recipe slots. Install the resulting TTF files through Windows. Use `--pack` only if you want a separate local archive of the repaired fonts.

The built-in recipes comprise:

- **22 original-font Sinhala coverage recipes.** The verified source slots are retained where the original glyph is usable. Missing or damaged slots are rebuilt from an audited Amalee or DL Manel donor.
- **42 Unicode keyboard upgrades.** These take the exact first-generation X3 compatibility fonts as input, along with the named Unicode donor. They preserve legacy slots and add native typing from the donor. They need the specified intermediate files. A same-name retail font cannot substitute for an intermediate unless its fingerprint matches.

When a result is byte-for-byte identical to the released font, its existing profile already recognizes it. A coverage repair or custom patch normally creates a new family and fingerprint. To enable its legacy encoding, add a tested profile entry using the new family, registration, filename and output hash. Keep `default="false"` during validation. `supported_slots` describes the resulting character map. Use verified mapping evidence when choosing the subset to expose in a profile.

## Define a patch for another font revision

Use a local JSON file containing an array of recipes and pass it through `--recipes`. A `slot-patch` recipe takes one static TrueType source and one donor. Its `slots` object maps each target BMP code point, as hex, to an explicitly verified donor code point. The following is a schematic example. Replace the hashes and slot assignments with values verified from your own fonts.

```json
[
  {
    "id": "my-slot-repair",
    "kind": "slot-patch",
    "source": "Original.ttf",
    "source_sha256": "<sha256>",
    "donor": "Donor.ttf",
    "donor_sha256": "<sha256>",
    "script": "SINHALA",
    "encoding": "SINHALA_AMALEE",
    "family": "Original Local Repair",
    "output": "Original-Local-Repair.ttf",
    "slots": {"005C": "005C"}
  }
]
```

The tool copies the selected donor outlines into the recorded slots. Match glyph shapes and meaning before defining a patch. Inventing an outline from a code point alone can change existing documents. Contextual shape substitutions and malformed font formats may require a dedicated recipe. Verify the output in the font selector, the X3 drawing, and a PDF specimen before using it in production. See [Adding a font](ADDING-FONTS.md) for the profile format and [Testing](TESTING.md) for the checks.

Review the terms of your source and donor fonts before sharing repaired binaries. [SIL’s guide to modified OFL fonts](https://openfontlicense.org/how-to-modify-ofl-fonts/).
