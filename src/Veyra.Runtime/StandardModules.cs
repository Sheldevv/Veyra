using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Veyra.Runtime;

namespace Veyra.Std;

/// <summary>File, directory and stream helpers for the <c>std.io</c> standard-library module.</summary>
public static class Io
{
    private static T Wrap<T>(string action, string path, Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (VeyraError)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new VeyraError($"Failed to {action} '{path}': {ex.Message}");
        }
    }

    private static void Wrap(string action, string path, Action operation) =>
        Wrap<object?>(action, path, () => { operation(); return null; });

    public static string ReadText(string path) => Wrap("read file", path, () => File.ReadAllText(path));
    public static void WriteText(string path, string contents) => Wrap("write file", path, () => File.WriteAllText(path, contents));
    public static void AppendText(string path, string contents) => Wrap("append to file", path, () => File.AppendAllText(path, contents));

    public static VeyraList<string> ReadLines(string path) => Wrap("read lines from", path, () => new VeyraList<string>(File.ReadLines(path)));
    public static void WriteLines(string path, VeyraList<string> lines) => Wrap("write lines to", path, () => File.WriteAllLines(path, lines));
    public static void AppendLines(string path, VeyraList<string> lines) => Wrap("append lines to", path, () => File.AppendAllLines(path, lines));

    public static VeyraList<byte> ReadBytes(string path) => Wrap("read bytes from", path, () => new VeyraList<byte>(File.ReadAllBytes(path)));
    public static void WriteBytes(string path, VeyraList<byte> bytes) => Wrap("write bytes to", path, () => File.WriteAllBytes(path, bytes.ToArray()));
    public static void AppendBytes(string path, VeyraList<byte> bytes) => Wrap("append bytes to", path, () =>
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        var array = bytes.ToArray();
        stream.Write(array, 0, array.Length);
    });

    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    public static bool IsFile(string path) => File.Exists(path);
    public static bool IsDirectory(string path) => Directory.Exists(path);

    public static void CreateDirectory(string path)
    {
        if (File.Exists(path)) throw new VeyraError($"Cannot create directory '{path}' because a file with that path exists.");
        Wrap("create directory", path, () => Directory.CreateDirectory(path));
    }

    public static void DeleteFile(string path)
    {
        if (!File.Exists(path)) throw new VeyraError($"File '{path}' was not found.");
        Wrap("delete file", path, () => File.Delete(path));
    }

    public static void DeleteDirectory(string path) => DeleteDirectory(path, recursive: false);

    public static void DeleteDirectory(string path, bool recursive)
    {
        if (!Directory.Exists(path)) throw new VeyraError($"Directory '{path}' was not found.");
        Wrap("delete directory", path, () => Directory.Delete(path, recursive));
    }

    public static VeyraList<string> ListDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new VeyraError($"Directory '{path}' was not found.");
        return Wrap("list directory", path, () =>
        {
            var entries = Directory.EnumerateFileSystemEntries(path)
                .Select(Path.GetFullPath)
                .OrderBy(p => p, StringComparer.Ordinal);
            return new VeyraList<string>(entries);
        });
    }

    public static VeyraList<string> ListFiles(string path)
    {
        if (!Directory.Exists(path)) throw new VeyraError($"Directory '{path}' was not found.");
        return Wrap("list files in", path, () =>
        {
            var entries = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Select(Path.GetFullPath)
                .OrderBy(p => p, StringComparer.Ordinal);
            return new VeyraList<string>(entries);
        });
    }

    public static void CopyFile(string source, string target) => CopyFile(source, target, false);

    public static void CopyFile(string source, string target, bool overwrite)
    {
        if (!File.Exists(source)) throw new VeyraError($"File '{source}' was not found.");
        Wrap("copy file to", target, () => File.Copy(source, target, overwrite));
    }

    public static void MoveFile(string source, string target) => MoveFile(source, target, overwrite: false);

    public static void MoveFile(string source, string target, bool overwrite)
    {
        if (!File.Exists(source)) throw new VeyraError($"File '{source}' was not found.");
        Wrap("move file to", target, () => File.Move(source, target, overwrite));
    }

    public static void CopyDirectory(string source, string target)
    {
        if (!Directory.Exists(source)) throw new VeyraError($"Directory '{source}' was not found.");
        if (Directory.Exists(target)) throw new VeyraError($"Target directory '{target}' already exists.");
        Wrap("copy directory to", target, () =>
        {
            var sourceRoot = Path.GetFullPath(source);
            Directory.CreateDirectory(target);
            foreach (var directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceRoot, directory);
                Directory.CreateDirectory(Path.Combine(target, relative));
            }
            foreach (var file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceRoot, file);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: false);
            }
        });
    }

    public static void MoveDirectory(string source, string target)
    {
        if (!Directory.Exists(source)) throw new VeyraError($"Directory '{source}' was not found.");
        if (Directory.Exists(target)) throw new VeyraError($"Target directory '{target}' already exists.");
        Wrap("move directory to", target, () => Directory.Move(source, target));
    }

    public static string GetFileName(string path) => Wrap("read file name of", path, () => Path.GetFileName(path) ?? "");
    public static string GetDirectoryName(string path) => Wrap("read directory name of", path, () => Path.GetDirectoryName(path) ?? "");
    public static string GetExtension(string path) => Wrap("read extension of", path, () => Path.GetExtension(path));
    public static string GetFileNameWithoutExtension(string path) => Wrap("read file name of", path, () => Path.GetFileNameWithoutExtension(path) ?? "");
    public static string GetFullPath(string path) => Wrap("resolve path", path, () => Path.GetFullPath(path));
    public static string Combine(string first, string second) => Wrap("combine paths", first, () => Path.Combine(first, second));
    public static string Combine(string first, string second, string third) => Wrap("combine paths", first, () => Path.Combine(first, second, third));

    public static StreamHandle OpenRead(string path)
    {
        if (!File.Exists(path)) throw new VeyraError($"File '{path}' was not found.");
        return Wrap("open file for reading", path, () =>
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return new StreamHandle(stream, canRead: true);
        });
    }

    public static StreamHandle OpenWrite(string path) =>
        Wrap("open file for writing", path, () => new StreamHandle(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read), canRead: false));

    public static StreamHandle OpenAppend(string path) =>
        Wrap("open file for appending", path, () => new StreamHandle(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), canRead: false));

    public static long CopyStream(StreamHandle source, StreamHandle target)
    {
        if (source is null) throw new VeyraError("Source stream must not be null.");
        if (target is null) throw new VeyraError("Target stream must not be null.");
        return Wrap("copy stream", "memory", () => source.CopyTo(target));
    }

    /// <summary>A text stream opened by <see cref="OpenRead"/>, <see cref="OpenWrite"/> or <see cref="OpenAppend"/>.</summary>
    public sealed class StreamHandle : IDisposable
    {
        private readonly FileStream _stream;
        private readonly StreamReader? _reader;
        private readonly StreamWriter? _writer;
        private bool _closed;

        internal StreamHandle(FileStream stream, bool canRead)
        {
            _stream = stream;
            if (canRead) _reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            else _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public bool AtEnd
        {
            get
            {
                EnsureOpen();
                if (_reader is null) throw new VeyraError("AtEnd is only available on read streams.");
                return _reader.Peek() < 0;
            }
        }

        public string ReadLine()
        {
            EnsureOpen();
            if (_reader is null) throw new VeyraError("This stream was not opened for reading.");
            return _reader.ReadLine() ?? "";
        }

        public string ReadToEnd()
        {
            EnsureOpen();
            if (_reader is null) throw new VeyraError("This stream was not opened for reading.");
            return _reader.ReadToEnd();
        }

        public void Write(string text)
        {
            EnsureOpen();
            if (_writer is null) throw new VeyraError("This stream was not opened for writing.");
            _writer.Write(text);
        }

        public void WriteLine(string text)
        {
            EnsureOpen();
            if (_writer is null) throw new VeyraError("This stream was not opened for writing.");
            _writer.WriteLine(text);
        }

        public void Flush()
        {
            EnsureOpen();
            _writer?.Flush();
            _stream.Flush();
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _writer?.Flush();
            _reader?.Dispose();
            _writer?.Dispose();
            _stream.Dispose();
        }

        public void Dispose() => Close();

        internal long CopyTo(StreamHandle target)
        {
            EnsureOpen();
            if (_reader is null) throw new VeyraError("The source stream was not opened for reading.");
            if (target._writer is null) throw new VeyraError("The target stream was not opened for writing.");
            target.EnsureOpen();
            var buffer = new char[8192];
            long total = 0;
            while (true)
            {
                var read = _reader.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                target._writer.Write(buffer, 0, read);
                total += read;
            }
            target._writer.Flush();
            return total;
        }

        private void EnsureOpen()
        {
            if (_closed) throw new VeyraError("The stream is closed.");
        }
    }
}

