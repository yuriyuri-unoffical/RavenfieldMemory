using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace RavenfieldMemory.Tools
{
    public sealed class ScriptIssue
    {
        public int Section;
        public string Script;
        public int? Line;
        public string Fault;
        public long Count;
        public string Name;
        public string Severity;
    }

    // No stack frames, raw messages, directory names or hash values leave the scanner.
    public sealed class ScriptLog
    {
        const int MaxRows = 65536;
        const string Marker = "Lua Error:";
        const string Warning = "Lua Warning:";
        const string RuntimeFault = "[originated as ScriptRuntimeException in ";
        // MoonSharp reports Script:(line,column-end): and multi-line ranges.
        // Also recognize plain Script.lua:line: locations.
        static readonly Regex Location = new Regex(
            @"^(.{1,512}?):(?:\(([0-9]{1,9})(?:,[0-9]{1,9}(?:-[0-9]{1,9}(?:,[0-9]{1,9})?)?)?\)|([0-9]{1,9})):[ \t]*",
            RegexOptions.CultureInvariant);
        static readonly Regex SafeName = new Regex(
            @"\A[\p{L}_][\p{L}0-9_-]{0,43}(?:\.[lL][uU][aA])?\z", RegexOptions.CultureInvariant);
        static readonly Regex LongNumber = new Regex("[0-9]{8}", RegexOptions.CultureInvariant);

        readonly Dictionary<string, int> aliases = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly Dictionary<string, ScriptIssue> active = new Dictionary<string, ScriptIssue>(StringComparer.Ordinal);
        readonly List<ScriptIssue> result = new List<ScriptIssue>();
        readonly bool names;
        readonly bool warnings;
        readonly SHA256 hasher;
        int section;

        ScriptLog(bool includeNames, bool includeWarnings, SHA256 hash)
        {
            names = includeNames;
            warnings = includeWarnings;
            hasher = hash;
        }

        static string ShortName(string source)
        {
            if (source.IndexOf("://", StringComparison.Ordinal) >= 0 ||
                source.IndexOfAny(new char[] {'@','?','#','<','>'}) >= 0) return null;
            int cut = Math.Max(source.LastIndexOf('/'), source.LastIndexOf('\\'));
            string leaf = source.Substring(cut+1);
            if (cut >= 0 && !leaf.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) return null;
            return SafeName.IsMatch(leaf) && !LongNumber.IsMatch(leaf) ? leaf : null;
        }

        static string Classify(string message)
        {
            string s = message.ToLowerInvariant();
            if (s.StartsWith("attempt to index a nil", StringComparison.Ordinal)) return "NilIndex";
            if (s.StartsWith("attempt to call a nil", StringComparison.Ordinal)) return "NilCall";
            if (s.StartsWith("attempt to index", StringComparison.Ordinal)) return "IndexType";
            if (s.StartsWith("attempt to call", StringComparison.Ordinal)) return "CallType";
            if (s.StartsWith("could not get value with id", StringComparison.Ordinal)) return "MissingValue";
            if (s.StartsWith("cannot access field", StringComparison.Ordinal)) return "FieldAccess";
            if (s.StartsWith("transform child out of bounds", StringComparison.Ordinal)) return "ChildBounds";
            if (s.StartsWith("index was out of range", StringComparison.Ordinal) ||
                s.StartsWith("index was outside", StringComparison.Ordinal)) return "IndexBounds";
            if (s.StartsWith("object reference not set", StringComparison.Ordinal) ||
                s.StartsWith("nullreferenceexception", StringComparison.Ordinal)) return "NullReference";
            if (s.StartsWith("bad argument", StringComparison.Ordinal)) return "BadArgument";
            if (s.StartsWith("syntax error", StringComparison.Ordinal) ||
                s.StartsWith("unexpected symbol", StringComparison.Ordinal)) return "Syntax";
            if (s.StartsWith("(in coroutine)", StringComparison.Ordinal)) return "Coroutine";
            return s.Length == 0 ? "Unspecified" : "Other";
        }

        void EndSection()
        {
            if (active.Count == 0)
                result.Add(new ScriptIssue { Section = section, Script = "-", Fault = "NoLuaErrors", Severity = "Error" });
            else
                result.AddRange(active.Values);
            if (result.Count > MaxRows) throw new InvalidDataException();
            active.Clear();
            section++;
        }

        void ReadLine(string text)
        {
            if (text.StartsWith("Loading scene ", StringComparison.Ordinal))
            {
                EndSection();
                return;
            }
            // Only the primary header is authoritative. Coloured echoes,
            // Rethrow lines and stack traces may all contain similar text.
            string header = text.TrimStart(' ', '\t');
            bool error = header.StartsWith(Marker, StringComparison.Ordinal);
            if (!error && (!warnings || !header.StartsWith(Warning, StringComparison.Ordinal) ||
                header.IndexOf(RuntimeFault, StringComparison.Ordinal) < 0 ||
                header.IndexOf(Marker, StringComparison.Ordinal) >= 0)) return;
            string severity = error ? "Error" : "Warning";
            string message = header.Substring(error ? Marker.Length : Warning.Length).Trim();
            Match location = Location.Match(message);
            string alias = "-";
            int? line = null;
            if (location.Success)
            {
                string source = location.Groups[1].Value;
                // Distinguish identical leaf names from separate directories,
                // but never use a stable fingerprint as a public identifier.
                string digest = Convert.ToBase64String(hasher.ComputeHash(Encoding.UTF8.GetBytes(source)));
                int id;
                if (!aliases.TryGetValue(digest, out id))
                {
                    id = aliases.Count + 1;
                    aliases.Add(digest, id);
                }
                alias = "S" + id.ToString("D3", CultureInfo.InvariantCulture);
                string raw = location.Groups[2].Success ? location.Groups[2].Value : location.Groups[3].Value;
                line = Int32.Parse(raw, CultureInfo.InvariantCulture);
                message = message.Substring(location.Length);
            }
            string fault = Classify(message);
            string key = severity + "/" + alias + "/" + line + "/" + fault;
            ScriptIssue row;
            if (!active.TryGetValue(key, out row))
            {
                if (result.Count + active.Count >= MaxRows) throw new InvalidDataException();
                row = new ScriptIssue { Section = section, Script = alias, Line = line, Fault = fault, Severity = severity };
                if (names && location.Success) row.Name = ShortName(location.Groups[1].Value);
                active.Add(key, row);
            }
            row.Count++;
        }

        // Limit the retained prefix of each physical line, including for
        // unusually long dumps. Never treat the remainder as another header.
        void Read(StreamReader reader)
        {
            char[] buffer = new char[32768], prefix = new char[2048];
            int used = 0, n;
            while ((n = reader.Read(buffer, 0, buffer.Length)) != 0)
            {
                for (int i = 0; i < n; i++)
                {
                    char c = buffer[i];
                    if (c == '\n' || c == '\r')
                    {
                        if (used != 0) ReadLine(new string(prefix, 0, used));
                        used = 0;
                    }
                    else if (used < prefix.Length) prefix[used++] = c;
                }
            }
            if (used != 0) ReadLine(new string(prefix, 0, used));
            EndSection();
        }

        public static ScriptIssue[] Scan(string path, bool includeNames)
        {
            return Scan(path, includeNames, false);
        }

        public static ScriptIssue[] Scan(string path, bool includeNames, bool includeWarnings)
        {
            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 65536))
            using (var hash = SHA256.Create())
            {
                var scanner = new ScriptLog(includeNames, includeWarnings, hash);
                scanner.Read(reader);
                scanner.result.Sort(delegate(ScriptIssue a, ScriptIssue b) {
                    int order = a.Section.CompareTo(b.Section);
                    if (order == 0) order = b.Count.CompareTo(a.Count);
                    if (order == 0) order = String.CompareOrdinal(a.Severity, b.Severity);
                    if (order == 0) order = String.CompareOrdinal(a.Script, b.Script);
                    if (order == 0) order = Nullable.Compare(a.Line, b.Line);
                    return order == 0 ? String.CompareOrdinal(a.Fault, b.Fault) : order;
                });
                return scanner.result.ToArray();
            }
        }
    }
}
