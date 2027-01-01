using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;

namespace Veyra.Semantics;

public sealed class SemanticOptions
{
    /// <summary>Extra metadata references (for example restored NuGet package assemblies).</summary>
    public IReadOnlyList<string> ReferencePaths { get; init; } = Array.Empty<string>();
    /// <summary>Path to Veyra.Runtime.dll, used to type-check interop with runtime collection types.</summary>
    public string? RuntimeAssemblyPath { get; init; }
    /// <summary>In-memory Veyra.Runtime.dll image, used by browser hosts without a file system.</summary>
    public byte[]? RuntimeAssemblyImage { get; init; }
    /// <summary>Additional in-memory metadata reference images, used by browser hosts without a file system.</summary>
    public IReadOnlyList<byte[]> ReferenceImages { get; init; } = Array.Empty<byte[]>();
    /// <summary>When false, framework assemblies are not loaded from TPA (used by browser hosts).</summary>
    public bool LoadFrameworkMetadata { get; init; } = true;
    /// <summary>Variable scope mappings from the active language profile (keyword -> block/function scope).</summary>
    public IReadOnlyDictionary<string, VariableScopeKind> ScopeMappings { get; init; } = new Dictionary<string, VariableScopeKind>();
    /// <summary>Directories searched for native header files.</summary>
    public IReadOnlyList<string> NativeIncludeDirectories { get; init; } = Array.Empty<string>();
    /// <summary>Directory of the project (or source file) used as a base for native header lookup.</summary>
    public string? BaseDirectory { get; init; }
    /// <summary>File system root used to locate header paths in diagnostics.</summary>
    public bool IsLibrary { get; init; }
}

public enum ConversionKind
{
    None,
    Numeric,
    LiteralNumeric,
    Reference,
    ToDynamic,
    FromDynamic,
    NullToReference,
    ToBool,
    /// <summary>External type with an implicit conversion to <c>bool</c> (for example Raylib-cs <c>CBool</c>).</summary>
    ExternalToBool,
    /// <summary><c>bool</c> converted through an implicit conversion operator on an external type.</summary>
    BoolToExternal,
    /// <summary>External type converted to <c>bool</c> through its <c>operator true</c>.</summary>
    BooleanTrueOperator,
    /// <summary>A <c>number</c> operand converted to <c>double</c> for a mixed operation.</summary>
    NumberToDouble,
}

/// <summary>An implicit conversion applied to an expression by generated code.</summary>
public readonly record struct Conversion(ConversionKind Kind, VeyraType? TargetType)
{
    public static Conversion None => new(ConversionKind.None, null);
    public bool IsIdentity => Kind == ConversionKind.None;
}

public enum CallKind
{
    UserFunction,
    UserMethod,
    Constructor,
    ExternalConstructor,
    BuiltinPrint,
    StdFunction,
    NativeFunction,
    CollectionMethod,
    ExternalStatic,
    ExternalInstance,
    DelegateInvoke,
    StdInput,
    Range,
    NumericConversion,
}

public enum CollectionMethodKind
{
    None,
    ListAdd, ListInsert, ListRemove, ListRemoveAt, ListContains, ListIndexOf, ListClear,
    ListForEach, ListMap, ListFilter, ListAny, ListAll, ListReduce,
    SetAdd, SetRemove, SetContains, SetClear,
    DictGet, DictSet, DictContains, DictRemove, DictClear, DictKeys, DictValues,
    ArrayContains, ArrayIndexOf,
    DynamicAdd, DynamicInsert, DynamicRemove, DynamicRemoveAt, DynamicContains, DynamicIndexOf, DynamicClear,
}

/// <summary>Resolution result for a call expression or constructor expression.</summary>
public sealed class ResolvedCall
{
    public CallKind Kind { get; set; }
    public FunctionSymbol? Function { get; set; }
    public TypeSymbol? ConstructedType { get; set; }
    public VeyraType ResultType { get; set; } = PrimitiveType.Void;
    public string? MemberCsName { get; set; }
    public string? DeclaringTypeCsName { get; set; }
    public CollectionMethodKind CollectionMethod { get; set; }
    public bool IsSuperCall { get; set; }
    public bool ImplicitSelf { get; set; }
    public VeyraType? ReceiverType { get; set; }
    /// <summary>Target type of a typed <c>std.io.input</c> call.</summary>
    public VeyraType? InputType { get; set; }
    public bool IsVariadicCall { get; set; }
    public int VariadicArgumentStart { get; set; }
    public VeyraType? VariadicElementType { get; set; }
    public bool VariadicPassesList { get; set; }
}

