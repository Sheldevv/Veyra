using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Veyra.Core;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.IR;
using Veyra.Runtime;
using Veyra.Semantics;

namespace VeyraPlayground;

public sealed class PlaygroundException : Exception
{
    public PlaygroundException(string message) : base(message) { }
}

/// <summary>Raised when the program asks for browser input that has not been supplied yet.</summary>
public sealed class InputRequestedException : Exception
{
    public string Prompt { get; }
    public string PartialOutput { get; }
    public InputRequestedException(string prompt, string partialOutput) : base("Input requested")
    {
        Prompt = prompt;
        PartialOutput = partialOutput;
    }
}

internal sealed class Env
{
    private readonly Dictionary<string, object> _values = new(StringComparer.Ordinal);
    public Env? Parent { get; }

    public Env(Env? parent) => Parent = parent;

    public void Define(string name, object? value)
    {
        _values[name] = value!;
    }

    public bool TryGet(string name, out object? value)
    {
        if (_values.TryGetValue(name, out var stored)) { value = stored; return true; }
        if (Parent is not null) return Parent.TryGet(name, out value);
        value = null;
        return false;
    }

    public object? Get(string name)
    {
        if (TryGet(name, out var value)) return value;
        throw new PlaygroundException($"Undefined variable '{name}'.");
    }

    public void Set(string name, object? value)
    {
        if (_values.ContainsKey(name)) { _values[name] = value!; return; }
        if (Parent is not null && Parent.Contains(name)) { Parent.Set(name, value); return; }
        _values[name] = value!;
    }

    public bool Contains(string name) => _values.ContainsKey(name) || (Parent?.Contains(name) ?? false);
}

internal sealed class VInstance
{
    public string TypeName;
    public Dictionary<string, object?> Fields = new(StringComparer.Ordinal);
    public VInstance(string typeName) => TypeName = typeName;
}

internal sealed class VEnumValue
{
    public string TypeName = "";
    public string Name = "";
    public long Value;
}

internal sealed class VClosure
{
    public IrLambda Lambda = null!;
    public Env Captured = null!;
    public object? Self;
    public string? OwnerType;
}

internal sealed class ThrownSignal : Exception
{
    public object? Value;
    public ThrownSignal(object? value) : base("Veyra exception") => Value = value;
}

internal sealed class ReturnSignal : Exception
{
    public object? Value;
    public ReturnSignal(object? value) => Value = value;
}

internal sealed class BreakSignal : Exception { }
internal sealed class ContinueSignal : Exception { }

/// <summary>
/// Executes Veyra IR directly in managed WebAssembly. This is a genuine Veyra interpreter:
/// it consumes the same canonical IR emitted for native publishing and never translates
/// the program into JavaScript. Resource limits protect the browser page.
/// </summary>
internal sealed class Interpreter
{
    private const int StepLimit = 4_000_000;
    private const int MaxCallDepth = 400;
    private const double MaxMilliseconds = 4000;
    private const int OutputLimit = 200_000;

    private readonly IrModule _module;
    private readonly SemanticModel _model;
    private readonly StringBuilder _output;
    private readonly Env _globals = new(null);
    private readonly Dictionary<string, List<IrFunction>> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<IrFunction>> _methods = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrClass> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrStruct> _structs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, long>> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, object?>> _staticFields = new(StringComparer.Ordinal);
    private readonly DateTime _started = DateTime.UtcNow;
    private int _steps;
    private int _depth;
    private object? _self;
    private string? _selfType;
    private readonly IReadOnlyList<string> _inputs;
    private int _inputIndex;

    public Interpreter(IrModule module, SemanticModel model, StringBuilder output, IReadOnlyList<string>? inputs = null)
    {
        _module = module;
        _model = model;
        _output = output;
        _inputs = inputs ?? Array.Empty<string>();
    }

    public void Run()
    {
        IndexDeclarations();
        InitializeStatics();
        foreach (var global in _module.Globals)
        {
            var defaultContainer = DefaultValue(global.Type);
            _globals.Define(global.Name, defaultContainer);
            if (global.Initializer is not null && !global.DeferInitialization)
                _globals.Set(global.Name, Eval(global.Initializer, _globals));
        }
        foreach (var statement in _module.MainStatements)
            Execute(statement, _globals);
    }

    private static string Normalize(string? typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return "";
        var name = typeName!;
        if (name.StartsWith("global::", StringComparison.Ordinal)) name = name[8..];
        return name;
    }

    private static string ShortName(string name)
    {
        var index = name.LastIndexOfAny(new[] { '.', ':' });
        return index >= 0 ? name[(index + 1)..] : name;
    }