/// <summary>String, formatting and parsing helpers for the <c>std.text</c> standard-library module.</summary>
public static class Text
{
    public static string ToUpper(string value) => value.ToUpperInvariant();
    public static string ToLower(string value) => value.ToLowerInvariant();
    public static string Trim(string value) => value.Trim();
    public static string TrimStart(string value) => value.TrimStart();
    public static string TrimEnd(string value) => value.TrimEnd();
    public static bool StartsWith(string value, string prefix) => value.StartsWith(prefix, StringComparison.Ordinal);
    public static bool EndsWith(string value, string suffix) => value.EndsWith(suffix, StringComparison.Ordinal);
    public static bool Contains(string value, string part) => value.Contains(part, StringComparison.Ordinal);
    public static int IndexOf(string value, string part) => value.IndexOf(part, StringComparison.Ordinal);
    public static int LastIndexOf(string value, string part) => value.LastIndexOf(part, StringComparison.Ordinal);
    public static string Replace(string value, string oldValue, string newValue) => value.Replace(oldValue, newValue, StringComparison.Ordinal);
    public static string Repeat(string value, int count)
    {
        if (count < 0) throw new VeyraError($"Repeat count must not be negative, but was {count}.");
        var builder = new StringBuilder(value.Length * count);
        for (var i = 0; i < count; i++) builder.Append(value);
        return builder.ToString();
    }

