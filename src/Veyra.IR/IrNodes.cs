using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;
using Veyra.Semantics;

namespace Veyra.IR;

/// <summary>
/// The canonical, fully resolved intermediate representation of one Veyra program.
/// Every type, symbol, conversion and member binding is explicit; code generation
/// consumes only this tree and never touches the parser AST or semantic model.
/// </summary>
public sealed class IrModule
{
    public string Name { get; set; } = "Program";
    public bool UsesStd { get; set; }
    public List<string> Namespaces { get; } = new();
    public List<IrNativeImport> NativeImports { get; } = new();
    public List<IrEnum> Enums { get; } = new();
    public List<IrStruct> Structs { get; } = new();
    public List<IrClass> Classes { get; } = new();
    public List<IrFunction> Functions { get; } = new();
    public List<IrGlobal> Globals { get; } = new();
    public List<IrStatement> MainStatements { get; } = new();
    public bool EmitEntryPoint { get; set; } = true;
}

public sealed class IrNativeImport
{
    public NativeHeader Header { get; init; } = null!;
    public string ClassName { get; init; } = "";
    public string LibraryName { get; init; } = "";
}

public sealed class IrEnum
{
    public string Name { get; set; } = "";
    public VeyraType UnderlyingType { get; set; } = PrimitiveType.Int;
    public List<(string Name, long Value)> Members { get; } = new();
}

public sealed class IrField
{
    public string Name { get; set; } = "";
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public IrExpression? Initializer { get; set; }
    public bool IsConst { get; set; }
    public bool IsStatic { get; set; }
    public bool IsConstructorParameter { get; set; }
}

public sealed class IrParameter
{
    public string Name { get; set; } = "";
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public bool IsVariadic { get; set; }
}

public sealed class IrGlobal
{
    public string Name { get; set; } = "";
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public IrExpression? Initializer { get; set; }
    public bool IsConst { get; set; }
    /// <summary>When true, the initializer runs as a statement in program order instead of as a static field initializer.</summary>
    public bool DeferInitialization { get; set; }
}

public abstract class IrTypeDecl
{
    public string Name { get; set; } = "";
    public List<IrField> Fields { get; } = new();
    public List<IrFunction> Methods { get; } = new();
}

public sealed class IrClass : IrTypeDecl
{
    public string? BaseClassName { get; set; }
    public string? ExternalBaseCsName { get; set; }
    public List<IrParameter> ConstructorParameters { get; } = new();
    public List<string> ConstructorFieldNames { get; } = new();
    public List<IrExpression> BaseArguments { get; } = new();
}

public sealed class IrStruct : IrTypeDecl
{
}

public sealed class IrFunction
{
    public string Name { get; set; } = "";
    public List<IrParameter> Parameters { get; } = new();
    public VeyraType ReturnType { get; set; } = PrimitiveType.Void;
    public bool IsMethod { get; set; }
    public bool IsStatic { get; set; }
    public bool IsOverride { get; set; }
    public bool IsVirtual { get; set; }
    public string? OwnerTypeName { get; set; }
    public List<IrVarDecl> HoistedDeclarations { get; } = new();
    public IrBlock? Body { get; set; }
    public IrExpression? ExpressionBody { get; set; }
}

// ---------------------------------------------------------------------------
// Statements
// ---------------------------------------------------------------------------

public abstract class IrStatement
{
}

public sealed class IrBlock : IrStatement
{
    public List<IrStatement> Statements { get; } = new();
}

public sealed class IrVarDecl : IrStatement
{
    public string Name { get; set; } = "";
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public bool IsConst { get; set; }
    public bool IsHoisted { get; set; }
    public IrExpression? Initializer { get; set; }
}

public sealed class IrExpressionStatement : IrStatement
{
    public IrExpression Expression { get; set; } = null!;
}

public sealed class IrReturn : IrStatement
{
    public IrExpression? Value { get; set; }
}

public sealed class IrIf : IrStatement
{
    public IrExpression Condition { get; set; } = null!;
    public IrStatement Then { get; set; } = null!;
    public IrStatement? Else { get; set; }
}

public sealed class IrWhile : IrStatement
{
    public IrExpression Condition { get; set; } = null!;
    public IrStatement Body { get; set; } = null!;
}

public sealed class IrLoop : IrStatement
{
    public IrStatement Body { get; set; } = null!;
}

public sealed class IrForEach : IrStatement
{
    public string VariableName { get; set; } = "";
    public VeyraType VariableType { get; set; } = PrimitiveType.Void;
    public VeyraType SourceElementType { get; set; } = PrimitiveType.Void;
    public Conversion ElementConversion { get; set; } = Conversion.None;
    public IrExpression Iterable { get; set; } = null!;
    public IrStatement Body { get; set; } = null!;
}

public sealed class IrBreak : IrStatement
{
}

public sealed class IrContinue : IrStatement
{
}

public sealed class IrSwitch : IrStatement
{
    public IrExpression Subject { get; set; } = null!;
    public List<IrSwitchCase> Cases { get; } = new();
}

public sealed class IrSwitchCase
{
    public bool IsDefault { get; set; }
    public IrPattern? Pattern { get; set; }
    public IrBlock Body { get; } = new();
}

public sealed class IrTry : IrStatement
{
    public IrBlock Block { get; set; } = null!;
    public List<IrCatch> Catches { get; } = new();
    public IrBlock? Finally { get; set; }
}

public sealed class IrCatch
{
    public VeyraType Type { get; set; } = PrimitiveType.Dynamic;
    public string? VariableName { get; set; }
    public IrBlock Body { get; set; } = null!;
}

