# Add a font or encoding

## Use a font on your PC

1. Find the font in the [supported font list](FONT-SUPPORT.md) or the [full audit](GlyphOrder-Font-Coverage.tsv). Check the face and revision. Several fonts that share a family name have different glyph slots.
2. Obtain the font from its source and install it through Windows. Reopen CorelDRAW. For the browser, also [regenerate the local font configuration](INSTALL.md#browser-setup).
3. Test a small passage with **Ctrl+Shift+V**, then open **Edit Glyph Order Text** and check that the saved Unicode is correct. Try selected-text replacement and an ordinary Unicode passage mixed with the target script.

An ordinary Unicode font can be used when it covers the text. A verified legacy face can use the corresponding encoding. If you own the required source and donor files for a repaired face, use the [local repair tool](FONT-REPAIR.md).

## Add support in the repository

1. **Identify the exact file.** Record its family, Windows registration name, filename, SHA-256, source, and the script it covers. A hash can be calculated on Windows using:

   ```powershell
   certutil -hashfile "C:\path\to\Font.ttf" SHA256
   ```

2. **Verify the format.** Compare a known Unicode sample with text stored using the font's glyph slots. Check combining forms, punctuation, digits, and neighboring scripts.
3. **Reuse or define an encoding.** If the layout matches an existing map, reuse its encoding ID. For a distinct layout, add an entry to [GlyphOrderMappings.js](GlyphOrderMappings.js) under `encodings`. Each rule pairs NFC Unicode input with the exact legacy output. Keep ambiguous reverse mappings documented. Empty outputs deliberately fall back to Unicode. See the [mapping standard](GlyphOrder-Text-Standard.md) for contextual layouts.
4. **Bind the face.** Add a font record to its script in [GlyphFontProfiles.xml](GlyphFontProfiles.xml). A legacy binding needs `family`, `registration`, `file`, `sha256` and `encoding`. Start with `default="false"` while validating. For partial support, specify `verifiedSlots` using four-digit hex code points. The existing two-digit symbol-slot convention means U+F000 plus the slot number. Unicode-only faces normally need coverage configuration instead of a legacy binding.
5. **Record the evidence.** Update affected audit rows, regenerate the support inventory with `python tools/check-mappings.py --write-inventory`, and add a synthetic fixture. Include expected Unicode, expected legacy slots, and unsupported or ambiguous cases.
6. **Run the checks.** Install your checkout and use the [testing guide](TESTING.md). When the checks pass, [submit a PR](CONTRIBUTING.md) with the source, matching font hash, and results.

Keep locally obtained font files out of commits. Include a link to the source and record its terms if you propose distributing a repair.
