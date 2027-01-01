using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.IR;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;
using System.Runtime.Versioning;

namespace VeyraPlayground;

/// <summary>
/// Browser entry points for the official Veyra Playground. The real Veyra lexer, parser,
/// semantic analyzer and IR builder run in WebAssembly, and the IR is executed by the
/// managed interpreter below. JavaScript only provides the editor and output UI.
/// </summary>
[SupportedOSPlatform("browser")]
public static partial class VeyraPlayground
{
    private static byte[] _runtimeImage;
    private static byte[][] _referenceImages;
    private static string _cachedSource;
    private static CompiledProgram _cachedProgram;

    private sealed class CompiledProgram
    {
        public bool Ok;
        public string DiagnosticsJson = "[]";
        public IrModule Module;
        public SemanticModel Model;
        public string Output = "";
        public string Error;
    }

    private static byte[] LoadResource(string name)
    {
        var assembly = typeof(VeyraPlayground).Assembly;
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null) return Array.Empty<byte>();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void EnsureMetadata()
    {
        if (_runtimeImage is not null) return;
        _runtimeImage = LoadResource("playground.Veyra.Runtime.dll");
        var references = new List<byte[]>();
        foreach (var suffix in new[] { "System.Runtime.dll", "System.Runtime.Extensions.dll", "System.Console.dll", "System.Collections.dll", "System.Linq.dll", "System.Text.Json.dll", "System.Text.Encodings.Web.dll" })
        {
            var bytes = LoadResource("playground.refs." + suffix);
            if (bytes.Length > 0) references.Add(bytes);
        }
        _referenceImages = references.ToArray();
    }

    private static string JsonEscape(string value)
    {
        if (value is null) return "";
        var sb = new StringBuilder(value.Length + 16);
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                    else sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }

