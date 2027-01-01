using Veyra.Core.Symbols;

namespace Veyra.Core.Types;

public enum TypeKind
{
    Int,
    UInt,
    Byte,
    SByte,
    Short,
    UShort,
    Long,
    ULong,
    Float,
    Double,
    Decimal,
    Number,
    Bool,
    Char,
    String,
    Void,
    Dynamic,
    Null,
    List,
    FixedArray,
    Set,
    Dict,
    Class,
    Struct,
    Enum,
    Function,
    External,
    Range,
    Error,
}

/// <summary>Base class of all Veyra types.</summary>
public abstract class VeyraType
{
    public abstract TypeKind Kind { get; }
    public abstract string DisplayName { get; }

    public bool IsNumeric => Kind is >= TypeKind.Int and <= TypeKind.Number;
    public bool IsInteger => Kind is >= TypeKind.Int and <= TypeKind.ULong;
    public bool IsSignedInteger => Kind is TypeKind.Int or TypeKind.SByte or TypeKind.Short or TypeKind.Long;
    public bool IsUnsignedInteger => Kind is TypeKind.UInt or TypeKind.Byte or TypeKind.UShort or TypeKind.ULong;
    public bool IsFloatingPoint => Kind is TypeKind.Float or TypeKind.Double;
    public bool IsDecimal => Kind == TypeKind.Decimal;
    public bool IsNumber => Kind == TypeKind.Number;
    public bool IsReal => Kind is TypeKind.Float or TypeKind.Double or TypeKind.Decimal;

    public virtual bool IsReferenceType => Kind is         TypeKind.String or TypeKind.List or TypeKind.FixedArray or TypeKind.Set
        or TypeKind.Dict or TypeKind.Class or TypeKind.Null or TypeKind.Dynamic or TypeKind.Function or TypeKind.Range or TypeKind.Error;

    public virtual bool IsValueType => !IsReferenceType && Kind != TypeKind.Void;

    public abstract bool StructuralEquals(VeyraType other);

    public override bool Equals(object? obj) => obj is VeyraType other && StructuralEquals(other);
    public abstract override int GetHashCode();
    public override string ToString() => DisplayName;

    public static bool operator ==(VeyraType? a, VeyraType? b) => ReferenceEquals(a, b) || (a is not null && a.Equals(b));
    public static bool operator !=(VeyraType? a, VeyraType? b) => !(a == b);
}

/// <summary>A built-in primitive type. Instances are singletons compared by kind.</summary>
public sealed class PrimitiveType : VeyraType
{
    public static readonly PrimitiveType Int = new(TypeKind.Int, "int");
    public static readonly PrimitiveType UInt = new(TypeKind.UInt, "uint");
    public static readonly PrimitiveType Byte = new(TypeKind.Byte, "byte");
    public static readonly PrimitiveType SByte = new(TypeKind.SByte, "sbyte");
    public static readonly PrimitiveType Short = new(TypeKind.Short, "short");
    public static readonly PrimitiveType UShort = new(TypeKind.UShort, "ushort");
    public static readonly PrimitiveType Long = new(TypeKind.Long, "long");
    public static readonly PrimitiveType ULong = new(TypeKind.ULong, "ulong");
    public static readonly PrimitiveType Float = new(TypeKind.Float, "float");
    public static readonly PrimitiveType Double = new(TypeKind.Double, "double");
    public static readonly PrimitiveType Decimal = new(TypeKind.Decimal, "decimal");
    public static readonly PrimitiveType Number = new(TypeKind.Number, "number");
    public static readonly PrimitiveType Bool = new(TypeKind.Bool, "bool");
    public static readonly PrimitiveType Char = new(TypeKind.Char, "char");
    public static readonly PrimitiveType String = new(TypeKind.String, "string");
    public static readonly PrimitiveType Void = new(TypeKind.Void, "void");
    public static readonly PrimitiveType Dynamic = new(TypeKind.Dynamic, "dynamic");
    public static readonly PrimitiveType Null = new(TypeKind.Null, "null");

    public override TypeKind Kind { get; }
    public override string DisplayName { get; }

    private PrimitiveType(TypeKind kind, string name)
    {
        Kind = kind;
        DisplayName = name;
    }

