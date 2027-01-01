using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;

namespace Veyra.Semantics;

public sealed partial class SemanticAnalyzer
{
    // -----------------------------------------------------------------------
    // Top level
    // -----------------------------------------------------------------------

    private void CheckTopLevelStatements()
    {
        PushScope();
        PushContext(new FunctionContext { InTopLevel = true });
        foreach (var statement in _unit.TopLevelStatements)
        {
            if (statement is VariableDeclarationStatement decl)
            {
                if (_model.Declarations.TryGetValue(decl, out var declared) && declared is VariableSymbol globalSymbol)
                {
                    if (!_model.CheckedInitializers.Contains(decl) && decl.Initializer is not null)
                    {
                        if (decl.Type is not null)
                        {
                            CheckAssignable(decl.Initializer, globalSymbol.Type, out _);
                        }
                        else
                        {
                            var type = CheckExpression(decl.Initializer, null);
                            if (type == PrimitiveType.Void)
                            {
                                Error("VEY3055", $"Initializer of '{globalSymbol.Name}' does not produce a value.", decl.Initializer.Span);
                                type = ErrorType.Instance;
                            }
                            globalSymbol.Type = type;
                        }
                        _model.CheckedInitializers.Add(decl);
                    }
                    continue;
                }
                if (_model.ImplicitAssignments.TryGetValue(decl, out var target))
                {
                    if (decl.Initializer is not null)
                    {
                        if (target is VariableSymbol { IsConst: true })
                            Error("VEY3005", $"Cannot assign to constant '{decl.Name}'.", decl.NameSpan);
                        CheckAssignable(decl.Initializer, TypeOfSymbol(target), out _);
                    }
                    _model.CheckedInitializers.Add(decl);
                    continue;
                }
            }
            CheckStatement(statement);
        }
        PopContext();
        PopScope();
    }

    // -----------------------------------------------------------------------
    // Statements
    // -----------------------------------------------------------------------

    private void CheckStatement(Statement statement)
    {
        switch (statement)
        {
            case BlockStatement block:
                CheckBlock(block);
                break;
            case VariableDeclarationStatement decl:
                CheckVariableDeclaration(decl);
                break;
            case ExpressionStatement expr:
                CheckExpression(expr.Expression, null);
                break;
            case ReturnStatement ret:
                CheckReturn(ret);
                break;
            case IfStatement ifStatement:
                CheckCondition(ifStatement.Condition, "if");
                CheckStatement(ifStatement.Then);
                if (ifStatement.Else is not null) CheckStatement(ifStatement.Else);
                break;
            case WhileStatement whileStatement:
                CheckCondition(whileStatement.Condition, "while");
                CurrentContext.LoopDepth++;
                CheckStatement(whileStatement.Body);
                CurrentContext.LoopDepth--;
                break;
            case LoopStatement loop:
                CurrentContext.LoopDepth++;
                CheckStatement(loop.Body);
                CurrentContext.LoopDepth--;
                break;
            case ForInStatement forIn:
                CheckForIn(forIn);
                break;
            case BreakStatement:
                if (!HasContext || CurrentContext.LoopDepth == 0)
                    Error("VEY3061", "'break' can only be used inside a loop.", statement.Span);
                break;
            case ContinueStatement:
                if (!HasContext || CurrentContext.LoopDepth == 0)
                    Error("VEY3061", "'continue' can only be used inside a loop.", statement.Span);
                break;
            case SwitchStatement switchStatement:
                CheckSwitch(switchStatement);
                break;
            case TryStatement tryStatement:
                CheckTry(tryStatement);
                break;
            case ThrowStatement throwStatement:
                CheckThrow(throwStatement);
                break;
            default:
                Error("VEY3069", $"Unsupported statement kind '{statement.GetType().Name}'.", statement.Span);
                break;
        }
    }

    private void CheckBlock(BlockStatement block)
    {
        PushScope();
        foreach (var statement in block.Statements) CheckStatement(statement);
        PopScope();
    }

