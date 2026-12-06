using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml;

internal static class GlyphPdfLayout
{
    sealed class TextStyle
    {
        internal int Id, Start, End;
        internal double Size;
        internal Typeface Typeface;
        internal Brush Brush;
        internal bool Underline, Strike;
    }

    internal static void Build(XmlElement request, XmlWriter result, GlyphFontResolver resolver, string mappingFile)
    {
        result.WriteStartElement("print");
        var engine = new GlyphTextEngine(resolver, mappingFile, true);
        foreach (XmlElement item in request.SelectNodes("object")) {
            string display = GlyphTextEngine.CanonicalLines(item["text"].InnerText);
            bool linked = item.GetAttribute("linked") == "true";
            int offset = linked ? XmlConvert.ToInt32(item.GetAttribute("offset")) : 0;
            string whole = linked ? GlyphTextEngine.CanonicalLines(item["story"].InnerText) : display;
            if (offset < 0 || offset > whole.Length - display.Length ||
                String.CompareOrdinal(whole, offset, display, 0, display.Length) != 0)
                throw new InvalidDataException("The linked text frame on page " + item.GetAttribute("page") + " could not be isolated.");
            string saved = item["source-state"].InnerText;
            var parts = saved.Length == 0 ? null : engine.Unpack(saved, whole, false);
            bool needsDirection = whole.Split('\r').Any(line =>
                resolver.HasMixedDirection(line) || resolver.ParagraphDirection(line) == true);
            var substitutions = SupplementaryRuns(parts, offset, display.Length, needsDirection);
            if (substitutions.Count == 0 && !needsDirection &&
                (!linked || SupplementaryRuns(parts, 0, whole.Length, false).Count == 0)) continue;
            string source = !linked && parts != null ? GlyphTextEngine.SourceText(parts) : display;
            WriteArtwork(item, display, source, substitutions, resolver, result);
        }
        result.WriteEndElement();
    }

    sealed class SupplementaryRun
    {
        internal int Start, End;
        internal string Text;
    }

    static List<SupplementaryRun> SupplementaryRuns(List<GlyphTextEngine.Part> parts, int first, int length, bool includeInline)
    {
        var runs = new List<SupplementaryRun>();
        if (parts == null) return runs;
        int offset = 0;
        foreach (var part in parts) {
            int end = offset + part.Display.Length;
            if (!part.Opaque && (part.Display.StartsWith("[U+", StringComparison.Ordinal) || includeInline && part.InlineFont != null) &&
                part.Source.Any(Char.IsSurrogate) && offset >= first && end <= first + length)
                runs.Add(new SupplementaryRun { Start = offset - first, End = end - first, Text = part.Source });
            offset = end;
        }
        return runs;
    }

    static string ProjectSupplementary(string display, List<TextStyle> styles, List<SupplementaryRun> runs, GlyphFontResolver resolver)
    {
        if (runs.Count == 0) return display;
        var result = new System.Text.StringBuilder();
        var projected = new List<TextStyle>();
        int position = 0, styleIndex = 0, runIndex = 0;
        while (position < display.Length) {
            while (styles[styleIndex].End <= position) styleIndex++;
            var old = styles[styleIndex];
            var run = runIndex < runs.Count ? runs[runIndex] : null;
            var font = old.Typeface;
            int start = result.Length;
            if (run != null && run.Start == position) {
                string family = resolver.SelectUnicode(null, run.Text, "", "");
                if (family.Length == 0)
                    throw new InvalidDataException("Install a font for " + display.Substring(run.Start, run.End - run.Start) +
                        " before publishing this PDF.");
                font = new Typeface(new FontFamily(family), old.Typeface.Style, old.Typeface.Weight, old.Typeface.Stretch);
                result.Append(run.Text);
                position = run.End;
                runIndex++;
            } else {
                int end = run == null ? old.End : Math.Min(old.End, run.Start);
                result.Append(display, position, end - position);
                position = end;
            }
            projected.Add(new TextStyle { Id = old.Id, Start = start, End = result.Length, Typeface = font, Size = old.Size,
                Brush = old.Brush, Underline = old.Underline, Strike = old.Strike });
        }
        styles.Clear();
        styles.AddRange(projected);
        return result.ToString();
    }

