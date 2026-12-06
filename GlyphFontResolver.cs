using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.Win32;

internal sealed class GlyphFontResolver : IDisposable
{
    internal sealed class Profile
    {
        internal string Id;
        internal readonly List<int[]> Ranges = new List<int[]>();
        internal string[] Preferred;
        internal bool PreferDefault;
        internal readonly List<LegacyFace> LegacyCandidates = new List<LegacyFace>();
        internal IEnumerable<LegacyFace> LegacyFaces { get { return LegacyCandidates.Where(face => face.Available); } }
        internal string Legacy {
            get {
                var face = LegacyCandidates.Find(item => item.DefaultEligible && item.Available);
                return face == null ? "" : face.Family;
            }
        }

        internal LegacyFace FindLegacy(string family)
        {
            return LegacyCandidates.Find(face => (face.LocalNames.Contains(family, StringComparer.OrdinalIgnoreCase)
                || String.Equals(face.OriginalFamily, family, StringComparison.OrdinalIgnoreCase)) && face.Available);
        }
        internal bool Contains(char c) { return Ranges.Any(r => c >= r[0] && c <= r[1]); }
    }

    internal sealed class LegacyFace
    {
        public string Family { get; set; }
        public string[] LocalNames { get; set; }
        public bool DefaultEligible { get; set; }
        public string Encoding { get; set; }
        internal string VerifiedSlots { get; set; }
        internal bool FingerprintMatched { get; set; }
        internal string OriginalFamily { get; set; }
        internal Func<bool> VerifyFile { private get; set; }
        bool? available;

        internal bool Available {
            get {
                if (!available.HasValue) available = VerifyFile == null || VerifyFile();
                return available.Value;
            }
        }
    }

    const string FontKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    readonly List<Profile> profiles = new List<Profile>();
    readonly SortedSet<string> installed = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<XmlElement>> typingCandidates = new Dictionary<string, List<XmlElement>>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<char>> typingSlots = new Dictionary<string, HashSet<char>>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> legacyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> unverified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> classifiedFaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> nativeCoverage = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> nativeArabicFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<EncodingProbe> encodingProbes = new List<EncodingProbe>();
    Dictionary<string, Dictionary<string, string>> legacyMappings;
    bool probesPrepared;
    readonly IntPtr dc;
    readonly string[] plainPreferred;
    readonly UnicodeScriptRange[] unicodeScripts;
    readonly UnicodeScriptRange[] bidiClasses;
    readonly UnicodeScriptRange[] graphemeClasses;
    readonly UnicodeScriptRange[] pictographs;
    readonly UnicodeScriptRange[] indicConjuncts;
    readonly Dictionary<string, byte[]> fullCmaps = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, HashSet<int>> coveredGlyphs = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
    readonly string[] supplementaryPreferred;

    internal sealed class UnicodeScriptRange
    {
        internal int Start;
        internal int End;
        internal string Script;
    }

    sealed class EncodingProbe
    {
        internal Profile Profile;
        internal string Encoding;
        internal string ReferenceFamily;
        internal string KeyGlyphs;
        internal string Slots;
        internal ushort[] SlotIds;
        internal byte[][] Shapes;
        internal bool ShapesRead;
    }

    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFace(IntPtr dc, int count, StringBuilder name);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern uint GetGlyphIndices(IntPtr dc, string text, int count, ushort[] glyphs, uint flags);
    [DllImport("gdi32.dll")] static extern uint GetFontData(IntPtr dc, uint table, uint offset, [Out] byte[] buffer, uint size);

