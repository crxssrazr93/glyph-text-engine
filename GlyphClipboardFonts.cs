// Read font metadata from the current interactive clipboard without changing it.
// Return XML over stdout. The macro checks the complete text before using any run.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Xml;

internal static class GlyphClipboardFonts
{
    sealed class EditorOwner : IWin32Window
    {
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        public IntPtr Handle { get; private set; }

        internal static IWin32Window FromRequest(XmlElement request)
        {
            int handle;
            if (!Int32.TryParse(request.GetAttribute("owner-window"), out handle) || handle == 0) return null;
            IntPtr root = GetAncestor(new IntPtr(handle), 2); // GA_ROOT
            return root == IntPtr.Zero ? null : new EditorOwner { Handle = root };
        }
    }

    internal class Run { public string Family; public bool Encoded; public SourceHint Hint; public StringBuilder Text = new StringBuilder(); }
    internal class SourceHint { public string Text; }
    static void Add(List<Run> runs, string family, string value, bool encoded = false, SourceHint hint = null)
    {
        if (value.Length == 0) return;
        if (runs.Count == 0 || (runs[runs.Count - 1].Family != family || runs[runs.Count - 1].Encoded != encoded || runs[runs.Count - 1].Hint != hint))
            runs.Add(new Run { Family = family, Encoded = encoded, Hint = hint });
        runs[runs.Count - 1].Text.Append(value);
    }

    internal static List<Run> FromRtf(string rtf)
    {
        var runs = new List<Run>();
        using (var box = new RichTextBox())
        {
            box.Rtf = rtf;
            string text = box.Text;
            int i = 0;
            while (i < text.Length)
            {
                int n = Math.Min(256, text.Length - i);
                Font selected;
                do {
                    box.Select(i, n);
                    selected = box.SelectionFont;
                    if (selected != null || n == 1) break;
                    n = (n + 1) / 2;
                } while (true);
                Add(runs, selected == null ? "" : selected.Name, text.Substring(i, n));
                i += n;
            }
        }
        return runs;
    }

    static void Visit(XmlNode node, string family, List<Run> runs, bool encoded = false, SourceHint hint = null)
    {
        if (node.NodeType == XmlNodeType.Text || node.NodeType == XmlNodeType.Whitespace ||
            node.NodeType == XmlNodeType.SignificantWhitespace) { Add(runs, family, node.Value, encoded, hint); return; }
        if (node.NodeType != XmlNodeType.Element) return;
        string tag = node.LocalName.ToLowerInvariant();
        if (tag == "style" || tag == "script" || tag == "head") return;
        if (tag == "br") { Add(runs, family, "\n", encoded, hint); return; }
        XmlElement element = (XmlElement)node;
        string face = element.GetAttribute("face");
        var css = Regex.Match(element.GetAttribute("style"), @"(?:^|;)\s*font-family\s*:\s*([^;]+)", RegexOptions.IgnoreCase);
        if (css.Success) face = css.Groups[1].Value;
        if (face.Length != 0) family = face.Split(',')[0].Trim().Trim('\'', '"');
        if (element.GetAttribute("data-glyph-order") == "converted") {
            encoded = true;
            string source = element.GetAttribute("data-glyph-source");
            hint = source.Length == 0 ? null : new SourceHint { Text = Uri.UnescapeDataString(source) };
        }
        foreach (XmlNode child in node.ChildNodes) Visit(child, family, runs, encoded, hint);
    }