public sealed class IrThrow : IrStatement
{
    public IrExpression Value { get; set; } = null!;
}

// ---------------------------------------------------------------------------
// Expressions
// ---------------------------------------------------------------------------

public abstract class IrExpression
{
    public VeyraType Type { get; set; } = PrimitiveType.Void;
}

public enum IrNameKind
{
    Local,
    Parameter,
    Field,
    Global,
}

public sealed class IrName : IrExpression
{
    public string Name { get; set; } = "";
    public IrNameKind Kind { get; set; }
}

public sealed class IrThis : IrExpression
{
}

public sealed class IrSuper : IrExpression
{
}

public sealed class IrLiteral : IrExpression
{
    public object? Value { get; set; }
    public LiteralKind Kind { get; set; }
}

public sealed class IrInterpolatedString : IrExpression
{
    public List<IrInterpolatedPart> Parts { get; } = new();
}

public sealed class IrInterpolatedPart
{
    public string? Text { get; set; }
    public IrExpression? Expression { get; set; }
}

public sealed class IrUnary : IrExpression
{
    public UnaryOperator Operator { get; set; }
    public IrExpression Operand { get; set; } = null!;
}

public sealed class IrBinary : IrExpression
{
    public BinaryOperator Operator { get; set; }
    public IrExpression Left { get; set; } = null!;
    public IrExpression Right { get; set; } = null!;
    public BinaryKind Kind { get; set; }
    public string? RuntimeMethod { get; set; }
    public bool NegateResult { get; set; }
    public bool LeftFormatString { get; set; }
    public bool RightFormatString { get; set; }
}

public sealed class IrConditional : IrExpression
{
    public IrExpression Condition { get; set; } = null!;
    public IrExpression WhenTrue { get; set; } = null!;
    public IrExpression WhenFalse { get; set; } = null!;
}

public sealed class IrAssignment : IrExpression
{
    public IrExpression Target { get; set; } = null!;
    public IrExpression Value { get; set; } = null!;
    public AssignmentOperator Operator { get; set; }
    public AssignmentKind Kind { get; set; }
    public VeyraType PromotedType { get; set; } = PrimitiveType.Void;
    public string? RuntimeMethod { get; set; }
    public bool FormatValue { get; set; }
}

public sealed class IrIncrement : IrExpression
{
    public IrExpression Target { get; set; } = null!;
    public bool IsIncrement { get; set; }
    public bool IsPrefix { get; set; }
    public AssignmentKind Kind { get; set; }
    public VeyraType PromotedType { get; set; } = PrimitiveType.Void;
    public string? RuntimeMethod { get; set; }
}

public sealed class IrConvert : IrExpression
{
    public ConversionKind Kind { get; set; }
    public IrExpression Operand { get; set; } = null!;
}

public sealed class IrIndex : IrExpression
{
    public IrExpression Target { get; set; } = null!;
    public IrExpression Index { get; set; } = null!;
}

public sealed class IrMemberAccess : IrExpression
{
    /// <summary>Receiver expression. Null when the member is accessed through a static type or enum name.</summary>
    public IrExpression? Target { get; set; }
    /// <summary>C# type reference for static access (external declaring type, enum or native enum name).</summary>
    public string? StaticTypeName { get; set; }
    public string MemberName { get; set; } = "";
    /// <summary>True for the collection/string/array length property; codegen picks Length or length.</summary>
    public bool IsLength { get; set; }
}

public sealed class IrCall : IrExpression
{
    public CallKind Kind { get; set; }
    public IrExpression? Target { get; set; }
    public FunctionSymbol? Function { get; set; }
    public string? MemberCsName { get; set; }
    public string? DeclaringTypeCsName { get; set; }
    public string? NativeClass { get; set; }
    public string? NativeEntryPoint { get; set; }
    public CollectionMethodKind CollectionMethod { get; set; }
    public TypeSymbol? ConstructedType { get; set; }
    public bool IsSuper { get; set; }
    public VeyraType? InputType { get; set; }
    public bool RangeInclusive { get; set; }
    public bool IsVariadic { get; set; }
    public int VariadicArgumentStart { get; set; }
    public VeyraType? VariadicElementType { get; set; }
    public bool VariadicPassesList { get; set; }
    public List<IrExpression> Arguments { get; } = new();
}

public sealed class IrListLiteral : IrExpression
{
    public List<IrExpression> Elements { get; } = new();
}

public sealed class IrDictLiteral : IrExpression
{
    public List<(string Key, IrExpression Value)> Entries { get; } = new();
}

public sealed class IrLambda : IrExpression
{
    public List<IrParameter> Parameters { get; } = new();
    public VeyraType ReturnType { get; set; } = PrimitiveType.Void;
    public IrBlock Body { get; set; } = new();
    public List<IrVarDecl> HoistedDeclarations { get; } = new();
}

public sealed class IrMatch : IrExpression
{
    public IrExpression Subject { get; set; } = null!;
    public List<IrMatchArm> Arms { get; } = new();
}

public sealed class IrMatchArm
{
    public IrPattern Pattern { get; set; } = null!;
    public IrExpression Body { get; set; } = null!;
}

public sealed class IrPattern
{
    public PatternKind Kind { get; set; }
    public IrExpression? Literal { get; set; }
    public string? EnumName { get; set; }
    public string? DeclaringTypeCsName { get; set; }
    public string? MemberName { get; set; }
    public string? BindingName { get; set; }
    public VeyraType? BindingType { get; set; }
}
