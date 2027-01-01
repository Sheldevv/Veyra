namespace Veyra.Core.Syntax;

/// <summary>Base class for all syntax tree nodes. Every node carries an original Veyra source span.</summary>
public abstract class SyntaxNode
{
    public SourceSpan Span { get; set; }
    protected SyntaxNode(SourceSpan span) => Span = span;
}

public sealed class CompilationUnit : SyntaxNode
{
    public string FilePath { get; }
    public List<ImportDirective> Imports { get; } = new();
    public List<UsingDirective> Usings { get; } = new();
    public List<Declaration> Declarations { get; } = new();
    public List<Statement> TopLevelStatements { get; } = new();

    public CompilationUnit(SourceSpan span, string filePath) : base(span) => FilePath = filePath;
}

// ---------------------------------------------------------------------------
// Imports
// ---------------------------------------------------------------------------

public enum ImportKind
{
    /// <summary><c>import std</c></summary>
    StandardLibrary,
    /// <summary><c>import System.IO</c></summary>
    DotNetNamespace,
    /// <summary><c>import "raylib.h" @link("raylib")</c></summary>
    NativeLibrary,
    /// <summary><c>import "utils.vey"</c></summary>
    LocalFile,
}

public sealed class ImportDirective : SyntaxNode
{
    public ImportKind Kind { get; }
    public string Target { get; }
    public string? LibraryName { get; set; }
    public string? Alias { get; set; }
    public SourceSpan AliasSpan { get; set; }

    public ImportDirective(ImportKind kind, string target, SourceSpan span) : base(span)
    {
        Kind = kind;
        Target = target;
    }
}

/// <summary>
/// A <c>using Namespace</c> or alias directive (<c>using Alias = Namespace</c>, <c>using Namespace as Alias</c>).
/// Using directives bring accessible members of a namespace or standard-library module into the current file
/// without namespace qualification. They do not replace explicit qualified access.
/// </summary>
public sealed class UsingDirective : SyntaxNode
{
    public string Target { get; }
    public string? Alias { get; set; }
    public SourceSpan TargetSpan { get; }
    public SourceSpan AliasSpan { get; set; }

    public UsingDirective(string target, SourceSpan targetSpan, SourceSpan span) : base(span)
    {
        Target = target;
        TargetSpan = targetSpan;
    }
}

// ---------------------------------------------------------------------------
// Type syntax
// ---------------------------------------------------------------------------

public abstract class TypeNode : SyntaxNode
{
    protected TypeNode(SourceSpan span) : base(span) { }
}

/// <summary>A simple or dotted type name such as <c>int</c>, <c>Player</c> or <c>System.DateTime</c>.</summary>
public sealed class NamedTypeNode : TypeNode
{
    public string Name { get; }
    public NamedTypeNode(string name, SourceSpan span) : base(span) => Name = name;
}

/// <summary>A dynamic-size typed list: <c>int[]</c>.</summary>
public sealed class ListTypeNode : TypeNode
{
    public TypeNode ElementType { get; }
    public ListTypeNode(TypeNode elementType, SourceSpan span) : base(span) => ElementType = elementType;
}

/// <summary>A fixed-size array: <c>byte[3]</c>.</summary>
public sealed class FixedArrayTypeNode : TypeNode
{
    public TypeNode ElementType { get; }
    public Expression Size { get; }
    public FixedArrayTypeNode(TypeNode elementType, Expression size, SourceSpan span) : base(span)
    {
        ElementType = elementType;
        Size = size;
    }
}

/// <summary>A set type: <c>set[int]</c>.</summary>
public sealed class SetTypeNode : TypeNode
{
    public TypeNode ElementType { get; }
    public SetTypeNode(TypeNode elementType, SourceSpan span) : base(span) => ElementType = elementType;
}

/// <summary>A dictionary type: <c>dict[int]</c> (string keys).</summary>
public sealed class DictTypeNode : TypeNode
{
    public TypeNode ValueType { get; }
    public DictTypeNode(TypeNode valueType, SourceSpan span) : base(span) => ValueType = valueType;
}

/// <summary>A function type: <c>(int, string) -> bool</c>.</summary>
public sealed class FunctionTypeNode : TypeNode
{
    public List<TypeNode> ParameterTypes { get; }
    public TypeNode ReturnType { get; }
    public FunctionTypeNode(List<TypeNode> parameterTypes, TypeNode returnType, SourceSpan span) : base(span)
    {
        ParameterTypes = parameterTypes;
        ReturnType = returnType;
    }
}

