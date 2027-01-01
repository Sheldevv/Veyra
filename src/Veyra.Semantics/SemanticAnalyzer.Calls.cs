using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;

namespace Veyra.Semantics;

public sealed partial class SemanticAnalyzer
{
    private sealed class CallCandidate
    {
        public FunctionSymbol? Function { get; init; }
        public ExternalMethodInfo? ExternalMethod { get; init; }
        public List<VeyraType> ParamTypes { get; } = new();
        public List<bool> HasDefault { get; } = new();
        public string Name { get; init; } = "";
        public int Order { get; init; }
        public VeyraType? KnownReturnType { get; init; }
        public bool IsNative => Function?.IsNative ?? false;
    }

    private sealed class SelectedOverload
    {
        public CallCandidate Candidate { get; }
        public List<Conversion?> Conversions { get; }

        public SelectedOverload(CallCandidate candidate, List<Conversion?> conversions)
        {
            Candidate = candidate;
            Conversions = conversions;
        }
    }

    private static bool IsDeferredArgument(Expression expression) =>
        expression is LambdaExpression or ListLiteralExpression or SetLiteralExpression or DictLiteralExpression;

    private static bool IsDeferredCompatible(Expression argument, VeyraType parameterType) => argument switch
    {
        LambdaExpression => parameterType is FunctionType || parameterType.Kind == TypeKind.Dynamic,
        ListLiteralExpression => parameterType is ListType || parameterType.Kind == TypeKind.Dynamic,
        SetLiteralExpression => parameterType is SetType || parameterType.Kind == TypeKind.Dynamic,
        DictLiteralExpression => parameterType is DictType || parameterType.Kind == TypeKind.Dynamic,
        _ => false,
    };

    private static int ConversionScore(Conversion conversion) => conversion.Kind switch
    {
        ConversionKind.None => 0,
        ConversionKind.LiteralNumeric => 1,
        ConversionKind.Numeric => 2,
        ConversionKind.NullToReference => 2,
        ConversionKind.Reference => 3,
        ConversionKind.FromDynamic => 4,
        ConversionKind.ExternalToBool or ConversionKind.BoolToExternal or ConversionKind.BooleanTrueOperator => 4,
        ConversionKind.ToDynamic => 5,
        ConversionKind.ToBool => 6,
        _ => 7,
    };

    private static bool PreferCandidate(CallCandidate candidate, CallCandidate current)
    {
        if (candidate.IsNative != current.IsNative) return !candidate.IsNative;
        return candidate.Order < current.Order;
    }

    private static bool ArityFits(CallCandidate candidate, int count)
    {
        var required = 0;
        for (var i = 0; i < candidate.ParamTypes.Count; i++)
        {
            if (i >= candidate.HasDefault.Count || !candidate.HasDefault[i]) required = i + 1;
        }
        return count >= required && count <= candidate.ParamTypes.Count;
    }

    private static string CandidateSignature(CallCandidate candidate)
    {
        var parameters = candidate.ParamTypes.Select((t, i) =>
            t.DisplayName + (i < candidate.HasDefault.Count && candidate.HasDefault[i] ? "?" : ""));
        return $"{candidate.Name}({string.Join(", ", parameters)})";
    }

    private void ReportNoOverload(List<CallCandidate> candidates, List<Expression> args, string displayName, SourceSpan span)
    {
        var signatures = string.Join("; ", candidates.Select(CandidateSignature).Distinct());
        var anyArity = candidates.Any(c => ArityFits(c, args.Count));
        string message;
        if (!anyArity)
        {
            message = $"No overload of '{displayName}' accepts {args.Count} argument(s). Available: {signatures}.";
        }
        else
        {
            var argTypes = string.Join(", ", args.Select(a => _model.Types.TryGetValue(a, out var t) ? t.DisplayName : "?"));
            message = $"No overload of '{displayName}' matches argument types ({argTypes}). Available: {signatures}.";
        }
        Error("VEY3101", message, span);
    }

    private void CheckArgsLoosely(CallExpression call)
    {
        foreach (var arg in call.Arguments)
        {
            if (!_model.Types.ContainsKey(arg)) CheckExpression(arg, null);
        }
    }

    private void CheckArgsLoosely(IReadOnlyList<Expression> args)
    {
        foreach (var arg in args)
        {
            if (!_model.Types.ContainsKey(arg)) CheckExpression(arg, null);
        }
    }

    private SelectedOverload? SelectCandidate(List<CallCandidate> candidates, List<Expression> args, string displayName, SourceSpan span)
    {
        // Tentatively check all arguments that do not need a target type.
        foreach (var arg in args)
        {
            if (IsDeferredArgument(arg)) continue;
            if (!_model.Types.ContainsKey(arg)) CheckExpression(arg, null);
        }

        SelectedOverload? best = null;
        var bestScore = int.MaxValue;
        foreach (var candidate in candidates)
        {
            if (!ArityFits(candidate, args.Count)) continue;
            var score = 0;
            var ok = true;
            var conversions = new List<Conversion?>();
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                var parameterType = candidate.ParamTypes[i];
                if (IsDeferredArgument(arg))
                {
                    if (IsDeferredCompatible(arg, parameterType))
                    {
                        score += 2;
                        conversions.Add(null);
                        continue;
                    }
                    ok = false;
                    break;
                }
                var argType = _model.TypeOf(arg);
                if (argType is ErrorType || parameterType is ErrorType)
                {
                    conversions.Add(Conversion.None);
                    continue;
                }
                var conversion = ClassifyExpressionConversion(arg, argType, parameterType);
                if (conversion is null)
                {
                    ok = false;
                    break;
                }
                score += ConversionScore(conversion.Value);
                conversions.Add(conversion);
            }
            if (!ok) continue;
            if (best is null || score < bestScore || (score == bestScore && PreferCandidate(candidate, best.Candidate)))
            {
                best = new SelectedOverload(candidate, conversions);
                bestScore = score;
            }
        }

        if (best is null)
        {
            if (candidates.Count > 0) ReportNoOverload(candidates, args, displayName, span);
            return null;
        }