    private void CheckVariableDeclaration(VariableDeclarationStatement decl)
    {
        // A bare `name = value` statement assigns when the name already resolves.
        if (decl.IsImplicit)
        {
            var existing = LookupValueSymbol(decl.Name);
            if (existing is not null)
            {
                if (existing is VariableSymbol { IsConst: true } || existing is FieldSymbol { IsConst: true })
                    Error("VEY3005", $"Cannot assign to constant '{decl.Name}'.", decl.NameSpan);
                if (decl.Initializer is not null)
                    CheckAssignable(decl.Initializer, TypeOfSymbol(existing), out _);
                _model.ImplicitAssignments[decl] = existing;
                return;
            }
        }

        var scopeKind = VariableScopeKind.Block;
        if (decl.Keyword is not null && _options.ScopeMappings.TryGetValue(decl.Keyword, out var mapped))
            scopeKind = mapped;

        VeyraType type;
        if (decl.Type is not null)
        {
            type = ResolveType(decl.Type);
            if (type == PrimitiveType.Void)
            {
                Error("VEY3053", $"Variable '{decl.Name}' cannot have type 'void'.", decl.Type.Span);
                type = ErrorType.Instance;
            }
            if (decl.Initializer is not null)
            {
                CheckAssignable(decl.Initializer, type, out _);
            }
            else if (decl.IsConst)
            {
                Error("VEY3025", $"Constant '{decl.Name}' must be initialized.", decl.NameSpan);
            }
        }
        else
        {
            if (decl.Initializer is null)
            {
                Error("VEY3054", $"Variable '{decl.Name}' needs a type annotation or an initializer.", decl.NameSpan);
                type = ErrorType.Instance;
            }
            else
            {
                type = CheckExpression(decl.Initializer, null);
                if (type == PrimitiveType.Void)
                {
                    Error("VEY3055", $"Initializer of '{decl.Name}' does not produce a value.", decl.Initializer.Span);
                    type = ErrorType.Instance;
                }
            }
        }

        var symbol = DeclareLocal(decl.Name, type, decl.IsConst, scopeKind, decl.NameSpan, decl);
        if (symbol is not null)
        {
            _model.Declarations[decl] = symbol;
            if (decl.Initializer is not null) _model.CheckedInitializers.Add(decl);
        }
    }

    private void CheckReturn(ReturnStatement ret)
    {
        if (!HasContext || CurrentContext.InTopLevel)
        {
            Error("VEY3068", "'return' can only be used inside a function.", ret.Span);
            if (ret.Value is not null) CheckExpression(ret.Value, null);
            return;
        }
        if (CurrentContext.IsFieldInitializer)
        {
            Error("VEY3068", "'return' cannot be used inside a field initializer.", ret.Span);
            if (ret.Value is not null) CheckExpression(ret.Value, null);
            return;
        }
        var context = CurrentContext;
        var expected = context.ExpectedReturnType;
        if (ret.Value is null)
        {
            context.HasVoidReturn = true;
            if (expected is not null && expected != PrimitiveType.Void)
                Error("VEY3033", $"Return statement must return a value of type '{expected.DisplayName}'.", ret.Span);
            return;
        }
        if (expected is not null)
        {
            if (expected == PrimitiveType.Void)
            {
                Error("VEY3032", "Function has return type 'void' and cannot return a value.", ret.Value.Span);
                CheckExpression(ret.Value, null);
            }
            else
            {
                CheckAssignable(ret.Value, expected, out _);
            }
            return;
        }
        var type = CheckExpression(ret.Value, null);
        if (type == ErrorType.Instance) return;
        if (type == PrimitiveType.Void)
        {
            Error("VEY3034", "Cannot return a void expression.", ret.Value.Span);
            return;
        }
        context.ReturnTypes.Add((type, ret.Value.Span));
    }

