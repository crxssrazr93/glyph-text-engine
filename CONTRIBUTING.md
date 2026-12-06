# Contribute a mapping, font profile, or engine fix

## Build and run locally

The mapping check uses Python 3.10 or later. The helper build and CorelDRAW integration tests need an interactive Windows session, 32-bit CorelDRAW X3 with VBA, Windows PowerShell, and the Windows .NET Framework 4.x compiler.

From the checkout on Windows, build and install the helper:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Install-GlyphOrder.ps1
```

A fresh source installation requires importing `GlyphOrderX3.bas` and assigning shortcuts as described in the [setup guide](GlyphOrder-Setup.txt). VBA changes to an existing installation require updating that module in X3's VBA editor, compiling it, and saving the project. If you have a compiled `GlyphOrder.gms`, pass its path as `-MacroProject` to install it and configure available shortcuts. Close X3 before running setup or the regression tests.

Use `tools/Build-WindowsHelper.ps1 -OutputDirectory dist` for a standalone helper build. To test local browser conversions, run `tools/Export-BrowserFontConfig.ps1` after installing the matching source build, then reopen the HTML page. The generated file describes your own installed fonts.

## Add a language or a verified font

1. Identify the script and determine whether the font uses Unicode or a legacy encoding. Record the exact family and registration names, filename, SHA-256, source, and test version. A Unicode-only face normally needs font coverage configuration. A legacy face also needs a verified encoding.
2. Check [GlyphOrderMappings.js](GlyphOrderMappings.js) for a matching existing encoding. If this is a distinct layout, add a version 1 encoding under `encodings` with a unique ID. Supply ordered pairs of NFC Unicode input and exact output glyph slots. A mapping output may be empty to mark a deliberate Unicode fallback. Include representative letters, combining sequences, punctuation, and digits. The engine prefers the longest rule that matches. Multiple Unicode inputs can share a legacy output, so document ambiguous reverse mappings.
3. In [GlyphFontProfiles.xml](GlyphFontProfiles.xml), bind the exact font to its `<script>` with a `<legacy>` record. Set `family`, `registration`, `file`, `sha256`, and `encoding`. Set `default="false"` while validating a new face. If it covers a subset, specify `verifiedSlots` with four-digit hex code points. The existing two-digit symbol-slot convention denotes the Windows U+F000 range. Add or adjust a script's ranges and preferred Unicode families if needed. Use the current contextual Arabic engine as a reference and include shaping changes if the new layout needs different contextual behavior.
4. Add a small synthetic fixture or test case with known Unicode, expected legacy slots, and expected reverse results. Cover mixed text, an unsupported character, ambiguous recovery, and the installed font when applicable. Update the coverage table for affected audited font files and refresh the generated list.
5. Test the mapping in the helper and in CorelDRAW using a face you obtained yourself. Check insertion, selection replacement, save and reopen, font selection, and printing when relevant. Use an install that actually contains your changed mapping and profile before testing.

## Run checks and submit a PR

```text
python tools/check-mappings.py --write-inventory
python tools/check-mappings.py
```

Run the following with CorelDRAW closed on the interactive Windows desktop. The full paste suite's exact legacy cases use verified revisions of Bamini, Kalaham, FMEmanee and FMBindumathi, plus Unicode counterparts Arial, Latha and Iskoola Pota. If a font is absent, the full suite cannot verify that conversion. Install the required faces from your own sources before reporting a full pass.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Run-PasteX3.ps1 -CheckHistory
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Run-PublishPdfX3.ps1 -Fixture path/to/synthetic.cdr
```

Create and save a small mixed-script CDR in X3 for the PDF test. Include Arabic or Hebrew with Latin text and punctuation, and a Glyph Order-managed supplementary character if you are testing its recovery. The runner copies the CDR and checks PDF output, overwrite protection, automation status, and source integrity. Use `-OutputPdf path/to/result.pdf` to inspect it. Use `-MultilineOnly` for the five clipboard fixtures or `-ReportFolder` to inspect paste screenshots and exported output. The public fixtures are synthetic.

When the checks pass, submit a PR with the mapping/profile diff, the fonts and versions used, fixture expectations, Windows/CorelDRAW versions, and test results. Describe any unsupported sequences or ambiguous recoveries. A PR normally needs hashes, source references and test text. Keep locally sourced font binaries and private drawings out of the commit.
