using System.Text;
using Microsoft.CodeAnalysis;
using Veyra.Core;
using Veyra.Core.Symbols;
using Veyra.Core.Syntax;
using Veyra.Semantics;
using RoslynTypeKind = Microsoft.CodeAnalysis.TypeKind;
using VeyraType = Veyra.Core.Types.VeyraType;
using ExternalType = Veyra.Core.Types.ExternalType;
using ErrorType = Veyra.Core.Types.ErrorType;

namespace Veyra.LanguageServer;

public sealed partial class LanguageFeatures
{
    private sealed record AliasTarget(string Target, bool IsStd, string? Module);

    private static Dictionary<string, AliasTarget> BuildAliases(AnalysisSnapshot snapshot)
    {
        var result = new Dictionary<string, AliasTarget>(StringComparer.Ordinal);
        var model = snapshot.Model;
        if (model is null) return result;
        foreach (var directive in model.Usings)
        {
            if (string.IsNullOrEmpty(directive.Alias)) continue;
            if (directive.Kind is UsingKind.StdModule or UsingKind.StandardLibrary &&
                StandardLibrary.TryGetModule(directive.Target, out var module))
            {
                result[directive.Alias!] = new AliasTarget(directive.Target, true, module);
            }
            else if (directive.Kind is UsingKind.DotNetNamespace or UsingKind.VeyraNamespace)
            {
                result[directive.Alias!] = new AliasTarget(directive.Target, false, null);
            }
        }
        foreach (var import in model.Imports)
        {
            if (string.IsNullOrEmpty(import.Alias)) continue;
            if (import.Kind == ImportKind.StandardLibrary && StandardLibrary.TryGetModule(import.Target, out var module))
            {
                result[import.Alias!] = new AliasTarget(import.Target, true, module);
            }
            else if (import.Kind == ImportKind.DotNetNamespace)
            {
                result[import.Alias!] = new AliasTarget(import.Target, false, null);
            }
        }
        return result;
    }

    private static string ExpandReceiverAlias(AnalysisSnapshot snapshot, string receiver, out AliasTarget? alias)
    {
        alias = null;
        var aliases = BuildAliases(snapshot);
        var dot = receiver.IndexOf('.');
        var first = dot < 0 ? receiver : receiver[..dot];
        if (!aliases.TryGetValue(first, out var target)) return receiver;
        alias = target;
        if (target.IsStd)
            return dot < 0 ? receiver : "std." + target.Module + receiver[dot..];
        return dot < 0 ? target.Target : target.Target + receiver[dot..];
    }

    private static IReadOnlyList<string> ExternalSearchNamespaces(AnalysisSnapshot snapshot)
    {
        var namespaces = new List<string> { "System" };
        var model = snapshot.Model;
        if (model is not null)
        {
            foreach (var ns in model.DotNetNamespaces) namespaces.Add(ns);
            foreach (var ns in model.UsingDotNetNamespaces) namespaces.Add(ns);
        }
        return namespaces.Distinct(StringComparer.Ordinal).ToList();
    }