        var chosen = best.Candidate;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var parameterType = chosen.ParamTypes[i];
            if (IsDeferredArgument(arg))
            {
                if (!_model.Types.ContainsKey(arg))
                {
                    CheckAssignable(arg, parameterType, out _);
                }
                else
                {
                    var conversion = ClassifyExpressionConversion(arg, _model.TypeOf(arg), parameterType);
                    if (conversion is not null && !conversion.Value.IsIdentity)
                        _model.Conversions[arg] = conversion.Value;
                }
            }
            else
            {
                var conversion = best.Conversions[i];
                if (conversion is not null && !conversion.Value.IsIdentity)
                    _model.Conversions[arg] = conversion.Value;
            }
        }
        return best;
    }

    private static List<CallCandidate> BuildFunctionCandidates(IEnumerable<FunctionSymbol> functions)
    {
        var list = new List<CallCandidate>();
        foreach (var fn in functions)
        {
            var candidate = new CallCandidate { Function = fn, Name = fn.Name, Order = list.Count };
            foreach (var parameter in fn.Parameters)
            {
                candidate.ParamTypes.Add(parameter.Type);
                candidate.HasDefault.Add(false);
            }
            list.Add(candidate);
        }
        return list;
    }

    private static List<CallCandidate> BuildExternalMethodCandidates(IEnumerable<ExternalMethodInfo> methods)
    {
        var list = new List<CallCandidate>();
        foreach (var method in methods)
        {
            var candidate = new CallCandidate { ExternalMethod = method, Name = method.CSharpName, Order = list.Count };
            foreach (var parameter in method.Parameters)
            {
                candidate.ParamTypes.Add(parameter.VeyraType);
                candidate.HasDefault.Add(parameter.HasDefault);
            }
            list.Add(candidate);
        }
        return list;
    }

    private static List<CallCandidate> BuildStdCandidates(StdFunctionDef[] definitions)
    {
        var list = new List<CallCandidate>();
        foreach (var definition in definitions)
        {
            var candidate = new CallCandidate { Name = definition.Name, KnownReturnType = definition.ReturnType, Order = list.Count };
            foreach (var parameter in definition.Parameters)
            {
                candidate.ParamTypes.Add(parameter);
                candidate.HasDefault.Add(false);
            }
            list.Add(candidate);
        }
        return list;
    }

    // -----------------------------------------------------------------------
    // Call expressions
    // -----------------------------------------------------------------------

    private VeyraType CheckCall(CallExpression call)
    {
        switch (call.Callee)
        {
            case IdentifierExpression identifier:
                return CheckIdentifierCall(call, identifier);
            case MemberAccessExpression member:
                return CheckMemberCall(call, member);
            case SuperExpression:
                CheckArgsLoosely(call);
                Error("VEY3096", "Base constructors are called in the class header, for example: class Child(...) extends Parent(...).", call.Callee.Span);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            default:
            {
                var calleeType = CheckExpression(call.Callee, null);
                if (calleeType is FunctionType functionType)
                    return ResolveDelegateInvokeExpression(call);
                if (calleeType is ErrorType)
                {
                    CheckArgsLoosely(call);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                CheckArgsLoosely(call);
                Error("VEY3093", $"Value of type '{calleeType.DisplayName}' is not callable. Only functions and function-typed values can be called.", call.Callee.Span);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
        }
    }

    private VeyraType ResolveDelegateInvokeExpression(CallExpression call)
    {
        var calleeType = _model.TypeOf(call.Callee);
        var functionType = (FunctionType)calleeType;
        var candidate = new CallCandidate { Name = "function value", Order = 0 };
        foreach (var parameter in functionType.ParameterTypes)
        {
            candidate.ParamTypes.Add(parameter);
            candidate.HasDefault.Add(false);
        }
        SelectCandidate(new List<CallCandidate> { candidate }, call.Arguments, "function value", call.Span);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = functionType.ReturnType };
        return functionType.ReturnType;
    }

    private VeyraType ResolveDelegateInvokeMember(CallExpression call, FunctionType functionType, string memberName, VeyraType receiverType)
    {
        var candidate = new CallCandidate { Name = memberName, Order = 0 };
        foreach (var parameter in functionType.ParameterTypes)
        {
            candidate.ParamTypes.Add(parameter);
            candidate.HasDefault.Add(false);
        }
        SelectCandidate(new List<CallCandidate> { candidate }, call.Arguments, memberName, call.Span);
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.DelegateInvoke,
            MemberCsName = memberName,
            ReceiverType = receiverType,
            ResultType = functionType.ReturnType,
        };
        return functionType.ReturnType;
    }

    private VeyraType CheckIdentifierCall(CallExpression call, IdentifierExpression id)
    {
        var symbol = LookupValueSymbol(id.Name);
        if (symbol is not null)
        {
            _model.Symbols[id] = symbol;
            var symbolType = TypeOfSymbol(symbol);
            if (symbolType is FunctionType functionType)
            {
                _model.Types[id] = functionType;
                var candidate = new CallCandidate { Name = "function value", Order = 0 };
                foreach (var parameter in functionType.ParameterTypes)
                {
                    candidate.ParamTypes.Add(parameter);
                    candidate.HasDefault.Add(false);
                }
                SelectCandidate(new List<CallCandidate> { candidate }, call.Arguments, "function value", call.Span);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = functionType.ReturnType };
                return functionType.ReturnType;
            }
            CheckArgsLoosely(call);
            if (symbolType is ErrorType)
            {
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            Error("VEY3093", $"'{id.Name}' is not a function (its type is '{symbolType.DisplayName}').", id.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }

        // Implicit self method call.
        if (HasContext && CurrentContext.OwnerType is not null)
        {
            List<FunctionSymbol> ownerMethods = CurrentContext.OwnerClass is { } ownerClass
                ? CollectClassMethods(ownerClass, id.Name)
                : CurrentContext.OwnerType.Methods.Where(m => m.Name == id.Name).ToList();
            if (CurrentContext.IsStatic) ownerMethods = ownerMethods.Where(m => m.IsStatic).ToList();
            else
            {
                var instanceMethods = ownerMethods.Where(m => !m.IsStatic).ToList();
                if (instanceMethods.Count > 0) ownerMethods = instanceMethods;
            }
            if (ownerMethods.Count > 0)
                return ResolveMethodCall(call, ownerMethods, id.Name, id.Span, implicitSelf: true, isSuperCall: false, CurrentContext.OwnerType.Type);
        }

        // Top-level, namespaced (current, used, or imported), and native functions.
        var functions = LookupFunctions(id.Name);
        if (functions.Count > 0)
        {
            if (ReportAmbiguousFunctions(functions, id.Name, id.Span))
            {
                CheckArgsLoosely(call);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            var selected = SelectCandidate(BuildFunctionCandidates(functions), call.Arguments, id.Name, call.Span);
            if (selected is null)
            {
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            var function = selected.Candidate.Function!;
            if (!CheckAccessible(function, call.Span))
            {
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            var resultType = function.IsNative ? function.ReturnType : ResolveFunctionReturnType(function);
            _model.Calls[call] = new ResolvedCall
            {
                Kind = function.IsNative ? CallKind.NativeFunction : CallKind.UserFunction,
                Function = function,
                ResultType = resultType,
            };
            _model.Symbols[id] = function;
            return resultType;
        }

        // Namespaced standard library modules exposed with 'using std.<module>'.
        if (TryCheckStdModuleFunctionCall(call, id, out var stdModuleResult)) return stdModuleResult;

        // Standard library functions.
        if (StdFunctions.TryGetValue(id.Name, out var stdDefinitions))
        {
            if (!_stdImported)
            {
                CheckArgsLoosely(call);
                Error("VEY3094", $"Function '{id.Name}' is not available. Add 'import std' at the top of the file to use standard library functions.", id.Span);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.StdFunction, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            var selected = SelectCandidate(BuildStdCandidates(stdDefinitions), call.Arguments, id.Name, call.Span);
            if (selected is null)
            {
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.StdFunction, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            var resultType = selected.Candidate.KnownReturnType!;
            _model.Calls[call] = new ResolvedCall
            {
                Kind = CallKind.StdFunction,
                MemberCsName = selected.Candidate.Name,
                ResultType = resultType,
            };
            return resultType;
        }

        if (id.Name == "print")
        {
            foreach (var arg in call.Arguments)
            {
                if (!_model.Types.ContainsKey(arg)) CheckExpression(arg, null);
            }
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.BuiltinPrint, ResultType = PrimitiveType.Void };
            return PrimitiveType.Void;
        }

        // Constructor call through a type name, e.g. Player("Ada", 10).
        var constructionTarget = TryResolveConstructionTarget(id.Name, id.Span, out var attempted);
        if (attempted)
        {
            if (constructionTarget is null || constructionTarget is ErrorType)
            {
                CheckArgsLoosely(call);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            return CheckConstruction(call, constructionTarget, call.Arguments);
        }

        // Static methods exposed by a namespace imported with 'using'.
        if (TryCheckUsingNamespaceFunctionCall(call, id, out var usingNamespaceResult)) return usingNamespaceResult;

        CheckArgsLoosely(call);
        if (StdFunctions.ContainsKey(id.Name))
            Error("VEY3094", $"Function '{id.Name}' is not available. Add 'import std' at the top of the file to use standard library functions.", id.Span);
        else
            Error("VEY3095", $"Undefined function '{id.Name}'.", id.Span);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
        return ErrorType.Instance;
    }

    private bool ReportAmbiguousFunctions(List<FunctionSymbol> functions, string name, SourceSpan span)
    {
        var accessible = functions.Where(f => IsAccessibleSilently(f, span)).ToList();
        foreach (var group in accessible.GroupBy(f => string.Join(",", f.Parameters.Select(p => p.Type.DisplayName))))
        {
            var namespaces = group.Select(f => f.Namespace ?? "").Distinct(StringComparer.Ordinal).ToList();
            if (namespaces.Count <= 1) continue;
            var candidates = string.Join(" and ", namespaces.Select(ns => $"'{(ns.Length == 0 ? name : ns + "." + name)}'"));
            Error("VEY3120", $"Function '{name}' is ambiguous between {candidates}. Use a namespace-qualified name.", span);
            return true;
        }
        return false;
    }

    private bool TryCheckStdModuleFunctionCall(CallExpression call, IdentifierExpression id, out VeyraType result)
    {
        result = ErrorType.Instance;
        if (_usingStdModules.Count == 0) return false;
        var matchesByModule = new List<(string Module, IReadOnlyList<ExternalMethodInfo> Methods)>();
        foreach (var module in _usingStdModules)
        {
            var info = _metadata.FindType(StandardLibrary.MetadataTypeName(module), Array.Empty<string>());
            if (info is null)
            {
                Error("VEY3123", $"Standard library module 'std.{module}' is unavailable because the Veyra.Runtime metadata could not be loaded.", id.Span);
                CheckArgsLoosely(call);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
                return true;
            }
            var methods = _metadata.FindMethods(info, id.Name, staticOnly: true);
            if (methods.Count > 0) matchesByModule.Add((module, methods));
        }
        if (matchesByModule.Count == 0) return false;
        if (matchesByModule.Count > 1)
        {
            var candidates = string.Join(" and ", matchesByModule.Select(m => $"'std.{m.Module}.{id.Name}'"));
            Error("VEY3120", $"Function '{id.Name}' is ambiguous between {candidates}. Use a qualified name.", id.Span);
            CheckArgsLoosely(call);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
            return true;
        }
        var (moduleName, moduleMethods) = matchesByModule[0];
        var selected = SelectCandidate(BuildExternalMethodCandidates(moduleMethods), call.Arguments, $"std.{moduleName}.{id.Name}", id.Span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
            return true;
        }
        var method = selected.Candidate.ExternalMethod!;
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.ExternalStatic,
            MemberCsName = method.CSharpName,
            DeclaringTypeCsName = method.DeclaringType.CSharpName,
            ResultType = method.ReturnType,
        };
        result = method.ReturnType;
        return true;
    }

    private bool TryCheckUsingNamespaceFunctionCall(CallExpression call, IdentifierExpression id, out VeyraType result)
    {
        result = ErrorType.Instance;
        var dotNetNamespaces = _usingDotNetNamespaces.Concat(_model.DotNetNamespaces).Distinct(StringComparer.Ordinal).ToList();
        if (dotNetNamespaces.Count == 0) return false;
        var matches = new List<ExternalMethodInfo>();
        foreach (var ns in dotNetNamespaces)
        {
            foreach (var type in _metadata.FindTypesInNamespace(ns))
                matches.AddRange(_metadata.FindMethods(type, id.Name, staticOnly: true));
        }
        if (matches.Count == 0) return false;
        var owners = matches.GroupBy(m => m.DeclaringType.CSharpName).Select(g => g.First()).ToList();
        if (owners.Count > 1)
        {
            var candidates = string.Join(" and ", owners.Select(m => $"'{m.DeclaringType.DisplayName}.{m.CSharpName}'"));
            Error("VEY3120", $"Function '{id.Name}' is ambiguous between {candidates}. Use a qualified name.", id.Span);
            CheckArgsLoosely(call);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
            return true;
        }
        var selected = SelectCandidate(BuildExternalMethodCandidates(matches), call.Arguments, id.Name, id.Span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
            return true;
        }
        var method = selected.Candidate.ExternalMethod!;
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.ExternalStatic,
            MemberCsName = method.CSharpName,
            DeclaringTypeCsName = method.DeclaringType.CSharpName,
            ResultType = method.ReturnType,
        };
        result = method.ReturnType;
        return true;
    }

    private VeyraType? TryResolveConstructionTarget(string name, SourceSpan span, out bool attempted)
    {
        attempted = false;
        if (PrimitiveType.IsPrimitiveName(name) || name == "void")
        {
            attempted = true;
            Error("VEY3107", $"Cannot construct a value of primitive type '{name}'. Use a literal instead.", span);
            return ErrorType.Instance;
        }
        if (TryResolveVeyraTypeSymbol(name, span, out var symbol))
        {
            attempted = true;
            if (symbol is null) return ErrorType.Instance;
            if (symbol is EnumSymbol)
            {
                Error("VEY3107", $"Cannot construct enum type '{name}'. Use an enum member such as '{name}.Member'.", span);
                return ErrorType.Instance;
            }
            return symbol.Type;
        }
        if (_nativeStructs.ContainsKey(name))
        {
            attempted = true;
            Error("VEY3105", $"Native struct '{name}' cannot be constructed directly. Obtain values from native functions.", span);
            return ErrorType.Instance;
        }
        if (_nativeEnums.ContainsKey(name))
        {
            attempted = true;
            Error("VEY3107", $"Cannot construct native enum type '{name}'. Use an enum member such as '{name}.Member'.", span);
            return ErrorType.Instance;
        }
        if (_builtinExceptions.TryGetValue(name, out var alias))
        {
            attempted = true;
            return new ExternalType(alias.Clr, alias.Display, isValueType: false);
        }
        if (TryResolveExternalType(name, span, out var info))
        {
            attempted = true;
            if (info is null) return ErrorType.Instance;
            return info.ToVeyraType();
        }
        if (name == "Assets" || name == "VeyraRuntime" || name == "Std")
        {
            var runtimeInfo = _metadata.FindType(name, new[] { "Veyra.Runtime" });
            if (runtimeInfo is not null)
            {
                attempted = true;
                return runtimeInfo.ToVeyraType();
            }
        }
        return null;
    }

    private VeyraType CheckConstruction(Expression node, VeyraType targetType, List<Expression> args)
    {
        switch (targetType)
        {
            case ClassType cls:
            {
                var candidate = new CallCandidate { Name = cls.Symbol.Name, Order = 0 };
                foreach (var parameter in cls.Symbol.ConstructorParameters)
                {
                    candidate.ParamTypes.Add(parameter.Type);
                    candidate.HasDefault.Add(false);
                }
                SelectCandidate(new List<CallCandidate> { candidate }, args, cls.Symbol.Name, node.Span);
                _model.Calls[node] = new ResolvedCall { Kind = CallKind.Constructor, ConstructedType = cls.Symbol, ResultType = targetType };
                return targetType;
            }
            case StructType st:
            {
                var candidate = new CallCandidate { Name = st.Symbol.Name, Order = 0 };
                foreach (var field in st.Symbol.Fields.Where(f => !f.IsStatic))
                {
                    candidate.ParamTypes.Add(field.Type);
                    // A struct field initializer acts as the default for omitted construction arguments.
                    candidate.HasDefault.Add(field.Initializer is not null);
                }
                SelectCandidate(new List<CallCandidate> { candidate }, args, st.Symbol.Name, node.Span);
                _model.Calls[node] = new ResolvedCall { Kind = CallKind.Constructor, ConstructedType = st.Symbol, ResultType = targetType };
                return targetType;
            }
            case ExternalType external:
            {
                if (_nativeStructs.ContainsKey(external.DisplayName))
                {
                    CheckArgsLoosely(args);
                    Error("VEY3105", $"Native struct '{external.DisplayName}' cannot be constructed directly. Obtain values from native functions.", node.Span);
                    _model.Calls[node] = new ResolvedCall { Kind = CallKind.ExternalConstructor, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var info = _metadata.FindTypeByCSharpName(external);
                if (info is null)
                {
                    CheckArgsLoosely(args);
                    Error("VEY3108", $"Type '{external.DisplayName}' could not be resolved from .NET metadata.", node.Span);
                    _model.Calls[node] = new ResolvedCall { Kind = CallKind.ExternalConstructor, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var constructors = _metadata.FindConstructors(info);
                var candidates = new List<CallCandidate>();
                foreach (var constructor in constructors)
                {
                    var candidate = new CallCandidate { Name = info.DisplayName, Order = candidates.Count };
                    foreach (var parameter in constructor.Parameters)
                    {
                        candidate.ParamTypes.Add(parameter.VeyraType);
                        candidate.HasDefault.Add(parameter.HasDefault);
                    }
                    candidates.Add(candidate);
                }
                if (candidates.Count == 0)
                {
                    CheckArgsLoosely(args);
                    Error("VEY3101", $"Type '{info.DisplayName}' has no public constructor that Veyra can call.", node.Span);
                }
                else
                {
                    SelectCandidate(candidates, args, info.DisplayName, node.Span);
                }
                _model.Calls[node] = new ResolvedCall
                {
                    Kind = CallKind.ExternalConstructor,
                    DeclaringTypeCsName = info.CSharpName,
                    ResultType = targetType,
                };
                return targetType;
            }
            default:
                CheckArgsLoosely(args);
                Error("VEY3107", $"Cannot construct a value of type '{targetType.DisplayName}'.", node.Span);
                _model.Calls[node] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
    }

    private VeyraType CheckNew(NewExpression expression)
    {
        var type = ResolveType(expression.Type);
        if (type is ErrorType || type is PrimitiveType { Kind: TypeKind.Void })
        {
            CheckArgsLoosely(expression.Arguments);
            _model.Calls[expression] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        return CheckConstruction(expression, type, expression.Arguments);
    }

    // -----------------------------------------------------------------------
    // Member calls
    // -----------------------------------------------------------------------

    private VeyraType CheckMemberCall(CallExpression call, MemberAccessExpression member)
    {
        if (TryGetDottedName(call.Callee, out var qualifiedCallee))
        {
            if (TryResolveVeyraTypeSymbol(qualifiedCallee, call.Span, out var qualifiedType))
            {
                if (qualifiedType is null)
                {
                    CheckArgsLoosely(call);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                return CheckConstruction(call, qualifiedType.Type, call.Arguments);
            }
            if (TryCheckNamespaceFunctionCall(call, qualifiedCallee) is { } namespaceResult) return namespaceResult;
            // Nested .NET type construction such as Outer.Inner(5), or a fully qualified type through an alias.
            if (TryResolveExternalType(qualifiedCallee, call.Span, out var externalQualifiedType))
            {
                if (externalQualifiedType is null)
                {
                    CheckArgsLoosely(call);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.Constructor, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                return CheckConstruction(call, externalQualifiedType.ToVeyraType(), call.Arguments);
            }
        }
        var typeTarget = TryResolveTypeTarget(member.Target);
        if (typeTarget is not null)
        {
            if (typeTarget.IsError)
            {
                CheckArgsLoosely(call);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            if (typeTarget.External is { } info)
            {
                if (info.IsEnum)
                {
                    CheckArgsLoosely(call);
                    Error("VEY3093", $"Enum type '{info.DisplayName}' has no methods.", member.MemberSpan);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var methods = _metadata.FindMethods(info, member.MemberName, staticOnly: true);
                if (methods.Count == 0)
                {
                    CheckArgsLoosely(call);
                    if (_metadata.FindMethods(info, member.MemberName, staticOnly: false).Count > 0)
                        Error("VEY3084", $"'{member.MemberName}' on .NET type '{info.DisplayName}' is an instance method and needs an object value.", member.MemberSpan);
                    else
                        Error("VEY3084", $"Type '{info.DisplayName}' has no static method '{member.MemberName}' that Veyra can call.", member.MemberSpan);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var selected = SelectCandidate(BuildExternalMethodCandidates(methods), call.Arguments, $"{info.DisplayName}.{member.MemberName}", member.MemberSpan);
                if (selected is null)
                {
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalStatic, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var method = selected.Candidate.ExternalMethod!;
                _model.Calls[call] = new ResolvedCall
                {
                    Kind = CallKind.ExternalStatic,
                    MemberCsName = method.CSharpName,
                    DeclaringTypeCsName = method.DeclaringType.CSharpName,
                    ResultType = method.ReturnType,
                };
                return method.ReturnType;
            }
            if (typeTarget.Symbol is ClassSymbol staticClass) return ResolveStaticMethodCall(call, member, staticClass);
            if (typeTarget.Symbol is StructSymbol staticStruct) return ResolveStaticMethodCall(call, member, staticStruct);
            CheckArgsLoosely(call);
            Error("VEY3084", $"'{member.MemberName}' cannot be called on a type name.", member.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }

        if (member.Target is SuperExpression)
            return CheckSuperMethodCall(call, member);

        var targetType = CheckExpression(member.Target, null);
        if (targetType is ErrorType)
        {
            CheckArgsLoosely(call);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }

        switch (targetType)
        {
            case ClassType cls:
                return CheckClassInstanceCall(call, member, cls);
            case StructType st:
            {
                var field = st.Symbol.FindField(member.MemberName);
                if (field is not null)
                {
                    if (field.IsStatic)
                    {
                        CheckArgsLoosely(call);
                        Error("VEY3082", $"Static member '{member.MemberName}' of struct '{st.Symbol.Name}' must be accessed through the type name: {st.Symbol.Name}.{member.MemberName}.", member.MemberSpan);
                        _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
                        return ErrorType.Instance;
                    }
                    if (field.Type is FunctionType functionType) return ResolveDelegateInvokeMember(call, functionType, member.MemberName, targetType);
                    CheckArgsLoosely(call);
                    Error("VEY3093", $"'{member.MemberName}' is a field of type '{field.Type.DisplayName}', not a function.", member.MemberSpan);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var allMethods = st.Symbol.Methods.Where(m => m.Name == member.MemberName).ToList();
                var methods = allMethods.Where(m => !m.IsStatic).ToList();
                if (methods.Count == 0 && allMethods.Any(m => m.IsStatic))
                {
                    CheckArgsLoosely(call);
                    Error("VEY3082", $"Static method '{member.MemberName}' of struct '{st.Symbol.Name}' cannot be called on a value. Use {st.Symbol.Name}.{member.MemberName}(...).", member.MemberSpan);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                if (methods.Count > 0)
                    return ResolveMethodCall(call, methods, member.MemberName, member.MemberSpan, implicitSelf: false, isSuperCall: false, targetType);
                CheckArgsLoosely(call);
                Error("VEY3084", $"Struct '{st.Symbol.Name}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            case ListType list:
                return ResolveListMethodCall(call, list, member);
            case FixedArrayType array:
                return ResolveFixedArrayMethodCall(call, array, member);
            case SetType set:
                return ResolveSetMethodCall(call, set, member);
            case DictType dict:
                return ResolveDictMethodCall(call, dict, member);
            case ExternalType external:
            {
                var info = _metadata.FindTypeByCSharpName(external);
                if (info is null)
                {
                    CheckArgsLoosely(call);
                    Error("VEY3084", $"Type '{external.DisplayName}' could not be resolved from .NET metadata.", member.MemberSpan);
                    _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalInstance, ReceiverType = targetType, ResultType = ErrorType.Instance };
                    return ErrorType.Instance;
                }
                var methods = _metadata.FindMethods(info, member.MemberName, staticOnly: false);
                if (methods.Count > 0)
                    return ResolveExternalInstanceCall(call, methods, targetType, member.MemberSpan);
                CheckArgsLoosely(call);
                Error("VEY3084", $"Type '{info.DisplayName}' has no method '{member.MemberName}' that Veyra can call.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalInstance, ReceiverType = targetType, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            case PrimitiveType { Kind: TypeKind.Dynamic }:
                return ResolveDynamicMethodCall(call, member);
            default:
                CheckArgsLoosely(call);
                Error("VEY3098", $"Type '{targetType.DisplayName}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
    }

    private static string DeclaringTypeName(TypeSymbol symbol) => symbol.Name;

    private VeyraType? TryCheckNamespaceFunctionCall(CallExpression call, string fullName)
    {
        var expandedFullName = ExpandNamespaceAlias(fullName);
        var lastDot = expandedFullName.LastIndexOf('.');
        if (lastDot <= 0) return null;
        var ns = expandedFullName[..lastDot];
        var name = expandedFullName[(lastDot + 1)..];
        var namespaceCandidates = new List<string>();
        if (_declaredNamespaces.Contains(ns))
        {
            namespaceCandidates.Add(ns);
        }
        else
        {
            var prefixes = new List<string>();
            var current = CurrentNamespaceForLookup;
            if (current.Length > 0) prefixes.Add(current);
            prefixes.AddRange(_usingVeyraNamespaces);
            prefixes.AddRange(_importedNamespaces);
            foreach (var prefix in prefixes.Distinct(StringComparer.Ordinal))
            {
                var candidateNamespace = prefix + "." + ns;
                if (_declaredNamespaces.Contains(candidateNamespace) && !namespaceCandidates.Contains(candidateNamespace))
                    namespaceCandidates.Add(candidateNamespace);
            }
        }
        if (namespaceCandidates.Count == 0) return null;
        var namespaceWithFunction = namespaceCandidates
            .Where(candidateNamespace => _functionsByName.TryGetValue(name, out var candidateFunctions) && candidateFunctions.Any(f => f.Namespace == candidateNamespace))
            .ToList();
        if (namespaceWithFunction.Count > 1)
        {
            var names = string.Join(" and ", namespaceWithFunction.Select(n => $"'{n}.{name}'"));
            Error("VEY3120", $"Function '{name}' is ambiguous between {names}. Use a fully qualified name.", call.Span);
            CheckArgsLoosely(call);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var resolvedNamespace = namespaceWithFunction.Count == 1 ? namespaceWithFunction[0] : namespaceCandidates[0];
        var candidates = _functionsByName.TryGetValue(name, out var list)
            ? list.Where(f => f.Namespace == resolvedNamespace).ToList()
            : new List<FunctionSymbol>();
        if (candidates.Count == 0)
        {
            CheckArgsLoosely(call);
            Error("VEY3084", $"Namespace '{resolvedNamespace}' has no function '{name}'.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var selected = SelectCandidate(BuildFunctionCandidates(candidates), call.Arguments, name, call.Span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var function = selected.Candidate.Function!;
        if (!CheckAccessible(function, call.Span))
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserFunction, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var resultType = function.IsNative ? function.ReturnType : ResolveFunctionReturnType(function);
        _model.Calls[call] = new ResolvedCall
        {
            Kind = function.IsNative ? CallKind.NativeFunction : CallKind.UserFunction,
            Function = function,
            ResultType = resultType,
        };
        return resultType;
    }

    private VeyraType ResolveStaticMethodCall(CallExpression call, MemberAccessExpression member, TypeSymbol owner)
    {
        List<FunctionSymbol> all = owner is ClassSymbol cls
            ? CollectClassMethods(cls, member.MemberName)
            : owner.Methods.Where(m => m.Name == member.MemberName).ToList();
        var statics = all.Where(m => m.IsStatic).ToList();
        if (statics.Count == 0)
        {
            CheckArgsLoosely(call);
            if (all.Count > 0)
                Error("VEY3082", $"'{member.MemberName}' is an instance method of '{owner.Name}' and cannot be called through the type name. Create a value first.", member.MemberSpan);
            else if (owner.Fields.Any(f => f.Name == member.MemberName && f.IsStatic))
                Error("VEY3093", $"'{member.MemberName}' is a static field, not a method.", member.MemberSpan);
            else
                Error("VEY3084", $"Type '{owner.Name}' has no static method '{member.MemberName}'.", member.MemberSpan);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var selected = SelectCandidate(BuildFunctionCandidates(statics), call.Arguments, member.MemberName, call.Span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var function = selected.Candidate.Function!;
        if (!CheckAccessible(function, call.Span))
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var resultType = ResolveFunctionReturnType(function);
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.UserMethod,
            Function = function,
            ResultType = resultType,
            ImplicitSelf = false,
            ReceiverType = owner.Type,
            DeclaringTypeCsName = (function.Owner ?? owner).CSharpTypeName,
        };
        return resultType;
    }

    private VeyraType CheckSuperMethodCall(CallExpression call, MemberAccessExpression member)
    {
        if (!HasContext || CurrentContext.OwnerClass is null)
        {
            CheckArgsLoosely(call);
            Error("VEY3078", "'super' can only be used inside a class method.", member.Target.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, IsSuperCall = true, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var cls = CurrentContext.OwnerClass;
        if (cls.BaseClass is not null)
        {
            var baseMethods = CollectClassMethods(cls.BaseClass, member.MemberName);
            if (baseMethods.Count == 0)
            {
                CheckArgsLoosely(call);
                Error("VEY3084", $"Base class '{cls.BaseClass.Name}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, IsSuperCall = true, ReceiverType = cls.BaseClass.Type, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            return ResolveMethodCall(call, baseMethods, member.MemberName, member.MemberSpan, implicitSelf: false, isSuperCall: true, cls.BaseClass.Type);
        }
        if (cls.ExternalBase is not null)
        {
            var info = _metadata.FindTypeByCSharpName(cls.ExternalBase);
            if (info is not null)
            {
                var methods = _metadata.FindMethods(info, member.MemberName, staticOnly: false);
                if (methods.Count > 0)
                {
                    var selected = SelectCandidate(BuildExternalMethodCandidates(methods), call.Arguments, $"{info.DisplayName}.{member.MemberName}", member.MemberSpan);
                    if (selected is null)
                    {
                        _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalInstance, IsSuperCall = true, ReceiverType = cls.ExternalBase, ResultType = ErrorType.Instance };
                        return ErrorType.Instance;
                    }
                    var method = selected.Candidate.ExternalMethod!;
                    _model.Calls[call] = new ResolvedCall
                    {
                        Kind = CallKind.ExternalInstance,
                        IsSuperCall = true,
                        MemberCsName = method.CSharpName,
                        DeclaringTypeCsName = method.DeclaringType.CSharpName,
                        ReceiverType = cls.ExternalBase,
                        ResultType = method.ReturnType,
                    };
                    return method.ReturnType;
                }
            }
        }
        CheckArgsLoosely(call);
        Error("VEY3078", $"'super' cannot be used in class '{cls.Name}': there is no base method '{member.MemberName}'.", member.Span);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, IsSuperCall = true, ResultType = ErrorType.Instance };
        return ErrorType.Instance;
    }

    private VeyraType CheckClassInstanceCall(CallExpression call, MemberAccessExpression member, ClassType cls)
    {
        var targetType = cls;
        var field = cls.Symbol.FindField(member.MemberName);
        if (field is not null)
        {
            if (field.IsStatic)
            {
                CheckArgsLoosely(call);
                Error("VEY3082", $"Static member '{member.MemberName}' must be accessed through the type name: {DeclaringTypeName(field.Owner ?? cls.Symbol)}.{member.MemberName}.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
            }
            if (field.Type is FunctionType functionType) return ResolveDelegateInvokeMember(call, functionType, member.MemberName, targetType);
            CheckArgsLoosely(call);
            Error("VEY3093", $"'{member.MemberName}' is a field of type '{field.Type.DisplayName}', not a function.", member.MemberSpan);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.DelegateInvoke, ReceiverType = targetType, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var allMethods = CollectClassMethods(cls.Symbol, member.MemberName);
        var methods = allMethods.Where(m => !m.IsStatic).ToList();
        if (methods.Count == 0 && allMethods.Any(m => m.IsStatic))
        {
            var staticMethod = allMethods.First(m => m.IsStatic);
            CheckArgsLoosely(call);
            Error("VEY3082", $"Static method '{member.MemberName}' cannot be called on an instance. Use {DeclaringTypeName(staticMethod.Owner ?? cls.Symbol)}.{member.MemberName}(...).", member.MemberSpan);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        if (methods.Count > 0)
            return ResolveMethodCall(call, methods, member.MemberName, member.MemberSpan, implicitSelf: false, isSuperCall: false, targetType);

        // Members inherited from a .NET base type (for example Error.message).
        var externalMethods = new List<ExternalMethodInfo>();
        for (var current = cls.Symbol; current is not null && externalMethods.Count == 0; current = current.BaseClass)
        {
            if (current.ExternalBase is null) continue;
            var info = _metadata.FindTypeByCSharpName(current.ExternalBase);
            if (info is not null) externalMethods.AddRange(_metadata.FindMethods(info, member.MemberName, staticOnly: false));
        }
        if (externalMethods.Count > 0)
            return ResolveExternalInstanceCall(call, externalMethods, targetType, member.MemberSpan);

        CheckArgsLoosely(call);
        Error("VEY3084", $"Type '{cls.Symbol.Name}' has no method '{member.MemberName}'.", member.MemberSpan);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.UserMethod, ReceiverType = targetType, ResultType = ErrorType.Instance };
        return ErrorType.Instance;
    }

    private VeyraType ResolveExternalInstanceCall(CallExpression call, IReadOnlyList<ExternalMethodInfo> methods, VeyraType receiverType, SourceSpan span)
    {
        var first = methods[0];
        var displayName = $"{first.DeclaringType.DisplayName}.{first.CSharpName}";
        var selected = SelectCandidate(BuildExternalMethodCandidates(methods), call.Arguments, displayName, span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.ExternalInstance, ReceiverType = receiverType, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        var method = selected.Candidate.ExternalMethod!;
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.ExternalInstance,
            MemberCsName = method.CSharpName,
            DeclaringTypeCsName = method.DeclaringType.CSharpName,
            ReceiverType = receiverType,
            ResultType = method.ReturnType,
        };
        return method.ReturnType;
    }

    private VeyraType ResolveMethodCall(CallExpression call, List<FunctionSymbol> methods, string name, SourceSpan span, bool implicitSelf, bool isSuperCall, VeyraType receiverType)
    {
        var selected = SelectCandidate(BuildFunctionCandidates(methods), call.Arguments, name, span);
        if (selected is null)
        {
            _model.Calls[call] = new ResolvedCall
            {
                Kind = CallKind.UserMethod,
                IsSuperCall = isSuperCall,
                ImplicitSelf = implicitSelf,
                ReceiverType = receiverType,
                ResultType = ErrorType.Instance,
            };
            return ErrorType.Instance;
        }
        var function = selected.Candidate.Function!;
        if (!implicitSelf && !CheckAccessible(function, span))
        {
            _model.Calls[call] = new ResolvedCall
            {
                Kind = CallKind.UserMethod,
                IsSuperCall = isSuperCall,
                ImplicitSelf = implicitSelf,
                ReceiverType = receiverType,
                ResultType = ErrorType.Instance,
            };
            return ErrorType.Instance;
        }
        var resultType = ResolveFunctionReturnType(function);
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.UserMethod,
            Function = function,
            ResultType = resultType,
            ImplicitSelf = implicitSelf,
            IsSuperCall = isSuperCall,
            ReceiverType = receiverType,
        };
        return resultType;
    }

    // -----------------------------------------------------------------------
    // Collection method calls
    // -----------------------------------------------------------------------

    private VeyraType ResolveListMethodCall(CallExpression call, ListType list, MemberAccessExpression member)
    {
        var args = call.Arguments;
        var element = list.ElementType;
        var name = member.MemberName;
        var isDynamicList = element.Kind == TypeKind.Dynamic;
        if (isDynamicList && name is "forEach" or "map" or "filter" or "any" or "all" or "reduce")
        {
            CheckArgsLoosely(call);
            Error("VEY3099", $"Method '{name}' is not supported on lists with dynamic element type.", member.MemberSpan);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = list, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        CollectionMethodKind kind;
        VeyraType result;
        switch (name)
        {
            case "add": kind = CollectionMethodKind.ListAdd; result = PrimitiveType.Void; break;
            case "insert": kind = CollectionMethodKind.ListInsert; result = PrimitiveType.Void; break;
            case "remove": kind = CollectionMethodKind.ListRemove; result = PrimitiveType.Bool; break;
            case "removeAt": kind = CollectionMethodKind.ListRemoveAt; result = PrimitiveType.Void; break;
            case "contains": kind = CollectionMethodKind.ListContains; result = PrimitiveType.Bool; break;
            case "indexOf": kind = CollectionMethodKind.ListIndexOf; result = PrimitiveType.Int; break;
            case "clear": kind = CollectionMethodKind.ListClear; result = PrimitiveType.Void; break;
            case "forEach": kind = CollectionMethodKind.ListForEach; result = PrimitiveType.Void; break;
            case "map": kind = CollectionMethodKind.ListMap; result = ErrorType.Instance; break;
            case "filter": kind = CollectionMethodKind.ListFilter; result = new ListType(element); break;
            case "any": kind = CollectionMethodKind.ListAny; result = PrimitiveType.Bool; break;
            case "all": kind = CollectionMethodKind.ListAll; result = PrimitiveType.Bool; break;
            case "reduce": kind = CollectionMethodKind.ListReduce; result = element; break;
            default:
                CheckArgsLoosely(call);
                Error("VEY3084", $"Type '{list.DisplayName}' has no method '{name}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = list, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
        var expectedCount = kind switch
        {
            CollectionMethodKind.ListClear => 0,
            CollectionMethodKind.ListInsert or CollectionMethodKind.ListReduce => 2,
            _ => 1,
        };
        if (args.Count != expectedCount)
        {
            CheckArgsLoosely(call);
            Error("VEY3097", $"Method '{name}' expects {expectedCount} argument(s), but {args.Count} were given.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = list, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        switch (kind)
        {
            case CollectionMethodKind.ListAdd:
            case CollectionMethodKind.ListRemove:
            case CollectionMethodKind.ListContains:
            case CollectionMethodKind.ListIndexOf:
                CheckAssignable(args[0], element, out _);
                break;
            case CollectionMethodKind.ListInsert:
                CheckAssignable(args[0], PrimitiveType.Int, out _);
                CheckAssignable(args[1], element, out _);
                break;
            case CollectionMethodKind.ListRemoveAt:
                CheckAssignable(args[0], PrimitiveType.Int, out _);
                break;
            case CollectionMethodKind.ListForEach:
                CheckCallbackArgument(args[0], new[] { element }, PrimitiveType.Void, name);
                break;
            case CollectionMethodKind.ListMap:
            {
                var callback = CheckCallbackArgument(args[0], new[] { element }, null, name);
                if (callback is null || callback.ReturnType is ErrorType)
                {
                    result = ErrorType.Instance;
                }
                else if (callback.ReturnType == PrimitiveType.Void)
                {
                    Error("VEY3102", "The callback of 'map' must return a value.", args[0].Span);
                    result = ErrorType.Instance;
                }
                else
                {
                    result = new ListType(callback.ReturnType);
                }
                break;
            }
            case CollectionMethodKind.ListFilter:
            case CollectionMethodKind.ListAny:
            case CollectionMethodKind.ListAll:
                CheckCallbackArgument(args[0], new[] { element }, PrimitiveType.Bool, name);
                break;
            case CollectionMethodKind.ListReduce:
                CheckAssignable(args[0], element, out _);
                CheckCallbackArgument(args[1], new[] { element, element }, element, name);
                break;
        }
        _model.Calls[call] = new ResolvedCall
        {
            Kind = CallKind.CollectionMethod,
            CollectionMethod = kind,
            ReceiverType = list,
            ResultType = result,
        };
        return result;
    }

    private FunctionType? CheckCallbackArgument(Expression arg, IReadOnlyList<VeyraType> paramTypes, VeyraType? expectedReturn, string methodName)
    {
        if (arg is LambdaExpression lambda)
        {
            if (expectedReturn is not null)
            {
                var expected = new FunctionType(paramTypes, expectedReturn);
                var type = CheckExpression(lambda, expected);
                return type as FunctionType ?? new FunctionType(paramTypes, expectedReturn);
            }
            var inferred = CheckLambdaWithParamTypes(lambda, paramTypes);
            _model.Types[lambda] = inferred;
            return inferred;
        }
        var argType = CheckExpression(arg, null);
        if (argType is ErrorType) return new FunctionType(paramTypes, expectedReturn ?? ErrorType.Instance);
        if (argType is FunctionType functionType)
        {
            if (functionType.ParameterTypes.Count != paramTypes.Count)
            {
                Error("VEY3106", $"Callback for '{methodName}' has {functionType.ParameterTypes.Count} parameter(s), but {paramTypes.Count} are expected.", arg.Span);
                return null;
            }
            for (var i = 0; i < paramTypes.Count; i++)
            {
                if (!functionType.ParameterTypes[i].Equals(paramTypes[i]))
                {
                    Error("VEY3109", $"Callback for '{methodName}' has parameter type '{functionType.ParameterTypes[i].DisplayName}', but '{paramTypes[i].DisplayName}' is expected.", arg.Span);
                    return null;
                }
            }
            if (expectedReturn is not null && !functionType.ReturnType.Equals(expectedReturn) && functionType.ReturnType != ErrorType.Instance)
            {
                Error("VEY3110", $"Callback for '{methodName}' returns '{functionType.ReturnType.DisplayName}', but '{expectedReturn.DisplayName}' is expected.", arg.Span);
                return null;
            }
            if (expectedReturn is null && functionType.ReturnType == PrimitiveType.Void)
            {
                Error("VEY3102", $"The callback for '{methodName}' must return a value.", arg.Span);
                return null;
            }
            return functionType;
        }
        Error("VEY3093", $"Argument of '{methodName}' must be a function or lambda, not '{argType.DisplayName}'.", arg.Span);
        return null;
    }

    private VeyraType ResolveFixedArrayMethodCall(CallExpression call, FixedArrayType array, MemberAccessExpression member)
    {
        CollectionMethodKind kind;
        VeyraType result;
        switch (member.MemberName)
        {
            case "contains": kind = CollectionMethodKind.ArrayContains; result = PrimitiveType.Bool; break;
            case "indexOf": kind = CollectionMethodKind.ArrayIndexOf; result = PrimitiveType.Int; break;
            default:
                CheckArgsLoosely(call);
                Error("VEY3084", $"Type '{array.DisplayName}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = array, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
        if (call.Arguments.Count != 1)
        {
            CheckArgsLoosely(call);
            Error("VEY3097", $"Method '{member.MemberName}' expects 1 argument, but {call.Arguments.Count} were given.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = array, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        CheckAssignable(call.Arguments[0], array.ElementType, out _);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = array, ResultType = result };
        return result;
    }

    private VeyraType ResolveSetMethodCall(CallExpression call, SetType set, MemberAccessExpression member)
    {
        var element = set.ElementType;
        CollectionMethodKind kind;
        VeyraType result;
        switch (member.MemberName)
        {
            case "add": kind = CollectionMethodKind.SetAdd; result = PrimitiveType.Bool; break;
            case "remove": kind = CollectionMethodKind.SetRemove; result = PrimitiveType.Bool; break;
            case "contains": kind = CollectionMethodKind.SetContains; result = PrimitiveType.Bool; break;
            case "clear": kind = CollectionMethodKind.SetClear; result = PrimitiveType.Void; break;
            default:
                CheckArgsLoosely(call);
                Error("VEY3084", $"Type '{set.DisplayName}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = set, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
        var expectedCount = kind == CollectionMethodKind.SetClear ? 0 : 1;
        if (call.Arguments.Count != expectedCount)
        {
            CheckArgsLoosely(call);
            Error("VEY3097", $"Method '{member.MemberName}' expects {expectedCount} argument(s), but {call.Arguments.Count} were given.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = set, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        if (kind != CollectionMethodKind.SetClear) CheckAssignable(call.Arguments[0], element, out _);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = set, ResultType = result };
        return result;
    }

    private VeyraType ResolveDictMethodCall(CallExpression call, DictType dict, MemberAccessExpression member)
    {
        var args = call.Arguments;
        var value = dict.ValueType;
        CollectionMethodKind kind;
        VeyraType result;
        int expectedCount;
        switch (member.MemberName)
        {
            case "get": kind = CollectionMethodKind.DictGet; result = value; expectedCount = 1; break;
            case "set": kind = CollectionMethodKind.DictSet; result = PrimitiveType.Void; expectedCount = 2; break;
            case "contains": kind = CollectionMethodKind.DictContains; result = PrimitiveType.Bool; expectedCount = 1; break;
            case "remove": kind = CollectionMethodKind.DictRemove; result = PrimitiveType.Bool; expectedCount = 1; break;
            case "clear": kind = CollectionMethodKind.DictClear; result = PrimitiveType.Void; expectedCount = 0; break;
            case "keys": kind = CollectionMethodKind.DictKeys; result = new ListType(PrimitiveType.String); expectedCount = 0; break;
            case "values": kind = CollectionMethodKind.DictValues; result = new ListType(value); expectedCount = 0; break;
            default:
                CheckArgsLoosely(call);
                Error("VEY3084", $"Type '{dict.DisplayName}' has no method '{member.MemberName}'.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = dict, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
        if (args.Count != expectedCount)
        {
            CheckArgsLoosely(call);
            Error("VEY3097", $"Method '{member.MemberName}' expects {expectedCount} argument(s), but {args.Count} were given.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = dict, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        if (kind is CollectionMethodKind.DictGet or CollectionMethodKind.DictSet or CollectionMethodKind.DictContains or CollectionMethodKind.DictRemove)
            CheckAssignable(args[0], PrimitiveType.String, out _);
        if (kind == CollectionMethodKind.DictSet)
            CheckAssignable(args[1], value, out _);
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = dict, ResultType = result };
        return result;
    }

    private VeyraType ResolveDynamicMethodCall(CallExpression call, MemberAccessExpression member)
    {
        var args = call.Arguments;
        CollectionMethodKind kind;
        switch (member.MemberName)
        {
            case "add": kind = CollectionMethodKind.DynamicAdd; break;
            case "insert": kind = CollectionMethodKind.DynamicInsert; break;
            case "remove": kind = CollectionMethodKind.DynamicRemove; break;
            case "removeAt": kind = CollectionMethodKind.DynamicRemoveAt; break;
            case "contains": kind = CollectionMethodKind.DynamicContains; break;
            case "indexOf": kind = CollectionMethodKind.DynamicIndexOf; break;
            case "clear": kind = CollectionMethodKind.DynamicClear; break;
            default:
                CheckArgsLoosely(call);
                Error("VEY3098", $"Cannot call method '{member.MemberName}' on a dynamic value. Dynamic values support: add, insert, remove, removeAt, contains, indexOf, clear.", member.MemberSpan);
                _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, ReceiverType = PrimitiveType.Dynamic, ResultType = ErrorType.Instance };
                return ErrorType.Instance;
        }
        var arity = kind switch
        {
            CollectionMethodKind.DynamicInsert => 2,
            CollectionMethodKind.DynamicClear => 0,
            _ => 1,
        };
        if (args.Count != arity)
        {
            CheckArgsLoosely(call);
            Error("VEY3097", $"Method '{member.MemberName}' expects {arity} argument(s), but {args.Count} were given.", call.Span);
            _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = PrimitiveType.Dynamic, ResultType = ErrorType.Instance };
            return ErrorType.Instance;
        }
        if (kind == CollectionMethodKind.DynamicInsert) CheckAssignable(args[0], PrimitiveType.Int, out _);
        if (kind == CollectionMethodKind.DynamicRemoveAt) CheckAssignable(args[0], PrimitiveType.Int, out _);
        foreach (var arg in args)
        {
            if (!_model.Types.ContainsKey(arg)) CheckExpression(arg, null);
        }
        var result = kind switch
        {
            CollectionMethodKind.DynamicRemove or CollectionMethodKind.DynamicContains => PrimitiveType.Bool,
            CollectionMethodKind.DynamicIndexOf => PrimitiveType.Int,
            _ => PrimitiveType.Void,
        };
        _model.Calls[call] = new ResolvedCall { Kind = CallKind.CollectionMethod, CollectionMethod = kind, ReceiverType = PrimitiveType.Dynamic, ResultType = result };
        return result;
    }
}