    internal static List<Run> FromHtml(string html, string plain)
    {
        if (String.IsNullOrEmpty(html) || plain == null) return null;
        var fragment = Regex.Match(html, "<!--StartFragment-->([\\s\\S]*?)<!--EndFragment-->", RegexOptions.IgnoreCase);
        if (fragment.Success) html = fragment.Groups[1].Value;
        else { int i = html.IndexOf('<'); if (i < 0) return null; html = html.Substring(i); }
        html = Regex.Replace(html.TrimEnd('\0'), @"<br\s*>", "<br/>", RegexOptions.IgnoreCase).Replace("&nbsp;", "&#160;");
        var xml = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using (var reader = XmlReader.Create(new StringReader("<root>"+html+"</root>"),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            xml.Load(reader);
        var parts = new List<Run>();
        Visit(xml.DocumentElement, "", parts);
        if (NormalizeLines(String.Concat(parts.ConvertAll(r => r.Text.ToString()))) == NormalizeLines(plain))
            return parts;
        var aligned = new List<Run>();
        int position = 0;
        string previous = "";
        bool previousEncoded = false;
        SourceHint previousHint = null;
        foreach (Run part in parts)
            foreach (char c in part.Text.ToString()) {
                if (char.IsWhiteSpace(c)) continue;
                while (position < plain.Length && char.IsWhiteSpace(plain[position]))
                    Add(aligned, previous, plain[position++].ToString(), previousEncoded, previousHint);
                if (position == plain.Length || plain[position++] != c) return null;
                Add(aligned, part.Family, c.ToString(), part.Encoded, part.Hint);
                previous = part.Family;
                previousEncoded = part.Encoded;
                previousHint = part.Hint;
            }
        while (position < plain.Length && char.IsWhiteSpace(plain[position]))
            Add(aligned, previous, plain[position++].ToString(), previousEncoded, previousHint);
        return position == plain.Length ? aligned : null;
    }

    static List<Run> ClipboardRuns(IDataObject data, string plain)
    {
        List<Run> runs = null;
        if (data.GetDataPresent(DataFormats.Html)) {
            try { runs = FromHtml((string)data.GetData(DataFormats.Html), plain); }
            catch (XmlException) { }
        }
        if ((runs == null || !runs.Exists(run => run.Encoded)) && data.GetDataPresent(DataFormats.Rtf)) {
            try {
                var formatted = FromRtf((string)data.GetData(DataFormats.Rtf));
                if (MatchesClipboardText(formatted, plain) &&
                    (runs == null || !runs.Exists(run => run.Family.Length != 0) ||
                     formatted.Exists(run => run.Family.Length != 0)))
                    runs = formatted;
            }
            catch (ArgumentException) { }
        }
        if (!MatchesClipboardText(runs, plain)) {
            runs = new List<Run>();
            Add(runs, "", plain);
        }
        return runs;
    }

    static bool MatchesClipboardText(List<Run> runs, string plain)
    {
        return runs != null && NormalizeLines(String.Concat(runs.Select(run => run.Text.ToString()))) == NormalizeLines(plain);
    }

    static string NormalizeLines(string value) { return value.Replace("\r\n", "\n").Replace("\r", "\n"); }

    static XmlDocument ReadRequest(string file)
    {
        var xml = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        using (var reader = XmlReader.Create(file,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16000000 }))
            xml.Load(reader);
        return xml;
    }

    static XmlWriter Result(string file)
    {
        return XmlWriter.Create(file, new XmlWriterSettings {
            Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize
        });
    }

    static void WriteStatus(string path, string status, string message)
    {
        using (var xml = Result(path)) {
            xml.WriteStartElement("change");
            xml.WriteAttributeString("status", status);
            if (message != "") xml.WriteElementString("message", message);
            xml.WriteEndElement();
        }
    }

    static void WriteChange(string path, int first, int end, List<GlyphTextEngine.Part> display, string state, bool formatOnly = false)
    {
        using (var xml = Result(path)) {
            xml.WriteStartElement("change");
            xml.WriteAttributeString("status", "ok");
            xml.WriteAttributeString("start", first.ToString());
            xml.WriteAttributeString("end", end.ToString());
            if (formatOnly) xml.WriteAttributeString("format-only", "true");
            xml.WriteElementString("source-state", state);
            WriteRuns(xml, display);
            xml.WriteEndElement();
        }
    }

    static void WriteRuns(XmlWriter xml, List<GlyphTextEngine.Part> display)
    {
        xml.WriteStartElement("runs");
        string font = null;
        int style = 0;
        var text = new StringBuilder();
        Action flush = () => {
            if (text.Length == 0) return;
            xml.WriteStartElement("run");
            xml.WriteAttributeString("font", font);
            if (style > 0) xml.WriteAttributeString("style", style.ToString());
            xml.WriteString(text.ToString());
            xml.WriteEndElement();
            text.Length = 0;
        };
        foreach (var part in display) {
            if (part.Font != font || part.Style != style) { flush(); font = part.Font; style = part.Style; }
            text.Append(part.Display);
        }
        flush();
        xml.WriteEndElement();
        int offset = 0;
        foreach (var part in display) {
            if (part.InlineFont != null) GlyphPdfLayout.WriteInline(xml, part, offset);
            offset += part.Display.Length;
        }
    }

    internal static void WriteRangeEdits(string path, List<GlyphTextEngine.RangeEdit> changes, string state)
    {
        using (var xml = Result(path)) {
            xml.WriteStartElement("change");
            xml.WriteAttributeString("status", "ok");
            xml.WriteElementString("source-state", state);
            xml.WriteStartElement("ranges");
            // Apply from the end so each remaining edit still uses the original offsets.
            for (int i = changes.Count - 1; i >= 0; i--) {
                var change = changes[i];
                xml.WriteStartElement("range");
                xml.WriteAttributeString("start", change.Start.ToString());
                xml.WriteAttributeString("end", change.End.ToString());
                if (change.FormatOnly) xml.WriteAttributeString("format-only", "true");
                WriteRuns(xml, change.Parts);
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
    }

    static List<GlyphTextEngine.FontRange> ReadFontRanges(XmlElement request, int length)
    {
        var ranges = new List<GlyphTextEngine.FontRange>();
        int previous = 0;
        foreach (XmlElement node in request.SelectNodes("font-range")) {
            int first, last;
            if (!Int32.TryParse(node.GetAttribute("start"), out first) ||
                !Int32.TryParse(node.GetAttribute("end"), out last) ||
                first < previous || last <= first || last > length)
                throw new InvalidDataException("CorelDRAW returned an invalid font range.");
            int style;
            Int32.TryParse(node.GetAttribute("style"), out style);
            ranges.Add(new GlyphTextEngine.FontRange { Start = first, End = last, Font = node.InnerText, Style = style });
            previous = last;
        }
        return ranges;
    }

    internal static void EditOrPaste(string input, string output, GlyphFontResolver resolver, string mappingPath, bool edit)
    {
        try {
            XmlElement request = ReadRequest(input).DocumentElement;
            var engine = new GlyphTextEngine(resolver, mappingPath, request.GetAttribute("basic-plane") == "true",
                request.GetAttribute("inline-glyphs") == "true");
            string current = GlyphTextEngine.CanonicalLines(request["current"].InnerText);
            string state = request["source-state"].InnerText;
            string[] existingFonts = request.SelectNodes("existing-font").Cast<XmlElement>()
                .Select(node => node.InnerText).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            bool opaque = existingFonts.Any(resolver.IsLegacyFamily);
            var fontRanges = ReadFontRanges(request, current.Length);
            var original = engine.Unpack(state, current, opaque);
            if (edit) {
                var owner = EditorOwner.FromRequest(request);
                if (String.IsNullOrWhiteSpace(state) && fontRanges.Count != 0) {
                    original = engine.ReadUnmanaged(current, fontRanges, opaque);
                } else if (String.IsNullOrWhiteSpace(state) && original.Any(part => part.Opaque)) {
                    original = existingFonts.Length == 1
                        ? engine.ReadUnmanagedLegacy(current, existingFonts[0]) : null;
                }
                if (original == null)
                    throw new InvalidDataException("Glyph Order could not recover this object's original text. Paste the Unicode original into a new object first.");
                if (opaque && String.IsNullOrWhiteSpace(state) && original.Any(part => part.Legacy && !part.Opaque) &&
                        MessageBox.Show(owner, "Use the recovered legacy text?\n\nReview the text in the editor before applying.",
                            "Edit Glyph Order Text", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2) != DialogResult.Yes) {
                    WriteStatus(output, "cancel", ""); return;
                }
                string oldText = GlyphTextEngine.SourceText(original);
                bool wasLegacy = original.Any(p => p.Legacy);
                string[] oldFonts = GlyphTextEngine.SavedFonts(original);
                string[] chosenFonts;
                int[] origins;
                ISet<int> replacedLocked;
                string edited = engine.ShowEditor(owner, original, oldText, wasLegacy, oldFonts,
                    out chosenFonts, out origins, out replacedLocked);
                if (edited == null) {
                    WriteStatus(output, "cancel", ""); return;
                }
                List<GlyphTextEngine.RangeEdit> changes;
                var rendered = engine.PlanEdit(original, edited, wasLegacy, oldFonts, chosenFonts, origins, out changes, replacedLocked);
                engine.ApplyEditorStyles(changes, fontRanges);
                bool supportsFormatOnly = request.GetAttribute("format-only") == "true";
                if (changes.Count == 0) {
                    if (wasLegacy && String.IsNullOrWhiteSpace(state))
                        WriteChange(output, 0, current.Length, original, engine.Pack(original), supportsFormatOnly);
                    else WriteStatus(output, "cancel", "");
                } else if (request.GetAttribute("range-edits") == "true") {
                    WriteRangeEdits(output, changes, engine.Pack(rendered));
                } else if (changes.Count == 1) {
                    var change = changes[0];
                    WriteChange(output, change.Start, change.End, change.Parts, engine.Pack(rendered),
                        supportsFormatOnly && change.FormatOnly);
                } else {
                    WriteStatus(output, "error", "Update the Glyph Order macro to apply edits to separate text ranges.");
                }
                return;
            }

            var data = Clipboard.GetDataObject();
            string plain = data == null ? null : data.GetData(DataFormats.UnicodeText) as string;
            if (String.IsNullOrEmpty(plain) || GlyphTextEngine.CanonicalLines(plain) != GlyphTextEngine.CanonicalLines(request["clipboard"].InnerText)) {
                WriteStatus(output, "native", ""); return;
            }
            var runs = ClipboardRuns(data, plain);
            if (request.GetAttribute("editing") != "true" && !engine.Recognizes(plain) &&
                !runs.Any(r => r.Encoded || resolver.IsLegacyFamily(r.Family))) {
                WriteStatus(output, "native", ""); return;
            }
            string han = engine.HanContext(plain);
            var pasted = new List<GlyphTextEngine.Part>();
            int start = Int32.Parse(request.GetAttribute("start"));
            int end = Int32.Parse(request.GetAttribute("end"));
            if (start < 0 || end < start || end > current.Length)
                throw new InvalidDataException("CorelDRAW's current text selection could not be read.");
            if (start > 0 && start < current.Length || end > 0 && end < current.Length) {
                int[] boundaries = resolver.GraphemeBoundaries(current);
                if ((start > 0 && start < current.Length && Array.BinarySearch(boundaries, start) < 0) ||
                    (end > 0 && end < current.Length && Array.BinarySearch(boundaries, end) < 0))
                    throw new InvalidDataException("The selection cuts through a character. Select the whole character or use Edit Glyph Order Text.");
            }
            var selectionFonts = end == start ? null : request.SelectNodes("selection-font").Cast<XmlElement>()
                .Select(node => node.InnerText).Where(name => name.Length != 0).ToArray();
            var scriptFonts = end != start && fontRanges.Count != 0 ?
                engine.SelectionFonts(original, fontRanges, start, end) : null;
            foreach (var run in runs) {
                string value = GlyphTextEngine.CanonicalLines(run.Text.ToString());
                var converted = run.Encoded ? engine.BrowserRun(value, run.Hint == null ? null : run.Hint.Text, run.Family, selectionFonts, scriptFonts) :
                    engine.RenderClipboard(value, run.Family, han, selectionFonts, scriptFonts);
                foreach (var part in converted) GlyphTextEngine.Add(pasted, part);
            }
            pasted = engine.ApplySelectionStyles(original, fontRanges, pasted, start, end, han);
            var combined = GlyphTextEngine.Replace(original, start, end, pasted);
            WriteChange(output, start, end, pasted, engine.Pack(combined));
        } catch (Exception error) {
            WriteStatus(output, "error", error.Message);
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try {
            string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GlyphFontProfiles.xml");
            if (args.Length == 3 && (args[0] == "--commit-new-pdf" || args[0] == "--replace-pdf")) {
                if (args[0] == "--replace-pdf" && File.Exists(args[2])) File.Replace(args[1], args[2], null);
                else File.Move(args[1], args[2]);
                return 0;
            }
            if (args.Length == 3 && args[0] == "--pdf-path") {
                using (var picker = new SaveFileDialog { Title = "Publish Glyph Order PDF", FileName = args[1],
                    Filter = "PDF documents (*.pdf)|*.pdf", DefaultExt = "pdf", AddExtension = true,
                    OverwritePrompt = true, CheckPathExists = true }) {
                    if (picker.ShowDialog() == DialogResult.OK)
                        WriteStatus(args[2], "ok", picker.FileName);
                    else WriteStatus(args[2], "cancel", "");
                    return 0;
                }
            }
            if (args.Length == 3 && args[0] == "--pdf-outline") {
                try {
                    using (var resolver = new GlyphFontResolver(file))
                    using (var xml = Result(args[2]))
                        GlyphPdfLayout.Build(ReadRequest(args[1]).DocumentElement, xml, resolver,
                            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GlyphOrderMappings.js"));
                } catch (Exception error) {
                    WriteStatus(args[2], "error", error.Message);
                }
                return 0;
            }
            bool inventory = args.Length == 1 && args[0] == "--inventory";
            if (args.Length == 3 && (args[0] == "--edit-text" || args[0] == "--managed-paste")) {
                using (var resolver = new GlyphFontResolver(file))
                    EditOrPaste(args[1], args[2], resolver, Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        "GlyphOrderMappings.js"), args[0] == "--edit-text");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--browser-config") {
                using (var resolver = new GlyphFontResolver(file)) {
                    var mapping = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GlyphOrderMappings.js");
                    if (File.Exists(mapping)) {
                        resolver.SetLegacyMappings(GlyphTextEngine.LoadMappings(mapping));
                        resolver.DiscoverLegacyFaces();
                    }
                    var payload = new {
                        installed = resolver.Installed.ToArray(),
                        legacyNames = resolver.LegacyNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
                        profiles = resolver.Profiles.Where(p => p.Ranges.Count != 0).Select(p => new {
                            id = p.Id, ranges = p.Ranges, legacy = p.Legacy, preferred = p.Preferred,
                            preferDefault = p.PreferDefault, legacyFaces = p.LegacyFaces
                        }).ToArray()
                    };
                    string json = new JavaScriptSerializer().Serialize(payload);
                    Console.WriteLine("window.GlyphOrderFonts = " + Regex.Replace(json, "[^\u0020-\u007E]",
                        match => "\\u" + ((int)match.Value[0]).ToString("x4")) + ";");
                }
                return 0;
            }
            bool pasteFile = args.Length == 2 && args[0] == "--paste-result";
            if (!inventory && !pasteFile && args.Length != 0) return 2;
            using (var resolver = new GlyphFontResolver(file))
            using (var output = pasteFile ? (Stream)File.Create(args[1]) : Console.OpenStandardOutput())
            using (var xml = XmlWriter.Create(output,
                new XmlWriterSettings { Encoding = Encoding.ASCII, OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize })) {
                if (inventory) {
                    xml.WriteStartElement("inventory");
                    foreach (string family in resolver.Installed) {
                        xml.WriteStartElement("font"); xml.WriteAttributeString("family", family); xml.WriteEndElement();
                    }
                    foreach (var profile in resolver.Profiles) {
                        if (profile.Legacy.Length == 0) continue;
                        xml.WriteStartElement("legacy"); xml.WriteAttributeString("id", profile.Id);
                        xml.WriteAttributeString("font", profile.Legacy); xml.WriteEndElement();
                    }
                } else {
                    var data = Clipboard.GetDataObject();
                    string plain = data == null ? null : data.GetData(DataFormats.UnicodeText) as string;
                    if (String.IsNullOrEmpty(plain)) return 1;
                    if (!pasteFile) {
                        // The already-imported macro uses this output format until it is replaced.
                        xml.WriteStartElement("runs");
                        foreach (Run run in ClipboardRuns(data, plain)) {
                            xml.WriteStartElement("run");
                            xml.WriteAttributeString("font", run.Family);
                            if (run.Encoded) xml.WriteAttributeString("encoded", "true");
                            xml.WriteString(run.Text.ToString());
                            xml.WriteEndElement();
                        }
                        xml.WriteEndElement();
                        return 0;
                    }
                    bool kana = false, hangul = false;
                    foreach (char c in plain) {
                        var profile = resolver.Script(c);
                        if (profile == null) continue;
                        kana |= profile.Id == "KANA"; hangul |= profile.Id == "HANGUL";
                    }
                    string han = kana == hangul ? "" : kana ? "KANA" : "HANGUL";
                    xml.WriteStartElement("runs");
                    foreach (Run run in ClipboardRuns(data, plain)) {
                        if (run.Encoded) {
                            WriteRun(xml, run.Text.ToString(), "", run.Family, "", true, resolver.IsVerifiedLegacy(run.Family));
                            continue;
                        }
                        foreach (var segment in resolver.Split(run.Text.ToString())) {
                            var profile = segment.Item1;
                            string value = segment.Item2;
                            WriteRun(xml, value, profile == null ? "" : profile.Id, resolver.SelectUnicode(profile, value, run.Family, han),
                                profile == null ? "" : profile.Legacy, false, false);
                        }
                    }
                }
                xml.WriteEndElement();
            }
            return 0;
        } catch (Exception e) {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    static void WriteRun(XmlWriter xml, string text, string script, string font, string legacy, bool encoded, bool verified)
    {
        xml.WriteStartElement("run");
        xml.WriteAttributeString("script", script);
        xml.WriteAttributeString("font", font);
        xml.WriteAttributeString("legacy", legacy);
        if (encoded) xml.WriteAttributeString("encoded", verified ? "verified" : "unavailable");
        xml.WriteString(text);
        xml.WriteEndElement();
    }
}