    public override bool StructuralEquals(VeyraType other) => other is PrimitiveType p && p.Kind == Kind;
    public override int GetHashCode() => (int)Kind * 397;

    public static PrimitiveType? FromName(string name) => name switch
    {
        "int" => Int,
        "uint" => UInt,
        "byte" => Byte,
        "sbyte" => SByte,
        "short" => Short,
        "ushort" => UShort,
        "long" => Long,
        "ulong" => ULong,
        "float" => Float,
        "double" => Double,
        "decimal" => Decimal,
        "number" => Number,
        "bool" => Bool,
        "char" => Char,
        "string" => String,
        "void" => Void,
        "dynamic" => Dynamic,
        _ => null,
    };

    public static bool IsPrimitiveName(string name) => FromName(name) is not null;
}

/// <summary>Integer range value produced by <c>a..b</c> or <c>range(...)</c>.</summary>
public sealed class RangeType : VeyraType
{
    public static readonly RangeType Instance = new();
    private RangeType() { }
    public override TypeKind Kind => TypeKind.Range;
    public override string DisplayName => "range";
    public override bool StructuralEquals(VeyraType other) => other is RangeType;
    public override int GetHashCode() => (int)Kind * 397;
}

/// <summary>Dynamic-size typed list: <c>T[]</c>. Maps to VeyraList&lt;T&gt;.</summary>
public sealed class ListType : VeyraType
{
    public VeyraType ElementType { get; }
    public override TypeKind Kind => TypeKind.List;
    public override string DisplayName => $"{ElementType.DisplayName}[]";
    public override bool IsReferenceType => true;

    public ListType(VeyraType elementType) => ElementType = elementType;

    public override bool StructuralEquals(VeyraType other) => other is ListType l && ElementType.Equals(l.ElementType);
    public override int GetHashCode() => HashCode.Combine((int)Kind, ElementType);
}

/// <summary>Fixed-size array: <c>T[N]</c>. A negative size marks an array of unknown length from .NET interop.</summary>
public sealed class FixedArrayType : VeyraType
{
    public VeyraType ElementType { get; }
    /// <summary>The constant element count, or -1 when the length is not known statically.</summary>
    public int Size { get; }
    public override TypeKind Kind => TypeKind.FixedArray;
    public override string DisplayName => Size >= 0 ? $"{ElementType.DisplayName}[{Size}]" : $"{ElementType.DisplayName}[]";
    public override bool IsReferenceType => true;

    public FixedArrayType(VeyraType elementType, int size)
    {
        ElementType = elementType;
        Size = size;
    }

    public bool HasKnownSize => Size >= 0;

    public override bool StructuralEquals(VeyraType other) =>
        other is FixedArrayType a && Size == a.Size && ElementType.Equals(a.ElementType);

    public override int GetHashCode() => HashCode.Combine((int)Kind, ElementType, Size);
}

/// <summary>Set of homogeneous elements: <c>set[T]</c>. Maps to VeyraSet&lt;T&gt;.</summary>
public sealed class SetType : VeyraType
{
    public VeyraType ElementType { get; }
    public override TypeKind Kind => TypeKind.Set;
    public override string DisplayName => $"set[{ElementType.DisplayName}]";
    public override bool IsReferenceType => true;

    public SetType(VeyraType elementType) => ElementType = elementType;

    public override bool StructuralEquals(VeyraType other) => other is SetType s && ElementType.Equals(s.ElementType);
    public override int GetHashCode() => HashCode.Combine((int)Kind, ElementType);
}

/// <summary>Dictionary with string keys and homogeneous values: <c>dict[T]</c>. Maps to VeyraDict&lt;T&gt;.</summary>
public sealed class DictType : VeyraType
{
    public VeyraType ValueType { get; }
    public override TypeKind Kind => TypeKind.Dict;
    public override string DisplayName => $"dict[{ValueType.DisplayName}]";
    public override bool IsReferenceType => true;

    public DictType(VeyraType valueType) => ValueType = valueType;

    public override bool StructuralEquals(VeyraType other) => other is DictType d && ValueType.Equals(d.ValueType);
    public override int GetHashCode() => HashCode.Combine((int)Kind, ValueType);
}