    private static ExternalTypeInfo? FindExternalType(AnalysisSnapshot snapshot, string name)
    {
        var resolver = snapshot.Model?.Metadata;
        if (resolver is null || string.IsNullOrWhiteSpace(name)) return null;
        var expanded = ExpandReceiverAlias(snapshot, name, out var alias);
        if (alias is { IsStd: true }) return null;
        var candidates = resolver.FindTypes(expanded, ExternalSearchNamespaces(snapshot));
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count > 1)
        {
            var exact = candidates.Where(c =>
                c.DisplayName == expanded || c.CSharpName == expanded || c.CSharpName == "global::" + expanded).ToList();
            if (exact.Count == 1) return exact[0];
        }
        return null;
    }

    private static bool HasLocalValueNamed(AnalysisSnapshot snapshot, string path, int offset, string name)
    {
        if (name.Contains('.')) return false;
        var occurrences = AstIndex.BuildOccurrences(snapshot);
        foreach (var occurrence in occurrences)
        {
            if (occurrence.Name != name) continue;
            if (!AnalysisSnapshot.PathsEqual(occurrence.Span.FilePath, path)) continue;
            if (occurrence.Span.End > offset) continue;
            if (occurrence.Symbol is VariableSymbol or ParameterSymbol or FieldSymbol or FunctionSymbol or EnumMemberSymbol)
                return true;
        }
        return false;
    }

    private List<CompletionItemDto>? UsingDirectiveCompletions(AnalysisSnapshot snapshot, string trimmedLine)
    {
        var space = trimmedLine.IndexOf(' ');
        if (space < 0) return null;
        var afterVerb = trimmedLine[(space + 1)..];
        if (afterVerb.Contains(" as ", StringComparison.Ordinal)) return null;
        var typed = afterVerb.Trim();
        var equals = typed.IndexOf('=');
        if (equals >= 0) typed = typed[(equals + 1)..].TrimStart();
        var partial = typed.EndsWith(".", StringComparison.Ordinal);
        var items = new List<CompletionItemDto>();
        var namespaces = new HashSet<string>(StringComparer.Ordinal);

        void AddNamespace(string fullName, string detail, string sort)
        {
            if (string.IsNullOrEmpty(fullName) || !namespaces.Add(fullName)) return;
            if (partial)
            {
                if (!fullName.StartsWith(typed, StringComparison.Ordinal) || fullName.Length <= typed.Length) return;
                var remainder = fullName[typed.Length..].TrimStart('.');
                if (remainder.Length == 0) return;
                var next = remainder.Split('.')[0];
                items.Add(new CompletionItemDto { Label = next, Kind = 9, Detail = fullName, SortText = sort + next });
            }
            else
            {
                items.Add(new CompletionItemDto { Label = fullName, Kind = 9, Detail = detail, SortText = sort + fullName });
            }
        }

        foreach (var ns in snapshot.DeclaredNamespaces) AddNamespace(ns, "namespace", "0_");
        if (snapshot.Model is { } model)
        {
            foreach (var ns in model.DotNetNamespaces) AddNamespace(ns, "imported .NET namespace", "1_");
            foreach (var ns in model.UsingDotNetNamespaces) AddNamespace(ns, "used .NET namespace", "1_");
            foreach (var ns in model.UsingNamespaces) AddNamespace(ns, "used Veyra namespace", "0_");
            foreach (var alias in BuildAliases(snapshot))
            {
                if (partial) continue;
                items.Add(new CompletionItemDto
                {
                    Label = alias.Key,
                    Kind = 9,
                    Detail = "alias for " + alias.Value.Target,
                    SortText = "1_" + alias.Key,
                });
            }
        }
        if (snapshot.Model?.Metadata is { } resolver)
        {
            foreach (var ns in resolver.GetAllNamespaces()) AddNamespace(ns, ".NET namespace", "1_");
        }
        foreach (var ns in KnownDotNetNamespaces) AddNamespace(ns, ".NET namespace", "1_");

        if (partial && typed == "std.")
        {
            foreach (var module in StandardLibrary.ModuleNames)
                items.Add(new CompletionItemDto { Label = module, Kind = 9, Detail = "standard library module", SortText = "2_" + module });
        }
        else if (!partial)
        {
            foreach (var module in StandardLibrary.ModuleNames)
            {
                var fullModule = "std." + module;
                items.Add(new CompletionItemDto { Label = fullModule, Kind = 9, Detail = "standard library module", SortText = "2_" + fullModule });
            }
        }

        if (!partial && typed.Length > 0)
            items = items.Where(i => i.Label.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        return items;
    }

    private static void AddDotNetCompletionItems(AnalysisSnapshot snapshot, List<CompletionItemDto> items)
    {
        var model = snapshot.Model;
        if (model is null) return;
        foreach (var alias in BuildAliases(snapshot))
        {
            items.Add(new CompletionItemDto
            {
                Label = alias.Key,
                Kind = 9,
                Detail = "alias for " + alias.Value.Target,
                SortText = "0_" + alias.Key,
            });
        }
        foreach (var ns in model.DotNetNamespaces)
            items.Add(new CompletionItemDto { Label = ns, Kind = 9, Detail = "imported .NET namespace", SortText = "2_" + ns });
        foreach (var ns in model.UsingDotNetNamespaces)
            items.Add(new CompletionItemDto { Label = ns, Kind = 9, Detail = "used .NET namespace", SortText = "2_" + ns });

        var resolver = model.Metadata;
        if (resolver is null) return;
        var typeNamespaces = new List<string> { "System" };
        typeNamespaces.AddRange(model.DotNetNamespaces);
        typeNamespaces.AddRange(model.UsingDotNetNamespaces);
        foreach (var ns in typeNamespaces.Distinct(StringComparer.Ordinal))
        {
            foreach (var type in resolver.FindTypesInNamespace(ns).OrderBy(t => t.Symbol.Name, StringComparer.Ordinal))
                AddExternalTypeItem(items, type);
        }

        var staticNamespaces = new List<string>();
        staticNamespaces.AddRange(model.UsingDotNetNamespaces);
        staticNamespaces.AddRange(model.DotNetNamespaces);
        foreach (var ns in staticNamespaces.Distinct(StringComparer.Ordinal))
        {
            foreach (var type in resolver.FindTypesInNamespace(ns))
            {
                foreach (var property in resolver.GetProperties(type, staticOnly: true))
                {
                    items.Add(new CompletionItemDto
                    {
                        Label = property.CSharpName,
                        Kind = 10,
                        Detail = $"static {property.Type.DisplayName} {property.CSharpName}",
                        Documentation = property.Documentation,
                        SortText = "1_" + property.CSharpName,
                    });
                }
                foreach (var field in resolver.GetFields(type, staticOnly: true))
                {
                    if (field.IsEnumMember) continue;
                    items.Add(new CompletionItemDto
                    {
                        Label = field.CSharpName,
                        Kind = 5,
                        Detail = $"static {field.Type.DisplayName} {field.CSharpName}",
                        Documentation = field.Documentation,
                        SortText = "1_" + field.CSharpName,
                    });
                }
                foreach (var group in resolver.GetMethods(type, staticOnly: true).GroupBy(m => m.CSharpName, StringComparer.Ordinal))
                {
                    var method = group.First();
                    items.Add(new CompletionItemDto
                    {
                        Label = method.CSharpName,
                        Kind = 2,
                        Detail = ExternalMethodSignature(method, staticPrefix: true),
                        Documentation = group.Select(m => m.Documentation).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)),
                        SortText = "1_" + method.CSharpName,
                    });
                }
            }
        }
    }

    private static void AddExternalTypeItem(List<CompletionItemDto> items, ExternalTypeInfo type)
    {
        var symbol = type.Symbol;
        var kind = type.IsEnum ? 13 : symbol.TypeKind switch
        {
            RoslynTypeKind.Struct => 22,
            RoslynTypeKind.Interface => 8,
            RoslynTypeKind.Delegate => 3,
            RoslynTypeKind.Enum => 13,
            _ => 7,
        };
        var keyword = type.IsEnum ? "enum" : symbol.TypeKind switch
        {
            RoslynTypeKind.Struct => "struct",
            RoslynTypeKind.Interface => "interface",
            RoslynTypeKind.Delegate => "delegate",
            _ => "class",
        };
        items.Add(new CompletionItemDto
        {
            Label = symbol.Name,
            Kind = kind,
            Detail = $"{keyword} {type.DisplayName} (.NET)",
            Documentation = type.Documentation,
            SortText = "2_" + symbol.Name,
        });
    }

    private static void AddExternalNamespaceTypes(List<CompletionItemDto> items, DotNetMetadataResolver resolver, string ns)
    {
        foreach (var type in resolver.FindTypesInNamespace(ns).OrderBy(t => t.Symbol.Name, StringComparer.Ordinal))
            AddExternalTypeItem(items, type);
    }

    private static string ExternalMethodSignature(ExternalMethodInfo method, bool staticPrefix)
    {
        var parameters = string.Join(", ", method.Parameters.Select(p =>
            $"{p.Name}: {p.VeyraType.DisplayName}{(p.HasDefault ? " = ..." : "")}"));
        return $"{(staticPrefix || method.IsStatic ? "static " : "")}fn {method.CSharpName}({parameters}) -> {method.ReturnType.DisplayName}";
    }

    private static void AddExternalMembers(List<CompletionItemDto> items, DotNetMetadataResolver resolver, ExternalTypeInfo info, bool staticOnly)
    {
        if (staticOnly && info.IsEnum)
        {
            foreach (var field in resolver.GetFields(info, staticOnly: true).Where(f => f.IsEnumMember))
            {
                items.Add(new CompletionItemDto
                {
                    Label = field.CSharpName,
                    Kind = 20,
                    Detail = $"{info.DisplayName}.{field.CSharpName}",
                    Documentation = field.Documentation,
                    SortText = "0_" + field.CSharpName,
                });
            }
            return;
        }
        foreach (var property in resolver.GetProperties(info, staticOnly))
        {
            items.Add(new CompletionItemDto
            {
                Label = property.CSharpName,
                Kind = 10,
                Detail = $"{(property.IsStatic ? "static " : "")}{property.Type.DisplayName} {property.CSharpName}",
                Documentation = property.Documentation,
                SortText = "1_" + property.CSharpName,
            });
        }
        foreach (var field in resolver.GetFields(info, staticOnly))
        {
            if (field.IsEnumMember) continue;
            items.Add(new CompletionItemDto
            {
                Label = field.CSharpName,
                Kind = 5,
                Detail = $"{(field.IsStatic ? "static " : "")}{field.Type.DisplayName} {field.CSharpName}",
                Documentation = field.Documentation,
                SortText = "1_" + field.CSharpName,
            });
        }
        foreach (var group in resolver.GetMethods(info, staticOnly).GroupBy(m => m.CSharpName, StringComparer.Ordinal))
        {
            var method = group.First();
            items.Add(new CompletionItemDto
            {
                Label = method.CSharpName,
                Kind = 2,
                Detail = ExternalMethodSignature(method, staticPrefix: staticOnly),
                Documentation = group.Select(m => m.Documentation).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d)),
                SortText = "1_" + method.CSharpName,
            });
        }
    }

    /// <summary>Handles std/alias/namespace and external .NET type member receivers.</summary>
    private bool TryExternalReceiverCompletions(AnalysisSnapshot snapshot, string path, int offset, string receiver, string prefix,
        List<CompletionItemDto> items, out List<CompletionItemDto> result)
    {
        result = new List<CompletionItemDto>();
        var model = snapshot.Model;
        var resolver = model?.Metadata;

        if (receiver == "std")
        {
            foreach (var module in StandardLibrary.ModuleNames)
                items.Add(new CompletionItemDto { Label = module, Kind = 9, Detail = "standard library module", SortText = "1_" + module });
            result = Filter(items, prefix);
            return true;
        }
        if (receiver.StartsWith("std.", StringComparison.Ordinal) &&
            StdModuleSymbols.TryGetValue(receiver["std.".Length..], out var stdSymbols))
        {
            AddStdModuleItems(items, receiver["std.".Length..], stdSymbols);
            result = Filter(items, prefix);
            return true;
        }
        var expanded = ExpandReceiverAlias(snapshot, receiver, out var alias);
        if (alias is { IsStd: true })
        {
            if (alias.Module is not null && StdModuleSymbols.TryGetValue(alias.Module, out var moduleSymbols))
                AddStdModuleItems(items, alias.Module, moduleSymbols);
            result = Filter(items, prefix);
            return true;
        }
        if (model is not null && !expanded.Contains('.') && HasLocalValueNamed(snapshot, path, offset, expanded))
            return false;

        if (model is not null && (snapshot.DeclaredNamespaces.Contains(expanded) || model.UsingNamespaces.Contains(expanded)))
        {
            foreach (var fn in model.Functions.Where(f => f.Namespace == expanded))
                items.Add(new CompletionItemDto { Label = fn.Name, Kind = 3, Detail = Signature(fn), SortText = "1_" + fn.Name });
            foreach (var cls in model.Classes.Where(c => c.Namespace == expanded))
                items.Add(new CompletionItemDto { Label = cls.Name, Kind = 7, Detail = $"class {cls.Name} ({expanded})", SortText = "1_" + cls.Name });
            foreach (var st in model.Structs.Where(s => s.Namespace == expanded))
                items.Add(new CompletionItemDto { Label = st.Name, Kind = 22, Detail = $"struct {st.Name} ({expanded})", SortText = "1_" + st.Name });
            foreach (var en in model.Enums.Where(e => e.Namespace == expanded))
                items.Add(new CompletionItemDto { Label = en.Name, Kind = 13, Detail = $"enum {en.Name} ({expanded})", SortText = "1_" + en.Name });
            result = Filter(items, prefix);
            return true;
        }

        if (resolver is not null)
        {
            if (resolver.NamespaceExists(expanded))
            {
                AddExternalNamespaceTypes(items, resolver, expanded);
                result = Filter(items, prefix);
                return true;
            }
            var info = FindExternalType(snapshot, expanded);
            if (info is not null)
            {
                AddExternalMembers(items, resolver, info, staticOnly: true);
                result = Filter(items, prefix);
                return true;
            }
        }
        return false;
    }

    private static VeyraType? ResolveReceiverTypeAt(AnalysisSnapshot snapshot, string path, int offset, string receiver, string lastSegment)
    {
        var model = snapshot.Model;
        if (model is null) return null;
        if (snapshot.Parsed.TryGetValue(path, out var parsed))
        {
            VeyraType? bestType = null;
            var bestStart = -1;
            foreach (var node in AstIndex.Walk(parsed.Result.Unit))
            {
                if (node is not (IdentifierExpression or MemberAccessExpression)) continue;
                var expression = (Expression)node;
                if (!AnalysisSnapshot.PathsEqual(expression.Span.FilePath, path)) continue;
                if (expression.Span.End > offset) continue;
                var dotted = AstIndex.DottedNameAt(expression, expression.Span.End);
                if (dotted != receiver) continue;
                if (!model.Types.TryGetValue(expression, out var type)) continue;
                if (expression.Span.Start >= bestStart)
                {
                    bestStart = expression.Span.Start;
                    bestType = type;
                }
            }
            if (bestType is not null && bestType is not ErrorType) return bestType;
        }
        return ReceiverTypeFromOccurrences(snapshot, path, offset, lastSegment);
    }

    // -----------------------------------------------------------------------
    // .NET metadata hover
    // -----------------------------------------------------------------------

    private (string Markdown, SourceSpan Span)? DescribeExternalAt(AnalysisSnapshot snapshot, string actual, int offset)
    {
        var resolver = snapshot.Model?.Metadata;
        if (resolver is null) return null;
        if (!snapshot.Parsed.TryGetValue(actual, out var parsed)) return null;
        var node = AstIndex.NodeAt(snapshot, actual, offset);
        if (node is null) return null;

        if (node is UsingDirective usingDirective)
        {
            var kind = snapshot.DeclaredNamespaces.Contains(usingDirective.Target)
                ? "Veyra namespace using"
                : resolver.NamespaceExists(usingDirective.Target) ? ".NET namespace using" : "using";
            var code = "using " + usingDirective.Target + (usingDirective.Alias is { Length: > 0 } ? " as " + usingDirective.Alias : "");
            return (HoverMarkdown(code, "Kind: " + kind), usingDirective.Span);
        }

        var nodes = AstIndex.Walk(parsed.Result.Unit);
        var memberAccess = nodes.OfType<MemberAccessExpression>()
            .Where(ma => AnalysisSnapshot.PathsEqual(ma.Span.FilePath, actual) &&
                         offset >= ma.MemberSpan.Start && offset <= ma.MemberSpan.End)
            .OrderBy(ma => ma.MemberSpan.Length)
            .FirstOrDefault();
        if (memberAccess is not null)
        {
            var description = DescribeExternalMemberAccess(snapshot, resolver, actual, offset, memberAccess);
            if (description is not null) return (description, memberAccess.MemberSpan);
        }

        if (node is IdentifierExpression identifier)
        {
            var call = nodes.OfType<CallExpression>()
                .Where(c => ReferenceEquals(c.Callee, identifier))
                .OrderBy(c => c.Span.Length)
                .FirstOrDefault();
            if (call is not null && snapshot.Model is { } model && model.Calls.TryGetValue(call, out var resolvedCall))
            {
                var description = DescribeExternalCall(snapshot, resolver, actual, identifier, call, resolvedCall);
                if (description is not null) return (description, identifier.Span);
            }
            if (snapshot.Model is { } model2 && model2.IdentifierMembers.TryGetValue(identifier, out var identifierMember))
            {
                var description = DescribeResolvedExternalMember(snapshot, resolver, identifierMember);
                if (description is not null) return (description, identifier.Span);
            }
            var typeInfo = FindExternalType(snapshot, identifier.Name);
            if (typeInfo is not null)
                return (DescribeExternalType(resolver, typeInfo), identifier.Span);
        }

        if (node is NamedTypeNode namedType)
        {
            var typeInfo = FindExternalType(snapshot, namedType.Name);
            if (typeInfo is not null)
                return (DescribeExternalType(resolver, typeInfo), namedType.Span);
        }

        return null;
    }

    private static string? DescribeExternalMemberAccess(AnalysisSnapshot snapshot, DotNetMetadataResolver resolver, string actual, int offset, MemberAccessExpression member)
    {
        var model = snapshot.Model;
        if (model is not null && model.Members.TryGetValue(member, out var resolved))
        {
            var description = DescribeResolvedExternalMember(snapshot, resolver, resolved);
            if (description is not null) return description;
        }

        ExternalTypeInfo? owner = null;
        var staticAccess = false;
        if (model is not null)
        {
            var targetType = model.Types.TryGetValue(member.Target, out var storedType) ? storedType : null;
            if (targetType is ExternalType external)
            {
                owner = resolver.FindTypeByCSharpName(external);
            }
            else if (member.Target is IdentifierExpression targetIdentifier)
            {
                var occurrence = AstIndex.FindOccurrenceAt(AstIndex.BuildOccurrences(snapshot), actual, targetIdentifier.Span.Start);
                if (occurrence?.Symbol is VariableSymbol variable && variable.Type is ExternalType variableExternal)
                    owner = resolver.FindTypeByCSharpName(variableExternal);
                else if (occurrence?.Symbol is ParameterSymbol parameter && parameter.Type is ExternalType parameterExternal)
                    owner = resolver.FindTypeByCSharpName(parameterExternal);
                else if (occurrence?.Symbol is FieldSymbol field && field.Type is ExternalType fieldExternal)
                    owner = resolver.FindTypeByCSharpName(fieldExternal);
            }
            if (owner is null)
            {
                var dotted = AstIndex.DottedNameAt(member.Target, offset);
                if (!string.IsNullOrEmpty(dotted))
                {
                    owner = FindExternalType(snapshot, dotted!);
                    staticAccess = owner is not null;
                }
            }
        }
        if (owner is null) return null;
        var staticOnly = staticAccess;
        var memberField = resolver.FindFields(owner, member.MemberName, staticOnly).FirstOrDefault();
        if (memberField is not null) return DescribeExternalMember(owner, memberField);
        var memberProperty = resolver.FindProperties(owner, member.MemberName, staticOnly).FirstOrDefault();
        if (memberProperty is not null) return DescribeExternalMember(owner, memberProperty);
        var memberMethod = resolver.FindMethods(owner, member.MemberName, staticOnly).FirstOrDefault();
        if (memberMethod is not null) return DescribeExternalMethod(memberMethod);
        return null;
    }

    private static string? DescribeResolvedExternalMember(AnalysisSnapshot snapshot, DotNetMetadataResolver resolver, ResolvedMember resolved)
    {
        if (resolved.Kind is not (MemberKind.ExternalProperty or MemberKind.ExternalField or MemberKind.StaticExternalProperty
            or MemberKind.StaticExternalField or MemberKind.EnumMember)) return null;
        ExternalTypeInfo? owner = null;
        if (!string.IsNullOrEmpty(resolved.DeclaringTypeCsName))
            owner = resolver.FindTypeByCSharpName(resolved.DeclaringTypeCsName!);
        var name = resolved.CsMemberName;
        if (owner is null || string.IsNullOrEmpty(name)) return null;
        var staticOnly = resolved.IsStatic || resolved.Kind is MemberKind.StaticExternalProperty or MemberKind.StaticExternalField;
        var field = resolver.FindFields(owner, name!, staticOnly).FirstOrDefault();
        if (field is not null) return DescribeExternalMember(owner, field);
        var property = resolver.FindProperties(owner, name!, staticOnly).FirstOrDefault();
        if (property is not null) return DescribeExternalMember(owner, property);
        return null;
    }

    private static string? DescribeExternalCall(AnalysisSnapshot snapshot, DotNetMetadataResolver resolver, string actual,
        IdentifierExpression callee, CallExpression call, ResolvedCall resolved)
    {
        if (resolved.Kind == CallKind.ExternalConstructor)
        {
            ExternalTypeInfo? info = null;
            if (!string.IsNullOrEmpty(resolved.DeclaringTypeCsName))
                info = resolver.FindTypeByCSharpName(resolved.DeclaringTypeCsName!);
            info ??= FindExternalType(snapshot, callee.Name);
            if (info is not null) return DescribeExternalType(resolver, info);
        }
        if (resolved.Kind is CallKind.ExternalStatic or CallKind.ExternalInstance)
        {
            ExternalTypeInfo? owner = null;
            if (!string.IsNullOrEmpty(resolved.DeclaringTypeCsName))
                owner = resolver.FindTypeByCSharpName(resolved.DeclaringTypeCsName!);
            if (owner is null && call.Callee is MemberAccessExpression member)
            {
                var dotted = AstIndex.DottedNameAt(member.Target, member.Target.Span.End);
                if (!string.IsNullOrEmpty(dotted)) owner = FindExternalType(snapshot, dotted!);
            }
            if (owner is null) return null;
            var methodName = resolved.MemberCsName ?? callee.Name;
            var staticOnly = resolved.Kind == CallKind.ExternalStatic;
            var methods = resolver.GetMethods(owner, staticOnly)
                .Where(m => m.CSharpName == methodName)
                .ToList();
            if (methods.Count == 0)
                methods = resolver.FindMethods(owner, methodName, staticOnly).Where(m => m.CSharpName == methodName).ToList();
            if (methods.Count == 0) return null;
            var matching = methods.Where(m => m.Parameters.Count == call.Arguments.Count).ToList();
            var chosen = (matching.Count > 0 ? matching : methods).Take(3).ToList();
            return string.Join("\n\n", chosen.Select(DescribeExternalMethod));
        }
        return null;
    }

    private static string HoverMarkdown(string code, string? detail = null, string? documentation = null)
    {
        var builder = new StringBuilder();
        builder.Append("```veyra\n").Append(code).Append("\n```");
        if (!string.IsNullOrWhiteSpace(detail)) builder.Append('\n').Append(detail);
        if (!string.IsNullOrWhiteSpace(documentation)) builder.Append("\n\n").Append(documentation);
        return builder.ToString();
    }

    private static string DescribeExternalType(DotNetMetadataResolver resolver, ExternalTypeInfo info)
    {
        var keyword = info.IsEnum ? "enum" : info.Symbol.TypeKind switch
        {
            RoslynTypeKind.Struct => "struct",
            RoslynTypeKind.Interface => "interface",
            RoslynTypeKind.Delegate => "delegate",
            _ => "class",
        };
        var builder = new StringBuilder();
        builder.Append(keyword).Append(' ').Append(info.DisplayName);
        if (!info.IsEnum)
        {
            foreach (var constructor in resolver.FindConstructors(info))
            {
                builder.Append('\n').Append(info.DisplayName).Append('(')
                    .Append(string.Join(", ", constructor.Parameters.Select(p =>
                        $"{p.Name}: {p.VeyraType.DisplayName}{(p.HasDefault ? " = ..." : "")}")))
                    .Append(')');
            }
        }
        var ns = info.Symbol.ContainingNamespace?.ToDisplayString() ?? "";
        var detail = $"Kind: .NET {keyword}" + (ns.Length > 0 ? $"\nNamespace: {ns}" : "");
        return HoverMarkdown(builder.ToString(), detail, info.Documentation);
    }

    private static string DescribeExternalMethod(ExternalMethodInfo method)
    {
        var code = ExternalMethodSignature(method, method.IsStatic);
        var detail = $"Kind: .NET {(method.IsStatic ? "static " : "")}method\nDeclaring type: {method.DeclaringType.DisplayName}";
        return HoverMarkdown(code, detail, method.Documentation);
    }

    private static string DescribeExternalMember(ExternalTypeInfo owner, ExternalMemberInfo member)
    {
        string code;
        string kind;
        if (member.IsEnumMember)
        {
            code = $"enum member {owner.DisplayName}.{member.CSharpName}";
            kind = "enum member";
        }
        else if (member.IsField)
        {
            code = $"{(member.IsStatic ? "static " : "")}field {member.CSharpName}: {member.Type.DisplayName}";
            kind = member.IsStatic ? "static field" : "field";
        }
        else
        {
            code = $"{(member.IsStatic ? "static " : "")}property {member.CSharpName}: {member.Type.DisplayName}";
            kind = member.IsStatic ? "static property" : "property";
        }
        var detail = $"Kind: .NET {kind}\nDeclaring type: {member.DeclaringType.DisplayName}";
        return HoverMarkdown(code, detail, member.Documentation);
    }

    private static string DescribeSymbolKind(Symbol symbol) => symbol switch
    {
        FunctionSymbol { IsMethod: true, IsStatic: true } => "static method",
        FunctionSymbol { IsMethod: true } => "method",
        FunctionSymbol => "function",
        FieldSymbol { IsStatic: true, IsConst: true } => "static constant",
        FieldSymbol { IsStatic: true } => "static field",
        FieldSymbol { IsConst: true } => "constant",
        FieldSymbol => "field",
        ParameterSymbol => "parameter",
        VariableSymbol { IsParameter: true } => "parameter",
        VariableSymbol { IsConst: true, IsGlobal: true } => "global constant",
        VariableSymbol { IsGlobal: true } => "global variable",
        VariableSymbol { IsConst: true } => "constant",
        VariableSymbol => "local variable",
        EnumMemberSymbol => "enum member",
        ClassSymbol => "class",
        StructSymbol => "struct",
        EnumSymbol => "enum",
        TypeSymbol => "type",
        _ => "symbol",
    };
}
