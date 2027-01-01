using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;

namespace Veyra.Semantics;

public sealed partial class SemanticAnalyzer
{
    private VeyraType CheckExpression(Expression expression, VeyraType? expected)
    {
        var type = CheckExpressionCore(expression, expected);
        _model.Types[expression] = type;
        return type;
    }

    private VeyraType CheckExpressionCore(Expression expression, VeyraType? expected)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                return CheckLiteral(literal);
            case InterpolatedStringExpression interpolated:
                foreach (var part in interpolated.Parts)
                {
                    if (part.Expression is not null) CheckExpression(part.Expression, null);
                }
                return PrimitiveType.String;
            case IdentifierExpression identifier:
                return CheckIdentifier(identifier);
            case SelfExpression:
                return CheckSelf(expression);
            case SuperExpression:
                return CheckSuper(expression);
            case UnaryExpression unary:
                return CheckUnary(unary);
            case BinaryExpression binary:
                return CheckBinary(binary);
            case AssignmentExpression assignment:
                return CheckAssignment(assignment);
            case ConditionalExpression conditional:
                return CheckConditional(conditional, expected);
            case CallExpression call:
                return CheckCall(call, expected);
            case RangeExpression range:
                return CheckRangeExpression(range);
            case MemberAccessExpression member:
                return CheckMemberAccess(member);
            case IndexExpression index:
                return CheckIndex(index);
            case NewExpression newExpression:
                return CheckNew(newExpression);
            case ListLiteralExpression listLiteral:
                return CheckListLiteral(listLiteral, expected);
            case SetLiteralExpression setLiteral:
                return CheckSetLiteral(setLiteral, expected);
            case DictLiteralExpression dictLiteral:
                return CheckDictLiteral(dictLiteral, expected);
            case LambdaExpression lambda:
                return CheckLambda(lambda, expected as FunctionType);
            case MatchExpression match:
                return CheckMatch(match, expected);
            default:
                Error("VEY3100", $"Unsupported expression kind '{expression.GetType().Name}'.", expression.Span);
                return ErrorType.Instance;
        }
    }

    // -----------------------------------------------------------------------
    // Literals and simple identifiers
    // -----------------------------------------------------------------------

    private VeyraType CheckLiteral(LiteralExpression literal) => literal.Kind switch
    {
        LiteralKind.Int => PrimitiveType.Int,
        LiteralKind.Float => PrimitiveType.Double,
        LiteralKind.Decimal => PrimitiveType.Decimal,
        LiteralKind.String => PrimitiveType.String,
        LiteralKind.Bool => PrimitiveType.Bool,
        LiteralKind.Char => PrimitiveType.Char,
        LiteralKind.Null => PrimitiveType.Null,
        _ => PrimitiveType.Dynamic,
    };

    private VeyraType CheckIdentifier(IdentifierExpression identifier)
    {
        var symbol = LookupValueSymbol(identifier.Name);
        if (symbol is not null)
        {
            if (!CheckAccessible(symbol, identifier.Span)) return ErrorType.Instance;
            _model.Symbols[identifier] = symbol;
            return TypeOfSymbol(symbol);
        }
        if (TryResolveUsingStaticValue(identifier.Name, identifier.Span, out var usingMember))
        {
            if (usingMember is null) return ErrorType.Instance;
            _model.IdentifierMembers[identifier] = usingMember;
            return usingMember.Type;
        }
        if (TryResolveVeyraTypeSymbol(identifier.Name, identifier.Span, out var typeSymbol))
        {
            if (typeSymbol is null) return ErrorType.Instance;
            Error("VEY3076", $"'{identifier.Name}' is a type, not a value.", identifier.Span);
            return ErrorType.Instance;
        }
        if (_nativeStructs.ContainsKey(identifier.Name) || _nativeEnums.ContainsKey(identifier.Name))
        {
            Error("VEY3076", $"'{identifier.Name}' is a type, not a value.", identifier.Span);
            return ErrorType.Instance;
        }
        if (HasContext && CurrentContext.IsStatic && CurrentContext.OwnerType is { } staticOwner &&
            staticOwner.AllFields().Any(f => f.Name == identifier.Name && !f.IsStatic))
        {
            Error("VEY3082", $"'{identifier.Name}' is an instance member of '{staticOwner.Name}' and cannot be used in a static context. Create a value or make the member static.", identifier.Span);
            return ErrorType.Instance;
        }
        Error("VEY3075", $"Unknown identifier '{identifier.Name}'.", identifier.Span);
        return ErrorType.Instance;
    }

    private VeyraType CheckSelf(SyntaxNode expression)
    {
        if (!HasContext || CurrentContext.OwnerType is null)
        {
            Error("VEY3077", "'self' can only be used inside a class or struct method or initializer.", expression.Span);
            return ErrorType.Instance;
        }
        if (CurrentContext.IsStatic)
        {
            Error("VEY3082", "'self' cannot be used in a static method or static initializer. Static members have no instance.", expression.Span);
            return ErrorType.Instance;
        }
        return CurrentContext.OwnerType.Type;
    }

    private VeyraType CheckSuper(SyntaxNode expression)
    {
        if (!HasContext || CurrentContext.OwnerClass is null)
        {
            Error("VEY3078", "'super' can only be used inside a class method.", expression.Span);
            return ErrorType.Instance;
        }
        if (CurrentContext.IsStatic)
        {
            Error("VEY3082", "'super' cannot be used in a static method or static initializer.", expression.Span);
            return ErrorType.Instance;
        }
        var cls = CurrentContext.OwnerClass;
        if (cls.BaseClass is not null) return cls.BaseClass.Type;
        if (cls.ExternalBase is not null) return cls.ExternalBase;
        Error("VEY3078", $"'super' cannot be used in class '{cls.Name}' because it has no base class.", expression.Span);
        return ErrorType.Instance;
    }

    // -----------------------------------------------------------------------
    // Unary and binary operators
    // -----------------------------------------------------------------------

    private VeyraType CheckUnary(UnaryExpression unary)
    {
        switch (unary.Operator)
        {
            case UnaryOperator.PreIncrement:
            case UnaryOperator.PreDecrement:
            case UnaryOperator.PostIncrement:
            case UnaryOperator.PostDecrement:
                return CheckIncrement(unary);
        }

        var operandType = CheckExpression(unary.Operand, null);
        if (operandType is ErrorType) return ErrorType.Instance;

        switch (unary.Operator)
        {
            case UnaryOperator.Not:
                if (operandType == PrimitiveType.Bool) return PrimitiveType.Bool;
                if (operandType.Kind == TypeKind.Dynamic) return PrimitiveType.Bool;
                if (TryGetBooleanLikeConversion(operandType, out var boolConversion))
                {
                    _model.Conversions[unary.Operand] = boolConversion;
                    return PrimitiveType.Bool;
                }
                Error("VEY3079", $"Operator '!' cannot be applied to a value of type '{operandType.DisplayName}'.", unary.Span);
                return ErrorType.Instance;
            case UnaryOperator.Negate:
                if (operandType.Kind == TypeKind.Dynamic) return PrimitiveType.Dynamic;
                if (operandType.IsNumeric)
                {
                    if (operandType.Kind == TypeKind.ULong)
                    {
                        Error("VEY3079", "Cannot negate a value of type 'ulong'.", unary.Span);
                        return ErrorType.Instance;
                    }
                    return PromoteUnary(operandType);
                }
                Error("VEY3079", $"Operator '-' cannot be applied to a value of type '{operandType.DisplayName}'.", unary.Span);
                return ErrorType.Instance;
            case UnaryOperator.Plus:
                if (operandType.Kind == TypeKind.Dynamic) return PrimitiveType.Dynamic;
                if (operandType.IsNumeric) return PromoteUnary(operandType);
                Error("VEY3079", $"Operator '+' cannot be applied to a value of type '{operandType.DisplayName}'.", unary.Span);
                return ErrorType.Instance;
            case UnaryOperator.BitwiseNot:
                if (operandType.Kind == TypeKind.Dynamic) return PrimitiveType.Dynamic;
                if (operandType.IsInteger) return PromoteUnary(operandType);
                Error("VEY3079", $"Operator '~' cannot be applied to a value of type '{operandType.DisplayName}'.", unary.Span);
                return ErrorType.Instance;
            default:
                return ErrorType.Instance;
        }
    }

    private static VeyraType PromoteUnary(VeyraType type) => type.Kind switch
    {
        TypeKind.SByte or TypeKind.Byte or TypeKind.Short or TypeKind.UShort or TypeKind.Char => PrimitiveType.Int,
        TypeKind.UInt => PrimitiveType.Long,
        _ => type,
    };

    private VeyraType CheckIncrement(UnaryExpression unary)
    {
        var operandType = CheckExpression(unary.Operand, null);
        if (operandType is ErrorType) return ErrorType.Instance;
        if (!IsWritableTarget(unary.Operand, operandType, reportError: true))
            return operandType;
        var isIncrement = unary.Operator is UnaryOperator.PreIncrement or UnaryOperator.PostIncrement;
        if (operandType.Kind == TypeKind.Dynamic)
        {
            _model.Increments[unary] = new ResolvedAssignment
            {
                Kind = AssignmentKind.DynamicCompound,
                TargetType = operandType,
                PromotedType = operandType,
                RuntimeMethod = isIncrement ? "Add" : "Subtract",
            };
            return PrimitiveType.Dynamic;
        }
        if (!operandType.IsNumeric)
        {
            Error("VEY3079", $"Operator '{(isIncrement ? "++" : "--")}' cannot be applied to a value of type '{operandType.DisplayName}'.", unary.Span);
            return ErrorType.Instance;
        }
        if (operandType.Kind == TypeKind.ULong && !isIncrement)
        {
            // Decrement of ulong: computed in ulong with unchecked wrap; allowed.
        }
        var promoted = PromoteUnary(operandType);
        _model.Increments[unary] = new ResolvedAssignment
        {
            Kind = AssignmentKind.NumericCompound,
            TargetType = operandType,
            PromotedType = promoted,
            RuntimeMethod = isIncrement ? "Add" : "Subtract",
        };
        return operandType;
    }

    private bool IsWritableTarget(Expression target, VeyraType targetType, bool reportError)
    {
        switch (target)
        {
            case IdentifierExpression id:
            {
                var symbol = LookupValueSymbol(id.Name);
                if (symbol is VariableSymbol { IsConst: true } or FieldSymbol { IsConst: true })
                {
                    if (reportError) Error("VEY3005", $"Cannot assign to constant '{id.Name}'.", id.Span);
                    return false;
                }
                if (symbol is null) return false;
                return true;
            }
            case MemberAccessExpression member:
            {
                if (_model.Members.TryGetValue(member, out var resolved))
                {
                    if (!resolved.IsWritable)
                    {
                        if (reportError) Error("VEY3005", $"Member '{member.MemberName}' is read-only and cannot be assigned.", member.MemberSpan);
                        return false;
                    }
                    return true;
                }
                return false;
            }
            case IndexExpression:
                return targetType.Kind is TypeKind.List or TypeKind.FixedArray or TypeKind.Dict or TypeKind.Dynamic or TypeKind.Error;
            default:
                if (reportError) Error("VEY3091", "Invalid assignment target. Expected a variable, field or index expression.", target.Span);
                return false;
        }
    }

    private VeyraType CheckBinary(BinaryExpression binary)
    {
        var op = binary.Operator;
        if (op is BinaryOperator.And or BinaryOperator.Or)
        {
            var lt = CheckExpression(binary.Left, null);
            var rt = CheckExpression(binary.Right, null);
            if (lt is ErrorType || rt is ErrorType) return ErrorType.Instance;
            var opText = op == BinaryOperator.And ? "&&" : "||";
            var leftOk = lt == PrimitiveType.Bool || lt.Kind == TypeKind.Dynamic || TryGetBooleanLikeConversion(lt, out _);
            var rightOk = rt == PrimitiveType.Bool || rt.Kind == TypeKind.Dynamic || TryGetBooleanLikeConversion(rt, out _);
            if (!leftOk || !rightOk)
            {
                Error("VEY3080", $"Operator '{opText}' requires 'bool' operands, not '{lt.DisplayName}' and '{rt.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            }
            if (lt != PrimitiveType.Bool && lt.Kind != TypeKind.Dynamic && TryGetBooleanLikeConversion(lt, out var leftBool))
                _model.Conversions[binary.Left] = leftBool;
            if (rt != PrimitiveType.Bool && rt.Kind != TypeKind.Dynamic && TryGetBooleanLikeConversion(rt, out var rightBool))
                _model.Conversions[binary.Right] = rightBool;
            _model.Binaries[binary] = new ResolvedBinary
            {
                Kind = lt.Kind == TypeKind.Dynamic || rt.Kind == TypeKind.Dynamic ? BinaryKind.Dynamic : BinaryKind.Logical,
                ResultType = PrimitiveType.Bool,
            };
            return PrimitiveType.Bool;
        }

        var leftType = CheckExpression(binary.Left, null);
        var rightType = CheckExpression(binary.Right, null);
        if (leftType is ErrorType || rightType is ErrorType)
        {
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }

        // Null coalescing
        if (op == BinaryOperator.NullCoalesce)
        {
            if (leftType.Kind == TypeKind.Null)
            {
                _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.NullCoalesce, ResultType = rightType };
                return rightType;
            }
            if (leftType.Kind == TypeKind.Dynamic)
            {
                _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Coalesce" };
                return PrimitiveType.Dynamic;
            }
            if (!IsNullableTarget(leftType))
            {
                Error("VEY3081", $"Operator '??' cannot be applied to a non-nullable value of type '{leftType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            }
            var conv = ClassifyExpressionConversion(binary.Right, rightType, leftType);
            if (conv is null)
            {
                Error("VEY3004", $"Cannot convert right operand of '??' from '{rightType.DisplayName}' to '{leftType.DisplayName}'.", binary.Right.Span);
                return ErrorType.Instance;
            }
            if (!conv.Value.IsIdentity) _model.Conversions[binary.Right] = conv.Value;
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.NullCoalesce, ResultType = leftType };
            return leftType;
        }

        // Dynamic dispatch
        if (leftType.Kind == TypeKind.Dynamic || rightType.Kind == TypeKind.Dynamic)
        {
            var resolved = ResolveDynamicBinary(binary, op);
            _model.Binaries[binary] = resolved;
            return resolved.ResultType;
        }

        switch (op)
        {
            case BinaryOperator.Power:
                return CheckPowerArithmetic(binary, leftType, rightType);
            case BinaryOperator.Add:
                if (leftType.Kind == TypeKind.String || rightType.Kind == TypeKind.String)
                {
                    _model.Binaries[binary] = new ResolvedBinary
                    {
                        Kind = BinaryKind.StringConcat,
                        ResultType = PrimitiveType.String,
                        LeftFormatString = leftType.Kind != TypeKind.String,
                        RightFormatString = rightType.Kind != TypeKind.String,
                    };
                    return PrimitiveType.String;
                }
                return CheckNumericArithmetic(binary, leftType, rightType, op);
            case BinaryOperator.Subtract:
            case BinaryOperator.Multiply:
            case BinaryOperator.Divide:
            case BinaryOperator.Modulo:
                return CheckNumericArithmetic(binary, leftType, rightType, op);
            case BinaryOperator.Less:
            case BinaryOperator.LessOrEqual:
            case BinaryOperator.Greater:
            case BinaryOperator.GreaterOrEqual:
                if (leftType.IsNumeric && rightType.IsNumeric)
                {
                    if (!TryPromoteNumeric(leftType, rightType, out var comparisonType))
                    {
                        Error("VEY3080", $"Operator '{OperatorText(op)}' cannot be applied to operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                        return ErrorType.Instance;
                    }
                    RecordNumericBinaryConversions(binary.Left, leftType, binary.Right, rightType, comparisonType);
                    _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Comparison, ResultType = PrimitiveType.Bool };
                    return PrimitiveType.Bool;
                }
                if (leftType.Kind == TypeKind.String && rightType.Kind == TypeKind.String)
                {
                    _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.StringComparison, ResultType = PrimitiveType.Bool };
                    return PrimitiveType.Bool;
                }
                Error("VEY3080", $"Operator '{OperatorText(op)}' cannot be applied to operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            case BinaryOperator.Equal:
            case BinaryOperator.NotEqual:
                return CheckEquality(binary, leftType, rightType);
            case BinaryOperator.BitAnd:
            case BinaryOperator.BitOr:
            case BinaryOperator.Xor:
                if (leftType.IsInteger && rightType.IsInteger && TryPromoteNumeric(leftType, rightType, out var bitResult))
                {
                    _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Bitwise, ResultType = bitResult };
                    return bitResult;
                }
                Error("VEY3080", $"Operator '{OperatorText(op)}' requires integer operands, not '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            case BinaryOperator.ShiftLeft:
            case BinaryOperator.ShiftRight:
                if (leftType.IsInteger && rightType.IsInteger)
                {
                    var promotedLeft = PromoteUnary(leftType);
                    _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Bitwise, ResultType = promotedLeft };
                    return promotedLeft;
                }
                Error("VEY3080", $"Operator '{OperatorText(op)}' requires integer operands, not '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            default:
                Error("VEY3080", $"Unsupported binary operator '{op}'.", binary.OperatorSpan);
                return ErrorType.Instance;
        }
    }

    private VeyraType CheckNumericArithmetic(BinaryExpression binary, VeyraType leftType, VeyraType rightType, BinaryOperator op)
    {
        if (leftType.IsNumeric && rightType.IsNumeric)
        {
            if (!TryPromoteNumeric(leftType, rightType, out var result))
            {
                Error("VEY3080", $"Operator '{OperatorText(op)}' cannot be applied to operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            }
            RecordNumericBinaryConversions(binary.Left, leftType, binary.Right, rightType, result);
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Numeric, ResultType = result };
            return result;
        }
        Error("VEY3080", $"Operator '{OperatorText(op)}' cannot be applied to operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
        return ErrorType.Instance;
    }

    private VeyraType CheckPowerArithmetic(BinaryExpression binary, VeyraType leftType, VeyraType rightType)
    {
        if (!leftType.IsNumeric || !rightType.IsNumeric)
        {
            Error("VEY3080", $"Operator '**' requires numeric operands, not '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
            return ErrorType.Instance;
        }
        VeyraType result;
        if (leftType.Kind == TypeKind.Number || rightType.Kind == TypeKind.Number)
        {
            result = PrimitiveType.Number;
        }
        else if (leftType.Kind == TypeKind.Decimal || rightType.Kind == TypeKind.Decimal)
        {
            var other = leftType.Kind == TypeKind.Decimal ? rightType : leftType;
            if (other.Kind is TypeKind.Double or TypeKind.Float)
            {
                Error("VEY3080", $"Operator '**' cannot combine decimal with '{other.DisplayName}'. Convert the value explicitly with decimal(...) or double(...).", binary.OperatorSpan);
                return ErrorType.Instance;
            }
            result = PrimitiveType.Decimal;
        }
        else if (leftType.Kind is TypeKind.Double or TypeKind.Float || rightType.Kind is TypeKind.Double or TypeKind.Float)
        {
            result = PrimitiveType.Double;
        }
        else
        {
            // Integer ** integer preserves exact integral results while it fits in Int64 and
            // falls back to double on overflow; the tagged number type carries both cases.
            result = PrimitiveType.Number;
        }
        RecordNumericBinaryConversions(binary.Left, leftType, binary.Right, rightType, result);
        _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Numeric, ResultType = result };
        return result;
    }

    private void RecordNumericBinaryConversions(Expression leftExpr, VeyraType leftType, Expression rightExpr, VeyraType rightType, VeyraType result)
    {
        if (!leftType.IsNumeric || !rightType.IsNumeric) return;
        RecordNumericConversion(leftExpr, leftType, result);
        RecordNumericConversion(rightExpr, rightType, result);
    }

    private void RecordNumericConversion(Expression expression, VeyraType from, VeyraType to)
    {
        if (from.Equals(to) || !from.IsNumeric || !to.IsNumeric) return;
        if (_model.Conversions.ContainsKey(expression)) return;
        var conversion = ClassifyExpressionConversion(expression, from, to);
        if (conversion is not null && !conversion.Value.IsIdentity)
            _model.Conversions[expression] = conversion.Value;
    }

    private VeyraType CheckRangeExpression(RangeExpression range)
    {
        var startType = CheckExpression(range.Start, null);
        var endType = CheckExpression(range.End, null);
        if (startType is ErrorType || endType is ErrorType) return RangeType.Instance;
        if (!startType.IsInteger)
            Error("VEY3116", $"Range start must be an integer, not '{startType.DisplayName}'.", range.Start.Span);
        if (!endType.IsInteger)
            Error("VEY3117", $"Range end must be an integer, not '{endType.DisplayName}'.", range.End.Span);
        return RangeType.Instance;
    }

    private VeyraType CheckEquality(BinaryExpression binary, VeyraType leftType, VeyraType rightType)
    {
        var opText = OperatorText(binary.Operator);
        var negate = binary.Operator == BinaryOperator.NotEqual;

        if (leftType.Kind == TypeKind.Null && rightType.Kind == TypeKind.Null)
        {
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.ConstantTrue, ResultType = PrimitiveType.Bool, NegateResult = negate };
            return PrimitiveType.Bool;
        }
        if (leftType.Kind == TypeKind.Null)
        {
            if (IsNullableTarget(rightType) || rightType is StructType or EnumType)
            {
                _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Equality, ResultType = PrimitiveType.Bool, NegateResult = negate };
                return PrimitiveType.Bool;
            }
            Error("VEY3080", $"Cannot compare 'null' with a value of type '{rightType.DisplayName}'.", binary.OperatorSpan);
            return ErrorType.Instance;
        }
        if (rightType.Kind == TypeKind.Null)
        {
            if (IsNullableTarget(leftType) || leftType is StructType or EnumType)
            {
                _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Equality, ResultType = PrimitiveType.Bool, NegateResult = negate };
                return PrimitiveType.Bool;
            }
            Error("VEY3080", $"Cannot compare a value of type '{leftType.DisplayName}' with 'null'.", binary.OperatorSpan);
            return ErrorType.Instance;
        }

        if (leftType.IsNumeric && rightType.IsNumeric)
        {
            if (!TryPromoteNumeric(leftType, rightType, out var equalityType))
            {
                Error("VEY3080", $"Operator '{opText}' cannot be applied to operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
                return ErrorType.Instance;
            }
            RecordNumericBinaryConversions(binary.Left, leftType, binary.Right, rightType, equalityType);
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Equality, ResultType = PrimitiveType.Bool, NegateResult = negate };
            return PrimitiveType.Bool;
        }
        if (leftType.Equals(rightType))
        {
            var kind = BinaryKind.Equality;
            switch (leftType)
            {
                case StructType:
                    kind = BinaryKind.StructEquality;
                    break;
                case EnumType:
                    kind = BinaryKind.EnumEquality;
                    break;
                case FixedArrayType or ListType or SetType or DictType or FunctionType:
                    // Reference equality on collection/function objects.
                    kind = BinaryKind.Equality;
                    break;
            }
            _model.Binaries[binary] = new ResolvedBinary { Kind = kind, ResultType = PrimitiveType.Bool, NegateResult = negate };
            return PrimitiveType.Bool;
        }
        var leftToRight = TryImplicitConversion(leftType, rightType);
        var rightToLeft = TryImplicitConversion(rightType, leftType);
        if (leftToRight is not null || rightToLeft is not null)
        {
            // Compare boolean-like external values in Veyra's canonical bool type.
            if (leftType != PrimitiveType.Bool && leftToRight is { Kind: ConversionKind.ExternalToBool or ConversionKind.BooleanTrueOperator })
                _model.Conversions[binary.Left] = leftToRight.Value;
            else if (rightType != PrimitiveType.Bool && rightToLeft is { Kind: ConversionKind.ExternalToBool or ConversionKind.BooleanTrueOperator })
                _model.Conversions[binary.Right] = rightToLeft.Value;
            _model.Binaries[binary] = new ResolvedBinary { Kind = BinaryKind.Equality, ResultType = PrimitiveType.Bool, NegateResult = negate };
            return PrimitiveType.Bool;
        }
        Error("VEY3080", $"Operator '{opText}' cannot compare operands of type '{leftType.DisplayName}' and '{rightType.DisplayName}'.", binary.OperatorSpan);
        return ErrorType.Instance;
    }

    private ResolvedBinary ResolveDynamicBinary(BinaryExpression binary, BinaryOperator op)
    {
        switch (op)
        {
            case BinaryOperator.Add: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Add" };
            case BinaryOperator.Subtract: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Subtract" };
            case BinaryOperator.Multiply: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Multiply" };
            case BinaryOperator.Divide: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Divide" };
            case BinaryOperator.Modulo: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Modulo" };
            case BinaryOperator.Equal: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Equal" };
            case BinaryOperator.NotEqual: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Equal", NegateResult = true };
            case BinaryOperator.Less: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Compare", NegateResult = false, LeftFormatString = false };
            case BinaryOperator.LessOrEqual: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Compare|le" };
            case BinaryOperator.Greater: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Compare|gt" };
            case BinaryOperator.GreaterOrEqual: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Bool, RuntimeMethod = "Compare|ge" };
            case BinaryOperator.NullCoalesce: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Coalesce" };
            case BinaryOperator.BitAnd: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "BitAnd" };
            case BinaryOperator.BitOr: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "BitOr" };
            case BinaryOperator.Xor: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "Xor" };
            case BinaryOperator.ShiftLeft: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "ShiftLeft" };
            case BinaryOperator.ShiftRight: return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = PrimitiveType.Dynamic, RuntimeMethod = "ShiftRight" };
            default:
                Error("VEY3080", $"Operator '{OperatorText(op)}' is not supported on dynamic values.", binary.OperatorSpan);
                return new ResolvedBinary { Kind = BinaryKind.Dynamic, ResultType = ErrorType.Instance, RuntimeMethod = "Add" };
        }
    }

    private static string OperatorText(BinaryOperator op) => op switch
    {
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.Multiply => "*",
        BinaryOperator.Divide => "/",
        BinaryOperator.Modulo => "%",
        BinaryOperator.Equal => "==",
        BinaryOperator.NotEqual => "!=",
        BinaryOperator.Less => "<",
        BinaryOperator.LessOrEqual => "<=",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterOrEqual => ">=",
        BinaryOperator.And => "&&",
        BinaryOperator.Or => "||",
        BinaryOperator.BitAnd => "&",
        BinaryOperator.BitOr => "|",
        BinaryOperator.Xor => "^",
        BinaryOperator.ShiftLeft => "<<",
        BinaryOperator.ShiftRight => ">>",
        BinaryOperator.NullCoalesce => "??",
        _ => op.ToString(),
    };

    // -----------------------------------------------------------------------
    // Member access and indexing
    // -----------------------------------------------------------------------

    private bool TryGetDottedName(Expression expression, out string name)
    {
        switch (expression)
        {
            case IdentifierExpression id:
                name = id.Name;
                return true;
            case MemberAccessExpression ma:
                if (TryGetDottedName(ma.Target, out var left))
                {
                    name = left + "." + ma.MemberName;
                    return true;
                }
                break;
        }
        name = "";
        return false;
    }

    private TypeTarget? TryResolveTypeTarget(Expression target)
    {
        if (!TryGetDottedName(target, out var name)) return null;
        var firstDot = name.IndexOf('.');
        var first = firstDot < 0 ? name : name[..firstDot];
        if (LookupValueSymbol(first) is not null) return null;

        if (TryResolveStdModuleType(name, target.Span, out var stdModuleInfo))
        {
            if (stdModuleInfo is null) return new TypeTarget { IsError = true };
            return new TypeTarget { External = stdModuleInfo };
        }

        if (TryResolveVeyraTypeSymbol(name, target.Span, out var symbol))
        {
            if (symbol is null) return new TypeTarget { IsError = true };
            if (symbol is EnumSymbol enumSymbol) return new TypeTarget { Symbol = enumSymbol };
            return new TypeTarget { Symbol = symbol };
        }

        if (firstDot < 0)
        {
            if (_nativeEnums.TryGetValue(name, out var nativeEnum)) return new TypeTarget { NativeEnum = nativeEnum };
            if (_nativeStructs.TryGetValue(name, out var nativeStruct)) return new TypeTarget { NativeStruct = nativeStruct };
            if (_builtinExceptions.TryGetValue(name, out var alias))
            {
                var aliasExternal = new ExternalType(alias.Clr, alias.Display, isValueType: false);
                var aliasInfo = _metadata.FindTypeByCSharpName(aliasExternal);
                return new TypeTarget { External = aliasInfo, ExternalType = aliasExternal };
            }
        }

        if (TryResolveExternalType(name, target.Span, out var info))
        {
            if (info is null) return new TypeTarget { IsError = true };
            return new TypeTarget { External = info };
        }

        // Runtime-provided asset API is always available without an import.
        if (firstDot < 0 && (name == "Assets" || name == "VeyraRuntime" || name == "Std"))
        {
            var runtimeInfo = _metadata.FindType(name, new[] { "Veyra.Runtime" });
            if (runtimeInfo is not null) return new TypeTarget { External = runtimeInfo };
        }
        return null;
    }

    private sealed class TypeTarget
    {
        public bool IsError { get; init; }
        public TypeSymbol? Symbol { get; init; }
        public NativeEnum? NativeEnum { get; init; }
        public NativeStruct? NativeStruct { get; init; }
        public ExternalTypeInfo? External { get; init; }
        public ExternalType? ExternalType { get; init; }
    }

    private bool TryResolveUsingStaticValue(string name, SourceSpan span, out ResolvedMember? member)
    {
        member = null;
        var stdMatches = new List<(string Module, ExternalMemberInfo Member)>();
        foreach (var module in _usingStdModules)
        {
            var info = _metadata.FindType(StandardLibrary.MetadataTypeName(module), Array.Empty<string>());
            if (info is null) continue;
            foreach (var property in _metadata.FindProperties(info, name, staticOnly: true))
                stdMatches.Add((module, property));
            if (!stdMatches.Any(m => m.Module == module))
            {
                foreach (var field in _metadata.FindFields(info, name, staticOnly: true))
                    stdMatches.Add((module, field));
            }
        }
        if (stdMatches.Count > 0)
        {
            var distinctStd = stdMatches.GroupBy(m => m.Module + "|" + m.Member.DeclaringType.CSharpName + "|" + m.Member.CSharpName).Select(g => g.First()).ToList();
            if (distinctStd.Count > 1)
            {
                var modules = string.Join(" and ", distinctStd.Select(m => $"'std.{m.Module}.{m.Member.CSharpName}'"));
                Error("VEY3120", $"Constant '{name}' is ambiguous between {modules}. Use a qualified name.", span);
                return true;
            }
            var chosen = distinctStd[0];
            member = CreateStaticExternalMember(chosen.Member);
            return true;
        }

        var dotnetMatches = new List<ExternalMemberInfo>();
        foreach (var ns in _usingDotNetNamespaces)
        {
            foreach (var type in _metadata.FindTypesInNamespace(ns))
            {
                var properties = _metadata.FindProperties(type, name, staticOnly: true);
                if (properties.Count > 0)
                {
                    dotnetMatches.AddRange(properties);
                    continue;
                }
                dotnetMatches.AddRange(_metadata.FindFields(type, name, staticOnly: true));
            }
        }
        if (dotnetMatches.Count > 0)
        {
            var distinctDotNet = dotnetMatches.GroupBy(m => m.DeclaringType.CSharpName + "|" + m.CSharpName).Select(g => g.First()).ToList();
            if (distinctDotNet.Count > 1)
            {
                var owners = string.Join(" and ", distinctDotNet.Select(m => $"'{m.DeclaringType.DisplayName}.{m.CSharpName}'"));
                Error("VEY3120", $"Member '{name}' is ambiguous between {owners}. Use a qualified name.", span);
                return true;
            }
            member = CreateStaticExternalMember(distinctDotNet[0]);
            return true;
        }
        return false;
    }

    private static ResolvedMember CreateStaticExternalMember(ExternalMemberInfo info) => new()
    {
        Kind = info.IsField ? MemberKind.StaticExternalField : MemberKind.StaticExternalProperty,
        CsMemberName = info.CSharpName,
        DeclaringTypeCsName = info.DeclaringType.CSharpName,
        Type = info.Type,
        IsStatic = true,
        IsWritable = false,
    };

    private VeyraType CheckMemberAccess(MemberAccessExpression member)
    {
        // Static access through a type or enum name.
        var typeTarget = TryResolveTypeTarget(member.Target);
        if (typeTarget is not null)
        {
            if (typeTarget.IsError) return ErrorType.Instance;
            return CheckTypeTargetMemberAccess(member, typeTarget);
        }

        var targetType = CheckExpression(member.Target, null);
        if (targetType is ErrorType) return ErrorType.Instance;

        switch (targetType)
        {
            case ClassType cls:
            {
                var field = cls.Symbol.FindField(member.MemberName);
                if (field is not null)
                {
                    if (field.IsStatic)
                    {
                        Error("VEY3082", $"Static member '{member.MemberName}' must be accessed through the type name: {(field.Owner ?? cls.Symbol).Name}.{member.MemberName}.", member.MemberSpan);
                        return ErrorType.Instance;
                    }
                    if (!TryAddAccessibleField(member, field)) return ErrorType.Instance;
                    _model.Members[member] = new ResolvedMember
                    {
                        Kind = MemberKind.ClassField,
                        Field = field,
                        Type = field.Type,
                        IsWritable = !field.IsConst,
                    };
                    return field.Type;
                }
                if (CurrentContextSafe?.OwnerType is ClassSymbol && cls.Symbol.Methods.Any(m => m.Name == member.MemberName))
                {
                    Error("VEY3084", $"'{member.MemberName}' is a method. Call it with parentheses: {member.MemberName}(...).", member.MemberSpan);
                    return ErrorType.Instance;
                }
                var external = TryResolveExternalInstanceMember(cls.Symbol, member.MemberName);
                if (external is not null)
                {
                    _model.Members[member] = external;
                    return external.Type;
                }
                Error("VEY3084", $"Type '{cls.Symbol.Name}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case StructType st:
            {
                var field = st.Symbol.FindField(member.MemberName);
                if (field is not null)
                {
                    if (field.IsStatic)
                    {
                        Error("VEY3082", $"Static member '{member.MemberName}' must be accessed through the type name: {st.Symbol.Name}.{member.MemberName}.", member.MemberSpan);
                        return ErrorType.Instance;
                    }
                    if (!TryAddAccessibleField(member, field)) return ErrorType.Instance;
                    _model.Members[member] = new ResolvedMember
                    {
                        Kind = MemberKind.StructField,
                        Field = field,
                        Type = field.Type,
                        IsWritable = !field.IsConst,
                    };
                    return field.Type;
                }
                Error("VEY3084", $"Struct '{st.Symbol.Name}' has no field '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case DictType dict:
            {
                if (member.MemberName == "length")
                {
                    _model.Members[member] = new ResolvedMember { Kind = MemberKind.CollectionLength, Type = PrimitiveType.Int };
                    return PrimitiveType.Int;
                }
                _model.Members[member] = new ResolvedMember { Kind = MemberKind.DictKey, Type = dict.ValueType, IsWritable = true };
                return dict.ValueType;
            }
            case ListType:
            case SetType:
            {
                if (member.MemberName == "length")
                {
                    _model.Members[member] = new ResolvedMember { Kind = MemberKind.CollectionLength, Type = PrimitiveType.Int };
                    return PrimitiveType.Int;
                }
                Error("VEY3084", $"Type '{targetType.DisplayName}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case FixedArrayType:
            {
                if (member.MemberName == "length")
                {
                    _model.Members[member] = new ResolvedMember { Kind = MemberKind.FixedArrayLength, Type = PrimitiveType.Int };
                    return PrimitiveType.Int;
                }
                Error("VEY3084", $"Type '{targetType.DisplayName}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case PrimitiveType { Kind: TypeKind.String }:
            {
                if (member.MemberName == "length")
                {
                    _model.Members[member] = new ResolvedMember { Kind = MemberKind.CollectionLength, Type = PrimitiveType.Int };
                    return PrimitiveType.Int;
                }
                Error("VEY3084", $"Type 'string' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case PrimitiveType { Kind: TypeKind.Dynamic }:
            {
                if (member.MemberName == "length")
                {
                    _model.Members[member] = new ResolvedMember { Kind = MemberKind.CollectionLength, Type = PrimitiveType.Int };
                    return PrimitiveType.Int;
                }
                Error("VEY3085", $"Cannot access member '{member.MemberName}' on a dynamic value. Use string-keyed dictionaries for dynamic fields.", member.MemberSpan);
                return ErrorType.Instance;
            }
            case ExternalType externalType:
            {
                var resolved = ResolveExternalInstanceMemberByType(externalType, member.MemberName);
                if (resolved is null)
                {
                    Error("VEY3084", $"Type '{externalType.DisplayName}' has no member '{member.MemberName}'.", member.MemberSpan);
                    return ErrorType.Instance;
                }
                _model.Members[member] = resolved;
                return resolved.Type;
            }
            case EnumType:
                Error("VEY3084", $"Values of enum type '{targetType.DisplayName}' have no members. Use '{targetType.DisplayName}.Member'.", member.MemberSpan);
                return ErrorType.Instance;
            default:
                Error("VEY3084", $"Type '{targetType.DisplayName}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
        }
    }

    private FunctionContext? CurrentContextSafe => _contextStack.Count > 0 ? _contextStack.Peek() : null;

    private VeyraType CheckTypeTargetMemberAccess(MemberAccessExpression member, TypeTarget target)
    {
        if (target.IsError) return ErrorType.Instance;
        if (target.Symbol is EnumSymbol enumSymbol)
        {
            var enumMember = enumSymbol.FindMember(member.MemberName);
            if (enumMember is null)
            {
                Error("VEY3084", $"Enum '{enumSymbol.Name}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            _model.Members[member] = new ResolvedMember
            {
                Kind = MemberKind.EnumMember,
                Enum = enumSymbol,
                EnumMember = enumMember,
                Type = enumSymbol.Type,
                IsStatic = true,
            };
            return enumSymbol.Type;
        }
        if (target.NativeEnum is not null)
        {
            var nativeMember = target.NativeEnum.Members.FirstOrDefault(m => m.Name == member.MemberName);
            if (nativeMember is null)
            {
                Error("VEY3084", $"Enum '{target.NativeEnum.Name}' has no member '{member.MemberName}'.", member.MemberSpan);
                return ErrorType.Instance;
            }
            _model.Members[member] = new ResolvedMember
            {
                Kind = MemberKind.NativeEnumMember,
                CsMemberName = nativeMember.Name,
                DeclaringTypeCsName = target.NativeEnum.Name,
                Type = new ExternalType(target.NativeEnum.Name, target.NativeEnum.Name, isValueType: true),
                IsStatic = true,
            };
            return _model.Members[member].Type;
        }
        if (target.Symbol is ClassSymbol or StructSymbol)
        {
            return ResolveStaticTypeMemberAccess(member, target.Symbol);
        }
        if (target.Symbol is not null)
        {
            Error("VEY3084", $"Type '{target.Symbol.Name}' has no static member '{member.MemberName}'.", member.MemberSpan);
            return ErrorType.Instance;
        }
        if (target.External is { } info)
        {
            if (info.IsEnum)
            {
                var field = _metadata.FindFields(info, member.MemberName, staticOnly: true).FirstOrDefault(f => f.IsEnumMember);
                if (field is null)
                {
                    Error("VEY3084", $"Enum '{info.DisplayName}' has no member '{member.MemberName}'.", member.MemberSpan);
                    return ErrorType.Instance;
                }
                var resolved = new ResolvedMember
                {
                    Kind = MemberKind.StaticExternalField,
                    CsMemberName = field.CSharpName,
                    DeclaringTypeCsName = field.DeclaringType.CSharpName,
                    Type = field.Type,
                    IsStatic = true,
                    IsWritable = false,
                };
                _model.Members[member] = resolved;
                return resolved.Type;
            }
            var property = _metadata.FindProperties(info, member.MemberName, staticOnly: true).FirstOrDefault();
            if (property is not null)
            {
                var resolved = new ResolvedMember
                {
                    Kind = MemberKind.StaticExternalProperty,
                    CsMemberName = property.CSharpName,
                    DeclaringTypeCsName = property.DeclaringType.CSharpName,
                    Type = property.Type,
                    IsStatic = true,
                    IsWritable = property.IsWritable,
                };
                _model.Members[member] = resolved;
                return resolved.Type;
            }
            var extField = _metadata.FindFields(info, member.MemberName, staticOnly: true).FirstOrDefault();
            if (extField is not null)
            {
                var resolved = new ResolvedMember
                {
                    Kind = MemberKind.StaticExternalField,
                    CsMemberName = extField.CSharpName,
                    DeclaringTypeCsName = extField.DeclaringType.CSharpName,
                    Type = extField.Type,
                    IsStatic = true,
                    IsWritable = extField.IsWritable,
                };
                _model.Members[member] = resolved;
                return resolved.Type;
            }
            if (_metadata.FindMethods(info, member.MemberName, staticOnly: true).Any())
            {
                Error("VEY3084", $"'{info.DisplayName}.{member.MemberName}' is a method. Call it with parentheses: {member.MemberName}(...).", member.MemberSpan);
                return ErrorType.Instance;
            }
            Error("VEY3084", $"Type '{info.DisplayName}' has no static member '{member.MemberName}'.", member.MemberSpan);
            return ErrorType.Instance;
        }
        Error("VEY3084", $"'{member.MemberName}' cannot be resolved on a type name.", member.MemberSpan);
        return ErrorType.Instance;
    }

    private static FieldSymbol? FindStaticField(TypeSymbol owner, string name)
    {
        for (var current = owner as ClassSymbol; current is not null; current = current.BaseClass)
        {
            var field = current.Fields.FirstOrDefault(f => f.Name == name && f.IsStatic);
            if (field is not null) return field;
        }
        if (owner is StructSymbol st) return st.Fields.FirstOrDefault(f => f.Name == name && f.IsStatic);
        return null;
    }

    private VeyraType ResolveStaticTypeMemberAccess(MemberAccessExpression member, TypeSymbol owner)
    {
        var field = FindStaticField(owner, member.MemberName);
        if (field is not null)
        {
            if (!CheckAccessible(field, member.MemberSpan)) return ErrorType.Instance;
            _model.Members[member] = new ResolvedMember
            {
                Kind = MemberKind.StaticField,
                Field = field,
                Type = field.Type,
                IsStatic = true,
                IsWritable = !field.IsConst,
                DeclaringTypeCsName = (field.Owner ?? owner).CSharpTypeName,
            };
            return field.Type;
        }
        var methods = owner is ClassSymbol cls
            ? CollectClassMethods(cls, member.MemberName)
            : owner.Methods.Where(m => m.Name == member.MemberName).ToList();
        if (methods.Any(m => m.IsStatic))
        {
            Error("VEY3084", $"'{member.MemberName}' is a static method of '{owner.Name}'. Call it with parentheses: {owner.Name}.{member.MemberName}(...).", member.MemberSpan);
            return ErrorType.Instance;
        }
        if (methods.Count > 0 || owner.AllFields().Any(f => f.Name == member.MemberName && !f.IsStatic))
        {
            Error("VEY3082", $"'{member.MemberName}' is an instance member of '{owner.Name}' and cannot be accessed through the type name. Create a value first.", member.MemberSpan);
            return ErrorType.Instance;
        }
        Error("VEY3084", $"Type '{owner.Name}' has no static member '{member.MemberName}'.", member.MemberSpan);
        return ErrorType.Instance;
    }

    private ResolvedMember? TryResolveExternalInstanceMember(ClassSymbol cls, string name)
    {
        for (var current = cls; current is not null; current = current.BaseClass)
        {
            if (current.ExternalBase is not null)
            {
                var resolved = ResolveExternalInstanceMemberByType(current.ExternalBase, name);
                if (resolved is not null) return resolved;
            }
        }
        return null;
    }

    private ResolvedMember? ResolveExternalInstanceMemberByType(VeyraType externalType, string name)
    {
        if (externalType is not ExternalType external) return null;
        var info = _metadata.FindTypeByCSharpName(external);
        if (info is null) return null;
        var property = _metadata.FindProperties(info, name, staticOnly: false).FirstOrDefault();
        if (property is not null)
        {
            return new ResolvedMember
            {
                Kind = MemberKind.ExternalProperty,
                CsMemberName = property.CSharpName,
                DeclaringTypeCsName = property.DeclaringType.CSharpName,
                Type = property.Type,
                IsWritable = property.IsWritable,
            };
        }
        var field = _metadata.FindFields(info, name, staticOnly: false).FirstOrDefault();
        if (field is not null)
        {
            return new ResolvedMember
            {
                Kind = MemberKind.ExternalField,
                CsMemberName = field.CSharpName,
                DeclaringTypeCsName = field.DeclaringType.CSharpName,
                Type = field.Type,
                IsWritable = field.IsWritable,
            };
        }
        return null;
    }

    private bool CheckIndexExpression(IndexExpression index, out VeyraType elementType, bool record)
    {
        elementType = ErrorType.Instance;
        var targetType = CheckExpression(index.Target, null);
        var indexType = CheckExpression(index.Index, null);
        if (targetType is ErrorType || indexType is ErrorType)
        {
            elementType = ErrorType.Instance;
            return false;
        }
        switch (targetType)
        {
            case ListType list:
                if (!CheckIndexValue(index.Index, indexType, record, out _)) return false;
                elementType = list.ElementType;
                return true;
            case FixedArrayType array:
                if (!CheckIndexValue(index.Index, indexType, record, out var constant)) return false;
                if (constant is not null && array.HasKnownSize && (constant.Value < 0 || constant.Value >= array.Size))
                {
                    Error("VEY3087", $"Index {constant.Value} is out of range for array '{array.DisplayName}' with {array.Size} element(s).", index.Index.Span);
                    return false;
                }
                elementType = array.ElementType;
                return true;
            case DictType dict:
                if (indexType == PrimitiveType.String) { elementType = dict.ValueType; return true; }
                if (indexType.Kind == TypeKind.Dynamic) { elementType = dict.ValueType; return true; }
                Error("VEY3089", $"Dictionary keys must be strings, not '{indexType.DisplayName}'.", index.Index.Span);
                return false;
            case PrimitiveType { Kind: TypeKind.String }:
                if (!CheckIndexValue(index.Index, indexType, record, out _)) return false;
                elementType = PrimitiveType.Char;
                return true;
            case PrimitiveType { Kind: TypeKind.Dynamic }:
                elementType = PrimitiveType.Dynamic;
                return true;
            case SetType:
                Error("VEY3088", "Sets do not support indexing. Use 'contains' or iterate over the set.", index.Span);
                return false;
            case ExternalType external:
                Error("VEY3090", $"Indexing is not supported for values of type '{external.DisplayName}'.", index.Span);
                return false;
            default:
                Error("VEY3090", $"Type '{targetType.DisplayName}' does not support indexing.", index.Span);
                return false;
        }
    }

    private bool CheckIndexValue(Expression indexExpression, VeyraType indexType, bool record, out long? constant)
    {
        constant = null;
        if (indexType.Kind == TypeKind.Dynamic) return true;
        if (TryEvaluateIntConstant(indexExpression, out var value)) constant = value;
        var conversion = ClassifyExpressionConversion(indexExpression, indexType, PrimitiveType.Int);
        if (conversion is null)
        {
            Error("VEY3086", $"Index must be an integer, not '{indexType.DisplayName}'.", indexExpression.Span);
            return false;
        }
        if (!conversion.Value.IsIdentity && record) _model.Conversions[indexExpression] = conversion.Value;
        return true;
    }

    private VeyraType CheckIndex(IndexExpression index)
    {
        if (!CheckIndexExpression(index, out var elementType, record: true)) return elementType;
        return elementType;
    }

    // -----------------------------------------------------------------------
    // Assignments
    // -----------------------------------------------------------------------

    private VeyraType CheckAssignment(AssignmentExpression assignment)
    {
        var targetType = CheckExpression(assignment.Target, null);
        if (targetType is ErrorType)
        {
            CheckExpression(assignment.Value, null);
            return ErrorType.Instance;
        }
        if (!IsWritableTarget(assignment.Target, targetType, reportError: true))
        {
            CheckExpression(assignment.Value, null);
            return targetType;
        }
        // Dict key reads on a dict variable are writable; other member/index writability is validated by IsWritableTarget.

        if (assignment.Operator == AssignmentOperator.Assign)
        {
            CheckAssignable(assignment.Value, targetType, out _);
            _model.Assignments[assignment] = new ResolvedAssignment { Kind = AssignmentKind.Simple, TargetType = targetType, PromotedType = targetType };
            return targetType;
        }

        var valueType = CheckExpression(assignment.Value, null);
        if (valueType is ErrorType)
        {
            _model.Assignments[assignment] = new ResolvedAssignment { Kind = AssignmentKind.Simple, TargetType = targetType, PromotedType = targetType };
            return targetType;
        }

        var opName = assignment.Operator switch
        {
            AssignmentOperator.AddAssign => "Add",
            AssignmentOperator.SubtractAssign => "Subtract",
            AssignmentOperator.MultiplyAssign => "Multiply",
            AssignmentOperator.DivideAssign => "Divide",
            AssignmentOperator.ModuloAssign => "Modulo",
            AssignmentOperator.BitAndAssign => "BitAnd",
            AssignmentOperator.BitOrAssign => "BitOr",
            AssignmentOperator.XorAssign => "Xor",
            AssignmentOperator.ShiftLeftAssign => "ShiftLeft",
            AssignmentOperator.ShiftRightAssign => "ShiftRight",
            _ => "Add",
        };
        var arithmeticOp = assignment.Operator switch
        {
            AssignmentOperator.AddAssign => BinaryOperator.Add,
            AssignmentOperator.SubtractAssign => BinaryOperator.Subtract,
            AssignmentOperator.MultiplyAssign => BinaryOperator.Multiply,
            AssignmentOperator.DivideAssign => BinaryOperator.Divide,
            AssignmentOperator.ModuloAssign => BinaryOperator.Modulo,
            AssignmentOperator.BitAndAssign => BinaryOperator.BitAnd,
            AssignmentOperator.BitOrAssign => BinaryOperator.BitOr,
            AssignmentOperator.XorAssign => BinaryOperator.Xor,
            AssignmentOperator.ShiftLeftAssign => BinaryOperator.ShiftLeft,
            _ => BinaryOperator.ShiftRight,
        };

        if (targetType.Kind == TypeKind.Dynamic)
        {
            _model.Assignments[assignment] = new ResolvedAssignment
            {
                Kind = AssignmentKind.DynamicCompound,
                TargetType = targetType,
                PromotedType = PrimitiveType.Dynamic,
                RuntimeMethod = opName,
            };
            return targetType;
        }

        if (assignment.Operator == AssignmentOperator.AddAssign && targetType.Kind == TypeKind.String)
        {
            if (valueType == PrimitiveType.Void)
            {
                Error("VEY3080", "Cannot append a void expression to a string.", assignment.Value.Span);
            }
            _model.Assignments[assignment] = new ResolvedAssignment
            {
                Kind = AssignmentKind.StringConcatCompound,
                TargetType = targetType,
                PromotedType = targetType,
            };
            return targetType;
        }

        var isBitwise = arithmeticOp is BinaryOperator.BitAnd or BinaryOperator.BitOr or BinaryOperator.Xor;
        var isShift = arithmeticOp is BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight;
        if (isBitwise || isShift)
        {
            if (!targetType.IsInteger || !valueType.IsInteger)
            {
                Error("VEY3080", $"Operator '{OperatorText(arithmeticOp)}=' requires integer operands, not '{targetType.DisplayName}' and '{valueType.DisplayName}'.", assignment.OperatorSpan);
            }
            else if (isShift)
            {
                _model.Assignments[assignment] = new ResolvedAssignment
                {
                    Kind = AssignmentKind.NumericCompound,
                    TargetType = targetType,
                    PromotedType = PromoteUnary(targetType),
                };
            }
            else if (!TryPromoteNumeric(targetType, valueType, out var bitPromoted))
            {
                Error("VEY3080", $"Operator '{OperatorText(arithmeticOp)}=' cannot be applied to '{targetType.DisplayName}' and '{valueType.DisplayName}'.", assignment.OperatorSpan);
            }
            else
            {
                _model.Assignments[assignment] = new ResolvedAssignment
                {
                    Kind = AssignmentKind.NumericCompound,
                    TargetType = targetType,
                    PromotedType = bitPromoted,
                };
            }
            return targetType;
        }

        if (targetType.IsNumeric)
        {
            if (!valueType.IsNumeric)
            {
                Error("VEY3080", $"Operator '{OperatorText(arithmeticOp)}=' cannot be applied to '{targetType.DisplayName}' and '{valueType.DisplayName}'.", assignment.OperatorSpan);
            }
            else if (!TryPromoteNumeric(targetType, valueType, out var promoted))
            {
                Error("VEY3080", $"Operator '{OperatorText(arithmeticOp)}=' cannot be applied to '{targetType.DisplayName}' and '{valueType.DisplayName}'.", assignment.OperatorSpan);
            }
            else
            {
                _model.Assignments[assignment] = new ResolvedAssignment
                {
                    Kind = AssignmentKind.NumericCompound,
                    TargetType = targetType,
                    PromotedType = promoted,
                };
            }
            return targetType;
        }

        Error("VEY3080", $"Operator '{OperatorText(arithmeticOp)}=' cannot be applied to a value of type '{targetType.DisplayName}'.", assignment.OperatorSpan);
        return targetType;
    }

    // -----------------------------------------------------------------------
    // Conditional, literals, lambdas, match
    // -----------------------------------------------------------------------

    private VeyraType CheckConditional(ConditionalExpression conditional, VeyraType? expected)
    {
        CheckCondition(conditional.Condition, "conditional expression");
        if (expected is not null && expected.Kind is not (TypeKind.Dynamic or TypeKind.Error or TypeKind.Void))
        {
            CheckAssignable(conditional.WhenTrue, expected, out _);
            CheckAssignable(conditional.WhenFalse, expected, out _);
            return expected;
        }
        var trueType = CheckExpression(conditional.WhenTrue, null);
        var falseType = CheckExpression(conditional.WhenFalse, null);
        if (trueType is ErrorType || falseType is ErrorType) return ErrorType.Instance;
        if (trueType == PrimitiveType.Void || falseType == PrimitiveType.Void)
        {
            Error("VEY3092", "Conditional expression branches must produce values.", conditional.Span);
            return ErrorType.Instance;
        }
        VeyraType? result = null;
        if (trueType.Equals(falseType))
        {
            result = trueType;
        }
        else if (trueType.Kind == TypeKind.Null && IsNullableTarget(falseType))
        {
            result = falseType;
        }
        else if (falseType.Kind == TypeKind.Null && IsNullableTarget(trueType))
        {
            result = trueType;
        }
        else if (trueType.IsNumeric && falseType.IsNumeric && TryPromoteNumeric(trueType, falseType, out var promoted))
        {
            result = promoted;
        }
        else if (trueType is ClassType a && falseType is ClassType b)
        {
            result = FindCommonBase(a.Symbol, b.Symbol)?.Type;
        }
        if (result is null)
        {
            if (TryImplicitConversion(trueType, falseType) is not null) result = falseType;
            else if (TryImplicitConversion(falseType, trueType) is not null) result = trueType;
        }
        if (result is null)
        {
            Error("VEY3092", $"Conditional expression branches have incompatible types '{trueType.DisplayName}' and '{falseType.DisplayName}'.", conditional.Span);
            return ErrorType.Instance;
        }
        // Record branch conversions where the branch type differs from the result type.
        RecordBranchConversion(conditional.WhenTrue, trueType, result);
        RecordBranchConversion(conditional.WhenFalse, falseType, result);
        return result;
    }

    private void RecordBranchConversion(Expression branch, VeyraType from, VeyraType to)
    {
        if (from.Equals(to)) return;
        var conversion = ClassifyExpressionConversion(branch, from, to);
        if (conversion is not null && !conversion.Value.IsIdentity)
            _model.Conversions[branch] = conversion.Value;
    }

    private VeyraType CheckListLiteral(ListLiteralExpression literal, VeyraType? expected)
    {
        if (expected is PrimitiveType { Kind: TypeKind.Dynamic })
        {
            foreach (var element in literal.Elements)
            {
                var elementType = CheckExpression(element, null);
                if (elementType == PrimitiveType.Void)
                    Error("VEY3095", "List elements must produce values.", element.Span);
            }
            return new ListType(PrimitiveType.Dynamic);
        }
        if (expected is ListType expectedList)
        {
            foreach (var element in literal.Elements)
                CheckAssignable(element, expectedList.ElementType, out _);
            return expectedList;
        }
        if (expected is FixedArrayType expectedArray)
        {
            if (expectedArray.HasKnownSize && literal.Elements.Count != expectedArray.Size)
                Error("VEY3113", $"Fixed-size array '{expectedArray.DisplayName}' needs {expectedArray.Size} element(s), but the literal has {literal.Elements.Count}.", literal.Span);
            foreach (var element in literal.Elements)
                CheckAssignable(element, expectedArray.ElementType, out _);
            return expectedArray;
        }
        var elementTypes = new List<VeyraType>();
        foreach (var element in literal.Elements)
        {
            var t = CheckExpression(element, null);
            if (t == PrimitiveType.Void)
            {
                Error("VEY3095", "List elements must produce values.", element.Span);
                t = ErrorType.Instance;
            }
            elementTypes.Add(t);
        }
        if (elementTypes.Count == 0) return new ListType(PrimitiveType.Dynamic);
        if (elementTypes.Any(t => t is ErrorType)) return ErrorType.Instance;
        var unified = UnifyTypes(elementTypes, out _);
        if (unified is null || unified.Equals(ErrorType.Instance))
        {
            if (unified is not null && unified.Equals(ErrorType.Instance)) return ErrorType.Instance;
            return new ListType(PrimitiveType.Dynamic);
        }
        // Apply element conversions to the unified element type.
        for (var i = 0; i < literal.Elements.Count; i++)
        {
            if (!elementTypes[i].Equals(unified))
                RecordBranchConversion(literal.Elements[i], elementTypes[i], unified);
        }
        return new ListType(unified);
    }

    private VeyraType CheckSetLiteral(SetLiteralExpression literal, VeyraType? expected)
    {
        if (expected is SetType expectedSet)
        {
            foreach (var element in literal.Elements)
                CheckAssignable(element, expectedSet.ElementType, out _);
            return expectedSet;
        }
        var elementTypes = new List<VeyraType>();
        foreach (var element in literal.Elements)
        {
            var t = CheckExpression(element, null);
            if (t == PrimitiveType.Void)
            {
                Error("VEY3095", "Set elements must produce values.", element.Span);
                t = ErrorType.Instance;
            }
            elementTypes.Add(t);
        }
        if (elementTypes.Count == 0) return new SetType(PrimitiveType.Dynamic);
        if (elementTypes.Any(t => t is ErrorType)) return ErrorType.Instance;
        var unified = UnifyTypes(elementTypes, out _);
        if (unified is null || unified.Equals(ErrorType.Instance))
        {
            if (unified is not null && unified.Equals(ErrorType.Instance)) return ErrorType.Instance;
            Error("VEY3096", $"Set literal elements must have a common type, found: {string.Join(", ", elementTypes.Select(t => $"'{t.DisplayName}'").Distinct())}.", literal.Span);
            return ErrorType.Instance;
        }
        for (var i = 0; i < literal.Elements.Count; i++)
        {
            if (!elementTypes[i].Equals(unified))
                RecordBranchConversion(literal.Elements[i], elementTypes[i], unified);
        }
        return new SetType(unified);
    }

    private VeyraType CheckDictLiteral(DictLiteralExpression literal, VeyraType? expected)
    {
        if (expected is DictType expectedDict)
        {
            foreach (var entry in literal.Entries)
                CheckAssignable(entry.Value, expectedDict.ValueType, out _);
            return expectedDict;
        }
        if (literal.Entries.Count == 0) return new DictType(PrimitiveType.Dynamic);
        var valueTypes = new List<VeyraType>();
        foreach (var entry in literal.Entries)
        {
            var t = CheckExpression(entry.Value, null);
            if (t == PrimitiveType.Void)
            {
                Error("VEY3095", $"Dictionary value for key '{entry.Key}' must produce a value.", entry.Value.Span);
                t = ErrorType.Instance;
            }
            valueTypes.Add(t);
        }
        if (valueTypes.Any(t => t is ErrorType)) return ErrorType.Instance;
        var unified = UnifyTypes(valueTypes, out _);
        if (unified is null || unified.Equals(ErrorType.Instance))
        {
            if (unified is not null && unified.Equals(ErrorType.Instance)) return ErrorType.Instance;
            return new DictType(PrimitiveType.Dynamic);
        }
        for (var i = 0; i < literal.Entries.Count; i++)
        {
            if (!valueTypes[i].Equals(unified))
                RecordBranchConversion(literal.Entries[i].Value, valueTypes[i], unified);
        }
        return new DictType(unified);
    }

    // -----------------------------------------------------------------------
    // Lambdas
    // -----------------------------------------------------------------------

    private VeyraType CheckLambda(LambdaExpression lambda, FunctionType? expected)
    {
        IReadOnlyList<VeyraType> paramTypes;
        VeyraType? expectedReturn = null;
        if (expected is not null)
        {
            paramTypes = expected.ParameterTypes;
            expectedReturn = expected.ReturnType;
        }
        else
        {
            var resolved = new List<VeyraType>();
            foreach (var p in lambda.Parameters)
            {
                if (p.Type is null)
                {
                    Error("VEY3035", $"Lambda parameter '{p.Name}' needs a type annotation or a target function type.", p.NameSpan);
                    resolved.Add(ErrorType.Instance);
                }
                else
                {
                    resolved.Add(ResolveType(p.Type));
                }
            }
            paramTypes = resolved;
        }

        if (lambda.Parameters.Count != paramTypes.Count)
        {
            Error("VEY3106", $"Lambda has {lambda.Parameters.Count} parameter(s), but the target function type expects {paramTypes.Count}.", lambda.Span);
            var adjusted = new List<VeyraType>();
            for (var i = 0; i < lambda.Parameters.Count; i++)
                adjusted.Add(i < paramTypes.Count ? paramTypes[i] : ErrorType.Instance);
            paramTypes = adjusted;
            expectedReturn ??= ErrorType.Instance;
        }

        var fnType = CheckLambdaCore(lambda, paramTypes, expectedReturn);
        return fnType;
    }

    private FunctionType CheckLambdaWithParamTypes(LambdaExpression lambda, IReadOnlyList<VeyraType> paramTypes)
    {
        if (lambda.Parameters.Count != paramTypes.Count)
        {
            Error("VEY3106", $"Lambda has {lambda.Parameters.Count} parameter(s), but the callback expects {paramTypes.Count}.", lambda.Span);
            var adjusted = new List<VeyraType>();
            for (var i = 0; i < lambda.Parameters.Count; i++)
                adjusted.Add(i < paramTypes.Count ? paramTypes[i] : ErrorType.Instance);
            paramTypes = adjusted;
        }
        return CheckLambdaCore(lambda, paramTypes, null);
    }

    private FunctionType CheckLambdaCore(LambdaExpression lambda, IReadOnlyList<VeyraType> paramTypes, VeyraType? expectedReturn)
    {
        var context = new FunctionContext
        {
            IsLambda = true,
            Lambda = lambda,
            ExpectedReturnType = expectedReturn,
            Namespace = CurrentNamespaceForLookup,
        };
        var declaredParamTypes = new List<VeyraType>();
        PushScope(isFunctionBoundary: true);
        context.FunctionScope = _currentScope;
        for (var i = 0; i < lambda.Parameters.Count; i++)
        {
            var p = lambda.Parameters[i];
            var type = i < paramTypes.Count ? paramTypes[i] : ErrorType.Instance;
            declaredParamTypes.Add(type);
            var variable = new VariableSymbol(p.Name, p.NameSpan)
            {
                Type = type,
                IsParameter = true,
                ParameterDeclaration = p,
            };
            _currentScope.Variables.TryAdd(p.Name, variable);
            _model.LambdaParameters[p] = variable;
            _model.Symbols[p] = variable;
        }
        PushContext(context);

        VeyraType resultType;
        if (lambda.ExpressionBody is not null)
        {
            if (expectedReturn is not null)
            {
                CheckAssignable(lambda.ExpressionBody, expectedReturn, out _);
                resultType = expectedReturn;
            }
            else
            {
                var t = CheckExpression(lambda.ExpressionBody, null);
                if (t == ErrorType.Instance) resultType = ErrorType.Instance;
                else resultType = t;
            }
        }
        else if (lambda.BlockBody is not null)
        {
            CheckStatement(lambda.BlockBody);
            if (expectedReturn is not null)
            {
                if (expectedReturn != PrimitiveType.Void && expectedReturn != ErrorType.Instance && !AllPathsReturn(lambda.BlockBody))
                    Error("VEY3020", "Not all code paths in this lambda return a value.", lambda.Span);
                resultType = expectedReturn;
            }
            else if (context.HasVoidReturn && context.ReturnTypes.Count > 0)
            {
                Error("VEY3029", "Lambda mixes 'return;' with 'return value;'.", lambda.Span);
                resultType = ErrorType.Instance;
            }
            else if (context.ReturnTypes.Count == 0)
            {
                resultType = PrimitiveType.Void;
            }
            else
            {
                var unified = UnifyTypes(context.ReturnTypes.Select(r => r.Type).ToList(), out var failureSpan);
                if (unified is null)
                {
                    Error("VEY3030", $"Lambda returns incompatible types: {string.Join(", ", context.ReturnTypes.Select(r => $"'{r.Type.DisplayName}'").Distinct())}.", failureSpan ?? lambda.Span);
                    resultType = ErrorType.Instance;
                }
                else
                {
                    if (!unified.Equals(ErrorType.Instance) && unified != PrimitiveType.Void && !AllPathsReturn(lambda.BlockBody))
                        Error("VEY3020", "Not all code paths in this lambda return a value.", lambda.Span);
                    resultType = unified;
                }
            }
        }
        else
        {
            resultType = PrimitiveType.Void;
        }

        _model.LambdaHoistedLocals[lambda] = context.HoistedLocals.ToList();
        PopContext();
        PopScope();
        return new FunctionType(declaredParamTypes, resultType);
    }

    // -----------------------------------------------------------------------
    // Match expressions
    // -----------------------------------------------------------------------

    private VeyraType CheckMatch(MatchExpression match, VeyraType? expected)
    {
        var subjectType = CheckExpression(match.Subject, null);
        var targetType = expected is not null && expected.Kind is not (TypeKind.Dynamic or TypeKind.Error or TypeKind.Void) ? expected : null;
        var armTypes = new List<(VeyraType Type, SourceSpan Span)>();
        var hasCatchAll = false;

        foreach (var arm in match.Arms)
        {
            PushScope();
            var resolved = CheckPattern(arm.Pattern, subjectType, allowBinding: true);
            if (resolved.Kind is PatternKind.Wildcard or PatternKind.Binding) hasCatchAll = true;
            if (targetType is not null)
            {
                CheckAssignable(arm.Body, targetType, out _);
            }
            else
            {
                var t = CheckExpression(arm.Body, null);
                armTypes.Add((t, arm.Body.Span));
            }
            PopScope();
        }

        if (subjectType is not ErrorType)
            CheckMatchExhaustive(match, subjectType, hasCatchAll);

        if (targetType is not null) return targetType;
        if (armTypes.Count == 0) return ErrorType.Instance;
        if (armTypes.Any(a => a.Type is ErrorType)) return ErrorType.Instance;
        if (armTypes.All(a => a.Type == PrimitiveType.Void)) return PrimitiveType.Void;
        if (armTypes.Any(a => a.Type == PrimitiveType.Void))
        {
            var voidArm = armTypes.First(a => a.Type == PrimitiveType.Void);
            Error("VEY3102", "Match arms must all produce a value, or all produce no value.", voidArm.Span);
            return ErrorType.Instance;
        }
        var unified = UnifyTypes(armTypes.Select(a => a.Type).ToList(), out var failureSpan);
        if (unified is null)
        {
            Error("VEY3104", $"Match arms have incompatible types: {string.Join(", ", armTypes.Select(a => $"'{a.Type.DisplayName}'").Distinct())}.", failureSpan ?? match.Span);
            return ErrorType.Instance;
        }
        return unified;
    }

    private void CheckMatchExhaustive(MatchExpression match, VeyraType subjectType, bool hasCatchAll)
    {
        if (hasCatchAll) return;
        switch (subjectType)
        {
            case EnumType enumType:
            {
                var missing = new List<string>();
                foreach (var member in enumType.Symbol.Members)
                {
                    var covered = match.Arms.Any(arm => _model.Patterns.TryGetValue(arm.Pattern, out var p)
                        && p.Kind == PatternKind.ConstantEnum && p.EnumMember is not null && ReferenceEquals(p.EnumMember, member));
                    if (!covered) missing.Add(member.Name);
                }
                if (missing.Count > 0)
                    Error("VEY3103", $"Match expression is not exhaustive. Missing cases: {string.Join(", ", missing)}. Add the missing cases or a '_' arm.", match.Span);
                break;
            }
            case ExternalType external when _nativeEnums.TryGetValue(external.DisplayName, out var nativeEnum):
            {
                var missing = nativeEnum.Members
                    .Where(member => !match.Arms.Any(arm => _model.Patterns.TryGetValue(arm.Pattern, out var p)
                        && p.Kind == PatternKind.ConstantNativeEnum && p.ExternalMemberName == member.Name))
                    .Select(m => m.Name).ToList();
                if (missing.Count > 0)
                    Error("VEY3103", $"Match expression is not exhaustive. Missing cases: {string.Join(", ", missing)}. Add the missing cases or a '_' arm.", match.Span);
                break;
            }
            case ExternalType external when _metadata.FindTypeByCSharpName(external) is { IsEnum: true } info:
            {
                var covered = new HashSet<string>(StringComparer.Ordinal);
                foreach (var arm in match.Arms)
                {
                    if (_model.Patterns.TryGetValue(arm.Pattern, out var p) && p.Kind == PatternKind.ConstantExternal && p.ExternalMemberName is not null)
                        covered.Add(p.ExternalMemberName);
                }
                var missing = info.Symbol.GetMembers().OfType<Microsoft.CodeAnalysis.IFieldSymbol>()
                    .Where(f => f.IsConst && f.HasConstantValue)
                    .Select(f => f.Name).Where(n => !covered.Contains(n)).ToList();
                if (missing.Count > 0)
                    Error("VEY3103", $"Match expression is not exhaustive. Missing cases: {string.Join(", ", missing)}. Add the missing cases or a '_' arm.", match.Span);
                break;
            }
            case PrimitiveType { Kind: TypeKind.Bool }:
            {
                var coveredValues = new HashSet<bool>();
                foreach (var arm in match.Arms)
                {
                    if (arm.Pattern is LiteralPattern { Literal: LiteralExpression { Kind: LiteralKind.Bool } lit } && lit.Value is bool b)
                        coveredValues.Add(b);
                }
                var missing = new List<string>();
                if (!coveredValues.Contains(true)) missing.Add("true");
                if (!coveredValues.Contains(false)) missing.Add("false");
                if (missing.Count > 0)
                    Error("VEY3103", $"Match expression is not exhaustive. Missing cases: {string.Join(", ", missing)}. Add the missing cases or a '_' arm.", match.Span);
                break;
            }
            default:
                Error("VEY3103", $"Match expression on type '{subjectType.DisplayName}' is not exhaustive. Add a '_' arm to handle all remaining values.", match.Span);
                break;
        }
    }
}