    private void CheckForIn(ForInStatement forIn)
    {
        var iterableType = CheckExpression(forIn.Iterable, null);
        var resolved = new ResolvedIteration();
        switch (iterableType)
        {
            case ListType list:
                resolved.Kind = IterationKind.List;
                resolved.ElementType = list.ElementType;
                break;
            case FixedArrayType array:
                resolved.Kind = IterationKind.FixedArray;
                resolved.ElementType = array.ElementType;
                break;
            case SetType set:
                resolved.Kind = IterationKind.Set;
                resolved.ElementType = set.ElementType;
                break;
            case DictType:
                resolved.Kind = IterationKind.DictKeys;
                resolved.ElementType = PrimitiveType.String;
                break;
            case PrimitiveType { Kind: TypeKind.String }:
                resolved.Kind = IterationKind.String;
                resolved.ElementType = PrimitiveType.Char;
                break;
            case RangeType:
                resolved.Kind = IterationKind.Range;
                resolved.ElementType = PrimitiveType.Long;
                break;
            case PrimitiveType { Kind: TypeKind.Dynamic }:
                resolved.Kind = IterationKind.Dynamic;
                resolved.ElementType = PrimitiveType.Dynamic;
                break;
            case ErrorType:
                resolved.Kind = IterationKind.Dynamic;
                resolved.ElementType = ErrorType.Instance;
                break;
            default:
                Error("VEY3062", $"Cannot iterate over a value of type '{iterableType.DisplayName}'.", forIn.Iterable.Span);
                resolved.Kind = IterationKind.Dynamic;
                resolved.ElementType = ErrorType.Instance;
                break;
        }

        resolved.SourceElementType = resolved.ElementType;
        VeyraType variableType = resolved.ElementType;
        if (forIn.VariableType is not null)
        {
            variableType = ResolveType(forIn.VariableType);
            if (variableType == PrimitiveType.Void)
            {
                Error("VEY3053", $"Loop variable '{forIn.VariableName}' cannot have type 'void'.", forIn.VariableType.Span);
                variableType = ErrorType.Instance;
            }
            else if (resolved.ElementType != ErrorType.Instance && variableType != ErrorType.Instance)
            {
                var conversion = TryImplicitConversion(resolved.ElementType, variableType);
                if (conversion is null)
                {
                    Error("VEY3063", $"Loop variable '{forIn.VariableName}' of type '{variableType.DisplayName}' cannot hold elements of type '{resolved.ElementType.DisplayName}'.", forIn.VariableType.Span);
                }
                else if (!conversion.Value.IsIdentity)
                {
                    _model.ForLoopElementConversions[forIn] = conversion.Value;
                }
            }
        }
        resolved.ElementType = variableType;
        _model.Iterations[forIn] = resolved;

        PushScope();
        var symbol = DeclareLocal(forIn.VariableName, variableType, isConst: false, VariableScopeKind.Block, forIn.VariableSpan);
        if (symbol is not null) _model.Symbols[forIn] = symbol;
        CurrentContext.LoopDepth++;
        CheckStatement(forIn.Body);
        CurrentContext.LoopDepth--;
        PopScope();
    }

