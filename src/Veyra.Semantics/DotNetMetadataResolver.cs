using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Veyra.Core.Types;
using RoslynTypeKind = Microsoft.CodeAnalysis.TypeKind;
using VTypeKind = Veyra.Core.Types.TypeKind;

namespace Veyra.Semantics;

public sealed class ExternalTypeInfo
{
    public INamedTypeSymbol Symbol { get; }
    public string CSharpName { get; }
    public string DisplayName { get; }
    public bool IsValueType { get; }
    public bool IsEnum { get; }

    public ExternalTypeInfo(INamedTypeSymbol symbol)
    {
        Symbol = symbol;
        CSharpName = DotNetMetadataResolver.ToCSharpName(symbol);
        DisplayName = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        IsValueType = symbol.IsValueType;
        IsEnum = symbol.TypeKind == RoslynTypeKind.Enum;
    }

    public ExternalType ToVeyraType() => new(CSharpName, DisplayName, IsValueType);
}

public sealed class ExternalParameterInfo
{
    public string Name { get; init; } = "";
    public ITypeSymbol Symbol { get; init; } = null!;
    public VeyraType VeyraType { get; init; } = PrimitiveType.Void;
    public bool IsParams { get; init; }
    public bool HasDefault { get; init; }
    public bool IsRefLike { get; init; }
}

public sealed class ExternalMethodInfo
{
    public IMethodSymbol Symbol { get; init; } = null!;
    public ExternalTypeInfo DeclaringType { get; init; } = null!;
    public string CSharpName { get; init; } = "";
    public bool IsStatic { get; init; }
    public bool IsGeneric { get; init; }
    public VeyraType ReturnType { get; init; } = PrimitiveType.Void;
    public List<ExternalParameterInfo> Parameters { get; init; } = new();
}

public sealed class ExternalConstructorInfo
{
    public ExternalTypeInfo DeclaringType { get; init; } = null!;
    public List<ExternalParameterInfo> Parameters { get; init; } = new();
}

public sealed class ExternalMemberInfo
{
    public string CSharpName { get; init; } = "";
    public ExternalTypeInfo DeclaringType { get; init; } = null!;
    public VeyraType Type { get; init; } = PrimitiveType.Void;
    public bool IsStatic { get; init; }
    public bool IsWritable { get; init; }
    public bool IsField { get; init; }
    public bool IsEnumMember { get; init; }
}

/// <summary>Resolves .NET types and members from metadata using Roslyn.</summary>
public sealed class DotNetMetadataResolver
{
    private readonly CSharpCompilation _compilation;
    private readonly Dictionary<string, ExternalTypeInfo?> _typeCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<ExternalTypeInfo>> _typeCandidatesCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExternalTypeInfo> _infoBySymbol = new(StringComparer.Ordinal);

