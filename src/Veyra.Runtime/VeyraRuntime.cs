using System.Collections;
using System.Globalization;
using System.Text;

namespace Veyra.Runtime;

/// <summary>Runtime support functions used by generated Veyra programs.</summary>
public static class VeyraRuntime
{
    // -----------------------------------------------------------------------
    // Printing and formatting
    // -----------------------------------------------------------------------

    public static void Print(params object?[] values)
    {
        var parts = new string[values.Length];
        for (var i = 0; i < values.Length; i++)
            parts[i] = FormatValue(values[i]);
        Console.WriteLine(string.Join(" ", parts));
    }

    /// <summary>Formats a value the way Veyra <c>print</c> and string interpolation show it.</summary>
    public static string FormatValue(object? value) => FormatCore(value, nested: false);

    private static string FormatCore(object? value, bool nested)
    {
        switch (value)
        {
            case null:
                return "null";
            case bool b:
                return b ? "true" : "false";
            case string s:
                return nested ? Quote(s) : s;
            case char c:
                return nested ? $"'{c}'" : c.ToString();
            case float f:
                return f.ToString("R", CultureInfo.InvariantCulture);
            case double d:
                return d.ToString("R", CultureInfo.InvariantCulture);
            case decimal m:
                return m.ToString(CultureInfo.InvariantCulture);
            case Enum e:
                return e.ToString();
        }

        if (value is IEnumerable enumerable)
        {
            var type = value.GetType();
            if (type.IsGenericType)
            {
                var definition = type.GetGenericTypeDefinition();
                if (definition == typeof(VeyraList<>) || definition == typeof(VeyraSet<>) || definition == typeof(VeyraDict<>))
                {
                    if (definition == typeof(VeyraDict<>))
                        return FormatDict(enumerable, type);
                    return FormatSequence(enumerable, definition == typeof(VeyraSet<>));
                }
            }
            if (value is VeyraDynamicList)
                return FormatSequence(enumerable, isSet: false);
        }

        return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
    }

    private static string FormatSequence(IEnumerable items, bool isSet)
    {
        var sb = new StringBuilder();
        sb.Append(isSet ? '{' : '[');
        var first = true;
        foreach (var item in items)
        {
            if (!first) sb.Append(", ");
            first = false;
            sb.Append(FormatCore(item, nested: true));
        }
        sb.Append(isSet ? '}' : ']');
        return sb.ToString();
    }

    private static string FormatDict(IEnumerable items, Type type)
    {
        var sb = new StringBuilder();
        sb.Append('{');
        var first = true;
        foreach (var item in items)
        {
            if (!first) sb.Append(", ");
            first = false;
            var itemType = item!.GetType();
            var key = itemType.GetProperty("Key")!.GetValue(item);
            var value = itemType.GetProperty("Value")!.GetValue(item);
            sb.Append(Convert.ToString(key, CultureInfo.InvariantCulture));
            sb.Append(": ");
            sb.Append(FormatCore(value, nested: true));
        }
        sb.Append('}');
        return sb.ToString();
    }

