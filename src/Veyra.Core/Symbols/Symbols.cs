using Veyra.Core.Syntax;
using Veyra.Core.Types;

namespace Veyra.Core.Symbols;

public enum VariableScopeKind
{
    Block,
    Function,
}

/// <summary>Base class for all symbols produced by semantic analysis.</summary>
public abstract class Symbol
{
    public string Name { get; }
    public SourceSpan Span { get; }
    /// <summary>Visibility of the declaration. Private symbols are visible only in their source file.</summary>
    public Visibility Visibility { get; set; } = Visibility.Internal;

    protected Symbol(string name, SourceSpan span)
    {
        Name = name;
        Span = span;
    }

    public override string ToString() => $"{GetType().Name}({Name})";
}

public sealed class VariableSymbol : Symbol
{
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public bool IsConst { get; set; }
    public bool IsGlobal { get; set; }
    public bool IsParameter { get; set; }
    public bool IsCapturedByLambda { get; set; }
    public VariableScopeKind ScopeKind { get; set; } = VariableScopeKind.Block;
    public VariableDeclarationStatement? Declaration { get; set; }
    public Parameter? ParameterDeclaration { get; set; }
    public int Id { get; set; }

    public VariableSymbol(string name, SourceSpan span) : base(name, span) { }
}

public sealed class ParameterSymbol : Symbol
{
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public Parameter? Declaration { get; set; }
    public int Index { get; set; }
    public bool IsVariadic { get; set; }

    public ParameterSymbol(string name, SourceSpan span) : base(name, span) { }
}

public sealed class FieldSymbol : Symbol
{
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public bool IsConst { get; set; }
    public bool IsStatic { get; set; }
    public Expression? Initializer { get; set; }
    public TypeSymbol? Owner { get; set; }
    /// <summary>True when the field was created from a primary constructor parameter.</summary>
    public bool IsConstructorParameter { get; set; }
    public int ConstructorParameterIndex { get; set; } = -1;
    public FieldDeclaration? Declaration { get; set; }

    public FieldSymbol(string name, SourceSpan span) : base(name, span) { }
}

public abstract class TypeSymbol : Symbol
{
    public VeyraType Type { get; protected set; } = ErrorType.Instance;
    public List<FieldSymbol> Fields { get; } = new();
    public List<FunctionSymbol> Methods { get; } = new();
    public SourceSpan NameSpan { get; }
    /// <summary>The user-declared namespace that contains this type, or null for the global namespace.</summary>
    public string? Namespace { get; set; }
    /// <summary>The C# type name generated for this symbol (unique across namespaces).</summary>
    public string CSharpTypeName { get; set; }

    protected TypeSymbol(string name, SourceSpan nameSpan, SourceSpan span) : base(name, span)
    {
        NameSpan = nameSpan;
        CSharpTypeName = name;
    }

    public virtual IEnumerable<FieldSymbol> AllFields() => Fields;
}

public sealed class ClassSymbol : TypeSymbol
{
    public ClassDeclaration Declaration { get; }
    public ClassSymbol? BaseClass { get; set; }
    /// <summary>When the class extends a .NET type (for example Error -> VeyraError).</summary>
    public ExternalType? ExternalBase { get; set; }
    public List<ParameterSymbol> ConstructorParameters { get; } = new();
    /// <summary>Fields assigned from constructor parameters, in parameter order.</summary>
    public List<FieldSymbol> ConstructorFields { get; } = new();
    public List<Expression> BaseArguments { get; } = new();
    public bool HasBaseArguments { get; set; }
    public bool HasPrimaryConstructor => Declaration.HasPrimaryParameterList || ConstructorParameters.Count > 0;

    public ClassSymbol(string name, SourceSpan nameSpan, ClassDeclaration declaration, SourceSpan span)
        : base(name, nameSpan, span)
    {
        Declaration = declaration;
        Type = new ClassType(this);
    }