    private void CheckSwitch(SwitchStatement switchStatement)
    {
        var subjectType = CheckExpression(switchStatement.Subject, null);
        var validSubject = subjectType.IsInteger || subjectType.Kind is TypeKind.Char or TypeKind.String or TypeKind.Enum or TypeKind.Dynamic or TypeKind.Error;
        if (!validSubject && subjectType is ExternalType externalSubject)
        {
            var info = _metadata.FindTypeByCSharpName(externalSubject);
            validSubject = info is not null && info.IsEnum;
        }
        if (!validSubject)
        {
            Error("VEY3070", $"Cannot switch over a value of type '{subjectType.DisplayName}'. Switch supports integers, chars, strings, enums and dynamic values.", switchStatement.Subject.Span);
        }

        var defaultCount = 0;
        var seenConstants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var switchCase in switchStatement.Cases)
        {
            if (switchCase.Pattern is null || switchCase.Pattern is WildcardPattern)
            {
                switchStatement.HasDefault = true;
                defaultCount++;
                if (defaultCount > 1)
                    Error("VEY3071", "Switch statement has more than one default case.", switchCase.Span);
            }
            else
            {
                PushScope();
                var resolved = CheckPattern(switchCase.Pattern, subjectType, allowBinding: false);
                var key = PatternKey(switchCase.Pattern, resolved);
                if (key is not null && !seenConstants.Add(key))
                    Error("VEY3072", $"Duplicate switch case value: {key}.", switchCase.Span);
                foreach (var s in switchCase.Statements) CheckStatement(s);
                PopScope();
            }
            if (switchCase.Pattern is null || switchCase.Pattern is WildcardPattern)
            {
                PushScope();
                foreach (var s in switchCase.Statements) CheckStatement(s);
                PopScope();
            }
        }
    }

    private static string? PatternKey(Pattern pattern, ResolvedPattern resolved)
    {
        switch (resolved.Kind)
        {
            case PatternKind.ConstantEnum:
                return resolved.Enum is not null && resolved.EnumMember is not null
                    ? $"{resolved.Enum.Name}.{resolved.EnumMember.Name}"
                    : null;
            case PatternKind.ConstantExternal:
                return $"{resolved.DeclaringTypeCsName}.{resolved.ExternalMemberName}";
            case PatternKind.ConstantNativeEnum:
                return $"{resolved.ExternalType?.DisplayName}.{resolved.ExternalMemberName}";
            case PatternKind.Literal:
                if (pattern is LiteralPattern literal && literal.Literal is LiteralExpression lit)
                    return lit.Kind + ":" + (lit.Value?.ToString() ?? "null");
                return null;
            default:
                return null;
        }
    }

    private void CheckTry(TryStatement tryStatement)
    {
        CheckBlock(tryStatement.TryBlock);
        foreach (var clause in tryStatement.Catches)
        {
            VeyraType catchType;
            if (clause.Type is null)
            {
                catchType = new ExternalType("global::System.Exception", "Exception", isValueType: false);
            }
            else
            {
                catchType = ResolveType(clause.Type);
                if (catchType != ErrorType.Instance && !IsExceptionType(catchType))
                    Error("VEY3066", $"Catch type must be an exception type, not '{catchType.DisplayName}'.", clause.Type.Span);
            }
            _model.CatchTypes[clause] = catchType;
            PushScope();
            if (!string.IsNullOrEmpty(clause.VariableName))
            {
                var symbol = DeclareLocal(clause.VariableName!, catchType, isConst: false, VariableScopeKind.Block, clause.VariableSpan);
                if (symbol is not null) _model.Symbols[clause] = symbol;
            }
            foreach (var s in clause.Body.Statements) CheckStatement(s);
            PopScope();
        }
        if (tryStatement.FinallyBlock is not null) CheckBlock(tryStatement.FinallyBlock);
    }

    private void CheckThrow(ThrowStatement throwStatement)
    {
        var type = CheckExpression(throwStatement.Value, null);
        if (type == ErrorType.Instance) return;
        if (!IsExceptionType(type))
            Error("VEY3067", $"Can only throw exception values, not a value of type '{type.DisplayName}'.", throwStatement.Value.Span);
    }

    private bool IsExceptionType(VeyraType type)
    {
        if (type is ErrorType || type == PrimitiveType.Dynamic) return true;
        if (type is ExternalType external)
        {
            if (external.CSharpName == "global::Veyra.Runtime.VeyraError") return true;
            var info = _metadata.FindTypeByCSharpName(external);
            return info is not null && _metadata.IsExceptionType(info);
        }
        if (type is ClassType cls)
        {
            for (var current = cls.Symbol; current is not null; current = current.BaseClass)
            {
                if (current.ExternalBase is { } baseExternal)
                {
                    if (baseExternal.CSharpName == "global::Veyra.Runtime.VeyraError") return true;
                    var info = _metadata.FindTypeByCSharpName(baseExternal);
                    if (info is not null && _metadata.IsExceptionType(info)) return true;
                    if (info is null && baseExternal.CSharpName.StartsWith("global::System.", StringComparison.Ordinal)) return true;
                }
            }
        }
        return false;
    }

    // -----------------------------------------------------------------------
    // Patterns
    // -----------------------------------------------------------------------

    private ResolvedPattern CheckPattern(Pattern pattern, VeyraType subjectType, bool allowBinding)
    {
        ResolvedPattern resolved;
        switch (pattern)
        {
            case WildcardPattern:
                resolved = new ResolvedPattern { Kind = PatternKind.Wildcard };
                break;
            case LiteralPattern literal:
                resolved = CheckLiteralPattern(literal, subjectType);
                break;
            case NamePattern name:
                resolved = CheckNamePattern(name, subjectType, allowBinding);
                break;
            case ConstructorPattern constructor:
                Error("VEY3065", $"Constructor pattern '{constructor.Name}(...)' is not supported. Veyra does not support algebraic data types or deconstruction patterns yet.", constructor.Span);
                resolved = new ResolvedPattern { Kind = PatternKind.Wildcard };
                break;
            default:
                Error("VEY3069", "Unsupported pattern.", pattern.Span);
                resolved = new ResolvedPattern { Kind = PatternKind.Wildcard };
                break;
        }
        _model.Patterns[pattern] = resolved;
        return resolved;
    }

    private ResolvedPattern CheckLiteralPattern(LiteralPattern pattern, VeyraType subjectType)
    {
        var literalType = CheckExpression(pattern.Literal, null);
        if (literalType == ErrorType.Instance || subjectType == ErrorType.Instance)
            return new ResolvedPattern { Kind = PatternKind.Literal };

        if (subjectType is EnumType enumType)
        {
            if (!literalType.IsInteger && literalType.Kind != TypeKind.Char)
                Error("VEY3069", $"Pattern of type '{literalType.DisplayName}' cannot match enum value of type '{subjectType.DisplayName}'.", pattern.Literal.Span);
            return new ResolvedPattern { Kind = PatternKind.Literal };
        }
        if (subjectType is ExternalType external && _metadata.FindTypeByCSharpName(external) is { IsEnum: true })
        {
            if (!literalType.IsInteger && literalType.Kind != TypeKind.Char)
                Error("VEY3069", $"Pattern of type '{literalType.DisplayName}' cannot match enum value of type '{subjectType.DisplayName}'.", pattern.Literal.Span);
            return new ResolvedPattern { Kind = PatternKind.Literal };
        }
        var conversion = ClassifyExpressionConversion(pattern.Literal, literalType, subjectType);
        if (conversion is null)
        {
            Error("VEY3069", $"Pattern of type '{literalType.DisplayName}' cannot match value of type '{subjectType.DisplayName}'.", pattern.Literal.Span);
        }
        else if (!conversion.Value.IsIdentity)
        {
            _model.Conversions[pattern.Literal] = conversion.Value;
        }
        return new ResolvedPattern { Kind = PatternKind.Literal };
    }

    private ResolvedPattern CheckNamePattern(NamePattern pattern, VeyraType subjectType, bool allowBinding)
    {
        string? typeName = null;
        string memberName = pattern.Name;
        var dot = pattern.Name.LastIndexOf('.');
        if (dot > 0)
        {
            typeName = pattern.Name[..dot];
            memberName = pattern.Name[(dot + 1)..];
        }

        if (typeName is null)
        {
            // Unqualified constant: enum member of the subject type.
            if (subjectType is EnumType enumType)
            {
                var member = enumType.Symbol.FindMember(memberName);
                if (member is not null)
                    return new ResolvedPattern { Kind = PatternKind.ConstantEnum, Enum = enumType.Symbol, EnumMember = member };
            }
            if (subjectType is ExternalType external)
            {
                if (_nativeEnums.TryGetValue(external.DisplayName, out var nativeEnum))
                {
                    var nativeMember = nativeEnum.Members.FirstOrDefault(m => m.Name == memberName);
                    if (nativeMember is not null)
                    {
                        return new ResolvedPattern
                        {
                            Kind = PatternKind.ConstantNativeEnum,
                            ExternalType = external,
                            ExternalMemberName = nativeMember.Name,
                            DeclaringTypeCsName = nativeEnum.Name,
                        };
                    }
                }
                else
                {
                    var info = _metadata.FindTypeByCSharpName(external);
                    if (info is { IsEnum: true })
                    {
                        var field = _metadata.FindFields(info, memberName, staticOnly: true).FirstOrDefault(f => f.IsEnumMember);
                        if (field is not null)
                        {
                            return new ResolvedPattern
                            {
                                Kind = PatternKind.ConstantExternal,
                                ExternalType = external,
                                DeclaringTypeCsName = field.DeclaringType.CSharpName,
                                ExternalMemberName = field.CSharpName,
                            };
                        }
                    }
                }
            }
        }
        else
        {
            var enumType = ResolveEnumTypeByName(typeName);
            if (enumType is not null)
            {
                var (symbol, native, externalInfo) = enumType.Value;
                if (symbol is not null)
                {
                    if (subjectType is EnumType st && !ReferenceEquals(st.Symbol, symbol))
                    {
                        Error("VEY3069", $"Pattern type '{symbol.Name}' does not match subject type '{subjectType.DisplayName}'.", pattern.Span);
                        return new ResolvedPattern { Kind = PatternKind.Wildcard };
                    }
                    var member = symbol.FindMember(memberName);
                    if (member is null)
                    {
                        Error("VEY3064", $"Enum '{symbol.Name}' has no member '{memberName}'.", pattern.NameSpan);
                        return new ResolvedPattern { Kind = PatternKind.Wildcard };
                    }
                    return new ResolvedPattern { Kind = PatternKind.ConstantEnum, Enum = symbol, EnumMember = member };
                }
                if (native is not null)
                {
                    var member = native.Members.FirstOrDefault(m => m.Name == memberName);
                    if (member is null)
                    {
                        Error("VEY3064", $"Enum '{native.Name}' has no member '{memberName}'.", pattern.NameSpan);
                        return new ResolvedPattern { Kind = PatternKind.Wildcard };
                    }
                    return new ResolvedPattern
                    {
                        Kind = PatternKind.ConstantNativeEnum,
                        ExternalType = new ExternalType(native.Name, native.Name, isValueType: true),
                        ExternalMemberName = member.Name,
                        DeclaringTypeCsName = native.Name,
                    };
                }
                if (externalInfo is not null)
                {
                    if (subjectType is ExternalType st && st.CSharpName != externalInfo.CSharpName)
                    {
                        Error("VEY3069", $"Pattern type '{externalInfo.DisplayName}' does not match subject type '{subjectType.DisplayName}'.", pattern.Span);
                        return new ResolvedPattern { Kind = PatternKind.Wildcard };
                    }
                    var field = _metadata.FindFields(externalInfo, memberName, staticOnly: true).FirstOrDefault(f => f.IsEnumMember);
                    if (field is null)
                    {
                        Error("VEY3064", $"Enum '{externalInfo.DisplayName}' has no member '{memberName}'.", pattern.NameSpan);
                        return new ResolvedPattern { Kind = PatternKind.Wildcard };
                    }
                    return new ResolvedPattern
                    {
                        Kind = PatternKind.ConstantExternal,
                        ExternalType = externalInfo.ToVeyraType(),
                        DeclaringTypeCsName = field.DeclaringType.CSharpName,
                        ExternalMemberName = field.CSharpName,
                    };
                }
            }
            else
            {
                var resolvedType = ResolveDottedTypeForDiagnostics(typeName);
                if (resolvedType is null)
                {
                    Error("VEY3064", $"Unknown type or constant '{typeName}' in pattern.", pattern.Span);
                }
                else
                {
                    Error("VEY3064", $"'{typeName}' is not an enum type and has no constant member '{memberName}'.", pattern.Span);
                }
                return new ResolvedPattern { Kind = PatternKind.Wildcard };
            }
        }

        if (allowBinding && pattern.IsSimple)
        {
            var binding = DeclareLocal(pattern.Name, subjectType, isConst: true, VariableScopeKind.Block, pattern.NameSpan);
            if (binding is not null)
            {
                binding.IsCapturedByLambda = false;
                return new ResolvedPattern { Kind = PatternKind.Binding, BindingType = subjectType, Binding = binding };
            }
            return new ResolvedPattern { Kind = PatternKind.Wildcard };
        }

        Error("VEY3064", $"'{pattern.Name}' is not a constant that can be used in a pattern.", pattern.NameSpan);
        return new ResolvedPattern { Kind = PatternKind.Wildcard };
    }

    private (EnumSymbol? Symbol, NativeEnum? Native, ExternalTypeInfo? External)? ResolveEnumTypeByName(string name)
    {
        var dot = name.LastIndexOf('.');
        var simple = dot >= 0 ? name[(dot + 1)..] : name;
        if (_types.TryGetValue(simple, out var symbol) && symbol is EnumSymbol enumSymbol)
            return (enumSymbol, null, null);
        if (_nativeEnums.TryGetValue(simple, out var native))
            return (null, native, null);
        var info = _metadata.FindType(name, _namespaces);
        if (info is { IsEnum: true }) return (null, null, info);
        return null;
    }

    private TypeSymbol? ResolveDottedTypeForDiagnostics(string name)
    {
        var simple = name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
        return _types.TryGetValue(simple, out var symbol) ? symbol : null;
    }
}