// ---------------------------------------------------------------------------
// Declarations
// ---------------------------------------------------------------------------

/// <summary>Access level of a declaration. The default for top-level declarations is <see cref="Internal"/>.</summary>
public enum Visibility
{
    Private,
    Internal,
    Public,
}

public abstract class Declaration : SyntaxNode
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public Visibility Visibility { get; set; } = Visibility.Internal;

    protected Declaration(string name, SourceSpan nameSpan, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
    }
}

public sealed class Parameter : SyntaxNode
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public TypeNode? Type { get; set; }
    /// <summary>True for <c>...name: T</c> and <c>params name: T[]</c> parameters.</summary>
    public bool IsVariadic { get; set; }
    /// <summary>True when the variadic parameter uses the <c>params</c> keyword form.</summary>
    public bool VariadicUsesParams { get; set; }

    public Parameter(string name, SourceSpan nameSpan, TypeNode? type, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
        Type = type;
    }
}

public sealed class FunctionDeclaration : Declaration
{
    public List<Parameter> Parameters { get; } = new();
    public TypeNode? ReturnType { get; set; }
    public BlockStatement? BlockBody { get; set; }
    public Expression? ExpressionBody { get; set; }
    public bool IsOverride { get; set; }
    public bool IsStatic { get; set; }

    public bool HasBody => BlockBody is not null || ExpressionBody is not null;

    public FunctionDeclaration(string name, SourceSpan nameSpan, SourceSpan span) : base(name, nameSpan, span) { }
}

public sealed class FieldDeclaration : SyntaxNode
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public TypeNode? Type { get; set; }
    public Expression? Initializer { get; set; }
    public bool IsConst { get; set; }
    public Visibility Visibility { get; set; } = Visibility.Internal;
    public bool IsStatic { get; set; }

    public FieldDeclaration(string name, SourceSpan nameSpan, TypeNode? type, Expression? initializer, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
        Type = type;
        Initializer = initializer;
    }
}

public sealed class ClassDeclaration : Declaration
{
    public List<Parameter> PrimaryParameters { get; } = new();
    public bool HasPrimaryParameterList { get; set; }
    public TypeNode? BaseType { get; set; }
    public List<Expression> BaseArguments { get; } = new();
    public List<FieldDeclaration> Fields { get; } = new();
    public List<FunctionDeclaration> Methods { get; } = new();

    public ClassDeclaration(string name, SourceSpan nameSpan, SourceSpan span) : base(name, nameSpan, span) { }
}

public sealed class StructDeclaration : Declaration
{
    public List<FieldDeclaration> Fields { get; } = new();
    public List<FunctionDeclaration> Methods { get; } = new();

    public StructDeclaration(string name, SourceSpan nameSpan, SourceSpan span) : base(name, nameSpan, span) { }
}

public sealed class EnumMemberDeclaration : SyntaxNode
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public Expression? Value { get; set; }

    public EnumMemberDeclaration(string name, SourceSpan nameSpan, Expression? value, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
        Value = value;
    }
}

/// <summary>A <c>namespace A.B { ... }</c> block. Nested namespaces are flattened into qualified names.</summary>
public sealed class NamespaceDeclaration : Declaration
{
    public List<Declaration> Declarations { get; } = new();

    public NamespaceDeclaration(string name, SourceSpan nameSpan, SourceSpan span) : base(name, nameSpan, span) { }
}

public sealed class EnumDeclaration : Declaration
{
    public TypeNode? UnderlyingType { get; set; }
    public List<EnumMemberDeclaration> Members { get; } = new();

    public EnumDeclaration(string name, SourceSpan nameSpan, SourceSpan span) : base(name, nameSpan, span) { }
}

// ---------------------------------------------------------------------------
// Statements
// ---------------------------------------------------------------------------

public abstract class Statement : SyntaxNode
{
    protected Statement(SourceSpan span) : base(span) { }
}

public sealed class BlockStatement : Statement
{
    public List<Statement> Statements { get; } = new();
    public BlockStatement(SourceSpan span) : base(span) { }
}