/// <summary>Function/delegate type: <c>(int, string) -> bool</c>.</summary>
public sealed class FunctionType : VeyraType
{
    public IReadOnlyList<VeyraType> ParameterTypes { get; }
    public VeyraType ReturnType { get; }
    public override TypeKind Kind => TypeKind.Function;
    public override string DisplayName => $"({string.Join(", ", ParameterTypes.Select(p => p.DisplayName))}) -> {ReturnType.DisplayName}";
    public override bool IsReferenceType => true;

    public FunctionType(IReadOnlyList<VeyraType> parameterTypes, VeyraType returnType)
    {
        ParameterTypes = parameterTypes;
        ReturnType = returnType;
    }

    public override bool StructuralEquals(VeyraType other) =>
        other is FunctionType f && ReturnType.Equals(f.ReturnType)
        && ParameterTypes.Count == f.ParameterTypes.Count
        && ParameterTypes.Zip(f.ParameterTypes).All(p => p.First.Equals(p.Second));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add((int)Kind);
        hash.Add(ReturnType);
        foreach (var p in ParameterTypes) hash.Add(p);
        return hash.ToHashCode();
    }
}

public sealed class ClassType : VeyraType
{
    public ClassSymbol Symbol { get; }
    public override TypeKind Kind => TypeKind.Class;
    public override string DisplayName => Symbol.Name;
    public override bool IsReferenceType => true;

    public ClassType(ClassSymbol symbol) => Symbol = symbol;

    public override bool StructuralEquals(VeyraType other) => other is ClassType c && ReferenceEquals(c.Symbol, Symbol);
    public override int GetHashCode() => HashCode.Combine((int)Kind, Symbol.Name);
}

public sealed class StructType : VeyraType
{
    public StructSymbol Symbol { get; }
    public override TypeKind Kind => TypeKind.Struct;
    public override string DisplayName => Symbol.Name;
    public override bool IsReferenceType => false;

    public StructType(StructSymbol symbol) => Symbol = symbol;

    public override bool StructuralEquals(VeyraType other) => other is StructType s && ReferenceEquals(s.Symbol, Symbol);
    public override int GetHashCode() => HashCode.Combine((int)Kind, Symbol.Name);
}

public sealed class EnumType : VeyraType
{
    public EnumSymbol Symbol { get; }
    public override TypeKind Kind => TypeKind.Enum;
    public override string DisplayName => Symbol.Name;
    public override bool IsReferenceType => false;

    public EnumType(EnumSymbol symbol) => Symbol = symbol;

    public override bool StructuralEquals(VeyraType other) => other is EnumType e && ReferenceEquals(e.Symbol, Symbol);
    public override int GetHashCode() => HashCode.Combine((int)Kind, Symbol.Name);
}

/// <summary>A type from the .NET metadata world, identified by its C# reference name.</summary>
public sealed class ExternalType : VeyraType
{
    /// <summary>A valid C# type reference using <c>global::</c>, e.g. <c>global::System.Console</c>.</summary>
    public string CSharpName { get; }
    public string DisplayNameOverride { get; }
    public bool ValueType { get; }
    public override TypeKind Kind => TypeKind.External;
    public override string DisplayName => DisplayNameOverride;
    public override bool IsReferenceType => !ValueType;

    public ExternalType(string csharpName, string displayName, bool isValueType)
    {
        CSharpName = csharpName;
        DisplayNameOverride = displayName;
        ValueType = isValueType;
    }

    public override bool StructuralEquals(VeyraType other) => other is ExternalType e && e.CSharpName == CSharpName;
    public override int GetHashCode() => HashCode.Combine((int)Kind, CSharpName);
}

/// <summary>Sentinel type produced after an error to avoid cascading diagnostics.</summary>
public sealed class ErrorType : VeyraType
{
    public static readonly ErrorType Instance = new();
    public override TypeKind Kind => TypeKind.Error;
    public override string DisplayName => "<error>";
    private ErrorType() { }
    public override bool StructuralEquals(VeyraType other) => other is ErrorType;
    public override int GetHashCode() => 0x5E77;
}
