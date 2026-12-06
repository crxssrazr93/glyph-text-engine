# Glyph Text Engine for CorelDRAW

Glyph Text Engine converts between Unicode and verified legacy font encodings in CorelDRAW X3. The drawing retains the original Unicode where Glyph Order manages the text, so you can reopen and edit it later. The same mapping data powers the browser converter.

## Features

- **Paste with Ctrl+Shift+V.** Insert into an active text object, replace selected text, or create editable text in the drawing. Paste reads font information from HTML and RTF when present. It preserves compatible fonts and formatting in a replacement and supports CorelDRAW Undo and Redo.
- **Convert between Unicode and legacy fonts.** Encode Unicode for a matching installed legacy font, recover uniquely decodable legacy text, or convert between verified legacy layouts through Unicode. Unclear sequences keep their encoded text and font.
- **Edit with Ctrl+Shift+E.** Reopen saved Unicode, choose a font for selected text, and preview drawing output. Set paragraph direction manually when first-strong detection needs an override. For old text, review verified readings or provide the original Unicode for a locked span.
- **Handle mixed scripts.** Keep Latin text and numbers readable next to Tamil, Sinhala, Arabic, and other Unicode scripts. Font selection checks coverage. Text editing respects grapheme boundaries, including combining marks and joined emoji.
- **Publish a corrected PDF.** Use Ctrl+Shift+P outside text editing or Ctrl+Alt+P while editing. The export lays out mixed-direction text and punctuation in a temporary drawing, including rotated text, grouped objects, and linked paragraph frames. X3 uses code-point labels for supplementary characters in the drawing. The editable source preserves those characters, and a PDF can render them as outlines when an installed font provides the glyph.
- **Convert in a browser.** Open `glyph-order.html`, paste mixed text, and copy the conversion or the original Unicode. A separately generated installed-font configuration enables verified legacy output. The browser and Windows helper share the table-driven maps. Contextual Arabic shaping for print runs in the Windows helper.
- **Rebuild fonts locally.** Use the [folder-based repair tool](FONT-REPAIR.md) with verified source fonts and donors. It writes separate font files and reports their fingerprints.

## Supported fonts and languages

| Script | Mapped legacy layouts and compatibility |
| --- | --- |
| Tamil | Bamini/Kalaham family, Bamini symbol variant, Auvaiyar/TAM, Dinakaran and its extended layout, and a verified Lastech ATEC subset |
| Sinhala | FM Bindumathi, DL Manel, Amalee, ICT/INet subset, and Abhaya X3 with 1,648 mapped sequences |
| Arabic | The contextual Arabic repairs, including Saleh, Kharashi and WordPerfect/Sihafa compatibility families. The profiles also identify 22 faces that accept Arabic Unicode through X3's native shaping. |

The [mapped and repaired font inventory](FONT-SUPPORT.md) lists all 265 legacy binding records, the 22 native Arabic records, and 42 native keyboard typing records. Some faces are listed under more than one capability. The [full font audit](GlyphOrder-Font-Coverage.tsv) also covers files that were inspected without a verified legacy mapping.

The configured Unicode fallback profiles cover Hebrew, Devanagari, Bengali, Gurmukhi, Telugu, Kannada, Malayalam, Thai, Cyrillic, Han, Kana, and Hangul. Latin stays in Unicode, including Vietnamese and accented text. Arabic-script text includes Persian and Urdu input. Font coverage and shaping depend on the installed face and the application. Partial legacy maps leave unsupported spans in Unicode.

## Install on Windows

1. Open Windows PowerShell in the checkout. Save your work and close CorelDRAW X3.
2. Run `powershell -NoProfile -ExecutionPolicy Bypass -File Install-GlyphOrder.ps1`. Setup builds and installs the helper and mapping files for the current Windows user.
3. Import `GlyphOrderX3.bas` in CorelDRAW X3 and assign the shortcuts as described in the [setup guide](GlyphOrder-Setup.txt). If you already have the standalone compiled `GlyphOrder.gms`, pass `-MacroProject path/to/GlyphOrder.gms` to setup to install the macro and assign available shortcuts automatically.
4. Install any fonts you obtained or repaired through Windows.

The Windows integration targets 32-bit CorelDRAW X3 with VBA and the Windows .NET Framework 4.x. The original deployment was tested on Windows 7 and Windows 10.

## Use the HTML converter

Open [glyph-order.html](glyph-order.html) directly from the checkout with `GlyphOrderMappings.js` beside it. You can paste and copy Unicode immediately. To enable verified legacy-font output on your Windows PC, install Glyph Order and run this from the checkout:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/Export-BrowserFontConfig.ps1
```

Reopen the page after the script writes `glyph-order-fonts.js`. Re-run it if the installed fonts change. Each computer generates its own local file. If the browser cannot verify a matching legacy face, the page preserves Unicode.

## Build, test, and contribute

- Follow [CONTRIBUTING.md](CONTRIBUTING.md) for the Windows build, automated tests, new language or font mappings, and PR submission.
- Read the [text and mapping standard](GlyphOrder-Text-Standard.md) for the exact format, Unicode preservation, reverse-conversion behavior, and source references.
- See [FONT-REPAIR.md](FONT-REPAIR.md) for input folders, known repairs and custom patches.
- See [PUBLICATION.md](PUBLICATION.md) for source and font provenance to review before publishing.

Glyph Order is an independent project for CorelDRAW X3.