public enum MemberKind
{
    ClassField,
    StructField,
    DictKey,
    CollectionLength,
    FixedArrayLength,
    ExternalProperty,
    ExternalField,
    EnumMember,
    StaticExternalProperty,
    StaticExternalField,
    NativeEnumMember,
    NativeStructField,
    StaticField,
}

public sealed class ResolvedMember
{
    public MemberKind Kind { get; set; }
    public FieldSymbol? Field { get; set; }
    public VeyraType Type { get; set; } = PrimitiveType.Void;
    public string? CsMemberName { get; set; }
    public string? DeclaringTypeCsName { get; set; }
    public bool IsStatic { get; set; }
    public bool IsWritable { get; set; }
    public EnumSymbol? Enum { get; set; }
    public EnumMemberSymbol? EnumMember { get; set; }
}

public enum PatternKind
{
    Wildcard,
    Literal,
    ConstantEnum,
    ConstantExternal,
    ConstantNativeEnum,
    Binding,
}

public sealed class ResolvedPattern
{
    public PatternKind Kind { get; set; }
    public VeyraType? BindingType { get; set; }
    public VariableSymbol? Binding { get; set; }
    public EnumSymbol? Enum { get; set; }
    public EnumMemberSymbol? EnumMember { get; set; }
    public string? DeclaringTypeCsName { get; set; }
    public string? ExternalMemberName { get; set; }
    public VeyraType? ExternalType { get; set; }
}

public enum IterationKind
{
    List,
    FixedArray,
    Set,
    DictKeys,
    String,
    Range,
    Dynamic,
}

public sealed class ResolvedIteration
{
    public IterationKind Kind { get; set; }
    /// <summary>The declared type of the loop variable (after any explicit annotation or conversion).</summary>
    public VeyraType ElementType { get; set; } = PrimitiveType.Void;
    /// <summary>The element type produced by the iterable before conversion to the loop variable type.</summary>
    public VeyraType SourceElementType { get; set; } = PrimitiveType.Void;
    public Conversion ElementConversion { get; set; } = Conversion.None;
}

public enum BinaryKind
{
    Numeric,
    StringConcat,
    Comparison,
    StringComparison,
    Equality,
    StructEquality,
    EnumEquality,
    Logical,
    Bitwise,
    NullCoalesce,
    Dynamic,
    ConstantTrue,
}

public sealed class ResolvedBinary
{
    public BinaryKind Kind { get; set; }
    public VeyraType ResultType { get; set; } = PrimitiveType.Void;
    public bool LeftFormatString { get; set; }
    public bool RightFormatString { get; set; }
    public string? RuntimeMethod { get; set; }
    public bool NegateResult { get; set; }
}

public enum AssignmentKind
{
    Simple,
    NumericCompound,
    StringConcatCompound,
    DynamicCompound,
}

public sealed class ResolvedAssignment
{
    public AssignmentKind Kind { get; set; }
    public VeyraType TargetType { get; set; } = PrimitiveType.Void;
    public VeyraType PromotedType { get; set; } = PrimitiveType.Void;
    public Conversion TargetReadConversion { get; set; } = Conversion.None;
    public string? RuntimeMethod { get; set; }
}

public sealed class ResolvedBaseInitializer
{
    public List<Conversion> ArgumentConversions { get; } = new();
}

public sealed class ResolvedImport
{
    public ImportDirective Directive { get; init; } = null!;
    public ImportKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string? LibraryName { get; set; }
    public string? Alias { get; set; }
    public NativeHeader? Header { get; set; }
}

public enum UsingKind
{
    VeyraNamespace,
    DotNetNamespace,
    StdModule,
    StandardLibrary,
}

public sealed class ResolvedUsing
{
    public UsingDirective Directive { get; init; } = null!;
    public UsingKind Kind { get; set; }
    public string Target { get; set; } = "";
    public string? Alias { get; set; }
}