    public DotNetMetadataResolver(IEnumerable<string> extraReferencePaths, string? runtimeAssemblyPath)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                paths.Add(path);
        }
        foreach (var path in extraReferencePaths)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) paths.Add(Path.GetFullPath(path));
        }
        if (!string.IsNullOrWhiteSpace(runtimeAssemblyPath) && File.Exists(runtimeAssemblyPath))
            paths.Add(Path.GetFullPath(runtimeAssemblyPath!));

        var references = new List<MetadataReference>();
        foreach (var path in paths)
        {
            try
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
            catch (Exception)
            {
                // Ignore unreadable native or non-managed files.
            }
        }

        _compilation = CSharpCompilation.Create(
            "VeyraMetadataContext",
            Array.Empty<SyntaxTree>(),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    public CSharpCompilation Compilation => _compilation;

    public static string ToCSharpName(ITypeSymbol symbol)
    {
        return symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    public VeyraType MapToVeyra(ITypeSymbol symbol)
    {
        switch (symbol)
        {
            case IArrayTypeSymbol array:
                return new FixedArrayType(MapToVeyra(array.ElementType), -1);
            case IPointerTypeSymbol:
                return new ExternalType("global::System.IntPtr", "IntPtr", isValueType: true);
            case IFunctionPointerTypeSymbol:
                return new ExternalType("global::System.IntPtr", "IntPtr", isValueType: true);
            case INamedTypeSymbol named when named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && named.TypeArguments.Length == 1:
                return MapToVeyra(named.TypeArguments[0]);
            case INamedTypeSymbol named:
                if (named.ContainingNamespace?.ToDisplayString() == "Veyra.Runtime" && named.TypeArguments.Length == 1)
                {
                    var element = MapToVeyra(named.TypeArguments[0]);
                    switch (named.Name)
                    {
                        case "VeyraList": return new ListType(element);
                        case "VeyraSet": return new SetType(element);
                        case "VeyraDict": return new DictType(element);
                    }
                }
                if (named.ContainingNamespace?.ToDisplayString() == "Veyra.Runtime" && named.Name == "VeyraDynamicList")
                    return PrimitiveType.Dynamic;
                switch (named.SpecialType)
                {
                    case SpecialType.System_Int32: return PrimitiveType.Int;
                    case SpecialType.System_UInt32: return PrimitiveType.UInt;
                    case SpecialType.System_Byte: return PrimitiveType.Byte;
                    case SpecialType.System_SByte: return PrimitiveType.SByte;
                    case SpecialType.System_Int16: return PrimitiveType.Short;
                    case SpecialType.System_UInt16: return PrimitiveType.UShort;
                    case SpecialType.System_Int64: return PrimitiveType.Long;
                    case SpecialType.System_UInt64: return PrimitiveType.ULong;
                    case SpecialType.System_Single: return PrimitiveType.Float;
                    case SpecialType.System_Double: return PrimitiveType.Double;
                    case SpecialType.System_Boolean: return PrimitiveType.Bool;
                    case SpecialType.System_Char: return PrimitiveType.Char;
                    case SpecialType.System_String: return PrimitiveType.String;
                    case SpecialType.System_Void: return PrimitiveType.Void;
                    case SpecialType.System_Object: return PrimitiveType.Dynamic;
                }
                return new ExternalType(ToCSharpName(named), named.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), named.IsValueType);
            case ITypeParameterSymbol:
                return new ExternalType(ToCSharpName(symbol), symbol.Name, isValueType: false);
            default:
                return new ExternalType(ToCSharpName(symbol), symbol.Name, isValueType: false);
        }
    }

    public ExternalTypeInfo? FindType(string name, IReadOnlyList<string> importedNamespaces)
    {
        var candidates = FindTypes(name, importedNamespaces);
        return candidates.Count > 0 ? candidates[0] : null;
    }

    /// <summary>
    /// Returns every publicly accessible .NET type that matches <paramref name="name"/> in the
    /// supplied namespaces. Multiple distinct results mean an ambiguous simple name.
    /// </summary>
    public IReadOnlyList<ExternalTypeInfo> FindTypes(string name, IReadOnlyList<string> importedNamespaces)
    {
        var key = name + "|" + string.Join(",", importedNamespaces);
        if (_typeCandidatesCache.TryGetValue(key, out var cached)) return cached;

        var results = new List<ExternalTypeInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(INamedTypeSymbol? symbol)
        {
            if (symbol is null || !IsPubliclyAccessible(symbol)) return;
            var info = GetInfo(symbol);
            if (seen.Add(info.CSharpName)) results.Add(info);
        }

        if (!name.Contains('.') && !name.Contains('+'))
        {
            foreach (var ns in importedNamespaces)
                Add(_compilation.GetTypeByMetadataName(ns + "." + name));
        }
        else
        {
            foreach (var ns in importedNamespaces)
                Add(FindTypeSymbol(ns + "." + name));
            Add(FindTypeSymbol(name));
        }

        _typeCache[key] = results.Count == 0 ? null : results[0];
        _typeCandidatesCache[key] = results;
        return results;
    }

    private static bool IsPubliclyAccessible(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public) return false;
        }
        return true;
    }

    /// <summary>Returns true when the .NET metadata contains the namespace.</summary>
    public bool NamespaceExists(string name)
    {
        INamespaceSymbol? current = _compilation.GlobalNamespace;
        foreach (var part in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
            if (current is null) return false;
        }
        return true;
    }

    /// <summary>Returns all publicly accessible top-level types declared in a .NET namespace.</summary>
    public IReadOnlyList<ExternalTypeInfo> FindTypesInNamespace(string name)
    {
        INamespaceSymbol? current = _compilation.GlobalNamespace;
        foreach (var part in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
            if (current is null) return Array.Empty<ExternalTypeInfo>();
        }
        return current.GetTypeMembers()
            .Where(IsPubliclyAccessible)
            .Select(GetInfo)
            .ToList();
    }

    /// <summary>Finds a type by metadata name, including nested types written with dots such as <c>System.Environment.SpecialFolder</c>.</summary>
    private INamedTypeSymbol? FindTypeSymbol(string name)
    {
        var direct = _compilation.GetTypeByMetadataName(name);
        if (direct is not null) return direct;
        if (name.Contains('+')) return null;
        // Nested .NET types use '+' in metadata names: try every dotted suffix as nested types.
        var candidate = name;
        while (true)
        {
            var dot = candidate.LastIndexOf('.');
            if (dot <= 0) break;
            candidate = candidate[..dot] + "+" + candidate[(dot + 1)..];
            var symbol = _compilation.GetTypeByMetadataName(candidate);
            if (symbol is not null) return symbol;
        }
        return null;
    }

    /// <summary>True when the external type has an implicit conversion operator to <c>bool</c>.</summary>
    public bool HasImplicitConversionToBool(ExternalTypeInfo info)
    {
        var boolean = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var conversion = _compilation.ClassifyConversion(info.Symbol, boolean);
        return conversion.IsImplicit && !conversion.IsIdentity;
    }

    /// <summary>True when <c>bool</c> has an implicit conversion operator to the external type.</summary>
    public bool HasImplicitConversionFromBool(ExternalTypeInfo info)
    {
        var boolean = _compilation.GetSpecialType(SpecialType.System_Boolean);
        var conversion = _compilation.ClassifyConversion(boolean, info.Symbol);
        return conversion.IsImplicit && !conversion.IsIdentity;
    }

    /// <summary>True when the external type defines a public static <c>op_True</c> returning <c>bool</c>.</summary>
    public bool HasBooleanTrueOperator(ExternalTypeInfo info)
    {
        for (var current = info.Symbol; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers("op_True"))
            {
                if (member is not IMethodSymbol method) continue;
                if (!method.IsStatic || method.DeclaredAccessibility != Accessibility.Public) continue;
                if (method.Parameters.Length != 1) continue;
                if (method.ReturnType.SpecialType != SpecialType.System_Boolean) continue;
                return true;
            }
        }
        return false;
    }

    public ExternalTypeInfo? FindTypeByCSharpName(ExternalType type)
    {
        foreach (var info in _infoBySymbol.Values)
        {
            if (info.CSharpName == type.CSharpName) return info;
        }
        var csharp = type.CSharpName;
        if (!csharp.StartsWith("global::", StringComparison.Ordinal)) return null;
        var metadataName = csharp["global::".Length..];
        if (metadataName.Contains('<')) return null;
        var symbol = FindTypeSymbol(metadataName);
        return symbol is null ? null : GetInfo(symbol);
    }

    public ExternalTypeInfo GetInfo(INamedTypeSymbol symbol)
    {
        var key = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (_infoBySymbol.TryGetValue(key, out var info)) return info;
        info = new ExternalTypeInfo(symbol);
        _infoBySymbol[key] = info;
        return info;
    }

    public ExternalTypeInfo? GetSystemStringInfo() => FindType("String", new[] { "System" });

    private static IEnumerable<string> NameCandidates(string veyraName)
    {
        yield return veyraName;
        if (veyraName.Length > 0 && char.IsLower(veyraName[0]))
            yield return char.ToUpperInvariant(veyraName[0]) + veyraName[1..];
        if (veyraName.Contains('_'))
        {
            var parts = veyraName.Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
            {
                var pascal = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
                if (pascal != veyraName) yield return pascal;
            }
        }
    }

    public static int NameMatchPenalty(string veyraName, string csharpName) => veyraName == csharpName ? 0 : 1;

    public IReadOnlyList<ExternalMethodInfo> FindMethods(ExternalTypeInfo type, string veyraName, bool staticOnly)
    {
        var candidates = NameCandidates(veyraName).ToList();
        var results = new List<ExternalMethodInfo>();
        for (var current = type.Symbol; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IMethodSymbol method) continue;
                if (method.MethodKind != MethodKind.Ordinary) continue;
                if (!candidates.Contains(method.Name)) continue;
                if (method.DeclaredAccessibility != Accessibility.Public) continue;
                if (staticOnly && !method.IsStatic) continue;
                if (method.IsGenericMethod) continue;
                if (method.ReturnsByRef || method.ReturnsByRefReadonly) continue;
                if (method.Parameters.Any(p => p.RefKind is RefKind.Ref or RefKind.Out or RefKind.In)) continue;
                if (method.Parameters.Length > 0 && method.Parameters[^1].IsParams) continue;

                var parameters = new List<ExternalParameterInfo>();
                var skip = false;
                foreach (var parameter in method.Parameters)
                {
                    if (parameter.Type.TypeKind == RoslynTypeKind.Pointer || parameter.Type.TypeKind == RoslynTypeKind.FunctionPointer)
                    {
                        skip = true;
                        break;
                    }
                    parameters.Add(new ExternalParameterInfo
                    {
                        Name = parameter.Name,
                        Symbol = parameter.Type,
                        VeyraType = MapToVeyra(parameter.Type),
                        HasDefault = parameter.HasExplicitDefaultValue,
                    });
                }
                if (skip) continue;
                results.Add(new ExternalMethodInfo
                {
                    Symbol = method,
                    DeclaringType = GetInfo(method.ContainingType),
                    CSharpName = method.Name,
                    IsStatic = method.IsStatic,
                    ReturnType = MapToVeyra(method.ReturnType),
                    Parameters = parameters,
                });
            }
        }
        return results;
    }

    public IReadOnlyList<ExternalConstructorInfo> FindConstructors(ExternalTypeInfo type)
    {
        var results = new List<ExternalConstructorInfo>();
        foreach (var member in type.Symbol.InstanceConstructors)
        {
            if (member.DeclaredAccessibility != Accessibility.Public) continue;
            if (member.Parameters.Length > 0 && member.Parameters[^1].IsParams) continue;
            var parameters = new List<ExternalParameterInfo>();
            var skip = false;
            foreach (var parameter in member.Parameters)
            {
                if (parameter.RefKind is RefKind.Ref or RefKind.Out or RefKind.In) { skip = true; break; }
                parameters.Add(new ExternalParameterInfo
                {
                    Name = parameter.Name,
                    Symbol = parameter.Type,
                    VeyraType = MapToVeyra(parameter.Type),
                    HasDefault = parameter.HasExplicitDefaultValue,
                });
            }
            if (skip) continue;
            results.Add(new ExternalConstructorInfo { DeclaringType = type, Parameters = parameters });
        }
        return results;
    }

    public IReadOnlyList<ExternalMemberInfo> FindProperties(ExternalTypeInfo type, string veyraName, bool? staticOnly)
    {
        var candidates = NameCandidates(veyraName).ToList();
        var results = new List<ExternalMemberInfo>();
        for (var current = type.Symbol; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol property) continue;
                if (!candidates.Contains(property.Name)) continue;
                if (property.DeclaredAccessibility != Accessibility.Public) continue;
                if (staticOnly is not null && property.IsStatic != staticOnly.Value) continue;
                if (property.Parameters.Length > 0) continue;
                if (property.ReturnsByRef || property.ReturnsByRefReadonly) continue;
                if (property.Type.TypeKind == RoslynTypeKind.Pointer) continue;
                results.Add(new ExternalMemberInfo
                {
                    CSharpName = property.Name,
                    DeclaringType = GetInfo(property.ContainingType),
                    Type = MapToVeyra(property.Type),
                    IsStatic = property.IsStatic,
                    IsWritable = property.SetMethod is not null && property.SetMethod.DeclaredAccessibility == Accessibility.Public,
                    IsField = false,
                });
            }
        }
        return results;
    }

    public IReadOnlyList<ExternalMemberInfo> FindFields(ExternalTypeInfo type, string veyraName, bool? staticOnly)
    {
        var candidates = NameCandidates(veyraName).ToList();
        var results = new List<ExternalMemberInfo>();
        for (var current = type.Symbol; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IFieldSymbol field) continue;
                if (!candidates.Contains(field.Name)) continue;
                if (field.DeclaredAccessibility != Accessibility.Public) continue;
                if (staticOnly is not null && field.IsStatic != staticOnly.Value) continue;
                if (field.Type.TypeKind == RoslynTypeKind.Pointer) continue;
                results.Add(new ExternalMemberInfo
                {
                    CSharpName = field.Name,
                    DeclaringType = GetInfo(field.ContainingType),
                    Type = MapToVeyra(field.Type),
                    IsStatic = field.IsStatic,
                    IsWritable = !field.IsReadOnly && !field.IsConst,
                    IsField = true,
                    IsEnumMember = field.IsConst && field.ContainingType.TypeKind == RoslynTypeKind.Enum,
                });
            }
        }
        return results;
    }

    /// <summary>Returns true when the external type derives from System.Exception.</summary>
    public bool IsExceptionType(ExternalTypeInfo type)
    {
        for (var current = type.Symbol; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == "System.Exception") return true;
        }
        return false;
    }

    public bool IsSealedOrStatic(ExternalTypeInfo type) => type.Symbol.IsSealed || type.Symbol.IsStatic;

    // -----------------------------------------------------------------------
    // Roslyn type construction for Veyra collection/runtime types
    // -----------------------------------------------------------------------

    private INamedTypeSymbol? GetRuntimeType(string metadataName) => _compilation.GetTypeByMetadataName(metadataName);

    public ITypeSymbol? ToRoslynType(VeyraType type)
    {
        switch (type.Kind)
        {
            case VTypeKind.Int: return _compilation.GetSpecialType(SpecialType.System_Int32);
            case VTypeKind.UInt: return _compilation.GetSpecialType(SpecialType.System_UInt32);
            case VTypeKind.Byte: return _compilation.GetSpecialType(SpecialType.System_Byte);
            case VTypeKind.SByte: return _compilation.GetSpecialType(SpecialType.System_SByte);
            case VTypeKind.Short: return _compilation.GetSpecialType(SpecialType.System_Int16);
            case VTypeKind.UShort: return _compilation.GetSpecialType(SpecialType.System_UInt16);
            case VTypeKind.Long: return _compilation.GetSpecialType(SpecialType.System_Int64);
            case VTypeKind.ULong: return _compilation.GetSpecialType(SpecialType.System_UInt64);
            case VTypeKind.Float: return _compilation.GetSpecialType(SpecialType.System_Single);
            case VTypeKind.Double: return _compilation.GetSpecialType(SpecialType.System_Double);
            case VTypeKind.Bool: return _compilation.GetSpecialType(SpecialType.System_Boolean);
            case VTypeKind.Char: return _compilation.GetSpecialType(SpecialType.System_Char);
            case VTypeKind.String: return _compilation.GetSpecialType(SpecialType.System_String);
            case VTypeKind.Void: return _compilation.GetSpecialType(SpecialType.System_Void);
            case VTypeKind.Dynamic: return _compilation.GetSpecialType(SpecialType.System_Object);
            case VTypeKind.List:
            {
                var element = ToRoslynType(((ListType)type).ElementType);
                var definition = GetRuntimeType("Veyra.Runtime.VeyraList`1");
                return element is null || definition is null ? null : definition.Construct(element);
            }
            case VTypeKind.Set:
            {
                var element = ToRoslynType(((SetType)type).ElementType);
                var definition = GetRuntimeType("Veyra.Runtime.VeyraSet`1");
                return element is null || definition is null ? null : definition.Construct(element);
            }
            case VTypeKind.Dict:
            {
                var value = ToRoslynType(((DictType)type).ValueType);
                var definition = GetRuntimeType("Veyra.Runtime.VeyraDict`1");
                return value is null || definition is null ? null : definition.Construct(value);
            }
            case VTypeKind.FixedArray:
            {
                var array = (FixedArrayType)type;
                var element = ToRoslynType(array.ElementType);
                return element is null ? null : _compilation.CreateArrayTypeSymbol(element);
            }
            case VTypeKind.Function:
            {
                var function = (FunctionType)type;
                var paramTypes = new List<ITypeSymbol>();
                foreach (var p in function.ParameterTypes)
                {
                    var mapped = ToRoslynType(p);
                    if (mapped is null) return null;
                    paramTypes.Add(mapped);
                }
                if (function.ReturnType == PrimitiveType.Void)
                {
                    if (paramTypes.Count == 0) return GetRuntimeType("System.Action");
                    var action = _compilation.GetTypeByMetadataName("System.Action`" + paramTypes.Count);
                    return action?.Construct(paramTypes.ToArray());
                }
                var returnMapped = ToRoslynType(function.ReturnType);
                if (returnMapped is null) return null;
                if (paramTypes.Count == 0) return _compilation.GetTypeByMetadataName("System.Func`1")?.Construct(returnMapped);
                var func = _compilation.GetTypeByMetadataName("System.Func`" + (paramTypes.Count + 1));
                if (func is null) return null;
                paramTypes.Add(returnMapped);
                return func.Construct(paramTypes.ToArray());
            }
            case VTypeKind.External:
            {
                var external = (ExternalType)type;
                if (external.CSharpName is "object" or "global::System.Object") return _compilation.GetSpecialType(SpecialType.System_Object);
                var metadata = external.CSharpName.StartsWith("global::", StringComparison.Ordinal) ? external.CSharpName["global::".Length..] : external.CSharpName;
                if (metadata.Contains('<')) return null;
                return _compilation.GetTypeByMetadataName(metadata);
            }
            default:
                return null;
        }
    }

    public bool IsRoslynAssignable(ITypeSymbol from, ITypeSymbol to)
    {
        if (SymbolEqualityComparer.Default.Equals(from, to)) return true;
        var conversion = _compilation.ClassifyConversion(from, to);
        return conversion.IsImplicit;
    }
}
