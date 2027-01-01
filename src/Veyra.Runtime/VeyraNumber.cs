using System.Globalization;

namespace Veyra.Runtime;

/// <summary>The numeric representation stored by the Veyra <c>number</c> type.</summary>
public enum VeyraNumberKind : byte
{
    Int64,
    UInt64,
    Double,
    Decimal,
}

/// <summary>
/// Tagged numeric value behind Veyra's <c>number</c> type. It keeps integral values integral
/// and decimal values decimal until an operation actually requires a wider or binary form.
/// </summary>
public readonly struct VeyraNumber : IEquatable<VeyraNumber>, IComparable<VeyraNumber>
{
    public VeyraNumberKind Kind { get; }
    private readonly long _signed;
    private readonly ulong _unsigned;
    private readonly double _floating;
    private readonly decimal _decimal;

    private VeyraNumber(VeyraNumberKind kind, long signed = 0, ulong unsigned = 0, double floating = 0, decimal dec = 0)
    {
        Kind = kind;
        _signed = signed;
        _unsigned = unsigned;
        _floating = floating;
        _decimal = dec;
    }

    public static VeyraNumber FromInt32(int value) => new(VeyraNumberKind.Int64, signed: value);
    public static VeyraNumber FromUInt32(uint value) => new(VeyraNumberKind.Int64, signed: value);
    public static VeyraNumber FromInt64(long value) => new(VeyraNumberKind.Int64, signed: value);
    public static VeyraNumber FromUInt64(ulong value) => value <= long.MaxValue
        ? new VeyraNumber(VeyraNumberKind.Int64, signed: (long)value)
        : new VeyraNumber(VeyraNumberKind.UInt64, unsigned: value);
    public static VeyraNumber FromSingle(float value) => new(VeyraNumberKind.Double, floating: value);
    public static VeyraNumber FromDouble(double value) => new(VeyraNumberKind.Double, floating: value);
    public static VeyraNumber FromDecimal(decimal value) => new(VeyraNumberKind.Decimal, dec: value);

    public static implicit operator VeyraNumber(int value) => FromInt32(value);
    public static implicit operator VeyraNumber(uint value) => FromUInt32(value);
    public static implicit operator VeyraNumber(long value) => FromInt64(value);
    public static implicit operator VeyraNumber(ulong value) => FromUInt64(value);
    public static implicit operator VeyraNumber(float value) => FromSingle(value);
    public static implicit operator VeyraNumber(double value) => FromDouble(value);
    public static implicit operator VeyraNumber(decimal value) => FromDecimal(value);
    public static explicit operator int(VeyraNumber value) => value.ToInt32();
    public static explicit operator uint(VeyraNumber value) => unchecked((uint)value.ToUInt64());
    public static explicit operator long(VeyraNumber value) => value.ToInt64();
    public static explicit operator ulong(VeyraNumber value) => value.ToUInt64();
    public static explicit operator short(VeyraNumber value) => checked((short)value.ToInt64());
    public static explicit operator ushort(VeyraNumber value) => checked((ushort)value.ToUInt64());
    public static explicit operator byte(VeyraNumber value) => checked((byte)value.ToUInt64());
    public static explicit operator sbyte(VeyraNumber value) => checked((sbyte)value.ToInt64());
    public static explicit operator float(VeyraNumber value) => (float)value.ToDouble();
    public static explicit operator double(VeyraNumber value) => value.ToDouble();
    public static explicit operator decimal(VeyraNumber value) => value.ToDecimal();

    public long ToInt64() => Kind switch
    {
        VeyraNumberKind.Int64 => _signed,
        VeyraNumberKind.UInt64 => _unsigned <= long.MaxValue ? (long)_unsigned : throw Overflow("number", "long"),
        VeyraNumberKind.Double => checked((long)_floating),
        VeyraNumberKind.Decimal => decimal.ToInt64(decimal.Truncate(_decimal)),
        _ => 0,
    };

    public ulong ToUInt64() => Kind switch
    {
        VeyraNumberKind.Int64 => _signed >= 0 ? (ulong)_signed : throw Overflow("number", "ulong"),
        VeyraNumberKind.UInt64 => _unsigned,
        VeyraNumberKind.Double => checked((ulong)_floating),
        VeyraNumberKind.Decimal => decimal.ToUInt64(decimal.Truncate(_decimal)),
        _ => 0,
    };

    public double ToDouble() => Kind switch
    {
        VeyraNumberKind.Int64 => _signed,
        VeyraNumberKind.UInt64 => _unsigned,
        VeyraNumberKind.Double => _floating,
        VeyraNumberKind.Decimal => (double)_decimal,
        _ => 0,
    };

    public decimal ToDecimal() => Kind switch
    {
        VeyraNumberKind.Int64 => _signed,
        VeyraNumberKind.UInt64 => _unsigned,
        VeyraNumberKind.Double => (decimal)_floating,
        VeyraNumberKind.Decimal => _decimal,
        _ => 0m,
    };

    public int ToInt32() => checked((int)ToInt64());

    public bool IsIntegral => Kind is VeyraNumberKind.Int64 or VeyraNumberKind.UInt64;

    public static VeyraNumber Add(VeyraNumber left, VeyraNumber right) => Apply(left, right, "+", (a, b) => checked(a + b), (a, b) => checked(a + b), (a, b) => a + b, (a, b) => a + b);
    public static VeyraNumber Subtract(VeyraNumber left, VeyraNumber right) => Apply(left, right, "-", (a, b) => checked(a - b), (a, b) => checked(a - b), (a, b) => a - b, (a, b) => a - b);
    public static VeyraNumber Multiply(VeyraNumber left, VeyraNumber right) => Apply(left, right, "*", (a, b) => checked(a * b), (a, b) => checked(a * b), (a, b) => a * b, (a, b) => a * b);

    public static VeyraNumber Divide(VeyraNumber left, VeyraNumber right)
    {
        if (IsZero(right)) throw new VeyraError("Division by zero in 'number' operation.");
        return Apply(left, right, "/", (a, b) => checked(a / b), (a, b) => checked(a / b), (a, b) => a / b, (a, b) => a / b);
    }

    public static VeyraNumber Modulo(VeyraNumber left, VeyraNumber right)
    {
        if (IsZero(right)) throw new VeyraError("Division by zero in 'number' operation.");
        return Apply(left, right, "%", (a, b) => checked(a % b), (a, b) => checked(a % b), (a, b) => a % b, (a, b) => a % b);
    }

    public static VeyraNumber Negate(VeyraNumber value)
    {
        try
        {
            return value.Kind switch
            {
                VeyraNumberKind.Int64 => checked(new VeyraNumber(VeyraNumberKind.Int64, signed: -value._signed)),
                VeyraNumberKind.UInt64 => new VeyraNumber(VeyraNumberKind.Decimal, dec: -value.ToDecimal()),
                VeyraNumberKind.Double => new VeyraNumber(VeyraNumberKind.Double, floating: -value._floating),
                VeyraNumberKind.Decimal => new VeyraNumber(VeyraNumberKind.Decimal, dec: -value._decimal),
                _ => value,
            };
        }
        catch (OverflowException)
        {
            throw new VeyraError("Numeric overflow in 'number' negation.");
        }
    }

    public static VeyraNumber Pow(VeyraNumber value, VeyraNumber exponent)
    {
        if (value.Kind == VeyraNumberKind.Double || exponent.Kind == VeyraNumberKind.Double)
            return FromDouble(Math.Pow(value.ToDouble(), exponent.ToDouble()));

        if (value.Kind == VeyraNumberKind.Decimal || exponent.Kind == VeyraNumberKind.Decimal)
        {
            if (!TryGetIntegralExponent(exponent, out var exp))
                throw new VeyraError("Decimal exponentiation requires an integer exponent.");
            if (value.Kind != VeyraNumberKind.Decimal && exp < 0)
                return FromDouble(Math.Pow(value.ToDouble(), exp));
            var result = PowDecimal(value.ToDecimal(), exp);
            return FromDecimal(result);
        }

        if (!TryGetIntegralExponent(exponent, out var integerExponent))
            return FromDouble(Math.Pow(value.ToDouble(), exponent.ToDouble()));
        if (integerExponent < 0)
            return FromDouble(Math.Pow(value.ToDouble(), integerExponent));

        // Preserve exact integral semantics while the result fits in Int64. Larger integer
        // powers fall back to double so formulas such as 16**k remain usable.
        try
        {
            if (value.Kind == VeyraNumberKind.UInt64 && value._unsigned > long.MaxValue)
                return FromDouble(Math.Pow(value.ToDouble(), integerExponent));
            var result = PowInt64(value.ToInt64(), integerExponent);
            return FromInt64(result);
        }
        catch (OverflowException)
        {
            return FromDouble(Math.Pow(value.ToDouble(), integerExponent));
        }
    }

    private static decimal PowDecimal(decimal value, long exponent)
    {
        try
        {
            if (exponent == 0) return 1m;
            if (exponent < 0) return 1m / PowDecimal(value, checked(-exponent));
            var result = 1m;
            var factor = value;
            var e = exponent;
            while (e > 0)
            {
                if ((e & 1) == 1) result = checked(result * factor);
                e >>= 1;
                if (e > 0) factor = checked(factor * factor);
            }
            return result;
        }
        catch (OverflowException)
        {
            throw new VeyraError("Decimal overflow during exponentiation.");
        }
    }

    private static long PowInt64(long value, long exponent)
    {
        var result = 1L;
        var factor = value;
        var e = exponent;
        checked
        {
            while (e > 0)
            {
                if ((e & 1) == 1) result *= factor;
                e >>= 1;
                if (e > 0) factor *= factor;
            }
        }
        return result;
    }

    private static bool TryGetIntegralExponent(VeyraNumber exponent, out long value)
    {
        value = 0;
        switch (exponent.Kind)
        {
            case VeyraNumberKind.Int64:
                value = exponent._signed;
                return true;
            case VeyraNumberKind.UInt64:
                if (exponent._unsigned > long.MaxValue) return false;
                value = (long)exponent._unsigned;
                return true;
            case VeyraNumberKind.Decimal:
                if (decimal.Truncate(exponent._decimal) != exponent._decimal) return false;
                if (exponent._decimal < long.MinValue || exponent._decimal > long.MaxValue) return false;
                value = decimal.ToInt64(exponent._decimal);
                return true;
            case VeyraNumberKind.Double:
                if (Math.Truncate(exponent._floating) != exponent._floating) return false;
                if (exponent._floating < long.MinValue || exponent._floating > long.MaxValue) return false;
                value = (long)exponent._floating;
                return true;
            default:
                return false;
        }
    }

    public static int Compare(VeyraNumber left, VeyraNumber right)
    {
        if (left.Kind == VeyraNumberKind.Double || right.Kind == VeyraNumberKind.Double)
            return left.ToDouble().CompareTo(right.ToDouble());
        try
        {
            return left.ToDecimal().CompareTo(right.ToDecimal());
        }
        catch (OverflowException)
        {
            return left.ToDouble().CompareTo(right.ToDouble());
        }
    }

    public static bool Equal(VeyraNumber left, VeyraNumber right) => Compare(left, right) == 0;

    private static VeyraNumber Apply(
        VeyraNumber left,
        VeyraNumber right,
        string op,
        Func<long, long, long> intOp,
        Func<ulong, ulong, ulong> uintOp,
        Func<double, double, double> doubleOp,
        Func<decimal, decimal, decimal> decimalOp)
    {
        if (left.Kind == VeyraNumberKind.Double || right.Kind == VeyraNumberKind.Double)
            return new VeyraNumber(VeyraNumberKind.Double, floating: doubleOp(left.ToDouble(), right.ToDouble()));
        if (left.Kind == VeyraNumberKind.Decimal || right.Kind == VeyraNumberKind.Decimal)
        {
            try { return new VeyraNumber(VeyraNumberKind.Decimal, dec: decimalOp(left.ToDecimal(), right.ToDecimal())); }
            catch (OverflowException) { throw new VeyraError($"Decimal overflow in 'number' operation '{op}'."); }
            catch (DivideByZeroException) { throw new VeyraError($"Division by zero in 'number' operation '{op}'."); }
        }
        if (left.Kind == VeyraNumberKind.UInt64 || right.Kind == VeyraNumberKind.UInt64)
        {
            try { return FromUInt64(uintOp(left.ToUInt64(), right.ToUInt64())); }
            catch (OverflowException) { throw new VeyraError($"Numeric overflow in 'number' operation '{op}'."); }
            catch (DivideByZeroException) { throw new VeyraError($"Division by zero in 'number' operation '{op}'."); }
        }
        try { return new VeyraNumber(VeyraNumberKind.Int64, signed: intOp(left._signed, right._signed)); }
        catch (OverflowException) { throw new VeyraError($"Numeric overflow in 'number' operation '{op}'."); }
        catch (DivideByZeroException) { throw new VeyraError($"Division by zero in 'number' operation '{op}'."); }
    }

    private static bool IsZero(VeyraNumber value) => value.Kind switch
    {
        VeyraNumberKind.Int64 => value._signed == 0,
        VeyraNumberKind.UInt64 => value._unsigned == 0,
        VeyraNumberKind.Double => value._floating == 0,
        VeyraNumberKind.Decimal => value._decimal == 0m,
        _ => true,
    };

    private static VeyraError Overflow(string from, string to) =>
        new($"Numeric value of type '{from}' cannot be represented as '{to}'.");

    public static VeyraNumber operator +(VeyraNumber left, VeyraNumber right) => Add(left, right);
    public static VeyraNumber operator -(VeyraNumber left, VeyraNumber right) => Subtract(left, right);
    public static VeyraNumber operator *(VeyraNumber left, VeyraNumber right) => Multiply(left, right);
    public static VeyraNumber operator /(VeyraNumber left, VeyraNumber right) => Divide(left, right);
    public static VeyraNumber operator %(VeyraNumber left, VeyraNumber right) => Modulo(left, right);
    public static VeyraNumber operator -(VeyraNumber value) => Negate(value);
    public static VeyraNumber operator +(VeyraNumber value) => value;
    public static VeyraNumber operator ++(VeyraNumber value) => Add(value, FromInt32(1));
    public static VeyraNumber operator --(VeyraNumber value) => Subtract(value, FromInt32(1));
    public static bool operator ==(VeyraNumber left, VeyraNumber right) => Equal(left, right);
    public static bool operator !=(VeyraNumber left, VeyraNumber right) => !Equal(left, right);
    public static bool operator <(VeyraNumber left, VeyraNumber right) => Compare(left, right) < 0;
    public static bool operator <=(VeyraNumber left, VeyraNumber right) => Compare(left, right) <= 0;
    public static bool operator >(VeyraNumber left, VeyraNumber right) => Compare(left, right) > 0;
    public static bool operator >=(VeyraNumber left, VeyraNumber right) => Compare(left, right) >= 0;

    public bool Equals(VeyraNumber other) => Equal(this, other);
    public override bool Equals(object? obj) => obj is VeyraNumber other && Equal(this, other);
    public override int GetHashCode() => ToDecimal().GetHashCode();
    public int CompareTo(VeyraNumber other) => Compare(this, other);

    public override string ToString() => Kind switch
    {
        VeyraNumberKind.Int64 => _signed.ToString(CultureInfo.InvariantCulture),
        VeyraNumberKind.UInt64 => _unsigned.ToString(CultureInfo.InvariantCulture),
        VeyraNumberKind.Double => _floating.ToString("R", CultureInfo.InvariantCulture),
        VeyraNumberKind.Decimal => _decimal.ToString(CultureInfo.InvariantCulture),
        _ => "0",
    };
}
