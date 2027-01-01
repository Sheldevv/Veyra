using Veyra.Core;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;
using Veyra.Semantics;

namespace Veyra.IR;

/// <summary>Lowers a semantically checked program into the canonical IR.</summary>
public sealed class IrBuilder
{
    private readonly CompilationUnit _unit;
    private readonly SemanticModel _model;
    private HashSet<VariableSymbol> _hoisted = new();

    private IrBuilder(CompilationUnit unit, SemanticModel model)
    {
        _unit = unit;
        _model = model;
    }

    public static IrModule Lower(CompilationUnit unit, SemanticModel model, string? moduleName = null, bool emitEntryPoint = true)
    {
        var builder = new IrBuilder(unit, model);
        return builder.Build(moduleName ?? "Program", emitEntryPoint);
    }

    private IrModule Build(string moduleName, bool emitEntryPoint)
    {
        var module = new IrModule { Name = moduleName, UsesStd = _model.UsesStd, EmitEntryPoint = emitEntryPoint };
        module.Namespaces.AddRange(_model.DotNetNamespaces);

        foreach (var nativeImport in _model.NativeImports)
        {
            module.NativeImports.Add(new IrNativeImport
            {
                Header = nativeImport.Header,
                ClassName = nativeImport.ClassName,
                LibraryName = nativeImport.LibraryName,
            });
        }

        foreach (var enumSymbol in _model.Enums)
        {
            var irEnum = new IrEnum { Name = enumSymbol.CSharpTypeName, UnderlyingType = enumSymbol.UnderlyingType };
            foreach (var member in enumSymbol.Members) irEnum.Members.Add((member.Name, member.Value));
            module.Enums.Add(irEnum);
        }

        var overridden = CollectOverriddenMethods();
        foreach (var cls in _model.Classes) module.Classes.Add(LowerClass(cls, overridden));
        foreach (var st in _model.Structs) module.Structs.Add(LowerStruct(st, overridden));
        foreach (var fn in _model.Functions) module.Functions.Add(LowerFunction(fn, overridden, null));
        foreach (var global in _model.Globals) module.Globals.Add(LowerGlobal(global, emitEntryPoint));

        foreach (var statement in _unit.TopLevelStatements)
        {
            if (statement is VariableDeclarationStatement decl)
            {
                if (_model.Declarations.TryGetValue(decl, out var declared) && declared is VariableSymbol { IsGlobal: true } global)
                {
                    // Top-level variables keep program order: their initializers run as statements in Main.
                    if (emitEntryPoint && decl.Initializer is not null)
                    {
                        module.MainStatements.Add(new IrExpressionStatement
                        {
                            Expression = new IrAssignment
                            {
                                Target = new IrName { Name = global.Name, Kind = IrNameKind.Global, Type = global.Type },
                                Value = LowerExpression(decl.Initializer),
                                Type = global.Type,
                            },
                        });
                    }
                    continue;
                }
                if (_model.ImplicitAssignments.TryGetValue(decl, out var existing))
                {
                    module.MainStatements.Add(LowerImplicitAssignmentStatement(decl, existing));
                    continue;
                }
            }
            module.MainStatements.Add(LowerStatement(statement));
        }
        // A program with no executable top-level statements runs its zero-parameter 'main' function.
        if (emitEntryPoint && !_unit.TopLevelStatements.Any(s => s is not VariableDeclarationStatement))
        {
            var main = _model.Functions.FirstOrDefault(f =>
                !f.IsMethod && f.Name == "main" && f.Parameters.Count == 0 && !f.IsNative && f.BuiltinKind == BuiltinFunctionKind.None);
            if (main is not null)
            {
                module.MainStatements.Add(new IrExpressionStatement
                {
                    Expression = new IrCall
                    {
                        Kind = CallKind.UserFunction,
                        Function = main,
                        Type = main.ReturnType == PrimitiveType.Void || main.ReturnType is ErrorType ? PrimitiveType.Void : main.ReturnType,
                    },
                });
            }
        }
        return module;
    }