public sealed class VariableDeclarationStatement : Statement
{
    public bool IsConst { get; }
    /// <summary>
    /// True when the statement came from a bare <c>name = value</c> pattern without a keyword or type.
    /// Such a statement declares a variable when the name is new, and assigns to an existing variable otherwise.
    /// </summary>
    public bool IsImplicit { get; }
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public TypeNode? Type { get; set; }
    public Expression? Initializer { get; set; }
    /// <summary>The C#-visible name of the keyword that introduced this declaration (for formatters), or null.</summary>
    public string? Keyword { get; set; }

    public VariableDeclarationStatement(bool isConst, bool isImplicit, string name, SourceSpan nameSpan, TypeNode? type, Expression? initializer, SourceSpan span)
        : base(span)
    {
        IsConst = isConst;
        IsImplicit = isImplicit;
        Name = name;
        NameSpan = nameSpan;
        Type = type;
        Initializer = initializer;
    }
}

public sealed class ExpressionStatement : Statement
{
    public Expression Expression { get; }
    public ExpressionStatement(Expression expression, SourceSpan span) : base(span) => Expression = expression;
}

public sealed class ReturnStatement : Statement
{
    public Expression? Value { get; }
    public ReturnStatement(Expression? value, SourceSpan span) : base(span) => Value = value;
}

public sealed class IfStatement : Statement
{
    public Expression Condition { get; }
    public Statement Then { get; }
    public Statement? Else { get; set; }

    public IfStatement(Expression condition, Statement then, Statement? @else, SourceSpan span) : base(span)
    {
        Condition = condition;
        Then = then;
        Else = @else;
    }
}

public sealed class WhileStatement : Statement
{
    public Expression Condition { get; }
    public Statement Body { get; }
    public WhileStatement(Expression condition, Statement body, SourceSpan span) : base(span)
    {
        Condition = condition;
        Body = body;
    }
}

public sealed class LoopStatement : Statement
{
    public Statement Body { get; }
    public LoopStatement(Statement body, SourceSpan span) : base(span) => Body = body;
}

public sealed class ForInStatement : Statement
{
    public string VariableName { get; }
    public SourceSpan VariableSpan { get; }
    public TypeNode? VariableType { get; set; }
    public Expression Iterable { get; }
    public Statement Body { get; }

    public ForInStatement(string variableName, SourceSpan variableSpan, TypeNode? variableType, Expression iterable, Statement body, SourceSpan span)
        : base(span)
    {
        VariableName = variableName;
        VariableSpan = variableSpan;
        VariableType = variableType;
        Iterable = iterable;
        Body = body;
    }
}

public sealed class BreakStatement : Statement
{
    public BreakStatement(SourceSpan span) : base(span) { }
}

public sealed class ContinueStatement : Statement
{
    public ContinueStatement(SourceSpan span) : base(span) { }
}

public sealed class SwitchCase : SyntaxNode
{
    /// <summary>Null for the <c>default</c> case.</summary>
    public Pattern? Pattern { get; }
    public List<Statement> Statements { get; } = new();
    public SwitchCase(Pattern? pattern, SourceSpan span) : base(span) => Pattern = pattern;
}

public sealed class SwitchStatement : Statement
{
    public Expression Subject { get; }
    public List<SwitchCase> Cases { get; } = new();
    public bool HasDefault { get; set; }

    public SwitchStatement(Expression subject, SourceSpan span) : base(span) => Subject = subject;
}

public sealed class CatchClause : SyntaxNode
{
    public TypeNode? Type { get; }
    public string? VariableName { get; }
    public SourceSpan VariableSpan { get; }
    public BlockStatement Body { get; }

    public CatchClause(TypeNode? type, string? variableName, SourceSpan variableSpan, BlockStatement body, SourceSpan span) : base(span)
    {
        Type = type;
        VariableName = variableName;
        VariableSpan = variableSpan;
        Body = body;
    }
}

public sealed class TryStatement : Statement
{
    public BlockStatement TryBlock { get; }
    public List<CatchClause> Catches { get; } = new();
    public BlockStatement? FinallyBlock { get; set; }

    public TryStatement(BlockStatement tryBlock, SourceSpan span) : base(span) => TryBlock = tryBlock;
}

public sealed class ThrowStatement : Statement
{
    public Expression Value { get; }
    public ThrowStatement(Expression value, SourceSpan span) : base(span) => Value = value;
}

