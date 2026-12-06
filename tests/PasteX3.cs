// Compile with the Glyph Order helper sources and run on an interactive Windows desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class PasteX3
{
    const string Marker = "Glyph Order paste test fixture";
    const string Left = "A ";
    const string Right = " Z";
    static dynamic app;
    static GlyphTextEngine engine;
    static bool listShortCases;
    static string shortCase;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr handle, uint flags);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr handle, int command);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr handle, out WindowRect bounds);
    [StructLayout(LayoutKind.Sequential)]
    struct WindowRect { internal int Left, Top, Right, Bottom; }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--list-short") {
            listShortCases = true;
            CheckShortCases();
            return 0;
        }
        shortCase = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_SHORT_CASE");
        string bootstrap = args.Length == 2 ? Path.GetFullPath(args[1]) : "";
        int running = Process.GetProcessesByName("CorelDRW").Length;
        if (running != (bootstrap.Length == 0 ? 0 : 1)) {
            Console.Error.WriteLine("Close CorelDRAW before running the paste test.");
            return 2;
        }

        var backup = new DataObject();
        try {
            var clipboard = Clipboard.GetDataObject();
            if (clipboard != null)
                foreach (string format in clipboard.GetFormats(false)) {
                    object value = clipboard.GetData(format, false);
                    if (value != null) backup.SetData(format, false, value);
                }

            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GlyphOrder");
            using (var fonts = new GlyphFontResolver(Path.Combine(root, "GlyphFontProfiles.xml"))) {
                engine = new GlyphTextEngine(fonts, Path.Combine(root, "GlyphOrderMappings.js"), true);
                app = Activator.CreateInstance(Type.GetTypeFromProgID("CorelDRAW.Application.13", true));
                if (bootstrap.Length != 0) {
                    Require((int)app.Documents.Count == 1 && !(bool)app.ActiveDocument.Dirty &&
                        String.Equals((string)app.ActiveDocument.FullFileName, bootstrap, StringComparison.OrdinalIgnoreCase),
                        "The test bootstrap drawing is not the only open drawing.");
                    app.ActiveDocument.Close();
                }
                app.Visible = true;
                string hostFile = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_HOST_FILE");
                if (!String.IsNullOrEmpty(hostFile)) {
                    uint host;
                    GetWindowThreadProcessId(new IntPtr((int)app.AppWindow.Handle), out host);
                    Require(host != 0, "Could not identify the CorelDRAW test process.");
                    File.WriteAllText(hostFile, host.ToString("x"));
                }
                app.InitializeVBA();
                if (Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_MULTILINE_ONLY") != "1")
                    CheckShortCases();
                if (args.Length != 0 && args[0].Length != 0) {
                    string article = GlyphTextEngine.CanonicalLines(File.ReadAllText(args[0]).Trim());
                    var expected = engine.Render(article, "", true, "");
                    Require(expected.Any(part => part.Legacy && part.Font == "Kalaham"),
                        "The article fixture must exercise Kalaham, including characters beyond the short Tamil test.");
                    Paste("Browser HTML at a blinking caret", article, "ShurjoWeb_400_v2", "",
                        "Arial", article, GlyphTextEngine.DisplayText(expected), "Kalaham", true);
                }
                string fixtures = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_FIXTURES");
                if (!String.IsNullOrEmpty(fixtures)) {
                    string only = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_FIXTURE");
                    foreach (string name in new[] { "win7", "win10", "stress" }) {
                        if (String.IsNullOrEmpty(only) || only == name + "-existing-text")
                            ReplayFixture(fixtures, name);
                    }
                    foreach (string name in new[] { "win7", "win10" }) {
                        if (String.IsNullOrEmpty(only) || only == name + "-empty-frame")
                            ReplayFixture(fixtures, name, true);
                    }
                }
            }
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        } finally {
            try {
                if (Clipboard.ContainsData(Marker)) {
                    if (backup.GetFormats(false).Length == 0) Clipboard.Clear();
                    else Clipboard.SetDataObject(backup, true);
                }
            } finally {
                if (app != null) {
                    try {
                        if (app.Documents.Count == 0) {
                            IntPtr window = GetAncestor(new IntPtr((int)app.AppWindow.Handle), 2);
                            if (!PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero))
                                Console.Error.WriteLine("Could not close the CorelDRAW test window.");
                        }
                    } catch (COMException error) {
                        Console.Error.WriteLine("CorelDRAW did not respond during cleanup: " + error.Message);
                    }
                }
            }
        }
    }

    static void ReplayFixture(string folder, string name, bool emptyFrame = false)
    {
        string source = File.ReadAllText(Path.Combine(folder, name + ".txt"));
        string htmlFile = Path.Combine(folder, name + ".html");
        string html = File.Exists(htmlFile) ? File.ReadAllText(htmlFile) : null;
        string canonical = GlyphTextEngine.CanonicalLines(source);
        List<GlyphClipboardFonts.Run> runs;
        try { runs = GlyphClipboardFonts.FromHtml(html, source); }
        catch (System.Xml.XmlException) { runs = null; }
        var expected = new List<GlyphTextEngine.Part>();
        string han = engine.HanContext(canonical);
        if (runs == null) {
            expected = engine.RenderClipboard(canonical, "", han, null, null);
        } else {
            foreach (var run in runs) {
                foreach (var part in engine.RenderClipboard(GlyphTextEngine.CanonicalLines(run.Text.ToString()),
                    run.Family, han, null, null))
                    GlyphTextEngine.Add(expected, part);
            }
        }
        string reportName = name + (emptyFrame ? "-empty-frame" : "-existing-text");
        Paste(reportName + " multiline clipboard", source, "", "", "Arial", canonical,
            GlyphTextEngine.DisplayText(expected), "", true, html: html, expectedParts: expected,
            reportName: reportName, emptyFrame: emptyFrame);
    }

    static void CheckShortCases()
    {
        CheckScript("Tamil", "தமிழ்", "jkpo;", "அ", "m", "Latha", "Bamini", "Kalaham");
        CheckScript("Sinhala", "අම්මා", "wïud", "අ", "w", "Iskoola Pota", "FMEmanee", "FMBindumathi");
        Paste("Unformatted English and legacy-looking Latin", "English jkpo;", "", "",
            "Arial", "English jkpo;", "English jkpo;", "Arial");
        Paste("Unicode Arabic at a blinking caret", "العربية", "", "",
            "Arial", "العربية", "العربية", "Arial");
    }

    static void CheckScript(string label, string unicode, string encoded, string oldUnicode, string oldLegacy,
        string unicodeFace, string sourceFace, string defaultFace)
    {
        Paste(label + " Unicode to legacy", unicode, "", oldLegacy, sourceFace, unicode, encoded, sourceFace);
        Paste(label + " legacy to Unicode", encoded, sourceFace, oldUnicode, unicodeFace, unicode, unicode, unicodeFace);
        Paste(label + " legacy RTF to legacy", encoded, sourceFace, oldLegacy, defaultFace,
            unicode, encoded, defaultFace, rtf: true);
        Paste(label + " Unicode to Unicode", unicode, "", oldUnicode, unicodeFace, unicode, unicode, unicodeFace);
        Paste(label + " legacy at a blinking caret", encoded, sourceFace, "", "Arial", unicode, encoded, defaultFace);
    }

    static void Paste(string label, string copied, string sourceFace, string selected, string selectedFace,
        string source, string shown, string expectFace, bool mixed = false, bool rtf = false,
        string html = null, List<GlyphTextEngine.Part> expectedParts = null, string reportName = null,
        bool emptyFrame = false)
    {
        if (listShortCases) {
            Console.WriteLine(label);
            return;
        }
        if (!String.IsNullOrEmpty(shortCase) && label != shortCase) return;

        var fixture = new DataObject();
        fixture.SetText(copied, TextDataFormat.UnicodeText);
        if (rtf) {
            var encoded = new StringBuilder();
            foreach (char character in copied) encoded.Append("\\u").Append((short)character).Append('?');
            fixture.SetData(DataFormats.Rtf, "{\\rtf1\\ansi{\\fonttbl{\\f0 " + sourceFace +
                ";}}\\f0 " + encoded + "}");
        } else if (html != null) {
            fixture.SetData(DataFormats.Html, html);
        } else if (sourceFace.Length != 0)
            fixture.SetData(DataFormats.Html, "<!--StartFragment--><span style=\"font-family:" + sourceFace +
                "\">" + System.Security.SecurityElement.Escape(copied) + "</span><!--EndFragment-->");
        fixture.SetData(Marker, "test");
        Clipboard.SetDataObject(fixture, true);

        string reportFolder = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_REPORTS");
        bool direct = Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_DIRECT") == "1";
        bool scrollReport = reportName == "win7-empty-frame" && !direct && !String.IsNullOrEmpty(reportFolder);
        dynamic doc = app.CreateDocument();
        dynamic shape = null, text = null, story = null;
        try {
            string left = emptyFrame ? "" : Left, right = emptyFrame ? "" : Right;
            string original = left + selected + right;
            if (scrollReport) doc.ActivePage.SetSize(8.5, 26.0);
            shape = doc.ActiveLayer.CreateParagraphTextWide(0.4, scrollReport ? 25.4 : 10.0,
                scrollReport ? 7.6 : 7.5, 0.5, original);
            text = shape.Text;
            text.Story.Font = "Arial";
            if (scrollReport) {
                text.Story.Size = 24;
                text.Story.Alignment = 1;
            }
            int start = left.Length, end = start + selected.Length;
            if (end != start) text.Story.Range(start, end).Font = selectedFace;
            Require((string)text.Story.WideText == original, label + " could not create the complete test text.");
            doc.Activate();
            app.AppWindow.Activate();
            app.ActiveTool = 7;
            shape.CreateSelection();
            text.BeginEdit();
            text.Story.Range(start, end).Select();
            Require((bool)text.IsEditing && (int)text.Selection.Start == start && (int)text.Selection.End == end,
                label + " could not select its intended range.");
            if (direct) app.GMSManager.RunMacro("GlyphOrder", "GlyphOrderX3.PasteTamilSinhala");
            else {
                SendShortcut((int)app.AppWindow.Handle);
                // Avoid re-entering the X3 automation server while the keyboard
                // macro is changing the active text story.
                if (mixed) Thread.Sleep(8000);
            }

            string saved = "";
            for (int i = 0; i < 125 && saved.Length == 0; i++) {
                Thread.Sleep(200);
                try { saved = (string)shape.Properties.Item("GlyphOrderUnicodeV1", 1) ?? ""; }
                catch (COMException) { }
            }

            bool checkHistory = !direct && Environment.GetEnvironmentVariable("GLYPH_PASTE_TEST_HISTORY") == "1";
            if (checkHistory) {
                int endOfPaste = start + shown.Length;
                Require((bool)text.IsEditing && (int)text.Selection.Start == endOfPaste &&
                    (int)text.Selection.End == endOfPaste, label + " did not leave the caret at the end of the paste.");
            }
            string actual = (string)text.Story.WideText;
            string expected = left + shown + right;
            Require(actual == expected, label + " appearance differed. Expected " + expected.Length +
                " UTF-16 units, received " + actual.Length + " (" +
                String.Join(" ", actual.Select(c => ((int)c).ToString("X4")).ToArray()) + ").");
            Require(saved.Length != 0, label + " did not finish a managed paste.");
            Require(Clipboard.ContainsData(Marker) && Clipboard.GetText(TextDataFormat.UnicodeText) == copied,
                label + " changed the clipboard.");
            Require(GlyphTextEngine.SourceText(engine.Unpack(saved, actual, false)) == left + source + right,
                label + " did not preserve the original Unicode.");
            story = text.Story;
            string used = mixed ? (string)story.Range(start, start + 1).Font : (string)story.Range(start, start + shown.Length).Font;
            if (expectFace.Length != 0)
                Require(used == expectFace, label + " used " + used + " instead of " + expectFace + ".");
            if (!emptyFrame)
                Require((string)story.Range(0, start).Font == "Arial" &&
                    (string)story.Range(start + shown.Length, actual.Length).Font == "Arial",
                    label + " changed the neighboring font.");
            if (expectedParts != null) {
                CheckRangeFonts(label, story, start, expectedParts);
                if (!String.IsNullOrEmpty(reportFolder)) {
                    if (scrollReport) Thread.Sleep(8000);
                    CaptureCanvas(reportFolder, reportName);
                    if (scrollReport) {
                        for (int panel = 0; panel < 8; panel++) {
                            double top = 25.6 - panel * 2.4;
                            app.ActiveWindow.ActiveView.ToFitArea(0.24, top, 7.8, top - 2.8);
                            Thread.Sleep(450);
                            Require(CaptureCanvas(reportFolder, reportName + "-" + (panel + 1).ToString("00")),
                                "The zoomed canvas could not be captured. Keep CorelDRAW in the foreground.");
                        }
                    }
                    doc.PublishToPDF(Path.Combine(reportFolder, reportName + ".pdf"));
                }
            }
            if (checkHistory) {
                int window = app.AppWindow.Handle;
                SendShortcut(window, 90, false);
                Thread.Sleep(1000);
                shape = doc.ActivePage.Shapes.Item(1);
                Require((string)shape.Text.Story.WideText == original, label + " did not undo with Ctrl+Z.");
                SendShortcut(window, 90);
                Thread.Sleep(1000);
                shape = doc.ActivePage.Shapes.Item(1);
                Require((string)shape.Text.Story.WideText == expected, label + " did not redo with Ctrl+Shift+Z.");
                Require((string)shape.Properties.Item("GlyphOrderUnicodeV1", 1) == saved,
                    label + " did not restore the saved Unicode on Redo.");
                if (expectedParts != null) CheckRangeFonts(label, shape.Text.Story, start, expectedParts);
                if (expectFace.Length != 0)
                    Require((string)shape.Text.Story.Range(start, start + shown.Length).Font == expectFace,
                        label + " did not restore the intended font on Redo.");
                Console.WriteLine("PASS " + label + " caret, Undo and Redo.");
            }
            Console.WriteLine("PASS " + label + (direct ? " via the X3 paste macro." : " via Ctrl+Shift+V."));
        } finally {
            doc.ClearSelection();
            app.ActiveTool = 1;
            // Release the automation views while X3 still owns a live drawing.
            foreach (object reference in new object[] { story, text, shape }) {
                if (reference != null && Marshal.IsComObject(reference))
                    Marshal.FinalReleaseComObject(reference);
            }
            story = text = shape = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            doc.Dirty = false;
            int openDrawings = app.Documents.Count;
            if (direct) {
                try { doc.Close(); }
                catch (COMException) {
                    if ((int)app.Documents.Count != openDrawings - 1) throw;
                } finally { Marshal.FinalReleaseComObject(doc); }
            } else {
                int window = app.AppWindow.Handle;
                Marshal.FinalReleaseComObject(doc);
                SendShortcut(window, 115, false); // Ctrl+F4 closes the active drawing in X3.
                for (int i = 0; i < 40 && (int)app.Documents.Count == openDrawings; i++)
                    Thread.Sleep(150);
                Require((int)app.Documents.Count == openDrawings - 1,
                    label + " did not close the test drawing with Ctrl+F4.");
            }
        }
    }

    static bool CaptureCanvas(string folder, string name)
    {
        IntPtr window = GetAncestor(new IntPtr((int)app.AppWindow.Handle), 2);
        uint host, front;
        GetWindowThreadProcessId(window, out host);
        GetWindowThreadProcessId(GetForegroundWindow(), out front);
        WindowRect bounds;
        if (host == 0 || host != front || !GetWindowRect(window, out bounds)) {
            Console.WriteLine("Canvas capture skipped because the test drawing was not foreground.");
            return false;
        }
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0) return false;
        using (var bitmap = new System.Drawing.Bitmap(width, height))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap)) {
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bitmap.Size);
            bitmap.Save(Path.Combine(folder, name + "-canvas.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        return true;
    }

    static void CheckRangeFonts(string label, dynamic story, int offset, List<GlyphTextEngine.Part> parts)
    {
        for (int i = 0; i < parts.Count;) {
            string family = parts[i].Font;
            var text = new StringBuilder();
            do { text.Append(parts[i++].Display); }
            while (i < parts.Count && parts[i].Font == family);
            string value = text.ToString();
            if (family.Length != 0 && !String.IsNullOrWhiteSpace(value) &&
                (string)story.Range(offset, offset + value.Length).Font != family) {
                for (int j = 0; j < value.Length; j++) {
                    char c = value[j];
                    if (Char.IsWhiteSpace(c) || Char.IsSurrogate(c) || Char.IsControl(c) ||
                        Char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ||
                        c >= '\ufe00' && c <= '\ufe0f') continue;
                    string actual = (string)story.Range(offset + j, offset + j + 1).Font;
                    Require(actual == family, label + " rendered U+" + ((int)c).ToString("X4") +
                        " at " + (offset + j) + " in " + actual + " instead of " + family + ".");
                }
            }
            offset += value.Length;
        }
    }

    static void SendShortcut(int hwnd, byte keyCode = 86, bool shift = true)
    {
        IntPtr window = GetAncestor(new IntPtr(hwnd), 2);
        uint destination, foreground;
        uint caller = GetCurrentThreadId();
        uint previousThread = GetWindowThreadProcessId(GetForegroundWindow(), out foreground);
        bool attached = previousThread != 0 && caller != previousThread &&
            AttachThreadInput(caller, previousThread, true);
        try {
            if (IsIconic(window)) ShowWindowAsync(window, 9);
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally { if (attached) AttachThreadInput(caller, previousThread, false); }
        GetWindowThreadProcessId(window, out destination);
        GetWindowThreadProcessId(GetForegroundWindow(), out foreground);
        if (destination != foreground) {
            // Windows can block a background process from activating a window
            // until it receives a keyboard event.
            keybd_event(18, 0, 0, UIntPtr.Zero);
            keybd_event(18, 0, 2, UIntPtr.Zero);
            SetForegroundWindow(window);
        }
        Thread.Sleep(400);
        GetWindowThreadProcessId(GetForegroundWindow(), out foreground);
        Require(destination != 0 && destination == foreground,
            "CorelDRAW did not receive keyboard focus (expected process " + destination +
            ", foreground process " + foreground + ").");
        byte[] keys = shift ? new byte[] { 17, 16, keyCode } : new byte[] { 17, keyCode };
        foreach (byte key in keys) keybd_event(key, 0, 0, UIntPtr.Zero);
        foreach (byte key in keys.Reverse()) keybd_event(key, 0, 2, UIntPtr.Zero);
    }

    static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
