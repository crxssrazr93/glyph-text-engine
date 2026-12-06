# Test Glyph Text Engine

## Mapping checks

From the checkout on any platform with Python 3.10 or later:

```text
python tools/check-mappings.py
```

This validates the shared encoding data and checks that the generated list agrees with the XML profiles. GitHub runs it for pushes and pull requests. After changing fonts, encodings or the audit, regenerate the list with `python tools/check-mappings.py --write-inventory` and rerun the check.

## CorelDRAW X3 paste tests

[Install your checkout](INSTALL.md) on an interactive Windows desktop. Shut CorelDRAW before running the suite. Its exact legacy cases require the verified revisions of Bamini, Kalaham, FMEmanee and FMBindumathi, along with Arial, Latha and Iskoola Pota.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-PasteX3.ps1 -CheckHistory
```

The suite sends **Ctrl+Shift+V** into disposable drawings. It exercises Unicode and legacy conversion, clipboard formatting, mixed scripts, font retention, the saved Unicode source, and Undo and Redo. Use `-MultilineOnly` for the five clipboard cases. Use `-ReportFolder path/to/results` to save the visual test output.

## CorelDRAW X3 PDF test

Create a scratch CDR containing mixed-direction text, then save it and close CorelDRAW. For a module imported into **GlobalMacros**, run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\Run-PublishPdfX3.ps1 -Fixture "C:\path\to\sample.cdr" -MacroProjectName GlobalMacros
```

Omit `-MacroProjectName` if you installed the standalone **GlyphOrder** project. The runner copies the CDR, checks PDF output, verifies overwrite protection, and confirms the drawing bytes stayed intact. Add `-OutputPdf "C:\path\to\result.pdf"` to inspect the result.

## Test a new encoding

Use a synthetic passage with known source text and expected output slots. Exercise Unicode → legacy and legacy → Unicode, selection replacement, text next to another script, and unsupported glyphs. Include ambiguous reverse mappings if the encoding has them. Save and reopen the CDR and compare the recovered Unicode. Inspect the PDF for font rendering and direction as applicable.

For the browser, open the HTML with the [local configuration](INSTALL.md#browser-setup), paste an example, and check both copy buttons. Try a span whose legacy face is unavailable and confirm it remains Unicode.

Report the Windows and CorelDRAW versions, font hashes, tests run, and any tests that were unavailable.