// ---------------------------------------------------------------------------
// Patterns
// ---------------------------------------------------------------------------

public abstract class Pattern : SyntaxNode
{
    protected Pattern(SourceSpan span) : base(span) { }
}

public sealed class WildcardPattern : Pattern
{
    public WildcardPattern(SourceSpan span) : base(span) { }
}

public sealed class LiteralPattern : Pattern
{
    public Expression Literal { get; }
    public LiteralPattern(Expression literal, SourceSpan span) : base(span) => Literal = literal;
}

/// <summary>
/// A (possibly dotted) name pattern such as <c>North</c> or <c>Direction.North</c>.
/// In a <c>match</c> arm, a simple identifier that is not a known constant becomes a variable binding.
/// </summary>
public sealed class NamePattern : Pattern
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public NamePattern(string name, SourceSpan nameSpan, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
    }

    public bool IsSimple => !Name.Contains('.');
}

/// <summary>A constructor/deconstruction pattern such as <c>Success(value)</c>. Reserved for algebraic enums.</summary>
public sealed class ConstructorPattern : Pattern
{
    public string Name { get; }
    public SourceSpan NameSpan { get; }
    public List<Pattern> Arguments { get; } = new();

    public ConstructorPattern(string name, SourceSpan nameSpan, SourceSpan span) : base(span)
    {
        Name = name;
        NameSpan = nameSpan;
    }
}

// ---------------------------------------------------------------------------
// Expressions
// ---------------------------------------------------------------------------

public abstract class Expression : SyntaxNode
{
    protected Expression(SourceSpan span) : base(span) { }
}

public enum LiteralKind
{
    Int,
    Float,
    Decimal,
    String,
    Bool,
    Char,
    Null,
}

public sealed class LiteralExpression : Expression
{
    public object? Value { get; }
    public LiteralKind Kind { get; }

    public LiteralExpression(object? value, LiteralKind kind, SourceSpan span) : base(span)
    {
        Value = value;
        Kind = kind;
    }

    /// <summary>The exact source text of the literal (used to preserve integer literal casts).</summary>
    public string RawText { get; set; } = "";
}

public sealed class InterpolatedStringExpression : Expression
{
    public List<InterpolatedStringPart> Parts { get; } = new();
    public InterpolatedStringExpression(SourceSpan span) : base(span) { }
}

public sealed class InterpolatedStringPart
{
    public string? Text { get; init; }
    public Expression? Expression { get; init; }
    public SourceSpan Span { get; init; }
}

public sealed class IdentifierExpression : Expression
{
    public string Name { get; }
    public IdentifierExpression(string name, SourceSpan span) : base(span) => Name = name;
}

public sealed class SelfExpression : Expression
{
    public SelfExpression(SourceSpan span) : base(span) { }
}

public sealed class SuperExpression : Expression
{
    public SuperExpression(SourceSpan span) : base(span) { }
}

public enum UnaryOperator
{
    Negate,
    Plus,
    Not,
    BitwiseNot,
    PreIncrement,
    PreDecrement,
    PostIncrement,
    PostDecrement,
}

public sealed class UnaryExpression : Expression
{
    public UnaryOperator Operator { get; }
    public Expression Operand { get; }
    public bool IsPostfix { get; }

    public UnaryExpression(UnaryOperator op, Expression operand, bool isPostfix, SourceSpan span) : base(span)
    {
        Operator = op;
        Operand = operand;
        IsPostfix = isPostfix;
    }
}

public enum BinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Modulo,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    And,
    Or,
    Power,
    BitAnd,
    BitOr,
    Xor,
    ShiftLeft,
    ShiftRight,
    NullCoalesce,
}

public sealed class BinaryExpression : Expression
{
    public BinaryOperator Operator { get; }
    public Expression Left { get; }
    public Expression Right { get; }
    public SourceSpan OperatorSpan { get; }

    public BinaryExpression(BinaryOperator op, Expression left, Expression right, SourceSpan operatorSpan, SourceSpan span) : base(span)
    {
        Operator = op;
        Left = left;
        Right = right;
        OperatorSpan = operatorSpan;
    }
}

/// <summary>A range expression such as <c>0..10</c>, <c>0...10</c>, <c>0..=10</c> or <c>0 until 10</c>.</summary>
public sealed class RangeExpression : Expression
{
    public Expression Start { get; }
    public Expression End { get; }
    public bool Inclusive { get; }
    public string OperatorText { get; }

