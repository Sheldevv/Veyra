using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Core.Types;
using Veyra.Interop;

namespace Veyra.Semantics;

/// <summary>Binder and static type checker for Veyra. Produces a <see cref="SemanticModel"/>.</summary>
public sealed partial class SemanticAnalyzer
{
    private readonly CompilationUnit _unit;
    private readonly DiagnosticBag _diagnostics;
    private readonly SemanticOptions _options;
    private readonly SemanticModel _model;
    private readonly DotNetMetadataResolver _metadata;
    private readonly Dictionary<string, TypeSymbol> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FunctionSymbol>> _functionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, VariableSymbol> _globalsByName = new(StringComparer.Ordinal);
    private readonly List<string> _namespaces = new() { "System" };
    private readonly HashSet<string> _dottedNamespaceImports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Clr, string Display)> _builtinExceptions = new(StringComparer.Ordinal)
    {
        ["Error"] = ("global::Veyra.Runtime.VeyraError", "Error"),
        ["FileNotFoundError"] = ("global::System.IO.FileNotFoundException", "FileNotFoundError"),
        ["DirectoryNotFoundError"] = ("global::System.IO.DirectoryNotFoundException", "DirectoryNotFoundError"),
        ["IOException"] = ("global::System.IO.IOException", "IOException"),
        ["Exception"] = ("global::System.Exception", "Exception"),
        ["ArgumentException"] = ("global::System.ArgumentException", "ArgumentException"),
        ["InvalidOperationException"] = ("global::System.InvalidOperationException", "InvalidOperationException"),
        ["FormatException"] = ("global::System.FormatException", "FormatException"),
        ["IndexOutOfRangeException"] = ("global::System.IndexOutOfRangeException", "IndexOutOfRangeException"),
        ["KeyNotFoundException"] = ("global::System.Collections.Generic.KeyNotFoundException", "KeyNotFoundException"),
        ["DivideByZeroException"] = ("global::System.DivideByZeroException", "DivideByZeroException"),
    };

    private readonly Dictionary<string, NativeEnum> _nativeEnums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NativeStruct> _nativeStructs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nativeClassNames = new(StringComparer.Ordinal);

    private readonly HashSet<FunctionSymbol> _pendingReturnTypes = new();
    private readonly Dictionary<FunctionSymbol, CheckState> _functionStates = new();
    private readonly Dictionary<ClassSymbol, VeyraType> _classFieldTypes = new();
    private readonly HashSet<VariableSymbol> _pendingGlobals = new();
    private readonly HashSet<FieldSymbol> _explicitFields = new();
    private readonly Dictionary<VariableDeclarationStatement, VariableSymbol> _globalStatements = new();
    private readonly Stack<FunctionContext> _contextStack = new();
    private readonly HashSet<string> _declaredNamespaces = new(StringComparer.Ordinal);
    private readonly HashSet<string> _importedNamespaces = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usingVeyraNamespaces = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usingDotNetNamespaces = new(StringComparer.Ordinal);
    private readonly List<string> _usingStdModules = new();
    private readonly HashSet<string> _availableStdModules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _namespaceAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _stdAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeSymbol> _typesByNamespace = new(StringComparer.Ordinal);
    private readonly Dictionary<Declaration, string> _declarationNamespaces = new();
    private string _currentNamespace = "";
    private Scope _currentScope = null!;
    private bool _stdImported;

    private enum CheckState { Pending, Checking, Done }

    private sealed class Scope
    {
        public Scope? Parent { get; }
        public bool IsGlobal { get; }
        public bool IsFunctionBoundary { get; }
        public Dictionary<string, Symbol> Variables { get; } = new(StringComparer.Ordinal);

        public Scope(Scope? parent, bool isGlobal = false, bool isFunctionBoundary = false)
        {
            Parent = parent;
            IsGlobal = isGlobal;
            IsFunctionBoundary = isFunctionBoundary;
        }
    }

    private sealed class FunctionContext
    {
        public FunctionSymbol? Function { get; set; }
        public TypeSymbol? OwnerType { get; set; }
        public ClassSymbol? OwnerClass { get; set; }
        public VeyraType? ExpectedReturnType { get; set; }
        public bool InTopLevel { get; set; }
        public bool IsFieldInitializer { get; set; }
        public bool IsStatic { get; set; }
        public string Namespace { get; set; } = "";
        public bool IsLambda { get; set; }
        public LambdaExpression? Lambda { get; set; }
        public List<(VeyraType Type, SourceSpan Span)> ReturnTypes { get; } = new();
        public bool HasVoidReturn { get; set; }
        public int LoopDepth { get; set; }
        public List<VariableSymbol> HoistedLocals { get; } = new();
        public Scope FunctionScope { get; set; } = null!;
        public bool InferReturn => !IsFieldInitializer && !InTopLevel && ExpectedReturnType is null;
    }

    private sealed record StdFunctionDef(string Name, VeyraType[] Parameters, VeyraType ReturnType);

    private static readonly Dictionary<string, StdFunctionDef[]> StdFunctions = BuildStdFunctions();

    private static Dictionary<string, StdFunctionDef[]> BuildStdFunctions()
    {
        var s = PrimitiveType.String;
        var i = PrimitiveType.Int;
        var d = PrimitiveType.Double;
        var b = PrimitiveType.Bool;
        var v = PrimitiveType.Void;
        var l = PrimitiveType.Long;
        var dyn = PrimitiveType.Dynamic;
        StdFunctionDef[] defs =
        {
            new("readLine", Array.Empty<VeyraType>(), s),
            new("readFile", new[] { s }, s),
            new("writeFile", new[] { s, s }, v),
            new("appendFile", new[] { s, s }, v),
            new("fileExists", new[] { s }, b),
            new("directoryExists", new[] { s }, b),
            new("deleteFile", new[] { s }, v),
            new("sqrt", new[] { d }, d),
            new("pow", new[] { d, d }, d),
            new("abs", new[] { i }, i),
            new("abs", new[] { d }, d),
            new("floor", new[] { d }, d),
            new("ceil", new[] { d }, d),
            new("round", new[] { d }, d),
            new("min", new[] { i, i }, i),
            new("min", new[] { d, d }, d),
            new("max", new[] { i, i }, i),
            new("max", new[] { d, d }, d),
            new("random", Array.Empty<VeyraType>(), d),
            new("now", Array.Empty<VeyraType>(), l),
            new("sleep", new[] { i }, v),
            new("exit", new[] { i }, v),
            new("panic", new[] { s }, v),
            new("assert", new[] { b }, v),
            new("assert", new[] { b, s }, v),
            new("parseInt", new[] { s }, i),
            new("parseFloat", new[] { s }, d),
            new("toString", new[] { dyn }, s),
        };
        return defs.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    }

    private SemanticAnalyzer(CompilationUnit unit, DiagnosticBag diagnostics, SemanticOptions options)
    {
        _unit = unit;
        _diagnostics = diagnostics;
        _options = options;
        _model = new SemanticModel(unit, diagnostics);
        _metadata = new DotNetMetadataResolver(options.ReferencePaths, options.RuntimeAssemblyPath ?? DefaultRuntimePath(), options.RuntimeAssemblyImage, options.LoadFrameworkMetadata, options.ReferenceImages);
        _model.Metadata = _metadata;
    }

    private static string? DefaultRuntimePath()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        return File.Exists(candidate) ? candidate : null;
    }

    public static SemanticModel Analyze(CompilationUnit unit, DiagnosticBag diagnostics, SemanticOptions? options = null)
    {
        var analyzer = new SemanticAnalyzer(unit, diagnostics, options ?? new SemanticOptions());
        analyzer.Run();
        return analyzer._model;
    }

    public static SemanticModel Analyze(CompilationUnit unit, out DiagnosticBag diagnostics, SemanticOptions? options = null)
    {
        diagnostics = new DiagnosticBag();
        return Analyze(unit, diagnostics, options);
    }

    public SemanticModel Model => _model;

    // -----------------------------------------------------------------------
    // Pipeline
    // -----------------------------------------------------------------------

    private void Run()
    {
        _currentScope = new Scope(null, isGlobal: true);
        ProcessImports();
        CollectNamespaceNames(_unit.Declarations);
        ProcessUsings();
        CollectTypeShells();
        ResolveBaseTypes();
        BuildMembersAndSignatures();
        PredeclareGlobals();
        CheckFieldInitializers();
        CheckBaseInitializers();
        InferGlobalTypes();
        CheckAllFunctionBodies();
        CheckTopLevelStatements();
    }

    private void Error(string code, string message, SourceSpan span) => _diagnostics.Error(code, message, span);

    private void Warning(string code, string message, SourceSpan span) => _diagnostics.Warning(code, message, span);

    /// <summary>Returns true when <paramref name="symbol"/> can be used from the source file of <paramref name="use"/>.</summary>
    private bool CheckAccessible(Symbol symbol, SourceSpan use)
    {
        if (symbol.Visibility != Visibility.Private) return true;
        if (string.Equals(symbol.Span.FilePath, use.FilePath, StringComparison.Ordinal)) return true;
        var owner = string.IsNullOrEmpty(symbol.Span.FilePath) ? "its module" : $"'{Path.GetFileName(symbol.Span.FilePath)}'";
        Error("VEY3006", $"'{symbol.Name}' is private to {owner} and cannot be accessed from this file.", use);
        return false;
    }

    private bool TryAddAccessibleField(MemberAccessExpression member, FieldSymbol field)
    {
        return CheckAccessible(field, member.MemberSpan);
    }

    // -----------------------------------------------------------------------
    // Imports
    // -----------------------------------------------------------------------

    private void ProcessImports()
    {
        foreach (var import in _unit.Imports)
        {
            var resolved = new ResolvedImport { Directive = import, Kind = import.Kind, Target = import.Target, LibraryName = import.LibraryName, Alias = import.Alias };
            switch (import.Kind)
            {
                case ImportKind.StandardLibrary:
                    if (StandardLibrary.IsLegacyTarget(import.Target))
                    {
                        EnableLegacyStd();
                    }
                    else if (StandardLibrary.TryGetModule(import.Target, out var importedModule))
                    {
                        _availableStdModules.Add(importedModule);
                        _model.StdModules.Add(importedModule);
                        if (import.Alias is { Length: > 0 } stdAlias)
                            TryRegisterAlias(stdAlias, importedModule, import.AliasSpan, isStd: true);
                    }
                    else
                    {
                        Error("VEY3123", $"Unknown standard library module '{import.Target}'. Supported modules: {string.Join(", ", StandardLibrary.ModuleNames.Select(m => "std." + m))}.", import.Span);
                    }
                    break;
                case ImportKind.DotNetNamespace:
                    if (!_namespaces.Contains(import.Target)) _namespaces.Add(import.Target);
                    if (!_model.DotNetNamespaces.Contains(import.Target)) _model.DotNetNamespaces.Add(import.Target);
                    _importedNamespaces.Add(import.Target);
                    if (import.Alias is { Length: > 0 } namespaceAlias)
                        TryRegisterAlias(namespaceAlias, import.Target, import.AliasSpan, isStd: false);
                    break;
                case ImportKind.NativeLibrary:
                    LoadNativeHeader(import, resolved);
                    break;
                case ImportKind.LocalFile:
                    // Local file imports are resolved into the module graph by the compiler pipeline.
                    break;
            }
            _model.Imports.Add(resolved);
        }
    }

    private void EnableLegacyStd()
    {
        _stdImported = true;
        _model.UsesStd = true;
        foreach (var ns in new[] { "System.IO", "System.Collections.Generic", "System.Linq", "System.Text" })
        {
            if (!_namespaces.Contains(ns)) _namespaces.Add(ns);
        }
        foreach (var module in StandardLibrary.ModuleNames)
        {
            _availableStdModules.Add(module);
            _model.StdModules.Add(module);
        }
    }

    private void CollectNamespaceNames(IEnumerable<Declaration> declarations)
    {
        foreach (var declaration in declarations)
        {
            if (declaration is not NamespaceDeclaration namespaceDeclaration) continue;
            _declaredNamespaces.Add(namespaceDeclaration.Name);
            CollectNamespaceNames(namespaceDeclaration.Declarations);
        }
    }

    private bool TryRegisterAlias(string alias, string target, SourceSpan span, bool isStd)
    {
        if (alias.Length == 0) return false;
        var aliases = isStd ? _stdAliases : _namespaceAliases;
        if (aliases.TryGetValue(alias, out var existing))
        {
            if (existing == target) return true;
            var kind = isStd ? "Standard library alias" : "Namespace alias";
            Error("VEY3122", $"{kind} '{alias}' is already used for '{existing}' and cannot also refer to '{target}'.", span);
            return false;
        }
        aliases[alias] = target;
        return true;
    }

    private void ProcessUsings()
    {
        foreach (var directive in _unit.Usings)
        {
            var target = directive.Target;
            if (string.IsNullOrWhiteSpace(target)) continue;
            var resolved = new ResolvedUsing { Directive = directive, Target = target, Alias = directive.Alias };
            if (StandardLibrary.IsLegacyTarget(target))
            {
                EnableLegacyStd();
                resolved.Kind = UsingKind.StandardLibrary;
            }
            else if (StandardLibrary.IsModule(target))
            {
                StandardLibrary.TryGetModule(target, out var module);
                _availableStdModules.Add(module);
                _model.StdModules.Add(module);
                resolved.Kind = UsingKind.StdModule;
                if (directive.Alias is { Length: > 0 } stdAlias)
                {
                    TryRegisterAlias(stdAlias, module, directive.AliasSpan, isStd: true);
                }
                else
                {
                    if (!_usingStdModules.Contains(module)) _usingStdModules.Add(module);
                    _model.UsedStdModules.Add(module);
                }
            }
            else if (_declaredNamespaces.Contains(target))
            {
                resolved.Kind = UsingKind.VeyraNamespace;
                if (directive.Alias is { Length: > 0 } veiraAlias)
                {
                    TryRegisterAlias(veiraAlias, target, directive.AliasSpan, isStd: false);
                }
                else
                {
                    _usingVeyraNamespaces.Add(target);
                    _model.UsingNamespaces.Add(target);
                }
            }
            else if (_metadata.NamespaceExists(target))
            {
                resolved.Kind = UsingKind.DotNetNamespace;
                if (directive.Alias is { Length: > 0 } dotnetAlias)
                {
                    TryRegisterAlias(dotnetAlias, target, directive.AliasSpan, isStd: false);
                }
                else
                {
                    _usingDotNetNamespaces.Add(target);
                    _model.UsingDotNetNamespaces.Add(target);
                    if (!_namespaces.Contains(target)) _namespaces.Add(target);
                }
            }
            else
            {
                Error("VEY3121", $"Namespace '{target}' was not found for 'using'. Check the namespace name and that required packages are restored.", directive.TargetSpan);
                continue;
            }
            _model.Usings.Add(resolved);
        }
    }

    private void LoadNativeHeader(ImportDirective import, ResolvedImport resolved)
    {
        var headerName = import.Target;
        var searchDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(_options.BaseDirectory)) searchDirs.Add(_options.BaseDirectory!);
        searchDirs.AddRange(_options.NativeIncludeDirectories);
        searchDirs.Add(Directory.GetCurrentDirectory());

        string? headerPath = null;
        foreach (var dir in searchDirs.Distinct())
        {
            var candidate = Path.Combine(dir, headerName);
            if (File.Exists(candidate)) { headerPath = candidate; break; }
        }
        if (headerPath is null && Path.IsPathRooted(headerName) && File.Exists(headerName))
            headerPath = headerName;

        if (headerPath is null)
        {
            Error("VEY3041", $"Native header '{headerName}' was not found. Searched: {string.Join(", ", searchDirs.Distinct())}.", import.Span);
            return;
        }

        string text;
        try
        {
            text = File.ReadAllText(headerPath);
        }
        catch (IOException ex)
        {
            Error("VEY3041", $"Cannot read native header '{headerName}': {ex.Message}", import.Span);
            return;
        }

        var library = import.LibraryName ?? "";
        var header = NativeHeaderParser.Parse(text, headerPath, library);
        var baseClassName = "Native_" + SanitizeIdentifier(library.Length > 0 ? library : Path.GetFileNameWithoutExtension(headerName));
        var className = baseClassName;
        var suffix = 2;
        while (!_nativeClassNames.Add(className)) className = baseClassName + "_" + suffix++;
        resolved.Header = header;
        var info = new NativeImportInfo { Header = header, LibraryName = library, ClassName = className };
        _model.NativeImports.Add(info);

        foreach (var nativeEnum in header.Enums)
        {
            if (_types.ContainsKey(nativeEnum.Name))
            {
                Error("VEY3052", $"Native enum '{nativeEnum.Name}' conflicts with a Veyra type of the same name.", import.Span);
                continue;
            }
            _nativeEnums[nativeEnum.Name] = nativeEnum;
        }
        foreach (var nativeStruct in header.Structs)
        {
            if (nativeStruct.Fields.Count == 0) continue;
            if (_types.ContainsKey(nativeStruct.Name))
            {
                Error("VEY3052", $"Native struct '{nativeStruct.Name}' conflicts with a Veyra type of the same name.", import.Span);
                continue;
            }
            _nativeStructs[nativeStruct.Name] = nativeStruct;
        }
        foreach (var function in header.Functions)
        {
            if (function.IsVariadic)
            {
                Warning("VEY3042", $"Variadic C function '{function.Name}' is not supported and is skipped.", import.Span);
                continue;
            }
            var symbol = new FunctionSymbol(function.Name, import.Span)
            {
                IsNative = true,
                NativeLibrary = library,
                NativeEntryPoint = function.Name,
                NativeClass = className,
                ReturnType = NativeTypeMapper.ToVeyraType(function.ReturnType, isParameter: false),
                IsReturnTypeExplicit = true,
            };
            foreach (var parameter in function.Parameters)
            {
                symbol.Parameters.Add(new ParameterSymbol(parameter.Name, import.Span)
                {
                    Type = NativeTypeMapper.ToVeyraType(parameter.Type, isParameter: true),
                    Index = symbol.Parameters.Count,
                });
            }
            AddFunctionSymbol(symbol, import.Span);
        }
    }

    private static string SanitizeIdentifier(string text)
    {
        if (text.Length == 0) return "Library";
        var chars = text.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var result = new string(chars);
        if (char.IsDigit(result[0])) result = "_" + result;
        return result;
    }

    // -----------------------------------------------------------------------
    // Type declarations
    // -----------------------------------------------------------------------

    private static string MangleNamespace(string ns) =>
        "__ns_" + string.Concat(ns.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + "__";

    private static string MangleTypeName(string ns, string name) => MangleNamespace(ns) + name;

    private static string MangleFunctionName(string ns, string name) => MangleNamespace(ns) + name;

    private void CollectTypeShells()
    {
        CollectTypeShells(_unit.Declarations, "");
    }

    private void CollectTypeShells(IEnumerable<Declaration> declarations, string ns)
    {
        foreach (var decl in declarations)
        {
            if (decl is NamespaceDeclaration namespaceDecl)
            {
                _declaredNamespaces.Add(namespaceDecl.Name);
                CollectTypeShells(namespaceDecl.Declarations, namespaceDecl.Name);
                continue;
            }
            var prefix = ns.Length == 0 ? "" : MangleNamespace(ns);
            _declarationNamespaces[decl] = ns;
            switch (decl)
            {
                case ClassDeclaration c:
                {
                    if (ValidateTypeName(c.Name, c.NameSpan, ns))
                    {
                        var symbol = new ClassSymbol(c.Name, c.NameSpan, c, c.Span) { Visibility = c.Visibility, Namespace = ns.Length == 0 ? null : ns, CSharpTypeName = prefix + c.Name };
                        _types[c.Name] = symbol;
                        _typesByNamespace[TypeKey(ns, c.Name)] = symbol;
                        _model.Classes.Add(symbol);
                        _model.Symbols[c] = symbol;
                    }
                    break;
                }
                case StructDeclaration st:
                {
                    if (ValidateTypeName(st.Name, st.NameSpan, ns))
                    {
                        var symbol = new StructSymbol(st.Name, st.NameSpan, st, st.Span) { Visibility = st.Visibility, Namespace = ns.Length == 0 ? null : ns, CSharpTypeName = prefix + st.Name };
                        _types[st.Name] = symbol;
                        _typesByNamespace[TypeKey(ns, st.Name)] = symbol;
                        _model.Structs.Add(symbol);
                        _model.Symbols[st] = symbol;
                    }
                    break;
                }
                case EnumDeclaration e:
                {
                    if (!ValidateTypeName(e.Name, e.NameSpan, ns)) break;
                    var symbol = new EnumSymbol(e.Name, e.NameSpan, e, e.Span) { Visibility = e.Visibility, Namespace = ns.Length == 0 ? null : ns, CSharpTypeName = prefix + e.Name };
                    _types[e.Name] = symbol;
                    _typesByNamespace[TypeKey(ns, e.Name)] = symbol;
                    _model.Enums.Add(symbol);
                    _model.Symbols[e] = symbol;
                    ResolveEnumValues(symbol, e);
                    break;
                }
            }
        }
    }

    private static string TypeKey(string? ns, string name) => (ns ?? "") + "\u0000" + name;

    private string CurrentNamespaceForLookup =>
        _contextStack.Count > 0 && !string.IsNullOrEmpty(_contextStack.Peek().Namespace)
            ? _contextStack.Peek().Namespace
            : _currentNamespace;

    private string ExpandNamespaceAlias(string name)
    {
        var dot = name.IndexOf('.');
        var first = dot < 0 ? name : name[..dot];
        if (_namespaceAliases.TryGetValue(first, out var target))
            return dot < 0 ? target : target + name[dot..];
        return name;
    }

    private static bool IsAccessibleSilently(Symbol symbol, SourceSpan use) =>
        symbol.Visibility != Visibility.Private ||
        string.Equals(symbol.Span.FilePath, use.FilePath, StringComparison.Ordinal);

    private string QualifiedVeyraName(TypeSymbol symbol) =>
        string.IsNullOrEmpty(symbol.Namespace) ? symbol.Name : $"{symbol.Namespace}.{symbol.Name}";

    private bool SelectVeyraTypeCandidate(List<TypeSymbol> candidates, string name, SourceSpan span, out TypeSymbol? symbol, bool reportErrors)
    {
        symbol = null;
        var accessible = candidates.Where(c => IsAccessibleSilently(c, span)).Distinct().ToList();
        if (accessible.Count == 0)
        {
            if (reportErrors) CheckAccessible(candidates[0], span);
            return true;
        }
        if (accessible.Count > 1)
        {
            if (reportErrors)
            {
                var names = string.Join(" and ", accessible.Select(c => $"'{QualifiedVeyraName(c)}'"));
                Error("VEY3120", $"Type '{name}' is ambiguous between {names}. Use a qualified name or an alias.", span);
            }
            return true;
        }
        if (reportErrors && !CheckAccessible(accessible[0], span)) return true;
        symbol = accessible[0];
        return true;
    }

    /// <summary>
    /// Resolves a Veyra type name, including names exposed by <c>using</c> and legacy imported namespaces.
    /// Returns false when no candidate exists; returns true with a null symbol when an error was reported.
    /// </summary>
    private bool TryResolveVeyraTypeSymbol(string name, SourceSpan span, out TypeSymbol? symbol, bool reportErrors = true)
    {
        symbol = null;
        var expanded = ExpandNamespaceAlias(name);
        var currentNamespace = CurrentNamespaceForLookup;
        if (expanded.Contains('.'))
        {
            var lastDot = expanded.LastIndexOf('.');
            if (lastDot <= 0 || lastDot == expanded.Length - 1) return false;
            var ns = expanded[..lastDot];
            var simple = expanded[(lastDot + 1)..];
            var candidates = new List<TypeSymbol>();
            void AddNamespace(string candidateNamespace)
            {
                if (_typesByNamespace.TryGetValue(TypeKey(candidateNamespace, simple), out var candidate) && !candidates.Contains(candidate))
                    candidates.Add(candidate);
            }
            if (_typesByNamespace.ContainsKey(TypeKey(ns, simple))) AddNamespace(ns);
            if (candidates.Count == 0)
            {
                var prefixes = new List<string>();
                if (currentNamespace.Length > 0) prefixes.Add(currentNamespace);
                prefixes.AddRange(_usingVeyraNamespaces);
                prefixes.AddRange(_importedNamespaces);
                foreach (var prefix in prefixes.Distinct(StringComparer.Ordinal))
                    AddNamespace(prefix + "." + ns);
            }
            if (candidates.Count == 0) return false;
            return SelectVeyraTypeCandidate(candidates, name, span, out symbol, reportErrors);
        }

        if (_typesByNamespace.TryGetValue(TypeKey(currentNamespace, expanded), out var local))
            return SelectVeyraTypeCandidate(new List<TypeSymbol> { local }, name, span, out symbol, reportErrors);
        if (_typesByNamespace.TryGetValue(TypeKey("", expanded), out var global))
            return SelectVeyraTypeCandidate(new List<TypeSymbol> { global }, name, span, out symbol, reportErrors);

        var scoped = new List<TypeSymbol>();
        foreach (var ns in _usingVeyraNamespaces.Concat(_importedNamespaces))
        {
            if (_typesByNamespace.TryGetValue(TypeKey(ns, expanded), out var candidate) && !scoped.Contains(candidate))
                scoped.Add(candidate);
        }
        if (scoped.Count == 0) return false;
        return SelectVeyraTypeCandidate(scoped, name, span, out symbol, reportErrors);
    }

    /// <summary>Finds a type by its namespace-qualified name such as <c>MyGame.Math.Player</c>.</summary>
    private TypeSymbol? ResolveQualifiedTypeSymbol(string qualifiedName)
    {
        if (TryResolveVeyraTypeSymbol(qualifiedName, SourceSpan.Synthetic(), out var symbol, reportErrors: false)) return symbol;
        return null;
    }

    /// <summary>Resolves a .NET type through the imported/used namespace list and reports ambiguous simple names.</summary>
    private bool TryResolveExternalType(string name, SourceSpan span, out ExternalTypeInfo? info, bool reportErrors = true)
    {
        info = null;
        var expanded = ExpandNamespaceAlias(name);
        var candidates = _metadata.FindTypes(expanded, _namespaces);
        if (candidates.Count == 0) return false;
        if (candidates.Count > 1)
        {
            if (reportErrors)
            {
                var names = string.Join(" and ", candidates.Select(c => $"'{c.DisplayName}'"));
                Error("VEY3120", $"Type '{name}' is ambiguous between {names}. Use a qualified name or an alias.", span);
            }
            return true;
        }
        info = candidates[0];
        return true;
    }

    private bool TryResolveStdModulePath(string dottedName, SourceSpan span, out string module)
    {
        module = "";
        if (dottedName.StartsWith("std.", StringComparison.Ordinal))
        {
            var rest = dottedName["std.".Length..];
            if (rest.Contains('.')) return false;
            if (!StandardLibrary.TryGetModule(rest, out module))
            {
                Error("VEY3123", $"Unknown standard library module 'std.{rest}'. Supported modules: {string.Join(", ", StandardLibrary.ModuleNames.Select(m => "std." + m))}.", span);
                return true;
            }
            if (!_availableStdModules.Contains(module))
            {
                Error("VEY3123", $"Standard library module 'std.{module}' is not imported. Add 'import std.{module}' or 'using std.{module}'.", span);
                return true;
            }
            return true;
        }
        if (_stdAliases.TryGetValue(dottedName, out var aliasModule))
        {
            module = aliasModule;
            if (!_availableStdModules.Contains(module))
            {
                Error("VEY3123", $"Standard library module '{module}' is not imported. Add 'import std.{module}' or 'using std.{module}'.", span);
                return true;
            }
            return true;
        }
        if (!dottedName.Contains('.') && StandardLibrary.IsModule(dottedName) && _availableStdModules.Contains(dottedName))
        {
            module = dottedName;
            return true;
        }
        return false;
    }

    private bool TryResolveStdModuleType(string dottedName, SourceSpan span, out ExternalTypeInfo? info)
    {
        info = null;
        if (!TryResolveStdModulePath(dottedName, span, out var resolvedModule)) return false;
        if (resolvedModule.Length == 0) return true; // an error was reported
        info = _metadata.FindType(StandardLibrary.MetadataTypeName(resolvedModule), Array.Empty<string>());
        if (info is null)
        {
            Error("VEY3123", $"Standard library module '{resolvedModule}' is unavailable because the Veyra.Runtime metadata could not be loaded.", span);
            return true;
        }
        return true;
    }

    /// <summary>Functions visible by simple name from the current namespace: same namespace, used/imported namespaces, then global.</summary>
    private List<FunctionSymbol> LookupFunctions(string simpleName)
    {
        if (!_functionsByName.TryGetValue(simpleName, out var all) || all.Count == 0) return new List<FunctionSymbol>();
        var current = CurrentNamespaceForLookup;
        var result = new List<FunctionSymbol>();
        foreach (var fn in all)
        {
            var ns = fn.Namespace ?? "";
            if (ns.Length == 0 || ns == current || _importedNamespaces.Contains(ns) || _usingVeyraNamespaces.Contains(ns)) result.Add(fn);
        }
        // Prefer the innermost scope: current namespace first, then used/imported namespaces, then global functions.
        return result.OrderBy(f => (f.Namespace ?? "").Length == 0 ? 2 : (f.Namespace == current ? 0 : 1)).ToList();
    }

    private bool ValidateTypeName(string name, SourceSpan span, string ns)
    {
        if (name.Length == 0) return false;
        if (PrimitiveType.IsPrimitiveName(name) || name == "void")
        {
            Error("VEY3001", $"'{name}' is a built-in type name and cannot be declared as a type.", span);
            return false;
        }
        if (_typesByNamespace.ContainsKey(TypeKey(ns, name)))
        {
            Error("VEY3003", $"Type '{name}' is already declared.", span);
            return false;
        }
        if (_nativeStructs.ContainsKey(name) || _nativeEnums.ContainsKey(name) || _nativeClassNames.Contains(name))
        {
            Error("VEY3052", $"Type '{name}' conflicts with a native declaration of the same name.", span);
            return false;
        }
        return true;
    }

    private void ResolveEnumValues(EnumSymbol symbol, EnumDeclaration decl)
    {
        VeyraType underlying = PrimitiveType.Int;
        if (decl.UnderlyingType != null)
        {
            var resolved = ResolveType(decl.UnderlyingType);
            if (resolved.IsInteger) underlying = resolved;
            else Error("VEY3046", $"Enum underlying type must be an integer type, not '{resolved.DisplayName}'.", decl.UnderlyingType.Span);
        }
        symbol.UnderlyingType = underlying;
        long next = 0;
        foreach (var member in decl.Members)
        {
            if (symbol.Members.Any(m => m.Name == member.Name))
            {
                Error("VEY3003", $"Enum member '{member.Name}' is already declared in '{symbol.Name}'.", member.NameSpan);
                continue;
            }
            long value = next;
            if (member.Value != null)
            {
                if (TryEvaluateIntConstant(member.Value, out var explicitValue)) value = explicitValue;
                else Error("VEY3047", $"Enum member '{member.Name}' needs an integer constant value.", member.Value.Span);
            }
            if (!ValueFitsUnderlying(value, underlying))
                Error("VEY3048", $"Value {value} does not fit in underlying type '{underlying.DisplayName}' of enum '{symbol.Name}'.", member.Span);
            var memberSymbol = new EnumMemberSymbol(member.Name, member.NameSpan, symbol, value);
            symbol.Members.Add(memberSymbol);
            _model.Symbols[member] = memberSymbol;
            next = value + 1;
        }
    }

    private static bool ValueFitsUnderlying(long value, VeyraType underlying) => underlying.Kind switch
    {
        TypeKind.Byte => value is >= 0 and <= byte.MaxValue,
        TypeKind.SByte => value is >= sbyte.MinValue and <= sbyte.MaxValue,
        TypeKind.Short => value is >= short.MinValue and <= short.MaxValue,
        TypeKind.UShort => value is >= 0 and <= ushort.MaxValue,
        TypeKind.Int => value is >= int.MinValue and <= int.MaxValue,
        TypeKind.UInt => value is >= 0 and <= uint.MaxValue,
        TypeKind.Long => true,
        TypeKind.ULong => value >= 0,
        _ => true,
    };

    private void ResolveBaseTypes()
    {
        foreach (var cls in _model.Classes)
        {
            _currentNamespace = cls.Namespace ?? "";
            var baseNode = cls.Declaration.BaseType;
            if (baseNode is null) continue;
            var resolved = ResolveTypeReferenceName(baseNode);
            if (resolved is ClassType baseType)
            {
                cls.BaseClass = baseType.Symbol;
                if (HasInheritanceCycle(cls))
                {
                    Error("VEY3037", $"Circular inheritance detected: class '{cls.Name}' cannot extend '{cls.BaseClass.Name}'.", baseNode.Span);
                    cls.BaseClass = null;
                }
            }
            else if (resolved is ExternalType external)
            {
                var info = _metadata.FindTypeByCSharpName(external);
                if (info is null || !_metadata.IsExceptionType(info))
                {
                    Error("VEY3038", $"Class '{cls.Name}' can only extend a Veyra class or a .NET exception type, not '{external.DisplayName}'.", baseNode.Span);
                    continue;
                }
                if (_metadata.IsSealedOrStatic(info))
                {
                    Error("VEY3038", $"Class '{cls.Name}' cannot extend sealed .NET type '{external.DisplayName}'.", baseNode.Span);
                    continue;
                }
                cls.ExternalBase = external;
            }
            else if (resolved != ErrorType.Instance)
            {
                Error("VEY3039", $"Base type of class '{cls.Name}' must be a class, not '{resolved.DisplayName}'.", baseNode.Span);
            }
        }
        _currentNamespace = "";
    }

    private static bool HasInheritanceCycle(ClassSymbol cls)
    {
        var seen = new HashSet<ClassSymbol> { cls };
        for (var current = cls.BaseClass; current is not null; current = current.BaseClass)
        {
            if (!seen.Add(current)) return true;
        }
        return false;
    }

    private VeyraType ResolveTypeReferenceName(TypeNode node)
    {
        if (node is NamedTypeNode named && !named.Name.Contains('.')) return ResolveType(node);
        return ResolveType(node);
    }

    // -----------------------------------------------------------------------
    // Members and signatures
    // -----------------------------------------------------------------------

    private void BuildMembersAndSignatures()
    {
        foreach (var cls in _model.Classes)
        {
            _currentNamespace = cls.Namespace ?? "";
            BuildClassMembers(cls);
        }
        foreach (var st in _model.Structs)
        {
            _currentNamespace = st.Namespace ?? "";
            BuildStructMembers(st);
        }
        _currentNamespace = "";
        CollectFunctionDeclarations(_unit.Declarations);
        foreach (var fn in _model.Functions)
            _model.FunctionExpressionBodies[fn] = fn.Declaration?.ExpressionBody;
    }

    private void CollectFunctionDeclarations(IEnumerable<Declaration> declarations)
    {
        foreach (var decl in declarations)
        {
            if (decl is NamespaceDeclaration namespaceDecl)
            {
                CollectFunctionDeclarations(namespaceDecl.Declarations);
                continue;
            }
            if (decl is not FunctionDeclaration functionDecl) continue;
            var ns = _declarationNamespaces.TryGetValue(functionDecl, out var mapped) ? mapped : "";
            _currentNamespace = ns;
            var fn = CreateFunctionSymbol(functionDecl, isMethod: false, owner: null, out _);
            _currentNamespace = "";
            if (fn is null) continue;
            if (ns.Length > 0)
            {
                fn.Namespace = ns;
                fn.CSharpName = MangleFunctionName(ns, fn.Name);
            }
            AddFunctionSymbol(fn, functionDecl.NameSpan);
        }
    }

    private void AddFunctionSymbol(FunctionSymbol fn, SourceSpan span)
    {
        if (_typesByNamespace.ContainsKey(TypeKey(fn.Namespace, fn.Name)))
        {
            Error("VEY3003", $"'{fn.Name}' is already declared as a type and cannot be used as a function name.", span);
            return;
        }
        if (!_functionsByName.TryGetValue(fn.Name, out var list))
        {
            list = new List<FunctionSymbol>();
            _functionsByName[fn.Name] = list;
        }
        foreach (var existing in list)
        {
            if ((existing.Namespace ?? "") == (fn.Namespace ?? "") &&
                existing.Parameters.Count == fn.Parameters.Count &&
                existing.Parameters.Zip(fn.Parameters).All(p => p.First.Type.Equals(p.Second.Type)))
            {
                var where = string.IsNullOrEmpty(fn.Namespace) ? "" : $" in namespace '{fn.Namespace}'";
                Error("VEY3003", $"Function '{fn.Name}'{where} is already declared with the same parameter types.", span);
                return;
            }
        }
        list.Add(fn);
        if (!fn.IsMethod && !fn.IsNative) _model.Functions.Add(fn);
    }

    private void BuildClassMembers(ClassSymbol cls)
    {
        var decl = cls.Declaration;
        // Primary constructor parameters
        var paramNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in decl.PrimaryParameters)
        {
            if (!paramNames.Add(p.Name))
                Error("VEY3003", $"Constructor parameter '{p.Name}' is declared more than once.", p.NameSpan);
            VeyraType type;
            if (p.Type is null)
            {
                Error("VEY3035", $"Constructor parameter '{p.Name}' of class '{cls.Name}' needs a type annotation.", p.NameSpan);
                type = ErrorType.Instance;
            }
            else
            {
                type = ResolveType(p.Type);
            }
            if (type == PrimitiveType.Void) Error("VEY3035", $"Constructor parameter '{p.Name}' cannot have type 'void'.", p.NameSpan);
            cls.ConstructorParameters.Add(new ParameterSymbol(p.Name, p.NameSpan) { Type = type, Declaration = p, Index = cls.ConstructorParameters.Count });
        }

        // Explicit fields
        foreach (var f in decl.Fields)
        {
            if (cls.Fields.Any(x => x.Name == f.Name))
            {
                Error("VEY3003", $"Field '{f.Name}' is already declared in class '{cls.Name}'.", f.NameSpan);
                continue;
            }
            VeyraType? type = f.Type != null ? ResolveType(f.Type) : null;
            if (type == PrimitiveType.Void) Error("VEY3049", $"Field '{f.Name}' cannot have type 'void'.", f.NameSpan);
            var field = new FieldSymbol(f.Name, f.NameSpan)
            {
                Type = type ?? ErrorType.Instance,
                Initializer = f.Initializer,
                Owner = cls,
                Declaration = f,
                IsConst = f.IsConst,
                IsStatic = f.IsStatic,
                Visibility = f.Visibility,
            };
            cls.Fields.Add(field);
            _model.Symbols[f] = field;
            if (type is not null) _explicitFields.Add(field);
            if (type is null && f.Initializer is null)
                Error("VEY3050", $"Field '{f.Name}' needs a type annotation or an initializer.", f.NameSpan);
        }

        // Fields created from primary constructor parameters
        for (var i = 0; i < cls.ConstructorParameters.Count; i++)
        {
            var parameter = cls.ConstructorParameters[i];
            var existing = cls.Fields.FirstOrDefault(f => f.Name == parameter.Name);
            if (existing is not null)
            {
                var explicitlyTyped = existing.Declaration?.Type is not null || existing.IsConstructorParameter;
                if (existing.Declaration?.Type is not null && !existing.Type.Equals(parameter.Type))
                    Error("VEY3049", $"Field '{existing.Name}' has type '{existing.Type.DisplayName}', but constructor parameter '{parameter.Name}' has type '{parameter.Type.DisplayName}'.", parameter.Span);
                if (existing.Declaration is null || existing.Declaration.Type is not null)
                {
                    if (!explicitlyTyped) existing.Type = parameter.Type;
                }
                cls.ConstructorFields.Add(existing);
                continue;
            }
            var field = new FieldSymbol(parameter.Name, parameter.Span)
            {
                Type = parameter.Type,
                Owner = cls,
                IsConstructorParameter = true,
                ConstructorParameterIndex = i,
            };
            _explicitFields.Add(field);
            cls.Fields.Add(field);
            cls.ConstructorFields.Add(field);
        }

        BuildMethods(cls, decl.Methods);
    }

    private void BuildStructMembers(StructSymbol st)
    {
        var decl = st.Declaration;
        foreach (var f in decl.Fields)
        {
            if (st.Fields.Any(x => x.Name == f.Name))
            {
                Error("VEY3003", $"Field '{f.Name}' is already declared in struct '{st.Name}'.", f.NameSpan);
                continue;
            }
            VeyraType? type = f.Type != null ? ResolveType(f.Type) : null;
            if (type == PrimitiveType.Void) Error("VEY3049", $"Field '{f.Name}' cannot have type 'void'.", f.NameSpan);
            var field = new FieldSymbol(f.Name, f.NameSpan)
            {
                Type = type ?? ErrorType.Instance,
                Initializer = f.Initializer,
                Owner = st,
                Declaration = f,
                IsConst = f.IsConst,
                IsStatic = f.IsStatic,
                Visibility = f.Visibility,
            };
            st.Fields.Add(field);
            _model.Symbols[f] = field;
            if (type is not null) _explicitFields.Add(field);
            if (type is null && f.Initializer is null)
                Error("VEY3050", $"Field '{f.Name}' needs a type annotation or an initializer.", f.NameSpan);
        }
        BuildMethods(st, decl.Methods);
    }

    private void BuildMethods(TypeSymbol owner, List<FunctionDeclaration> methods)
    {
        foreach (var m in methods)
        {
            if (owner.Fields.Any(f => f.Name == m.Name))
            {
                Error("VEY3003", $"Member '{m.Name}' is already declared as a field in '{owner.Name}'.", m.NameSpan);
                continue;
            }
            if (m.IsOverride && owner is not ClassSymbol)
                Error("VEY3036", "'override' is only valid on class methods.", m.NameSpan);
            var fn = CreateFunctionSymbol(m, isMethod: true, owner: owner, out _);
            if (fn is null) continue;
            var duplicate = owner.Methods.Any(existing => existing.Name == fn.Name &&
                existing.Parameters.Count == fn.Parameters.Count &&
                existing.Parameters.Zip(fn.Parameters).All(p => p.First.Type.Equals(p.Second.Type)));
            if (duplicate)
            {
                Error("VEY3003", $"Method '{fn.Name}' is already declared with the same parameter types in '{owner.Name}'.", m.NameSpan);
                continue;
            }
            owner.Methods.Add(fn);
            _model.Symbols[m] = fn;
        }
    }

    private FunctionSymbol? CreateFunctionSymbol(FunctionDeclaration decl, bool isMethod, TypeSymbol? owner, out bool duplicate)
    {
        duplicate = false;
        var fn = new FunctionSymbol(decl.Name, decl.NameSpan)
        {
            Declaration = decl,
            IsMethod = isMethod,
            Owner = owner,
            IsOverride = decl.IsOverride,
            IsStatic = decl.IsStatic,
            Visibility = decl.Visibility,
            Namespace = isMethod ? owner?.Namespace : (_currentNamespace.Length > 0 ? _currentNamespace : null),
        };
        if (!isMethod && owner is null && _currentNamespace.Length == 0) fn.Namespace = null;
        if (isMethod && owner?.Namespace is { Length: > 0 } ownerNamespace) fn.CSharpName = MangleFunctionName(ownerNamespace, fn.Name);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var variadicSeen = false;
        for (var parameterIndex = 0; parameterIndex < decl.Parameters.Count; parameterIndex++)
        {
            var p = decl.Parameters[parameterIndex];
            if (!seen.Add(p.Name))
                Error("VEY3003", $"Parameter '{p.Name}' is declared more than once in '{decl.Name}'.", p.NameSpan);
            VeyraType type;
            if (p.Type is null)
            {
                Error("VEY3035", $"Parameter '{p.Name}' of '{decl.Name}' needs a type annotation.", p.NameSpan);
                type = ErrorType.Instance;
            }
            else
            {
                type = ResolveType(p.Type);
            }
            if (p.IsVariadic)
            {
                if (variadicSeen)
                    Error("VEY3130", $"Function '{decl.Name}' has more than one variadic parameter. Only one variadic parameter is allowed.", p.Span);
                if (parameterIndex != decl.Parameters.Count - 1)
                    Error("VEY3131", $"Variadic parameter '{p.Name}' must be the last parameter of '{decl.Name}'.", p.Span);
                variadicSeen = true;
                if (type != ErrorType.Instance)
                {
                    if (p.VariadicUsesParams)
                    {
                        if (type is ListType paramsList)
                            type = paramsList;
                        else
                        {
                            Error("VEY3132", $"'params' parameter '{p.Name}' must use an array type such as 'int[]'.", p.Type!.Span);
                            type = ErrorType.Instance;
                        }
                    }
                    else if (type == PrimitiveType.Void)
                    {
                        Error("VEY3035", $"Parameter '{p.Name}' of '{decl.Name}' cannot have type 'void'.", p.NameSpan);
                        type = ErrorType.Instance;
                    }
                    else
                    {
                        type = new ListType(type);
                    }
                }
            }
            if (type == PrimitiveType.Void)
                Error("VEY3035", $"Parameter '{p.Name}' of '{decl.Name}' cannot have type 'void'.", p.NameSpan);
            fn.Parameters.Add(new ParameterSymbol(p.Name, p.NameSpan) { Type = type, Declaration = p, Index = fn.Parameters.Count, IsVariadic = p.IsVariadic });
        }
        if (decl.ReturnType != null)
        {
            fn.ReturnType = ResolveType(decl.ReturnType);
            fn.IsReturnTypeExplicit = true;
        }
        else
        {
            fn.ReturnType = ErrorType.Instance;
            _pendingReturnTypes.Add(fn);
        }
        return fn;
    }

    // -----------------------------------------------------------------------
    // Globals
    // -----------------------------------------------------------------------

    private void PredeclareGlobals()
    {
        foreach (var statement in _unit.TopLevelStatements)
        {
            if (statement is not VariableDeclarationStatement decl) continue;
            if (decl.IsImplicit && _globalsByName.TryGetValue(decl.Name, out var existingGlobal))
            {
                _model.ImplicitAssignments[decl] = existingGlobal;
                continue;
            }
            if (_globalsByName.ContainsKey(decl.Name) || _types.ContainsKey(decl.Name) ||
                (_functionsByName.TryGetValue(decl.Name, out var sameNameFunctions) && sameNameFunctions.Any(f => string.IsNullOrEmpty(f.Namespace))))
            {
                Error("VEY3003", $"'{decl.Name}' is already declared.", decl.NameSpan);
                continue;
            }
            if (_types.ContainsKey(decl.Name))
            {
                Error("VEY3003", $"Global variable '{decl.Name}' conflicts with a type of the same name.", decl.NameSpan);
                continue;
            }
            var symbol = new VariableSymbol(decl.Name, decl.NameSpan)
            {
                IsGlobal = true,
                IsConst = decl.IsConst,
                Declaration = decl,
                Type = PrimitiveType.Void,
            };
            if (decl.Type != null)
            {
                var type = ResolveType(decl.Type);
                if (type == PrimitiveType.Void) Error("VEY3053", $"Variable '{decl.Name}' cannot have type 'void'.", decl.Type.Span);
                symbol.Type = type;
            }
            else
            {
                if (decl.Initializer is null)
                {
                    Error("VEY3054", $"Variable '{decl.Name}' needs a type annotation or an initializer.", decl.NameSpan);
                    symbol.Type = ErrorType.Instance;
                }
                else
                {
                    _pendingGlobals.Add(symbol);
                }
            }
            if (symbol.IsConst && decl.Initializer is null)
                Error("VEY3025", $"Constant '{decl.Name}' must be initialized.", decl.NameSpan);

            _globalsByName[decl.Name] = symbol;
            _currentScope.Variables[decl.Name] = symbol;
            _model.Globals.Add(symbol);
            _model.Declarations[decl] = symbol;
            _model.VariableDeclarationSpans[symbol] = decl.NameSpan;
        }
    }

    private void InferGlobalTypes()
    {
        foreach (var symbol in _model.Globals)
        {
            if (!_pendingGlobals.Contains(symbol)) continue;
            var decl = symbol.Declaration!;
            var initializer = decl.Initializer;
            if (initializer is null) continue;
            PushContext(new FunctionContext { InTopLevel = true });
            var type = CheckExpression(initializer, null);
            PopContext();
            if (type == PrimitiveType.Void)
            {
                Error("VEY3055", $"Initializer of '{symbol.Name}' does not produce a value.", initializer.Span);
                type = ErrorType.Instance;
            }
            symbol.Type = type;
            _pendingGlobals.Remove(symbol);
            _model.CheckedInitializers.Add(decl);
            _model.Types[initializer] = type;
        }
    }

    private void CheckAllFunctionBodies()
    {
        foreach (var fn in _model.Functions.ToList()) EnsureFunctionChecked(fn);
        foreach (var cls in _model.Classes) foreach (var fn in cls.Methods.ToList()) EnsureFunctionChecked(fn);
        foreach (var st in _model.Structs) foreach (var fn in st.Methods.ToList()) EnsureFunctionChecked(fn);
    }

    // -----------------------------------------------------------------------
    // Field initializers and base constructors
    // -----------------------------------------------------------------------

    private void CheckFieldInitializers()
    {
        foreach (var cls in _model.Classes) CheckTypeFieldInitializers(cls, cls.Fields, isStruct: false);
        foreach (var st in _model.Structs) CheckTypeFieldInitializers(st, st.Fields, isStruct: true);
    }

    private void CheckTypeFieldInitializers(TypeSymbol owner, List<FieldSymbol> fields, bool isStruct)
    {
        var context = new FunctionContext { OwnerType = owner, OwnerClass = owner as ClassSymbol, IsFieldInitializer = true, Namespace = owner.Namespace ?? "" };
        PushScope();
        // Primary constructor parameters are in scope for field initializers (emitted inside the constructor).
        if (owner is ClassSymbol cls)
        {
            foreach (var p in cls.ConstructorParameters)
                _currentScope.Variables[p.Name] = p;
        }
        PushContext(context);
        foreach (var field in fields)
        {
            if (field.IsConstructorParameter && field.Declaration is null) continue;
            if (field.Initializer is null) continue;
            context.IsStatic = field.IsStatic;
            if (_explicitFields.Contains(field))
            {
                CheckAssignable(field.Initializer, field.Type, out _);
            }
            else
            {
                var t = CheckExpression(field.Initializer, null);
                if (t == PrimitiveType.Void)
                {
                    Error("VEY3055", $"Initializer of field '{field.Name}' does not produce a value.", field.Initializer.Span);
                    t = ErrorType.Instance;
                }
                field.Type = t;
            }
        }
        PopContext();
        PopScope();
    }

    private void CheckBaseInitializers()
    {
        foreach (var cls in _model.Classes)
        {
            cls.BaseArguments.Clear();
            cls.BaseArguments.AddRange(cls.Declaration.BaseArguments);
            cls.HasBaseArguments = cls.BaseArguments.Count > 0;
            var baseArgs = cls.BaseArguments;
            if (cls.BaseClass is null && cls.ExternalBase is null) continue;
            if (baseArgs.Count == 0)
            {
                if (cls.BaseClass is not null && cls.BaseClass.ConstructorParameters.Count > 0)
                {
                    Error("VEY3043", $"Class '{cls.Name}' must pass arguments to the constructor of base class '{cls.BaseClass.Name}', for example: class {cls.Name}(...) extends {cls.BaseClass.Name}(...).", cls.Declaration.BaseType?.Span ?? cls.NameSpan);
                }
                else if (cls.ExternalBase is not null)
                {
                    var externalInfo = _metadata.FindTypeByCSharpName(cls.ExternalBase);
                    if (externalInfo is null)
                    {
                        Error("VEY3108", $"Base type '{cls.ExternalBase.DisplayName}' could not be resolved from .NET metadata.", cls.Declaration.BaseType?.Span ?? cls.NameSpan);
                    }
                    else if (!_metadata.FindConstructors(externalInfo).Any(c => c.Parameters.All(p => p.HasDefault)))
                    {
                        Error("VEY3044", $"Base class '{externalInfo.DisplayName}' has no parameterless constructor. Pass arguments in the class header, for example: class {cls.Name}(msg: string) extends {externalInfo.DisplayName}(msg).", cls.Declaration.BaseType?.Span ?? cls.NameSpan);
                    }
                    _model.BaseInitializers[cls] = new ResolvedBaseInitializer();
                }
                else
                {
                    _model.BaseInitializers[cls] = new ResolvedBaseInitializer();
                }
                continue;
            }
            if (cls.ExternalBase is not null)
            {
                var externalInfo = _metadata.FindTypeByCSharpName(cls.ExternalBase);
                if (externalInfo is null)
                {
                    Error("VEY3108", $"Base type '{cls.ExternalBase.DisplayName}' could not be resolved from .NET metadata.", cls.Declaration.BaseType!.Span);
                    continue;
                }
                var externalConstructors = _metadata.FindConstructors(externalInfo);
                var candidates = new List<CallCandidate>();
                foreach (var constructor in externalConstructors)
                {
                    var candidate = new CallCandidate { Name = externalInfo.DisplayName, Order = candidates.Count };
                    foreach (var parameter in constructor.Parameters)
                    {
                        candidate.ParamTypes.Add(parameter.VeyraType);
                        candidate.HasDefault.Add(parameter.HasDefault);
                    }
                    candidates.Add(candidate);
                }
                PushScope();
                foreach (var p in cls.ConstructorParameters) _currentScope.Variables[p.Name] = p;
                PushContext(new FunctionContext { OwnerType = cls, OwnerClass = cls, IsFieldInitializer = true });
                if (candidates.Count == 0)
                {
                    CheckArgsLoosely(baseArgs);
                    Error("VEY3044", $"Base class '{externalInfo.DisplayName}' has no public constructor that Veyra can call.", cls.Declaration.BaseType!.Span);
                }
                else
                {
                    SelectCandidate(candidates, baseArgs, externalInfo.DisplayName, cls.Declaration.BaseType!.Span);
                }
                PopContext();
                PopScope();
                _model.BaseInitializers[cls] = new ResolvedBaseInitializer();
                continue;
            }
            if (cls.BaseClass is null) continue;

            var info = new ResolvedBaseInitializer();
            PushScope();
            foreach (var p in cls.ConstructorParameters) _currentScope.Variables[p.Name] = p;
            PushContext(new FunctionContext { OwnerType = cls, OwnerClass = cls, IsFieldInitializer = true });
            var baseParams = cls.BaseClass.ConstructorParameters;
            if (baseArgs.Count != baseParams.Count)
            {
                Error("VEY3045", $"Base constructor of '{cls.BaseClass.Name}' expects {baseParams.Count} argument(s), but {baseArgs.Count} were given.", cls.Declaration.BaseType!.Span);
            }
            else
            {
                for (var i = 0; i < baseArgs.Count; i++)
                    CheckAssignable(baseArgs[i], baseParams[i].Type, out _);
            }
            PopContext();
            PopScope();
            _model.BaseInitializers[cls] = info;
        }
    }

    // -----------------------------------------------------------------------
    // Function body checking
    // -----------------------------------------------------------------------

    private void EnsureFunctionChecked(FunctionSymbol fn)
    {
        if (fn.Declaration is null || fn.BuiltinKind != BuiltinFunctionKind.None || fn.IsNative)
        {
            _functionStates[fn] = CheckState.Done;
            return;
        }
        if (_functionStates.ContainsKey(fn)) return;
        _functionStates[fn] = CheckState.Checking;
        CheckFunctionBody(fn);
        _functionStates[fn] = CheckState.Done;
    }

    private VeyraType ResolveFunctionReturnType(FunctionSymbol fn)
    {
        if (!_pendingReturnTypes.Contains(fn)) return fn.ReturnType;
        EnsureFunctionChecked(fn);
        if (_pendingReturnTypes.Contains(fn))
        {
            _pendingReturnTypes.Remove(fn);
            fn.ReturnType = ErrorType.Instance;
            Error("VEY3021", $"Cannot infer the return type of recursive function '{fn.Name}'. Add an explicit return type.", fn.Span);
        }
        return fn.ReturnType;
    }

    private void CheckFunctionBody(FunctionSymbol fn)
    {
        var decl = fn.Declaration!;
        var owner = fn.Owner;
        var ownerClass = owner as ClassSymbol;
        var context = new FunctionContext
        {
            Function = fn,
            OwnerType = owner,
            OwnerClass = ownerClass,
            IsStatic = fn.IsStatic,
            Namespace = fn.Namespace ?? fn.Owner?.Namespace ?? "",
        };

        if (fn.IsOverride && ownerClass is not null)
        {
            var baseMethod = FindBaseMethod(ownerClass, fn);
            if (baseMethod is null)
            {
                Error("VEY3026", $"Method '{fn.Name}' does not override any base method with the same parameter types.", decl.NameSpan);
            }
            else
            {
                var baseReturn = ResolveFunctionReturnType(baseMethod);
                if (fn.IsReturnTypeExplicit)
                {
                    if (baseReturn != ErrorType.Instance && fn.ReturnType != ErrorType.Instance && !baseReturn.Equals(fn.ReturnType))
                        Error("VEY3027", $"Override method '{fn.Name}' must return '{baseReturn.DisplayName}' to match the base method, but returns '{fn.ReturnType.DisplayName}'.", decl.ReturnType?.Span ?? decl.NameSpan);
                }
                else
                {
                    fn.ReturnType = baseReturn;
                    _pendingReturnTypes.Remove(fn);
                }
                context.ExpectedReturnType = baseReturn;
            }
        }
        else if (ownerClass is not null)
        {
            var hidden = FindBaseMethod(ownerClass, fn);
            if (hidden is not null)
                Error("VEY3028", $"Method '{fn.Name}' hides inherited method '{ownerClass.BaseClass?.Name}.{fn.Name}'. Add 'override' to override it.", decl.NameSpan);
        }

        if (fn.IsReturnTypeExplicit) context.ExpectedReturnType = fn.ReturnType;
        if (fn.IsOverride && context.ExpectedReturnType is null) context.ExpectedReturnType = fn.ReturnType;

        PushScope(isFunctionBoundary: true);
        context.FunctionScope = _currentScope;
        foreach (var parameter in fn.Parameters)
        {
            var variable = new VariableSymbol(parameter.Name, parameter.Span)
            {
                Type = parameter.Type,
                IsParameter = true,
            };
            _currentScope.Variables.TryAdd(parameter.Name, variable);
        }
        PushContext(context);

        if (decl.ExpressionBody is not null)
        {
            _model.FunctionExpressionBodies[fn] = decl.ExpressionBody;
            if (context.ExpectedReturnType is not null)
            {
                CheckAssignable(decl.ExpressionBody, context.ExpectedReturnType, out _);
            }
            else
            {
                var type = CheckExpression(decl.ExpressionBody, null);
                if (type == PrimitiveType.Void)
                {
                    fn.ReturnType = PrimitiveType.Void;
                }
                else
                {
                    fn.ReturnType = type;
                }
                _pendingReturnTypes.Remove(fn);
            }
        }
        else if (decl.BlockBody is not null)
        {
            _model.FunctionBlockBodies[fn] = decl.BlockBody;
            CheckStatement(decl.BlockBody);

            if (context.ExpectedReturnType is not null)
            {
                if (context.ExpectedReturnType != PrimitiveType.Void && context.ExpectedReturnType != ErrorType.Instance && !AllPathsReturn(decl.BlockBody))
                    Error("VEY3020", $"Not all code paths in function '{fn.Name}' return a value of type '{context.ExpectedReturnType.DisplayName}'.", decl.NameSpan);
            }
            else if (_pendingReturnTypes.Contains(fn))
            {
                if (context.HasVoidReturn && context.ReturnTypes.Count > 0)
                {
                    Error("VEY3029", $"Function '{fn.Name}' mixes 'return;' with 'return value;'.", decl.NameSpan);
                    fn.ReturnType = ErrorType.Instance;
                }
                else if (context.ReturnTypes.Count == 0)
                {
                    fn.ReturnType = PrimitiveType.Void;
                }
                else
                {
                    var unified = UnifyTypes(context.ReturnTypes.Select(r => r.Type).ToList(), out var failureSpan);
                    if (unified is null)
                    {
                        Error("VEY3030", $"Function '{fn.Name}' returns incompatible types: {string.Join(", ", context.ReturnTypes.Select(r => $"'{r.Type.DisplayName}'").Distinct())}.", failureSpan ?? decl.NameSpan);
                        fn.ReturnType = ErrorType.Instance;
                    }
                    else
                    {
                        fn.ReturnType = unified;
                        if (!unified.Equals(ErrorType.Instance) && unified != PrimitiveType.Void && !AllPathsReturn(decl.BlockBody))
                            Error("VEY3020", $"Not all code paths in function '{fn.Name}' return a value of type '{unified.DisplayName}'.", decl.NameSpan);
                    }
                }
                _pendingReturnTypes.Remove(fn);
            }
        }

        if (context.HoistedLocals.Count > 0)
            _model.HoistedLocals[fn] = context.HoistedLocals.ToList();

        PopContext();
        PopScope();
    }

    private static FunctionSymbol? FindBaseMethod(ClassSymbol cls, FunctionSymbol method)
    {
        for (var current = cls.BaseClass; current is not null; current = current.BaseClass)
        {
            foreach (var candidate in current.Methods)
            {
                if (candidate.Name != method.Name) continue;
                if (candidate.Parameters.Count != method.Parameters.Count) continue;
                if (candidate.Parameters.Zip(method.Parameters).All(p => p.First.Type.Equals(p.Second.Type)))
                    return candidate;
            }
        }
        return null;
    }

    private List<FunctionSymbol> CollectClassMethods(ClassSymbol cls, string name)
    {
        var result = new List<FunctionSymbol>();
        for (var current = cls; current is not null; current = current.BaseClass)
        {
            foreach (var method in current.Methods)
            {
                if (method.Name != name) continue;
                var alreadyOverridden = result.Any(r => r.Parameters.Count == method.Parameters.Count &&
                    r.Parameters.Zip(method.Parameters).All(p => p.First.Type.Equals(p.Second.Type)));
                if (!alreadyOverridden) result.Add(method);
            }
        }
        return result;
    }

    // -----------------------------------------------------------------------
    // Scope helpers
    // -----------------------------------------------------------------------

    private FunctionContext CurrentContext => _contextStack.Peek();
    private bool HasContext => _contextStack.Count > 0;

    private void PushContext(FunctionContext context) => _contextStack.Push(context);
    private void PopContext() => _contextStack.Pop();

    private void PushScope(bool isFunctionBoundary = false)
    {
        _currentScope = new Scope(_currentScope, isFunctionBoundary: isFunctionBoundary);
    }

    private void PopScope()
    {
        if (_currentScope.Parent is not null) _currentScope = _currentScope.Parent;
    }

    private Scope NearestFunctionScope()
    {
        for (var scope = _currentScope; scope is not null; scope = scope.Parent)
        {
            if (scope.IsFunctionBoundary) return scope;
        }
        return _currentScope;
    }

    private Symbol? LookupValueSymbol(string name)
    {
        for (var scope = _currentScope; scope is not null && !scope.IsGlobal; scope = scope.Parent)
        {
            if (scope.Variables.TryGetValue(name, out var symbol)) return symbol;
        }
        if (HasContext)
        {
            var owner = CurrentContext.OwnerType;
            var isStaticContext = CurrentContext.IsStatic;
            if (owner is ClassSymbol cls)
            {
                var field = cls.FindField(name);
                if (field is not null && (!isStaticContext || field.IsStatic)) return field;
            }
            else if (owner is StructSymbol st)
            {
                var field = st.FindField(name);
                if (field is not null && (!isStaticContext || field.IsStatic)) return field;
            }
        }
        for (var scope = _currentScope; scope is not null; scope = scope.Parent)
        {
            if (scope.IsGlobal)
                return scope.Variables.TryGetValue(name, out var global) ? global : null;
        }
        return null;
    }

    private static VeyraType TypeOfSymbol(Symbol symbol) => symbol switch
    {
        VariableSymbol v => v.Type,
        ParameterSymbol p => p.Type,
        FieldSymbol f => f.Type,
        _ => ErrorType.Instance,
    };

    private VariableSymbol? DeclareLocal(string name, VeyraType type, bool isConst, VariableScopeKind scopeKind, SourceSpan span, VariableDeclarationStatement? declaration = null, bool isParameter = false, Parameter? parameterDeclaration = null)
    {
        var target = scopeKind == VariableScopeKind.Function ? NearestFunctionScope() : _currentScope;
        for (var scope = _currentScope; scope is not null && !scope.IsGlobal; scope = scope.Parent)
        {
            if (scope.Variables.ContainsKey(name))
            {
                Error("VEY3003", $"Variable '{name}' is already declared in this function.", span);
                return null;
            }
        }
        var symbol = new VariableSymbol(name, span)
        {
            Type = type,
            IsConst = isConst,
            IsParameter = isParameter,
            IsGlobal = false,
            ScopeKind = scopeKind,
            Declaration = declaration,
            ParameterDeclaration = parameterDeclaration,
        };
        target.Variables[name] = symbol;
        if (scopeKind == VariableScopeKind.Function && HasContext && target.IsFunctionBoundary)
            CurrentContext.HoistedLocals.Add(symbol);
        _model.VariableDeclarationSpans[symbol] = span;
        return symbol;
    }

    // -----------------------------------------------------------------------
    // Type resolution
    // -----------------------------------------------------------------------

    private VeyraType ResolveType(TypeNode node)
    {
        switch (node)
        {
            case NamedTypeNode named:
            {
                if (PrimitiveType.FromName(named.Name) is { } primitive) return primitive;
                if (TryResolveVeyraTypeSymbol(named.Name, named.Span, out var typeSymbol))
                {
                    if (typeSymbol is null) return ErrorType.Instance;
                    return typeSymbol.Type;
                }
                if (!named.Name.Contains('.'))
                {
                    if (_nativeStructs.ContainsKey(named.Name) || _nativeEnums.ContainsKey(named.Name))
                        return new ExternalType(named.Name, named.Name, isValueType: true);
                    if (_builtinExceptions.TryGetValue(named.Name, out var alias))
                        return new ExternalType(alias.Clr, alias.Display, isValueType: false);
                }
                if (TryResolveExternalType(named.Name, named.Span, out var external))
                {
                    if (external is null) return ErrorType.Instance;
                    return external.ToVeyraType();
                }
                Error("VEY3002", $"Unknown type '{named.Name}'.", named.Span);
                return ErrorType.Instance;
            }
            case ListTypeNode list:
            {
                var element = ResolveType(list.ElementType);
                if (element == PrimitiveType.Void) { Error("VEY3053", "List element type cannot be 'void'.", list.ElementType.Span); return ErrorType.Instance; }
                return element == ErrorType.Instance ? ErrorType.Instance : new ListType(element);
            }
            case FixedArrayTypeNode array:
            {
                var element = ResolveType(array.ElementType);
                if (element == PrimitiveType.Void) { Error("VEY3053", "Array element type cannot be 'void'.", array.ElementType.Span); return ErrorType.Instance; }
                if (!TryEvaluateIntConstant(array.Size, out var size) || size <= 0 || size > int.MaxValue)
                {
                    Error("VEY3056", "Fixed array size must be a positive integer constant.", array.Size.Span);
                    return ErrorType.Instance;
                }
                return element == ErrorType.Instance ? ErrorType.Instance : new FixedArrayType(element, (int)size);
            }
            case SetTypeNode set:
            {
                var element = ResolveType(set.ElementType);
                if (element == PrimitiveType.Void) { Error("VEY3053", "Set element type cannot be 'void'.", set.ElementType.Span); return ErrorType.Instance; }
                return element == ErrorType.Instance ? ErrorType.Instance : new SetType(element);
            }
            case DictTypeNode dict:
            {
                var value = ResolveType(dict.ValueType);
                if (value == PrimitiveType.Void) { Error("VEY3053", "Dictionary value type cannot be 'void'.", dict.ValueType.Span); return ErrorType.Instance; }
                return value == ErrorType.Instance ? ErrorType.Instance : new DictType(value);
            }
            case FunctionTypeNode function:
            {
                var parameters = new List<VeyraType>();
                foreach (var p in function.ParameterTypes)
                {
                    var t = ResolveType(p);
                    if (t == PrimitiveType.Void) { Error("VEY3053", "Function parameter type cannot be 'void'.", p.Span); t = ErrorType.Instance; }
                    parameters.Add(t);
                }
                if (parameters.Count > 16)
                {
                    Error("VEY3057", "Function types support at most 16 parameters.", function.Span);
                    return ErrorType.Instance;
                }
                var returnType = ResolveType(function.ReturnType);
                return new FunctionType(parameters, returnType);
            }
            default:
                Error("VEY3002", "Unsupported type syntax.", node.Span);
                return ErrorType.Instance;
        }
    }

    private bool TryEvaluateIntConstant(Expression expression, out long value)
    {
        value = 0;
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Int } literal:
                value = literal.Value is long l ? l : 0;
                return true;
            case LiteralExpression { Kind: LiteralKind.Char } literal:
                value = literal.Value is char c ? c : 0;
                return true;
            case UnaryExpression { Operator: UnaryOperator.Negate } unary when TryEvaluateIntConstant(unary.Operand, out var inner):
                value = -inner;
                return true;
            case UnaryExpression { Operator: UnaryOperator.Plus } unary when TryEvaluateIntConstant(unary.Operand, out var inner):
                value = inner;
                return true;
            case UnaryExpression { Operator: UnaryOperator.BitwiseNot } unary when TryEvaluateIntConstant(unary.Operand, out var inner):
                value = ~inner;
                return true;
            case BinaryExpression binary when TryEvaluateIntConstant(binary.Left, out var left) && TryEvaluateIntConstant(binary.Right, out var right):
                switch (binary.Operator)
                {
                    case BinaryOperator.Add: value = left + right; return true;
                    case BinaryOperator.Subtract: value = left - right; return true;
                    case BinaryOperator.Multiply: value = left * right; return true;
                    case BinaryOperator.Divide when right != 0: value = left / right; return true;
                    case BinaryOperator.Modulo when right != 0: value = left % right; return true;
                    case BinaryOperator.ShiftLeft: value = left << (int)right; return true;
                    case BinaryOperator.ShiftRight: value = left >> (int)right; return true;
                    case BinaryOperator.BitAnd: value = left & right; return true;
                    case BinaryOperator.BitOr: value = left | right; return true;
                    case BinaryOperator.Xor: value = left ^ right; return true;
                }
                return false;
            default:
                return false;
        }
    }

    // -----------------------------------------------------------------------
    // Type predicates and conversions
    // -----------------------------------------------------------------------

    private static bool IsReferenceLike(VeyraType type) =>
        type.IsReferenceType || type.Kind is TypeKind.Function or TypeKind.Error;

    private static bool IsNullableTarget(VeyraType type) =>
        type.IsReferenceType || type.Kind is TypeKind.Function or TypeKind.Dynamic;

    private static bool AreSame(VeyraType a, VeyraType b) => a.Equals(b);

    private static bool IsNumericType(VeyraType type) => type.IsNumeric;

    private static bool TryPromoteNumeric(VeyraType left, VeyraType right, out VeyraType result)
    {
        result = PrimitiveType.Int;
        if (!left.IsNumeric || !right.IsNumeric) return false;
        if (left.Kind == TypeKind.Number || right.Kind == TypeKind.Number)
        {
            // number with a float/double adopts the binary floating result; with integral or
            // decimal values it stays number so the runtime can preserve the tag and precision.
            var other = left.Kind == TypeKind.Number ? right : left;
            result = other.Kind is TypeKind.Double or TypeKind.Float ? PrimitiveType.Double : PrimitiveType.Number;
            return true;
        }
        if (left.Kind == TypeKind.Decimal || right.Kind == TypeKind.Decimal)
        {
            var other = left.Kind == TypeKind.Decimal ? right : left;
            if (other.Kind is TypeKind.Double or TypeKind.Float or TypeKind.Number) return false;
            result = PrimitiveType.Decimal;
            return true;
        }
        if (left.Kind == TypeKind.Double || right.Kind == TypeKind.Double) { result = PrimitiveType.Double; return true; }
        if (left.Kind == TypeKind.Float || right.Kind == TypeKind.Float) { result = PrimitiveType.Float; return true; }
        var l = left.Kind;
        var r = right.Kind;
        if (l == TypeKind.ULong || r == TypeKind.ULong)
        {
            var other = l == TypeKind.ULong ? r : l;
            if (other is TypeKind.SByte or TypeKind.Short or TypeKind.Int or TypeKind.Long) return false;
            result = PrimitiveType.ULong;
            return true;
        }
        if (l == TypeKind.Long || r == TypeKind.Long) { result = PrimitiveType.Long; return true; }
        if (l == TypeKind.UInt || r == TypeKind.UInt)
        {
            var other = l == TypeKind.UInt ? r : l;
            if (other is TypeKind.SByte or TypeKind.Short or TypeKind.Int) { result = PrimitiveType.Long; return true; }
            result = PrimitiveType.UInt;
            return true;
        }
        result = PrimitiveType.Int;
        return true;
    }

    private static bool IsImplicitNumericWidening(VeyraType from, VeyraType to)
    {
        if (!from.IsNumeric || !to.IsNumeric) return false;
        if (from.Kind == to.Kind) return true;
        // Every numeric type can become number without losing its tag.
        if (to.Kind == TypeKind.Number) return true;
        // number widens to double when a binary floating context is required; other conversions need a cast.
        if (from.Kind == TypeKind.Number) return to.Kind == TypeKind.Double;
        // Decimal accepts all integral types; binary floating values require an explicit decimal(...) call.
        if (to.Kind == TypeKind.Decimal) return from.IsInteger;
        if (from.Kind == TypeKind.Decimal) return false;
        return from.Kind switch
        {
            TypeKind.SByte => to.Kind is TypeKind.Short or TypeKind.Int or TypeKind.Long or TypeKind.Float or TypeKind.Double,
            TypeKind.Byte => to.Kind is TypeKind.Short or TypeKind.UShort or TypeKind.Int or TypeKind.UInt or TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double,
            TypeKind.Short => to.Kind is TypeKind.Int or TypeKind.Long or TypeKind.Float or TypeKind.Double,
            TypeKind.UShort => to.Kind is TypeKind.Int or TypeKind.UInt or TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double,
            TypeKind.Int => to.Kind is TypeKind.Long or TypeKind.Float or TypeKind.Double,
            TypeKind.UInt => to.Kind is TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double,
            TypeKind.Long => to.Kind is TypeKind.Float or TypeKind.Double,
            TypeKind.ULong => to.Kind is TypeKind.Float or TypeKind.Double,
            TypeKind.Char => to.Kind is TypeKind.UShort or TypeKind.Int or TypeKind.UInt or TypeKind.Long or TypeKind.ULong or TypeKind.Float or TypeKind.Double,
            TypeKind.Float => to.Kind == TypeKind.Double,
            _ => false,
        };
    }

    private static bool LiteralFits(long value, VeyraType target) => target.Kind switch
    {
        TypeKind.SByte => value is >= sbyte.MinValue and <= sbyte.MaxValue,
        TypeKind.Byte => value is >= byte.MinValue and <= byte.MaxValue,
        TypeKind.Short => value is >= short.MinValue and <= short.MaxValue,
        TypeKind.UShort => value is >= 0 and <= ushort.MaxValue,
        TypeKind.Int => value is >= int.MinValue and <= int.MaxValue,
        TypeKind.UInt => value is >= 0 and <= uint.MaxValue,
        TypeKind.Long => true,
        TypeKind.ULong => value >= 0,
        TypeKind.Float => true,
        TypeKind.Double => true,
        TypeKind.Decimal => true,
        TypeKind.Number => true,
        _ => false,
    };

    private bool TryGetConstantNumber(Expression expression, out double value, out bool isInteger, out long integerValue)
    {
        value = 0;
        isInteger = false;
        integerValue = 0;
        switch (expression)
        {
            case LiteralExpression { Kind: LiteralKind.Int } lit when lit.Value is long l:
                isInteger = true;
                integerValue = l;
                value = l;
                return true;
            case LiteralExpression { Kind: LiteralKind.Float } lit when lit.Value is double d:
                value = d;
                return true;
            case UnaryExpression { Operator: UnaryOperator.Negate } unary when TryGetConstantNumber(unary.Operand, out var inner, out var innerInt, out var innerLong):
                if (innerInt) { isInteger = true; integerValue = -innerLong; value = -innerLong; }
                else value = -inner;
                return true;
            case UnaryExpression { Operator: UnaryOperator.Plus } unary when TryGetConstantNumber(unary.Operand, out var inner, out var innerInt, out var innerLong):
                value = inner; isInteger = innerInt; integerValue = innerLong;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Implicit conversion that does not depend on the source expression's constant value.</summary>
    private Conversion? TryImplicitConversion(VeyraType from, VeyraType to)
    {
        if (from is ErrorType || to is ErrorType) return Conversion.None;
        if (from.Equals(to)) return Conversion.None;
        if (from.Kind == TypeKind.Null)
            return IsNullableTarget(to) ? new Conversion(ConversionKind.NullToReference, to) : null;
        if (to.Kind == TypeKind.Dynamic) return new Conversion(ConversionKind.ToDynamic, to);
        if (from.Kind == TypeKind.Dynamic) return new Conversion(ConversionKind.FromDynamic, to);
        if (to == PrimitiveType.Bool && TryGetBooleanLikeConversion(from, out var toBool)) return toBool;
        if (from == PrimitiveType.Bool && to is ExternalType boolTarget)
        {
            var boolTargetInfo = _metadata.FindTypeByCSharpName(boolTarget);
            if (boolTargetInfo is not null && _metadata.HasImplicitConversionFromBool(boolTargetInfo))
                return new Conversion(ConversionKind.BoolToExternal, to);
        }
        if (from.IsNumeric && to.IsNumeric)
            return IsImplicitNumericWidening(from, to) ? new Conversion(ConversionKind.Numeric, to) : null;
        if (from is ClassType fromClass && to is ClassType toClass)
        {
            if (ReferenceEquals(fromClass.Symbol, toClass.Symbol)) return Conversion.None;
            return fromClass.Symbol.IsDerivedFrom(toClass.Symbol) ? new Conversion(ConversionKind.Reference, to) : null;
        }
        if (from is ExternalType fromExt && to is ExternalType toExt)
        {
            if (fromExt.CSharpName == toExt.CSharpName) return Conversion.None;
            var fromInfo = _metadata.FindTypeByCSharpName(fromExt);
            var toInfo = _metadata.FindTypeByCSharpName(toExt);
            if (fromInfo is not null && toInfo is not null && _metadata.IsRoslynAssignable(fromInfo.Symbol, toInfo.Symbol))
                return new Conversion(ConversionKind.Reference, to);
            return null;
        }
        if (from is ClassType fromCls && to is ExternalType targetExt)
        {
            for (var current = fromCls.Symbol; current is not null; current = current.BaseClass)
            {
                if (current.ExternalBase is null) continue;
                if (current.ExternalBase.CSharpName == targetExt.CSharpName) return new Conversion(ConversionKind.Reference, to);
                if (targetExt.CSharpName == "global::System.Exception" || targetExt.CSharpName == "global::System.Object")
                    return new Conversion(ConversionKind.Reference, to);
                var fromInfo = _metadata.FindTypeByCSharpName(current.ExternalBase);
                var toInfo = _metadata.FindTypeByCSharpName(targetExt);
                if (fromInfo is not null && toInfo is not null && _metadata.IsRoslynAssignable(fromInfo.Symbol, toInfo.Symbol))
                    return new Conversion(ConversionKind.Reference, to);
            }
            return null;
        }
        if (from is FunctionType fromFn && to is FunctionType toFn)
        {
            if (fromFn.ReturnType.Equals(toFn.ReturnType) && fromFn.ParameterTypes.Count == toFn.ParameterTypes.Count &&
                fromFn.ParameterTypes.Zip(toFn.ParameterTypes).All(p => p.First.Equals(p.Second)))
                return Conversion.None;
            return null;
        }
        if (from is ListType fromList && to is ListType toList)
            return fromList.ElementType.Equals(toList.ElementType) ? Conversion.None : null;
        if (from is SetType fromSet && to is SetType toSet)
            return fromSet.ElementType.Equals(toSet.ElementType) ? Conversion.None : null;
        if (from is DictType fromDict && to is DictType toDict)
            return fromDict.ValueType.Equals(toDict.ValueType) ? Conversion.None : null;
        if (from is FixedArrayType fromArray && to is FixedArrayType toArray)
        {
            if (!fromArray.ElementType.Equals(toArray.ElementType)) return null;
            if (fromArray.Size >= 0 && toArray.Size >= 0 && fromArray.Size != toArray.Size) return null;
            return Conversion.None;
        }
        return null;
    }

    /// <summary>
    /// Recognises external boolean-like types: values that have an implicit conversion to bool or define
    /// <c>operator true</c>. Arbitrary numbers, strings and objects are not considered boolean-like.
    /// </summary>
    private bool TryGetBooleanLikeConversion(VeyraType type, out Conversion conversion)
    {
        conversion = Conversion.None;
        if (type is not ExternalType external) return false;
        var info = _metadata.FindTypeByCSharpName(external);
        if (info is null) return false;
        if (_metadata.HasImplicitConversionToBool(info))
        {
            conversion = new Conversion(ConversionKind.ExternalToBool, PrimitiveType.Bool);
            return true;
        }
        if (_metadata.HasBooleanTrueOperator(info))
        {
            conversion = new Conversion(ConversionKind.BooleanTrueOperator, PrimitiveType.Bool);
            return true;
        }
        return false;
    }

    private Conversion? ClassifyExpressionConversion(Expression expression, VeyraType from, VeyraType to)
    {
        if (from is ErrorType || to is ErrorType) return Conversion.None;
        if (from.Equals(to) && expression is not LiteralExpression { Kind: LiteralKind.Null }) return Conversion.None;

        if (expression is LiteralExpression { Kind: LiteralKind.Null })
        {
            if (to.Kind == TypeKind.Null) return Conversion.None;
            return IsNullableTarget(to) ? new Conversion(ConversionKind.NullToReference, to) : null;
        }

        if (to.Kind == TypeKind.Decimal && TryGetDecimalLiteral(expression, out _))
            return new Conversion(ConversionKind.LiteralNumeric, to);

        if (expression is LiteralExpression { Kind: LiteralKind.Int or LiteralKind.Float or LiteralKind.Decimal } ||
            expression is UnaryExpression { Operator: UnaryOperator.Negate or UnaryOperator.Plus, Operand: LiteralExpression { Kind: LiteralKind.Int or LiteralKind.Float or LiteralKind.Decimal } })
        {
            if (TryGetConstantNumber(expression, out var number, out var isInteger, out var integerValue) && to.IsNumeric)
            {
                if (isInteger)
                {
                    if (LiteralFits(integerValue, to))
                        return new Conversion(ConversionKind.LiteralNumeric, to);
                }
                else if (to.Kind is TypeKind.Float or TypeKind.Double)
                {
                    return new Conversion(ConversionKind.LiteralNumeric, to);
                }
            }
            if (isInteger && to.Kind == TypeKind.Char && integerValue is >= 0 and <= char.MaxValue)
                return new Conversion(ConversionKind.LiteralNumeric, to);
        }

        if (from.Kind == TypeKind.Null)
            return IsNullableTarget(to) ? new Conversion(ConversionKind.NullToReference, to) : null;
        var implicitConversion = TryImplicitConversion(from, to);
        if (implicitConversion is { Kind: ConversionKind.Numeric } && from.Kind == TypeKind.Number && to.Kind == TypeKind.Double)
            return new Conversion(ConversionKind.NumberToDouble, to);
        return implicitConversion;
    }

    /// <summary>Reads a decimal literal from source text without passing through double.</summary>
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

    private VeyraType? UnifyTypes(IReadOnlyList<VeyraType> types, out SourceSpan? failureSpan)
    {
        failureSpan = null;
        VeyraType? result = null;
        foreach (var type in types)
        {
            if (type is ErrorType) return ErrorType.Instance;
            if (result is null) { result = type; continue; }
            if (result.Equals(type)) continue;
            if (result.Kind == TypeKind.Null && IsNullableTarget(type)) { result = type; continue; }
            if (type.Kind == TypeKind.Null && IsNullableTarget(result)) continue;
            if (result.IsNumeric && type.IsNumeric)
            {
                if (TryPromoteNumeric(result, type, out var promoted)) { result = promoted; continue; }
                failureSpan = SourceSpan.Synthetic();
                return null;
            }
            if (TryImplicitConversion(type, result) is not null) continue;
            if (TryImplicitConversion(result, type) is not null) { result = type; continue; }
            if (result is ClassType a && type is ClassType b)
            {
                var common = FindCommonBase(a.Symbol, b.Symbol);
                if (common is not null) { result = common.Type; continue; }
            }
            failureSpan = SourceSpan.Synthetic();
            return null;
        }
        return result ?? PrimitiveType.Void;
    }

    private static ClassSymbol? FindCommonBase(ClassSymbol a, ClassSymbol b)
    {
        var ancestors = new HashSet<ClassSymbol>();
        for (var current = a; current is not null; current = current.BaseClass) ancestors.Add(current);
        for (var current = b; current is not null; current = current.BaseClass)
        {
            if (ancestors.Contains(current)) return current;
        }
        return null;
    }

    /// <summary>Checks an expression and applies conversion to <paramref name="target"/>.</summary>
    private bool CheckAssignable(Expression expression, VeyraType target, out VeyraType expressionType)
    {
        if (target is ErrorType)
        {
            expressionType = CheckExpression(expression, null);
            return true;
        }
        if (expression is LambdaExpression)
        {
            expressionType = CheckExpression(expression, target);
            if (expressionType is FunctionType ft && target is FunctionType)
            {
                if (!ft.Equals(target))
                {
                    Error("VEY3004", $"Cannot use value of type '{expressionType.DisplayName}' where '{target.DisplayName}' is expected.", expression.Span);
                    return false;
                }
                return true;
            }
            if (expressionType is ErrorType) return true;
            if (target.Kind == TypeKind.Dynamic && expressionType is FunctionType)
            {
                _model.Conversions[expression] = new Conversion(ConversionKind.ToDynamic, target);
                return true;
            }
            Error("VEY3004", $"Cannot use value of type '{expressionType.DisplayName}' where '{target.DisplayName}' is expected.", expression.Span);
            return false;
        }
        if (expression is ListLiteralExpression or SetLiteralExpression or DictLiteralExpression)
        {
            expressionType = CheckExpression(expression, target);
            if (expressionType is ErrorType || target is ErrorType) return true;
            var conv = ClassifyExpressionConversion(expression, expressionType, target);
            if (conv is null)
            {
                Error("VEY3004", $"Cannot use value of type '{expressionType.DisplayName}' where '{target.DisplayName}' is expected.", expression.Span);
                return false;
            }
            if (!conv.Value.IsIdentity) _model.Conversions[expression] = conv.Value;
            return true;
        }

        expressionType = CheckExpression(expression, expression is CallExpression ? target : null);
        if (expressionType is ErrorType) return true;
        var conversion = ClassifyExpressionConversion(expression, expressionType, target);
        if (conversion is null)
        {
            Error("VEY3004", $"Cannot convert value of type '{expressionType.DisplayName}' to '{target.DisplayName}'.", expression.Span);
            return false;
        }
        if (!conversion.Value.IsIdentity)
            _model.Conversions[expression] = conversion.Value;
        return true;
    }

    private bool CheckCondition(Expression expression, string construct)
    {
        var type = CheckExpression(expression, null);
        if (type is ErrorType) return false;
        if (type == PrimitiveType.Bool) return true;
        if (type == PrimitiveType.Dynamic)
        {
            _model.Conversions[expression] = new Conversion(ConversionKind.ToBool, PrimitiveType.Bool);
            return true;
        }
        if (TryGetBooleanLikeConversion(type, out var booleanConversion))
        {
            _model.Conversions[expression] = booleanConversion;
            return true;
        }
        Error("VEY3004", $"Condition of '{construct}' must be of type 'bool', not '{type.DisplayName}'.", expression.Span);
        return false;
    }

    // -----------------------------------------------------------------------
    // Definite return analysis
    // -----------------------------------------------------------------------

    private static bool AllPathsReturn(Statement statement)
    {
        switch (statement)
        {
            case ReturnStatement or ThrowStatement:
                return true;
            case BlockStatement block:
                foreach (var s in block.Statements)
                {
                    if (AllPathsReturn(s)) return true;
                    if (s is BreakStatement or ContinueStatement) return false;
                }
                return false;
            case IfStatement ifStmt:
                return ifStmt.Else is not null && AllPathsReturn(ifStmt.Then) && AllPathsReturn(ifStmt.Else);
            case SwitchStatement sw:
                return sw.HasDefault && sw.Cases.All(c => c.Statements.Count > 0 && AllPathsReturnSequence(c.Statements));
            case TryStatement tryStmt:
                // A return in the try block still returns after the finally block runs.
                if (tryStmt.TryBlock.Statements.Count > 0 && AllPathsReturnSequence(tryStmt.TryBlock.Statements)) return true;
                if (tryStmt.FinallyBlock is not null && AllPathsReturnSequence(tryStmt.FinallyBlock.Statements)) return true;
                return false;
            default:
                return false;
        }
    }

    private static bool AllPathsReturnSequence(List<Statement> statements)
    {
        foreach (var s in statements)
        {
            if (AllPathsReturn(s)) return true;
        }
        return false;
    }
}
