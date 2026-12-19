using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// The 3D point lists (IfcCartesianPointList3D) of a file whose cached read model was parsed without them: where each list is
    /// in the file, which face set or indexed poly curve uses it, and its coordinates, read from the file on demand.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Point lists hold most of the data of tessellated files, and xBIM keeps every parsed entity in memory for the life of the
    /// model (Xbim.IO.MemoryModel 6.1.605: about 8 bytes of memory per byte of file). Skipping them when parsing saves about a third
    /// of the memory of tessellated models; see <see cref="XbimDocumentCache"/>. xBIM leaves the reference of the owner
    /// (<c>IfcTessellatedFaceSet.Coordinates</c>, <c>IfcIndexedPolyCurve.Points</c>) null when it skips the list, so
    /// <see cref="Scan"/> records the list each owner references. A point list used directly as a representation item or styled
    /// item also loses that reference; IfcHopper does not facet such items, so only their "skipped" diagnostic is lost.
    /// </para>
    /// <para>
    /// Holds no open file handle. Each read opens the file, checks that it is unchanged since the scan (same last-write time and
    /// length, as <see cref="XbimDocumentCache.UnchangedPathOf"/>) and throws <see cref="XbimSourceChangedException"/> otherwise.
    /// Imported files are untrusted: every count comes from the bytes actually read, and malformed text throws
    /// <see cref="InvalidDataException"/> naming the file and entity.
    /// </para>
    /// <para>Thread-safe: immutable after the scan, and every read uses its own file stream.</para>
    /// </remarks>
    internal sealed class XbimRawEntities
    {
        /// <summary>The entity types the cached read model skips, as STEP keywords.</summary>
        internal static readonly string[] SkippedTypes = { PointList3D };

        private const string PointList3D = "IFCCARTESIANPOINTLIST3D";

        // Entities whose first attribute is a point list reference, in IFC4 and IFC4X3: IfcTessellatedFaceSet.Coordinates (its subtypes
        // IfcTriangulatedFaceSet, IfcPolygonalFaceSet and IfcTriangulatedIrregularNetwork) and IfcIndexedPolyCurve.Points.
        private static readonly string[] Owners = { "IFCTRIANGULATEDFACESET", "IFCPOLYGONALFACESET", "IFCTRIANGULATEDIRREGULARNETWORK", "IFCINDEXEDPOLYCURVE" };

        // Marks a label defined more than once; reading it is refused rather than guessing which definition xBIM would have kept.
        private const long Duplicate = -1;
        private const int DuplicateOwner = -1;

        private readonly string _path;
        private readonly DateTime _lastWrite;
        private readonly long _length;
        private readonly Dictionary<int, (long Offset, int Length)> _lists;
        private readonly Dictionary<int, int> _listOf;

        // Largest decimal exponent bound of any coordinate: every coordinate x satisfies |x| <= 10^_magnitude.
        private readonly int _magnitude;

        private XbimRawEntities(string path, DateTime lastWrite, long length, Dictionary<int, (long, int)> lists, Dictionary<int, int> listOf, int magnitude)
        {
            _path = path;
            _lastWrite = lastWrite;
            _length = length;
            _lists = lists;
            _listOf = listOf;
            _magnitude = magnitude;
        }

        /// <summary>Number of point lists found by the scan.</summary>
        internal int Count => _lists.Count;

        /// <summary>Locates the point lists of a STEP file and the owner of each, in one pass over the bytes.</summary>
        /// <param name="path">Full path of the file.</param>
        /// <param name="lastWrite">Last-write time (UTC) of the file the model was parsed from; later reads check it.</param>
        /// <param name="length">Length of the file the model was parsed from; later reads check it.</param>
        /// <remarks>Entities whose header is broken by a comment, or complex (multi-type) entities, are not recognised; their owners
        /// then read as having no coordinates.</remarks>
        public static XbimRawEntities Scan(string path, DateTime lastWrite, long length)
        {
            var scanner = new Scanner();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan))
            {
                var buffer = new byte[1 << 20];
                long position = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    scanner.Feed(buffer, read, position);
                    position += read;
                }
            }
            return new XbimRawEntities(path, lastWrite, length, scanner.Lists, scanner.ListOf, scanner.Magnitude);
        }

        /// <summary>
        /// The coordinates of the skipped point list that <paramref name="ownerLabel"/> references, one array of three values per
        /// point, in file units; null when the owner references no skipped list (e.g. a 2D list, which the model keeps).
        /// </summary>
        /// <exception cref="XbimSourceChangedException">The file changed, moved or was deleted since it was scanned.</exception>
        /// <exception cref="InvalidDataException">The point list is malformed or defined more than once.</exception>
        /// <exception cref="IOException">The file cannot be read, e.g. because it is locked.</exception>
        public List<double[]> CoordinatesOf(int ownerLabel)
        {
            if (!_listOf.TryGetValue(ownerLabel, out var label)) return null;
            if (label == DuplicateOwner) throw new InvalidDataException($"'{Path.GetFileName(_path)}' defines #{ownerLabel} more than once.");
            if (!_lists.ContainsKey(label)) return null;
            using (var stream = Open()) return Read(stream, label);
        }

        /// <summary>
        /// Whether any coordinate of a point list is at least <paramref name="limitMetres"/> from the origin along an axis, like
        /// the screening of the other coordinates in <see cref="XbimCoordinateChecks"/>. Lists that cannot be parsed are ignored,
        /// as the faceting reports them.
        /// </summary>
        /// <param name="toMetres">Length unit of the file in metres.</param>
        /// <param name="limitMetres">Absolute coordinate, in metres, from which a coordinate is large.</param>
        /// <remarks>Usually answered from the magnitude recorded by the scan. Only a file that may hold large coordinates is read
        /// again, list by list, until the first large coordinate.</remarks>
        /// <exception cref="XbimSourceChangedException">The file changed since it was scanned.</exception>
        public bool HasLargeCoordinates(double toMetres, double limitMetres)
        {
            if (_lists.Count == 0 || _magnitude == int.MinValue) return false;
            var scale = Math.Abs(toMetres);
            // Rounding is monotonic, so |x| <= 10^magnitude gives |x * scale| <= 10^magnitude * scale; the factor covers Math.Pow.
            if (_magnitude < 300 && Math.Pow(10, _magnitude) * scale * (1 + 1e-9) < limitMetres) return false;

            using (var stream = Open())
                foreach (var label in _lists.Keys)
                {
                    List<double[]> points;
                    try { points = Read(stream, label); }
                    catch (InvalidDataException) { continue; }
                    if (points.Any(p => p.Any(v => Math.Abs(v * toMetres) >= limitMetres))) return true;
                }
            return false;
        }

        private FileStream Open()
        {
            FileStream stream;
            try
            {
                stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException)
            {
                throw Changed(e);
            }
            try
            {
                if (stream.Length != _length || File.GetLastWriteTimeUtc(_path) != _lastWrite) throw Changed(null);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        private XbimSourceChangedException Changed(Exception inner) => new XbimSourceChangedException(
            $"The IFC file '{_path}' was changed, moved or deleted after Read IFC read it, so geometry that was not shown yet cannot be read. " +
            "Keep the file unchanged while you work with it, or read it again (recompute Read IFC).", inner);

        private List<double[]> Read(FileStream stream, int label)
        {
            var (offset, length) = _lists[label];
            if (offset == Duplicate) throw new InvalidDataException($"'{Path.GetFileName(_path)}' defines #{label} more than once.");
            var bytes = new byte[length];
            stream.Position = offset;
            var read = 0;
            while (read < length)
            {
                var count = stream.Read(bytes, read, length - read);
                if (count == 0) throw Changed(null);
                read += count;
            }
            return new Parser(bytes, label, this).PointList();
        }

        /// <summary>
        /// Finds entity instances (<c>#label = KEYWORD(</c>) outside strings and comments, recording point lists and owners.
        /// Fed the file in blocks, so it keeps all its state between calls.
        /// </summary>
        private sealed class Scanner
        {
            private enum Mode { Normal, Slash, Comment, CommentStar, String, StringQuote }
            private enum Part { Start, Label, AfterLabel, BeforeKeyword, Keyword, AfterKeyword, OwnerFirst, OwnerReference, Points, Body }
            private enum Kind { Other, PointList, Owner }

            public readonly Dictionary<int, (long, int)> Lists = new Dictionary<int, (long, int)>();
            public readonly Dictionary<int, int> ListOf = new Dictionary<int, int>();
            public int Magnitude = int.MinValue;

            private Mode _mode;
            private Part _part;
            private Kind _kind;
            private long _start;
            private int _label, _reference, _digits;
            private readonly char[] _keyword = new char[40];
            private int _keywordLength;

            // Number in a point list: digits before the decimal point (leading zeros excluded) and exponent.
            private bool _inNumber, _inFraction, _inExponent, _negativeExponent;
            private int _integerDigits, _exponent;

            public void Feed(byte[] buffer, int count, long position)
            {
                for (int i = 0; i < count; i++)
                {
                    var c = (char)buffer[i];
                    switch (_mode)
                    {
                        case Mode.String:
                            if (c == '\'') _mode = Mode.StringQuote;
                            continue;
                        case Mode.StringQuote:
                            // '' is an apostrophe inside the string; anything else follows the closing quote.
                            if (c == '\'') { _mode = Mode.String; continue; }
                            _mode = Mode.Normal;
                            break;
                        case Mode.Comment:
                            if (c == '*') _mode = Mode.CommentStar;
                            continue;
                        case Mode.CommentStar:
                            if (c == '/') { _mode = Mode.Normal; Next(' ', position + i); }
                            else if (c != '*') _mode = Mode.Comment;
                            continue;
                        case Mode.Slash:
                            if (c == '*') { _mode = Mode.Comment; continue; }
                            _mode = Mode.Normal;
                            Next('/', position + i - 1);
                            break;
                    }

                    if (c == '/') { _mode = Mode.Slash; continue; }
                    Next(c, position + i);
                    if (c == '\'') _mode = Mode.String;
                }
            }

            private static bool IsSpace(char c) => c == ' ' || c == '\t' || c == '\r' || c == '\n';
            private static bool IsDigit(char c) => c >= '0' && c <= '9';
            private static bool IsLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

            /// <summary>Advances the statement state by one character outside strings and comments (a comment counts as a space).</summary>
            private void Next(char c, long position)
            {
                if (c == ';')
                {
                    EndNumber();
                    if (_part == Part.Points) Record(position);
                    _part = Part.Start;
                    return;
                }

                switch (_part)
                {
                    case Part.Start:
                        if (c == '#') { _start = position; _label = 0; _digits = 0; _part = Part.Label; }
                        else if (!IsSpace(c)) _part = Part.Body;
                        return;
                    case Part.Label:
                        if (IsDigit(c) && _label <= (int.MaxValue - 9) / 10) { _label = _label * 10 + (c - '0'); _digits++; return; }
                        if (_digits == 0 || IsDigit(c)) { _part = Part.Body; return; }
                        _part = Part.AfterLabel;
                        goto case Part.AfterLabel;
                    case Part.AfterLabel:
                        _part = c == '=' ? Part.BeforeKeyword : IsSpace(c) ? Part.AfterLabel : Part.Body;
                        return;
                    case Part.BeforeKeyword:
                        if (IsLetter(c)) { _keywordLength = 0; _part = Part.Keyword; goto case Part.Keyword; }
                        if (!IsSpace(c)) _part = Part.Body;
                        return;
                    case Part.Keyword:
                        if (IsLetter(c) || IsDigit(c) || c == '_')
                        {
                            if (_keywordLength < _keyword.Length) _keyword[_keywordLength] = char.ToUpperInvariant(c);
                            _keywordLength++;
                            return;
                        }
                        _kind = Classify();
                        _part = Part.AfterKeyword;
                        goto case Part.AfterKeyword;
                    case Part.AfterKeyword:
                        if (c == '(') _part = _kind == Kind.PointList ? Part.Points : _kind == Kind.Owner ? Part.OwnerFirst : Part.Body;
                        else if (!IsSpace(c)) _part = Part.Body;
                        return;
                    case Part.OwnerFirst:
                        if (c == '#') { _reference = 0; _digits = 0; _part = Part.OwnerReference; }
                        else if (!IsSpace(c)) _part = Part.Body;
                        return;
                    case Part.OwnerReference:
                        if (IsDigit(c) && _reference <= (int.MaxValue - 9) / 10) { _reference = _reference * 10 + (c - '0'); _digits++; return; }
                        if (_digits > 0 && !IsDigit(c)) ListOf[_label] = ListOf.ContainsKey(_label) ? DuplicateOwner : _reference;
                        _part = Part.Body;
                        return;
                    case Part.Points:
                        Number(c);
                        return;
                }
            }

            private Kind Classify()
            {
                if (_keywordLength > _keyword.Length) return Kind.Other;
                if (Is(PointList3D)) return Kind.PointList;
                foreach (var owner in Owners) if (Is(owner)) return Kind.Owner;
                return Kind.Other;
            }

            private bool Is(string keyword)
            {
                if (keyword.Length != _keywordLength) return false;
                for (int i = 0; i < keyword.Length; i++) if (_keyword[i] != keyword[i]) return false;
                return true;
            }

            private void Record(long end)
            {
                var length = end + 1 - _start;
                Lists[_label] = Lists.ContainsKey(_label) || length > int.MaxValue ? (Duplicate, 0) : (_start, (int)length);
            }

            /// <summary>Tracks the magnitude of the numbers of a point list without parsing them.</summary>
            private void Number(char c)
            {
                if (!_inNumber)
                {
                    if (!IsDigit(c) && c != '+' && c != '-' && c != '.') return;
                    _inNumber = true;
                    _inFraction = _inExponent = _negativeExponent = false;
                    _integerDigits = _exponent = 0;
                    if (c == '.') _inFraction = true;
                    else if (IsDigit(c) && c != '0') _integerDigits = 1;
                    return;
                }

                if (IsDigit(c))
                {
                    if (_inExponent) _exponent = Math.Min(_exponent * 10 + (c - '0'), 100000);
                    else if (!_inFraction && (_integerDigits > 0 || c != '0')) _integerDigits = Math.Min(_integerDigits + 1, 100000);
                }
                else if (c == '.' && !_inFraction && !_inExponent) _inFraction = true;
                else if ((c == 'E' || c == 'e') && !_inExponent) _inExponent = true;
                else if ((c == '+' || c == '-') && _inExponent) _negativeExponent = c == '-';
                else EndNumber();
            }

            private void EndNumber()
            {
                if (!_inNumber) return;
                _inNumber = false;
                // |x| < 10^(integer digits + exponent), up to rounding to the nearest double, which can reach the bound itself.
                Magnitude = Math.Max(Magnitude, _integerDigits + (_negativeExponent ? -_exponent : _exponent));
            }
        }

        /// <summary>Parses one IfcCartesianPointList3D instance: <c>#label = IFCCARTESIANPOINTLIST3D(((x,y,z),...)[,TagList]);</c></summary>
        private sealed class Parser
        {
            private readonly byte[] _text;
            private readonly int _label;
            private readonly XbimRawEntities _source;
            private int _at;

            public Parser(byte[] text, int label, XbimRawEntities source)
            {
                _text = text;
                _label = label;
                _source = source;
            }

            public List<double[]> PointList()
            {
                // The scan found this entity here; anything else means the file was rewritten keeping its time stamp and length.
                Skip();
                if (!Take('#') || Integer() != _label) throw _source.Changed(null);
                Skip();
                if (!Take('=')) throw _source.Changed(null);
                Skip();
                if (!Keyword(PointList3D)) throw _source.Changed(null);
                Expect('(');

                var points = new List<double[]>();
                if (Peek() == '$') throw Invalid("has no coordinates");
                Expect('(');
                if (!Take(')'))
                {
                    do
                    {
                        Expect('(');
                        var point = new double[3];
                        for (int k = 0; k < 3; k++)
                        {
                            if (k > 0 && Peek() == ')') throw Invalid("has a point that does not have three coordinates");
                            if (k > 0) Expect(',');
                            point[k] = Number();
                        }
                        if (!Take(')')) throw Invalid("has a point that does not have three coordinates");
                        points.Add(point);
                    }
                    while (Take(','));
                    Expect(')');
                }

                // IFC4X3 adds an optional TagList: $ or a list of labels.
                if (Take(','))
                {
                    if (!Take('$')) SkipList();
                }
                Expect(')');
                Expect(';');
                Skip();
                if (_at != _text.Length) throw Invalid("has unexpected text after its end");
                return points;
            }

            private InvalidDataException Invalid(string problem) =>
                new InvalidDataException($"IfcCartesianPointList3D #{_label} in '{Path.GetFileName(_source._path)}' {problem}.");

            private int Peek()
            {
                Skip();
                return _at < _text.Length ? _text[_at] : -1;
            }

            private bool Take(char c)
            {
                if (Peek() != c) return false;
                _at++;
                return true;
            }

            private void Expect(char c)
            {
                if (!Take(c)) throw Invalid(_at < _text.Length ? $"is malformed at '{(char)_text[_at]}' where '{c}' was expected" : $"ends where '{c}' was expected");
            }

            /// <summary>Skips white space and comments.</summary>
            private void Skip()
            {
                while (_at < _text.Length)
                {
                    var c = _text[_at];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _at++;
                    else if (c == '/' && _at + 1 < _text.Length && _text[_at + 1] == '*')
                    {
                        var end = _at + 2;
                        while (end + 1 < _text.Length && !(_text[end] == '*' && _text[end + 1] == '/')) end++;
                        if (end + 1 >= _text.Length) throw Invalid("has an unterminated comment");
                        _at = end + 2;
                    }
                    else return;
                }
            }

            private bool Keyword(string keyword)
            {
                var end = _at;
                while (end < _text.Length && (char.IsLetterOrDigit((char)_text[end]) || _text[end] == '_')) end++;
                if (end - _at != keyword.Length) return false;
                for (int i = 0; i < keyword.Length; i++)
                    if (char.ToUpperInvariant((char)_text[_at + i]) != keyword[i]) return false;
                _at = end;
                return true;
            }

            private int Integer()
            {
                var start = _at;
                long value = 0;
                while (_at < _text.Length && _text[_at] >= '0' && _text[_at] <= '9' && value <= int.MaxValue) value = value * 10 + (_text[_at++] - '0');
                return _at == start || value > int.MaxValue ? -1 : (int)value;
            }

            /// <summary>
            /// A STEP real or integer, converted as xBIM does (Xbim.IO.Step21 6.1.605): reals with <see cref="double.Parse(string, NumberStyles, IFormatProvider)"/>
            /// in the invariant culture, integers through <see cref="long"/>. So the coordinates are the same as those of a full parse on
            /// the same runtime, .NET Framework included. Values xBIM turns into NaN or infinity are refused instead.
            /// </summary>
            private double Number()
            {
                Skip();
                var start = _at;
                if (_at < _text.Length && (_text[_at] == '+' || _text[_at] == '-')) _at++;
                var digits = Digits();
                var real = false;
                if (_at < _text.Length && _text[_at] == '.') { _at++; digits += Digits(); real = true; }
                if (digits > 0 && _at < _text.Length && (_text[_at] == 'E' || _text[_at] == 'e'))
                {
                    _at++;
                    if (_at < _text.Length && (_text[_at] == '+' || _text[_at] == '-')) _at++;
                    if (Digits() == 0) throw Invalid("has a malformed number");
                    real = true;
                }
                if (digits == 0) throw Invalid(_at < _text.Length && _text[_at] == '$' ? "has a missing coordinate" : "has a malformed number");

                var token = System.Text.Encoding.ASCII.GetString(_text, start, _at - start);
                double value;
                if (real)
                {
                    if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) throw Invalid("has a number out of range");
                }
                else
                {
                    if (!long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)) throw Invalid("has a number out of range");
                    value = integer;
                }
                if (double.IsNaN(value) || double.IsInfinity(value)) throw Invalid("has a number out of range");
                return value;
            }

            private int Digits()
            {
                var start = _at;
                while (_at < _text.Length && _text[_at] >= '0' && _text[_at] <= '9') _at++;
                return _at - start;
            }

            /// <summary>Skips a parenthesised list, including nested lists and strings.</summary>
            private void SkipList()
            {
                Expect('(');
                var depth = 1;
                while (depth > 0)
                {
                    if (_at >= _text.Length) throw Invalid("ends inside a list");
                    var c = _text[_at++];
                    if (c == '(') depth++;
                    else if (c == ')') depth--;
                    else if (c == '\'')
                    {
                        while (true)
                        {
                            if (_at >= _text.Length) throw Invalid("ends inside a string");
                            if (_text[_at++] != '\'') continue;
                            if (_at < _text.Length && _text[_at] == '\'') { _at++; continue; }
                            break;
                        }
                    }
                    else if (c == '/' && _at < _text.Length && _text[_at] == '*') { _at--; Skip(); }
                }
            }
        }
    }

    /// <summary>
    /// The source file of a cached read model changed, moved or was deleted after it was read, so data the model reads from the
    /// file on demand (see <see cref="XbimRawEntities"/>) is no longer available. Reading the file again fixes it.
    /// </summary>
    internal sealed class XbimSourceChangedException : IOException
    {
        public XbimSourceChangedException(string message, Exception inner) : base(message, inner) { }
    }
}