public sealed class NativeImportInfo
{
    public NativeHeader Header { get; set; } = null!;
    public string LibraryName { get; set; } = "";
    public string ClassName { get; set; } = "";
}

/// <summary>All facts computed by semantic analysis, consumed by IR lowering and tooling.</summary>
public sealed class SemanticModel
{
    public CompilationUnit Ast { get; }
    public DiagnosticBag Diagnostics { get; }

    public List<FunctionSymbol> Functions { get; } = new();
    public List<ClassSymbol> Classes { get; } = new();
    public List<StructSymbol> Structs { get; } = new();
    public List<EnumSymbol> Enums { get; } = new();
    public List<VariableSymbol> Globals { get; } = new();
    public List<ResolvedImport> Imports { get; } = new();
    public List<ResolvedUsing> Usings { get; } = new();
    public List<NativeImportInfo> NativeImports { get; } = new();
    public bool UsesStd { get; set; }
    public List<string> DotNetNamespaces { get; } = new();
    public HashSet<string> StdModules { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UsedStdModules { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UsingNamespaces { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UsingDotNetNamespaces { get; } = new(StringComparer.Ordinal);

    public Dictionary<SyntaxNode, Symbol> Symbols { get; } = new();
    public Dictionary<Expression, VeyraType> Types { get; } = new();
    public Dictionary<Expression, Conversion> Conversions { get; } = new();
    /// <summary>Static external/standard-module members resolved from a bare identifier (for example <c>pi</c> via <c>using std.math</c>).</summary>
    public Dictionary<IdentifierExpression, ResolvedMember> IdentifierMembers { get; } = new();
    public Dictionary<SyntaxNode, ResolvedCall> Calls { get; } = new();
    public Dictionary<MemberAccessExpression, ResolvedMember> Members { get; } = new();
    public Dictionary<VariableDeclarationStatement, VariableSymbol> Declarations { get; } = new();
    public Dictionary<VariableDeclarationStatement, Symbol> ImplicitAssignments { get; } = new();
    public Dictionary<ForInStatement, ResolvedIteration> Iterations { get; } = new();
    public Dictionary<Pattern, ResolvedPattern> Patterns { get; } = new();
    public Dictionary<CatchClause, VeyraType> CatchTypes { get; } = new();
    public Dictionary<BinaryExpression, ResolvedBinary> Binaries { get; } = new();
    public Dictionary<AssignmentExpression, ResolvedAssignment> Assignments { get; } = new();
    public Dictionary<UnaryExpression, ResolvedAssignment> Increments { get; } = new();
    public Dictionary<ClassSymbol, ResolvedBaseInitializer> BaseInitializers { get; } = new();
    public Dictionary<ForInStatement, Conversion> ForLoopVariableConversions { get; } = new();
    public Dictionary<ForInStatement, Conversion> ForLoopElementConversions { get; } = new();
    public HashSet<SyntaxNode> CheckedInitializers { get; } = new();
    public Dictionary<VariableSymbol, SourceSpan> VariableDeclarationSpans { get; } = new();
    public Dictionary<FunctionSymbol, Expression?> FunctionExpressionBodies { get; } = new();
    public Dictionary<FunctionSymbol, BlockStatement?> FunctionBlockBodies { get; } = new();
    public Dictionary<FunctionSymbol, IReadOnlyList<VariableSymbol>> HoistedLocals { get; } = new();
    public Dictionary<LambdaExpression, List<VariableSymbol>> LambdaHoistedLocals { get; } = new();
    public Dictionary<Parameter, VariableSymbol> LambdaParameters { get; } = new();
    /// <summary>The .NET metadata resolver used during analysis, exposed to tooling (LSP completion/hover).</summary>
    public DotNetMetadataResolver? Metadata { get; set; }

    public SemanticModel(CompilationUnit ast, DiagnosticBag diagnostics)
    {
        Ast = ast;
        Diagnostics = diagnostics;
    }

    public VeyraType TypeOf(Expression expression) =>
        Types.TryGetValue(expression, out var type) ? type : ErrorType.Instance;

    public Conversion ConversionOf(Expression expression) =>
        Conversions.TryGetValue(expression, out var conversion) ? conversion : Conversion.None;

    public string? NativeClassFor(NativeHeader header) =>
        NativeImports.FirstOrDefault(n => ReferenceEquals(n.Header, header))?.ClassName;
}