    public bool IsDerivedFrom(ClassSymbol other)
    {
        for (var current = BaseClass; current is not null; current = current.BaseClass)
        {
            if (ReferenceEquals(current, other)) return true;
        }
        return false;
    }

    public override IEnumerable<FieldSymbol> AllFields()
    {
        if (BaseClass is not null)
        {
            foreach (var f in BaseClass.AllFields()) yield return f;
        }
        foreach (var f in Fields) yield return f;
    }

    public FieldSymbol? FindField(string name)
    {
        for (var current = this; current is not null; current = current.BaseClass)
        {
            var field = current.Fields.FirstOrDefault(f => f.Name == name);
            if (field is not null) return field;
        }
        return null;
    }

    public FunctionSymbol? FindMethod(string name, IReadOnlyList<VeyraType> argumentTypes)
    {
        for (var current = this; current is not null; current = current.BaseClass)
        {
            foreach (var method in current.Methods)
            {
                if (method.Name == name && method.Parameters.Count == argumentTypes.Count)
                    return method;
            }
        }
        return null;
    }
}

public sealed class StructSymbol : TypeSymbol
{
    public StructDeclaration Declaration { get; }

    public StructSymbol(string name, SourceSpan nameSpan, StructDeclaration declaration, SourceSpan span)
        : base(name, nameSpan, span)
    {
        Declaration = declaration;
        Type = new StructType(this);
    }

    public FieldSymbol? FindField(string name) => Fields.FirstOrDefault(f => f.Name == name);
}

public sealed class EnumMemberSymbol : Symbol
{
    public EnumSymbol Owner { get; }
    public long Value { get; set; }

    public EnumMemberSymbol(string name, SourceSpan span, EnumSymbol owner, long value) : base(name, span)
    {
        Owner = owner;
        Value = value;
    }
}

public sealed class EnumSymbol : TypeSymbol
{
    public EnumDeclaration Declaration { get; }
    public VeyraType UnderlyingType { get; set; } = PrimitiveType.Int;
    public List<EnumMemberSymbol> Members { get; } = new();

    public EnumSymbol(string name, SourceSpan nameSpan, EnumDeclaration declaration, SourceSpan span)
        : base(name, nameSpan, span)
    {
        Declaration = declaration;
        Type = new EnumType(this);
    }

    public EnumMemberSymbol? FindMember(string name) => Members.FirstOrDefault(m => m.Name == name);
}

public enum BuiltinFunctionKind
{
    None,
    Print,
    Std,
}

public sealed class FunctionSymbol : Symbol
{
    public FunctionDeclaration? Declaration { get; set; }
    public List<ParameterSymbol> Parameters { get; } = new();
    public VeyraType ReturnType { get; set; } = PrimitiveType.Void;
    public bool IsReturnTypeExplicit { get; set; }
    public bool IsOverride { get; set; }
    public bool IsStatic { get; set; }
    public bool IsMethod { get; set; }
    /// <summary>The user-declared namespace of a top-level function, or null for the global namespace.</summary>
    public string? Namespace { get; set; }
    /// <summary>The C# name of the generated method (mangled for namespace functions).</summary>
    public string CSharpName { get; set; }
    public TypeSymbol? Owner { get; set; }
    public BuiltinFunctionKind BuiltinKind { get; set; } = BuiltinFunctionKind.None;
    /// <summary>For std built-ins: the C# method name in Veyra.Runtime.Std.</summary>
    public string? StdMethodName { get; set; }
    public bool IsNative { get; set; }
    public string? NativeLibrary { get; set; }
    public string? NativeEntryPoint { get; set; }
    public string? NativeClass { get; set; }
    public bool HasBody => Declaration?.HasBody ?? (BuiltinKind != BuiltinFunctionKind.None || IsNative);

    public FunctionSymbol(string name, SourceSpan span) : base(name, span)
    {
        CSharpName = name;
    }

    public string SignatureText()
    {
        var parameters = string.Join(", ", Parameters.Select(p => $"{p.Type.DisplayName}"));
        return $"{Name}({parameters}) -> {ReturnType.DisplayName}";
    }
}