    public static string Reverse(string value)
    {
        var chars = value.ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    public static string Substring(string value, int start)
    {
        if (start < 0 || start > value.Length) throw new VeyraError($"Substring start {start} is out of range for a string of length {value.Length}.");
        return value[start..];
    }

    public static string Substring(string value, int start, int length)
    {
        if (start < 0 || length < 0 || start + length > value.Length)
            throw new VeyraError($"Substring range ({start}, {length}) is out of range for a string of length {value.Length}.");
        return value.Substring(start, length);
    }

    public static VeyraList<string> Split(string value, string separator)
    {
        if (separator.Length == 0) throw new VeyraError("Split separator must not be empty.");
        return new VeyraList<string>(value.Split(separator, StringSplitOptions.None));
    }

    public static VeyraList<string> SplitWhitespace(string value) =>
        new(value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Join(VeyraList<string> parts, string separator) => string.Join(separator, parts);

    public static string Capitalize(string value)
    {
        if (value.Length == 0) return value;
        return char.ToUpperInvariant(value[0]) + value[1..];
    }

    public static string PadLeft(string value, int width) => PadLeft(value, width, " ");
    public static string PadLeft(string value, int width, string padding)
    {
        if (padding.Length != 1) throw new VeyraError("Padding must be exactly one character.");
        return value.PadLeft(width, padding[0]);
    }

    public static string PadRight(string value, int width) => PadRight(value, width, " ");
    public static string PadRight(string value, int width, string padding)
    {
        if (padding.Length != 1) throw new VeyraError("Padding must be exactly one character.");
        return value.PadRight(width, padding[0]);
    }

    public static bool IsDigit(char value) => char.IsDigit(value);
    public static bool IsLetter(char value) => char.IsLetter(value);
    public static bool IsWhitespace(char value) => char.IsWhiteSpace(value);

    /// <summary>
    /// Replaces <c>{0}</c>, <c>{1}</c>, ... (or <c>{}</c>) with formatted values. When <paramref name="value"/>
    /// is a list, each item is one argument; otherwise it is the single argument. Use <c>{{</c> and <c>}}</c>
    /// for literal braces. Missing arguments throw a clear <see cref="VeyraError"/>.
    /// </summary>
    public static string Format(string template, object? value)
    {
        var args = new List<object?>();
        if (value is string or null) args.Add(value);
        else if (value is IVeyraDictionary or IDictionary)
        {
            args.Add(value);
        }
        else if (value is IEnumerable enumerable)
        {
            foreach (var item in enumerable) args.Add(item);
        }
        else args.Add(value);

        var result = new StringBuilder();
        var nextAutomatic = 0;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    result.Append('{');
                    i++;
                    continue;
                }
                var close = template.IndexOf('}', i + 1);
                if (close < 0) throw new VeyraError($"Invalid format string: unclosed '{{' at position {i}.");
                var token = template[(i + 1)..close].Trim();
                int index;
                if (token.Length == 0) index = nextAutomatic++;
                else if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                    throw new VeyraError($"Invalid format placeholder '{{{token}}}' at position {i}.");
                if (index < 0 || index >= args.Count)
                    throw new VeyraError($"Format placeholder '{{{token}}}' needs argument {index}, but {args.Count} argument(s) were given.");
                result.Append(VeyraRuntime.FormatValue(args[index]));
                i = close;
                continue;
            }
            if (c == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}')
                {
                    result.Append('}');
                    i++;
                    continue;
                }
                throw new VeyraError($"Invalid format string: unmatched '}}' at position {i}.");
            }
            result.Append(c);
        }
        return result.ToString();
    }

    public static int ParseInt(string value)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)) return result;
        throw new VeyraError($"Cannot parse int from '{value}'.");
    }

    public static long ParseLong(string value)
    {
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)) return result;
        throw new VeyraError($"Cannot parse long from '{value}'.");
    }

    public static double ParseFloat(string value)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result)) return result;
        throw new VeyraError($"Cannot parse double from '{value}'.");
    }

    public static object? TryParseInt(string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;

    public static object? TryParseFloat(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : null;
}

/// <summary>List, dictionary, set, stack and queue helpers for the <c>std.collections</c> module.</summary>
public static class Collections
{
    public static VeyraList<int> Range(int start, int count)
    {
        if (count < 0) throw new VeyraError($"Range count must not be negative, but was {count}.");
        var result = new VeyraList<int>();
        for (var i = 0; i < count; i++) result.add(start + i);
        return result;
    }

    public static VeyraList<int> Sort(VeyraList<int> values)
    {
        var sorted = values.ToList();
        sorted.Sort();
        return new VeyraList<int>(sorted);
    }

    public static VeyraList<double> Sort(VeyraList<double> values)
    {
        var sorted = values.ToList();
        sorted.Sort();
        return new VeyraList<double>(sorted);
    }

    public static VeyraList<string> Sort(VeyraList<string> values)
    {
        var sorted = values.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return new VeyraList<string>(sorted);
    }

    public static VeyraList<int> Reverse(VeyraList<int> values)
    {
        var reversed = values.ToList();
        reversed.Reverse();
        return new VeyraList<int>(reversed);
    }

    public static VeyraList<string> Reverse(VeyraList<string> values)
    {
        var reversed = values.ToList();
        reversed.Reverse();
        return new VeyraList<string>(reversed);
    }

    public static VeyraList<int> Distinct(VeyraList<int> values) =>
        new(values.Distinct());

    public static VeyraList<string> Distinct(VeyraList<string> values) =>
        new(values.Distinct(StringComparer.Ordinal));

    public static VeyraList<int> Concat(VeyraList<int> first, VeyraList<int> second) =>
        new(first.Concat(second));

    public static VeyraList<string> Concat(VeyraList<string> first, VeyraList<string> second) =>
        new(first.Concat(second));

    public static VeyraSet<int> Union(VeyraSet<int> first, VeyraSet<int> second)
    {
        var result = new VeyraSet<int>();
        foreach (var item in first) result.add(item);
        foreach (var item in second) result.add(item);
        return result;
    }

    public static VeyraSet<string> Union(VeyraSet<string> first, VeyraSet<string> second)
    {
        var result = new VeyraSet<string>();
        foreach (var item in first) result.add(item);
        foreach (var item in second) result.add(item);
        return result;
    }

    public static VeyraSet<int> Intersect(VeyraSet<int> first, VeyraSet<int> second)
    {
        var result = new VeyraSet<int>();
        foreach (var item in first)
            if (second.contains(item)) result.add(item);
        return result;
    }

    public static VeyraSet<string> Intersect(VeyraSet<string> first, VeyraSet<string> second)
    {
        var result = new VeyraSet<string>();
        foreach (var item in first)
            if (second.contains(item)) result.add(item);
        return result;
    }

    public static VeyraSet<int> Except(VeyraSet<int> first, VeyraSet<int> second)
    {
        var result = new VeyraSet<int>();
        foreach (var item in first)
            if (!second.contains(item)) result.add(item);
        return result;
    }

    public static VeyraSet<string> Except(VeyraSet<string> first, VeyraSet<string> second)
    {
        var result = new VeyraSet<string>();
        foreach (var item in first)
            if (!second.contains(item)) result.add(item);
        return result;
    }

    public static VeyraList<string> Keys(object? dictionary)
    {
        var dict = RequireDictionary(dictionary, "keys");
        return new VeyraList<string>(dict.KeyNames);
    }

    public static object? Values(object? dictionary)
    {
        var dict = RequireDictionary(dictionary, "values");
        var result = new VeyraDynamicList();
        foreach (var key in dict.KeyNames) result.add(dict.GetObject(key));
        return result;
    }

    public static bool HasKey(object? dictionary, string key) =>
        RequireDictionary(dictionary, "hasKey").ContainsObject(key);

    public static object? GetOrDefault(object? dictionary, string key, object? fallback)
    {
        var dict = RequireDictionary(dictionary, "getOrDefault");
        return dict.ContainsObject(key) ? dict.GetObject(key) : fallback;
    }

    public static int Count(object? value)
    {
        if (value is null) throw new VeyraError("Cannot count null.");
        if (value is IVeyraDictionary dictionary) return dictionary.Count;
        if (value is string text) return text.Length;
        if (value is ICollection collection) return collection.Count;
        if (value is IEnumerable enumerable)
        {
            var count = 0;
            foreach (var _ in enumerable) count++;
            return count;
        }
        throw new VeyraError($"Type '{value.GetType().Name}' has no count.");
    }

    public static object? Stack() => new Stack<object?>();
    public static void StackPush(object? stack, object? value) => RequireStack(stack, "stackPush").Push(value);

    public static object? StackPop(object? stack)
    {
        var typed = RequireStack(stack, "stackPop");
        if (typed.Count == 0) throw new VeyraError("Cannot pop from an empty stack.");
        return typed.Pop();
    }

    public static object? StackPeek(object? stack)
    {
        var typed = RequireStack(stack, "stackPeek");
        if (typed.Count == 0) throw new VeyraError("Cannot peek at an empty stack.");
        return typed.Peek();
    }

    public static int StackCount(object? stack) => RequireStack(stack, "stackCount").Count;
    public static bool StackIsEmpty(object? stack) => RequireStack(stack, "stackIsEmpty").Count == 0;

    public static object? Queue() => new Queue<object?>();
    public static void QueueEnqueue(object? queue, object? value) => RequireQueue(queue, "queueEnqueue").Enqueue(value);

    public static object? QueueDequeue(object? queue)
    {
        var typed = RequireQueue(queue, "queueDequeue");
        if (typed.Count == 0) throw new VeyraError("Cannot dequeue from an empty queue.");
        return typed.Dequeue();
    }

    public static object? QueuePeek(object? queue)
    {
        var typed = RequireQueue(queue, "queuePeek");
        if (typed.Count == 0) throw new VeyraError("Cannot peek at an empty queue.");
        return typed.Peek();
    }

    public static int QueueCount(object? queue) => RequireQueue(queue, "queueCount").Count;
    public static bool QueueIsEmpty(object? queue) => RequireQueue(queue, "queueIsEmpty").Count == 0;

    private static IVeyraDictionary RequireDictionary(object? value, string function)
    {
        if (value is IVeyraDictionary dictionary) return dictionary;
        if (value is null) throw new VeyraError($"'{function}' requires a dictionary, but received null.");
        throw new VeyraError($"'{function}' requires a Veyra dictionary, not '{value.GetType().Name}'.");
    }

    private static Stack<object?> RequireStack(object? value, string function) =>
        value as Stack<object?> ?? throw new VeyraError($"'{function}' requires a stack created with std.collections.stack().");

    private static Queue<object?> RequireQueue(object? value, string function) =>
        value as Queue<object?> ?? throw new VeyraError($"'{function}' requires a queue created with std.collections.queue().");
}

/// <summary>Mathematical functions, interpolation and random helpers for the <c>std.math</c> module.</summary>
public static class Math
{
    public static double Pi => global::System.Math.PI;
    public static double E => global::System.Math.E;
    public static double Tau => global::System.Math.Tau;
    public static double Infinity => double.PositiveInfinity;
    public static double NaN => double.NaN;

    private static readonly object RandomLock = new();
    private static Random _random = new();

    public static double Sqrt(double value) => global::System.Math.Sqrt(value);
    public static double Pow(double value, double power) => global::System.Math.Pow(value, power);
    public static int Abs(int value) => global::System.Math.Abs(value);
    public static long Abs(long value) => global::System.Math.Abs(value);
    public static double Abs(double value) => global::System.Math.Abs(value);
    public static double Floor(double value) => global::System.Math.Floor(value);
    public static double Ceil(double value) => global::System.Math.Ceiling(value);
    public static double Round(double value) => global::System.Math.Round(value, MidpointRounding.ToEven);
    public static double Round(double value, int digits) => global::System.Math.Round(value, digits, MidpointRounding.ToEven);
    public static double Trunc(double value) => global::System.Math.Truncate(value);
    public static int Sign(int value) => global::System.Math.Sign(value);
    public static int Sign(double value) => global::System.Math.Sign(value);
    public static int Min(int first, int second) => global::System.Math.Min(first, second);
    public static long Min(long first, long second) => global::System.Math.Min(first, second);
    public static double Min(double first, double second) => global::System.Math.Min(first, second);
    public static int Max(int first, int second) => global::System.Math.Max(first, second);
    public static long Max(long first, long second) => global::System.Math.Max(first, second);
    public static double Max(double first, double second) => global::System.Math.Max(first, second);
    public static int Clamp(int value, int minimum, int maximum)
    {
        if (minimum > maximum) throw new VeyraError($"Clamp minimum {minimum} is greater than maximum {maximum}.");
        return global::System.Math.Clamp(value, minimum, maximum);
    }

    public static double Clamp(double value, double minimum, double maximum)
    {
        if (minimum > maximum) throw new VeyraError($"Clamp minimum {minimum} is greater than maximum {maximum}.");
        return global::System.Math.Clamp(value, minimum, maximum);
    }

    public static double Lerp(double start, double end, double amount) => start + (end - start) * amount;
    public static double InverseLerp(double start, double end, double value)
    {
        if (start == end) throw new VeyraError("InverseLerp requires different start and end values.");
        return (value - start) / (end - start);
    }

    public static double MapRange(double value, double inputStart, double inputEnd, double outputStart, double outputEnd) =>
        outputStart + (value - inputStart) * (outputEnd - outputStart) / (inputEnd - inputStart);

    public static double Degrees(double radians) => radians * (180.0 / global::System.Math.PI);
    public static double Radians(double degrees) => degrees * (global::System.Math.PI / 180.0);

    public static double Sin(double value) => global::System.Math.Sin(value);
    public static double Cos(double value) => global::System.Math.Cos(value);
    public static double Tan(double value) => global::System.Math.Tan(value);
    public static double Asin(double value) => global::System.Math.Asin(value);
    public static double Acos(double value) => global::System.Math.Acos(value);
    public static double Atan(double value) => global::System.Math.Atan(value);
    public static double Atan2(double y, double x) => global::System.Math.Atan2(y, x);
    public static double Log(double value) => global::System.Math.Log(value);
    public static double Log(double value, double newBase) => global::System.Math.Log(value, newBase);
    public static double Log10(double value) => global::System.Math.Log10(value);
    public static double Log2(double value) => global::System.Math.Log2(value);
    public static double Exp(double value) => global::System.Math.Exp(value);

    public static double Random()
    {
        lock (RandomLock) return _random.NextDouble();
    }

    public static int RandomInt(int minimumInclusive, int maximumExclusive)
    {
        if (minimumInclusive >= maximumExclusive)
            throw new VeyraError($"RandomInt requires minimum ({minimumInclusive}) to be less than maximum ({maximumExclusive}).");
        lock (RandomLock) return _random.Next(minimumInclusive, maximumExclusive);
    }

    public static double RandomRange(double minimum, double maximum)
    {
        if (minimum > maximum) throw new VeyraError($"RandomRange requires minimum ({minimum}) to be less than or equal to maximum ({maximum}).");
        lock (RandomLock) return minimum + _random.NextDouble() * (maximum - minimum);
    }

    public static void Seed(int seed)
    {
        lock (RandomLock) _random = new Random(seed);
    }
}

/// <summary>Date, timestamp and stopwatch helpers for the <c>std.time</c> module.</summary>
public static class Time
{
    public static long NowMillis() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public static string NowUtc() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    public static string NowLocal() => DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture);

    public static string FormatMillis(long milliseconds, string format)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToUniversalTime().ToString(format, CultureInfo.InvariantCulture);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new VeyraError($"Timestamp {milliseconds} is out of range: {ex.Message}");
        }
        catch (FormatException ex)
        {
            throw new VeyraError($"Invalid time format '{format}': {ex.Message}");
        }
    }

    public static long ParseMillis(string text)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.ToUnixTimeMilliseconds();
        throw new VeyraError($"Cannot parse timestamp '{text}'. Use an ISO 8601 value such as '2026-01-31T12:00:00Z'.");
    }

    public static long ParseMillis(string text, string format)
    {
        if (DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.ToUnixTimeMilliseconds();
        throw new VeyraError($"Cannot parse timestamp '{text}' with format '{format}'.");
    }

    public static void Sleep(int milliseconds)
    {
        if (milliseconds < 0) throw new VeyraError($"Sleep duration must not be negative, but was {milliseconds}.");
        Thread.Sleep(milliseconds);
    }

    public static long Ticks() => System.Diagnostics.Stopwatch.GetTimestamp();

    public static double ElapsedMillis(long startTicks) =>
        (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public static double ElapsedSeconds(long startTicks) => ElapsedMillis(startTicks) / 1000.0;

    public static long MonotonicMillis() =>
        (long)(System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
}

/// <summary>JSON parsing, serialization and value helpers for the <c>std.json</c> module.</summary>
public static class Json
{
    public static object? Parse(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return FromElement(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new VeyraError($"Invalid JSON: {ex.Message}");
        }
    }

    public static string Stringify(object? value) => Write(value, indented: false);
    public static string StringifyPretty(object? value) => Write(value, indented: true);

    public static object? Get(object? value, string key)
    {
        var dictionary = RequireObject(value, "get");
        if (!dictionary.ContainsObject(key))
            throw new VeyraError($"JSON object has no key '{key}'.");
        return dictionary.GetObject(key);
    }

    public static string GetString(object? value, string key)
    {
        var item = Get(value, key);
        if (item is string text) return text;
        throw new VeyraError($"JSON key '{key}' is not a string.");
    }

    public static int GetInt(object? value, string key)
    {
        var item = Get(value, key);
        if (item is null) throw new VeyraError($"JSON key '{key}' is null, not an integer.");
        try
        {
            if (item is long l) return checked((int)l);
            return Convert.ToInt32(item, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            throw new VeyraError($"JSON key '{key}' is not an int: {ex.Message}");
        }
    }

    public static long GetLong(object? value, string key)
    {
        var item = Get(value, key);
        if (item is null) throw new VeyraError($"JSON key '{key}' is null, not a long.");
        try
        {
            return Convert.ToInt64(item, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            throw new VeyraError($"JSON key '{key}' is not a long: {ex.Message}");
        }
    }

    public static double GetDouble(object? value, string key)
    {
        var item = Get(value, key);
        if (item is null) throw new VeyraError($"JSON key '{key}' is null, not a number.");
        try
        {
            return Convert.ToDouble(item, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            throw new VeyraError($"JSON key '{key}' is not a number: {ex.Message}");
        }
    }

    public static bool GetBool(object? value, string key)
    {
        var item = Get(value, key);
        if (item is bool flag) return flag;
        throw new VeyraError($"JSON key '{key}' is not a bool.");
    }

    public static bool HasKey(object? value, string key) => RequireObject(value, "hasKey").ContainsObject(key);

    private static object? FromElement(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.String:
                return element.GetString() ?? "";
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var integer)) return integer;
                if (element.TryGetDouble(out var number)) return number;
                return element.GetRawText();
            case JsonValueKind.Array:
            {
                var list = new VeyraDynamicList();
                foreach (var item in element.EnumerateArray()) list.add(FromElement(item));
                return list;
            }
            case JsonValueKind.Object:
            {
                var dictionary = new VeyraDict<object?>();
                foreach (var property in element.EnumerateObject())
                    dictionary.set(property.Name, FromElement(property.Value));
                return dictionary;
            }
            default:
                throw new VeyraError($"Unsupported JSON value kind '{element.ValueKind}'.");
        }
    }

    private static IVeyraDictionary RequireObject(object? value, string function)
    {
        if (value is IVeyraDictionary dictionary) return dictionary;
        if (value is null) throw new VeyraError($"'{function}' requires a JSON object, but received null.");
        throw new VeyraError($"'{function}' requires a JSON object, not '{value.GetType().Name}'.");
    }

    private static string Write(object? value, bool indented)
    {
        var options = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        try
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, options))
            {
                WriteValue(writer, value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (VeyraError)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            throw new VeyraError($"Cannot serialize value to JSON: {ex.Message}");
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value, HashSet<object> seen, int depth)
    {
        if (depth > 128) throw new VeyraError("Cannot serialize JSON deeper than 128 levels.");
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case bool flag:
                writer.WriteBooleanValue(flag);
                return;
            case string text:
                writer.WriteStringValue(text);
                return;
            case char character:
                writer.WriteStringValue(character.ToString());
                return;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                return;
            case float or double or decimal:
                writer.WriteNumberValue(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                return;
        }

        if (!TryEnter(value, seen)) throw new VeyraError("Cannot serialize a cyclic value to JSON.");
        try
        {
            if (value is IVeyraDictionary dictionary)
            {
                writer.WriteStartObject();
                foreach (var key in dictionary.KeyNames)
                {
                    writer.WritePropertyName(key);
                    WriteValue(writer, dictionary.GetObject(key), seen, depth + 1);
                }
                writer.WriteEndObject();
                return;
            }
            if (value is IEnumerable enumerable)
            {
                var type = value.GetType();
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(VeyraDict<>))
                {
                    writer.WriteStartObject();
                    foreach (var item in enumerable)
                    {
                        var itemType = item!.GetType();
                        var key = itemType.GetProperty("Key")!.GetValue(item);
                        var itemValue = itemType.GetProperty("Value")!.GetValue(item);
                        writer.WritePropertyName(Convert.ToString(key, CultureInfo.InvariantCulture) ?? "");
                        WriteValue(writer, itemValue, seen, depth + 1);
                    }
                    writer.WriteEndObject();
                    return;
                }
                writer.WriteStartArray();
                foreach (var item in enumerable) WriteValue(writer, item, seen, depth + 1);
                writer.WriteEndArray();
                return;
            }
            throw new VeyraError($"Cannot serialize value of type '{value.GetType().Name}' to JSON.");
        }
        finally
        {
            if (!value.GetType().IsValueType) seen.Remove(value);
        }
    }

    private static bool TryEnter(object value, HashSet<object> seen)
    {
        if (value.GetType().IsValueType) return true;
        return seen.Add(value);
    }
}

/// <summary>Environment, current directory and command-line helpers for the <c>std.env</c> module.</summary>
public static class Env
{
    public static string Get(string name) => Environment.GetEnvironmentVariable(name) ?? "";
    public static string GetVariable(string name) => Get(name);
    public static bool Has(string name) => Environment.GetEnvironmentVariable(name) is not null;
    public static bool HasVariable(string name) => Has(name);
    public static object? TryGet(string name) => Environment.GetEnvironmentVariable(name);
    public static object? TryGetVariable(string name) => TryGet(name);

    public static void Set(string name, string value) => Environment.SetEnvironmentVariable(name, value);
    public static void SetVariable(string name, string value) => Set(name, value);

    public static void Unset(string name) => Environment.SetEnvironmentVariable(name, null);
    public static void UnsetVariable(string name) => Unset(name);

    public static string CurrentDirectory() => Directory.GetCurrentDirectory();
    public static void SetCurrentDirectory(string path)
    {
        if (!Directory.Exists(path)) throw new VeyraError($"Directory '{path}' was not found.");
        Directory.SetCurrentDirectory(path);
    }

    public static VeyraList<string> Arguments() => new(Environment.GetCommandLineArgs().Skip(1));

    public static string MachineName() => Environment.MachineName;
    public static string UserName() => Environment.UserName;
    public static string OsVersion() => Environment.OSVersion.VersionString;
    public static string NewLine() => Environment.NewLine;
    public static int ProcessorCount() => Environment.ProcessorCount;
    public static int ProcessId() => Environment.ProcessId;

    public static string Platform()
    {
        if (OperatingSystem.IsWindows()) return "windows";
        if (OperatingSystem.IsMacOS()) return "macos";
        if (OperatingSystem.IsLinux()) return "linux";
        return "unknown";
    }
}
