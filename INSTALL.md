# Install Glyph Text Engine

## Requirements

- Windows PowerShell and the .NET Framework 4.x compiler.
- 32-bit CorelDRAW X3 with VBA installed for the drawing integration.
- Git to clone the repository.
- Matching Windows fonts for legacy output. Unicode input remains usable without a legacy font.

The browser tool can run independently of CorelDRAW. See [Browser setup](#browser-setup).

## 1. Install the Windows helper

Open Windows PowerShell, then clone the repo:

```powershell
git clone https://github.com/crxssrazr93/glyph-text-engine.git
Set-Location glyph-text-engine
```

Save any work, close CorelDRAW, and install from the checkout:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-GlyphOrder.ps1
```

The script builds the x86 helper and installs it with the font profiles and mappings under `%LOCALAPPDATA%\GlyphOrder`. On an update, it backs up the files it replaces.

If you already have the standalone compiled `GlyphOrder.gms` from a matching build, add `-MacroProject "C:\path\to\GlyphOrder.gms"` to the install command. Setup then installs the macro project and assigns available shortcuts. Continue at [Install optional fonts](#4-install-optional-fonts).

## 2. Import the VBA module

1. Open CorelDRAW X3 and press **Alt+F11**. If the Project Explorer is hidden, press **Ctrl+R**.
2. Select your existing **GlyphOrder** project if you already use one. On a fresh install, choose **GlobalMacros**.
3. When updating an existing `GlyphOrderX3` module, export a backup and remove the old module from the selected project. Choose **File → Import File** and open [GlyphOrderX3.bas](GlyphOrderX3.bas) from your checkout.
4. Choose **Debug → Compile** for the project, save it, then press **Alt+Q** to return to CorelDRAW.

If **Alt+F11** cannot open the editor, check that your X3 installation includes VBA.

## 3. Assign the CorelDRAW shortcuts

Go to **Tools → Customization → Commands**, choose **Macros**, and select the matching `GlyphOrderX3` command. Open **Shortcut Keys**, choose the key table, enter the shortcut, and click **Assign**. Repeat for both tables where listed.

| Macro | Shortcut | Key table |
| --- | --- | --- |
| `PasteTamilSinhala` | Ctrl+Shift+V | Main and Text Editing |
| `EditGlyphOrderText` | Ctrl+Shift+E | Main and Text Editing |
| `PublishGlyphOrderPDF` | Ctrl+Shift+P | Main |
| `PublishGlyphOrderPDF` | Ctrl+Alt+P | Text Editing |

Choose an unused chord if the suggested shortcut is already in use. Run a macro from **Tools → Macros → Run Macro** to check that the module is available independently of its keyboard binding.

## 4. Install optional fonts

Install ordinary fonts through Windows. For automatic repairs, put the original TTF and the recipe's donor TTF in `font-input` beside the installer. Setup detects complete built-in recipes by SHA-256, so downloaded filenames may differ. It leaves other fonts alone.

Automatic repair requires Python 3.10 or later and FontTools. Install the dependency once with `python -m pip install -r tools/requirements-fonts.txt`. Run setup again with CorelDRAW closed. Approve the Windows prompt if setup finds repaired fonts to install.

Setup installs missing repaired faces. For a typing upgrade with the same family name, it updates a system-wide Windows font registration only if that registration still points to the exact older font in the recipe. It keeps the previous font file and records the old registration in the setup backup. If another revision uses that name, setup reports the conflict. The Sinhala coverage recipes install separately named copies. Use `-SkipFonts` to install only the engine.

See [font support](FONT-SUPPORT.md) for tested revisions and [Adding a font](ADDING-FONTS.md) for profile changes.

## 5. Check the install

1. Create a blank drawing. With the caret inside a text frame, copy a line such as `English 123 | தமிழ் | සිංහල | العربية` and press **Ctrl+Shift+V**. Confirm English and numbers stay readable alongside the other scripts.
2. Select the object and press **Ctrl+Shift+E**. Check that you can see its editable Unicode source.
3. Save a scratch CDR. Press **Ctrl+Shift+P** with the text tool inactive, choose a new PDF path, and open the resulting file.

See [Testing](TESTING.md) for the automated paste and PDF checks.

## Browser setup

Open `glyph-order.html` from the checkout. Keep `GlyphOrderMappings.js` beside it. The page can preserve and copy Unicode without a local font configuration.

For verified legacy output, install the helper and any fonts you need, then run this from the checkout:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Export-BrowserFontConfig.ps1
```

Reopen the page after the script writes `glyph-order-fonts.js`. Generate a fresh configuration after changing fonts or updating the converter. Each Windows PC builds its own configuration.