    public RangeExpression(Expression start, Expression end, bool inclusive, string operatorText, SourceSpan span) : base(span)
    {
        Start = start;
        End = end;
        Inclusive = inclusive;
        OperatorText = operatorText;
    }
}

public enum AssignmentOperator
{
    Assign,
    AddAssign,
    SubtractAssign,
    MultiplyAssign,
    DivideAssign,
    ModuloAssign,
    PowerAssign,
    BitAndAssign,
    BitOrAssign,
    XorAssign,
    ShiftLeftAssign,
    ShiftRightAssign,
}

public sealed class AssignmentExpression : Expression
{
    public AssignmentOperator Operator { get; }
    public Expression Target { get; }
    public Expression Value { get; }
    public SourceSpan OperatorSpan { get; }

    public AssignmentExpression(AssignmentOperator op, Expression target, Expression value, SourceSpan operatorSpan, SourceSpan span) : base(span)
    {
        Operator = op;
        Target = target;
        Value = value;
        OperatorSpan = operatorSpan;
    }
}

public sealed class ConditionalExpression : Expression
{
    public Expression Condition { get; }
    public Expression WhenTrue { get; }
    public Expression WhenFalse { get; }

    public ConditionalExpression(Expression condition, Expression whenTrue, Expression whenFalse, SourceSpan span) : base(span)
    {
        Condition = condition;
        WhenTrue = whenTrue;
        WhenFalse = whenFalse;
    }
}

public sealed class CallExpression : Expression
{
    public Expression Callee { get; }
    public List<Expression> Arguments { get; } = new();
    public List<TypeNode> TypeArguments { get; } = new();
    public CallExpression(Expression callee, SourceSpan span) : base(span) => Callee = callee;
}

public sealed class MemberAccessExpression : Expression
{
    public Expression Target { get; }
    public string MemberName { get; }
    public SourceSpan MemberSpan { get; }

    public MemberAccessExpression(Expression target, string memberName, SourceSpan memberSpan, SourceSpan span) : base(span)
    {
        Target = target;
        MemberName = memberName;
        MemberSpan = memberSpan;
    }
}

public sealed class IndexExpression : Expression
{
    public Expression Target { get; }
    public Expression Index { get; }
    public IndexExpression(Expression target, Expression index, SourceSpan span) : base(span)
    {
        Target = target;
        Index = index;
    }
}

/// <summary>A constructor call with an explicit <c>new</c> keyword, e.g. <c>new Error("...")</c>.</summary>
public sealed class NewExpression : Expression
{
    public TypeNode Type { get; }
    public List<Expression> Arguments { get; } = new();
    public NewExpression(TypeNode type, SourceSpan span) : base(span) => Type = type;
}

public sealed class ListLiteralExpression : Expression
{
    public List<Expression> Elements { get; } = new();
    public ListLiteralExpression(SourceSpan span) : base(span) { }
}

public sealed class SetLiteralExpression : Expression
{
    public List<Expression> Elements { get; } = new();
    public SetLiteralExpression(SourceSpan span) : base(span) { }
}

public sealed class DictEntry
{
    public string Key { get; init; } = "";
    public SourceSpan KeySpan { get; init; }
    public Expression Value { get; init; } = null!;
    public SourceSpan Span { get; init; }
}

public sealed class DictLiteralExpression : Expression
{
    public List<DictEntry> Entries { get; } = new();
    public DictLiteralExpression(SourceSpan span) : base(span) { }
}

public sealed class LambdaExpression : Expression
{
    public List<Parameter> Parameters { get; } = new();
    public Expression? ExpressionBody { get; set; }
    public BlockStatement? BlockBody { get; set; }
    public bool HasParentheses { get; set; }

    public LambdaExpression(SourceSpan span) : base(span) { }
}

public sealed class MatchArm : SyntaxNode
{
    public Pattern Pattern { get; }
    public Expression Body { get; }
    public MatchArm(Pattern pattern, Expression body, SourceSpan span) : base(span)
    {
        Pattern = pattern;
        Body = body;
    }
}

public sealed class MatchExpression : Expression
{
    public Expression Subject { get; }
    public List<MatchArm> Arms { get; } = new();
    public MatchExpression(Expression subject, SourceSpan span) : base(span) => Subject = subject;
}