    private static string DiagnosticsToJson(DiagnosticBag diagnostics)
    {
        var sb = new StringBuilder();
        sb.Append('[');
        var first = true;
        foreach (var diagnostic in diagnostics)
        {
            if (!first) sb.Append(',');
            first = false;
            var severity = diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "error",
                DiagnosticSeverity.Warning => "warning",
                _ => "info",
            };
            sb.Append("{\"code\":\"").Append(JsonEscape(diagnostic.Code))
              .Append("\",\"severity\":\"").Append(severity)
              .Append("\",\"message\":\"").Append(JsonEscape(diagnostic.Message))
              .Append("\",\"line\":").Append(diagnostic.Span.Line)
              .Append(",\"column\":").Append(diagnostic.Span.Column)
              .Append(",\"length\":").Append(Math.Max(1, diagnostic.Span.Length))
              .Append('}');
        }
        sb.Append(']');
        return sb.ToString();
    }

    private static void Compile(string source)
    {
        if (_cachedSource == source && _cachedProgram is not null) return;
        EnsureMetadata();
        var result = new CompiledProgram();
        var bag = new DiagnosticBag();
        try
        {
            var profile = BuiltInProfiles.CreateDefault();
            var parsed = ParserFactory.Parse(source ?? "", "playground.vey", profile);
            bag.AddRange(parsed.Diagnostics);
            var combined = new CompilationUnit(parsed.Unit.Span, "playground.vey");
            combined.Imports.AddRange(parsed.Unit.Imports);
            combined.Usings.AddRange(parsed.Unit.Usings);
            combined.Declarations.AddRange(parsed.Unit.Declarations);
            combined.TopLevelStatements.AddRange(parsed.Unit.TopLevelStatements);
            if (!bag.HasErrors)
            {
                var options = new SemanticOptions
                {
                    RuntimeAssemblyImage = _runtimeImage,
                    ReferenceImages = _referenceImages,
                    LoadFrameworkMetadata = false,
                    ScopeMappings = profile.ScopeMappings,
                    BaseDirectory = "",
                };
                var model = SemanticAnalyzer.Analyze(combined, bag, options);
                if (!bag.HasErrors)
                {
                    result.Module = IrBuilder.Lower(combined, model, "Playground");
                    result.Model = model;
                }
            }
        }
        catch (Exception error)
        {
            bag.Error("VEY9000", "Playground compiler failure: " + error.Message, SourceSpan.Synthetic());
        }
        result.Ok = !bag.HasErrors && result.Module is not null;
        result.DiagnosticsJson = DiagnosticsToJson(bag);
        _cachedSource = source;
        _cachedProgram = result;
    }

    /// <summary>Compiles source and returns diagnostics plus exportable function signatures.</summary>
    [JSExport]
    public static string compile(string source)
    {
        Compile(source);
        var result = _cachedProgram;
        var functions = new StringBuilder();
        var completions = new List<string>();
        if (result.Module is not null)
        {
            var first = true;
            foreach (var function in result.Module.Functions.Where(f => !f.IsMethod))
            {
                if (!first) functions.Append(',');
                first = false;
                var parameters = string.Join(", ", function.Parameters.Select(p => p.Type.DisplayName + " " + p.Name));
                functions.Append("{\"name\":\"").Append(JsonEscape(function.Name))
                    .Append("\",\"signature\":\"").Append(JsonEscape($"{function.Name}({parameters}) -> {function.ReturnType.DisplayName}"))
                    .Append("\"}");
            }
            foreach (var name in new[] { "print", "toString", "parseInt", "parseFloat", "length", "input", "range" })
                completions.Add(name);
        }
        return "{\"ok\":" + (result.Ok ? "true" : "false") + ",\"diagnostics\":" + result.DiagnosticsJson + ",\"functions\":[" + functions + "]}";
    }

    /// <summary>Compiles and executes source with the real Veyra IR interpreter.</summary>
    [JSExport]
    public static string run(string source) => RunInternal(source, Array.Empty<string>());

    /// <summary>Compiles and executes source with browser-supplied input lines; returns a pause request when more input is needed.</summary>
    [JSExport]
    public static string runWithInputs(string source, string inputsJson)
    {
        IReadOnlyList<string> inputs;
        try
        {
            inputs = ParseStringArray(inputsJson);
        }
        catch (Exception)
        {
            return "{\"ok\":false,\"inputRequested\":false,\"output\":\"\",\"error\":\"Invalid Playground input payload.\",\"diagnostics\":[]}";
        }
        return RunInternal(source, inputs);
    }

    private static string RunInternal(string source, IReadOnlyList<string> inputs)
    {
        Compile(source);
        var compiled = _cachedProgram;
        if (!compiled.Ok || compiled.Module is null)
            return "{\"ok\":false,\"inputRequested\":false,\"output\":\"\",\"error\":\"The program has compiler errors.\",\"diagnostics\":" + compiled.DiagnosticsJson + "}";
        var output = new StringBuilder();
        string runtimeError = null;
        InputRequestedException inputRequest = null;
        try
        {
            var interpreter = new Interpreter(compiled.Module, compiled.Model, output, inputs);
            interpreter.Run();
        }
        catch (InputRequestedException request)
        {
            inputRequest = request;
        }
        catch (PlaygroundException error)
        {
            runtimeError = error.Message;
        }
        catch (Exception error)
        {
            runtimeError = error.Message;
        }
        if (inputRequest is not null)
        {
            return "{\"ok\":true,\"inputRequested\":true,\"prompt\":\"" + JsonEscape(inputRequest.Prompt)
                + "\",\"output\":\"" + JsonEscape(output.ToString())
                + "\",\"error\":null,\"diagnostics\":" + compiled.DiagnosticsJson + "}";
        }
        return "{\"ok\":" + (runtimeError is null ? "true" : "false")
            + ",\"inputRequested\":false,\"prompt\":null"
            + ",\"output\":\"" + JsonEscape(output.ToString())
            + "\",\"error\":" + (runtimeError is null ? "null" : "\"" + JsonEscape(runtimeError) + "\"")
            + ",\"diagnostics\":" + compiled.DiagnosticsJson + "}";
    }

    private static IReadOnlyList<string> ParseStringArray(string json)
    {
        var values = new List<string>();
        if (json is null) return values;
        var i = 0;
        while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
        if (i >= json.Length || json[i] != '[') throw new FormatException("Expected '['");
        i++;
        while (true)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i < json.Length && json[i] == ']') break;
            if (i >= json.Length || json[i] != '"') throw new FormatException("Expected string");
            i++;
            var sb = new StringBuilder();
            while (i < json.Length && json[i] != '"')
            {
                var ch = json[i++];
                if (ch != '\\')
                {
                    sb.Append(ch);
                    continue;
                }
                if (i >= json.Length) throw new FormatException("Bad escape");
                var escape = json[i++];
                switch (escape)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > json.Length) throw new FormatException("Bad unicode escape");
                        sb.Append((char)Convert.ToInt32(json.Substring(i, 4), 16));
                        i += 4;
                        break;
                    default: throw new FormatException("Bad escape");
                }
            }
            if (i >= json.Length) throw new FormatException("Unterminated string");
            i++;
            values.Add(sb.ToString());
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
            if (i < json.Length && json[i] == ',') { i++; continue; }
            if (i < json.Length && json[i] == ']') break;
            throw new FormatException("Expected ',' or ']'");
        }
        return values;
    }
}