    private HashSet<FunctionSymbol> CollectOverriddenMethods()
    {
        var overridden = new HashSet<FunctionSymbol>();
        foreach (var cls in _model.Classes)
        {
            foreach (var method in cls.Methods)
            {
                if (!method.IsOverride) continue;
                for (var current = cls.BaseClass; current is not null; current = current.BaseClass)
                {
                    var baseMethod = current.Methods.FirstOrDefault(m => m.Name == method.Name &&
                        m.Parameters.Count == method.Parameters.Count &&
                        m.Parameters.Zip(method.Parameters).All(p => p.First.Type.Equals(p.Second.Type)));
                    if (baseMethod is not null)
                    {
                        overridden.Add(baseMethod);
                        break;
                    }
                }
            }
        }
        return overridden;
    }

    // -----------------------------------------------------------------------
    // Declarations
    // -----------------------------------------------------------------------

    private IrClass LowerClass(ClassSymbol cls, HashSet<FunctionSymbol> overridden)
    {
        var ir = new IrClass
        {
            Name = cls.CSharpTypeName,
            BaseClassName = cls.BaseClass?.CSharpTypeName,
            ExternalBaseCsName = cls.ExternalBase?.CSharpName,
        };
        foreach (var field in cls.Fields)
        {
            ir.Fields.Add(new IrField
            {
                Name = field.Name,
                Type = field.Type,
                Initializer = field.Initializer is not null ? LowerExpression(field.Initializer) : null,
                IsConst = field.IsConst,
                IsStatic = field.IsStatic,
                IsConstructorParameter = field.IsConstructorParameter,
            });
        }
        foreach (var parameter in cls.ConstructorParameters)
            ir.ConstructorParameters.Add(new IrParameter { Name = parameter.Name, Type = parameter.Type });
        foreach (var field in cls.ConstructorFields) ir.ConstructorFieldNames.Add(field.Name);
        foreach (var argument in cls.BaseArguments) ir.BaseArguments.Add(LowerExpression(argument));
        foreach (var method in cls.Methods) ir.Methods.Add(LowerFunction(method, overridden, cls.Name));
        return ir;
    }

    private IrStruct LowerStruct(StructSymbol st, HashSet<FunctionSymbol> overridden)
    {
        var ir = new IrStruct { Name = st.CSharpTypeName };
        foreach (var field in st.Fields)
            ir.Fields.Add(new IrField { Name = field.Name, Type = field.Type, IsConst = field.IsConst, IsStatic = field.IsStatic });
        foreach (var method in st.Methods) ir.Methods.Add(LowerFunction(method, overridden, st.Name));
        return ir;
    }

    private IrGlobal LowerGlobal(VariableSymbol symbol, bool emitEntryPoint)
    {
        var initializer = symbol.Declaration?.Initializer;
        return new IrGlobal
        {
            Name = symbol.Name,
            Type = symbol.Type,
            Initializer = initializer is not null ? LowerExpression(initializer) : null,
            IsConst = symbol.IsConst,
            DeferInitialization = emitEntryPoint && initializer is not null,
        };
    }

    private IrFunction LowerFunction(FunctionSymbol fn, HashSet<FunctionSymbol> overridden, string? ownerTypeName)
    {
        var ir = new IrFunction
        {
            Name = fn.IsMethod ? fn.Name : fn.CSharpName,
            ReturnType = fn.ReturnType,
            IsMethod = fn.IsMethod,
            IsStatic = fn.IsStatic,
            IsOverride = fn.IsOverride,
            IsVirtual = !fn.IsStatic && overridden.Contains(fn),
            OwnerTypeName = ownerTypeName,
        };
        foreach (var parameter in fn.Parameters)
            ir.Parameters.Add(new IrParameter { Name = parameter.Name, Type = parameter.Type, IsVariadic = parameter.IsVariadic });

        _model.HoistedLocals.TryGetValue(fn, out var hoisted);
        if (hoisted is not null)
        {
            foreach (var local in hoisted)
                ir.HoistedDeclarations.Add(new IrVarDecl { Name = local.Name, Type = local.Type, IsHoisted = true });
        }

        var saved = _hoisted;
        _hoisted = hoisted is not null ? new HashSet<VariableSymbol>(hoisted) : new HashSet<VariableSymbol>();
        var declaration = fn.Declaration;
        if (declaration?.BlockBody is not null)
        {
            ir.Body = LowerBlock(declaration.BlockBody);
        }
        else if (declaration?.ExpressionBody is not null)
        {
            ir.ExpressionBody = LowerExpression(declaration.ExpressionBody);
        }
        _hoisted = saved;
        return ir;
    }

