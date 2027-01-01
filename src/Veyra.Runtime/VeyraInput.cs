using System.Globalization;

namespace Veyra.Runtime;

/// <summary>
/// Shared implementation of <c>std.io.input</c>. Desktop generated code calls <see cref="Read{T}"/>;
/// the browser Playground feeds collected input lines through <see cref="ParseLine"/> so both
/// environments share identical conversion and validation rules.
/// </summary>
public static class VeyraInput
{
    public static T Read<T>(string message)
    {
        Console.Write(message ?? "");
        Console.Out.Flush();
        var line = Console.ReadLine();
        if (line is null)
            throw new VeyraError("Input ended before a value was read (EOF).");
        try
        {
            return (T)ParseForType(line, typeof(T));
        }
        catch (VeyraError)
        {
            throw;
        }
        catch (OverflowException)
        {
            throw new VeyraError($"Input value '{line}' is out of range for '{FriendlyName(typeof(T))}'.");
        }
    }

    /// <summary>Reads one line in the Playground and parses it into the runtime object for <paramref name="typeName"/>.</summary>
    public static object ParseLine(string line, string typeName)
    {
        try
        {
            return ParseForType(line, typeName);
        }
        catch (VeyraError)
        {
            throw;
        }
        catch (OverflowException)
        {
            throw new VeyraError($"Input value '{line}' is out of range for '{typeName}'.");
        }
        catch (FormatException)
        {
            throw new VeyraError($"Invalid {typeName} value '{line}'. Enter a valid {typeName} value.");
        }
    }

    public static bool IsSupportedType(string typeName) => typeName is
        "string" or "bool" or "char" or "int" or "uint" or "byte" or "sbyte" or "short" or "ushort" or "long" or "ulong"
        or "float" or "double" or "decimal" or "number";

    private static string FriendlyName(Type type) => type == typeof(int) ? "int"
        : type == typeof(uint) ? "uint"
        : type == typeof(byte) ? "byte"
        : type == typeof(sbyte) ? "sbyte"
        : type == typeof(short) ? "short"
        : type == typeof(ushort) ? "ushort"
        : type == typeof(long) ? "long"
        : type == typeof(ulong) ? "ulong"
        : type == typeof(float) ? "float"
        : type == typeof(double) ? "double"
        : type == typeof(decimal) ? "decimal"
        : type == typeof(bool) ? "bool"
        : type == typeof(char) ? "char"
        : type == typeof(string) ? "string"
        : type == typeof(VeyraNumber) ? "number"
        : type.Name.ToLowerInvariant();

    private static object ParseForType(string line, Type type)
    {
        if (type == typeof(string)) return line;
        if (type == typeof(bool)) return ParseBool(line);
        if (type == typeof(char)) return ParseChar(line);
        if (type == typeof(VeyraNumber)) return ParseNumber(line);
        if (type == typeof(int)) return ParseInteger(line, "int", int.MinValue, int.MaxValue);
        if (type == typeof(uint)) return (uint)ParseUnsigned(line, "uint", uint.MaxValue);
        if (type == typeof(byte)) return (byte)ParseUnsigned(line, "byte", byte.MaxValue);
        if (type == typeof(sbyte)) return (sbyte)ParseInteger(line, "sbyte", sbyte.MinValue, sbyte.MaxValue);
        if (type == typeof(short)) return (short)ParseInteger(line, "short", short.MinValue, short.MaxValue);
        if (type == typeof(ushort)) return (ushort)ParseUnsigned(line, "ushort", ushort.MaxValue);
        if (type == typeof(long)) return ParseInteger(line, "long", long.MinValue, long.MaxValue);
        if (type == typeof(ulong)) return ParseUnsigned(line, "ulong", ulong.MaxValue);
        if (type == typeof(float)) return (float)ParseDouble(line, "float");
        if (type == typeof(decimal)) return ParseDecimal(line, "decimal");
        if (type == typeof(double)) return ParseDouble(line, "double");
        throw new VeyraError($"input does not support type '{FriendlyName(type)}'. Supported types: int, uint, byte, sbyte, short, ushort, long, ulong, float, double, decimal, number, bool, string, char.");
    }