    private void IndexDeclarations()
    {
        foreach (var fn in _module.Functions)
        {
            if (!_functions.TryGetValue(fn.Name, out var list)) _functions[fn.Name] = list = new List<IrFunction>();
            list.Add(fn);
        }
        foreach (var cls in _module.Classes)
        {
            _classes[cls.Name] = cls;
            foreach (var method in cls.Methods)
            {
                var key = cls.Name + "::" + method.Name;
                if (!_methods.TryGetValue(key, out var list)) _methods[key] = list = new List<IrFunction>();
                list.Add(method);
            }
        }
        foreach (var st in _module.Structs)
        {
            _structs[st.Name] = st;
            foreach (var method in st.Methods)
            {
                var key = st.Name + "::" + method.Name;
                if (!_methods.TryGetValue(key, out var list)) _methods[key] = list = new List<IrFunction>();
                list.Add(method);
            }
        }
        foreach (var en in _module.Enums)
        {
            var map = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var member in en.Members) map[member.Name] = member.Value;
            _enums[en.Name] = map;
        }
    }

    private void InitializeStatics()
    {
        foreach (var cls in _module.Classes)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            _staticFields[cls.Name] = fields;
            foreach (var field in cls.Fields.Where(f => f.IsStatic))
                fields[field.Name] = field.Initializer is not null ? Eval(field.Initializer, _globals) : DefaultValue(field.Type);
        }
        foreach (var st in _module.Structs)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
            _staticFields[st.Name] = fields;
            foreach (var field in st.Fields.Where(f => f.IsStatic))
                fields[field.Name] = field.Initializer is not null ? Eval(field.Initializer, _globals) : DefaultValue(field.Type);
        }
    }

    private object? DefaultValue(VeyraType type)
    {
        return type.Kind switch
        {
            TypeKind.Int or TypeKind.UInt or TypeKind.Byte or TypeKind.SByte or TypeKind.Short or TypeKind.UShort
                or TypeKind.Long or TypeKind.ULong => 0L,
            TypeKind.Float or TypeKind.Double => 0.0,
            TypeKind.Decimal => 0m,
            TypeKind.Number => VeyraNumber.FromInt32(0),
            TypeKind.Bool => false,
            TypeKind.Char => '\0',
            TypeKind.String => "",
            TypeKind.List or TypeKind.FixedArray or TypeKind.Dynamic => new List<object?>(),
            TypeKind.Set => new HashSet<object?>(),
            TypeKind.Dict => new Dictionary<string, object?>(StringComparer.Ordinal),
            _ => null,
        };
    }

    private void AppendOutput(string text)
    {
        if (text.Length == 0) return;
        if (_output.Length + text.Length > OutputLimit)
        {
            var remaining = Math.Max(0, OutputLimit - _output.Length);
            if (remaining > 0) _output.Append(text, 0, Math.Min(remaining, text.Length));
            throw new PlaygroundException($"Execution stopped: output limit exceeded ({OutputLimit:N0} characters).");
        }
        _output.Append(text);
    }

    private void Tick()
    {
        _steps++;
        if ((_steps & 2047) == 0)
        {
            if (_steps > StepLimit) throw new PlaygroundException("Execution stopped: instruction limit exceeded (possible infinite loop).");
            if ((DateTime.UtcNow - _started).TotalMilliseconds > MaxMilliseconds)
                throw new PlaygroundException("Execution stopped: time limit exceeded (4 seconds).");
        }
    }

    // ------------------------------------------------------------------ statements

    private void Execute(IrStatement statement, Env env)
    {
        Tick();
        switch (statement)
        {
            case IrBlock block:
                ExecuteBlock(block, new Env(env));
                break;
            case IrVarDecl decl:
                if (decl.IsHoisted)
                {
                    env.Set(decl.Name, decl.Initializer is not null ? Eval(decl.Initializer, env) : DefaultValue(decl.Type));
                }
                else
                {
                    var value = decl.Initializer is not null ? Eval(decl.Initializer, env) : DefaultValue(decl.Type);
                    env.Define(decl.Name, value);
                }
                break;
            case IrExpressionStatement exprStatement:
                Eval(exprStatement.Expression, env);
                break;
            case IrReturn ret:
                throw new ReturnSignal(ret.Value is not null ? Eval(ret.Value, env) : null);
            case IrIf branch:
                if (ToBool(Eval(branch.Condition, env))) Execute(branch.Then, env);
                else if (branch.Else is not null) Execute(branch.Else, env);
                break;
            case IrWhile loop:
                while (ToBool(Eval(loop.Condition, env)))
                {
                    Tick();
                    try { Execute(loop.Body, env); }
                    catch (BreakSignal) { break; }
                    catch (ContinueSignal) { continue; }
                }
                break;
            case IrLoop infinite:
                while (true)
                {
                    Tick();
                    try { Execute(infinite.Body, env); }
                    catch (BreakSignal) { break; }
                    catch (ContinueSignal) { continue; }
                }
                break;
            case IrForEach forEach:
            {
                var iterable = Eval(forEach.Iterable, env);
                foreach (var item in Enumerate(iterable))
                {
                    Tick();
                    var loopEnv = new Env(env);
                    loopEnv.Define(forEach.VariableName, ConvertValue(item, forEach.ElementConversion.Kind, forEach.VariableType));
                    try { Execute(forEach.Body, loopEnv); }
                    catch (BreakSignal) { break; }
                    catch (ContinueSignal) { continue; }
                }
                break;
            }
            case IrBreak:
                throw new BreakSignal();
            case IrContinue:
                throw new ContinueSignal();
            case IrSwitch switchStatement:
                ExecuteSwitch(switchStatement, env);
                break;
            case IrTry tryStatement:
                ExecuteTry(tryStatement, env);
                break;
            case IrThrow throwStatement:
                throw new ThrownSignal(Eval(throwStatement.Value, env));
            default:
                throw new PlaygroundException("Unsupported statement in Playground.");
        }
    }

    private void ExecuteBlock(IrBlock block, Env env)
    {
        foreach (var statement in block.Statements) Execute(statement, env);
    }

    private void ExecuteSwitch(IrSwitch switchStatement, Env env)
    {
        var subject = Eval(switchStatement.Subject, env);
        IrSwitchCase? defaultCase = null;
        foreach (var @case in switchStatement.Cases)
        {
            if (@case.IsDefault || @case.Pattern is null || @case.Pattern.Kind == PatternKind.Wildcard)
            {
                defaultCase ??= @case;
                continue;
            }
            var caseEnv = new Env(env);
            if (MatchesPattern(@case.Pattern, subject, caseEnv))
            {
                ExecuteBlock(@case.Body, caseEnv);
                return;
            }
        }
        if (defaultCase is not null) ExecuteBlock(defaultCase.Body, new Env(env));
    }

    private void ExecuteTry(IrTry tryStatement, Env env)
    {
        try
        {
            ExecuteBlock(tryStatement.Block, new Env(env));
        }
        catch (ThrownSignal signal)
        {
            var handled = false;
            foreach (var handler in tryStatement.Catches)
            {
                if (MatchesCatchType(handler.Type, signal.Value))
                {
                    var catchEnv = new Env(env);
                    if (!string.IsNullOrEmpty(handler.VariableName)) catchEnv.Define(handler.VariableName!, signal.Value);
                    ExecuteBlock(handler.Body, catchEnv);
                    handled = true;
                    break;
                }
            }
            if (!handled) throw;
        }
        catch (PlaygroundException error)
        {
            var handled = false;
            foreach (var handler in tryStatement.Catches)
            {
                var typeName = handler.Type.DisplayName;
                if (typeName is "Error" or "Exception" or "object" or "dynamic" or "string" || handler.Type.Kind == TypeKind.Dynamic)
                {
                    var catchEnv = new Env(env);
                    if (!string.IsNullOrEmpty(handler.VariableName))
                    {
                        var errorObject = new VInstance("Error");
                        errorObject.Fields["message"] = error.Message;
                        catchEnv.Define(handler.VariableName!, errorObject);
                    }
                    ExecuteBlock(handler.Body, catchEnv);
                    handled = true;
                    break;
                }
            }
            if (!handled) throw;
        }
        finally
        {
            if (tryStatement.Finally is not null) ExecuteBlock(tryStatement.Finally, new Env(env));
        }
    }

    private bool MatchesCatchType(VeyraType type, object? value)
    {
        if (type.Kind is TypeKind.Dynamic or TypeKind.External) return true;
        var name = type.DisplayName;
        if (name is "Error" or "Exception" or "object" or "dynamic") return true;
        if (value is VInstance instance) return instance.TypeName == name || name == "Error";
        return false;
    }

    private IEnumerable<object?> Enumerate(object? iterable)
    {
        switch (iterable)
        {
            case null:
                throw new PlaygroundException("Cannot iterate over null.");
            case string text:
                foreach (var ch in text) yield return ch;
                break;
            case List<object?> list:
                foreach (var item in list) yield return item;
                break;
            case HashSet<object?> set:
                foreach (var item in set) yield return item;
                break;
            case Dictionary<string, object?> dict:
                foreach (var key in dict.Keys) yield return key;
                break;
            case VeyraRange range:
                foreach (var value in range) yield return value;
                break;
            default:
                throw new PlaygroundException($"Value of type '{iterable.GetType().Name}' is not iterable.");
        }
    }

    // ------------------------------------------------------------------ expressions

    private object? Eval(IrExpression expression, Env env)
    {
        Tick();
        switch (expression)
        {
            case IrName name:
                return EvalName(name, env);
            case IrThis:
                return _self;
            case IrSuper:
                return _self;
            case IrLiteral literal:
                return literal.Value switch
                {
                    int i => (long)i,
                    long l => l,
                    float f => (double)f,
                    double d => d,
                    _ => literal.Value,
                };
            case IrInterpolatedString interpolated:
            {
                var sb = new StringBuilder();
                foreach (var part in interpolated.Parts)
                {
                    if (part.Text is not null) sb.Append(part.Text);
                    else if (part.Expression is not null) sb.Append(Format(Eval(part.Expression, env)));
                }
                return sb.ToString();
            }
            case IrUnary unary:
                return EvalUnary(unary, env);
            case IrBinary binary:
                return EvalBinary(binary, env);
            case IrConditional conditional:
                return ToBool(Eval(conditional.Condition, env))
                    ? Eval(conditional.WhenTrue, env)
                    : Eval(conditional.WhenFalse, env);
            case IrAssignment assignment:
                return EvalAssignment(assignment, env);
            case IrIncrement increment:
                return EvalIncrement(increment, env);
            case IrConvert convert:
                return ConvertValue(Eval(convert.Operand, env), convert.Kind, convert.Type);
            case IrIndex index:
                return GetIndex(Eval(index.Target, env), Eval(index.Index, env));
            case IrMemberAccess member:
                return EvalMemberAccess(member, env);
            case IrCall call:
                return EvalCall(call, env);
            case IrListLiteral listLiteral:
            {
                var items = listLiteral.Elements.Select(e => Eval(e, env)).ToList();
                if (listLiteral.Type.Kind == TypeKind.Set) return new HashSet<object?>(items);
                return items;
            }
            case IrDictLiteral dictLiteral:
            {
                var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var (key, value) in dictLiteral.Entries) dict[key] = Eval(value, env);
                return dict;
            }
            case IrLambda lambda:
                return new VClosure { Lambda = lambda, Captured = env, Self = _self, OwnerType = _selfType };
            case IrMatch match:
            {
                var subject = Eval(match.Subject, env);
                foreach (var arm in match.Arms)
                {
                    var armEnv = new Env(env);
                    if (MatchesPattern(arm.Pattern, subject, armEnv)) return Eval(arm.Body, armEnv);
                }
                throw new PlaygroundException($"No match arm matched value {Format(subject)}.");
            }
            default:
                throw new PlaygroundException("Unsupported expression in Playground.");
        }
    }

    private object? EvalName(IrName name, Env env)
    {
        switch (name.Kind)
        {
            case IrNameKind.Global:
                return _globals.Get(name.Name);
            case IrNameKind.Field:
                if (_self is VInstance instance)
                {
                    if (instance.Fields.TryGetValue(name.Name, out var value)) return value;
                    throw new PlaygroundException($"Unknown field '{name.Name}'.");
                }
                if (_selfType is not null && _staticFields.TryGetValue(_selfType, out var statics) && statics.TryGetValue(name.Name, out var staticValue))
                    return staticValue;
                throw new PlaygroundException($"Cannot access field '{name.Name}' without an instance.");
            default:
                if (env.TryGet(name.Name, out var local)) return local;
                if (_staticFields.TryGetValue(ShortName(name.Name), out var fields) && fields.TryGetValue(name.Name, out var field)) return field;
                throw new PlaygroundException($"Undefined variable '{name.Name}'.");
        }
    }

    private object? EvalUnary(IrUnary unary, Env env)
    {
        var operand = Eval(unary.Operand, env);
        return unary.Operator switch
        {
            UnaryOperator.Not => !ToBool(operand),
            UnaryOperator.Negate => operand is VeyraNumber number ? VeyraNumber.Negate(number)
                : operand is decimal dec ? -dec
                : IsFloating(operand) ? -ToDouble(operand) : -ToLong(operand),
            UnaryOperator.Plus => operand,
            UnaryOperator.BitwiseNot => ~ToLong(operand),
            _ => operand,
        };
    }

    private object? EvalBinary(IrBinary binary, Env env)
    {
        if (binary.Kind == BinaryKind.Logical)
        {
            var leftBool = ToBool(Eval(binary.Left, env));
            if (binary.Operator == BinaryOperator.And) return leftBool && ToBool(Eval(binary.Right, env));
            return leftBool || ToBool(Eval(binary.Right, env));
        }
        if (binary.Kind == BinaryKind.NullCoalesce)
        {
            var leftValue = Eval(binary.Left, env);
            return leftValue ?? Eval(binary.Right, env);
        }
        if (binary.Kind == BinaryKind.ConstantTrue) return !binary.NegateResult;

        var left = Eval(binary.Left, env);
        var right = Eval(binary.Right, env);
        switch (binary.Kind)
        {
            case BinaryKind.StringConcat:
            {
                var l = binary.LeftFormatString ? Format(left) : AsText(left);
                var r = binary.RightFormatString ? Format(right) : AsText(right);
                return l + r;
            }
            case BinaryKind.StringComparison:
            {
                var comparison = string.CompareOrdinal(AsText(left), AsText(right));
                return binary.Operator switch
                {
                    BinaryOperator.Less => comparison < 0,
                    BinaryOperator.LessOrEqual => comparison <= 0,
                    BinaryOperator.Greater => comparison > 0,
                    _ => comparison >= 0,
                };
            }
            case BinaryKind.Comparison:
            {
                var comparison = Compare(left, right);
                return binary.Operator switch
                {
                    BinaryOperator.Less => comparison < 0,
                    BinaryOperator.LessOrEqual => comparison <= 0,
                    BinaryOperator.Greater => comparison > 0,
                    BinaryOperator.GreaterOrEqual => comparison >= 0,
                    _ => false,
                };
            }
            case BinaryKind.Equality:
            case BinaryKind.EnumEquality:
            {
                var equal = ValueEquals(left, right);
                var negate = binary.Operator == BinaryOperator.NotEqual || binary.NegateResult;
                return negate ? !equal : equal;
            }
            case BinaryKind.StructEquality:
            {
                var equal = left is VInstance a && right is VInstance b
                    ? a.TypeName == b.TypeName && a.Fields.Count == b.Fields.Count &&
                      a.Fields.All(pair => b.Fields.TryGetValue(pair.Key, out var other) && ValueEquals(pair.Value, other))
                    : ValueEquals(left, right);
                var negate = binary.Operator == BinaryOperator.NotEqual || binary.NegateResult;
                return negate ? !equal : equal;
            }
            case BinaryKind.Bitwise:
            {
                var l = ToLong(left);
                var r = ToLong(right);
                return binary.Operator switch
                {
                    BinaryOperator.BitAnd => l & r,
                    BinaryOperator.BitOr => l | r,
                    BinaryOperator.Xor => l ^ r,
                    BinaryOperator.ShiftLeft => l << (int)r,
                    BinaryOperator.ShiftRight => l >> (int)r,
                    _ => l,
                };
            }
            case BinaryKind.Numeric:
                return NumericBinary(binary.Operator, left, right);
            case BinaryKind.Dynamic:
                return DynamicBinary(binary.Operator, left, right);
            default:
                if (binary.Operator is BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply
                    or BinaryOperator.Divide or BinaryOperator.Modulo or BinaryOperator.BitAnd or BinaryOperator.BitOr
                    or BinaryOperator.Xor or BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight)
                    return NumericBinary(binary.Operator, left, right);
                return ValueEquals(left, right);
        }
    }

    private static bool IsFloating(object? value) => value is double or float or decimal;

    private static long ToLong(object? value)
    {
        return value switch
        {
            VEnumValue enumValue => enumValue.Value,
            long l => l,
            int i => i,
            short s => s,
            byte b => b,
            sbyte sb => sb,
            uint ui => ui,
            ulong ul => unchecked((long)ul),
            ushort us => us,
            VeyraNumber number => number.ToInt64(),
            decimal dec => decimal.ToInt64(decimal.Truncate(dec)),
            char c => c,
            bool boolValue => boolValue ? 1 : 0,
            double d => (long)d,
            float f => (long)f,
            string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => throw new PlaygroundException($"Expected a number, got {Format(value)}."),
        };
    }

    private static double ToDouble(object? value)
    {
        return value switch
        {
            double d => d,
            float f => f,
            long l => l,
            int i => i,
            decimal m => (double)m,
            VeyraNumber number => number.ToDouble(),
            bool b => b ? 1 : 0,
            char c => c,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => throw new PlaygroundException($"Expected a number, got {Format(value)}."),
        };
    }

    private static bool ToBool(object? value)
    {
        return value switch
        {
            bool b => b,
            null => false,
            _ => throw new PlaygroundException($"Expected a bool, got {Format(value)}."),
        };
    }

    private static VeyraNumber ToNumberValue(object? value) => VeyraRuntime.ToNumber(value);

    private static decimal ToDecimalValue(object? value) => VeyraRuntime.ToDecimal(value);

    private static object? PowValues(object? left, object? right)
    {
        if (left is VeyraNumber leftNumber || right is VeyraNumber)
            return VeyraNumber.Pow(left is VeyraNumber ln ? ln : ToNumberValue(left), right is VeyraNumber rn ? rn : ToNumberValue(right));
        if (left is decimal || right is decimal)
        {
            try { return VeyraRuntime.Pow(ToDecimalValue(left), ToDecimalValue(right)); }
            catch (VeyraError error) { throw new PlaygroundException(error.Message); }
        }
        return VeyraRuntime.Pow(ToDouble(left), ToDouble(right));
    }

    private static object? NumericBinary(BinaryOperator op, object? left, object? right)
    {
        if (op == BinaryOperator.Power) return PowValues(left, right);
        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual or BinaryOperator.Less or BinaryOperator.LessOrEqual
            or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual)
        {
            var equal = op == BinaryOperator.Equal;
            return equal ? ValueEquals(left, right) : Compare(op, left, right);
        }
        if (left is VeyraNumber || right is VeyraNumber)
        {
            try
            {
                var l = ToNumberValue(left);
                var r = ToNumberValue(right);
                return op switch
                {
                    BinaryOperator.Add => VeyraNumber.Add(l, r),
                    BinaryOperator.Subtract => VeyraNumber.Subtract(l, r),
                    BinaryOperator.Multiply => VeyraNumber.Multiply(l, r),
                    BinaryOperator.Divide => VeyraNumber.Divide(l, r),
                    BinaryOperator.Modulo => VeyraNumber.Modulo(l, r),
                    _ => throw new PlaygroundException("Unsupported number operator."),
                };
            }
            catch (VeyraError error) { throw new PlaygroundException(error.Message); }
        }
        if (left is decimal || right is decimal)
        {
            if (left is double or float || right is double or float)
            {
                var dl = ToDouble(left);
                var dr = ToDouble(right);
                return op switch
                {
                    BinaryOperator.Add => dl + dr,
                    BinaryOperator.Subtract => dl - dr,
                    BinaryOperator.Multiply => dl * dr,
                    BinaryOperator.Divide => dl / dr,
                    BinaryOperator.Modulo => dl % dr,
                    _ => throw new PlaygroundException("Unsupported numeric operator."),
                };
            }
            try
            {
                var ml = ToDecimalValue(left);
                var mr = ToDecimalValue(right);
                return op switch
                {
                    BinaryOperator.Add => ml + mr,
                    BinaryOperator.Subtract => ml - mr,
                    BinaryOperator.Multiply => ml * mr,
                    BinaryOperator.Divide => mr == 0m ? throw new PlaygroundException("Division by zero.") : ml / mr,
                    BinaryOperator.Modulo => mr == 0m ? throw new PlaygroundException("Division by zero.") : ml % mr,
                    _ => throw new PlaygroundException("Unsupported decimal operator."),
                };
            }
            catch (OverflowException) { throw new PlaygroundException("Decimal overflow in arithmetic operation."); }
        }
        if (IsFloating(left) || IsFloating(right))
        {
            var l = ToDouble(left);
            var r = ToDouble(right);
            return op switch
            {
                BinaryOperator.Add => l + r,
                BinaryOperator.Subtract => l - r,
                BinaryOperator.Multiply => l * r,
                BinaryOperator.Divide => l / r,
                BinaryOperator.Modulo => l % r,
                _ => throw new PlaygroundException("Unsupported floating-point operator."),
            };
        }
        var li = ToLong(left);
        var ri = ToLong(right);
        return op switch
        {
            BinaryOperator.Add => li + ri,
            BinaryOperator.Subtract => li - ri,
            BinaryOperator.Multiply => li * ri,
            BinaryOperator.Divide => ri == 0 ? throw new PlaygroundException("Division by zero.") : li / ri,
            BinaryOperator.Modulo => ri == 0 ? throw new PlaygroundException("Division by zero.") : li % ri,
            BinaryOperator.BitAnd => li & ri,
            BinaryOperator.BitOr => li | ri,
            BinaryOperator.Xor => li ^ ri,
            BinaryOperator.ShiftLeft => li << (int)ri,
            BinaryOperator.ShiftRight => li >> (int)ri,
            _ => throw new PlaygroundException("Unsupported numeric operator."),
        };
    }

    private static object? DynamicBinary(BinaryOperator op, object? left, object? right)
    {
        if (op == BinaryOperator.Add && (left is string || right is string))
            return (left is null ? "null" : Format(left)) + (right is null ? "null" : Format(right));
        if (op is BinaryOperator.Equal or BinaryOperator.NotEqual)
        {
            var equal = ValueEquals(left, right);
            return op == BinaryOperator.Equal ? equal : !equal;
        }
        if (left is null || right is null) throw new PlaygroundException("Cannot apply an operator to null.");
        return NumericBinary(op, left, right);
    }

    private static int Compare(object? left, object? right)
    {
        if (left is string ls && right is string rs) return string.CompareOrdinal(ls, rs);
        if (left is VeyraNumber || right is VeyraNumber)
            return VeyraNumber.Compare(ToNumberValue(left), ToNumberValue(right));
        if ((left is decimal || right is decimal) && left is not (double or float) && right is not (double or float))
            return ToDecimalValue(left).CompareTo(ToDecimalValue(right));
        if (IsFloating(left) || IsFloating(right)) return ToDouble(left).CompareTo(ToDouble(right));
        return ToLong(left).CompareTo(ToLong(right));
    }

    private static int Compare(BinaryOperator op, object? left, object? right)
    {
        // Used only for numeric comparisons; returns bool boxed for relational operators.
        var comparison = Compare(left, right);
        return op switch
        {
            BinaryOperator.Less => comparison < 0 ? 1 : 0,
            BinaryOperator.LessOrEqual => comparison <= 0 ? 1 : 0,
            BinaryOperator.Greater => comparison > 0 ? 1 : 0,
            BinaryOperator.GreaterOrEqual => comparison >= 0 ? 1 : 0,
            BinaryOperator.NotEqual => comparison != 0 ? 1 : 0,
            _ => comparison == 0 ? 1 : 0,
        };
    }

    private static bool ValueEquals(object? left, object? right)
    {
        if (left is null || right is null) return left is null && right is null;
        if (left is VEnumValue le && right is VEnumValue re) return le.TypeName == re.TypeName && le.Value == re.Value;
        if (left is VEnumValue lo && IsNumericLike(right)) return lo.Value == ToLong(right);
        if (right is VEnumValue ro && IsNumericLike(left)) return ro.Value == ToLong(left);
        if (left is bool lb && right is bool rb) return lb == rb;
        if (left is string ls && right is string rs) return ls == rs;
        if (IsNumericLike(left) && IsNumericLike(right))
        {
            if (left is VeyraNumber || right is VeyraNumber)
                return VeyraNumber.Equal(ToNumberValue(left), ToNumberValue(right));
            if ((left is decimal || right is decimal) && left is not (double or float) && right is not (double or float))
                return ToDecimalValue(left) == ToDecimalValue(right);
            if (IsFloating(left) || IsFloating(right)) return ToDouble(left) == ToDouble(right);
            return ToLong(left) == ToLong(right);
        }
        if (ReferenceEquals(left, right)) return true;
        return left.Equals(right);
    }

    private static bool IsNumericLike(object? value) =>
        value is long or int or short or byte or sbyte or uint or ulong or ushort or float or double or decimal or VeyraNumber;

    // ------------------------------------------------------------------ assignment and lvalues

    private object? EvalAssignment(IrAssignment assignment, Env env)
    {
        if (assignment.Kind == AssignmentKind.Simple)
        {
            var value = Eval(assignment.Value, env);
            value = ConvertValue(value, ConversionKind.Numeric, assignment.Type);
            SetLValue(assignment.Target, value, env);
            return value;
        }
        var current = GetLValue(assignment.Target, env);
        var incoming = Eval(assignment.Value, env);
        object? result;
        if (assignment.Kind == AssignmentKind.StringConcatCompound)
        {
            var piece = assignment.FormatValue ? Format(incoming) : AsText(incoming);
            result = AsText(current) + piece;
        }
        else
        {
            var op = assignment.Operator switch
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
                AssignmentOperator.ShiftRightAssign => BinaryOperator.ShiftRight,
                _ => BinaryOperator.Add,
            };
            var targetType = assignment.Kind == AssignmentKind.DynamicCompound ? null : assignment.PromotedType;
            result = targetType is not null && targetType.Kind != TypeKind.Dynamic
                ? NumericBinary(op, current, incoming)
                : DynamicBinary(op, current, incoming);
            if (assignment.Kind == AssignmentKind.DynamicCompound && assignment.Target.Type.Kind != TypeKind.Dynamic &&
                (assignment.Target.Type.IsNumeric))
                result = NumericBinary(op, current, incoming);
        }
        result = ConvertValue(result, ConversionKind.Numeric, assignment.Target.Type.Kind == TypeKind.Dynamic ? assignment.Type : assignment.Target.Type);
        SetLValue(assignment.Target, result, env);
        return result;
    }

    private object? EvalIncrement(IrIncrement increment, Env env)
    {
        var old = GetLValue(increment.Target, env);
        var delta = increment.IsIncrement ? 1L : -1L;
        object? value = old is VeyraNumber number
            ? (increment.IsIncrement ? VeyraNumber.Add(number, VeyraNumber.FromInt32(1)) : VeyraNumber.Subtract(number, VeyraNumber.FromInt32(1)))
            : old is decimal dec ? dec + delta
            : IsFloating(old) ? ToDouble(old) + delta : ToLong(old) + delta;
        value = ConvertValue(value, ConversionKind.Numeric, increment.Target.Type);
        SetLValue(increment.Target, value, env);
        return increment.IsPrefix ? value : old;
    }

    private object? GetLValue(IrExpression target, Env env)
    {
        if (target is IrIndex index) return GetIndex(Eval(index.Target, env), Eval(index.Index, env));
        if (target is IrMemberAccess member && member.Target is not null)
        {
            var receiver = Eval(member.Target, env);
            return GetMember(receiver, member.MemberName);
        }
        return Eval(target, env);
    }

    private void SetLValue(IrExpression target, object? value, Env env)
    {
        switch (target)
        {
            case IrName name:
                if (name.Kind == IrNameKind.Global) _globals.Set(name.Name, value);
                else if (name.Kind == IrNameKind.Field)
                {
                    if (_self is VInstance instance) instance.Fields[name.Name] = value;
                    else if (_selfType is not null && _staticFields.TryGetValue(_selfType, out var statics)) statics[name.Name] = value;
                    else throw new PlaygroundException($"Cannot assign field '{name.Name}' without an instance.");
                }
                else env.Set(name.Name, value);
                break;
            case IrThis:
                throw new PlaygroundException("Cannot assign to 'this'.");
            case IrMemberAccess member when member.Target is not null:
                SetMember(Eval(member.Target, env), member.MemberName, value);
                break;
            case IrMemberAccess member when member.StaticTypeName is not null:
            {
                var type = ShortName(Normalize(member.StaticTypeName));
                if (!_staticFields.TryGetValue(type, out var fields)) _staticFields[type] = fields = new Dictionary<string, object?>(StringComparer.Ordinal);
                fields[member.MemberName] = value;
                break;
            }
            case IrIndex index:
            {
                var container = Eval(index.Target, env);
                var key = Eval(index.Index, env);
                SetIndex(container, key, value);
                break;
            }
            default:
                throw new PlaygroundException("Invalid assignment target.");
        }
    }

    private static object? GetIndex(object? container, object? key)
    {
        switch (container)
        {
            case List<object?> list:
            {
                var i = checked((int)ToLong(key));
                if (i < 0 || i >= list.Count) throw new PlaygroundException($"Index {i} is out of range (length {list.Count}).");
                return list[i];
            }
            case string text:
            {
                var i = checked((int)ToLong(key));
                if (i < 0 || i >= text.Length) throw new PlaygroundException($"Index {i} is out of range (length {text.Length}).");
                return text[i];
            }
            case Dictionary<string, object?> dict:
            {
                var k = AsText(key);
                if (!dict.TryGetValue(k, out var value)) throw new PlaygroundException($"Key '{k}' was not found in the dictionary.");
                return value;
            }
            case VInstance instance when instance.TypeName == "Dict":
                return GetMember(instance, AsText(key));
            default:
                throw new PlaygroundException($"Value of type '{container?.GetType().Name ?? "null"}' cannot be indexed.");
        }
    }

    private static void SetIndex(object? container, object? key, object? value)
    {
        switch (container)
        {
            case List<object?> list:
            {
                var i = checked((int)ToLong(key));
                if (i < 0 || i >= list.Count) throw new PlaygroundException($"Index {i} is out of range (length {list.Count}).");
                list[i] = value;
                break;
            }
            case Dictionary<string, object?> dict:
                dict[AsText(key)] = value;
                break;
            default:
                throw new PlaygroundException("Value cannot be assigned by index.");
        }
    }

    private static object? GetMember(object? target, string member)
    {
        if (target is VInstance instance)
        {
            if (instance.Fields.TryGetValue(member, out var value)) return value;
            if (instance.TypeName == "Error" && member is "message" or "Message")
                return instance.Fields.TryGetValue("message", out var message) ? message : "";
            throw new PlaygroundException($"Unknown member '{member}' on {instance.TypeName}.");
        }
        if (target is null) throw new PlaygroundException($"Cannot read member '{member}' of null.");
        if (target is string text && member == "length") return (long)text.Length;
        throw new PlaygroundException($"Unknown member '{member}' on value {Format(target)}.");
    }

    private static void SetMember(object? target, string member, object? value)
    {
        if (target is VInstance instance) { instance.Fields[member] = value; return; }
        throw new PlaygroundException($"Cannot assign member '{member}'.");
    }

    // ------------------------------------------------------------------ member access and calls

    private object? EvalMemberAccess(IrMemberAccess member, Env env)
    {
        if (member.IsLength)
        {
            var target = Eval(member.Target!, env);
            return target switch
            {
                string text => (long)text.Length,
                List<object?> list => (long)list.Count,
                HashSet<object?> set => (long)set.Count,
                Dictionary<string, object?> dict => (long)dict.Count,
                null => throw new PlaygroundException("Cannot read length of null."),
                _ => throw new PlaygroundException($"Value of type '{target.GetType().Name}' has no length."),
            };
        }
        if (member.StaticTypeName is not null)
        {
            var staticType = Normalize(member.StaticTypeName);
            var shortType = ShortName(staticType);
            if (_enums.TryGetValue(shortType, out var members) && members.TryGetValue(member.MemberName, out var enumValue))
                return new VEnumValue { TypeName = shortType, Name = member.MemberName, Value = enumValue };
            if (shortType == "Math" && staticType.StartsWith("Veyra.Std."))
            {
                var name = member.MemberName.ToLowerInvariant();
                if (name is "pi" or "e" or "tau") return name == "pi" ? Math.PI : name == "e" ? Math.E : Math.Tau;
            }
            if (shortType == "Int32" || shortType == "Int64")
            {
                if (member.MemberName == "MaxValue") return shortType == "Int32" ? (long)int.MaxValue : long.MaxValue;
                if (member.MemberName == "MinValue") return shortType == "Int32" ? (long)int.MinValue : long.MinValue;
            }
            if (shortType == "Double")
            {
                if (member.MemberName == "MaxValue") return double.MaxValue;
                if (member.MemberName == "MinValue") return double.MinValue;
            }
            if (shortType == "String" && member.MemberName == "Empty") return "";
            if (_staticFields.TryGetValue(shortType, out var fields) && fields.TryGetValue(member.MemberName, out var staticValue))
                return staticValue;
            throw new PlaygroundException($"Static member '{member.MemberName}' on '{staticType}' is not available in the Playground.");
        }
        if (member.Target is null) return env.Get(member.MemberName);
        return GetMember(Eval(member.Target, env), member.MemberName);
    }

    private List<object?> EvaluateCallArguments(IrCall call, Env env)
    {
        var evaluated = call.Arguments.Select(a => Eval(a, env)).ToList();
        if (!call.IsVariadic) return evaluated;
        var result = new List<object?>();
        var start = call.VariadicArgumentStart;
        for (var i = 0; i < start && i < evaluated.Count; i++) result.Add(evaluated[i]);
        if (call.VariadicPassesList)
        {
            if (start < evaluated.Count) result.Add(evaluated[start]);
            else result.Add(new List<object?>());
            return result;
        }
        var packed = new List<object?>();
        var elementType = call.VariadicElementType ?? PrimitiveType.Dynamic;
        for (var i = start; i < evaluated.Count; i++)
            packed.Add(ConvertValue(evaluated[i], ConversionKind.Numeric, elementType));
        result.Add(packed);
        return result;
    }

    private object? RequestInput(IrCall call, Env env)
    {
        var message = call.Arguments.Count > 0 ? Eval(call.Arguments[0], env) : "";
        var prompt = message is null ? "null" : Format(message);
        var target = call.InputType ?? call.Type;
        if (_inputIndex >= _inputs.Count)
        {
            AppendOutput(prompt);
            throw new InputRequestedException(prompt, _output.ToString());
        }
        var line = _inputs[_inputIndex++];
        AppendOutput(prompt);
        AppendOutput(line + "\n");
        try
        {
            var parsed = VeyraInput.ParseLine(line, target.DisplayName);
            return ConvertValue(parsed, ConversionKind.Numeric, target);
        }
        catch (VeyraError error)
        {
            throw new PlaygroundException(error.Message);
        }
        catch (OverflowException)
        {
            throw new PlaygroundException($"Input value '{line}' is out of range for '{target.DisplayName}'.");
        }
    }

    private object? EvalCall(IrCall call, Env env)
    {
        switch (call.Kind)
        {
            case CallKind.StdInput:
                return RequestInput(call, env);
            case CallKind.Range:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                long start = 0, end, step = 1;
                if (args.Count == 1) end = ToLong(args[0]);
                else
                {
                    start = ToLong(args[0]);
                    end = args.Count > 1 ? ToLong(args[1]) : start;
                    if (args.Count >= 3) step = ToLong(args[2]);
                }
                if (step == 0) throw new PlaygroundException("Range step cannot be zero.");
                return VeyraRange.Create(start, end, step, call.RangeInclusive);
            }
            case CallKind.NumericConversion:
                return ConvertNumeric(Eval(call.Arguments[0], env), call.Type);
            case CallKind.UserFunction:
            {
                var key = call.Function?.CSharpName ?? "";
                var args = EvaluateCallArguments(call, env);
                if (!_functions.TryGetValue(key, out var list))
                    throw new PlaygroundException($"Function '{call.Function?.Name ?? key}' is not available in the Playground.");
                var fn = PickOverload(list, args.Count, call.Function);
                return Invoke(fn, null, null, args);
            }
            case CallKind.UserMethod:
            {
                var args = EvaluateCallArguments(call, env);
                object? receiver = null;
                var owner = call.Function?.Owner?.Name ?? "";
                if (call.Target is not null)
                {
                    if (call.Function?.IsStatic == true && call.Target is IrName targetName && targetName.Kind == IrNameKind.Local)
                        receiver = null; // static method accessed through class name
                    else if (call.Target is IrSuper) receiver = _self;
                    else receiver = Eval(call.Target, env);
                }
                else if (call.Function is { IsStatic: false }) receiver = _self;
                if (!ReferenceEquals(receiver, null) && receiver is not VInstance)
                    throw new PlaygroundException($"Cannot call method '{call.Function?.Name}' on non-object value.");
                var instance = receiver as VInstance;
                var runtimeOwner = instance?.TypeName ?? owner;
                var methodName = call.Function?.Name ?? "";
                if (call.Target is IrSuper && _selfType is not null)
                {
                    var baseName = FindClassBase(_selfType) ?? runtimeOwner;
                    runtimeOwner = baseName;
                }
                var method = ResolveMethod(runtimeOwner, methodName, args.Count, call.Function);
                if (method is null)
                    throw new PlaygroundException($"Method '{methodName}' was not found on '{runtimeOwner}'.");
                return Invoke(method, call.Function?.IsStatic == true ? null : (instance ?? (call.Function?.IsStatic == true ? null : _self)), runtimeOwner, args);
            }
            case CallKind.Constructor:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return Construct(call.ConstructedType?.CSharpTypeName ?? "", args);
            }
            case CallKind.ExternalConstructor:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return ConstructExternal(Normalize(call.DeclaringTypeCsName), args);
            }
            case CallKind.BuiltinPrint:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                AppendOutput(string.Join(" ", args.Select(Format)) + "\n");
                return null;
            }
            case CallKind.StdFunction:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return CallLegacyStd(call.MemberCsName ?? "", args);
            }
            case CallKind.CollectionMethod:
            {
                var receiver = Eval(call.Target!, env);
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return CallCollection(call.CollectionMethod, receiver, args);
            }
            case CallKind.ExternalStatic:
            {
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return CallExternalStatic(Normalize(call.DeclaringTypeCsName), call.MemberCsName ?? "", args);
            }
            case CallKind.ExternalInstance:
            {
                var receiver = call.Target is null ? _self : Eval(call.Target, env);
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return CallExternalInstance(receiver, Normalize(call.DeclaringTypeCsName), call.MemberCsName ?? "", args);
            }
            case CallKind.DelegateInvoke:
            {
                var target = Eval(call.Target!, env);
                var args = call.Arguments.Select(a => Eval(a, env)).ToList();
                return InvokeDelegate(target, args);
            }
            case CallKind.NativeFunction:
                throw new PlaygroundException("Native library calls are not available in the browser Playground.");
            default:
                throw new PlaygroundException("Unsupported call kind in Playground.");
        }
    }

    private string? FindClassBase(string className)
    {
        return _classes.TryGetValue(className, out var cls) ? cls.BaseClassName : null;
    }

    private IrFunction? ResolveMethod(string runtimeType, string name, int argumentCount, FunctionSymbol? expected = null)
    {
        var current = runtimeType;
        var guard = 0;
        while (!string.IsNullOrEmpty(current) && guard++ < 64)
        {
            var key = current + "::" + name;
            if (_methods.TryGetValue(key, out var list))
            {
                var match = PickOverloadOrNull(list, argumentCount, expected);
                if (match is not null) return match;
            }
            current = FindClassBase(current) ?? "";
        }
        return null;
    }

    private static bool SignatureMatches(IrFunction function, FunctionSymbol? expected)
    {
        if (expected is null || function.Parameters.Count != expected.Parameters.Count) return false;
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (!string.Equals(function.Parameters[i].Type.DisplayName, expected.Parameters[i].Type.DisplayName, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static IrFunction PickOverload(List<IrFunction> list, int argumentCount, FunctionSymbol? expected = null)
    {
        if (expected is not null)
        {
            foreach (var fn in list)
                if (SignatureMatches(fn, expected)) return fn;
        }
        return PickOverloadOrNull(list, argumentCount, expected) ?? list[0];
    }

    private static IrFunction? PickOverloadOrNull(List<IrFunction> list, int argumentCount, FunctionSymbol? expected = null)
    {
        if (expected is not null)
        {
            foreach (var fn in list)
                if (SignatureMatches(fn, expected)) return fn;
        }
        foreach (var fn in list)
        {
            if (fn.Parameters.Count > 0 && fn.Parameters[^1].IsVariadic && fn.Parameters.Count - 1 <= argumentCount) return fn;
            if (fn.Parameters.Count == argumentCount) return fn;
            if (fn.Parameters.Count > 0 && fn.Parameters[^1].Type.Kind == TypeKind.Dynamic && fn.Parameters.Count - 1 <= argumentCount) return fn;
        }
        return null;
    }

    private object? Invoke(IrFunction function, object? self, string? selfType, List<object?> args)
    {
        if (++_depth > MaxCallDepth) throw new PlaygroundException("Execution stopped: maximum call depth exceeded.");
        var savedSelf = _self;
        var savedType = _selfType;
        try
        {
            _self = self;
            _selfType = self is VInstance instance ? instance.TypeName : selfType;
            var env = new Env(_globals);
            for (var i = 0; i < function.Parameters.Count; i++)
                env.Define(function.Parameters[i].Name, i < args.Count ? ConvertValue(args[i], ConversionKind.None, function.Parameters[i].Type) : null);
            foreach (var hoisted in function.HoistedDeclarations)
                env.Define(hoisted.Name, DefaultValue(hoisted.Type));
            try
            {
                if (function.ExpressionBody is not null) return ConvertReturn(Eval(function.ExpressionBody, env), function.ReturnType);
                if (function.Body is not null) ExecuteBlock(function.Body, env);
                return null;
            }
            catch (ReturnSignal signal)
            {
                return ConvertReturn(signal.Value, function.ReturnType);
            }
        }
        finally
        {
            _self = savedSelf;
            _selfType = savedType;
            _depth--;
        }
    }

    private static object? ConvertReturn(object? value, VeyraType type)
    {
        if (value is null) return null;
        return ConvertValue(value, ConversionKind.Numeric, type);
    }

    private object? InvokeDelegate(object? target, List<object?> args)
    {
        if (target is not VClosure closure) throw new PlaygroundException("Value is not callable.");
        if (++_depth > MaxCallDepth) throw new PlaygroundException("Execution stopped: maximum call depth exceeded.");
        var savedSelf = _self;
        var savedType = _selfType;
        try
        {
            _self = closure.Self;
            _selfType = closure.OwnerType;
            var env = new Env(closure.Captured);
            for (var i = 0; i < closure.Lambda.Parameters.Count; i++)
                env.Define(closure.Lambda.Parameters[i].Name, i < args.Count ? args[i] : null);
            foreach (var hoisted in closure.Lambda.HoistedDeclarations)
                env.Define(hoisted.Name, DefaultValue(hoisted.Type));
            try
            {
                ExecuteBlock(closure.Lambda.Body, env);
                return null;
            }
            catch (ReturnSignal signal)
            {
                return signal.Value;
            }
        }
        finally
        {
            _self = savedSelf;
            _selfType = savedType;
            _depth--;
        }
    }

    private object? Construct(string typeName, List<object?> args)
    {
        if (_classes.TryGetValue(typeName, out var cls))
        {
            var instance = new VInstance(typeName);
            var ctorEnv = new Env(_globals);
            for (var i = 0; i < cls.ConstructorParameters.Count; i++)
                ctorEnv.Define(cls.ConstructorParameters[i].Name, i < args.Count ? args[i] : null);
            if (!string.IsNullOrEmpty(cls.BaseClassName) && _classes.TryGetValue(cls.BaseClassName!, out var baseClass))
            {
                var baseArgs = cls.BaseArguments.Count > 0
                    ? cls.BaseArguments.Select(a => Eval(a, ctorEnv)).ToList()
                    : args.Take(baseClass.ConstructorParameters.Count).ToList();
                InitializeClassFields(instance, baseClass, baseArgs);
            }
            InitializeClassFields(instance, cls, args);
            return instance;
        }
        if (_structs.TryGetValue(typeName, out var st))
        {
            var instance = new VInstance(typeName);
            var fields = st.Fields.Where(f => !f.IsStatic).ToList();
            for (var i = 0; i < fields.Count; i++)
                instance.Fields[fields[i].Name] = i < args.Count ? args[i] : DefaultValue(fields[i].Type);
            return instance;
        }
        if (typeName is "VeyraError" or "Error")
        {
            var instance = new VInstance("Error");
            instance.Fields["message"] = args.Count > 0 ? AsText(args[0]) : "";
            return instance;
        }
        return ConstructExternal(typeName, args);
    }

    private void InitializeClassFields(VInstance instance, IrClass cls, List<object?> args)
    {
        var savedSelf = _self;
        var savedType = _selfType;
        try
        {
            _self = instance;
            _selfType = instance.TypeName;
            var fieldEnv = new Env(_globals);
            for (var i = 0; i < cls.ConstructorParameters.Count; i++)
                fieldEnv.Define(cls.ConstructorParameters[i].Name, i < args.Count ? args[i] : null);
            for (var i = 0; i < cls.ConstructorFieldNames.Count && i < cls.ConstructorParameters.Count; i++)
                instance.Fields[cls.ConstructorFieldNames[i]] = i < args.Count ? args[i] : null;
            foreach (var field in cls.Fields.Where(f => !f.IsStatic))
            {
                if (field.Initializer is not null)
                {
                    var value = Eval(field.Initializer, fieldEnv);
                    var converted = ConvertValue(value, ConversionKind.None, field.Type);
                    if (field.IsConstructorParameter && field.Initializer is not null && cls.ConstructorFieldNames.Contains(field.Name) && instance.Fields.ContainsKey(field.Name))
                        continue;
                    instance.Fields[field.Name] = converted;
                }
                else if (!instance.Fields.ContainsKey(field.Name))
                {
                    instance.Fields[field.Name] = DefaultValue(field.Type);
                }
            }
        }
        finally
        {
            _self = savedSelf;
            _selfType = savedType;
        }
    }

    private object? ConstructExternal(string typeName, List<object?> args)
    {
        switch (ShortName(typeName))
        {
            case "VeyraError":
            case "Error":
            {
                var instance = new VInstance("Error");
                instance.Fields["message"] = args.Count > 0 ? AsText(args[0]) : "";
                return instance;
            }
            case "StringBuilder":
            {
                var instance = new VInstance("StringBuilder");
                instance.Fields["value"] = args.Count > 0 ? AsText(args[0]) : "";
                return instance;
            }
            default:
                throw new PlaygroundException($"Type '{typeName}' is not available in the Playground.");
        }
    }

    // ------------------------------------------------------------------ collection methods

    private object? CallCollection(CollectionMethodKind method, object? receiver, List<object?> args)
    {
        switch (method)
        {
            case CollectionMethodKind.ListAdd:
            case CollectionMethodKind.DynamicAdd:
                if (receiver is List<object?> addList) { addList.Add(args[0]); return null; }
                if (receiver is HashSet<object?> addSet) return addSet.Add(args[0]);
                break;
            case CollectionMethodKind.ListInsert:
            case CollectionMethodKind.DynamicInsert:
                if (receiver is List<object?> insertList) { insertList.Insert(checked((int)ToLong(args[0])), args[1]); return null; }
                break;
            case CollectionMethodKind.ListRemove:
            case CollectionMethodKind.DynamicRemove:
                if (receiver is List<object?> removeList)
                {
                    var index = removeList.FindIndex(item => ValueEquals(item, args[0]));
                    if (index >= 0) { removeList.RemoveAt(index); return true; }
                    return false;
                }
                if (receiver is HashSet<object?> removeSet) return removeSet.Remove(args[0]);
                break;
            case CollectionMethodKind.ListRemoveAt:
            case CollectionMethodKind.DynamicRemoveAt:
                if (receiver is List<object?> removeAtList) { removeAtList.RemoveAt(checked((int)ToLong(args[0]))); return null; }
                break;
            case CollectionMethodKind.ListContains:
            case CollectionMethodKind.DynamicContains:
            case CollectionMethodKind.ArrayContains:
                if (receiver is List<object?> containsList) return containsList.Any(item => ValueEquals(item, args[0]));
                if (receiver is HashSet<object?> containsSet) return containsSet.Contains(args[0]);
                if (receiver is string containsText) return containsText.Contains(AsText(args[0]), StringComparison.Ordinal);
                break;
            case CollectionMethodKind.ListIndexOf:
            case CollectionMethodKind.DynamicIndexOf:
            case CollectionMethodKind.ArrayIndexOf:
                if (receiver is List<object?> indexList) return (long)indexList.FindIndex(item => ValueEquals(item, args[0]));
                break;
            case CollectionMethodKind.ListClear:
            case CollectionMethodKind.DynamicClear:
                if (receiver is List<object?> clearList) { clearList.Clear(); return null; }
                if (receiver is HashSet<object?> clearSet) { clearSet.Clear(); return null; }
                break;
            case CollectionMethodKind.ListForEach:
                if (receiver is List<object?> forEachList)
                {
                    foreach (var item in forEachList) InvokeDelegate(args[0], new List<object?> { item });
                    return null;
                }
                break;
            case CollectionMethodKind.ListMap:
                if (receiver is List<object?> mapList)
                    return mapList.Select(item => InvokeDelegate(args[0], new List<object?> { item })).ToList();
                break;
            case CollectionMethodKind.ListFilter:
                if (receiver is List<object?> filterList)
                    return filterList.Where(item => ToBool(InvokeDelegate(args[0], new List<object?> { item }))).ToList();
                break;
            case CollectionMethodKind.ListAny:
                if (receiver is List<object?> anyList)
                    return anyList.Any(item => ToBool(InvokeDelegate(args[0], new List<object?> { item })));
                break;
            case CollectionMethodKind.ListAll:
                if (receiver is List<object?> allList)
                    return allList.All(item => ToBool(InvokeDelegate(args[0], new List<object?> { item })));
                break;
            case CollectionMethodKind.ListReduce:
                if (receiver is List<object?> reduceList)
                {
                    var accumulator = args[0];
                    foreach (var item in reduceList) accumulator = InvokeDelegate(args[1], new List<object?> { accumulator, item });
                    return accumulator;
                }
                break;
            case CollectionMethodKind.SetAdd:
                if (receiver is HashSet<object?> setAdd) return setAdd.Add(args[0]);
                break;
            case CollectionMethodKind.SetRemove:
                if (receiver is HashSet<object?> setRemove) return setRemove.Remove(args[0]);
                break;
            case CollectionMethodKind.SetContains:
                if (receiver is HashSet<object?> setContains) return setContains.Contains(args[0]);
                break;
            case CollectionMethodKind.SetClear:
                if (receiver is HashSet<object?> setClear) { setClear.Clear(); return null; }
                break;
            case CollectionMethodKind.DictGet:
            case CollectionMethodKind.DictSet:
            {
                if (receiver is Dictionary<string, object?> dict)
                {
                    var key = AsText(args[0]);
                    if (method == CollectionMethodKind.DictGet) return dict.TryGetValue(key, out var value) ? value : throw new PlaygroundException($"Key '{key}' was not found in the dictionary.");
                    dict[key] = args[1];
                    return null;
                }
                break;
            }
            case CollectionMethodKind.DictContains:
                if (receiver is Dictionary<string, object?> dictContains) return dictContains.ContainsKey(AsText(args[0]));
                break;
            case CollectionMethodKind.DictRemove:
                if (receiver is Dictionary<string, object?> dictRemove) return dictRemove.Remove(AsText(args[0]));
                break;
            case CollectionMethodKind.DictClear:
                if (receiver is Dictionary<string, object?> dictClear) { dictClear.Clear(); return null; }
                break;
            case CollectionMethodKind.DictKeys:
                if (receiver is Dictionary<string, object?> dictKeys) return dictKeys.Keys.Cast<object?>().ToList();
                break;
            case CollectionMethodKind.DictValues:
                if (receiver is Dictionary<string, object?> dictValues) return dictValues.Values.ToList();
                break;
        }
        throw new PlaygroundException($"Collection method '{method}' is not supported for value {Format(receiver)}.");
    }

    // ------------------------------------------------------------------ standard library and .NET interop

    private object? CallLegacyStd(string name, List<object?> args)
    {
        switch (name)
        {
            case "toString": return Format(args.Count > 0 ? args[0] : null);
            case "parseInt": return long.TryParse(AsText(args[0]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : throw new PlaygroundException($"Cannot parse '{AsText(args[0])}' as int.");
            case "parseFloat": return double.TryParse(AsText(args[0]), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : throw new PlaygroundException($"Cannot parse '{AsText(args[0])}' as float.");
            case "sqrt": return Math.Sqrt(ToDouble(args[0]));
            case "pow": return Math.Pow(ToDouble(args[0]), ToDouble(args[1]));
            case "abs": return args[0] is double or float ? Math.Abs(ToDouble(args[0])) : Math.Abs(ToLong(args[0]));
            case "floor": return Math.Floor(ToDouble(args[0]));
            case "ceil": return Math.Ceiling(ToDouble(args[0]));
            case "round": return Math.Round(ToDouble(args[0]));
            case "min": return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Min(ToDouble(args[0]), ToDouble(args[1])) : Math.Min(ToLong(args[0]), ToLong(args[1]));
            case "max": return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Max(ToDouble(args[0]), ToDouble(args[1])) : Math.Max(ToLong(args[0]), ToLong(args[1]));
            case "random": return Random.Shared.NextDouble();
            case "now": return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            case "sleep": return null;
            case "panic": throw new PlaygroundException(AsText(args[0]));
            case "assert":
                if (args.Count == 0 || !ToBool(args[0])) throw new PlaygroundException(args.Count > 1 ? AsText(args[1]) : "Assertion failed.");
                return null;
            case "exit": throw new PlaygroundException($"Program called exit({(args.Count > 0 ? args[0] : 0)}).");
            case "readLine":
            case "readFile":
            case "writeFile":
            case "appendFile":
            case "fileExists":
            case "directoryExists":
            case "deleteFile":
                throw new PlaygroundException($"'{name}' uses the local file system, which is not available in the browser Playground.");
            default:
                throw new PlaygroundException($"Standard function '{name}' is not available in the Playground.");
        }
    }

    private object? CallExternalStatic(string typeName, string member, List<object?> args)
    {
        var shortType = ShortName(typeName);
        if (typeName.StartsWith("Veyra.Std.", StringComparison.Ordinal)) return CallStdModule(shortType, member, args);
        if (typeName.StartsWith("Veyra.Runtime.Std", StringComparison.Ordinal)) return CallLegacyStd(member, args);
        switch (shortType)
        {
            case "Console":
                if (member == "WriteLine")
                {
                    AppendOutput((args.Count == 0 ? "" : string.Join(" ", args.Select(Format))) + "\n");
                    return null;
                }
                if (member == "Write")
                {
                    AppendOutput(args.Count == 0 ? "" : string.Join(" ", args.Select(Format)));
                    return null;
                }
                break;
            case "Math":
                if (member == "Sqrt") return Math.Sqrt(ToDouble(args[0]));
                if (member == "Pow") return Math.Pow(ToDouble(args[0]), ToDouble(args[1]));
                if (member == "Abs") return args[0] is double or float ? Math.Abs(ToDouble(args[0])) : Math.Abs(ToLong(args[0]));
                if (member == "Min") return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Min(ToDouble(args[0]), ToDouble(args[1])) : Math.Min(ToLong(args[0]), ToLong(args[1]));
                if (member == "Max") return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Max(ToDouble(args[0]), ToDouble(args[1])) : Math.Max(ToLong(args[0]), ToLong(args[1]));
                if (member == "Floor") return Math.Floor(ToDouble(args[0]));
                if (member == "Ceiling") return Math.Ceiling(ToDouble(args[0]));
                if (member == "Round") return Math.Round(ToDouble(args[0]));
                if (member == "Truncate") return Math.Truncate(ToDouble(args[0]));
                if (member == "Sign") return (long)Math.Sign(ToDouble(args[0]));
                if (member == "Sin") return Math.Sin(ToDouble(args[0]));
                if (member == "Cos") return Math.Cos(ToDouble(args[0]));
                if (member == "Tan") return Math.Tan(ToDouble(args[0]));
                if (member == "Log") return args.Count > 1 ? Math.Log(ToDouble(args[0]), ToDouble(args[1])) : Math.Log(ToDouble(args[0]));
                if (member == "Log10") return Math.Log10(ToDouble(args[0]));
                if (member == "Log2") return Math.Log2(ToDouble(args[0]));
                if (member == "Exp") return Math.Exp(ToDouble(args[0]));
                break;
            case "String":
                if (member == "IsNullOrEmpty") return args.Count == 0 || string.IsNullOrEmpty(args[0] as string);
                if (member == "IsNullOrWhiteSpace") return args.Count == 0 || string.IsNullOrWhiteSpace(args[0] as string);
                if (member == "Join") return string.Join(AsText(args[0]), (args.Count > 1 ? Enumerate(args[1]) : Enumerable.Empty<object?>()).Select(Format));
                if (member == "Concat") return string.Concat(args.Select(AsText));
                if (member == "Format")
                {
                    var format = AsText(args[0]);
                    for (var i = 1; i < args.Count; i++) format = format.Replace("{" + (i - 1) + "}", Format(args[i]));
                    return format;
                }
                break;
            case "Int32":
            case "Int64":
                if (member == "Parse") return long.Parse(AsText(args[0]), CultureInfo.InvariantCulture);
                break;
            case "Double":
                if (member == "Parse") return double.Parse(AsText(args[0]), NumberStyles.Float, CultureInfo.InvariantCulture);
                break;
            case "Convert":
                if (member is "ToInt32" or "ToInt64") return ToLong(args[0]);
                if (member == "ToDouble") return ToDouble(args[0]);
                if (member == "ToString") return Format(args[0]);
                break;
            case "Char":
                if (member == "IsDigit") return AsText(args[0]).Length > 0 && char.IsDigit(AsText(args[0])[0]);
                if (member == "IsLetter") return AsText(args[0]).Length > 0 && char.IsLetter(AsText(args[0])[0]);
                if (member == "IsWhiteSpace") return AsText(args[0]).Length > 0 && char.IsWhiteSpace(AsText(args[0])[0]);
                if (member == "ToUpperInvariant") return char.ToUpperInvariant(AsText(args[0])[0]);
                if (member == "ToLowerInvariant") return char.ToLowerInvariant(AsText(args[0])[0]);
                break;
            case "Enumerable":
                if (member == "Range")
                    return Enumerable.Range((int)ToLong(args[0]), (int)ToLong(args[1])).Select(i => (object?)(long)i).ToList();
                if (member == "Repeat")
                    return Enumerable.Repeat(args[1], (int)ToLong(args[0])).ToList();
                break;
        }
        throw new PlaygroundException($"External method '{typeName}.{member}' is not supported in the browser Playground.");
    }

    private object? CallStdModule(string module, string member, List<object?> args)
    {
        switch (module)
        {
            case "Text":
                return CallText(member, args);
            case "Math":
                return CallStdMath(member, args);
            case "Collections":
                return CallCollections(member, args);
            case "Env":
                if (member is "Get" or "GetVariable" or "GetEnvironmentVariable") return "";
                throw new PlaygroundException("Environment variables are not available in the browser Playground.");
            case "Time":
                if (member is "NowMillis" or "UnixMillis" or "Timestamp" or "Now") return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                throw new PlaygroundException($"Time function '{member}' is not available in the Playground.");
            case "Json":
                throw new PlaygroundException($"Json function '{member}' is not available in the browser Playground; build JSON strings with text functions instead.");
            case "Browser":
                throw new PlaygroundException("std.browser is available only in applications published with 'veyra publish --runtime browser-wasm'. Playground programs cannot access the website's JavaScript context.");
            case "Io":
                throw new PlaygroundException("std.io file system functions are not available in the browser Playground.");
            default:
                throw new PlaygroundException($"Standard module '{module}' is not available in the Playground.");
        }
    }

    private object? CallText(string member, List<object?> args)
    {
        var text = args.Count > 0 ? AsText(args[0]) : "";
        switch (member)
        {
            case "ToUpper": return text.ToUpperInvariant();
            case "ToLower": return text.ToLowerInvariant();
            case "Trim": return text.Trim();
            case "TrimStart": return text.TrimStart();
            case "TrimEnd": return text.TrimEnd();
            case "StartsWith": return text.StartsWith(AsText(args[1]), StringComparison.Ordinal);
            case "EndsWith": return text.EndsWith(AsText(args[1]), StringComparison.Ordinal);
            case "Contains": return text.Contains(AsText(args[1]), StringComparison.Ordinal);
            case "Replace": return text.Replace(AsText(args[1]), AsText(args[2]));
            case "Split": return text.Split(AsText(args[1])).Cast<object?>().ToList();
            case "SplitWhitespace": return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Cast<object?>().ToList();
            case "Join": return string.Join(args.Count > 1 ? AsText(args[1]) : "", Enumerate(args[0]).Select(Format));
            case "Capitalize": return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
            case "IsDigit": return args[0] is char dc ? char.IsDigit(dc) : char.IsDigit(text.Length > 0 ? text[0] : '\0');
            case "IsLetter": return args[0] is char lc ? char.IsLetter(lc) : char.IsLetter(text.Length > 0 ? text[0] : '\0');
            case "IsWhitespace": return args[0] is char wc ? char.IsWhiteSpace(wc) : char.IsWhiteSpace(text.Length > 0 ? text[0] : '\0');
            case "ParseInt": return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt) ? parsedInt : throw new PlaygroundException($"Cannot parse int from '{text}'.");
            case "ParseLong": return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong) ? parsedLong : throw new PlaygroundException($"Cannot parse long from '{text}'.");
            case "ParseFloat": return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedFloat) ? parsedFloat : throw new PlaygroundException($"Cannot parse double from '{text}'.");
            case "TryParseInt": return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tryInt) ? tryInt : null;
            case "TryParseFloat": return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var tryFloat) ? tryFloat : null;
            case "Format": return FormatTemplate(text, args.Count > 1 ? args[1] : null);
            case "Substring": return args.Count > 2 ? text.Substring((int)ToLong(args[1]), (int)ToLong(args[2])) : text[(int)ToLong(args[1])..];
            case "IndexOf": return (long)text.IndexOf(AsText(args[1]), StringComparison.Ordinal);
            case "LastIndexOf": return (long)text.LastIndexOf(AsText(args[1]), StringComparison.Ordinal);
            case "Repeat": return string.Concat(Enumerable.Repeat(text, (int)ToLong(args[1])));
            case "PadLeft": return text.PadLeft((int)ToLong(args[1]), args.Count > 2 ? AsText(args[2])[0] : ' ');
            case "PadRight": return text.PadRight((int)ToLong(args[1]), args.Count > 2 ? AsText(args[2])[0] : ' ');
            case "Length": return (long)text.Length;
            case "Reverse":
            {
                var chars = text.ToCharArray();
                Array.Reverse(chars);
                return new string(chars);
            }
            case "IsNullOrEmpty": return string.IsNullOrEmpty(text);
            case "IsNullOrWhiteSpace": return string.IsNullOrWhiteSpace(text);
            case "CharAt": return text[(int)ToLong(args[1])];
            default: throw new PlaygroundException($"Text function '{member}' is not available in the Playground.");
        }
    }

    private static string FormatTemplate(string template, object? value)
    {
        var values = new List<object?>();
        if (value is null or string or Dictionary<string, object?>) values.Add(value);
        else if (value is System.Collections.IEnumerable enumerable) foreach (var item in enumerable) values.Add(item);
        else values.Add(value);
        var result = new StringBuilder();
        var automatic = 0;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{') { result.Append('{'); i++; continue; }
                var close = template.IndexOf('}', i + 1);
                if (close < 0) throw new PlaygroundException($"Invalid format string: unclosed '{{' at position {i}.");
                var token = template[(i + 1)..close].Trim();
                int index;
                if (token.Length == 0) index = automatic++;
                else if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out index))
                    throw new PlaygroundException($"Invalid format placeholder '{{{token}}}' at position {i}.");
                if (index < 0 || index >= values.Count)
                    throw new PlaygroundException($"Format placeholder '{{{token}}}' needs argument {index}, but {values.Count} argument(s) were given.");
                result.Append(Format(values[index]));
                i = close;
                continue;
            }
            if (c == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}') { result.Append('}'); i++; continue; }
                throw new PlaygroundException($"Invalid format string: unmatched '}}' at position {i}.");
            }
            result.Append(c);
        }
        return result.ToString();
    }

    private object? CallStdMath(string member, List<object?> args)
    {
        switch (member)
        {
            case "Sqrt": return Math.Sqrt(ToDouble(args[0]));
            case "Pow": return Math.Pow(ToDouble(args[0]), ToDouble(args[1]));
            case "Abs": return args[0] is double or float ? Math.Abs(ToDouble(args[0])) : Math.Abs(ToLong(args[0]));
            case "Floor": return Math.Floor(ToDouble(args[0]));
            case "Ceil": return Math.Ceiling(ToDouble(args[0]));
            case "Round": return args.Count > 1 ? Math.Round(ToDouble(args[0]), (int)ToLong(args[1])) : Math.Round(ToDouble(args[0]));
            case "Trunc": return Math.Truncate(ToDouble(args[0]));
            case "Sign": return (long)Math.Sign(ToDouble(args[0]));
            case "Min": return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Min(ToDouble(args[0]), ToDouble(args[1])) : Math.Min(ToLong(args[0]), ToLong(args[1]));
            case "Max": return IsFloating(args[0]) || IsFloating(args[1]) ? Math.Max(ToDouble(args[0]), ToDouble(args[1])) : Math.Max(ToLong(args[0]), ToLong(args[1]));
            case "Clamp":
                if (IsFloating(args[0]) || IsFloating(args[1]) || IsFloating(args[2]))
                    return Math.Clamp(ToDouble(args[0]), ToDouble(args[1]), ToDouble(args[2]));
                return Math.Clamp(ToLong(args[0]), ToLong(args[1]), ToLong(args[2]));
            case "Lerp": return ToDouble(args[0]) + (ToDouble(args[1]) - ToDouble(args[0])) * ToDouble(args[2]);
            case "InverseLerp":
            {
                var start = ToDouble(args[0]); var end = ToDouble(args[1]); var value = ToDouble(args[2]);
                return end == start ? 0.0 : (value - start) / (end - start);
            }
            case "MapRange":
                return ToDouble(args[3]) + (ToDouble(args[4]) - ToDouble(args[3])) *
                    ((ToDouble(args[0]) - ToDouble(args[1])) / (ToDouble(args[2]) - ToDouble(args[1])));
            case "Degrees": return ToDouble(args[0]) * (180.0 / Math.PI);
            case "Radians": return ToDouble(args[0]) * (Math.PI / 180.0);
            case "Sin": return Math.Sin(ToDouble(args[0]));
            case "Cos": return Math.Cos(ToDouble(args[0]));
            case "Tan": return Math.Tan(ToDouble(args[0]));
            case "Asin": return Math.Asin(ToDouble(args[0]));
            case "Acos": return Math.Acos(ToDouble(args[0]));
            case "Atan": return Math.Atan(ToDouble(args[0]));
            case "Atan2": return Math.Atan2(ToDouble(args[0]), ToDouble(args[1]));
            case "Log": return args.Count > 1 ? Math.Log(ToDouble(args[0]), ToDouble(args[1])) : Math.Log(ToDouble(args[0]));
            case "Log10": return Math.Log10(ToDouble(args[0]));
            case "Log2": return Math.Log2(ToDouble(args[0]));
            case "Exp": return Math.Exp(ToDouble(args[0]));
            case "Random": return Random.Shared.NextDouble();
            case "RandomInt": return (long)Random.Shared.Next((int)ToLong(args[0]), (int)ToLong(args[1]));
            case "RandomRange": return ToDouble(args[0]) + Random.Shared.NextDouble() * (ToDouble(args[1]) - ToDouble(args[0]));
            case "Seed": return null;
            default: throw new PlaygroundException($"Math function '{member}' is not available in the Playground.");
        }
    }

    private object? CallCollections(string member, List<object?> args)
    {
        switch (member)
        {
            case "Range":
            {
                var start = ToLong(args[0]); var count = ToLong(args[1]);
                if (count < 0) throw new PlaygroundException("Range count must not be negative.");
                var result = new List<object?>();
                for (var i = 0L; i < count; i++) result.Add(start + i);
                return result;
            }
            case "ListOf":
            case "ToList":
                return args.Count > 0 ? Enumerate(args[0]).ToList() : new List<object?>();
            case "SetOf":
                return new HashSet<object?>(args);
            case "Reverse":
                if (args[0] is List<object?> list) { list.Reverse(); return list; }
                break;
            case "Sort":
                if (args[0] is List<object?> sortList)
                {
                    sortList.Sort((a, b) => Compare(a, b));
                    return sortList;
                }
                break;
            case "First":
                if (args[0] is List<object?> firstList) return firstList.Count > 0 ? firstList[0] : throw new PlaygroundException("Collection is empty.");
                break;
            case "Last":
                if (args[0] is List<object?> lastList) return lastList.Count > 0 ? lastList[^1] : throw new PlaygroundException("Collection is empty.");
                break;
            case "Distinct":
                return Enumerate(args[0]).Distinct().ToList();
            case "Concat":
            {
                var combined = new List<object?>();
                if (args.Count > 0) combined.AddRange(Enumerate(args[0]));
                if (args.Count > 1) combined.AddRange(Enumerate(args[1]));
                return combined;
            }
            case "Union":
            {
                var union = new HashSet<object?>();
                foreach (var item in Enumerate(args[0])) union.Add(item);
                foreach (var item in Enumerate(args[1])) union.Add(item);
                return union;
            }
            case "Intersect":
            {
                var second = args.Count > 1 ? new HashSet<object?>(Enumerate(args[1])) : new HashSet<object?>();
                return new HashSet<object?>(Enumerate(args[0]).Where(second.Contains));
            }
            case "Except":
            {
                var excluded = args.Count > 1 ? new HashSet<object?>(Enumerate(args[1])) : new HashSet<object?>();
                return new HashSet<object?>(Enumerate(args[0]).Where(item => !excluded.Contains(item)));
            }
            case "Keys":
                if (args[0] is Dictionary<string, object?> keyDict) return keyDict.Keys.Cast<object?>().ToList();
                break;
            case "Values":
                if (args[0] is Dictionary<string, object?> valueDict) return valueDict.Values.ToList();
                break;
            case "HasKey":
                if (args[0] is Dictionary<string, object?> hasDict) return hasDict.ContainsKey(AsText(args[1]));
                break;
            case "GetOrDefault":
                if (args[0] is Dictionary<string, object?> orDefaultDict)
                    return orDefaultDict.TryGetValue(AsText(args[1]), out var found) ? found : (args.Count > 2 ? args[2] : null);
                break;
            case "Count":
                return args[0] switch
                {
                    string countText => (long)countText.Length,
                    Dictionary<string, object?> countDict => (long)countDict.Count,
                    System.Collections.ICollection countCollection => (long)countCollection.Count,
                    System.Collections.IEnumerable countEnumerable => (long)Enumerate(countEnumerable).Count(),
                    _ => throw new PlaygroundException("Cannot count that value."),
                };
            case "Stack": return new List<object?>();
            case "StackPush":
                if (args[0] is List<object?> stackList) { stackList.Add(args[1]); return null; }
                break;
            case "StackPop":
                if (args[0] is List<object?> popList) { if (popList.Count == 0) throw new PlaygroundException("Cannot pop from an empty stack."); var top = popList[^1]; popList.RemoveAt(popList.Count - 1); return top; }
                break;
            case "StackPeek":
                if (args[0] is List<object?> peekList) return peekList.Count > 0 ? peekList[^1] : throw new PlaygroundException("Cannot peek at an empty stack.");
                break;
            case "StackCount":
                if (args[0] is List<object?> stackCountList) return (long)stackCountList.Count;
                break;
            case "StackIsEmpty":
                if (args[0] is List<object?> stackEmptyList) return stackEmptyList.Count == 0;
                break;
            case "Queue": return new Queue<object?>();
            case "QueueEnqueue":
                if (args[0] is Queue<object?> queue) { queue.Enqueue(args[1]); return null; }
                break;
            case "QueueDequeue":
                if (args[0] is Queue<object?> dequeue) { if (dequeue.Count == 0) throw new PlaygroundException("Cannot dequeue from an empty queue."); return dequeue.Dequeue(); }
                break;
            case "QueuePeek":
                if (args[0] is Queue<object?> peekQueue) return peekQueue.Count > 0 ? peekQueue.Peek() : throw new PlaygroundException("Cannot peek at an empty queue.");
                break;
            case "QueueCount":
                if (args[0] is Queue<object?> countQueue) return (long)countQueue.Count;
                break;
            case "QueueIsEmpty":
                if (args[0] is Queue<object?> emptyQueue) return emptyQueue.Count == 0;
                break;
        }
        throw new PlaygroundException($"Collections function '{member}' is not available in the Playground.");
    }

    private object? CallExternalInstance(object? receiver, string typeName, string member, List<object?> args)
    {
        var shortType = ShortName(typeName);
        if (receiver is VInstance instance && instance.TypeName == "StringBuilder")
        {
            var value = instance.Fields.TryGetValue("value", out var existing) ? AsText(existing) : "";
            switch (member)
            {
                case "Append":
                    value += args.Count > 0 ? Format(args[0]) : "";
                    instance.Fields["value"] = value;
                    return instance;
                case "AppendLine":
                    value += args.Count > 0 ? Format(args[0]) : "";
                    value += "\n";
                    instance.Fields["value"] = value;
                    return instance;
                case "ToString":
                case "Clear":
                    if (member == "Clear") { instance.Fields["value"] = ""; return instance; }
                    return value;
            }
        }
        if (receiver is string text)
        {
            switch (member)
            {
                case "ToUpper":
                case "ToUpperInvariant": return text.ToUpperInvariant();
                case "ToLower":
                case "ToLowerInvariant": return text.ToLowerInvariant();
                case "Trim": return text.Trim();
                case "TrimStart": return text.TrimStart();
                case "TrimEnd": return text.TrimEnd();
                case "Substring": return args.Count > 1 ? text.Substring((int)ToLong(args[0]), (int)ToLong(args[1])) : text[(int)ToLong(args[0])..];
                case "Contains": return text.Contains(AsText(args[0]), StringComparison.Ordinal);
                case "StartsWith": return text.StartsWith(AsText(args[0]), StringComparison.Ordinal);
                case "EndsWith": return text.EndsWith(AsText(args[0]), StringComparison.Ordinal);
                case "Replace": return text.Replace(AsText(args[0]), AsText(args[1]));
                case "IndexOf": return (long)text.IndexOf(AsText(args[0]), StringComparison.Ordinal);
                case "LastIndexOf": return (long)text.LastIndexOf(AsText(args[0]), StringComparison.Ordinal);
                case "Split": return text.Split(AsText(args[0])).Cast<object?>().ToList();
                case "ToCharArray": return text.ToCharArray().Select(c => (object?)c).ToList();
                case "PadLeft": return text.PadLeft((int)ToLong(args[0]), args.Count > 1 ? AsText(args[1])[0] : ' ');
                case "PadRight": return text.PadRight((int)ToLong(args[0]), args.Count > 1 ? AsText(args[1])[0] : ' ');
                case "ToString": return text;
            }
        }
        if (receiver is List<object?> list)
        {
            if (member == "Add") { list.Add(args[0]); return null; }
            if (member == "Contains") return list.Any(item => ValueEquals(item, args[0]));
            if (member == "IndexOf") return (long)list.FindIndex(item => ValueEquals(item, args[0]));
            if (member == "Remove") return list.Remove(args[0]);
            if (member == "Clear") { list.Clear(); return null; }
            if (member == "Reverse") { list.Reverse(); return null; }
        }
        if (receiver is Dictionary<string, object?> dict)
        {
            if (member == "ContainsKey") return dict.ContainsKey(AsText(args[0]));
            if (member == "Remove") return dict.Remove(AsText(args[0]));
            if (member == "Clear") { dict.Clear(); return null; }
            if (member == "GetValueOrDefault") return dict.TryGetValue(AsText(args[0]), out var value) ? value : (args.Count > 1 ? args[1] : null);
        }
        if (shortType == "Console")
        {
            if (member == "WriteLine")
            {
                AppendOutput((args.Count == 0 ? "" : string.Join(" ", args.Select(Format))) + "\n");
                return null;
            }
            if (member == "Write")
            {
                AppendOutput(args.Count == 0 ? "" : string.Join(" ", args.Select(Format)));
                return null;
            }
        }
        throw new PlaygroundException($"Method '{typeName}.{member}' is not supported in the browser Playground.");
    }

    // ------------------------------------------------------------------ patterns and conversions

    private bool MatchesPattern(IrPattern pattern, object? subject, Env env)
    {
        switch (pattern.Kind)
        {
            case PatternKind.Wildcard:
                return true;
            case PatternKind.Literal:
                return pattern.Literal is not null && ValueEquals(Eval(pattern.Literal, env), subject);
            case PatternKind.ConstantEnum:
            {
                if (pattern.EnumName is not null && _enums.TryGetValue(ShortName(pattern.EnumName), out var members) &&
                    pattern.MemberName is not null && members.TryGetValue(pattern.MemberName, out var value))
                    return ValueEquals(value, subject);
                return false;
            }
            case PatternKind.ConstantExternal:
                if (pattern.DeclaringTypeCsName is not null && pattern.MemberName is not null)
                {
                    try { return ValueEquals(EvalMemberAccess(new IrMemberAccess { StaticTypeName = pattern.DeclaringTypeCsName, MemberName = pattern.MemberName }, env), subject); }
                    catch { return false; }
                }
                return false;
            case PatternKind.Binding:
                if (pattern.BindingName is not null) env.Define(pattern.BindingName, subject);
                return true;
            default:
                return false;
        }
    }

    private static object? ConvertValue(object? value, ConversionKind kind, VeyraType target)
    {
        if (value is null) return null;
        switch (kind)
        {
            case ConversionKind.ToBool:
                return ToBool(value);
            case ConversionKind.FromDynamic:
                return ConvertDynamicToType(value, target);
            case ConversionKind.Numeric:
            case ConversionKind.LiteralNumeric:
            case ConversionKind.NumberToDouble:
                return ConvertNumeric(value, target);
            default:
                if (target.Kind is TypeKind.Int or TypeKind.UInt or TypeKind.Byte or TypeKind.SByte or TypeKind.Short
                    or TypeKind.UShort or TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double
                    or TypeKind.Decimal or TypeKind.Number)
                    return ConvertNumeric(value, target);
                return value;
        }
    }

    private static object? ConvertDynamicToType(object? value, VeyraType target)
    {
        if (value is null) return null;
        return target.Kind switch
        {
            TypeKind.Int or TypeKind.UInt or TypeKind.Byte or TypeKind.SByte or TypeKind.Short or TypeKind.UShort or TypeKind.Long or TypeKind.ULong => ToLong(value),
            TypeKind.Float or TypeKind.Double => ToDouble(value),
            TypeKind.Decimal => ToDecimalValue(value),
            TypeKind.Number => ToNumberValue(value),
            TypeKind.Bool => ToBool(value),
            TypeKind.String => AsText(value),
            _ => value,
        };
    }

    private static object? ConvertNumeric(object? value, VeyraType target)
    {
        if (value is null) return null;
        switch (target.Kind)
        {
            case TypeKind.Int:
            case TypeKind.UInt:
            case TypeKind.Byte:
            case TypeKind.SByte:
            case TypeKind.Short:
            case TypeKind.UShort:
            case TypeKind.Long:
            case TypeKind.ULong:
                return ToLong(value);
            case TypeKind.Float:
            case TypeKind.Double:
                return ToDouble(value);
            case TypeKind.Decimal:
                return ToDecimalValue(value);
            case TypeKind.Number:
                return ToNumberValue(value);
            case TypeKind.Bool:
                return ToBool(value);
            case TypeKind.Char:
                return value is char c ? c : value is string s && s.Length > 0 ? s[0] : (char)ToLong(value);
            case TypeKind.String:
                return Format(value);
            default:
                return value;
        }
    }

    private static string AsText(object? value)
    {
        return value switch
        {
            null => "null",
            string s => s,
            char c => c.ToString(),
            bool b => b ? "true" : "false",
            _ => Format(value),
        };
    }

    private static string Format(object? value)
    {
        switch (value)
        {
            case null: return "null";
            case bool b: return b ? "true" : "false";
            case string s: return s;
            case char c: return c.ToString();
            case float f: return f.ToString("R", CultureInfo.InvariantCulture);
            case double d: return d.ToString("R", CultureInfo.InvariantCulture);
            case decimal m: return m.ToString(CultureInfo.InvariantCulture);
            case VeyraNumber n: return n.ToString();
            case long l: return l.ToString(CultureInfo.InvariantCulture);
            case int i: return i.ToString(CultureInfo.InvariantCulture);
            case VClosure: return "<function>";
            case VEnumValue enumValue: return enumValue.Name;
            case VInstance instance:
                if (instance.TypeName == "Error" && instance.Fields.TryGetValue("message", out var message)) return AsText(message);
                if (instance.TypeName == "StringBuilder" && instance.Fields.TryGetValue("value", out var text)) return AsText(text);
                return instance.TypeName;
            case List<object?> list:
                return "[" + string.Join(", ", list.Select(FormatNested)) + "]";
            case HashSet<object?> set:
                return "{" + string.Join(", ", set.Select(FormatNested)) + "}";
            case Dictionary<string, object?> dict:
                return "{" + string.Join(", ", dict.Select(pair => pair.Key + ": " + FormatNested(pair.Value))) + "}";
            default:
                return value.ToString() ?? "";
        }
    }

    private static string FormatNested(object? value)
    {
        if (value is string s) return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        if (value is char c) return "'" + c + "'";
        return Format(value);
    }
}