    // -----------------------------------------------------------------------
    // Statements
    // -----------------------------------------------------------------------

    private IrBlock LowerBlock(BlockStatement block)
    {
        var ir = new IrBlock();
        foreach (var statement in block.Statements) ir.Statements.Add(LowerStatement(statement));
        return ir;
    }

    private IrStatement LowerImplicitAssignmentStatement(VariableDeclarationStatement decl, Symbol target)
    {
        var targetName = NameForSymbol(target);
        var targetType = TypeForSymbol(target);
        targetName.Type = targetType;
        var value = decl.Initializer is not null ? LowerExpression(decl.Initializer) : new IrLiteral { Kind = LiteralKind.Null, Value = null, Type = targetType };
        return new IrExpressionStatement
        {
            Expression = new IrAssignment
            {
                Target = targetName,
                Value = value,
                Operator = AssignmentOperator.Assign,
                Kind = AssignmentKind.Simple,
                PromotedType = targetType,
                Type = targetType,
            },
        };
    }

    private IrStatement LowerStatement(Statement statement)
    {
        switch (statement)
        {
            case BlockStatement block:
                return LowerBlock(block);
            case VariableDeclarationStatement decl:
                return LowerVariableDeclaration(decl);
            case ExpressionStatement expressionStatement:
                return new IrExpressionStatement { Expression = LowerExpression(expressionStatement.Expression) };
            case ReturnStatement returnStatement:
                return new IrReturn { Value = returnStatement.Value is not null ? LowerExpression(returnStatement.Value) : null };
            case IfStatement ifStatement:
                return new IrIf
                {
                    Condition = LowerExpression(ifStatement.Condition),
                    Then = LowerStatement(ifStatement.Then),
                    Else = ifStatement.Else is not null ? LowerStatement(ifStatement.Else) : null,
                };
            case WhileStatement whileStatement:
                return new IrWhile { Condition = LowerExpression(whileStatement.Condition), Body = LowerStatement(whileStatement.Body) };
            case LoopStatement loopStatement:
                return new IrLoop { Body = LowerStatement(loopStatement.Body) };
            case ForInStatement forIn:
                return LowerForIn(forIn);
            case BreakStatement:
                return new IrBreak();
            case ContinueStatement:
                return new IrContinue();
            case SwitchStatement switchStatement:
                return LowerSwitch(switchStatement);
            case TryStatement tryStatement:
                return LowerTry(tryStatement);
            case ThrowStatement throwStatement:
                return new IrThrow { Value = LowerExpression(throwStatement.Value) };
            default:
                return new IrBlock();
        }
    }

    private IrStatement LowerVariableDeclaration(VariableDeclarationStatement decl)
    {
        if (_model.ImplicitAssignments.TryGetValue(decl, out var target))
            return LowerImplicitAssignmentStatement(decl, target);

        if (_model.Declarations.TryGetValue(decl, out var declared) && declared is VariableSymbol variable)
        {
            if (_hoisted.Contains(variable))
            {
                if (decl.Initializer is null) return new IrBlock();
                var targetName = new IrName { Name = variable.Name, Kind = IrNameKind.Local, Type = variable.Type };
                return new IrExpressionStatement
                {
                    Expression = new IrAssignment
                    {
                        Target = targetName,
                        Value = LowerExpression(decl.Initializer),
                        Operator = AssignmentOperator.Assign,
                        Kind = AssignmentKind.Simple,
                        PromotedType = variable.Type,
                        Type = variable.Type,
                    },
                };
            }
            return new IrVarDecl
            {
                Name = variable.Name,
                Type = variable.Type,
                IsConst = variable.IsConst,
                Initializer = decl.Initializer is not null ? LowerExpression(decl.Initializer) : null,
            };
        }
        return new IrBlock();
    }

    private IrForEach LowerForIn(ForInStatement forIn)
    {
        var resolved = _model.Iterations.TryGetValue(forIn, out var iteration)
            ? iteration
            : new ResolvedIteration { ElementType = PrimitiveType.Dynamic, SourceElementType = PrimitiveType.Dynamic };
        var symbol = _model.Symbols.TryGetValue(forIn, out var s) ? s as VariableSymbol : null;
        var conversion = _model.ForLoopElementConversions.TryGetValue(forIn, out var c) ? c : Conversion.None;
        return new IrForEach
        {
            VariableName = symbol?.Name ?? forIn.VariableName,
            VariableType = symbol?.Type ?? resolved.ElementType,
            SourceElementType = resolved.SourceElementType,
            ElementConversion = conversion,
            Iterable = LowerExpression(forIn.Iterable),
            Body = LowerStatement(forIn.Body),
        };
    }

