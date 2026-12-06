using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Xml;

internal sealed class GlyphTextEngine
{
    internal sealed class Part
    {
        public string Source { get; set; }
        public string Display { get; set; }
        public string Font { get; set; }
        public bool Legacy { get; set; }
        public bool Opaque { get; set; }
        public bool KeepFont { get; set; }
        public string InlineFont { get; set; }
        internal int Style;
    }

    public sealed class MappingFile
    {
        public int version { get; set; }
        public Dictionary<string, EncodingProfile> encodings { get; set; }
    }

    public sealed class EncodingProfile
    {
        public string id { get; set; }
        public string[][] rules { get; set; }
        public Dictionary<string, string[]> contextual { get; set; }
    }

    public sealed class SavedSource
    {
        public int Version { get; set; }
        public List<Part> Parts { get; set; }
    }

    readonly GlyphFontResolver fonts;
    readonly Dictionary<string, Dictionary<string, string>> maps;
    readonly Dictionary<string, EncodingProfile> encodings;
    readonly JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 8000000 };
    readonly bool x3BasicPlane, x3Inline;

    internal GlyphTextEngine(GlyphFontResolver fonts, string mappingPath, bool x3BasicPlane = false, bool x3Inline = false)
    {
        this.fonts = fonts;
        this.x3BasicPlane = x3BasicPlane;
        this.x3Inline = x3Inline;
        encodings = LoadMappingFile(mappingPath).encodings;
        maps = RuleMaps(encodings);
        fonts.SetLegacyMappings(maps);
    }

    internal static Dictionary<string, Dictionary<string, string>> LoadMappings(string mappingPath)
    {
        return RuleMaps(LoadMappingFile(mappingPath).encodings);
    }

    static MappingFile LoadMappingFile(string mappingPath)
    {
        var reader = new JavaScriptSerializer { MaxJsonLength = 8000000 };
        const string prefix = "window.GlyphOrderMappings = ";
        string text = File.ReadAllText(mappingPath).Trim();
        if (!text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(";", StringComparison.Ordinal))
            throw new InvalidDataException("Glyph Order's mapping file is invalid.");
        var data = reader.Deserialize<MappingFile>(text.Substring(prefix.Length, text.Length - prefix.Length - 1));
        if (data == null || data.version != 1 || data.encodings == null)
            throw new InvalidDataException("Glyph Order's mapping version is unsupported.");
        return data;
    }

    static Dictionary<string, Dictionary<string, string>> RuleMaps(Dictionary<string, EncodingProfile> encodings)
    {
        return encodings.ToDictionary(pair => pair.Key,
            pair => pair.Value.rules.ToDictionary(rule => rule[0], rule => rule[1], StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    internal static string CanonicalLines(string text) { return text.Replace("\r\n", "\r").Replace("\n", "\r"); }
    internal static string DisplayText(IEnumerable<Part> parts) { return String.Concat(parts.Select(p => p.Display)); }
    internal static string SourceText(IEnumerable<Part> parts) { return String.Concat(parts.Select(p => p.Source)); }

    static Part Plain(string text, string font = "", bool opaque = false, bool keepFont = false)
    {
        return new Part { Source = text, Display = text, Font = font, Opaque = opaque, KeepFont = keepFont };
    }

    internal static void Add(List<Part> parts, Part value)
    {
        if (value.Display.Length == 0 && value.Source.Length == 0) return;
        var last = parts.Count == 0 ? null : parts[parts.Count - 1];
        if (last != null && !last.Legacy && !value.Legacy && last.Opaque == value.Opaque &&
            last.Source == last.Display && value.Source == value.Display &&
            last.Font == value.Font && last.KeepFont == value.KeepFont && last.Style == value.Style) {
            parts[parts.Count - 1] = new Part {
                Source = last.Source + value.Source, Display = last.Display + value.Display,
                Font = last.Font, Opaque = last.Opaque, KeepFont = last.KeepFont, Style = last.Style
            };
        } else parts.Add(value);
    }

    List<Part> LegacyParts(string source, GlyphFontResolver.Profile profile, string family, bool keepFont = false)
    {
        Dictionary<string, string> map;
        var face = family.Length == 0 ? null : profile.FindLegacy(family);
        if (face == null || !maps.TryGetValue(face.Encoding, out map)) return null;
        var contextual = encodings[face.Encoding].contextual;
        if (contextual != null)
            return VisualArabic(source, family, keepFont, contextual);
        string normalized = source.Normalize(NormalizationForm.FormC);
        int max = map.Keys.Max(key => key.Length);
        var result = new List<Part>();
        for (int offset = 0; offset < normalized.Length;) {
            string value = null;
            int size = Math.Min(max, normalized.Length - offset);
            for (; size > 0; size--)
                if (map.TryGetValue(normalized.Substring(offset, size), out value)) break;
            if (size == 0) {
                char c = normalized[offset];
                if (profile.Contains(c) || c == '\u200c' || c == '\u200d') return null;
                size = 1;
                if (!Char.IsWhiteSpace(c)) {
                    Add(result, Plain(c.ToString(), fonts.SelectUnicode(null, c.ToString(), "", "")));
                    offset++;
                    continue;
                }
                value = c.ToString();
            }
            // An empty output marks an ambiguous legacy glyph. Preserve the
            // Unicode run instead of composing a different letter from it.
            if (value.Length == 0) return null;
            if (value.Any(c => profile.Contains(c) || c == '\u200c' || c == '\u200d')) return null;
            result.Add(new Part { Source = normalized.Substring(offset, size), Display = value,
                Font = family, Legacy = true, KeepFont = keepFont });
            offset += size;
        }
        if (!fonts.SupportsLegacyOutput(family, DisplayText(result.Where(part => part.Legacy)))) return null;
        if (normalized != source) {
            // Preserve the original Unicode sequence across normalization.
            // A normalized run containing a separate plain-font segment cannot be
            // put back into one legacy-font record without changing its glyphs.
            if (result.Any(p => !p.Legacy)) return null;
            return new List<Part> { new Part { Source = source, Display = DisplayText(result),
                Font = family, Legacy = true, KeepFont = keepFont } };
        }
        return result;
    }

    List<Part> VisualArabic(string source, string family, bool keepFont, Dictionary<string, string[]> forms)
    {
        string[] lines = source.Split('\r');
        var output = new List<Part>();
        for (int line = 0; line < lines.Length; line++) {
            string value = lines[line].Normalize(NormalizationForm.FormC);
            var glyphs = new List<string>();
            for (int offset = 0; offset < value.Length; offset++) {
                char character = value[offset];
                if (Char.IsWhiteSpace(character)) {
                    glyphs.Add(character.ToString());
                    continue;
                }
                string[] letter;
                if (!forms.TryGetValue(character.ToString(), out letter)) return null;
                if (Char.IsDigit(character)) {
                    var digits = new StringBuilder();
                    do {
                        if (!forms.TryGetValue(value[offset].ToString(), out letter) || letter[0].Length == 0)
                            return null;
                        digits.Append(letter[0]);
                        offset++;
                    } while (offset < value.Length && Char.IsDigit(value[offset]));
                    glyphs.Add(digits.ToString());
                    offset--;
                    continue;
                }
                bool previous = offset > 0 && ArabicJoins(value[offset - 1], character, forms);
                if (offset + 1 < value.Length) {
                    string[] ligature;
                    if (forms.TryGetValue(value.Substring(offset, 2), out ligature) &&
                        ligature[previous ? 2 : 0].Length != 0) {
                        glyphs.Add(ligature[previous ? 2 : 0]);
                        offset++;
                        continue;
                    }
                }
                bool next = offset + 1 < value.Length && ArabicJoins(character, value[offset + 1], forms);
                string glyph = letter[(previous ? 2 : 0) + (next ? 1 : 0)];
                if (glyph.Length == 0) return null;
                glyphs.Add(glyph);
            }
            glyphs.Reverse();
            string displayed = String.Concat(glyphs);
            if (!fonts.SupportsLegacyOutput(family, displayed)) return null;
            if (line != 0) Add(output, Plain("\r"));
            Add(output, new Part { Source = lines[line], Display = displayed, Font = family,
                Legacy = true, KeepFont = keepFont });
        }
        return output;
    }

    static bool ArabicJoins(char first, char second, Dictionary<string, string[]> forms)
    {
        string[] left, right;
        return forms.TryGetValue(first.ToString(), out left) && left[1].Length != 0 &&
            forms.TryGetValue(second.ToString(), out right) && right[2].Length != 0;
    }

    internal List<Part> Render(string text, string sourceFont, bool useLegacy, string han,
        IEnumerable<string> replacementFonts = null, IDictionary<string, string[]> scriptFonts = null)
    {
        var parts = new List<Part>();
        foreach (var run in fonts.Split(text)) {
            string value = run.Item2;
            if (!x3BasicPlane || x3Inline || !value.Any(NeedsX3Fallback)) {
                RenderRun(parts, run.Item1, value, sourceFont, useLegacy, han, replacementFonts, scriptFonts);
                continue;
            }

            // X3 rewrites these graphemes below. Resolve the font for their
            // final display text, independently of the surrounding run.
            int start = 0, offset = 0;
            foreach (string element in Elements(value)) {
                if (element.Any(NeedsX3Fallback)) {
                    if (start < offset)
                        RenderRun(parts, run.Item1, value.Substring(start, offset - start), sourceFont,
                            useLegacy, han, replacementFonts, scriptFonts);
                    Add(parts, Plain(element));
                    start = offset + element.Length;
                }
                offset += element.Length;
            }
            if (start < value.Length)
                RenderRun(parts, run.Item1, value.Substring(start), sourceFont, useLegacy, han, replacementFonts, scriptFonts);
        }
        return x3BasicPlane ? RenderBasicPlane(parts) : parts;
    }

    void RenderRun(List<Part> parts, GlyphFontResolver.Profile profile, string value, string sourceFont, bool useLegacy,
        string han, IEnumerable<string> replacementFonts, IDictionary<string, string[]> scriptFonts)
    {
        string[] matching;
        string key = fonts.ScopeKey(profile, value);
        var candidates = scriptFonts == null ? replacementFonts :
            key != null && scriptFonts.TryGetValue(key, out matching) ? matching : null;
        var rendered = RenderReplacement(value, profile, candidates) ??
            (useLegacy && profile != null ? LegacyParts(value, profile, profile.Legacy) : null);
        if (rendered == null) {
            Add(parts, Plain(value, fonts.SelectUnicode(profile, value, sourceFont, han)));
        } else {
            foreach (var part in rendered) Add(parts, part);
        }
    }

    internal List<Part> RenderClipboard(string text, string family, string han,
        IEnumerable<string> replacementFonts, IDictionary<string, string[]> scriptFonts)
    {
        GlyphFontResolver.Profile profile;
        var reverse = LegacyReverseRules(family, out profile);
        if (reverse == null || reverse.Count == 0)
            return Render(text, family, true, han, replacementFonts, scriptFonts);

        var slots = new HashSet<char>(reverse.Keys.SelectMany(key => key));
        bool nativeTyping = fonts.HasNativeTyping(family);
        Func<char, bool> isEncoded = c => slots.Contains(c) &&
            (!nativeTyping || fonts.IsEncodedTypingSlot(family, c));
        var result = new List<Part>();
        for (int first = 0; first < text.Length;) {
            bool encoded = isEncoded(text[first]);
            int end = first + 1;
            while (end < text.Length && isEncoded(text[end]) == encoded) end++;
            string value = text.Substring(first, end - first);
            if (!encoded) {
                foreach (var part in Render(value, family, true, han, replacementFonts, scriptFonts)) Add(result, part);
            } else {
                var recovered = DecodeLegacy(value, family, profile, reverse);
                if (recovered == null) {
                    foreach (var part in RetainEncodedRun(value, profile, profile.FindLegacy(family),
                        replacementFonts, scriptFonts)) Add(result, part);
                } else {
                    foreach (var part in Render(SourceText(recovered), "", true, han, replacementFonts, scriptFonts))
                        Add(result, part);
                }
            }
            first = end;
        }
        return result;
    }

    List<Part> RenderBasicPlane(List<Part> parts)
    {
        if (!parts.Any(part => part.Display.Any(NeedsX3Fallback))) return parts;
        var output = new List<Part>();
        foreach (var part in parts) {
            if (part.Source != part.Display || !part.Display.Any(NeedsX3Fallback)) { Add(output, part); continue; }
            foreach (string element in Elements(part.Source)) {
                // X3 can print directional controls as visible glyphs.
                // Keep them in the editable Unicode and out of the drawing.
                if (element.Length == 1 && IsBidiControl(element[0])) {
                    Add(output, new Part { Source = element, Display = "", Font = "", KeepFont = true });
                    continue;
                }
                if (!element.Any(Char.IsSurrogate)) {
                    string visible = element.TrimEnd('\ufe0e', '\ufe0f');
                    if (visible.Length == 0 || visible == element) {
                        Add(output, Plain(element, part.Font, part.Opaque, part.KeepFont));
                    } else {
                        // X3 may hide a BMP glyph followed by an emoji presentation selector.
                        // Keep the selector in the editable source and draw the base character.
                        string family = fonts.SelectUnicode(null, visible, "", "");
                        Add(output, new Part { Source = element, Display = visible,
                            Font = family.Length == 0 ? part.Font : family, Opaque = part.Opaque,
                            KeepFont = part.KeepFont });
                    }
                    continue;
                }
                if (x3Inline) {
                    string family = fonts.SelectUnicode(null, element, part.Font, "");
                    if (family.Length > 0 && GlyphPdfLayout.InlineGlyph(element, family) != null) {
                        Add(output, new Part { Source = element, Display = "\u00a0", Font = part.Font, InlineFont = family, KeepFont = true });
                        continue;
                    }
                }
                var scalars = new List<string>();
                for (int i = 0; i < element.Length; i++) {
                    if (Char.IsSurrogatePair(element, i)) scalars.Add(Char.ConvertToUtf32(element, i++).ToString("X4"));
                    else scalars.Add(((int)element[i]).ToString("X4"));
                }
                string label = "[U+" + String.Join(" U+", scalars.ToArray()) + "]";
                Add(output, new Part { Source = element, Display = label,
                    Font = fonts.SelectUnicode(null, label, "", ""), KeepFont = true });
            }
        }
        return output;
    }

    static bool NeedsX3Fallback(char c)
    {
        return Char.IsSurrogate(c) || IsBidiControl(c) || c == '\ufe0e' || c == '\ufe0f';
    }

    static bool IsBidiControl(char c)
    {
        return c == '\u061c' || c == '\u200e' || c == '\u200f' ||
            c >= '\u202a' && c <= '\u202e' || c >= '\u2066' && c <= '\u2069';
    }

    internal Dictionary<string, string[]> SelectionFonts(List<Part> original, IList<FontRange> ranges,
        int start, int end)
    {
        var offers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        int offset = 0, firstRange = 0;
        foreach (Part part in original) {
            int partEnd = offset + part.Display.Length;
            if (partEnd > start && offset < end) {
                while (firstRange < ranges.Count && ranges[firstRange].End <= offset) firstRange++;
                for (int index = firstRange; index < ranges.Count && ranges[index].Start < partEnd; index++) {
                    var range = ranges[index];
                    int first = Math.Max(start, Math.Max(offset, range.Start));
                    int last = Math.Min(end, Math.Min(partEnd, range.End));
                    if (first >= last || range.Font.Length == 0) continue;
                    string source = part.Legacy || part.Source != part.Display
                        ? part.Source : part.Source.Substring(first - offset, last - first);
                    if (part.Opaque && !Recognizes(source)) {
                        var legacyProfile = fonts.LegacyProfile(range.Font);
                        if (legacyProfile != null)
                            Remember(offers, legacyProfile.Id, range.Font);
                        continue;
                    }
                    foreach (var run in fonts.Split(source)) {
                        string key = fonts.ScopeKey(run.Item1, run.Item2);
                        if (key != null) Remember(offers, key, range.Font);
                    }
                }
            }
            offset = partEnd;
        }
        return offers.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.Ordinal);
    }

    static void Remember(Dictionary<string, List<string>> offers, string script, string family)
    {
        List<string> families;
        if (!offers.TryGetValue(script, out families)) offers[script] = families = new List<string>();
        if (!families.Contains(family, StringComparer.OrdinalIgnoreCase)) families.Add(family);
    }

    internal sealed class FontRange
    {
        internal int Start;
        internal int End;
        internal string Font;
        internal int Style;
    }

    sealed class StyleBand
    {
        internal FontRange Range;
        internal int Through;
    }

    internal List<Part> ApplySelectionStyles(List<Part> original, IList<FontRange> ranges, List<Part> pasted,
        int start, int end, string han)
    {
        if (!ranges.Any(range => range.Style > 0) || pasted.Any(part => part.Opaque)) return pasted;
        var bands = new Dictionary<string, List<StyleBand>>(StringComparer.Ordinal);
        int offset = 0, firstRange = 0;
        foreach (var part in original) {
            int tail = offset + part.Display.Length;
            while (firstRange < ranges.Count && ranges[firstRange].End <= offset) firstRange++;
            for (int i = firstRange; i < ranges.Count && ranges[i].Start < tail; i++) {
                var range = ranges[i];
                int first = Math.Max(start, Math.Max(range.Start, offset));
                int last = Math.Min(end, Math.Min(range.End, tail));
                if (first >= last) continue;
                var legacy = part.Opaque ? fonts.LegacyProfile(range.Font) : null;
                string value = part.Legacy || part.Source != part.Display ? part.Source :
                    part.Source.Substring(first - offset, last - first);
                var runs = legacy == null ? fonts.Split(value) : new[] { Tuple.Create(legacy, value) };
                foreach (var run in runs) {
                    string key = fonts.ScopeKey(run.Item1, run.Item2) ?? "";
                    List<StyleBand> scoped;
                    if (!bands.TryGetValue(key, out scoped)) bands[key] = scoped = new List<StyleBand>();
                    int length = Elements(run.Item2).Count();
                    var previous = scoped.LastOrDefault();
                    if (previous != null && previous.Range == range) previous.Through += length;
                    else scoped.Add(new StyleBand { Range = range, Through = length + (previous == null ? 0 : previous.Through) });
                }
            }
            offset = tail;
        }
        string incoming = SourceText(pasted);
        var incomingRuns = fonts.Split(incoming).Select(run => new {
            Text = Elements(run.Item2).ToArray(), Key = fonts.ScopeKey(run.Item1, run.Item2) ?? ""
        }).ToArray();
        var totals = incomingRuns.GroupBy(run => run.Key).ToDictionary(group => group.Key, group => group.Sum(run => run.Text.Length));
        var consumed = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<Part>();
        foreach (var run in incomingRuns) {
            List<StyleBand> scoped;
            if (!bands.TryGetValue(run.Key, out scoped)) scoped = null;
            int used;
            consumed.TryGetValue(run.Key, out used);
            int next = 0, band = 0;
            while (next < run.Text.Length) {
                int first = next;
                FontRange style = null;
                if (scoped == null) next = run.Text.Length;
                else {
                    int total = totals[run.Key];
                    int oldTotal = scoped.Last().Through;
                    // Distribute changed text lengths across the existing bands of this script.
                    while ((long)(used + first) * oldTotal >= (long)scoped[band].Through * total) band++;
                    style = scoped[band].Range;
                    while (next < run.Text.Length && (long)(used + next) * oldTotal < (long)scoped[band].Through * total) next++;
                }
                string value = String.Concat(run.Text.Skip(first).Take(next - first));
                foreach (var part in Render(value, "", true, han, style == null ? null : new[] { style.Font })) {
                    if (style != null) part.Style = style.Style;
                    Add(result, part);
                }
            }
            consumed[run.Key] = used + next;
        }
        return result;
    }

    internal void ApplyEditorStyles(List<RangeEdit> changes, IList<FontRange> ranges)
    {
        if (!ranges.Any(range => range.Style > 0)) return;
        foreach (var change in changes) {
            int before = change.End - change.Start, after = DisplayText(change.Parts).Length;
            if (change.FormatOnly || before == 0 || after == 0) continue;
            int position = 0, band = 0;
            var output = new List<Part>();
            foreach (var part in change.Parts) {
                int length = part.Display.Length;
                int[] boundaries = part.Legacy || part.Opaque || part.Source != part.Display
                    ? new[] { 0 } : fonts.GraphemeBoundaries(part.Display);
                for (int i = 0; i < boundaries.Length;) {
                    int start = boundaries[i], j = i;
                    int style = StyleAt(ranges, ref band, change.Start + (int)((long)(position + start) * before / after));
                    while (++j < boundaries.Length && style == StyleAt(ranges, ref band,
                        change.Start + (int)((long)(position + boundaries[j]) * before / after))) { }
                    int end = j == boundaries.Length ? length : boundaries[j];
                    var piece = start == 0 && end == length ? new Part {
                        Source = part.Source, Display = part.Display, Font = part.Font, Legacy = part.Legacy,
                        Opaque = part.Opaque, KeepFont = part.KeepFont, InlineFont = part.InlineFont
                    } : Slice(part, start, end - start);
                    piece.Style = style;
                    Add(output, piece);
                    i = j;
                }
                position += length;
            }
            change.Parts = output;
        }
    }

    static int StyleAt(IList<FontRange> ranges, ref int band, int offset)
    {
        while (band < ranges.Count && ranges[band].End <= offset) band++;
        return band < ranges.Count && ranges[band].Start <= offset ? ranges[band].Style : 0;
    }

    IEnumerable<string> Elements(string text)
    {
        int[] boundaries = fonts.GraphemeBoundaries(text);
        for (int i = 0; i < boundaries.Length; i++) {
            int end = i + 1 == boundaries.Length ? text.Length : boundaries[i + 1];
            yield return text.Substring(boundaries[i], end - boundaries[i]);
        }
    }

    internal static List<Part> NativeParts(string text, IEnumerable<FontRange> ranges)
    {
        var output = new List<Part>();
        int offset = 0;
        foreach (var range in ranges) {
            if (range.Start > offset) Add(output, Plain(text.Substring(offset, range.Start - offset)));
            Add(output, Plain(text.Substring(range.Start, range.End - range.Start),
                range.Font, false, range.Font.Length != 0));
            offset = range.End;
        }
        if (offset < text.Length) Add(output, Plain(text.Substring(offset)));
        return output;
    }

    List<Part> RenderReplacement(string text, GlyphFontResolver.Profile profile, IEnumerable<string> candidates)
    {
        if (candidates == null) return null;
        foreach (string family in candidates) {
            var legacy = profile != null && fonts.LegacyProfile(family) == profile ? profile.FindLegacy(family) : null;
            if (legacy != null) {
                var encoded = LegacyParts(text, profile, legacy.Family, true);
                if (encoded != null) return encoded;
            } else if (fonts.SupportsUnicode(family, text)) {
                return new List<Part> { Plain(text, family, false, true) };
            }
        }
        return null;
    }

    internal static string[] SavedFonts(List<Part> original)
    {
        return original.SelectMany(part => Enumerable.Repeat(part.Font, part.Source.Length)).ToArray();
    }

    static IEnumerable<Tuple<string, string>> FontSpans(string text, string[] choices)
    {
        int start = 0;
        for (int end = 1; end <= text.Length; end++) {
            if (end < text.Length && choices[end] == choices[start]) continue;
            yield return Tuple.Create(text.Substring(start, end - start), choices[start]);
            start = end;
        }
    }

    internal List<Part> RenderEdit(string edited, bool useLegacy, string[] choices)
    {
        return RenderEdit(edited, useLegacy, choices, HanContext(edited));
    }

    List<Part> RenderEdit(string edited, bool useLegacy, string[] choices, string han)
    {
        var parts = new List<Part>();
        foreach (var span in FontSpans(edited, choices)) {
            var selected = span.Item2.Length == 0 ? null : new[] { span.Item2 };
            foreach (var part in Render(span.Item1, "", useLegacy, han, selected)) Add(parts, part);
        }
        return parts;
    }

    internal sealed class RangeEdit
    {
        internal int Start;
        internal int End;
        internal bool FormatOnly;
        internal List<Part> Parts;
    }

    static bool IsRetained(int[] positions, int start, int length, int newStart)
    {
        for (int i = 0; i < length; i++)
            if (positions[start + i] != newStart + i) return false;
        return true;
    }

    bool JoinsChangedText(Part part, string edited, string[] choices, int[] origins,
        int newStart, int oldStart, int length)
    {
        var profile = fonts.LegacyProfile(part.Font);
        var face = profile == null ? null : profile.FindLegacy(part.Font);
        EncodingProfile encoding;
        if (face == null || !encodings.TryGetValue(face.Encoding, out encoding) || encoding.contextual == null)
            return false;
        int before = newStart - 1, after = newStart + length;
        return before >= 0 && origins[before] != oldStart - 1 &&
                   profile.Contains(edited[before]) && choices[before] == part.Font ||
               after < edited.Length && origins[after] != oldStart + length &&
                   profile.Contains(edited[after]) && choices[after] == part.Font;
    }

    internal List<Part> PlanEdit(List<Part> original, string edited, bool useLegacy,
        string[] oldFonts, string[] choices, int[] origins, out List<RangeEdit> edits, ISet<int> replacedLocked = null)
    {
        var output = new List<Part>();
        var changes = new List<RangeEdit>();
        edits = changes;
        string originalSource = SourceText(original);
        string originalDisplay = DisplayText(original);
        string han = HanContext(edited);
        var editedBoundaries = new bool[edited.Length + 1];
        foreach (int boundary in fonts.GraphemeBoundaries(edited)) editedBoundaries[boundary] = true;
        editedBoundaries[edited.Length] = true;
        var positions = Enumerable.Repeat(-1, originalSource.Length).ToArray();
        for (int position = 0; position < origins.Length; position++) {
            int origin = origins[position];
            if (origin >= 0 && edited[position] == originalSource[origin] && choices[position] == oldFonts[origin])
                positions[origin] = position;
        }
        int oldCursor = 0, newCursor = 0, offset = 0;
        var inlineOffsets = new List<int>();
        foreach (var part in original) {
            if (part.InlineFont != null) inlineOffsets.Add(offset);
            offset += part.Display.Length;
        }
        Action<int, int> flush = (oldEnd, newEnd) => {
            if (oldCursor == oldEnd && newCursor == newEnd) return;
            var rendered = RenderEdit(edited.Substring(newCursor, newEnd - newCursor), useLegacy,
                choices.Skip(newCursor).Take(newEnd - newCursor).ToArray(), han);
            changes.Add(new RangeEdit { Start = oldCursor, End = oldEnd, Parts = rendered,
                FormatOnly = DisplayText(rendered) == originalDisplay.Substring(oldCursor, oldEnd - oldCursor) &&
                    !inlineOffsets.Any(position => oldCursor <= position && position < oldEnd) });
            foreach (Part part in rendered) Add(output, part);
        };
        int sourceOffset = 0, displayOffset = 0;
        foreach (Part part in original) {
            bool atomic = part.Legacy || part.Opaque || part.Source != part.Display;
            if (part.Opaque && part.Source.Length != 0) {
                int position = positions[sourceOffset];
                if ((position < newCursor || !IsRetained(positions, sourceOffset, part.Source.Length, position)) &&
                    (replacedLocked == null || !replacedLocked.Contains(sourceOffset)))
                    throw new InvalidDataException("The locked legacy text needs its original Unicode before it can be edited.");
            }
            bool updateLabel = x3Inline && !part.Opaque && part.InlineFont == null &&
                part.Display.StartsWith("[U+", StringComparison.Ordinal) && part.Source.Any(Char.IsSurrogate);
            int[] boundaries = updateLabel ? new int[0] : atomic ? new[] { 0 } : fonts.GraphemeBoundaries(part.Source);
            for (int index = 0; index < boundaries.Length; index++) {
                int start = boundaries[index];
                int length = (index + 1 == boundaries.Length ? part.Source.Length : boundaries[index + 1]) - start;
                if (length == 0) continue;
                int newStart = positions[sourceOffset + start];
                if (newStart < newCursor) continue;
                if (!IsRetained(positions, sourceOffset + start, length, newStart) ||
                        !part.Opaque && (!editedBoundaries[newStart] || !editedBoundaries[newStart + length])) continue;
                if (part.Legacy && JoinsChangedText(part, edited, choices, origins, newStart, sourceOffset, length))
                    continue;
                int last = index + 1;
                while (last < boundaries.Length) {
                    int nextEnd = last + 1 == boundaries.Length ? part.Source.Length : boundaries[last + 1];
                    if (!IsRetained(positions, sourceOffset + boundaries[last],
                            nextEnd - boundaries[last], newStart + length) ||
                        !editedBoundaries[newStart + nextEnd - start]) break;
                    length = nextEnd - start;
                    last++;
                }
                index = last - 1;
                int oldStart = displayOffset + (atomic ? 0 : start);
                flush(oldStart, newStart);
                var retained = atomic ? part : Slice(part, start, length);
                Add(output, retained);
                oldCursor = oldStart + retained.Display.Length;
                newCursor = newStart + retained.Source.Length;
            }
            sourceOffset += part.Source.Length;
            displayOffset += part.Display.Length;
        }
        flush(originalDisplay.Length, edited.Length);
        return output;
    }

    internal string HanContext(string text)
    {
        var ids = text.Select(fonts.Script).Where(p => p != null).Select(p => p.Id).Distinct().ToArray();
        bool kana = ids.Contains("KANA"), hangul = ids.Contains("HANGUL");
        return kana == hangul ? "" : kana ? "KANA" : "HANGUL";
    }

    internal bool Recognizes(string text) { return text.Any(c => fonts.Script(c) != null || Char.IsSurrogate(c)); }

    internal List<Part> ReadUnmanagedLegacy(string displayed, string family)
    {
        GlyphFontResolver.Profile profile;
        var reverse = LegacyReverseRules(family, out profile);
        return reverse == null ? null : DecodeLegacy(displayed, family, profile, reverse);
    }

    Dictionary<string, string[]> LegacyReverseRules(string family, out GlyphFontResolver.Profile profile)
    {
        profile = fonts.LegacyProfile(family);
        var script = profile;
        var face = script == null ? null : script.FindLegacy(family);
        Dictionary<string, string> rules;
        if (face == null || !face.FingerprintMatched || String.Equals(family, face.OriginalFamily, StringComparison.OrdinalIgnoreCase)
                || !maps.TryGetValue(face.Encoding, out rules)) return null;

        return rules.Where(rule => rule.Value.Length != 0 && rule.Key.Any(script.Contains)
                && !rule.Value.Any(script.Contains))
            .GroupBy(rule => rule.Value, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(rule => rule.Key).Distinct().ToArray(),
                StringComparer.Ordinal);
    }

    List<Part> DecodeLegacy(string displayed, string family, GlyphFontResolver.Profile profile,
        Dictionary<string, string[]> reverse)
    {
        if (reverse.Count == 0) return null;
        int max = reverse.Keys.Max(key => key.Length);
        // Distinct segmentations may spell the same Unicode text. Share suffixes
        // so equality does not require copying every possible decoded string.
        const int missing = -1, ambiguous = -2;
        var suffixes = new int[displayed.Length + 1];
        var nodes = new List<Tuple<char, int>> { null };
        var interned = new Dictionary<Tuple<char, int>, int>();
        for (int offset = displayed.Length - 1; offset >= 0; offset--) {
            int result = missing;
            int largest = Char.IsWhiteSpace(displayed[offset]) ? 1 : Math.Min(max, displayed.Length - offset);
            for (int size = largest; size > 0 && result != ambiguous; size--) {
                int tail = suffixes[offset + size];
                if (tail == missing) continue;
                string encoded = displayed.Substring(offset, size);
                string[] candidates;
                if (Char.IsWhiteSpace(encoded[0])) candidates = new[] { encoded };
                else if (!reverse.TryGetValue(encoded, out candidates)) continue;
                if (tail == ambiguous) { result = ambiguous; break; }
                foreach (string candidate in candidates) {
                    int head = tail;
                    for (int i = candidate.Length - 1; i >= 0; i--) {
                        var node = Tuple.Create(candidate[i], head);
                        if (!interned.TryGetValue(node, out head)) {
                            head = nodes.Count;
                            interned.Add(node, head);
                            nodes.Add(node);
                        }
                    }
                    if (result != missing && result != head) { result = ambiguous; break; }
                    result = head;
                }
            }
            suffixes[offset] = result;
        }
        if (suffixes[0] < 0) return null;
        var source = new StringBuilder();
        for (int head = suffixes[0]; head != 0; head = nodes[head].Item2) source.Append(nodes[head].Item1);
        var restored = LegacyParts(source.ToString(), profile, family, true);
        return restored != null && DisplayText(restored) == displayed ? restored : null;
    }

    IEnumerable<Part> SplitTypedLegacy(Part part)
    {
        if (!fonts.HasNativeTyping(part.Font)) {
            yield return part;
            yield break;
        }
        for (int first = 0; first < part.Display.Length;) {
            bool encoded = fonts.IsEncodedTypingSlot(part.Font, part.Display[first]);
            int end = first + 1;
            while (end < part.Display.Length && fonts.IsEncodedTypingSlot(part.Font, part.Display[end]) == encoded)
                end++;
            yield return Plain(part.Display.Substring(first, end - first), part.Font, encoded, true);
            first = end;
        }
    }

    internal List<Part> ReadUnmanaged(string displayed, IList<FontRange> ranges, bool opaque)
    {
        var original = NativeParts(displayed, ranges);
        if (!opaque) return original;
        var recovered = new List<Part>();
        foreach (var part in original.SelectMany(SplitTypedLegacy)) {
            if (part.Font.Length == 0) {
                part.Opaque = true;
                Add(recovered, part);
                continue;
            }
            if (!fonts.IsLegacyFamily(part.Font) || fonts.HasNativeTyping(part.Font) && !part.Opaque) {
                Add(recovered, part);
                continue;
            }
            GlyphFontResolver.Profile profile;
            var reverse = LegacyReverseRules(part.Font, out profile);
            var restored = reverse == null ? null : DecodeLegacy(part.Display, part.Font, profile, reverse);
            if (restored != null) {
                foreach (var run in restored) Add(recovered, run);
                continue;
            }
            if (reverse != null && reverse.Count > 0 && reverse.Keys.All(key => !key.Any(Char.IsWhiteSpace))) {
                for (int first = 0; first < part.Display.Length;) {
                    bool space = Char.IsWhiteSpace(part.Display[first]);
                    int end = first + 1;
                    while (end < part.Display.Length && Char.IsWhiteSpace(part.Display[end]) == space) end++;
                    string token = part.Display.Substring(first, end - first);
                    var decoded = space ? null : DecodeLegacy(token, part.Font, profile, reverse);
                    if (decoded != null) {
                        foreach (var run in decoded) Add(recovered, run);
                    } else {
                        var kept = Plain(token, part.Font, !space, true);
                        kept.Legacy = true;
                        Add(recovered, kept);
                    }
                    first = end;
                }
                continue;
            }
            part.Legacy = true;
            part.Opaque = true;
            Add(recovered, part);
        }
        return recovered;
    }

    internal List<Part> BrowserRun(string displayed, string original, string family, IEnumerable<string> replacementFonts = null,
        IDictionary<string, string[]> scriptFonts = null)
    {
        var profile = fonts.LegacyProfile(family);
        if (profile == null)
            throw new InvalidDataException("This copy needs a different font. Copy the original Unicode from Glyph Order and try again.");
        var sourceFace = profile.FindLegacy(family);
        if (original != null) {
            original = CanonicalLines(original);
            var encoded = LegacyParts(original, profile, sourceFace.Family);
            if (encoded != null && DisplayText(encoded) == displayed)
                return Render(original, "", true, HanContext(original), replacementFonts, scriptFonts);
        }
        if (String.Equals(family, sourceFace.OriginalFamily, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Copy the original Unicode to use Glyph Order's repaired font for this text.");
        return RetainEncodedRun(displayed, profile, sourceFace, replacementFonts, scriptFonts);
    }

    List<Part> RetainEncodedRun(string displayed, GlyphFontResolver.Profile profile,
        GlyphFontResolver.LegacyFace sourceFace, IEnumerable<string> replacementFonts, IDictionary<string, string[]> scriptFonts)
    {
        string[] matching;
        var candidates = scriptFonts == null ? replacementFonts :
            scriptFonts.TryGetValue(profile.Id, out matching) ? matching : null;
        var preferred = candidates == null ? null :
            candidates.Select(profile.FindLegacy).FirstOrDefault(face =>
                face != null && face.Encoding == sourceFace.Encoding &&
                fonts.SupportsLegacyOutput(face.Family, displayed));
        return new List<Part> { new Part {
            Source = displayed, Display = displayed, Font = (preferred ?? sourceFace).Family,
            Legacy = true, Opaque = true, KeepFont = preferred != null
        } };
    }

    internal string Pack(List<Part> parts)
    {
        if (parts.Count == 0) return "";
        byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(new SavedSource { Version = 1, Parts = parts }));
        using (var buffer = new MemoryStream()) {
            using (var stream = new GZipStream(buffer, CompressionMode.Compress, true)) stream.Write(bytes, 0, bytes.Length);
            return Convert.ToBase64String(buffer.ToArray());
        }
    }

    internal List<Part> Unpack(string packed, string current, bool opaque)
    {
        if (String.IsNullOrWhiteSpace(packed)) return new List<Part> { Plain(current, "", opaque) };
        try {
            using (var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress))
            using (var reader = new StreamReader(zip, Encoding.UTF8)) {
                var serialized = new StringBuilder();
                var buffer = new char[8192];
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) > 0) {
                    if (serialized.Length + count > serializer.MaxJsonLength) throw new InvalidDataException();
                    serialized.Append(buffer, 0, count);
                }
                var state = serializer.Deserialize<SavedSource>(serialized.ToString());
                if (state == null || state.Version != 1 || state.Parts == null ||
                    state.Parts.Any(p => p == null || p.Display == null || p.Source == null || p.Font == null))
                    throw new InvalidDataException();
                return Reconcile(state.Parts, current);
            }
        } catch (Exception error) {
            if (error is InvalidDataException && error.Message.StartsWith("This text", StringComparison.Ordinal)) throw;
            throw new InvalidDataException("This text object's saved Unicode source could not be read. The drawing was left unchanged.");
        }
    }

    static Part Slice(Part value, int offset, int count)
    {
        if (offset == 0 && count == value.Display.Length) return value;
        if ((value.Legacy || value.Source != value.Display) && !value.Opaque) throw new InvalidDataException(
            "This text selection cuts through a converted character. Use Edit Glyph Order Text to change the original Unicode.");
        return Plain(value.Display.Substring(offset, count), value.Font, value.Opaque, value.KeepFont);
    }

    internal static List<Part> Replace(List<Part> parts, int start, int end, List<Part> insert)
    {
        var output = new List<Part>();
        int offset = 0;
        bool inserted = false;
        foreach (Part part in parts) {
            int tail = offset + part.Display.Length;
            if (tail <= start) Add(output, part);
            else if (offset >= end) {
                if (!inserted) { foreach (Part item in insert) Add(output, item); inserted = true; }
                Add(output, part);
            } else {
                if (offset < start) Add(output, Slice(part, 0, start - offset));
                if (!inserted) { foreach (Part item in insert) Add(output, item); inserted = true; }
                if (tail > end) Add(output, Slice(part, end - offset, tail - end));
            }
            offset = tail;
        }
        if (!inserted) foreach (Part item in insert) Add(output, item);
        return output;
    }

    internal static void Difference(string before, string after, out int first, out int oldEnd, out int newEnd)
    {
        first = 0;
        while (first < before.Length && first < after.Length && before[first] == after[first]) first++;
        if (first > 0 && Char.IsHighSurrogate(before[first - 1])) first--;
        oldEnd = before.Length;
        newEnd = after.Length;
        while (oldEnd > first && newEnd > first && before[oldEnd - 1] == after[newEnd - 1]) { oldEnd--; newEnd--; }
        if (oldEnd < before.Length && Char.IsLowSurrogate(before[oldEnd])) { oldEnd++; newEnd++; }
    }

    static List<Part> Reconcile(List<Part> saved, string current)
    {
        string previous = DisplayText(saved);
        if (previous == current) return saved;
        int first, oldEnd, newEnd;
        Difference(previous, current, out first, out oldEnd, out newEnd);
        // A direct edit may add Unicode or remove whole encoded characters.
        // Refuse to infer the source if it edits the inside of a legacy character.
        try {
            return Replace(saved, first, oldEnd, new List<Part> { Plain(current.Substring(first, newEnd - first)) });
        } catch (InvalidDataException) {
            throw new InvalidDataException("This text was changed inside a legacy character. Undo the direct change in CorelDRAW, then edit the saved source with Glyph Order.");
        }
    }

    internal string ShowEditor(IWin32Window owner, List<Part> originalParts, string original, bool useLegacy,
        string[] initialFonts, out string[] selectedFonts, out int[] sourcePositions, out ISet<int> replacedLocked)
    {
        using (var dialog = new Form { Text = "Edit Glyph Order Text", Width = 900, Height = 600,
            StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MinimumSize = new Size(460, 410) })
        using (var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1, Padding = new Padding(12) })
        using (var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical,
            SplitterWidth = 8 })
        using (var editor = new RichTextBox { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 15),
            DetectUrls = false, AcceptsTab = true, HideSelection = false, Text = original })
        using (var previewGroup = new GroupBox { Text = "Drawing preview", Dock = DockStyle.Fill })
        using (var preview = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true,
            BackColor = SystemColors.Window, DetectUrls = false, Font = new Font("Segoe UI", 15) })
        using (var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true })
        using (var field = new Label { Text = "Font for selected text", AutoSize = true, Anchor = AnchorStyles.Left })
        using (var fontSelector = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 186 })
        using (var direction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 145, AccessibleName = "Paragraph direction" })
        using (var previewToggle = new Button { Text = "Show preview", AutoSize = true, CausesValidation = false })
        using (var replaceLocked = new Button { Text = "Replace locked text", AutoSize = true, CausesValidation = false })
        using (var notice = new Label { AutoSize = true, Anchor = AnchorStyles.Left })
        using (var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true })
        using (var apply = new Button { Text = "Apply to drawing", AutoSize = true, DialogResult = DialogResult.OK })
        using (var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel })
        using (var title = new Label { Text = "Edit, type, or paste Unicode text.", AutoSize = true })
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            fontSelector.Items.Add("Automatic");
            fontSelector.Items.AddRange(fonts.Installed.ToArray());
            fontSelector.SelectedIndex = 0;
            toolbar.Controls.Add(field);
            toolbar.Controls.Add(fontSelector);
            direction.Items.AddRange(new[] { "Auto direction", "Left to right", "Right to left" });
            direction.SelectedIndex = 0;
            toolbar.Controls.Add(direction);
            toolbar.Controls.Add(previewToggle);
            toolbar.Controls.Add(replaceLocked);
            toolbar.Controls.Add(notice);
            previewGroup.Controls.Add(preview);
            split.Panel1.Controls.Add(editor);
            split.Panel2.Controls.Add(previewGroup);
            split.Panel2Collapsed = true;
            buttons.Controls.Add(apply);
            buttons.Controls.Add(cancel);
            layout.Controls.Add(title, 0, 0);
            layout.Controls.Add(toolbar, 0, 1);
            layout.Controls.Add(split, 0, 2);
            layout.Controls.Add(buttons, 0, 3);
            dialog.Controls.Add(layout);
            dialog.CancelButton = cancel;
            bool formatting = false;
            bool formatPending = false;
            string previous = original;
            string[] choices = (string[])initialFonts.Clone();
            int[] origins = Enumerable.Range(0, original.Length).ToArray();
            var locked = originalParts.SelectMany(part => Enumerable.Repeat(part.Opaque, part.Source.Length)).ToArray();
            var replacements = new HashSet<int>();
            var lockedSpans = new Dictionary<int, Part>();
            int oldOffset = 0;
            foreach (var part in originalParts) {
                if (part.Opaque && part.Source.Length > 0) lockedSpans.Add(oldOffset, part);
                oldOffset += part.Source.Length;
            }
            replaceLocked.Visible = lockedSpans.Count > 0;
            Func<int, bool> isLocked = index => origins[index] >= 0 && locked[origins[index]];
            if (locked.Any(value => value)) title.Text = "Locked legacy text is preserved. You can edit the surrounding text.";
            Action trackText = () => {
                string text = CanonicalLines(editor.Text);
                if (text == previous) return;
                int first, oldEnd, end;
                Difference(previous, text, out first, out oldEnd, out end);
                string inherited = "";
                if (oldEnd > first) {
                    if (Enumerable.Range(first, oldEnd - first).All(i => choices[i] == choices[first]))
                        inherited = choices[first];
                } else if (first > 0 && (oldEnd == previous.Length || choices[first - 1] == choices[oldEnd])) {
                    inherited = choices[first - 1];
                } else if (first == 0 && previous.Length != 0) {
                    inherited = choices[0];
                }
                choices = choices.Take(first).Concat(Enumerable.Repeat(inherited, end - first))
                    .Concat(choices.Skip(oldEnd)).ToArray();
                origins = text == original ? Enumerable.Range(0, original.Length).ToArray() :
                    origins.Take(first).Concat(Enumerable.Repeat(-1, end - first)).Concat(origins.Skip(oldEnd)).ToArray();
                previous = text;
            };
            Action format = () => {
                if (formatting) return;
                formatting = true;
                try {
                    trackText();
                    FormatEditor(editor, choices, Enumerable.Range(0, previous.Length).Select(isLocked).ToArray());
                    if (split.Panel2Collapsed) return;
                    List<RangeEdit> previewChanges;
                    var rendered = PlanEdit(originalParts, previous, useLegacy, initialFonts, choices, origins, out previewChanges, replacements);
                    string displayed = String.Concat(rendered.Select(part => part.InlineFont == null ? part.Display : part.Source));
                    if (CanonicalLines(preview.Text) != displayed) preview.Text = displayed;
                    var previewFonts = rendered.SelectMany(part => Enumerable.Repeat(part.InlineFont ?? part.Font,
                        part.InlineFont == null ? part.Display.Length : part.Source.Length)).ToArray();
                    FormatControl(preview, FontSpans(displayed, previewFonts), previous);
                }
                finally { formatting = false; }
            };
            replaceLocked.Click += (sender, args) => {
                trackText();
                int cursor = editor.SelectionStart;
                if (cursor == previous.Length || !isLocked(cursor)) {
                    notice.Text = "Click inside the locked text first.";
                    return;
                }
                var span = lockedSpans.First(pair => pair.Key <= origins[cursor] && origins[cursor] < pair.Key + pair.Value.Source.Length);
                int first = Array.IndexOf(origins, span.Key);
                int length = span.Value.Source.Length;
                string[] readings = RecoveryChoices(span.Value.Display, span.Value.Font);
                string replacement = ReadReplacementUnicode(dialog, readings);
                if (replacement == null) return;
                formatting = true;
                try {
                    editor.Select(first, length);
                    editor.SelectionProtected = false;
                    editor.SelectedText = replacement;
                    replacements.Add(span.Key);
                    choices = choices.Take(first).Concat(Enumerable.Repeat("", replacement.Length)).Concat(choices.Skip(first + length)).ToArray();
                    origins = origins.Take(first).Concat(Enumerable.Repeat(-1, replacement.Length)).Concat(origins.Skip(first + length)).ToArray();
                    previous = CanonicalLines(editor.Text);
                    // A subsequent Rich Edit undo has no record of the locked source offsets.
                    // Cancel still discards the dialog and the drawing's undo restores the original run.
                    editor.ClearUndo();
                } finally { formatting = false; }
                format();
                editor.Focus();
            };
            direction.SelectionChangeCommitted += (sender, args) => {
                trackText();
                int caret = editor.SelectionStart;
                int start = caret == 0 ? 0 : previous.LastIndexOf('\r', Math.Min(caret - 1, previous.Length - 1)) + 1;
                int length = start < previous.Length && (previous[start] == '\u200e' || previous[start] == '\u200f') ? 1 : 0;
                string mark = direction.SelectedIndex == 1 ? "\u200e" : direction.SelectedIndex == 2 ? "\u200f" : "";
                editor.Select(start, length);
                if (start < previous.Length && isLocked(start)) {
                    notice.Text = "Set direction from a paragraph with editable Unicode text.";
                } else if (previous.Substring(start, length) != mark) {
                    editor.SelectedText = mark;
                    trackText();
                }
                editor.Select(Math.Min(editor.TextLength, Math.Max(start + mark.Length, caret + mark.Length - length)), 0);
                format();
                editor.Focus();
            };
            editor.SelectionChanged += (sender, args) => {
                if (formatting || editor.SelectionStart > previous.Length) return;
                int caret = editor.SelectionStart;
                int start = caret == 0 ? 0 : previous.LastIndexOf('\r', caret - 1) + 1;
                direction.SelectedIndex = start >= previous.Length ? 0 :
                    previous[start] == '\u200e' ? 1 : previous[start] == '\u200f' ? 2 : 0;
            };
            editor.Protected += (sender, args) => notice.Text = "Use Replace locked text to supply the original Unicode.";
            double editorShare = 0.5;
            Action positionDivider = () => {
                int available = split.ClientSize.Width - split.SplitterWidth;
                split.SplitterDistance = Math.Max(split.Panel1MinSize,
                    Math.Min((int)Math.Round(available * editorShare), available - split.Panel2MinSize));
            };
            previewToggle.Click += (sender, args) => {
                if (split.Panel2Collapsed) {
                    split.Panel2Collapsed = false;
                    positionDivider();
                    previewToggle.Text = "Hide preview";
                    format();
                } else {
                    editorShare = (double)split.SplitterDistance / (split.ClientSize.Width - split.SplitterWidth);
                    split.Panel2Collapsed = true;
                    previewToggle.Text = "Show preview";
                }
                editor.Focus();
            };
            fontSelector.SelectionChangeCommitted += (sender, args) => {
                trackText();
                int start = editor.SelectionStart, length = editor.SelectionLength;
                if (length == 0) { notice.Text = "Select text first."; return; }
                string family = fontSelector.SelectedIndex == 0 ? "" : fontSelector.SelectedItem.ToString();
                int offset = start, applied = 0;
                foreach (var run in fonts.Split(previous.Substring(start, length))) {
                    int size = run.Item2.Length;
                    if (!Enumerable.Range(offset, size).Any(isLocked) &&
                        (family.Length == 0 || RenderReplacement(run.Item2, run.Item1, new[] { family }) != null)) {
                        for (int i = offset; i < offset + size; i++) choices[i] = family;
                        applied += size;
                    }
                    offset += size;
                }
                notice.Text = applied == length ? "" : applied == 0 ? "This font cannot display the selection." :
                    "Font applied to compatible text.";
                format();
                editor.Focus();
            };
            dialog.Shown += (sender, args) => {
                split.Panel1MinSize = 140;
                split.Panel2MinSize = 140;
                dialog.Activate();
                editor.Focus();
                editor.SelectionStart = editor.TextLength;
                format();
                editor.ClearUndo();
                editor.TextChanged += (source, change) => {
                    if (formatting) return;
                    trackText();
                    if (formatPending) return;
                    formatPending = true;
                    // Rich Edit must finish recording the keystroke before we format it.
                    editor.BeginInvoke((Action)(() => {
                        formatPending = false;
                        if (!editor.IsDisposed) format();
                    }));
                };
            };
            bool accepted = dialog.ShowDialog(owner) == DialogResult.OK;
            trackText();
            selectedFonts = choices;
            sourcePositions = origins;
            replacedLocked = replacements;
            return accepted ? previous : null;
        }
    }

    string[] RecoveryChoices(string encoded, string family)
    {
        GlyphFontResolver.Profile profile;
        var reverse = LegacyReverseRules(family, out profile);
        if (reverse == null || reverse.Count == 0 || encoded.Length > 48 || encoded.Any(Char.IsWhiteSpace))
            return new string[0];
        int maximum = reverse.Keys.Max(key => key.Length);
        var suffixes = new List<string>[encoded.Length + 1];
        suffixes[encoded.Length] = new List<string> { "" };
        for (int offset = encoded.Length - 1; offset >= 0; offset--) {
            var options = new List<string>();
            for (int count = Math.Min(maximum, encoded.Length - offset); count > 0 && options.Count < 32; count--) {
                string[] prefixes;
                if (!reverse.TryGetValue(encoded.Substring(offset, count), out prefixes)) continue;
                foreach (string prefix in prefixes)
                    foreach (string suffix in suffixes[offset + count]) {
                        if (options.Count >= 32) break;
                        options.Add(prefix + suffix);
                    }
            }
            suffixes[offset] = options;
        }
        return suffixes[0].Distinct(StringComparer.Ordinal).Where(option => {
            var glyphs = LegacyParts(option, profile, family, true);
            return glyphs != null && DisplayText(glyphs) == encoded;
        }).Take(6).ToArray();
    }

    string ReadReplacementUnicode(IWin32Window owner, string[] readings)
    {
        using (var form = new Form { Text = "Replace locked text", Width = 540, Height = 260,
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false })
        using (var entry = new RichTextBox { Dock = DockStyle.Fill, DetectUrls = false, Font = new Font("Segoe UI", 13) })
        using (var note = new Label { Text = "Type or paste the original Unicode for this span.", Dock = DockStyle.Top, AutoSize = true })
        using (var suggestions = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Possible Unicode readings" })
        using (var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 38 })
        using (var use = new Button { Text = "Use this text", AutoSize = true, DialogResult = DialogResult.OK, Enabled = false })
        using (var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel }) {
            actions.Controls.Add(use);
            actions.Controls.Add(cancel);
            form.Controls.Add(entry);
            form.Controls.Add(actions);
            if (readings.Length > 0) {
                string face = fonts.SelectUnicode(null, String.Concat(readings), "", "");
                if (face.Length > 0) suggestions.Font = new Font(face, 13);
                suggestions.Items.Add("Choose a reading that matches, or type below");
                suggestions.Items.AddRange(readings);
                suggestions.SelectedIndex = 0;
                suggestions.SelectionChangeCommitted += (sender, args) => {
                    if (suggestions.SelectedIndex <= 0) return;
                    entry.Text = readings[suggestions.SelectedIndex - 1];
                    if (face.Length > 0) entry.Font = suggestions.Font;
                    entry.Focus();
                };
                form.Controls.Add(suggestions);
                note.Text = "Confirm a reading, or type or paste the original Unicode.";
            }
            form.Controls.Add(note);
            form.CancelButton = cancel;
            entry.TextChanged += (sender, args) => use.Enabled = !String.IsNullOrWhiteSpace(entry.Text);
            return form.ShowDialog(owner) == DialogResult.OK ? CanonicalLines(entry.Text) : null;
        }
    }

    // PARAFORMAT2. These are the fields used by PFM_ALIGNMENT and PFM_RTLPARA.
    [StructLayout(LayoutKind.Explicit, Size = 188)]
    struct ParagraphFormat
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Mask;
        [FieldOffset(10)] public ushort Effects;
        [FieldOffset(24)] public ushort Alignment;
    }

    const int GetParagraphFormat = 0x43D;
    const int SetParagraphFormat = 0x447;
    const uint ParagraphDirectionAndAlignment = 0x10008;
    const ushort RightToLeftParagraph = 1;
    static readonly Guid TextDocumentId = new Guid("8cc497c0-a1df-11ce-8098-00aa0047be5d");
    const int SuspendUndo = -9999995;
    const int ResumeUndo = -9999994;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int TextDocumentUndo(IntPtr document, int count, out int completed);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr flags, ref ParagraphFormat format);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr flags, IntPtr data);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr flags, out IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetStringTypeW(uint type, string text, int length, [Out] ushort[] classes);

    static IntPtr GetEditorDocument(IntPtr window)
    {
        IntPtr ole, document;
        SendMessage(window, 0x43C, IntPtr.Zero, out ole); // EM_GETOLEINTERFACE
        if (ole == IntPtr.Zero) return IntPtr.Zero;
        try {
            var id = TextDocumentId;
            return Marshal.QueryInterface(ole, ref id, out document) == 0 ? document : IntPtr.Zero;
        } finally { Marshal.Release(ole); }
    }

    static void SetEditorUndo(IntPtr document, int action)
    {
        if (document == IntPtr.Zero) return;
        // ITextDocument::Undo follows 15 document methods and the 7 IDispatch slots.
        var slot = Marshal.ReadIntPtr(Marshal.ReadIntPtr(document), 22 * IntPtr.Size);
        var undo = (TextDocumentUndo)Marshal.GetDelegateForFunctionPointer(slot, typeof(TextDocumentUndo));
        int completed;
        undo(document, action, out completed);
    }

    internal static bool IsRtlParagraph(string text)
    {
        if (text.Length == 0) return false;
        var classes = new ushort[text.Length];
        if (!GetStringTypeW(2, text, text.Length, classes)) return false; // CT_CTYPE2
        for (int i = 0; i < classes.Length; i++) {
            if (text[i] == '\u061c' || text[i] == '\u200f') return true;
            if (text[i] == '\u200e') return false;
            if (classes[i] == 2) return true;
            if (classes[i] == 1) return false;
        }
        return false;
    }

    internal void FormatEditor(RichTextBox editor, string[] choices = null, bool[] locked = null)
    {
        string text = editor.Text;
        if (choices == null) choices = Enumerable.Repeat("", text.Length).ToArray();
        var display = new List<Tuple<string, string>>();
        locked = locked ?? new bool[text.Length];
        for (int start = 0; start < text.Length;) {
            int end = start + 1;
            while (end < text.Length && locked[start] == locked[end] && choices[start] == choices[end]) end++;
            string value = text.Substring(start, end - start);
            string font = choices[start];
            if (locked[start]) display.Add(Tuple.Create(value, font));
            else foreach (var run in fonts.Split(value))
                display.Add(Tuple.Create(run.Item2, fonts.SupportsUnicode(font, run.Item2) ? font :
                    fonts.SelectUnicode(run.Item1, run.Item2, "", "")));
            start = end;
        }
        FormatControl(editor, display, text, locked);
    }

    void FormatControl(RichTextBox editor, IEnumerable<Tuple<string, string>> runs, string directionText, bool[] locked = null)
    {
        int first = editor.SelectionStart, length = editor.SelectionLength;
        IntPtr window = editor.Handle;
        IntPtr document = GetEditorDocument(window);
        SetEditorUndo(document, SuspendUndo);
        SendMessage(window, 0x000B, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW
        try {
            int offset = 0;
            foreach (var run in runs) {
                string family = run.Item2;
                if (family.Length != 0) {
                    editor.Select(offset, run.Item1.Length);
                    using (Font current = editor.SelectionFont) {
                        if (current == null || current.Name != family) {
                            using (var font = new Font(family, editor.Font.Size)) editor.SelectionFont = font;
                        }
                    }
                }
                offset += run.Item1.Length;
            }
            offset = 0;
            string[] sourceParagraphs = CanonicalLines(directionText).Split('\r');
            string[] displayedParagraphs = CanonicalLines(editor.Text).Split('\r');
            for (int paragraph = 0; paragraph < displayedParagraphs.Length; paragraph++) {
                string source = paragraph < sourceParagraphs.Length ? sourceParagraphs[paragraph] : displayedParagraphs[paragraph];
                bool rtl = fonts.ParagraphDirection(source) ?? IsRtlParagraph(source);
                editor.Select(offset, 0);
                var current = new ParagraphFormat { Size = 188 };
                SendMessage(window, GetParagraphFormat, IntPtr.Zero, ref current);
                ushort effect = rtl ? RightToLeftParagraph : (ushort)0;
                ushort alignment = rtl ? (ushort)2 : (ushort)1;
                if ((current.Effects & RightToLeftParagraph) != effect || current.Alignment != alignment) {
                    var desired = new ParagraphFormat {
                        Size = 188, Mask = ParagraphDirectionAndAlignment, Effects = effect, Alignment = alignment
                    };
                    SendMessage(window, SetParagraphFormat, IntPtr.Zero, ref desired);
                }
                offset += displayedParagraphs[paragraph].Length + 1;
            }
            if (locked != null && locked.Any(value => value)) {
                for (int start = 0; start < locked.Length;) {
                    int end = start + 1;
                    while (end < locked.Length && locked[end] == locked[start]) end++;
                    editor.Select(start, end - start);
                    if (editor.SelectionProtected != locked[start]) editor.SelectionProtected = locked[start];
                    start = end;
                }
            }
        } finally {
            editor.Select(first, length);
            SendMessage(window, 0x000B, new IntPtr(1), IntPtr.Zero);
            editor.Invalidate();
            if (document != IntPtr.Zero) {
                SetEditorUndo(document, ResumeUndo);
                Marshal.Release(document);
            }
        }
    }
}