    private static object ParseForType(string line, string typeName)
    {
        return typeName switch
        {
            "string" => line,
            "bool" => ParseBool(line),
            "char" => ParseChar(line),
            "number" => ParseNumber(line),
            "int" => ParseInteger(line, "int", int.MinValue, int.MaxValue),
            "uint" => (uint)ParseUnsigned(line, "uint", uint.MaxValue),
            "byte" => (byte)ParseUnsigned(line, "byte", byte.MaxValue),
            "sbyte" => (sbyte)ParseInteger(line, "sbyte", sbyte.MinValue, sbyte.MaxValue),
            "short" => (short)ParseInteger(line, "short", short.MinValue, short.MaxValue),
            "ushort" => (ushort)ParseUnsigned(line, "ushort", ushort.MaxValue),
            "long" => ParseInteger(line, "long", long.MinValue, long.MaxValue),
            "ulong" => ParseUnsigned(line, "ulong", ulong.MaxValue),
            "float" => (float)ParseDouble(line, "float"),
            "decimal" => ParseDecimal(line, "decimal"),
            "double" => ParseDouble(line, "double"),
            _ => throw new VeyraError($"input does not support type '{typeName}'. Supported types: int, uint, byte, sbyte, short, ushort, long, ulong, float, double, decimal, number, bool, string, char."),
        };
    }

    public static bool ParseBool(string line)
    {
        var text = line.Trim();
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        throw new VeyraError($"Invalid bool value '{line}'. Enter 'true' or 'false'.");
    }

    public static char ParseChar(string line)
    {
        if (line.Length != 1)
            throw new VeyraError($"Invalid char value '{line}'. Enter exactly one character.");
        return line[0];
    }

    public static long ParseInteger(string line, string typeName, long min, long max)
    {
        var text = line.Trim();
        if (text.Length == 0) throw new VeyraError($"Invalid {typeName} value: input was empty.");
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            throw new VeyraError($"Invalid {typeName} value '{line}'. Enter a whole number in the range {min} to {max}.");
        return value;
    }

    public static ulong ParseUnsigned(string line, string typeName, ulong max)
    {
        var text = line.Trim();
        if (text.Length == 0) throw new VeyraError($"Invalid {typeName} value: input was empty.");
        if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > max)
            throw new VeyraError($"Invalid {typeName} value '{line}'. Enter a whole number in the range 0 to {max}.");
        return value;
    }

    public static double ParseDouble(string line, string typeName)
    {
        var text = line.Trim();
        if (text.Length == 0) throw new VeyraError($"Invalid {typeName} value: input was empty.");
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || double.IsNaN(value) || double.IsInfinity(value))
            throw new VeyraError($"Invalid {typeName} value '{line}'. Enter a valid number.");
        return value;
    }

    public static decimal ParseDecimal(string line, string typeName)
    {
        var text = line.Trim();
        if (text.Length == 0) throw new VeyraError($"Invalid {typeName} value: input was empty.");
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            throw new VeyraError($"Invalid {typeName} value '{line}'. Enter a valid decimal number.");
        return value;
    }

    public static VeyraNumber ParseNumber(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) throw new VeyraError("Invalid number value: input was empty.");
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            return VeyraNumber.FromInt64(integer);
        if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var unsigned))
            return VeyraNumber.FromUInt64(unsigned);
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec))
            return VeyraNumber.FromDecimal(dec);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var dbl) && !double.IsNaN(dbl) && !double.IsInfinity(dbl))
            return VeyraNumber.FromDouble(dbl);
        throw new VeyraError($"Invalid number value '{line}'. Enter a valid number.");
    }
}