    internal GlyphFontResolver(string config)
    {
        using (var families = new InstalledFontCollection())
            foreach (FontFamily family in families.Families) {
                installed.Add(family.Name);
                family.Dispose();
            }

        var xml = new XmlDocument { XmlResolver = null };
        if (File.Exists(config)) {
            using (var reader = XmlReader.Create(config, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                xml.Load(reader);
        } else {
            // With no profiles, preserve Unicode and use the normal paste path.
            xml.LoadXml("<profiles/>");
        }

        unicodeScripts = LoadUnicodeScripts(xml);
        bidiClasses = LoadUnicodeRanges(xml, "/profiles/bidi-classes/range", "class");
        graphemeClasses = LoadUnicodeRanges(xml, "/profiles/grapheme-break/range", "class");
        pictographs = LoadUnicodeRanges(xml, "/profiles/pictographs/range", "class");
        indicConjuncts = LoadUnicodeRanges(xml, "/profiles/indic-conjunct/range", "class");
        foreach (XmlElement item in xml.SelectNodes("/profiles/script")) {
            var profile = new Profile { Id = item.GetAttribute("id"), Preferred = item.GetAttribute("prefer").Split('|') };
            profile.PreferDefault = item.GetAttribute("preferDefault") == "true";
            foreach (string part in item.GetAttribute("ranges").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
                string[] ends = part.Split('-');
                profile.Ranges.Add(ends.Select(x => int.Parse(x, NumberStyles.HexNumber)).ToArray());
            }
            foreach (XmlElement candidate in item.SelectNodes("legacy")) {
                string family = candidate.GetAttribute("family");
                string registration = candidate.GetAttribute("registration");
                string original = candidate.GetAttribute("originalFamily");
                legacyNames.Add(family);
                legacyNames.Add(registration);
                if (original.Length != 0) legacyNames.Add(original);
                if (installed.Contains(family)) {
                    var entry = candidate;
                    profile.LegacyCandidates.Add(new LegacyFace {
                        Family = family, LocalNames = new[] { registration, family },
                        DefaultEligible = candidate.GetAttribute("default") != "false",
                        Encoding = candidate.HasAttribute("encoding") ? candidate.GetAttribute("encoding") : profile.Id,
                        FingerprintMatched = true,
                        VerifyFile = () => MatchesFile(entry),
                        OriginalFamily = original,
                        VerifiedSlots = new string((candidate.HasAttribute("verifiedSlots")
                            ? candidate.GetAttribute("verifiedSlots") : candidate.GetAttribute("symbolSlots")).Split(
                            new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(slot => (char)((slot.Length == 2 ? 0xF000 : 0) +
                                Int32.Parse(slot, NumberStyles.HexNumber))).ToArray())
                    });
                }
            }
            foreach (XmlElement candidate in item.SelectNodes("native")) {
                string family = candidate.GetAttribute("family");
                nativeArabicFamilies.Add(family);
                if (installed.Contains(family) && MatchesFile(candidate))
                    nativeCoverage[family] = candidate.GetAttribute("coverage");
            }
            profiles.Add(profile);
        }
        var plain = (XmlElement)xml.SelectSingleNode("/profiles/plain");
        plainPreferred = plain == null ? new string[0] : plain.GetAttribute("prefer").Split('|');
        supplementaryPreferred = plain == null ? new string[0] : plain.GetAttribute("supplementary").Split('|');
        foreach (XmlElement item in xml.SelectNodes("/profiles/unverified")) {
            string family = item.GetAttribute("family");
            unverified.Add(family);
            legacyNames.Add(family);
        }
        foreach (XmlElement item in xml.SelectNodes("/profiles/typing")) {
            string family = item.GetAttribute("family");
            if (!installed.Contains(family)) continue;
            List<XmlElement> candidates;
            if (!typingCandidates.TryGetValue(family, out candidates))
                typingCandidates.Add(family, candidates = new List<XmlElement>());
            candidates.Add(item);
        }
        dc = CreateCompatibleDC(IntPtr.Zero);
    }

    readonly Dictionary<string, string> verifiedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    bool MatchesFile(XmlElement candidate)
    {
        string name = candidate.GetAttribute("registration") + " (TrueType)";
        string hash = candidate.GetAttribute("sha256");
        if (hash.Length != 64) return false;
        bool matched = false;
        foreach (RegistryKey hive in new[] { Registry.LocalMachine, Registry.CurrentUser }) {
            try {
                using (RegistryKey key = hive.OpenSubKey(FontKey)) {
                    string value = key == null ? null : key.GetValue(name) as string;
                    if (String.IsNullOrEmpty(value)) continue;
                    string path = Environment.ExpandEnvironmentVariables(value);
                    if (!Path.IsPathRooted(path)) {
                        string directory = hive == Registry.LocalMachine
                            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts")
                            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts");
                        path = Path.Combine(directory, path);
                    }
                    string actual;
                    if (!verifiedFiles.TryGetValue(path, out actual)) {
                        using (var algorithm = SHA256.Create())
                        using (var stream = File.OpenRead(path))
                            actual = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "");
                        verifiedFiles.Add(path, actual);
                    }
                    // Conflicting per-user registrations are ambiguous.
                    if (!String.Equals(actual, hash, StringComparison.OrdinalIgnoreCase)) return false;
                    matched = true;
                }
            } catch (IOException) { return false; }
              catch (UnauthorizedAccessException) { return false; }
        }
        return matched;
    }

    internal IEnumerable<string> Installed { get { return installed; } }
    internal IEnumerable<Profile> Profiles { get { return profiles; } }
    internal IEnumerable<string> LegacyNames { get { return legacyNames; } }
    internal bool IsVerifiedLegacy(string family)
    {
        return LegacyProfile(family) != null;
    }

    internal Profile LegacyProfile(string family)
    {
        return ClassifyLegacy(family, true);
    }

    Profile ClassifyLegacy(string family, bool allowDifferentSlotOrder)
    {
        var known = profiles.Find(p => p.FindLegacy(family) != null);
        if (known != null || unverified.Contains(family) || !installed.Contains(family) ||
            legacyMappings == null || !classifiedFaces.Add(family))
            return known;
        PrepareEncodingProbes();
        string installedName = installed.First(name => name.Equals(family, StringComparison.OrdinalIgnoreCase));
        EncodingProbe matched = null;
        foreach (var probe in encodingProbes) {
            ushort[] slots = GlyphIds(installedName, probe.Slots);
            if (slots == null || slots.Length != probe.SlotIds.Length) continue;
            int sameSlots = slots.Where((id, i) => id == probe.SlotIds[i]).Count();
            // Faces with a different internal glyph order can still use the
            // same character encoding. Require stronger outline evidence.
            bool similarOrder = sameSlots * 100 >= slots.Length * 70;
            bool extendedEncoding = probe.Encoding != probe.Profile.Id;
            if (extendedEncoding && sameSlots != slots.Length) continue;
            if ((!similarOrder && !allowDifferentSlotOrder) ||
                !MatchesShapes(installedName, probe, similarOrder, sameSlots == slots.Length, extendedEncoding)) continue;
            if (matched != null) return null;
            matched = probe;
        }
        if (matched == null) return null;
        matched.Profile.LegacyCandidates.Add(new LegacyFace {
            Family = installedName, LocalNames = new[] { installedName }, DefaultEligible = false,
            Encoding = matched.Encoding
        });
        legacyNames.Add(installedName);
        return matched.Profile;
    }

    internal bool IsLegacyFamily(string family) { return legacyNames.Contains(family) || LegacyProfile(family) != null; }

    internal void SetLegacyMappings(Dictionary<string, Dictionary<string, string>> maps)
    {
        if (legacyMappings == null) legacyMappings = maps;
    }

    void PrepareEncodingProbes()
    {
        if (probesPrepared) return;
        probesPrepared = true;
        foreach (var profile in profiles)
        foreach (var group in profile.LegacyCandidates.GroupBy(face => face.Encoding)) {
            var reference = group.FirstOrDefault(face => face.Available);
            if (reference == null) continue;
            Dictionary<string, string> rules;
            if (!legacyMappings.TryGetValue(reference.Encoding, out rules) || rules.Count == 0) continue;
            // Derive the probes from the encoding data, rather than names of
            // compatible fonts. Only mapped non-Unicode glyphs identify a face.
            string slots = new string(rules.Values.SelectMany(value => value)
                .Where(c => !profile.Contains(c) && RequiredGlyphs(c.ToString()).Length != 0)
                .Distinct().OrderBy(c => c).ToArray());
            string keys = new string(rules.Where(pair => pair.Key.Length == 1 && pair.Value.Length == 1 &&
                Char.GetUnicodeCategory(pair.Key[0]) == UnicodeCategory.OtherLetter &&
                slots.IndexOf(pair.Value[0]) >= 0)
                .Select(pair => pair.Value[0]).Distinct().OrderBy(c => c).ToArray());
            if (keys.Length < 12) continue;
            ushort[] ids = GlyphIds(reference.Family, slots);
            if (ids != null)
                encodingProbes.Add(new EncodingProbe { Profile = profile, Encoding = reference.Encoding,
                    ReferenceFamily = reference.Family, KeyGlyphs = keys, Slots = slots, SlotIds = ids });
        }
    }

    internal void DiscoverLegacyFaces()
    {
        foreach (string family in installed) ClassifyLegacy(family, false);
    }

    static bool MatchesShapes(string family, EncodingProbe probe, bool similarOrder, bool identicalSlots, bool strict)
    {
        if (!probe.ShapesRead) {
            probe.Shapes = ReadShapes(probe.ReferenceFamily, probe.KeyGlyphs);
            probe.ShapesRead = true;
        }
        if (probe.Shapes == null) return false;
        var actual = ReadShapes(family, probe.KeyGlyphs);
        if (actual == null) return false;
        int nearest = 0, near = 0;
        for (int i = 0; i < actual.Length; i++) {
            int match = ShapeDistance(actual[i], probe.Shapes[i]);
            int better = 0;
            for (int other = 0; other < probe.Shapes.Length && better < 3; other++)
                if (ShapeDistance(actual[i], probe.Shapes[other]) < match) better++;
            if (better == 0) nearest++;
            if (better < 3) near++;
        }
        int requiredNearby = strict ? 98 : !similarOrder ? 75 : identicalSlots ? 50 : 55;
        int requiredNearest = strict ? 90 : similarOrder ? 24 : 50;
        return nearest * 100 >= actual.Length * requiredNearest && near * 100 >= actual.Length * requiredNearby;
    }

    static int ShapeDistance(byte[] first, byte[] second)
    {
        int distance = 0;
        for (int i = 0; i < first.Length; i++) distance += Math.Abs(first[i] - second[i]);
        return distance;
    }

    static byte[][] ReadShapes(string family, string keys)
    {
        const int grid = 24;
        try {
            using (var font = new Font(family, 12))
            using (var bitmap = new Bitmap(grid, grid, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(bitmap)) {
                if (!font.FontFamily.Name.Equals(family, StringComparison.OrdinalIgnoreCase)) return null;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var shapes = new byte[keys.Length][];
                var rowPixels = new byte[grid * 4];
                var area = new Rectangle(0, 0, grid, grid);
                for (int i = 0; i < keys.Length; i++) {
                    using (var path = new GraphicsPath()) {
                        path.AddString(keys[i].ToString(), font.FontFamily,
                            (int)(font.Style & (FontStyle.Bold | FontStyle.Italic)), 120, Point.Empty, StringFormat.GenericTypographic);
                        var bounds = path.GetBounds();
                        if (bounds.Width == 0 || bounds.Height == 0) return null;
                        float x = (grid - 2) / bounds.Width, y = (grid - 2) / bounds.Height;
                        using (var transform = new Matrix(x, 0, 0, y, 1 - bounds.Left * x, 1 - bounds.Top * y))
                            path.Transform(transform);
                        graphics.Clear(Color.White);
                        graphics.FillPath(Brushes.Black, path);
                        shapes[i] = new byte[grid * grid];
                        var bits = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                        try {
                            for (int row = 0; row < grid; row++) {
                                Marshal.Copy(IntPtr.Add(bits.Scan0, row * bits.Stride), rowPixels, 0, rowPixels.Length);
                                for (int col = 0; col < grid; col++)
                                    shapes[i][row * grid + col] = rowPixels[col * 4 + 2];
                            }
                        } finally { bitmap.UnlockBits(bits); }
                    }
                }
                return shapes;
            }
        } catch (ArgumentException) { return null; }
          catch (ExternalException) { return null; }
    }

    internal Profile Script(char value) { return profiles.Find(profile => profile.Contains(value)); }

    internal static UnicodeScriptRange[] LoadUnicodeScripts(XmlDocument xml)
    {
        return LoadUnicodeRanges(xml, "/profiles/unicode-scripts/range", "script");
    }

    static UnicodeScriptRange[] LoadUnicodeRanges(XmlDocument xml, string path, string property)
    {
        return xml.SelectNodes(path).Cast<XmlElement>().Select(range =>
            new UnicodeScriptRange {
                Start = Int32.Parse(range.GetAttribute("start"), NumberStyles.HexNumber),
                End = Int32.Parse(range.GetAttribute("end"), NumberStyles.HexNumber),
                Script = range.GetAttribute(property)
            }).OrderBy(range => range.Start).ToArray();
    }

    string UnicodeScope(int scalar)
    {
        if (scalar >= '0' && scalar <= '9') return "LATIN";
        return Lookup(unicodeScripts, scalar);
    }

    static string Lookup(UnicodeScriptRange[] ranges, int scalar)
    {
        int first = 0, last = ranges.Length - 1;
        while (first <= last) {
            int middle = first + (last - first) / 2;
            var range = ranges[middle];
            if (scalar < range.Start) last = middle - 1;
            else if (scalar > range.End) first = middle + 1;
            else return range.Script;
        }
        return "";
    }

    internal bool HasMixedDirection(string text)
    {
        bool left = false, right = false, weak = false;
        for (int i = 0; i < text.Length;) {
            int width = Char.IsSurrogatePair(text, i) ? 2 : 1;
            int scalar = width == 2 ? Char.ConvertToUtf32(text, i) : text[i];
            string direction = Lookup(bidiClasses, scalar);
            left |= direction == "L";
            right |= direction == "R" || direction == "AL";
            weak |= Char.IsDigit(text, i) || Char.IsPunctuation(text, i);
            if (right && (left || weak)) return true;
            i += width;
        }
        return false;
    }

    internal bool? ParagraphDirection(string text)
    {
        if (bidiClasses.Length == 0) return null;
        int isolate = 0;
        for (int i = 0; i < text.Length;) {
            int width = Char.IsSurrogatePair(text, i) ? 2 : 1;
            int scalar = width == 2 ? Char.ConvertToUtf32(text, i) : text[i];
            i += width;
            if (scalar >= 0x2066 && scalar <= 0x2068) { isolate++; continue; }
            if (scalar == 0x2069 && isolate > 0) { isolate--; continue; }
            if (isolate != 0) continue;
            string bidi = Lookup(bidiClasses, scalar);
            if (bidi == "L") return false;
            if (bidi == "R" || bidi == "AL") return true;
        }
        return false;
    }

    sealed class GraphemeCharacter
    {
        internal int Offset;
        internal string Class;
        internal string Conjunct;
        internal bool Pictograph;
        internal bool Breaks { get { return Class == "CR" || Class == "LF" || Class == "Control"; } }
    }

    internal int[] GraphemeBoundaries(string text)
    {
        if (graphemeClasses == null || graphemeClasses.Length == 0)
            return StringInfo.ParseCombiningCharacters(text);
        if (!text.Any(c => c > 0x7f))
            return Enumerable.Range(0, text.Length).Where(i => i == 0 || text[i] != '\n' || text[i - 1] != '\r').ToArray();
        var values = new List<GraphemeCharacter>();
        for (int i = 0; i < text.Length;) {
            int width = Char.IsSurrogatePair(text, i) ? 2 : 1;
            int scalar = width == 2 ? Char.ConvertToUtf32(text, i) : text[i];
            values.Add(new GraphemeCharacter {
                Offset = i,
                Class = scalar >= 0xac00 && scalar <= 0xd7a3
                    ? (scalar - 0xac00) % 28 == 0 ? "LV" : "LVT" : Lookup(graphemeClasses, scalar),
                Conjunct = Lookup(indicConjuncts, scalar),
                Pictograph = Lookup(pictographs, scalar).Length != 0
            });
            i += width;
        }
        var boundaries = new List<int> { 0 };
        int precedingIndicators = values[0].Class == "Regional_Indicator" ? 1 : 0;
        for (int i = 1; i < values.Count; i++) {
            if (GraphemeBreak(values, i, precedingIndicators)) boundaries.Add(values[i].Offset);
            precedingIndicators = values[i].Class == "Regional_Indicator" ? precedingIndicators + 1 : 0;
        }
        return boundaries.ToArray();
    }

    // UAX #29 extended grapheme rules, evaluated in order.
    static bool GraphemeBreak(List<GraphemeCharacter> values, int i, int precedingIndicators)
    {
        var before = values[i - 1];
        var after = values[i];
        if (before.Class == "CR" && after.Class == "LF") return false;
        if (before.Breaks || after.Breaks) return true;
        if (before.Class == "L" && (after.Class == "L" || after.Class == "V" ||
            after.Class == "LV" || after.Class == "LVT")) return false;
        if ((before.Class == "LV" || before.Class == "V") && (after.Class == "V" || after.Class == "T")) return false;
        if ((before.Class == "LVT" || before.Class == "T") && after.Class == "T") return false;
        if (after.Class == "Extend" || after.Class == "ZWJ" || after.Class == "SpacingMark" ||
            before.Class == "Prepend") return false;
        if (after.Conjunct == "Consonant") {
            bool linker = false;
            int p = i - 1;
            for (; p >= 0 && (values[p].Conjunct == "Extend" || values[p].Conjunct == "Linker"); p--)
                linker |= values[p].Conjunct == "Linker";
            if (p >= 0 && linker && values[p].Conjunct == "Consonant") return false;
        }
        if (after.Pictograph && before.Class == "ZWJ") {
            int p = i - 2;
            while (p >= 0 && values[p].Class == "Extend") p--;
            if (p >= 0 && values[p].Pictograph) return false;
        }
        return after.Class != "Regional_Indicator" || precedingIndicators % 2 == 0;
    }

    string ScopeAt(string text, int index, int width)
    {
        return UnicodeScope(width == 2 ? Char.ConvertToUtf32(text, index) : text[index]);
    }

    internal string ScopeKey(Profile profile, string text)
    {
        if (profile != null) return profile.Id;
        for (int index = 0; index < text.Length;) {
            int width = Char.IsSurrogatePair(text, index) ? 2 : 1;
            string key = ScopeAt(text, index, width);
            if (key != "INHERITED" && !Neutral(text[index])) return key;
            index += width;
        }
        return null;
    }

    static bool Neutral(char c) {
        return Char.IsWhiteSpace(c) || c >= ' ' && c <= '/' || c >= ':' && c <= '@' || c >= '[' && c <= '`' ||
               c >= '{' && c <= '~' || c >= '\u2000' && c <= '\u206F';
    }
    internal IEnumerable<Tuple<Profile, string>> Split(string value)
    {
        int first = 0, lastStrong = 0;
        string previous = null;
        Profile active = null;
        for (int i = 0; i < value.Length;) {
            int width = Char.IsSurrogatePair(value, i) ? 2 : 1;
            Profile profile = width == 1 ? Script(value[i]) : null;
            string current = profile == null ? ScopeAt(value, i, width) : profile.Id;
            if (profile == null && (current == "INHERITED" || Neutral(value[i]))) {
                if (current == "INHERITED" && previous != null && i == lastStrong) lastStrong = i + width;
                i += width;
                continue;
            }
            if (previous != null && (previous != current || active != profile)) {
                yield return Tuple.Create(active, value.Substring(first, lastStrong - first));
                if (lastStrong < i) yield return Tuple.Create<Profile, string>(null, value.Substring(lastStrong, i - lastStrong));
                first = i;
            }
            previous = current;
            active = profile;
            i += width;
            lastStrong = i;
        }
        if (first < value.Length) yield return Tuple.Create(active, value.Substring(first));
    }

    static string RequiredGlyphs(string text)
    {
        var seen = new HashSet<int>();
        var required = new StringBuilder();
        for (int i = 0; i < text.Length;) {
            int width = Char.IsSurrogatePair(text, i) ? 2 : 1;
            int scalar = width == 2 ? Char.ConvertToUtf32(text, i) : text[i];
            var category = CharUnicodeInfo.GetUnicodeCategory(text, i);
            if (category != UnicodeCategory.Format && category != UnicodeCategory.Control &&
                !Char.IsWhiteSpace(text, i) && !(scalar >= 0xfe00 && scalar <= 0xfe0f) &&
                !(scalar >= 0xe0100 && scalar <= 0xe01ef) && seen.Add(scalar))
                required.Append(text, i, width);
            i += width;
        }
        return required.ToString();
    }

    HashSet<char> TypingSlots(string family)
    {
        HashSet<char> slots;
        if (typingSlots.TryGetValue(family, out slots)) return slots;
        List<XmlElement> candidates;
        if (!typingCandidates.TryGetValue(family, out candidates)) return null;
        var item = candidates.LastOrDefault(MatchesFile);
        if (item != null)
            slots = new HashSet<char>(item.GetAttribute("legacyKeys").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => (char)Int32.Parse(value, NumberStyles.HexNumber)));
        typingSlots.Add(family, slots);
        return slots;
    }

    internal bool HasNativeTyping(string family) { return TypingSlots(family) != null; }

    internal bool IsEncodedTypingSlot(string family, char character)
    {
        var slots = TypingSlots(family);
        return slots != null && slots.Contains(character);
    }

    internal bool SupportsUnicode(string family, string text)
    {
        string check = RequiredGlyphs(text);
        string coverage;
        if (HasNativeTyping(family))
            return !check.Any(c => IsEncodedTypingSlot(family, c)) && (check.Length == 0 || Covers(family, check));
        // X3 and the Windows text stack can shape Unicode into the legacy
        // Arabic slots even though these fonts have no Unicode cmap.
        if (nativeCoverage.TryGetValue(family, out coverage))
            return check.All(c => coverage.IndexOf(c) >= 0);
        return installed.Contains(family) && !nativeArabicFamilies.Contains(family) && !IsLegacyFamily(family) &&
            (check.Length == 0 || Covers(family, check));
    }

    internal string SelectUnicode(Profile profile, string text, string source, string hanContext)
    {
        string check = RequiredGlyphs(text);
        if (check.Length == 0) return "";
        string[] preferred = profile == null ? plainPreferred : profile.Preferred;
        if (profile != null && profile.Id == "HAN" && hanContext != "") {
            var contextual = profiles.Find(p => p.Id == hanContext);
            if (contextual != null) preferred = contextual.Preferred.Concat(preferred).ToArray();
        }
        // A legacy font can claim ordinary Latin code points for different glyphs.
        // Use the ordinary Windows font preferences for an unmarked plain run.
        IEnumerable<string> candidates = preferred;
        if (profile != null)
            candidates = profile.PreferDefault ? preferred.Concat(new[] { source }) : new[] { source }.Concat(preferred);
        if (check.Any(Char.IsSurrogate)) candidates = new[] { source }.Concat(supplementaryPreferred).Concat(candidates);
        candidates = candidates.Concat(installed);
        foreach (string font in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            if (font.Length != 0 && SupportsUnicode(font, check))
                return font;
        return "";
    }

    bool Covers(string family, string text)
    {
        if (text.Length == 0) return GlyphIds(family, text, true) != null;
        HashSet<int> verified;
        if (!coveredGlyphs.TryGetValue(family, out verified))
            coveredGlyphs.Add(family, verified = new HashSet<int>());
        var missing = new HashSet<int>();
        var check = new StringBuilder();
        for (int offset = 0; offset < text.Length;) {
            int width = Char.IsSurrogatePair(text, offset) ? 2 : 1;
            int scalar = width == 2 ? Char.ConvertToUtf32(text, offset) : text[offset];
            if (!verified.Contains(scalar) && missing.Add(scalar)) check.Append(text, offset, width);
            offset += width;
        }
        if (missing.Count == 0) return true;
        if (GlyphIds(family, check.ToString(), true) == null) return false;
        verified.UnionWith(missing);
        return true;
    }

    internal bool SupportsLegacyOutput(string family, string text)
    {
        string required = RequiredGlyphs(text);
        var profile = LegacyProfile(family);
        var face = profile == null ? null : profile.FindLegacy(family);
        // A fingerprint can certify a subset of a legacy cmap. It also
        // exposes Windows symbol slots that GDI's Unicode query may reject.
        if (face != null && !String.IsNullOrEmpty(face.VerifiedSlots))
            return required.All(c => face.VerifiedSlots.IndexOf(c) >= 0);
        return required.Length == 0 || Covers(family, required);
    }

    ushort[] GlyphIds(string family, string text, bool fullUnicode = false)
    {
        if (dc == IntPtr.Zero) return null;
        IntPtr fontHandle = IntPtr.Zero, previous = IntPtr.Zero;
        try {
            using (var font = new Font(family, 12)) {
                if (!String.Equals(family, font.FontFamily.Name, StringComparison.OrdinalIgnoreCase)) return null;
                fontHandle = font.ToHfont();
                previous = SelectObject(dc, fontHandle);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;
                var face = new StringBuilder(128);
                if (GetTextFace(dc, face.Capacity, face) <= 0 ||
                    !String.Equals(face.ToString(), family, StringComparison.OrdinalIgnoreCase)) return null;
                if (fullUnicode && text.Any(Char.IsSurrogate)) {
                    byte[] cmap;
                    if (!fullCmaps.TryGetValue(family, out cmap)) fullCmaps[family] = cmap = ReadCmap();
                    var bmp = new StringBuilder();
                    for (int i = 0; i < text.Length; i++) {
                        if (!Char.IsSurrogate(text[i])) { bmp.Append(text[i]); continue; }
                        if (!Char.IsSurrogatePair(text, i) || !CmapHasScalar(cmap, Char.ConvertToUtf32(text, i))) return null;
                        i++;
                    }
                    text = bmp.ToString();
                }
                var glyphs = new ushort[text.Length];
                if (text.Length == 0) return glyphs;
                return GetGlyphIndices(dc, text, text.Length, glyphs, 1) != UInt32.MaxValue &&
                    glyphs.All(glyph => glyph != 0 && glyph != UInt16.MaxValue) ? glyphs : null;
            }
        } catch (ArgumentException) { return null; }
        finally {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (fontHandle != IntPtr.Zero) DeleteObject(fontHandle);
        }
    }

    byte[] ReadCmap()
    {
        const uint cmapTag = 0x70616d63;
        uint size = GetFontData(dc, cmapTag, 0, null, 0);
        if (size < 4 || size > 16 * 1024 * 1024) return null;
        var data = new byte[(int)size];
        return GetFontData(dc, cmapTag, 0, data, size) == size ? data : null;
    }

    static int UInt16At(byte[] data, int p) { return data[p] << 8 | data[p + 1]; }
    static uint UInt32At(byte[] data, int p) { return (uint)UInt16At(data, p) << 16 | (uint)UInt16At(data, p + 2); }

    internal static bool CmapHasScalar(byte[] data, int scalar)
    {
        if (data == null || data.Length < 4) return false;
        int entries = UInt16At(data, 2);
        for (int i = 4; entries-- > 0 && i <= data.Length - 8; i += 8) {
            int platform = UInt16At(data, i);
            if (platform != 0 && !(platform == 3 && UInt16At(data, i + 2) == 10)) continue;
            uint offset = UInt32At(data, i + 4);
            if (offset > data.Length - 16) continue;
            int table = (int)offset;
            int format = UInt16At(data, table);
            uint size = UInt32At(data, table + 4);
            if (size < 16 || size > data.Length - table) continue;
            if (format == 10 && size >= 20) {
                uint first = UInt32At(data, table + 12), count = UInt32At(data, table + 16);
                if (scalar >= first && scalar - first < count && count <= (size - 20) / 2 &&
                    UInt16At(data, table + 20 + ((int)scalar - (int)first) * 2) != 0) return true;
            }
            if (format != 12 && format != 13) continue;
            uint groups = UInt32At(data, table + 12);
            if (groups > (size - 16) / 12) continue;
            int low = 0, high = (int)groups - 1;
            while (low <= high) {
                int mid = low + (high - low) / 2, p = table + 16 + mid * 12;
                uint first = UInt32At(data, p), last = UInt32At(data, p + 4);
                if (scalar < first) high = mid - 1;
                else if (scalar > last) low = mid + 1;
                else {
                    uint glyph = UInt32At(data, p + 8) + (format == 12 ? (uint)scalar - first : 0);
                    if (glyph > 0 && glyph < UInt16.MaxValue) return true;
                    break;
                }
            }
        }
        return false;
    }

    public void Dispose() { if (dc != IntPtr.Zero) DeleteDC(dc); }
}