    private IrSwitch LowerSwitch(SwitchStatement statement)
    {
        var subject = LowerExpression(statement.Subject);
        var subjectType = _model.TypeOf(statement.Subject);
        var ir = new IrSwitch { Subject = subject };
        foreach (var switchCase in statement.Cases)
        {
            var irCase = new IrSwitchCase();
            if (switchCase.Pattern is null || switchCase.Pattern is WildcardPattern)
            {
                irCase.IsDefault = true;
            }
            else
            {
                irCase.Pattern = LowerPattern(switchCase.Pattern, subjectType);
            }
            foreach (var inner in switchCase.Statements) irCase.Body.Statements.Add(LowerStatement(inner));
            ir.Cases.Add(irCase);
        }
        return ir;
    }

    private IrTry LowerTry(TryStatement statement)
    {
        var ir = new IrTry { Block = LowerBlock(statement.TryBlock) };
        foreach (var clause in statement.Catches)
        {
            ir.Catches.Add(new IrCatch
            {
                Type = _model.CatchTypes.TryGetValue(clause, out var type) ? type : new ExternalType("global::System.Exception", "Exception", false),
                VariableName = string.IsNullOrEmpty(clause.VariableName) ? null : clause.VariableName,
                Body = LowerBlock(clause.Body),
            });
        }
        if (statement.FinallyBlock is not null) ir.Finally = LowerBlock(statement.FinallyBlock);
        return ir;
    }

    // -----------------------------------------------------------------------
    // Expressions
    // -----------------------------------------------------------------------

    private IrExpression LowerExpression(Expression expression)
    {
        var node = LowerExpressionCore(expression);
        node.Type = _model.TypeOf(expression);
        if (_model.Conversions.TryGetValue(expression, out var conversion) && !conversion.IsIdentity)
        {
            if (conversion.Kind == ConversionKind.LiteralNumeric && conversion.TargetType?.Kind == TypeKind.Decimal && TryGetDecimalLiteral(expression, out var decimalLiteral))
                return new IrLiteral { Kind = LiteralKind.Decimal, Value = decimalLiteral, Type = PrimitiveType.Decimal };
            return new IrConvert
            {
                Kind = conversion.Kind,
                Operand = node,
                Type = conversion.TargetType ?? node.Type,
            };
        }
        return node;
    }