    private static string Quote(string s)
    {
        var sb = new StringBuilder();
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    // -----------------------------------------------------------------------
    // Dynamic typing helpers
    // -----------------------------------------------------------------------

    public static bool ToBool(object? value) => value switch
    {
        null => false,
        bool b => b,
        sbyte or byte or short or ushort or int or uint or long or ulong => ToDouble(value) != 0,
        float f => f != 0,
        double d => d != 0,
        decimal m => m != 0,
        string s => s.Length > 0,
        _ => true,
    };

    private static bool IsFloating(object value) => value is float or double or decimal;

    private static bool IsIntegral(object value) => value is sbyte or byte or short or ushort or int or uint or long or ulong;

    private static double ToDouble(object value) => Convert.ToDouble(value, CultureInfo.InvariantCulture);

    private static long ToInt64(object value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    private static VeyraError DynamicError(string message) => new(message);

    public static object? Add(object? left, object? right)
    {
        if (left is string || right is string)
            return FormatValue(left) + FormatValue(right);
        if (left is null || right is null)
            throw DynamicError("Cannot apply '+' to null.");
        if (IsFloating(left) || IsFloating(right))
        {
            RequireNumeric(left, right, "+");
            return ToDouble(left) + ToDouble(right);
        }
        RequireIntegral(left, right, "+");
        return ToInt64(left) + ToInt64(right);
    }

    public static object? Subtract(object? left, object? right)
    {
        RequireNonNull(left, right, "-");
        if (IsFloating(left) || IsFloating(right))
        {
            RequireNumeric(left, right, "-");
            return ToDouble(left) - ToDouble(right);
        }
        RequireIntegral(left, right, "-");
        return ToInt64(left) - ToInt64(right);
    }

    public static object? Multiply(object? left, object? right)
    {
        RequireNonNull(left, right, "*");
        if (IsFloating(left) || IsFloating(right))
        {
            RequireNumeric(left, right, "*");
            return ToDouble(left) * ToDouble(right);
        }
        RequireIntegral(left, right, "*");
        return ToInt64(left) * ToInt64(right);
    }

    public static object? Divide(object? left, object? right)
    {
        RequireNonNull(left, right, "/");
        if (IsFloating(left) || IsFloating(right))
        {
            RequireNumeric(left, right, "/");
            return ToDouble(left) / ToDouble(right);
        }
        RequireIntegral(left, right, "/");
        var divisor = ToInt64(right);
        if (divisor == 0) throw DynamicError("Division by zero.");
        return ToInt64(left) / divisor;
    }

    public static object? Modulo(object? left, object? right)
    {
        RequireNonNull(left, right, "%");
        if (IsFloating(left) || IsFloating(right))
        {
            RequireNumeric(left, right, "%");
            return ToDouble(left) % ToDouble(right);
        }
        RequireIntegral(left, right, "%");
        var divisor = ToInt64(right);
        if (divisor == 0) throw DynamicError("Division by zero.");
        return ToInt64(left) % divisor;
    }

    public static object? Negate(object? value)
    {
        if (value is null) throw DynamicError("Cannot negate null.");
        if (IsFloating(value)) return -ToDouble(value);
        if (IsIntegral(value)) return -ToInt64(value);
        throw DynamicError($"Cannot negate a value of type '{value.GetType().Name}'.");
    }

    public static bool Equal(object? left, object? right)
    {
        if (left is null || right is null) return left is null && right is null;
        if (IsNumericValue(left) && IsNumericValue(right))
        {
            if (IsFloating(left) || IsFloating(right)) return ToDouble(left) == ToDouble(right);
            return ToInt64(left) == ToInt64(right);
        }
        if (left is bool lb && right is bool rb) return lb == rb;
        if (left is string ls && right is string rs) return ls == rs;
        return left.Equals(right);
    }

    public static int Compare(object? left, object? right)
    {
        if (left is null || right is null) throw DynamicError("Cannot compare null.");
        if (IsNumericValue(left) && IsNumericValue(right))
        {
            if (IsFloating(left) || IsFloating(right)) return ToDouble(left).CompareTo(ToDouble(right));
            return ToInt64(left).CompareTo(ToInt64(right));
        }
        if (left is string ls && right is string rs) return string.CompareOrdinal(ls, rs);
        if (left is bool lb && right is bool rb) return lb.CompareTo(rb);
        if (left is char lc && right is char rc) return lc.CompareTo(rc);
        throw DynamicError($"Cannot compare values of type '{left.GetType().Name}' and '{right.GetType().Name}'.");
    }

    private static bool IsNumericValue(object value) => IsIntegral(value) || IsFloating(value);

    private static void RequireNonNull(object? left, object? right, string op)
    {
        if (left is null || right is null) throw DynamicError($"Cannot apply '{op}' to null.");
    }

    private static void RequireNumeric(object left, object right, string op)
    {
        if (!IsNumericValue(left) || !IsNumericValue(right))
            throw DynamicError($"Operator '{op}' requires numeric values.");
    }

    private static void RequireIntegral(object left, object right, string op)
    {
        if (!IsIntegral(left) || !IsIntegral(right))
            throw DynamicError($"Operator '{op}' requires integer values, or a floating-point operand.");
    }

    // -----------------------------------------------------------------------
    // Dynamic collection helpers
    // -----------------------------------------------------------------------

    private static IEnumerable? AsEnumerable(object? value) => value as IEnumerable;

    public static int GetLength(object? value)
    {
        return value switch
        {
            null => throw new VeyraError("Cannot get 'length' of null."),
            string s => s.Length,
            Array a => a.Length,
            VeyraDynamicList l => l.length,
            ICollection c => c.Count,
            _ => throw new VeyraError($"Type '{value.GetType().Name}' has no 'length'."),
        };
    }

    public static object? GetIndex(object? target, object? index)
    {
        switch (target)
        {
            case null:
                throw new VeyraError("Cannot index null.");
            case string s:
                return s[ToIndex(index)];
            case Array a:
                return a.GetValue(ToIndex(index));
            case VeyraDynamicList l:
                return l[ToIndex(index)];
            case IList list:
                return list[ToIndex(index)];
            default:
                throw new VeyraError($"Cannot index a value of type '{target.GetType().Name}'.");
        }
    }

    public static void SetIndex(object? target, object? index, object? value)
    {
        var i = ToIndex(index);
        switch (target)
        {
            case null:
                throw new VeyraError("Cannot index null.");
            case Array a:
                a.SetValue(value, i);
                return;
            case VeyraDynamicList l:
                l[i] = value;
                return;
            case IList list:
                list[i] = value;
                return;
            default:
                throw new VeyraError($"Cannot assign to an index of type '{target.GetType().Name}'.");
        }
    }

    private static int ToIndex(object? index)
    {
        if (index is null) throw new VeyraError("Index must not be null.");
        return Convert.ToInt32(index, CultureInfo.InvariantCulture);
    }

    public static void ListAdd(object? target, object? value) => RequireDynamicList(target, "add").add(value);
    public static void ListInsert(object? target, object? index, object? value) => RequireDynamicList(target, "insert").insert(ToIndex(index), value);
    public static bool ListRemove(object? target, object? value) => RequireDynamicList(target, "remove").remove(value);
    public static void ListRemoveAt(object? target, object? index) => RequireDynamicList(target, "removeAt").removeAt(ToIndex(index));
    public static bool ListContains(object? target, object? value) => RequireDynamicList(target, "contains").contains(value);
    public static int ListIndexOf(object? target, object? value) => RequireDynamicList(target, "indexOf").indexOf(value);
    public static void ListClear(object? target) => RequireDynamicList(target, "clear").clear();

    private static VeyraDynamicList RequireDynamicList(object? target, string method)
    {
        if (target is VeyraDynamicList list) return list;
        if (target is null) throw new VeyraError($"Cannot call '{method}' on null.");
        throw new VeyraError($"Cannot call '{method}' on a value of type '{target.GetType().Name}'.");
    }

    /// <summary>Used by the debugger and tests to check whether a value is enumerable.</summary>
    public static bool IsEnumerable(object? value) => AsEnumerable(value) is not null;

    /// <summary>Adapts a dynamic value to a typed enumeration for foreach loops.</summary>
    public static IEnumerable<object?> ToEnumerable(object? value)
    {
        switch (value)
        {
            case null:
                throw new VeyraError("Cannot iterate over null.");
            case VeyraDynamicList list:
                return list;
            case string s:
                return s.Select(c => (object?)c);
            case IEnumerable enumerable:
                return enumerable.Cast<object?>();
            default:
                throw new VeyraError($"Type '{value.GetType().Name}' is not iterable.");
        }
    }
}