    static void WriteArtwork(XmlElement item, string display, string source, List<SupplementaryRun> substitutions,
        GlyphFontResolver resolver, XmlWriter result)
    {
        var styles = new List<TextStyle>();
        int position = 0;
        foreach (XmlElement run in item.SelectNodes("style")) {
            int start = Int32.Parse(run.GetAttribute("start"), CultureInfo.InvariantCulture);
            int end = Int32.Parse(run.GetAttribute("end"), CultureInfo.InvariantCulture);
            double size = XmlConvert.ToDouble(run.GetAttribute("size"));
            if (start != position || end <= start || end > display.Length || size <= 0 || styles.Count >= 0xfffffe)
                throw new InvalidDataException("CorelDRAW returned an invalid export text range.");
            int id = styles.Count + 1;
            string family = run.GetAttribute("font");
            if (family.Length == 0) family = "Arial";
            styles.Add(new TextStyle {
                Id = id, Start = start, End = end, Size = size * 96 / 72,
                Typeface = new Typeface(new FontFamily(family), run.GetAttribute("italic") == "true" ? FontStyles.Italic : FontStyles.Normal,
                    run.GetAttribute("bold") == "true" ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                Brush = new SolidColorBrush(Color.FromRgb((byte)(id >> 16), (byte)(id >> 8), (byte)id)),
                Underline = run.GetAttribute("underline") == "true", Strike = run.GetAttribute("strike") == "true"
            });
            position = end;
        }
        if (position != display.Length || styles.Count == 0)
            throw new InvalidDataException("CorelDRAW did not return the fonts for the export text.");
        display = ProjectSupplementary(display, styles, substitutions, resolver);
        double width = XmlConvert.ToDouble(item.GetAttribute("width"));
        var alignments = item.SelectNodes("alignment");
        var drawing = new DrawingGroup();
        bool firstRtl = false;
        int firstStyle = 0;
        using (var context = drawing.Open()) {
            int offset = 0, lineNumber = 0;
            double y = 0;
            string[] editableLines = source.Split('\r');
            foreach (string line in display.Split('\r')) {
                while (firstStyle + 1 < styles.Count && styles[firstStyle].End <= offset) firstStyle++;
                var first = styles[firstStyle];
                bool rtl = resolver.ParagraphDirection(lineNumber < editableLines.Length ? editableLines[lineNumber] : line) == true;
                if (lineNumber == 0) firstRtl = rtl;
                int[] positions;
                string stabilized = StabilizePairedPunctuation(line, rtl, resolver, out positions);
                string align = lineNumber < alignments.Count ? alignments[lineNumber].InnerText : "left";
                // This overload is available in the Windows 7 .NET 4 runtime.
#pragma warning disable 618
                var text = new FormattedText(line.Length == 0 ? " " : stabilized, CultureInfo.InvariantCulture,
                    rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, first.Typeface, first.Size, first.Brush,
                    new NumberSubstitution(NumberCultureSource.Override, CultureInfo.GetCultureInfo("en-US"), NumberSubstitutionMethod.European),
                    TextFormattingMode.Ideal);
#pragma warning restore 618
                if (width > 0) {
                    text.MaxTextWidth = width;
                    text.TextAlignment = align == "center" ? TextAlignment.Center : align == "right" ? TextAlignment.Right :
                        align == "justify" ? TextAlignment.Justify : TextAlignment.Left;
                }
                for (int i = firstStyle; i < styles.Count && styles[i].Start < offset + line.Length; i++) {
                    var style = styles[i];
                    int start = positions[Math.Max(offset, style.Start) - offset];
                    int count = positions[Math.Min(offset + line.Length, style.End) - offset] - start;
                    if (count <= 0) continue;
                    text.SetFontTypeface(style.Typeface, start, count);
                    text.SetFontSize(style.Size, start, count);
                    text.SetForegroundBrush(style.Brush, start, count);
                    if (style.Underline || style.Strike) {
                        var decorations = new TextDecorationCollection();
                        if (style.Underline) decorations.Add(TextDecorations.Underline);
                        if (style.Strike) decorations.Add(TextDecorations.Strikethrough);
                        text.SetTextDecorations(decorations, start, count);
                    }
                }
                context.DrawText(text, new Point(0, y));
                y += text.Height;
                offset += line.Length + 1;
                lineNumber++;
            }
        }
        var ink = new List<Tuple<int, Geometry>>();
        CollectInk(drawing, Transform.Identity, ink);
        Rect bounds = Rect.Empty;
        foreach (var run in ink) bounds.Union(run.Item2.Bounds);
        if (bounds.IsEmpty) throw new InvalidDataException("The mixed-direction text produced no printable outlines.");
        result.WriteStartElement("art");
        result.WriteAttributeString("id", item.GetAttribute("id"));
        result.WriteAttributeString("rtl", firstRtl ? "true" : "false");
        Attribute(result, "width", bounds.Width);
        Attribute(result, "left", bounds.Left);
        WriteInk(result, ink, bounds);
        result.WriteEndElement();
    }

    internal static Geometry InlineGlyph(string value, string family)
    {
        var typeface = new Typeface(new FontFamily(family), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        GlyphTypeface face;
        if (!typeface.TryGetGlyphTypeface(out face)) return null;
        for (int index = 0; index < value.Length; index++) {
            if (!Char.IsSurrogatePair(value, index)) continue;
            int scalar = Char.ConvertToUtf32(value, index++);
            // Variation selectors and tag characters modify the surrounding glyph.
            if ((scalar >= 0xe0100 && scalar <= 0xe01ef) || (scalar >= 0xe0020 && scalar <= 0xe007f)) continue;
            if (!face.CharacterToGlyphMap.ContainsKey(scalar)) return null;
        }
#pragma warning disable 618
        var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, 16, Brushes.Black, null, TextFormattingMode.Ideal);
#pragma warning restore 618
        var geometry = text.BuildGeometry(new Point());
        return geometry.Bounds.IsEmpty || geometry.Bounds.Width <= 0 || geometry.Bounds.Height <= 0 ? null : geometry;
    }

    internal static void WriteInline(XmlWriter result, GlyphTextEngine.Part part, int offset)
    {
        var geometry = InlineGlyph(part.Source, part.InlineFont);
        if (geometry == null) throw new InvalidDataException("Windows could not draw the inline glyph.");
        result.WriteStartElement("inline");
        result.WriteAttributeString("offset", XmlConvert.ToString(offset));
        WriteInk(result, new[] { Tuple.Create(1, geometry) }, geometry.Bounds);
        result.WriteEndElement();
    }

    static void WriteInk(XmlWriter result, IEnumerable<Tuple<int, Geometry>> ink, Rect bounds)
    {
        foreach (var run in ink) {
            var path = PathGeometry.CreateFromGeometry(run.Item2);
            if (path.Figures.Any(figure => figure.Segments.Any(segment => segment is ArcSegment)))
                path = run.Item2.GetFlattenedPathGeometry(0.04, ToleranceType.Absolute);
            Transform transform = path.Transform ?? Transform.Identity;
            result.WriteStartElement("ink");
            result.WriteAttributeString("style", run.Item1.ToString(CultureInfo.InvariantCulture));
            foreach (var figure in path.Figures) {
                if (!figure.IsFilled || figure.Segments.Count == 0) continue;
                result.WriteStartElement("figure");
                result.WriteAttributeString("closed", figure.IsClosed ? "true" : "false");
                Coordinate(result, transform.Transform(figure.StartPoint), bounds);
                Point previous = figure.StartPoint;
                foreach (var segment in figure.Segments) {
                    var straight = segment as LineSegment;
                    var line = segment as PolyLineSegment;
                    var cubic = segment as BezierSegment;
                    var cubics = segment as PolyBezierSegment;
                    var quadratic = segment as QuadraticBezierSegment;
                    var quadratics = segment as PolyQuadraticBezierSegment;
                    if (straight != null) {
                        WriteLine(result, ref previous, straight.Point, transform, bounds);
                    } else if (line != null) {
                        foreach (Point point in line.Points) WriteLine(result, ref previous, point, transform, bounds);
                    } else if (cubic != null) {
                        WriteCurve(result, cubic.Point1, cubic.Point2, cubic.Point3, transform, bounds);
                        previous = cubic.Point3;
                    } else if (cubics != null) {
                        for (int i = 0; i < cubics.Points.Count; i += 3)
                            WriteCurve(result, cubics.Points[i], cubics.Points[i + 1], cubics.Points[i + 2], transform, bounds);
                        previous = cubics.Points.Last();
                    } else if (quadratic != null) {
                        WriteQuadratic(result, ref previous, quadratic.Point1, quadratic.Point2, transform, bounds);
                    } else if (quadratics != null) {
                        for (int i = 0; i < quadratics.Points.Count; i += 2)
                            WriteQuadratic(result, ref previous, quadratics.Points[i], quadratics.Points[i + 1], transform, bounds);
                    } else {
                        throw new InvalidDataException("Windows returned an unsupported glyph outline.");
                    }
                }
                result.WriteEndElement();
            }
            result.WriteEndElement();
        }
    }

    static string StabilizePairedPunctuation(string line, bool rtl, GlyphFontResolver resolver, out int[] positions)
    {
        positions = new int[line.Length + 1];
        var marks = new bool[line.Length];
        const string opening = "([{";
        const string closing = ")]}";
        var stack = new Stack<int>();
        if (!rtl) {
            for (int i = 0; i < line.Length; i++) {
                if (opening.IndexOf(line[i]) >= 0) stack.Push(i);
                else if (closing.IndexOf(line[i]) >= 0 && stack.Count != 0) {
                    int first = stack.Pop();
                    if (opening.IndexOf(line[first]) == closing.IndexOf(line[i]) &&
                        resolver.ParagraphDirection(line.Substring(first + 1, i - first - 1)) == true)
                        marks[first] = marks[i] = true;
                }
            }
        }
        var stabilized = new System.Text.StringBuilder(line.Length);
        for (int i = 0; i < line.Length; i++) {
            positions[i] = stabilized.Length;
            if (marks[i]) stabilized.Append('\u200e');
            stabilized.Append(line[i]);
            if (marks[i]) stabilized.Append('\u200e');
        }
        positions[line.Length] = stabilized.Length;
        return stabilized.ToString();
    }

    static void CollectInk(Drawing drawing, Transform inherited, List<Tuple<int, Geometry>> ink)
    {
        var group = drawing as DrawingGroup;
        if (group != null) {
            var transform = new TransformGroup();
            transform.Children.Add(group.Transform ?? Transform.Identity);
            transform.Children.Add(inherited);
            foreach (var child in group.Children) CollectInk(child, transform, ink);
            return;
        }
        var glyphs = drawing as GlyphRunDrawing;
        var geometry = drawing as GeometryDrawing;
        var brush = (glyphs != null ? glyphs.ForegroundBrush : geometry != null ? geometry.Brush : null) as SolidColorBrush;
        if (brush == null) return;
        Geometry outline = glyphs != null ? glyphs.GlyphRun.BuildGeometry().Clone() : geometry.Geometry.Clone();
        var transforms = new TransformGroup();
        transforms.Children.Add(outline.Transform ?? Transform.Identity);
        transforms.Children.Add(inherited);
        outline.Transform = transforms;
        if (!outline.Bounds.IsEmpty)
            ink.Add(Tuple.Create(brush.Color.R << 16 | brush.Color.G << 8 | brush.Color.B, outline));
    }

    static void WriteLine(XmlWriter result, ref Point previous, Point point, Transform transform, Rect bounds)
    {
        if (point == previous) return;
        result.WriteStartElement("line");
        Coordinate(result, transform.Transform(point), bounds);
        result.WriteEndElement();
        previous = point;
    }

    static void WriteCurve(XmlWriter result, Point first, Point second, Point end, Transform transform, Rect bounds)
    {
        result.WriteStartElement("curve");
        Coordinate(result, transform.Transform(end), bounds);
        first = transform.Transform(first);
        second = transform.Transform(second);
        Attribute(result, "x1", first.X - bounds.Left);
        Attribute(result, "y1", first.Y - bounds.Top);
        Attribute(result, "x2", second.X - bounds.Left);
        Attribute(result, "y2", second.Y - bounds.Top);
        result.WriteEndElement();
    }

    static void WriteQuadratic(XmlWriter result, ref Point start, Point control, Point end, Transform transform, Rect bounds)
    {
        WriteCurve(result, start + (control - start) * (2.0 / 3), end + (control - end) * (2.0 / 3),
            end, transform, bounds);
        start = end;
    }

    static void Coordinate(XmlWriter result, Point point, Rect bounds)
    {
        Attribute(result, "x", point.X - bounds.Left);
        Attribute(result, "y", point.Y - bounds.Top);
    }

    static void Attribute(XmlWriter result, string name, double value)
    {
        result.WriteAttributeString(name, Math.Round(value, 4).ToString(CultureInfo.InvariantCulture));
    }
}