    private static bool TryGetDecimalLiteral(Expression expression, out decimal value)
    {
        value = 0m;
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Decimal } lit when lit.Value is decimal d:
                value = d;
                return true;
            case LiteralExpression { Kind: LiteralKind.Int } lit when lit.Value is long l:
                value = l;
                return true;
            case LiteralExpression { Kind: LiteralKind.Float } lit when lit.RawText is { Length: > 0 } raw:
                return decimal.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
            case UnaryExpression { Operator: UnaryOperator.Negate } unary when TryGetDecimalLiteral(unary.Operand, out var inner):
                value = -inner;
                return true;
            case UnaryExpression { Operator: UnaryOperator.Plus } unary when TryGetDecimalLiteral(unary.Operand, out var positive):
                value = positive;
                return true;
            default:
                return false;
        }
    }

    private IrExpression LowerTarget(Expression expression)
    {
        var node = LowerExpressionCore(expression);
        node.Type = _model.TypeOf(expression);
        return node;
    }

    private IrExpression LowerReceiverExpression(Expression target)
    {
        if (target is SelfExpression)
            return new IrThis { Type = _model.TypeOf(target) };
        if (target is SuperExpression)
            return new IrSuper { Type = _model.TypeOf(target) };
        return LowerExpression(target);
    }

    private IrExpression LowerExpressionCore(Expression expression)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                return new IrLiteral { Kind = literal.Kind, Value = literal.Value };
            case InterpolatedStringExpression interpolated:
            {
                var node = new IrInterpolatedString();
                foreach (var part in interpolated.Parts)
                {
                    if (part.Text is not null) node.Parts.Add(new IrInterpolatedPart { Text = part.Text });
                    else if (part.Expression is not null) node.Parts.Add(new IrInterpolatedPart { Expression = LowerExpression(part.Expression) });
                }
                return node;
            }
            case IdentifierExpression identifier:
                return LowerIdentifier(identifier);
            case SelfExpression:
                return new IrThis();
            case SuperExpression:
                return new IrSuper();
            case UnaryExpression unary:
                return LowerUnary(unary);
            case BinaryExpression binary:
                return LowerBinary(binary);
            case RangeExpression range:
            {
                var rangeCall = new IrCall { Kind = CallKind.Range, RangeInclusive = range.Inclusive };
                rangeCall.Arguments.Add(LowerExpression(range.Start));
                rangeCall.Arguments.Add(LowerExpression(range.End));
                return rangeCall;
            }
            case AssignmentExpression assignment:
                return LowerAssignment(assignment);
            case ConditionalExpression conditional:
                return new IrConditional
                {
                    Condition = LowerExpression(conditional.Condition),
                    WhenTrue = LowerExpression(conditional.WhenTrue),
                    WhenFalse = LowerExpression(conditional.WhenFalse),
                };
            case CallExpression call:
                return LowerCall(call);
            case MemberAccessExpression member:
                return LowerMemberAccess(member);
            case IndexExpression index:
                return new IrIndex { Target = LowerExpression(index.Target), Index = LowerExpression(index.Index) };
            case NewExpression newExpression:
                return LowerNew(newExpression);
            case ListLiteralExpression listLiteral:
            {
                var node = new IrListLiteral();
                foreach (var element in listLiteral.Elements) node.Elements.Add(LowerExpression(element));
                return node;
            }
            case SetLiteralExpression setLiteral:
            {
                var node = new IrListLiteral();
                foreach (var element in setLiteral.Elements) node.Elements.Add(LowerExpression(element));
                return node;
            }
            case DictLiteralExpression dictLiteral:
            {
                var node = new IrDictLiteral();
                foreach (var entry in dictLiteral.Entries) node.Entries.Add((entry.Key, LowerExpression(entry.Value)));
                return node;
            }
            case LambdaExpression lambda:
                return LowerLambda(lambda);
            case MatchExpression match:
                return LowerMatch(match);
            default:
                return new IrLiteral { Kind = LiteralKind.Null, Value = null };
        }
    }

    private IrExpression LowerIdentifier(IdentifierExpression identifier)
    {
        if (_model.IdentifierMembers.TryGetValue(identifier, out var externalMember) &&
            externalMember.DeclaringTypeCsName is { Length: > 0 } declaringType &&
            externalMember.CsMemberName is { Length: > 0 } memberName)
        {
            return new IrMemberAccess
            {
                StaticTypeName = declaringType,
                MemberName = memberName,
                Type = externalMember.Type,
            };
        }
        if (_model.Symbols.TryGetValue(identifier, out var symbol))
        {
            if (symbol is FieldSymbol { IsStatic: true, Owner: not null } staticField)
            {
                return new IrMemberAccess
                {
                    StaticTypeName = staticField.Owner!.CSharpTypeName,
                    MemberName = staticField.Name,
                    Type = staticField.Type,
                };
            }
            return NameForSymbol(symbol, identifier.Name);
        }
        return new IrName { Name = identifier.Name, Kind = IrNameKind.Local };
    }

    private static IrName NameForSymbol(Symbol symbol, string? fallbackName = null)
    {
        var name = fallbackName ?? symbol.Name;
        return symbol switch
        {
            VariableSymbol variable => new IrName
            {
                Name = name,
                Kind = variable.IsGlobal ? IrNameKind.Global : variable.IsParameter ? IrNameKind.Parameter : IrNameKind.Local,
            },
            ParameterSymbol => new IrName { Name = name, Kind = IrNameKind.Parameter },
            FieldSymbol => new IrName { Name = name, Kind = IrNameKind.Field },
            _ => new IrName { Name = name, Kind = IrNameKind.Local },
        };
    }

    private static VeyraType TypeForSymbol(Symbol symbol) => symbol switch
    {
        VariableSymbol v => v.Type,
        ParameterSymbol p => p.Type,
        FieldSymbol f => f.Type,
        _ => PrimitiveType.Dynamic,
    };

    private IrExpression LowerUnary(UnaryExpression unary)
    {
        if (unary.Operator is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement or UnaryOperator.PostIncrement or UnaryOperator.PostDecrement)
        {
            var info = _model.Increments.TryGetValue(unary, out var increment)
                ? increment
                : new ResolvedAssignment { Kind = AssignmentKind.NumericCompound, PromotedType = _model.TypeOf(unary.Operand) };
            return new IrIncrement
            {
                Target = LowerTarget(unary.Operand),
                IsIncrement = unary.Operator is UnaryOperator.PreIncrement or UnaryOperator.PostIncrement,
                IsPrefix = unary.Operator is UnaryOperator.PreIncrement or UnaryOperator.PreDecrement,
                Kind = info.Kind,
                PromotedType = info.PromotedType,
                RuntimeMethod = info.RuntimeMethod,
            };
        }
        return new IrUnary { Operator = unary.Operator, Operand = LowerExpression(unary.Operand) };
    }

    private IrBinary LowerBinary(BinaryExpression binary)
    {
        var info = _model.Binaries.TryGetValue(binary, out var resolved)
            ? resolved
            : new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = _model.TypeOf(binary) };
        return new IrBinary
        {
            Operator = binary.Operator,
            Left = LowerExpression(binary.Left),
            Right = LowerExpression(binary.Right),
            Kind = info.Kind,
            RuntimeMethod = info.RuntimeMethod,
            NegateResult = info.NegateResult,
            LeftFormatString = info.LeftFormatString,
            RightFormatString = info.RightFormatString,
        };
    }

    private IrAssignment LowerAssignment(AssignmentExpression assignment)
    {
        var info = _model.Assignments.TryGetValue(assignment, out var resolved)
            ? resolved
            : new ResolvedAssignment { Kind = AssignmentKind.Simple, PromotedType = _model.TypeOf(assignment.Target) };
        var target = LowerTarget(assignment.Target);
        var value = LowerExpression(assignment.Value);
        return new IrAssignment
        {
            Target = target,
            Value = value,
            Operator = assignment.Operator,
            Kind = info.Kind,
            PromotedType = info.PromotedType,
            RuntimeMethod = info.RuntimeMethod,
            FormatValue = info.Kind == AssignmentKind.StringConcatCompound && value.Type.Kind != TypeKind.String,
        };
    }

    private IrExpression LowerMemberAccess(MemberAccessExpression member)
    {
        if (!_model.Members.TryGetValue(member, out var resolved))
            return new IrMemberAccess { Target = LowerExpression(member.Target), MemberName = member.MemberName };
        switch (resolved.Kind)
        {
            case MemberKind.ClassField:
            case MemberKind.StructField:
                return new IrMemberAccess
                {
                    Target = LowerReceiverExpression(member.Target),
                    MemberName = resolved.Field?.Name ?? member.MemberName,
                };
            case MemberKind.DictKey:
                return new IrIndex
                {
                    Target = LowerExpression(member.Target),
                    Index = new IrLiteral { Value = member.MemberName, Kind = LiteralKind.String, Type = PrimitiveType.String },
                };
            case MemberKind.CollectionLength:
            case MemberKind.FixedArrayLength:
                return new IrMemberAccess { Target = LowerExpression(member.Target), MemberName = "length", IsLength = true };
            case MemberKind.EnumMember:
                return new IrMemberAccess { StaticTypeName = resolved.Enum?.Name, MemberName = resolved.EnumMember?.Name ?? member.MemberName };
            case MemberKind.NativeEnumMember:
                return new IrMemberAccess { StaticTypeName = resolved.DeclaringTypeCsName, MemberName = resolved.CsMemberName ?? member.MemberName };
            case MemberKind.StaticExternalField:
            case MemberKind.StaticExternalProperty:
                return new IrMemberAccess { StaticTypeName = resolved.DeclaringTypeCsName, MemberName = resolved.CsMemberName ?? member.MemberName };
            case MemberKind.StaticField:
                return new IrMemberAccess { StaticTypeName = resolved.DeclaringTypeCsName, MemberName = resolved.Field?.Name ?? member.MemberName };
            case MemberKind.ExternalProperty:
            case MemberKind.ExternalField:
                return new IrMemberAccess { Target = LowerReceiverExpression(member.Target), MemberName = resolved.CsMemberName ?? member.MemberName };
            default:
                return new IrMemberAccess { Target = LowerExpression(member.Target), MemberName = member.MemberName };
        }
    }

    private IrExpression LowerNew(NewExpression expression)
    {
        var info = _model.Calls.TryGetValue(expression, out var resolved)
            ? resolved
            : new ResolvedCall { Kind = CallKind.Constructor, ResultType = _model.TypeOf(expression) };
        var node = new IrCall
        {
            Kind = info.Kind,
            ConstructedType = info.ConstructedType,
            DeclaringTypeCsName = info.DeclaringTypeCsName,
            MemberCsName = info.MemberCsName,
            Type = info.ResultType,
        };
        foreach (var argument in expression.Arguments) node.Arguments.Add(LowerExpression(argument));
        AppendStructFieldDefaults(node, info, expression.Arguments.Count);
        return node;
    }

    /// <summary>Fills omitted trailing struct constructor arguments with their declared field initializers.</summary>
    private void AppendStructFieldDefaults(IrCall node, ResolvedCall info, int explicitArguments)
    {
        if (info.Kind != CallKind.Constructor || info.ConstructedType is not StructSymbol structSymbol) return;
        var fields = structSymbol.Fields.Where(f => !f.IsStatic).ToList();
        for (var i = explicitArguments; i < fields.Count; i++)
        {
            var initializer = fields[i].Initializer;
            if (initializer is null) break;
            node.Arguments.Add(LowerExpression(initializer));
        }
    }

    private IrExpression LowerCall(CallExpression call)
    {
        var info = _model.Calls.TryGetValue(call, out var resolved)
            ? resolved
            : new ResolvedCall { Kind = CallKind.UserFunction, ResultType = _model.TypeOf(call) };
        var node = new IrCall
        {
            Kind = info.Kind,
            Function = info.Function,
            MemberCsName = info.MemberCsName,
            DeclaringTypeCsName = info.DeclaringTypeCsName,
            NativeClass = info.Function?.NativeClass,
            NativeEntryPoint = info.Function?.NativeEntryPoint,
            CollectionMethod = info.CollectionMethod,
            ConstructedType = info.ConstructedType,
            IsSuper = info.IsSuperCall,
            InputType = info.InputType,
            IsVariadic = info.IsVariadicCall,
            VariadicArgumentStart = info.VariadicArgumentStart,
            VariadicElementType = info.VariadicElementType,
            VariadicPassesList = info.VariadicPassesList,
        };

        switch (info.Kind)
        {
            case CallKind.UserMethod:
            case CallKind.ExternalInstance:
                if (info.IsSuperCall)
                {
                    node.Target = new IrSuper { Type = info.ReceiverType ?? PrimitiveType.Dynamic };
                }
                else if (info.Kind == CallKind.UserMethod && info.Function?.IsStatic == true && !string.IsNullOrEmpty(info.DeclaringTypeCsName))
                {
                    node.Target = new IrName { Name = info.DeclaringTypeCsName!, Kind = IrNameKind.Local, Type = PrimitiveType.Dynamic };
                }
                else if (!info.ImplicitSelf && call.Callee is MemberAccessExpression memberCallee)
                {
                    node.Target = LowerExpression(memberCallee.Target);
                }
                break;
            case CallKind.CollectionMethod:
                if (call.Callee is MemberAccessExpression collectionCallee)
                    node.Target = LowerExpression(collectionCallee.Target);
                break;
            case CallKind.DelegateInvoke:
                node.Target = LowerDelegateCallee(call, info);
                break;
        }

        if (info.Kind == CallKind.StdInput)
        {
            if (call.Arguments.Count > 0) node.Arguments.Add(LowerExpression(call.Arguments[0]));
        }
        else
        {
            foreach (var argument in call.Arguments) node.Arguments.Add(LowerExpression(argument));
        }
        AppendStructFieldDefaults(node, info, call.Arguments.Count);
        return node;
    }

    private IrExpression LowerDelegateCallee(CallExpression call, ResolvedCall info)
    {
        switch (call.Callee)
        {
            case IdentifierExpression identifier:
                return new IrName
                {
                    Name = identifier.Name,
                    Kind = _model.Symbols.TryGetValue(identifier, out var symbol)
                        ? NameForSymbol(symbol, identifier.Name).Kind
                        : IrNameKind.Local,
                    Type = _model.TypeOf(call.Callee),
                };
            case MemberAccessExpression member:
                return new IrMemberAccess
                {
                    Target = LowerExpression(member.Target),
                    MemberName = info.MemberCsName ?? member.MemberName,
                    Type = _model.TypeOf(call.Callee),
                };
            default:
                return LowerExpression(call.Callee);
        }
    }

    private IrLambda LowerLambda(LambdaExpression lambda)
    {
        var fnType = _model.TypeOf(lambda) as FunctionType
            ?? new FunctionType(Array.Empty<VeyraType>(), PrimitiveType.Void);
        var node = new IrLambda { ReturnType = fnType.ReturnType, Type = fnType };
        foreach (var parameter in lambda.Parameters)
        {
            var type = _model.LambdaParameters.TryGetValue(parameter, out var symbol)
                ? symbol.Type
                : PrimitiveType.Dynamic;
            node.Parameters.Add(new IrParameter { Name = parameter.Name, Type = type });
        }
        _model.LambdaHoistedLocals.TryGetValue(lambda, out var hoisted);
        if (hoisted is not null)
        {
            foreach (var local in hoisted)
                node.HoistedDeclarations.Add(new IrVarDecl { Name = local.Name, Type = local.Type, IsHoisted = true });
        }
        var saved = _hoisted;
        _hoisted = hoisted is not null ? new HashSet<VariableSymbol>(hoisted) : new HashSet<VariableSymbol>();
        if (lambda.BlockBody is not null)
        {
            node.Body = LowerBlock(lambda.BlockBody);
        }
        else if (lambda.ExpressionBody is not null)
        {
            var body = LowerExpression(lambda.ExpressionBody);
            if (fnType.ReturnType == PrimitiveType.Void)
                node.Body.Statements.Add(new IrExpressionStatement { Expression = body });
            else
                node.Body.Statements.Add(new IrReturn { Value = body });
        }
        _hoisted = saved;
        return node;
    }

    private IrMatch LowerMatch(MatchExpression match)
    {
        var subject = LowerExpression(match.Subject);
        var subjectType = _model.TypeOf(match.Subject);
        var node = new IrMatch { Subject = subject, Type = _model.TypeOf(match) };
        foreach (var arm in match.Arms)
        {
            node.Arms.Add(new IrMatchArm
            {
                Pattern = LowerPattern(arm.Pattern, subjectType),
                Body = LowerExpression(arm.Body),
            });
        }
        return node;
    }

    private IrPattern LowerPattern(Pattern pattern, VeyraType subjectType)
    {
        var resolved = _model.Patterns.TryGetValue(pattern, out var info)
            ? info
            : new ResolvedPattern { Kind = PatternKind.Wildcard };
        switch (resolved.Kind)
        {
            case PatternKind.Literal:
                return new IrPattern
                {
                    Kind = PatternKind.Literal,
                    Literal = pattern is LiteralPattern literalPattern ? LowerExpression(literalPattern.Literal) : null,
                };
            case PatternKind.ConstantEnum:
                return new IrPattern
                {
                    Kind = PatternKind.ConstantEnum,
                    EnumName = resolved.Enum?.Name,
                    MemberName = resolved.EnumMember?.Name,
                };
            case PatternKind.ConstantExternal:
                return new IrPattern
                {
                    Kind = PatternKind.ConstantExternal,
                    DeclaringTypeCsName = resolved.DeclaringTypeCsName,
                    MemberName = resolved.ExternalMemberName,
                };
            case PatternKind.ConstantNativeEnum:
                return new IrPattern
                {
                    Kind = PatternKind.ConstantNativeEnum,
                    DeclaringTypeCsName = resolved.DeclaringTypeCsName,
                    EnumName = resolved.ExternalType?.DisplayName,
                    MemberName = resolved.ExternalMemberName,
                };
            case PatternKind.Binding:
                return new IrPattern
                {
                    Kind = PatternKind.Binding,
                    BindingName = resolved.Binding?.Name,
                    BindingType = resolved.BindingType ?? subjectType,
                };
            default:
                return new IrPattern { Kind = PatternKind.Wildcard };
        }
    }
}
