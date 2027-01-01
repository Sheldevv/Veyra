using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Veyra.Cli;
using Veyra.LanguageServer;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Veyra.LanguageServer.Tests;

public class LanguageServerTests
{
    private static string NewTempProject(string? manifest = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "veyra.toml"), manifest ??
            "[project]\nname = \"Demo\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n[language]\nprofile = \"Default\"\n\n[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n[dotnet]\ntarget_framework = \"net10.0\"\n");
        return root;
    }

    private static int OffsetOf(string text, string needle, int extra = 0)
    {
        var index = text.IndexOf(needle, StringComparison.Ordinal);
        if (index < 0) throw new InvalidOperationException("needle not found: " + needle);
        return index + extra;
    }

    private static (VeyraWorkspace Workspace, LanguageFeatures Features) Open(params (string Path, string Text)[] files)
    {
        var workspace = new VeyraWorkspace();
        foreach (var (path, text) in files)
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
        return (workspace, new LanguageFeatures(workspace));
    }

    private static JsonNode CompletionLabels(object result)
    {
        var node = JsonSerializer.SerializeToNode(result, JsonRpcConnection.JsonOptions)!;
        return node["items"]!;
    }

    private static List<string> Labels(object completion)
    {
        var node = JsonSerializer.SerializeToNode(completion, JsonRpcConnection.JsonOptions)!;
        return node["items"]!.AsArray().Select(i => i!["label"]!.GetValue<string>()).ToList();
    }

    private static string HoverText(object? hover)
    {
        var node = JsonSerializer.SerializeToNode(hover, JsonRpcConnection.JsonOptions)!;
        return node["contents"]!["value"]!.GetValue<string>();
    }

    [Fact]
    public void DiagnosticsReportErrorsWithCorrectVersion()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "fn main() {\n    x: int = \"oops\"\n}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 7);
            var diagnostics = features.DiagnosticsFor(path);
            Assert.NotEmpty(diagnostics);
            var first = JsonSerializer.SerializeToNode(diagnostics[0], JsonRpcConnection.JsonOptions)!;
            Assert.Equal("veyra", first["source"]!.GetValue<string>());
            Assert.Equal(1, first["severity"]!.GetValue<int>());
            Assert.NotNull(first["code"]);

            // A valid document has no errors.
            var good = "fn main() {\n    x: int = 1\n    print(x)\n}\n";
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = good } }, 8);
            workspace.Invalidate();
            var after = features.DiagnosticsFor(path);
            Assert.DoesNotContain(after, d => JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CompletionListsMembersAfterSelfTypeAndLocals()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "class Player {\n" +
                "    health: int = 100\n" +
                "    static count: int = 0\n\n" +
                "    fn damage(amount: int) {\n" +
                "        self.\n" +
                "    }\n\n" +
                "    static fn make() -> int {\n" +
                "        return 42\n" +
                "    }\n" +
                "}\n\n" +
                "fn main() {\n" +
                "    p = Player()\n" +
                "    p.\n" +
                "    total = 1\n" +
                "    Player.\n" +
                "    to\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            var selfOffset = OffsetOf(text, "self.", "self.".Length);
            var selfItems = Labels(features.Complete(path, selfOffset));
            Assert.Contains("health", selfItems);
            Assert.Contains("damage", selfItems);
            Assert.DoesNotContain("make", selfItems);

            var pOffset = OffsetOf(text, "    p.\n", "    p.".Length);
            var pItems = Labels(features.Complete(path, pOffset));
            Assert.Contains("health", pItems);
            Assert.Contains("damage", pItems);

            var playerOffset = OffsetOf(text, "    Player.\n", "    Player.".Length);
            var staticItems = Labels(features.Complete(path, playerOffset));
            Assert.Contains("count", staticItems);
            Assert.Contains("make", staticItems);
            Assert.DoesNotContain("health", staticItems);

            var prefixOffset = OffsetOf(text, "    to\n", "    to".Length);
            var prefixItems = Labels(features.Complete(path, prefixOffset));
            Assert.Contains("total", prefixItems);
            Assert.All(prefixItems, label => Assert.StartsWith("to", label, StringComparison.OrdinalIgnoreCase));

            // Keyword completion in a blank context.
            var fnText = "fn main() {\n    \n}\n";
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = fnText } }, 2);
            workspace.Invalidate();
            var blankOffset = OffsetOf(fnText, "    \n", 4);
            var keywordItems = Labels(features.Complete(path, blankOffset));
            Assert.Contains("return", keywordItems);
            Assert.Contains("print", keywordItems);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HoverShowsFunctionSignatureFieldAndStaticMember()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "class Player {\n" +
                "    health: int = 100\n" +
                "    static count: int = 0\n\n" +
                "    static fn make() -> int {\n" +
                "        return 42\n" +
                "    }\n" +
                "}\n\n" +
                "fn add(a: int, b: int) -> int {\n" +
                "    return a + b\n" +
                "}\n\n" +
                "fn main() {\n" +
                "    p = Player()\n" +
                "    total = add(1, p.health)\n" +
                "    n = Player.count\n" +
                "    m = Player.make()\n" +
                "    print(total + n + m)\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            var addHover = HoverText(features.Hover(path, OffsetOf(text, "add(1", 1)));
            Assert.Contains("fn add(a: int, b: int) -> int", addHover);
            var healthHover = HoverText(features.Hover(path, OffsetOf(text, "p.health", "p.".Length + 1)));
            Assert.Contains("health: int", healthHover);
            var staticHover = HoverText(features.Hover(path, OffsetOf(text, "Player.count", "Player.".Length + 1)));
            Assert.Contains("static count: int", staticHover);
            var methodHover = HoverText(features.Hover(path, OffsetOf(text, "Player.make", "Player.".Length + 1)));
            Assert.Contains("static fn make() -> int", methodHover);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DefinitionReferencesAndRenameWorkAcrossFiles()
    {
        var root = NewTempProject();
        try
        {
            var utilPath = Path.Combine(root, "src", "util.vey");
            var mainPath = Path.Combine(root, "src", "main.vey");
            var utilText = "public fn helper(x: int) -> int {\n    return x + 1\n}\n";
            var mainText = "import \"util.vey\"\n\nfn main() {\n    value: int = helper(2)\n    print(helper(value))\n}\n";
            File.WriteAllText(utilPath, utilText);
            File.WriteAllText(mainPath, mainText);
            var (workspace, features) = Open((utilPath, utilText), (mainPath, mainText));
            workspace.Open(new Uri(utilPath).AbsoluteUri, utilPath, utilText, 1);
            workspace.Open(new Uri(mainPath).AbsoluteUri, mainPath, mainText, 1);

            var useOffset = OffsetOf(mainText, "helper(2)");
            var definition = features.Definition(mainPath, useOffset);
            var definitionNode = JsonSerializer.SerializeToNode(definition, JsonRpcConnection.JsonOptions)!.AsArray()[0]!;
            Assert.EndsWith("util.vey", Uri.UnescapeDataString(definitionNode["uri"]!.GetValue<string>()));
            Assert.Equal(0, definitionNode["range"]!["start"]!["line"]!.GetValue<int>());

            var references = JsonSerializer.SerializeToNode(
                features.References(mainPath, useOffset, includeDeclaration: true), JsonRpcConnection.JsonOptions)!.AsArray();
            Assert.Equal(3, references.Count); // declaration + two calls in main.vey

            var prepare = JsonSerializer.SerializeToNode(features.PrepareRename(mainPath, useOffset), JsonRpcConnection.JsonOptions)!;
            Assert.Equal("helper", prepare["placeholder"]!.GetValue<string>());

            var rename = JsonSerializer.SerializeToNode(features.Rename(mainPath, useOffset, "bump"), JsonRpcConnection.JsonOptions)!;
            var changes = rename["changes"]!.AsObject();
            Assert.Equal(2, changes.Count);
            foreach (var pair in changes)
            {
                foreach (var edit in pair.Value!.AsArray())
                    Assert.Equal("bump", edit!["newText"]!.GetValue<string>());
            }

            // Invalid identifiers are rejected for rename.
            Assert.Null(features.Rename(mainPath, useOffset, "class"));
            Assert.Null(features.Rename(mainPath, useOffset, "bad name"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RenameDoesNotTouchUnrelatedIdentifiersWithSameText()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "fn first(value: int) -> int {\n    return value\n}\n\n" +
                "fn second(value: int) -> int {\n    return value * 2\n}\n\n" +
                "print(first(1) + second(2))\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var secondParamOffset = OffsetOf(text, "fn second(value: int)", "fn second(value".Length - 1);
            var rename = JsonSerializer.SerializeToNode(features.Rename(path, secondParamOffset, "amount"), JsonRpcConnection.JsonOptions)!;
            var edits = rename["changes"]!.AsObject().Select(pair => pair.Value!).Single().AsArray();
            Assert.Equal(2, edits.Count); // second's parameter declaration and its return statement only
            foreach (var edit in edits)
            {
                var line = edit!["range"]!["start"]!["line"]!.GetValue<int>();
                Assert.InRange(line, 4, 5);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SignatureHelpTracksActiveParameter()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "fn add(a: int, b: int) -> int {\n    return a + b\n}\nfn main() {\n    x = add(1, 2)\n    print(x)\n}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var secondArg = OffsetOf(text, "add(1, 2)", "add(1, ".Length);
            var help = JsonSerializer.SerializeToNode(features.SignatureHelp(path, secondArg), JsonRpcConnection.JsonOptions)!;
            var signature = help["signatures"]!.AsArray()[0]!;
            Assert.Contains("fn add(a: int, b: int) -> int", signature["label"]!.GetValue<string>());
            Assert.Equal(2, signature["parameters"]!.AsArray().Count);
            Assert.Equal(1, help["activeParameter"]!.GetValue<int>());

            var firstArg = OffsetOf(text, "add(1, 2)", "add(".Length);
            var firstHelp = JsonSerializer.SerializeToNode(features.SignatureHelp(path, firstArg), JsonRpcConnection.JsonOptions)!;
            Assert.Equal(0, firstHelp["activeParameter"]!.GetValue<int>());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DocumentSymbolsExposeNamespacesTypesAndMembers()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "namespace Game.Core {\n" +
                "    fn clamp(v: int) -> int { return v }\n" +
                "}\n\n" +
                "class Player {\n" +
                "    health: int = 100\n" +
                "    fn damage(amount: int) { self.health -= amount }\n" +
                "    static fn make() -> int { return 1 }\n" +
                "}\n\n" +
                "struct Point {\n    x: int\n}\n\n" +
                "enum Color { Red, Green }\n\n" +
                "fn top() {}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var symbols = JsonSerializer.SerializeToNode(features.DocumentSymbols(path), JsonRpcConnection.JsonOptions)!.AsArray();
            var names = symbols.Select(s => s!["name"]!.GetValue<string>()).ToList();
            Assert.Contains("Game.Core", names);
            Assert.Contains("Player", names);
            Assert.Contains("Point", names);
            Assert.Contains("Color", names);
            Assert.Contains("top", names);
            var player = symbols.First(s => s!["name"]!.GetValue<string>() == "Player")!;
            var childNames = player["children"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()).ToList();
            Assert.Contains("health", childNames);
            Assert.Contains("damage", childNames);
            Assert.Contains("make", childNames);
            var ns = symbols.First(s => s!["name"]!.GetValue<string>() == "Game.Core")!;
            Assert.Contains("clamp", ns["children"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void FormattingUsesTheCliFormatterAndRespectsProfiles()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var bad = "fn main() {\n  x = 1\n    if x > 0 {\nprint(x)\n  }\n}\n";
            File.WriteAllText(path, bad);
            var (workspace, features) = Open((path, bad));
            workspace.Open(new Uri(path).AbsoluteUri, path, bad, 1);
            var edits = JsonSerializer.SerializeToNode(features.Format(path), JsonRpcConnection.JsonOptions)!.AsArray();
            var edit = Assert.Single(edits)!;
            var formatted = edit["newText"]!.GetValue<string>();
            Assert.Contains("    x = 1", formatted);
            Assert.Contains("        print(x)", formatted);
            Assert.Equal(new VeyraFormatter(workspace.GetSnapshot().Profile).Format(bad), formatted);

            // Formatting an already formatted document produces no edits (stability).
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = formatted } }, 2);
            workspace.Invalidate();
            var again = JsonSerializer.SerializeToNode(features.Format(path), JsonRpcConnection.JsonOptions)!.AsArray();
            Assert.Empty(again);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SemanticTokensAreValidDeltaEncodedData()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "// a comment\nclass Player {\n    health: int = 10\n}\nfn main() {\n    p = Player()\n    print(p.health)\n}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var result = JsonSerializer.SerializeToNode(features.SemanticTokens(path), JsonRpcConnection.JsonOptions)!;
            var data = result["data"]!.AsArray().Select(n => n!.GetValue<int>()).ToList();
            Assert.NotEmpty(data);
            Assert.Equal(0, data.Count % 5);
            var line = 0;
            var character = 0;
            for (var i = 0; i < data.Count; i += 5)
            {
                if (data[i] > 0) { line += data[i]; character = data[i + 1]; }
                else { character += data[i + 1]; }
                Assert.InRange(data[i + 2], 1, int.MaxValue); // length
                Assert.InRange(data[i + 3], 0, 22); // type index inside the legend
                Assert.InRange(line, 0, text.Split('\n').Length - 1);
            }
            // Keyword, comment, string, class and function tokens are all classified.
            var typeIndices = new HashSet<int>();
            for (var i = 3; i < data.Count; i += 5) typeIndices.Add(data[i]);
            Assert.Contains(17, typeIndices); // comment
            Assert.Contains(15, typeIndices); // keyword
            Assert.Contains(2, typeIndices); // class
            Assert.Contains(12, typeIndices); // function

            // Range requests return a subset.
            var range = JsonSerializer.SerializeToNode(features.SemanticTokensRange(path, new LspPosition(0, 0), new LspPosition(1, 0)), JsonRpcConnection.JsonOptions)!;
            var rangeData = range["data"]!.AsArray().Select(n => n!.GetValue<int>()).ToList();
            Assert.True(rangeData.Count <= data.Count);
            Assert.Equal(0, rangeData.Count % 5);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void IncompleteCodeRecoversWithoutCrashing()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "class Player {\n    health: int = 1\n    fn run() {\n        self.\n    }\n}\nfn calculate(\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var diagnostics = features.DiagnosticsFor(path);
            Assert.NotEmpty(diagnostics);
            // Completion after self. still resolves members of the enclosing class.
            var offset = OffsetOf(text, "self.", "self.".Length);
            var labels = Labels(features.Complete(path, offset));
            Assert.Contains("health", labels);
            Assert.Contains("run", labels);
            // Other requests return without throwing.
            _ = features.Hover(path, offset);
            _ = features.Definition(path, offset);
            _ = features.SignatureHelp(path, text.Length);
            _ = features.SemanticTokens(path);
            _ = features.DocumentSymbols(path);
            var incompleteSignature = text[..^1] + "x: int";
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = incompleteSignature } }, 2);
            workspace.Invalidate();
            Assert.NotNull(features.DiagnosticsFor(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void IncrementalChangesApplyAndTrackVersions()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "fn main() {\n    x = 1\n}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 3);
            var map = new LineMap(text);
            var start = map.OffsetOf(1, 4);
            var change = new JsonContentChange
            {
                Range = new LspRange(map.PositionOf(start), map.PositionOf(start + 1)),
                Text = "y",
            };
            var doc = workspace.Change(new Uri(path).AbsoluteUri, path, new[] { change }, 4)!;
            Assert.Equal(4, doc.Version);
            Assert.Contains("y = 1", doc.Text);
            Assert.DoesNotContain("x = 1", doc.Text);
            workspace.Invalidate();
            Assert.Empty(features.DiagnosticsFor(path));
            var hover = features.Hover(path, OffsetOf(doc.Text, "y = 1"));
            Assert.NotNull(hover);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void MultipleOpenDocumentsShareCrossFileDiagnostics()
    {
        var root = NewTempProject();
        try
        {
            var utilPath = Path.Combine(root, "src", "util.vey");
            var mainPath = Path.Combine(root, "src", "main.vey");
            var utilText = "public fn helper(x: int) -> int {\n    return x + 1\n}\n";
            var mainText = "import \"util.vey\"\nfn main() {\n    print(helper(1))\n}\n";
            File.WriteAllText(utilPath, utilText);
            File.WriteAllText(mainPath, mainText);
            var (workspace, features) = Open((utilPath, utilText), (mainPath, mainText));
            workspace.Open(new Uri(utilPath).AbsoluteUri, utilPath, utilText, 1);
            workspace.Open(new Uri(mainPath).AbsoluteUri, mainPath, mainText, 1);
            Assert.DoesNotContain(features.DiagnosticsFor(mainPath), d => JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1);

            // Breaking the imported function's signature surfaces an error in main.vey.
            var broken = "public fn helper(x: int, y: int) -> int {\n    return x + y\n}\n";
            workspace.Change(new Uri(utilPath).AbsoluteUri, utilPath, new[] { new JsonContentChange { Text = broken } }, 2);
            workspace.Invalidate();
            var errors = features.DiagnosticsFor(mainPath).Where(d => JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1).ToList();
            Assert.NotEmpty(errors);
        }
        finally { Directory.Delete(root, true); }
    }

    // -----------------------------------------------------------------------
    // End-to-end JSON-RPC over stdio
    // -----------------------------------------------------------------------

    private sealed class RpcClient : IDisposable
    {
        private readonly Process _process;
        private readonly Stream _stream;
        private readonly object _lock = new();
        private int _nextId;
        public readonly List<JsonObject> Notifications = new();
        private readonly StringBuilder _stderr = new();
        public string StderrText { get { lock (_stderr) return _stderr.ToString(); } }

        public RpcClient(string serverDll, params string[] arguments)
        {
            var host = DotNetManager.ResolveDotNetHost(null);
            var startInfo = new ProcessStartInfo(host)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add(serverDll);
            if (arguments.Length == 0) startInfo.ArgumentList.Add("--stdio");
            else foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the language server.");
            _stream = _process.StandardOutput.BaseStream;
            _ = Task.Run(() =>
            {
                try
                {
                    while (_process.StandardError.ReadLine() is { } line)
                    {
                        lock (_stderr) _stderr.AppendLine(line);
                    }
                }
                catch { }
            });
        }

        public void SendRaw(string payload)
        {
            var bytes = Encoding.UTF8.GetBytes(payload);
            var header = Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n");
            lock (_lock)
            {
                var stdin = _process.StandardInput.BaseStream;
                stdin.Write(header, 0, header.Length);
                stdin.Write(bytes, 0, bytes.Length);
                stdin.Flush();
            }
        }

        public int WaitForExit(int timeoutMs = 8000)
        {
            if (!_process.WaitForExit(timeoutMs)) throw new TimeoutException("Language server did not exit.");
            return _process.ExitCode;
        }

        public void Send(JsonObject message)
        {
            var payload = Encoding.UTF8.GetBytes(message.ToJsonString());
            lock (_lock)
            {
                var stdin = _process.StandardInput.BaseStream;
                var header = Encoding.ASCII.GetBytes($"Content-Length: {payload.Length}\r\n\r\n");
                stdin.Write(header, 0, header.Length);
                stdin.Write(payload, 0, payload.Length);
                stdin.Flush();
            }
        }

        public JsonObject? Read(int timeoutMs = 15000)
        {
            var readTask = Task.Run(() =>
            {
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var line = new List<byte>();
                while (true)
                {
                    var b = _stream.ReadByte();
                    if (b < 0) return (JsonObject?)null;
                    if (b == '\n')
                    {
                        var text = Encoding.ASCII.GetString(line.ToArray());
                        line.Clear();
                        if (text.Length == 0) break;
                        var colon = text.IndexOf(':');
                        if (colon > 0) headers[text[..colon].Trim()] = text[(colon + 1)..].Trim();
                        continue;
                    }
                    if (b != '\r') line.Add((byte)b);
                }
                var length = int.Parse(headers["Content-Length"]);
                var buffer = new byte[length];
                var read = 0;
                while (read < length)
                {
                    var n = _stream.Read(buffer, read, length - read);
                    if (n <= 0) return null;
                    read += n;
                }
                return JsonNode.Parse(buffer) as JsonObject;
            });
            if (!readTask.Wait(timeoutMs)) return null;
            return readTask.Result;
        }

        public JsonObject Request(string method, JsonObject? parameters)
        {
            var id = ++_nextId;
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
            if (parameters is not null) message["params"] = parameters;
            Send(message);
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                var reply = Read(10000);
                if (reply is null) throw new InvalidOperationException("No response to " + method);
                if (reply["id"]?.GetValue<int>() == id) return reply;
                lock (Notifications) Notifications.Add(reply);
            }
            throw new TimeoutException("Timed out waiting for " + method);
        }

        public void Notify(string method, JsonObject? parameters)
        {
            var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
            if (parameters is not null) message["params"] = parameters;
            Send(message);
        }

        public JsonObject? WaitForNotification(string method, string? uriContains = null, int timeoutMs = 8000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                lock (Notifications)
                {
                    for (var i = 0; i < Notifications.Count; i++)
                    {
                        var n = Notifications[i];
                        if (n["method"]?.GetValue<string>() != method) continue;
                        var uri = n["params"]?["uri"]?.GetValue<string>();
                        if (uriContains is not null && (uri is null || !uri.Contains(uriContains))) continue;
                        Notifications.RemoveAt(i);
                        return n;
                    }
                }
                var incoming = Read(2000);
                if (incoming is not null)
                {
                    lock (Notifications) Notifications.Add(incoming);
                }
            }
            return null;
        }

        public void Dispose()
        {
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
            _process.Dispose();
        }
    }

    private static string LocateRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Veyra.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Repository root (Veyra.sln) was not found.");
    }

    private static string LocateCliDll()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Veyra.sln")))
            {
                var configuration = AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug";
                var candidate = Path.Combine(directory.FullName, "src", "Veyra.Cli", "bin", configuration, "net10.0", "veyra.dll");
                if (File.Exists(candidate)) return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("veyra.dll was not found. Build src/Veyra.Cli first.");
    }

    private static string LocateServerDll()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Veyra.sln")))
            {
                var configuration = AppContext.BaseDirectory.Contains("Release") ? "Release" : "Debug";
                var candidate = Path.Combine(directory.FullName, "src", "Veyra.LanguageServer", "bin", configuration, "net10.0", "Veyra.LanguageServer.dll");
                if (File.Exists(candidate)) return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException("Veyra.LanguageServer.dll was not found. Build src/Veyra.LanguageServer first.");
    }

    [Fact]
    public void JsonRpcInitializeDiagnosticsHoverShutdown()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "fn add(a: int, b: int) -> int {\n    return a + b\n}\n\nfn main() {\n    x = add(1, 2)\n    print(x)\n}\n";
            File.WriteAllText(path, text);
            var uri = new Uri(path).AbsoluteUri;
            using var client = new RpcClient(LocateServerDll());
            var init = client.Request("initialize", new JsonObject
            {
                ["processId"] = null,
                ["rootUri"] = new Uri(root).AbsoluteUri,
                ["capabilities"] = new JsonObject(),
            });
            var capabilities = init["result"]!["capabilities"]!.AsObject();
            Assert.True(capabilities.ContainsKey("hoverProvider"));
            Assert.True(capabilities.ContainsKey("completionProvider"));
            var completionCapability = capabilities["completionProvider"]!.AsObject();
            var completionTriggers = completionCapability["triggerCharacters"]!.AsArray()
                .Select(t => t!.GetValue<string>()).ToList();
            Assert.Contains(".", completionTriggers);
            Assert.Contains(":", completionTriggers);
            Assert.True(capabilities.ContainsKey("definitionProvider"));
            Assert.True(capabilities.ContainsKey("referencesProvider"));
            Assert.True(capabilities.ContainsKey("renameProvider"));
            Assert.True(capabilities.ContainsKey("signatureHelpProvider"));
            var signatureCapability = capabilities["signatureHelpProvider"]!.AsObject();
            var signatureTriggers = signatureCapability["triggerCharacters"]!.AsArray()
                .Select(t => t!.GetValue<string>()).ToList();
            Assert.Contains("(", signatureTriggers);
            Assert.Contains(",", signatureTriggers);
            Assert.True(capabilities.ContainsKey("documentSymbolProvider"));
            Assert.True(capabilities.ContainsKey("documentFormattingProvider"));
            Assert.True(capabilities.ContainsKey("semanticTokensProvider"));

            client.Notify("initialized", new JsonObject());
            client.Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = uri,
                    ["languageId"] = "veyra",
                    ["version"] = 1,
                    ["text"] = text,
                },
            });
            var diagnostics = client.WaitForNotification("textDocument/publishDiagnostics", "main.vey");
            Assert.NotNull(diagnostics);
            Assert.Equal(1, diagnostics!["params"]!["version"]!.GetValue<int>());
            Assert.Empty(diagnostics["params"]!["diagnostics"]!.AsArray());

            var hover = client.Request("textDocument/hover", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
                ["position"] = new JsonObject { ["line"] = 5, ["character"] = 9 },
            });
            var hoverText = hover["result"]!["contents"]!["value"]!.GetValue<string>();
            Assert.Contains("fn add(a: int, b: int) -> int", hoverText);

            var completion = client.Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
                ["position"] = new JsonObject { ["line"] = 6, ["character"] = 4 },
            });
            Assert.NotNull(completion["result"]!["items"]);

            // Change the document to broken code and verify that fresh diagnostics arrive with the new version.
            client.Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 2 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text + "\nfn broken(\n" }),
            });
            var brokenDiagnostics = client.WaitForNotification("textDocument/publishDiagnostics", "main.vey");
            Assert.NotNull(brokenDiagnostics);
            Assert.Equal(2, brokenDiagnostics!["params"]!["version"]!.GetValue<int>());
            Assert.NotEmpty(brokenDiagnostics["params"]!["diagnostics"]!.AsArray());

            // Multiple requests after errors still work.
            var symbols = client.Request("textDocument/documentSymbol", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
            });
            Assert.NotNull(symbols["result"]);

            var semantic = client.Request("textDocument/semanticTokens/full", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
            });
            Assert.True(semantic["result"]!["data"]!.AsArray().Count > 0);

            var rename = client.Request("textDocument/rename", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
                ["position"] = new JsonObject { ["line"] = 5, ["character"] = 9 },
                ["newName"] = "sum",
            });
            Assert.NotNull(rename["result"]!["changes"]);

            var format = client.Request("textDocument/formatting", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
                ["options"] = new JsonObject { ["tabSize"] = 4, ["insertSpaces"] = true },
            });
            Assert.NotNull(format["result"]);

            var shutdown = client.Request("shutdown", null);
            Assert.True(shutdown.ContainsKey("result"));
            client.Notify("exit", null);
            Assert.True(client.WaitForNotification("nonexistent", null, 200) is null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void JsonRpcHandlesMultipleDocumentsAndClose()
    {
        var root = NewTempProject();
        try
        {
            var utilPath = Path.Combine(root, "src", "util.vey");
            var mainPath = Path.Combine(root, "src", "main.vey");
            var utilText = "public fn helper(x: int) -> int {\n    return x * 2\n}\n";
            var mainText = "import \"util.vey\"\n\nfn main() {\n    print(helper(4))\n}\n";
            File.WriteAllText(utilPath, utilText);
            File.WriteAllText(mainPath, mainText);
            var mainUri = new Uri(mainPath).AbsoluteUri;
            var utilUri = new Uri(utilPath).AbsoluteUri;
            using var client = new RpcClient(LocateServerDll());
            client.Request("initialize", new JsonObject { ["processId"] = null, ["rootUri"] = new Uri(root).AbsoluteUri, ["capabilities"] = new JsonObject() });
            client.Notify("initialized", new JsonObject());
            client.Notify("textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = mainUri, ["languageId"] = "veyra", ["version"] = 1, ["text"] = mainText } });
            client.Notify("textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = utilUri, ["languageId"] = "veyra", ["version"] = 1, ["text"] = utilText } });
            client.WaitForNotification("textDocument/publishDiagnostics", "main.vey");
            client.WaitForNotification("textDocument/publishDiagnostics", "util.vey");

            var definition = client.Request("textDocument/definition", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = new JsonObject { ["line"] = 3, ["character"] = 11 },
            });
            var location = definition["result"]!.AsArray()[0]!;
            Assert.EndsWith("util.vey", Uri.UnescapeDataString(location["uri"]!.GetValue<string>()));

            var references = client.Request("textDocument/references", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = new JsonObject { ["line"] = 3, ["character"] = 11 },
                ["context"] = new JsonObject { ["includeDeclaration"] = true },
            });
            Assert.Equal(2, references["result"]!.AsArray().Count);

            client.Notify("textDocument/didClose", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = utilUri } });
            var closed = client.WaitForNotification("textDocument/publishDiagnostics", "util.vey");
            Assert.NotNull(closed);
            Assert.Empty(closed!["params"]!["diagnostics"]!.AsArray());
            client.Request("shutdown", null);
            client.Notify("exit", null);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void StandaloneVeyraLspCommandUsesSharedServerAndProtocol()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "namespace Demo {\n    public fn hi() -> string { return \"hi\" }\n}\nusing Demo\nusing std.math\nfn main() {\n    print(hi())\n    print(clamp(2, 0, 1))\n}\nmain()\n";
            File.WriteAllText(path, text);
            var uri = new Uri(path).AbsoluteUri;
            using var client = new RpcClient(LocateCliDll(), "lsp", "--stdio");

            // Malformed JSON must return a JSON-RPC parse error and keep the server alive.
            client.SendRaw("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"");
            var parseError = client.Read(8000);
            Assert.NotNull(parseError);
            Assert.Equal(-32700, parseError!["error"]!["code"]!.GetValue<int>());

            var init = client.Request("initialize", new JsonObject
            {
                ["processId"] = null,
                ["rootUri"] = new Uri(root).AbsoluteUri,
                ["capabilities"] = new JsonObject(),
            });
            Assert.Equal("Veyra Language Server", init["result"]!["serverInfo"]!["name"]!.GetValue<string>());
            Assert.Equal(Veyra.Cli.Program.Version, init["result"]!["serverInfo"]!["version"]!.GetValue<string>());
            client.Notify("initialized", new JsonObject());
            client.Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = uri,
                    ["languageId"] = "veyra",
                    ["version"] = 1,
                    ["text"] = text,
                },
            });
            var diagnostics = client.WaitForNotification("textDocument/publishDiagnostics", "main.vey");
            Assert.NotNull(diagnostics);
            Assert.Empty(diagnostics!["params"]!["diagnostics"]!.AsArray());
            var stderr = client.StderrText;
            Assert.Contains("[veyra-lsp] startup version=" + Veyra.Cli.Program.Version, stderr);
            Assert.Contains("executable=", stderr);
            Assert.Contains("workspace root='" + root + "'", stderr);
            Assert.Contains("manifest='" + Path.Combine(root, "veyra.toml") + "' found=True", stderr);
            Assert.Contains("target framework='net10.0'", stderr);
            Assert.Contains("restore status: not required", stderr);
            Assert.Contains("resolved project references: 0", stderr);
            Assert.Contains("nuget assets='" + Path.Combine(root, "obj", "project.assets.json") + "'", stderr);

            // Completion integrates using directives: namespace and standard module suggestions.
            var completion = client.Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri },
                ["position"] = new JsonObject { ["line"] = 3, ["character"] = 6 },
            });
            var labels = completion["result"]!["items"]!.AsArray().Select(i => i!["label"]!.GetValue<string>()).ToList();
            Assert.Contains("std.math", labels);
            Assert.Contains("Demo", labels);

            var unknown = client.Request("veyra/unknown", new JsonObject());
            Assert.Equal(-32601, unknown["error"]!["code"]!.GetValue<int>());

            var shutdown = client.Request("shutdown", null);
            Assert.True(shutdown.ContainsKey("result"));
            client.Notify("exit", null);
            Assert.Equal(0, client.WaitForExit());
        }
        finally { Directory.Delete(root, true); }
    }

    private static string? FindRaylibPackage()
    {
        var candidates = new List<string>();
        var fromEnvironment = Environment.GetEnvironmentVariable("VEYRA_RAYLIB_NUPKG");
        if (!string.IsNullOrWhiteSpace(fromEnvironment)) candidates.Add(fromEnvironment!);
        candidates.Add(Path.Combine(Path.GetTempPath(), "nuget", "Raylib-cs.8.1.0.nupkg"));
        candidates.Add(Path.Combine(Path.GetTempPath(), "nugetsrc", "Raylib-cs.8.1.0.nupkg"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static (int ExitCode, string Out, string Err) RunCli(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = Veyra.Cli.Program.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void CompletionHandlesUsingDirectivesDotNetNamespacesAliasesAndMemberDots()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "using System.Numerics\n" +
                "using System.Text\n" +
                "using N = System.Numerics\n" +
                "using m = std.math\n\n" +
                "fn add(a: int, b: int) -> int { return a + b }\n\n" +
                "fn main() {\n" +
                "    v = Vector2(1, 2)\n" +
                "    x = v.X\n" +
                "    sb = StringBuilder()\n" +
                "    sb.Append(\"x\")\n" +
                "    n = N.Vector2(0, 0)\n" +
                "    q = System.Text.StringBuilder()\n" +
                "    print(add(1, 2) + x + sb.Length + n.X + q.Length)\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            // Completion after a using/import keyword includes .NET namespaces, std modules and aliases.
            var usingLabels = Labels(features.Complete(path, OffsetOf(text, "using System.Numerics", "using ".Length)));
            Assert.Contains("System.Numerics", usingLabels);
            Assert.Contains("System.Text", usingLabels);
            Assert.Contains("std.math", usingLabels);
            Assert.Contains("N", usingLabels);
            Assert.Contains("m", usingLabels);

            // Imported .NET types are suggested by prefix.
            var vectorLabels = Labels(features.Complete(path, OffsetOf(text, "Vector2(1, 2)", "Vector".Length)));
            Assert.Contains("Vector2", vectorLabels);

            // External .NET members are suggested after a member-access dot and filtered by prefix.
            var memberLabels = Labels(features.Complete(path, OffsetOf(text, "v.X", "v.".Length)));
            Assert.Contains("X", memberLabels);
            Assert.Contains("Y", memberLabels);
            var prefixLabels = Labels(features.Complete(path, OffsetOf(text, "v.X", "v.X".Length)));
            Assert.Contains("X", prefixLabels);
            Assert.DoesNotContain("Y", prefixLabels);
            Assert.Contains("Append", Labels(features.Complete(path, OffsetOf(text, "sb.Append", "sb.".Length))));

            // Namespace aliases and fully qualified .NET namespaces list their types after a dot.
            Assert.Contains("Vector2", Labels(features.Complete(path, OffsetOf(text, "N.Vector2", "N.".Length))));
            Assert.Contains("StringBuilder", Labels(features.Complete(path, OffsetOf(text, "System.Text.StringBuilder", "System.Text.".Length))));

            // Partial using directives complete namespace segments and alias targets.
            var partial = "using System.\nfn main() {\n}\n";
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = partial } }, 2);
            workspace.Invalidate();
            var partialLabels = Labels(features.Complete(path, OffsetOf(partial, "using System.", "using System.".Length)));
            Assert.Contains("Numerics", partialLabels);
            Assert.Contains("Text", partialLabels);
            var aliasPartial = "using N = System.\nfn main() {\n}\n";
            workspace.Change(new Uri(path).AbsoluteUri, path, new[] { new JsonContentChange { Text = aliasPartial } }, 3);
            workspace.Invalidate();
            Assert.Contains("Numerics", Labels(features.Complete(path, OffsetOf(aliasPartial, "using N = System.", "using N = System.".Length))));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void HoverShowsLocalsFunctionsAndImportedDotNetTypesAndMembers()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "using System.Numerics\n" +
                "fn add(a: int, b: int) -> int {\n" +
                "    return a + b\n" +
                "}\n" +
                "fn main() {\n" +
                "    player = Vector2(640, 360)\n" +
                "    n = add(1, 2)\n" +
                "    print(player.X + n)\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            var localHover = HoverText(features.Hover(path, OffsetOf(text, "player = Vector2", 1)));
            Assert.Contains("player: Vector2", localHover);
            Assert.Contains("Kind: local variable", localHover);
            var parameterHover = HoverText(features.Hover(path, OffsetOf(text, "return a + b", "return ".Length)));
            Assert.Contains("a: int", parameterHover);
            Assert.Contains("Kind: parameter", parameterHover);
            var functionHover = HoverText(features.Hover(path, OffsetOf(text, "add(a: int", 1)));
            Assert.Contains("fn add(a: int, b: int) -> int", functionHover);
            Assert.Contains("Kind: function", functionHover);
            var typeHover = HoverText(features.Hover(path, OffsetOf(text, "Vector2(640", 1)));
            Assert.Contains("struct Vector2", typeHover);
            Assert.Contains("Kind: .NET struct", typeHover);
            Assert.Contains("Namespace: System.Numerics", typeHover);
            Assert.Contains("Vector2(x: float, y: float)", typeHover);
            var memberHover = HoverText(features.Hover(path, OffsetOf(text, "player.X", "player.".Length + 1)));
            Assert.Contains("field X: float", memberHover);
            Assert.Contains("Kind: .NET field", memberHover);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RaylibCompletionAndHoverUseRealMetadataAndXmlDocumentation()
    {
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-raylib-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Directory.SetCurrentDirectory(root);
            Assert.Equal(0, RunCli("new", "raydemo").ExitCode);
            var project = Path.Combine(root, "raydemo");
            Directory.SetCurrentDirectory(project);
            var sourceDirectory = Path.Combine(root, "nuget-source");
            Directory.CreateDirectory(sourceDirectory);
            File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);
            File.AppendAllText(Path.Combine(project, "veyra.toml"),
                $"\n[packages]\nlocal = \"{sourceDirectory.Replace("\\", "\\\\")}\"\n");
            var add = RunCli("add", "Raylib-cs@8.1.0");
            Assert.True(add.ExitCode == 0, add.Err);

            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "using Raylib_cs\n" +
                "using System.Numerics\n\n" +
                "fn main() {\n" +
                "    InitWindow(1280, 720, \"Test\")\n" +
                "    SetTargetFPS(60)\n" +
                "    player = Vector2(640, 360)\n" +
                "    if (IsKeyDown(KeyboardKey.W)) {\n" +
                "        player.Y -= 1.0\n" +
                "        ClearBackground(Color.DarkBlue)\n" +
                "        DrawCircleV(player, 20, Color(230, 230, 250))\n" +
                "    }\n" +
                "    CloseWindow()\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            Assert.DoesNotContain(features.DiagnosticsFor(path), d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1);

            // Raylib-cs static API completion from real metadata.
            var setLabels = Labels(features.Complete(path, OffsetOf(text, "SetTargetFPS(60)", "Set".Length)));
            Assert.Contains("SetTargetFPS", setLabels);
            Assert.DoesNotContain("SetWindowSize", Labels(features.Complete(path, OffsetOf(text, "SetTargetFPS(60)", "SetTarget".Length))));
            // Raylib-cs enum and struct member completion after a dot.
            Assert.Contains("W", Labels(features.Complete(path, OffsetOf(text, "KeyboardKey.W", "KeyboardKey.".Length))));
            Assert.Contains("DarkBlue", Labels(features.Complete(path, OffsetOf(text, "Color.DarkBlue", "Color.".Length))));
            // Namespace completion from the using directive includes Raylib_cs.
            Assert.Contains("Raylib_cs", Labels(features.Complete(path, OffsetOf(text, "using Raylib_cs", "using ".Length))));

            // Hover uses real method signatures, parameter names and XML documentation.
            var initHover = HoverText(features.Hover(path, OffsetOf(text, "InitWindow", 1)));
            Assert.Contains("static fn InitWindow(width: int, height: int, title: string) -> void", initHover);
            Assert.Contains("Kind: .NET static method", initHover);
            Assert.Contains("Declaring type: Raylib", initHover);
            Assert.Contains("Initialize window and OpenGL context", initHover);
            var fpsHover = HoverText(features.Hover(path, OffsetOf(text, "SetTargetFPS", 1)));
            Assert.Contains("SetTargetFPS(fps: int) -> void", fpsHover);
            Assert.Contains("Set target FPS", fpsHover);
            var enumHover = HoverText(features.Hover(path, OffsetOf(text, "KeyboardKey.W", "KeyboardKey.".Length + 1)));
            Assert.Contains("enum member KeyboardKey.W", enumHover);
            Assert.Contains("Kind: .NET enum member", enumHover);
            var colorHover = HoverText(features.Hover(path, OffsetOf(text, "Color.DarkBlue", "Color.".Length + 1)));
            Assert.Contains("static field DarkBlue: Color", colorHover);
            Assert.Contains("Kind: .NET static field", colorHover);
            var yHover = HoverText(features.Hover(path, OffsetOf(text, "player.Y", "player.".Length + 1)));
            Assert.Contains("field Y: float", yHover);
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    private static string BuildFixtureDll(string directory, string assemblyName, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var references = new List<MetadataReference>();
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa!.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try { references.Add(MetadataReference.CreateFromFile(path)); }
                catch { /* skip non-managed host files */ }
            }
        }
        if (references.Count == 0)
            references.Add(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            assemblyName,
            new[] { tree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var dllPath = Path.Combine(directory, assemblyName + ".dll");
        var emit = compilation.Emit(dllPath);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)));
        return dllPath;
    }

    private static void CreateFixtureNupkg(string sourceDirectory, string id, string version, IEnumerable<(string Name, string Path)> assemblies,
        params (string Id, string Version)[] dependencies)
    {
        Directory.CreateDirectory(sourceDirectory);
        var nupkgPath = Path.Combine(sourceDirectory, $"{id}.{version}.nupkg");
        if (File.Exists(nupkgPath)) File.Delete(nupkgPath);
        using var archive = ZipFile.Open(nupkgPath, ZipArchiveMode.Create);
        var dependencyXml = dependencies.Length == 0
            ? ""
            : "<dependencies><group targetFramework=\"net10.0\">" +
              string.Concat(dependencies.Select(d => $"<dependency id=\"{d.Id}\" version=\"{d.Version}\" />")) +
              "</group></dependencies>";
        var nuspec = "<?xml version=\"1.0\"?>\n" +
                     "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">" +
                     $"<metadata><id>{id}</id><version>{version}</version><authors>Veyra Tests</authors><description>Fixture package</description>{dependencyXml}</metadata>" +
                     "</package>";
        using (var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open()))
            writer.Write(nuspec);
        foreach (var (name, path) in assemblies)
        {
            var entry = archive.CreateEntry($"lib/net10.0/{name}.dll");
            using var output = entry.Open();
            using var input = File.OpenRead(path);
            input.CopyTo(output);
        }
    }

    private static void CreateRawFixtureNupkg(string sourceDirectory, string id, string version, IEnumerable<(string Entry, string Path)> files)
    {
        Directory.CreateDirectory(sourceDirectory);
        var nupkgPath = Path.Combine(sourceDirectory, $"{id}.{version}.nupkg");
        if (File.Exists(nupkgPath)) File.Delete(nupkgPath);
        using var archive = ZipFile.Open(nupkgPath, ZipArchiveMode.Create);
        var nuspec = "<?xml version=\"1.0\"?>\n" +
                     "<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\">" +
                     $"<metadata><id>{id}</id><version>{version}</version><authors>Veyra Tests</authors><description>Fixture package</description></metadata>" +
                     "</package>";
        using (var writer = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open()))
            writer.Write(nuspec);
        foreach (var (entryName, filePath) in files)
        {
            var entry = archive.CreateEntry(entryName);
            using var output = entry.Open();
            using var input = File.OpenRead(filePath);
            input.CopyTo(output);
        }
    }

    private static string WritePackageManifest(string project, string dependencies, string sourceDirectory, string targetFramework = "net10.0")
    {
        var manifest =
            "[project]\nname = \"pkgdemo\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
            "[language]\nprofile = \"Default\"\n\n" +
            "[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n" +
            "[dotnet]\ntarget_framework = \"" + targetFramework + "\"\n\n" +
            "[compiler]\nformat_version = 1\n\n" +
            "[dependencies]\n" + dependencies + "\n" +
            "[packages]\nlocal = \"" + sourceDirectory.Replace("\\", "\\\\") + "\"\n";
        File.WriteAllText(Path.Combine(project, "veyra.toml"), manifest);
        return manifest;
    }

    [Fact]
    public void VscodeManifestEnablesAutomaticCompletionForVeyraDocuments()
    {
        var root = LocateRepoRoot();
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "editors", "vscode", "package.json")))!.AsObject();
        var contributes = manifest["contributes"]!.AsObject();
        var language = contributes["languages"]!.AsArray()
            .First(l => l!["id"]!.GetValue<string>() == "veyra")!.AsObject();
        Assert.Contains(".vey", language["extensions"]!.AsArray().Select(e => e!.GetValue<string>()));
        var defaults = contributes["configurationDefaults"]!.AsObject()["[veyra]"]!.AsObject();
        var quickSuggestions = defaults["editor.quickSuggestions"]!.AsObject();
        Assert.Equal("on", quickSuggestions["other"]!.GetValue<string>());
        Assert.Equal("off", quickSuggestions["comments"]!.GetValue<string>());
        Assert.Equal("off", quickSuggestions["strings"]!.GetValue<string>());
        Assert.True(defaults["editor.suggestOnTriggerCharacters"]!.GetValue<bool>());

        var languageConfig = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "editors", "vscode", "language-configuration.json")))!.AsObject();
        Assert.Equal("[A-Za-z_][A-Za-z0-9_]*", languageConfig["wordPattern"]!.GetValue<string>());
    }

    [Fact]
    public void FileUriLocalPathNormalizesVscodeEncodedWindowsDrive()
    {
        Assert.Equal("c:/Users/pshel/Veyra/MyApp/src/main.vey",
            LspServer.NormalizeFileUriLocalPath("/c:/Users/pshel/Veyra/MyApp/src/main.vey", windows: true));
        Assert.Equal("C:\\Users\\pshel\\Veyra\\MyApp",
            LspServer.NormalizeFileUriLocalPath("\\C:\\Users\\pshel\\Veyra\\MyApp", windows: true));
        Assert.Equal("/c:/Users/pshel/Veyra/MyApp/src/main.vey",
            LspServer.NormalizeFileUriLocalPath("/c:/Users/pshel/Veyra/MyApp/src/main.vey", windows: false));
        Assert.Equal(@"\\server\share\file.vey",
            LspServer.NormalizeFileUriLocalPath(@"\\server\share\file.vey", windows: true));
        Assert.Equal("c:\\Users\\pshel\\Veyra\\MyApp",
            LspServer.NormalizeFileUriLocalPath("c:\\Users\\pshel\\Veyra\\MyApp", windows: true));
    }

    [Fact]
    public void ProjectLocalPackageFolderWithLockAndAssetsResolvesGenericDependency()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-localpkg-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "MyApp");
        var fixtureDirectory = Path.Combine(root, "fixtures");
        var packageRoot = Path.Combine(project, "vendor-packages");
        var packageDir = Path.Combine(packageRoot, "localprobe", "1.0.0");
        var libDir = Path.Combine(packageDir, "lib", "net10.0");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(Path.Combine(project, "obj"));
        Directory.CreateDirectory(fixtureDirectory);
        Directory.CreateDirectory(libDir);
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalNuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            var dll = BuildFixtureDll(fixtureDirectory, "LocalProbe", """
                namespace LocalProbe
                {
                    public class Widget
                    {
                        public int Value;
                        public Widget(int value) { Value = value; }
                        public static Widget Create(int value) => new Widget(value);
                    }
                    public static class LocalApi
                    {
                        public static int Answer() => 42;
                        public static string Name = "probe";
                    }
                }
                """);
            var localDll = Path.Combine(libDir, "LocalProbe.dll");
            File.Copy(dll, localDll);
            Environment.SetEnvironmentVariable("VEYRA_HOME", Path.Combine(root, "home"));
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(root, "empty-global-packages"));
            Directory.SetCurrentDirectory(root);

            File.WriteAllText(Path.Combine(project, "veyra.toml"),
                "[project]\nname = \"MyApp\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
                "[dotnet]\ntarget_framework = \"net10.0\"\n\n" +
                "[dependencies]\n\"Local.Probe\" = \"*\"\n");

            var lockFile = new PackageLock
            {
                Version = 1,
                TargetFramework = "net10.0",
                DirectDependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Local.Probe"] = "*" },
                Packages = new Dictionary<string, PackageLockEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Local.Probe"] = new PackageLockEntry
                    {
                        Version = "1.0.0",
                        Assemblies = new List<string> { "vendor-packages/localprobe/1.0.0/lib/net10.0/LocalProbe.dll" },
                    },
                },
            };
            PackageManager.SaveLock(project, lockFile);

            var assets = new Dictionary<string, object>
            {
                ["version"] = 3,
                ["targets"] = new Dictionary<string, object>
                {
                    ["net10.0"] = new Dictionary<string, object>
                    {
                        ["Local.Probe/1.0.0"] = new Dictionary<string, object>
                        {
                            ["type"] = "package",
                            ["compile"] = new Dictionary<string, object>
                            {
                                ["lib/net10.0/LocalProbe.dll"] = new Dictionary<string, object>(),
                            },
                            ["runtime"] = new Dictionary<string, object>
                            {
                                ["lib/net10.0/LocalProbe.dll"] = new Dictionary<string, object>(),
                            },
                        },
                    },
                },
                ["libraries"] = new Dictionary<string, object>
                {
                    ["Local.Probe/1.0.0"] = new Dictionary<string, object>
                    {
                        ["type"] = "package",
                        ["path"] = "localprobe/1.0.0",
                    },
                },
                ["projectFileDependencyGroups"] = new Dictionary<string, object>
                {
                    ["net10.0"] = new[] { "Local.Probe >= *" },
                },
                ["packageFolders"] = new Dictionary<string, object>
                {
                    [packageRoot + Path.DirectorySeparatorChar] = new Dictionary<string, object>(),
                },
                ["project"] = new Dictionary<string, object>
                {
                    ["frameworks"] = new Dictionary<string, object>
                    {
                        ["net10.0"] = new Dictionary<string, object>
                        {
                            ["dependencies"] = new Dictionary<string, object>
                            {
                                ["Local.Probe"] = new Dictionary<string, object>
                                {
                                    ["target"] = "Package",
                                    ["version"] = "[*, )",
                                },
                            },
                        },
                    },
                },
            };
            File.WriteAllText(Path.Combine(project, "obj", "project.assets.json"),
                JsonSerializer.Serialize(assets, new JsonSerializerOptions { WriteIndented = true }) + "\n");

            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "using LocalProbe\n" +
                "import LocalProbe\n" +
                "fn main() {\n" +
                "    w = Widget(2)\n" +
                "    print(LocalApi.Answer())\n" +
                "    print(w.Value)\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(path, text);
            var log = new StringWriter();
            var workspace = new VeyraWorkspace(log);
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var features = new LanguageFeatures(workspace);
            var errors = features.DiagnosticsFor(path).Where(d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1).ToList();
            Assert.True(errors.Count == 0, "Local package fixture produced LSP errors: " +
                string.Join(" | ", errors.Select(d => JsonSerializer.Serialize(d, JsonRpcConnection.JsonOptions))));
            var snapshot = workspace.GetSnapshot(path);
            Assert.Contains(snapshot.DependencyReferences, r =>
                r.Replace('\\', '/').EndsWith("vendor-packages/localprobe/1.0.0/lib/net10.0/LocalProbe.dll", StringComparison.Ordinal));
            Assert.DoesNotContain(snapshot.ConfigurationDiagnostics, d => d.Severity == Veyra.Core.Diagnostics.DiagnosticSeverity.Error);

            var logText = log.ToString();
            Assert.Contains("target framework: net10.0", logText);
            Assert.Contains("lock file: " + Path.Combine(project, "veyra.lock.json") + " (found)", logText);
            Assert.Contains("nuget assets: " + Path.Combine(project, "obj", "project.assets.json") + " (found)", logText);
            Assert.Contains("package folders: " + packageRoot, logText);
            Assert.Contains("assets target: net10.0", logText);
            Assert.Contains("reference source: project.assets.json", logText);
            Assert.Contains("lock assembly: " + localDll + " (exists)", logText);
            Assert.Contains("assets compile assembly: " + localDll + " (exists)", logText);
            Assert.Contains("resolved assembly: LocalProbe.dll -> " + localDll + " (exists)", logText);
            Assert.Contains("metadata assembly: LocalProbe.dll loaded=yes -> " + localDll, logText);
            Assert.Contains("metadata namespaces from LocalProbe.dll: 1 [LocalProbe]", logText);

            var probePath = Path.Combine(project, "src", "probe.vey");
            var probeText =
                "using LocalProbe\n" +
                "import LocalProbe\n" +
                "fn probe() {\n" +
                "    w = Widget(2)\n" +
                "    w.\n" +
                "    Widget.\n" +
                "    LocalProbe.Widget.\n" +
                "    LocalApi.\n" +
                "    Wid\n" +
                "}\n";
            File.WriteAllText(probePath, probeText);
            workspace.Open(new Uri(probePath).AbsoluteUri, probePath, probeText, 2);
            Assert.Contains("Value", Labels(features.Complete(probePath, OffsetOf(probeText, "    w.\n", "    w.".Length))));
            Assert.Contains("Create", Labels(features.Complete(probePath, OffsetOf(probeText, "    Widget.\n", "    Widget.".Length))));
            Assert.Contains("Create", Labels(features.Complete(probePath, OffsetOf(probeText, "    LocalProbe.Widget.\n", "    LocalProbe.Widget.".Length))));
            Assert.Contains("Answer", Labels(features.Complete(probePath, OffsetOf(probeText, "    LocalApi.\n", "    LocalApi.".Length))));
            Assert.Contains("Widget", Labels(features.Complete(probePath, OffsetOf(probeText, "    Wid\n", "    Wid".Length))));
            Assert.False(Directory.Exists(Path.Combine(root, "empty-global-packages")));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            Environment.SetEnvironmentVariable("NUGET_PACKAGES", originalNuget);
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void BuiltInDotNetMetadataCompletionContinuesWithoutPackages()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text =
                "using System.Numerics\n" +
                "fn main() {\n" +
                "    player = Vector2(1, 2)\n" +
                "    player.\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            var memberLabels = Labels(features.Complete(path, OffsetOf(text, "player.", "player.".Length)));
            Assert.Contains("X", memberLabels);
            Assert.Contains("Y", memberLabels);
            var typeLabels = Labels(features.Complete(path, OffsetOf(text, "Vector2(1, 2)", "Vector".Length)));
            Assert.Contains("Vector2", typeLabels);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NuGetPackagesResolveTransitiveReferencesFullyQualifiedNamesAndImport()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-packages-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "pkgdemo");
        var sourceDirectory = Path.Combine(root, "nuget-source");
        var fixtureDirectory = Path.Combine(root, "fixtures");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(fixtureDirectory);
        try
        {
            var alphaDll = BuildFixtureDll(fixtureDirectory, "Fixture.Alpha", """
                namespace FixtureAlpha
                {
                    public class AlphaWidget
                    {
                        public int Value { get; set; }
                        public AlphaWidget(int value) { Value = value; }
                        public int Double() => Value * 2;
                        public static AlphaWidget Create(int value) => new AlphaWidget(value);
                    }
                }
                """);
            var betaDll = BuildFixtureDll(fixtureDirectory, "Fixture.Beta", """
                namespace FixtureBeta
                {
                    public static class BetaTool
                    {
                        public static string Kind = "beta";
                        public static string Ping() => "pong";
                    }
                }
                """);
            CreateFixtureNupkg(sourceDirectory, "Fixture.Beta", "2.1.0", new[] { ("Fixture.Beta", betaDll) });
            CreateFixtureNupkg(sourceDirectory, "Fixture.Alpha", "1.4.0", new[] { ("Fixture.Alpha", alphaDll) }, ("Fixture.Beta", "2.1.0"));
            WritePackageManifest(project, "\"Fixture.Alpha\" = \"1.4.0\"", sourceDirectory);

            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "import FixtureAlpha\n" +
                "import FixtureBeta\n\n" +
                "fn main() {\n" +
                "    w = AlphaWidget(3)\n" +
                "    w.\n" +
                "    AlphaWidget.\n" +
                "    FixtureAlpha.AlphaWidget.\n" +
                "    BetaTool.Ping()\n" +
                "    FixtureBeta.BetaTool.\n" +
                "    Create(4)\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            var instanceLabels = Labels(features.Complete(path, OffsetOf(text, "w.", "w.".Length)));
            Assert.Contains("Value", instanceLabels);
            Assert.Contains("Double", instanceLabels);
            Assert.Contains("Create", Labels(features.Complete(path, OffsetOf(text, "AlphaWidget.\n", "AlphaWidget.".Length))));
            Assert.Contains("Create", Labels(features.Complete(path, OffsetOf(text, "FixtureAlpha.AlphaWidget.\n", "FixtureAlpha.AlphaWidget.".Length))));
            Assert.Contains("Ping", Labels(features.Complete(path, OffsetOf(text, "FixtureBeta.BetaTool.\n", "FixtureBeta.BetaTool.".Length))));
            Assert.Contains("Kind", Labels(features.Complete(path, OffsetOf(text, "FixtureBeta.BetaTool.\n", "FixtureBeta.BetaTool.".Length))));
            // import-based static completion (Create is a static member of FixtureAlpha.AlphaWidget).
            Assert.Contains("Create", Labels(features.Complete(path, OffsetOf(text, "Create(4)", "Cre".Length))));
            Assert.Contains("static fn Create", HoverText(features.Hover(path, OffsetOf(text, "Create(4)", 1))));
            Assert.DoesNotContain(workspace.GetSnapshot(path).ConfigurationDiagnostics, d => d.Code.StartsWith("VEY54", StringComparison.Ordinal));

            var lockFile = PackageManager.LoadLock(project);
            Assert.NotNull(lockFile);
            Assert.Contains("Fixture.Alpha", lockFile!.Packages.Keys);
            Assert.Contains("Fixture.Beta", lockFile.Packages.Keys);
            var snapshot = workspace.GetSnapshot(path);
            Assert.Contains(snapshot.DependencyReferences, r => r.EndsWith("Fixture.Beta.dll", StringComparison.Ordinal));

            // Remove dependencies from veyra.toml and add a different one; the LSP snapshot must refresh.
            WritePackageManifest(project, "\"Fixture.Beta\" = \"2.1.0\"", sourceDirectory);
            var refreshedLabels = Labels(features.Complete(path, OffsetOf(text, "FixtureBeta.BetaTool.\n", "FixtureBeta.BetaTool.".Length)));
            Assert.Contains("Ping", refreshedLabels);
            var afterRemoval = workspace.GetSnapshot(path);
            Assert.Contains(afterRemoval.DependencyReferences, r => r.EndsWith("Fixture.Beta.dll", StringComparison.Ordinal));
            Assert.DoesNotContain(afterRemoval.DependencyReferences, r => r.EndsWith("Fixture.Alpha.dll", StringComparison.Ordinal));
        }
        finally { try { Directory.Delete(root, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void RaylibImportFullyQualifiedNamesHoverAndSignatureHelpUseRealMetadata()
    {
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-raylib-import-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "raydemo");
        var sourceDirectory = Path.Combine(root, "nuget-source");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(sourceDirectory);
        File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);
        try
        {
            WritePackageManifest(project, "\"Raylib-cs\" = \"8.1.0\"", sourceDirectory);
            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "import Raylib_cs\n" +
                "import System.Numerics\n\n" +
                "fn main() {\n" +
                "    InitWindow(1280, 720, \"Veyra\")\n" +
                "    player = Vector2(640, 360)\n" +
                "    DrawCircleV(player, 20, Color.White)\n" +
                "    Raylib.\n" +
                "    Raylib_cs.Raylib.\n" +
                "    Color.\n" +
                "    player.\n" +
                "    CloseWindow()\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            var rayNamespaceLabels = Labels(features.Complete(path, OffsetOf(text, "Raylib.\n", "Raylib.".Length)));
            Assert.Contains("InitWindow", rayNamespaceLabels);
            Assert.Contains("DrawCircleV", rayNamespaceLabels);
            var qualifiedLabels = Labels(features.Complete(path, OffsetOf(text, "Raylib_cs.Raylib.\n", "Raylib_cs.Raylib.".Length)));
            Assert.Contains("InitWindow", qualifiedLabels);
            Assert.Contains("DrawCircleV", qualifiedLabels);
            Assert.Contains("White", Labels(features.Complete(path, OffsetOf(text, "Color.\n", "Color.".Length))));
            var playerLabels = Labels(features.Complete(path, OffsetOf(text, "player.\n", "player.".Length)));
            Assert.Contains("X", playerLabels);
            Assert.Contains("Y", playerLabels);
            Assert.Contains("InitWindow", Labels(features.Complete(path, OffsetOf(text, "InitWindow(1280", "Init".Length))));

            var hover = HoverText(features.Hover(path, OffsetOf(text, "InitWindow", 1)));
            Assert.Contains("static fn InitWindow(width: int, height: int, title: string) -> void", hover);
            Assert.Contains("Initialize window and OpenGL context", hover);
            var memberHover = HoverText(features.Hover(path, OffsetOf(text, "Color.White", "Color.".Length + 1)));
            Assert.Contains("static field White: Color", memberHover);

            var signatureOffset = OffsetOf(text, "DrawCircleV(player, 20, Color.White)", "DrawCircleV(player, ".Length);
            var signatureHelp = JsonSerializer.SerializeToNode(features.SignatureHelp(path, signatureOffset), JsonRpcConnection.JsonOptions);
            Assert.NotNull(signatureHelp);
            var signatures = signatureHelp!["signatures"]!.AsArray();
            Assert.NotEmpty(signatures);
            Assert.Contains("DrawCircleV", signatures[0]!["label"]!.GetValue<string>());
            Assert.True(signatures[0]!["parameters"]!.AsArray().Count >= 3);
            Assert.Equal(1, signatureHelp["activeParameter"]!.GetValue<int>());
            Assert.DoesNotContain(workspace.GetSnapshot(path).ConfigurationDiagnostics, d => d.Code.StartsWith("VEY54", StringComparison.Ordinal));
        }
        finally { try { Directory.Delete(root, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void ExternalRestoreAfterFailedResolutionRefreshesLspReferencesAndDiagnostics()
    {
        var nupkg = FindRaylibPackage();
        if (nupkg is null) return;
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-restore-refresh-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "demo");
        var sourceDirectory = Path.Combine(root, "later");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            WritePackageManifest(project, "\"Raylib-cs\" = \"8.1.0\"", sourceDirectory);
            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "import Raylib_cs\n" +
                "fn main() {\n" +
                "    InitWindow(1, 2, \"x\")\n" +
                "    Color.\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            Assert.DoesNotContain("White", Labels(features.Complete(path, OffsetOf(text, "Color.\n", "Color.".Length))));
            var snapshot = workspace.GetSnapshot(path);
            Assert.Contains(snapshot.ConfigurationDiagnostics, d => d.Code == "VEY5402");
            Assert.Contains(snapshot.ConfigurationDiagnostics, d => d.Message.Contains("veyra restore"));
            Assert.Empty(snapshot.DependencyReferences);

            Directory.CreateDirectory(sourceDirectory);
            File.Copy(nupkg, Path.Combine(sourceDirectory, "Raylib-cs.8.1.0.nupkg"), overwrite: true);
            Directory.SetCurrentDirectory(project);
            var restore = RunCli("restore");
            Assert.True(restore.ExitCode == 0, restore.Err);
            Directory.SetCurrentDirectory(originalCwd);
            Assert.True(File.Exists(Path.Combine(project, "veyra.lock.json")));

            // Do not edit or reopen the source document: the snapshot must observe the restored lock/assets.
            Assert.Contains("White", Labels(features.Complete(path, OffsetOf(text, "Color.\n", "Color.".Length))));
            Assert.Contains("Initialize window and OpenGL context", HoverText(features.Hover(path, OffsetOf(text, "InitWindow", 1))));
            var refreshed = workspace.GetSnapshot(path);
            Assert.NotEqual(snapshot.Key, refreshed.Key);
            Assert.Contains(refreshed.DependencyReferences, r => r.EndsWith("Raylib-cs.dll", StringComparison.Ordinal));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PackageSelectionUsesTargetFrameworkAssetsAndRefreshesWhenTargetChanges()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-tfm-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "tfmapp");
        var sourceDirectory = Path.Combine(root, "nuget-source");
        var fixtureDirectory = Path.Combine(root, "fixtures");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(fixtureDirectory);
        try
        {
            var net8Dll = BuildFixtureDll(fixtureDirectory, "TfmProbe", """
                namespace TfmProbe { public static class LegacyOnly { public static int Legacy() => 1; } }
                """);
            var net10Directory = Path.Combine(fixtureDirectory, "net10");
            Directory.CreateDirectory(net10Directory);
            var net10Dll = BuildFixtureDll(net10Directory, "TfmProbe", """
                namespace TfmProbe { public static class ModernOnly { public static int Modern() => 2; } }
                """);
            CreateRawFixtureNupkg(sourceDirectory, "Tfm.Package", "1.0.0", new[]
            {
                ("lib/net8.0/TfmProbe.dll", net8Dll),
                ("lib/net10.0/TfmProbe.dll", net10Dll),
            });
            WritePackageManifest(project, "\"Tfm.Package\" = \"1.0.0\"", sourceDirectory, "net10.0");
            var path = Path.Combine(project, "src", "main.vey");
            var text = "import TfmProbe\nfn main() {\n    ModernOnly.\n}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            Assert.Contains("Modern", Labels(features.Complete(path, OffsetOf(text, "ModernOnly.\n", "ModernOnly.".Length))));
            var net10Snapshot = workspace.GetSnapshot(path);
            Assert.Contains(net10Snapshot.DependencyReferences, r => r.Replace('\\', '/').EndsWith("lib/net10.0/TfmProbe.dll", StringComparison.Ordinal));

            // Change target framework in veyra.toml: the selected asset and snapshot must update.
            WritePackageManifest(project, "\"Tfm.Package\" = \"1.0.0\"", sourceDirectory, "net8.0");
            var net8Text = "import TfmProbe\nfn main() {\n    LegacyOnly.\n}\n";
            File.WriteAllText(path, net8Text);
            workspace.Open(new Uri(path).AbsoluteUri, path, net8Text, 2);
            Assert.Contains("Legacy", Labels(features.Complete(path, OffsetOf(net8Text, "LegacyOnly.\n", "LegacyOnly.".Length))));
            var net8Snapshot = workspace.GetSnapshot(path);
            Assert.Contains(net8Snapshot.DependencyReferences, r => r.Replace('\\', '/').EndsWith("lib/net8.0/TfmProbe.dll", StringComparison.Ordinal));
            Assert.NotEqual(net10Snapshot.Key, net8Snapshot.Key);
        }
        finally { try { Directory.Delete(root, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void MissingPackagePublishesActionableDiagnosticsWithoutBreakingBuiltInCompletion()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-missing-package-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "demo");
        var sourceDirectory = Path.Combine(root, "empty-source");
        var fixtureDirectory = Path.Combine(root, "fixtures");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(fixtureDirectory);
        try
        {
            WritePackageManifest(project, "\"No.Such.Package\" = \"1.0.0\"", sourceDirectory);
            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "using System.Numerics\n" +
                "fn main() {\n" +
                "    player = Vector2(1, 2)\n" +
                "    player.\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);
            Assert.Contains("X", Labels(features.Complete(path, OffsetOf(text, "player.", "player.".Length))));
            var snapshot = workspace.GetSnapshot(path);
            Assert.Contains(snapshot.ConfigurationDiagnostics, d => d.Code == "VEY5402" && d.Message.Contains("No.Such.Package"));
            Assert.Contains(snapshot.ConfigurationDiagnostics, d => d.Message.Contains("veyra restore"));
        }
        finally { try { Directory.Delete(root, true); } catch { /* best effort */ } }
    }

    [Fact]
    public void ProjectAssetsJsonWithoutLockResolvesReferencesAndRefreshesOnAssetsAndTargetChanges()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-assets-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "assetsdemo");
        var sourceDirectory = Path.Combine(root, "empty-source");
        var fixtureDirectory = Path.Combine(root, "fixtures");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(Path.Combine(project, "obj"));
        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(fixtureDirectory);
        var originalHome = Environment.GetEnvironmentVariable("VEYRA_HOME");
        var originalCwd = Directory.GetCurrentDirectory();
        try
        {
            var v1Dll = BuildFixtureDll(fixtureDirectory, "AssetsProbe", """
                namespace AssetsProbe
                {
                    public class Widget
                    {
                        public int Value;
                        public Widget(int value) { Value = value; }
                        public static Widget Create(int value) => new Widget(value);
                    }
                }
                """);
            var v2Directory = Path.Combine(fixtureDirectory, "v2");
            Directory.CreateDirectory(v2Directory);
            var v2Dll = BuildFixtureDll(v2Directory, "AssetsProbe", """
                namespace AssetsProbe
                {
                    public static class RefreshedApi
                    {
                        public static int Ping() => 7;
                    }
                }
                """);
            var net8Directory = Path.Combine(fixtureDirectory, "net8");
            Directory.CreateDirectory(net8Directory);
            var net8Dll = BuildFixtureDll(net8Directory, "OldProbe", """
                namespace AssetsProbe
                {
                    public static class LegacyApi
                    {
                        public static int Legacy() => 1;
                    }
                }
                """);

            var packagesRoot = Path.Combine(root, "global-packages");
            var v1Lib = Path.Combine(packagesRoot, "assetspkg", "1.0.0", "lib", "net10.0");
            var v2Lib = Path.Combine(packagesRoot, "assetspkgv2", "1.0.0", "lib", "net10.0");
            var net8Lib = Path.Combine(packagesRoot, "assetspkg", "1.0.0", "lib", "net8.0");
            Directory.CreateDirectory(v1Lib);
            Directory.CreateDirectory(v2Lib);
            Directory.CreateDirectory(net8Lib);
            File.Copy(v1Dll, Path.Combine(v1Lib, "AssetsProbe.dll"));
            File.Copy(v2Dll, Path.Combine(v2Lib, "AssetsProbe.dll"));
            File.Copy(net8Dll, Path.Combine(net8Lib, "OldProbe.dll"));

            WritePackageManifest(project, "\"Assets.Probe\" = \"1.0.0\"", sourceDirectory);
            var assetsPath = Path.Combine(project, "obj", "project.assets.json");
            void WriteAssets(string net10PackageKey, string net10Compile, int generation)
            {
                var dependency = new Dictionary<string, object>
                {
                    ["Assets.Probe"] = new Dictionary<string, object> { ["target"] = "Package", ["version"] = "1.0.0" },
                };
                object TargetEntry(string compilePath) => new Dictionary<string, object>
                {
                    ["type"] = "package",
                    ["compile"] = new Dictionary<string, object> { [compilePath] = new Dictionary<string, object>() },
                    ["runtime"] = new Dictionary<string, object> { [compilePath] = new Dictionary<string, object>() },
                };
                var document = new Dictionary<string, object>
                {
                    ["version"] = 3,
                    ["targets"] = new Dictionary<string, object>
                    {
                        ["net10.0"] = new Dictionary<string, object> { [net10PackageKey] = TargetEntry(net10Compile) },
                        ["net8.0"] = new Dictionary<string, object> { ["Assets.Probe/1.0.0"] = TargetEntry("lib/net8.0/OldProbe.dll") },
                    },
                    ["libraries"] = new Dictionary<string, object>
                    {
                        ["Assets.Probe/1.0.0"] = new Dictionary<string, object> { ["type"] = "package", ["path"] = "assetspkg/1.0.0" },
                        ["Assets.Probe/2.0.0"] = new Dictionary<string, object> { ["type"] = "package", ["path"] = "assetspkgv2/1.0.0" },
                    },
                    ["projectFileDependencyGroups"] = new Dictionary<string, object>
                    {
                        ["net10.0"] = new[] { "Assets.Probe >= 1.0.0" },
                        ["net8.0"] = new[] { "Assets.Probe >= 1.0.0" },
                    },
                    ["packageFolders"] = new Dictionary<string, object>
                    {
                        [packagesRoot.Replace('\\', '/') + "/"] = new Dictionary<string, object>(),
                    },
                    ["project"] = new Dictionary<string, object>
                    {
                        ["frameworks"] = new Dictionary<string, object>
                        {
                            ["net10.0"] = new Dictionary<string, object> { ["dependencies"] = dependency },
                            ["net8.0"] = new Dictionary<string, object> { ["dependencies"] = dependency },
                        },
                    },
                };
                File.WriteAllText(assetsPath, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }) + "\n");
                File.SetLastWriteTimeUtc(assetsPath, DateTime.UtcNow.AddSeconds(generation));
            }

            WriteAssets("Assets.Probe/1.0.0", "lib/net10.0/AssetsProbe.dll", 1);
            var path = Path.Combine(project, "src", "main.vey");
            var text =
                "using AssetsProbe\n" +
                "import AssetsProbe\n" +
                "fn main() {\n" +
                "    w = Widget(2)\n" +
                "    w.\n" +
                "    Widget.\n" +
                "    AssetsProbe.Widget.\n" +
                "    RefreshedApi.\n" +
                "    LegacyApi.\n" +
                "}\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            workspace.Open(new Uri(path).AbsoluteUri, path, text, 1);

            Assert.False(File.Exists(Path.Combine(project, "veyra.lock.json")));
            var snapshot = workspace.GetSnapshot(path);
            Assert.DoesNotContain(snapshot.ConfigurationDiagnostics, d => d.Severity == Veyra.Core.Diagnostics.DiagnosticSeverity.Error);
            Assert.Contains(snapshot.DependencyReferences, r => r.Replace('\\', '/').EndsWith("assetspkg/1.0.0/lib/net10.0/AssetsProbe.dll", StringComparison.Ordinal));
            Assert.Contains("Value", Labels(features.Complete(path, OffsetOf(text, "w.\n", "w.".Length))));
            Assert.Contains("Create", Labels(features.Complete(path, OffsetOf(text, "Widget.\n", "Widget.".Length))));
            Assert.Contains("Create", Labels(features.Complete(path, OffsetOf(text, "AssetsProbe.Widget.\n", "AssetsProbe.Widget.".Length))));
            Assert.DoesNotContain("Ping", Labels(features.Complete(path, OffsetOf(text, "RefreshedApi.\n", "RefreshedApi.".Length))));

            // Replacing restored assets (as NuGet restore would) must invalidate references without touching the source.
            WriteAssets("Assets.Probe/2.0.0", "lib/net10.0/AssetsProbe.dll", 2);
            var refreshed = workspace.GetSnapshot(path);
            Assert.NotEqual(snapshot.Key, refreshed.Key);
            Assert.Contains(refreshed.DependencyReferences, r => r.Replace('\\', '/').EndsWith("assetspkgv2/1.0.0/lib/net10.0/AssetsProbe.dll", StringComparison.Ordinal));
            Assert.Contains("Ping", Labels(features.Complete(path, OffsetOf(text, "RefreshedApi.\n", "RefreshedApi.".Length))));

            // Switching target framework selects the matching target section from project.assets.json.
            WritePackageManifest(project, "\"Assets.Probe\" = \"1.0.0\"", sourceDirectory, "net8.0");
            var targetSnapshot = workspace.GetSnapshot(path);
            Assert.NotEqual(refreshed.Key, targetSnapshot.Key);
            Assert.Contains(targetSnapshot.DependencyReferences, r => r.Replace('\\', '/').EndsWith("assetspkg/1.0.0/lib/net8.0/OldProbe.dll", StringComparison.Ordinal));
            Assert.Contains("Legacy", Labels(features.Complete(path, OffsetOf(text, "LegacyApi.\n", "LegacyApi.".Length))));
        }
        finally
        {
            Directory.SetCurrentDirectory(originalCwd);
            Environment.SetEnvironmentVariable("VEYRA_HOME", originalHome);
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void WorkspaceResolvesProjectsPerDocumentInMultiProjectLayouts()
    {
        var root = Path.Combine(Path.GetTempPath(), "veyra-lsp-multiroot-" + Guid.NewGuid().ToString("N"));
        var projectA = Path.Combine(root, "alpha");
        var projectB = Path.Combine(root, "beta");
        Directory.CreateDirectory(Path.Combine(projectA, "src"));
        Directory.CreateDirectory(Path.Combine(projectB, "src"));
        var manifest =
            "[project]\nname = \"{0}\"\nversion = \"0.1.0\"\nentry = \"src/main.vey\"\n\n" +
            "[language]\nprofile = \"Default\"\n\n" +
            "[build]\ntarget = \"executable\"\nconfiguration = \"Debug\"\nsources = [\"src\"]\n\n" +
            "[dotnet]\ntarget_framework = \"net10.0\"\n";
        var pathA = Path.Combine(projectA, "src", "main.vey");
        var pathB = Path.Combine(projectB, "src", "main.vey");
        var textA = "fn shared() -> int { return 1 }\nfn main() { print(shared()) }\n";
        var textB = "fn shared() -> string { return \"b\" }\nfn main() { print(shared()) }\n";
        File.WriteAllText(Path.Combine(projectA, "veyra.toml"), string.Format(manifest, "alpha"));
        File.WriteAllText(Path.Combine(projectB, "veyra.toml"), string.Format(manifest, "beta"));
        File.WriteAllText(pathA, textA);
        File.WriteAllText(pathB, textB);
        try
        {
            var workspace = new VeyraWorkspace();
            workspace.SetWorkspaceRoot(root);
            workspace.Open(new Uri(pathA).AbsoluteUri, pathA, textA, 1);
            workspace.Open(new Uri(pathB).AbsoluteUri, pathB, textB, 1);
            var features = new LanguageFeatures(workspace);
            foreach (var path in new[] { pathA, pathB })
            {
                var diagnostics = features.DiagnosticsFor(path);
                Assert.DoesNotContain(diagnostics, d =>
                    JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1);
            }
            var labelsA = Labels(features.Complete(pathA, OffsetOf(textA, "print(shared", "print(".Length)));
            Assert.Contains("shared", labelsA);
            var labelsB = Labels(features.Complete(pathB, OffsetOf(textB, "print(shared", "print(".Length)));
            Assert.Contains("shared", labelsB);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void MissingAndInvalidProjectConfigurationAreHandledWithoutCrashing()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), "veyra-lsp-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(missingRoot, "src"));
        var invalidRoot = NewTempProject("this is not valid veyra toml = [\n");
        try
        {
            var missingPath = Path.Combine(missingRoot, "src", "main.vey");
            var missingText = "fn main() {\n    x = 1\n    print(x)\n}\n";
            File.WriteAllText(missingPath, missingText);
            var (missingWorkspace, missingFeatures) = Open((missingPath, missingText));
            missingWorkspace.Open(new Uri(missingPath).AbsoluteUri, missingPath, missingText, 1);
            Assert.DoesNotContain(missingFeatures.DiagnosticsFor(missingPath), d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["severity"]!.GetValue<int>() == 1);
            Assert.Contains("x", Labels(missingFeatures.Complete(missingPath, OffsetOf(missingText, "x = 1", 1))));
            Assert.Contains("x: int", HoverText(missingFeatures.Hover(missingPath, OffsetOf(missingText, "x = 1", 0))));

            var invalidPath = Path.Combine(invalidRoot, "src", "main.vey");
            var invalidText = "fn main() {\n    y = 2\n    print(y)\n}\n";
            File.WriteAllText(invalidPath, invalidText);
            var (invalidWorkspace, invalidFeatures) = Open((invalidPath, invalidText));
            invalidWorkspace.Open(new Uri(invalidPath).AbsoluteUri, invalidPath, invalidText, 1);
            var diagnostics = invalidFeatures.DiagnosticsFor(invalidPath);
            Assert.Contains(diagnostics, d =>
                JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["source"]!.GetValue<string>() == "veyra");
            Assert.Contains("y", Labels(invalidFeatures.Complete(invalidPath, OffsetOf(invalidText, "y = 2", 1))));
        }
        finally
        {
            try { Directory.Delete(missingRoot, true); } catch { /* best effort */ }
            try { Directory.Delete(invalidRoot, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void VeyraLspJsonRpcProvidesDotNetCompletionHoverDiagnosticsUpdatesAndMultipleDocuments()
    {
        var root = NewTempProject();
        try
        {
            var utilPath = Path.Combine(root, "src", "util.vey");
            var mainPath = Path.Combine(root, "src", "main.vey");
            var utilText = "public fn helper(x: float) -> float {\n    return x\n}\n";
            var mainText =
                "import \"util.vey\"\n" +
                "using System.Numerics\n\n" +
                "fn add(a: int, b: int) -> int {\n" +
                "    return a + b\n" +
                "}\n\n" +
                "fn main() {\n" +
                "    player = Vector2(10, 20)\n" +
                "    value = add(1, 2)\n" +
                "    print(helper(player.X) + value)\n" +
                "}\n" +
                "main()\n";
            File.WriteAllText(utilPath, utilText);
            File.WriteAllText(mainPath, mainText);
            var utilUri = new Uri(utilPath).AbsoluteUri;
            var mainUri = new Uri(mainPath).AbsoluteUri;

            static JsonObject Position(string text, string needle, int extra)
            {
                var index = OffsetOf(text, needle, extra);
                var before = text[..index];
                var line = before.Count(ch => ch == '\n');
                var lineStart = before.LastIndexOf('\n');
                return new JsonObject { ["line"] = line, ["character"] = index - (lineStart + 1) };
            }

            static List<string> CompletionItems(JsonObject response) =>
                response["result"]!["items"]!.AsArray().Select(i => i!["label"]!.GetValue<string>()).ToList();

            static JsonObject WaitForDiagnostics(RpcClient client, string uriContains, int? version)
            {
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    var notification = client.WaitForNotification("textDocument/publishDiagnostics", uriContains, 4000);
                    if (notification is null) break;
                    if (version is null || notification["params"]?["version"]?.GetValue<int>() == version) return notification;
                }
                throw new Xunit.Sdk.XunitException("Expected diagnostics notification for " + uriContains);
            }

            using var client = new RpcClient(LocateCliDll(), "lsp", "--stdio");
            var init = client.Request("initialize", new JsonObject
            {
                ["processId"] = null,
                ["rootUri"] = new Uri(root).AbsoluteUri,
                ["workspaceFolders"] = new JsonArray(new JsonObject { ["uri"] = new Uri(root).AbsoluteUri, ["name"] = "Demo" }),
                ["capabilities"] = new JsonObject(),
            });
            var capabilities = init["result"]!["capabilities"]!.AsObject();
            Assert.True(capabilities.ContainsKey("completionProvider"));
            Assert.True(capabilities.ContainsKey("hoverProvider"));
            Assert.Equal("Veyra Language Server", init["result"]!["serverInfo"]!["name"]!.GetValue<string>());
            client.Notify("initialized", new JsonObject());
            client.Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = utilUri, ["languageId"] = "veyra", ["version"] = 1, ["text"] = utilText },
            });
            client.Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri, ["languageId"] = "veyra", ["version"] = 1, ["text"] = mainText },
            });
            var openedMain = WaitForDiagnostics(client, "main.vey", 1);
            Assert.Empty(openedMain["params"]!["diagnostics"]!.AsArray());
            var openedUtil = WaitForDiagnostics(client, "util.vey", 1);
            Assert.Empty(openedUtil["params"]!["diagnostics"]!.AsArray());

            // Hover over a local variable, a function and an imported .NET type.
            var localHover = client.Request("textDocument/hover", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "player = Vector2", 1),
            });
            Assert.Contains("Kind: local variable", localHover["result"]!["contents"]!["value"]!.GetValue<string>());
            var functionHover = client.Request("textDocument/hover", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "add(a: int", 1),
            });
            Assert.Contains("fn add(a: int, b: int) -> int", functionHover["result"]!["contents"]!["value"]!.GetValue<string>());
            var typeHover = client.Request("textDocument/hover", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "Vector2(10, 20)", 1),
            });
            Assert.Contains("struct Vector2", typeHover["result"]!["contents"]!["value"]!.GetValue<string>());

            // Completion after using, imported .NET namespace prefix and member-access dot.
            var usingCompletion = client.Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "using System.Numerics", "using ".Length),
            });
            var usingLabels = CompletionItems(usingCompletion);
            Assert.Contains("System.Numerics", usingLabels);
            Assert.Contains("std.math", usingLabels);
            var typeCompletion = client.Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "Vector2(10, 20)", "Vector".Length),
            });
            Assert.Contains("Vector2", CompletionItems(typeCompletion));
            var memberCompletion = client.Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
                ["position"] = Position(mainText, "player.X", "player.".Length),
            });
            var memberLabels = CompletionItems(memberCompletion);
            Assert.Contains("X", memberLabels);
            Assert.Contains("Y", memberLabels);

            // Diagnostics update after didChange, and didClose clears them.
            var brokenText = "fn main() {\n    x: int = \"oops\"\n}\n";
            client.Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri, ["version"] = 2 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = brokenText }),
            });
            var broken = WaitForDiagnostics(client, "main.vey", 2);
            Assert.NotEmpty(broken["params"]!["diagnostics"]!.AsArray());
            client.Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri, ["version"] = 3 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = mainText }),
            });
            var fixedDiagnostics = WaitForDiagnostics(client, "main.vey", 3);
            Assert.Empty(fixedDiagnostics["params"]!["diagnostics"]!.AsArray());
            client.Notify("textDocument/didClose", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = mainUri },
            });
            var closed = WaitForDiagnostics(client, "main.vey", null);
            Assert.Empty(closed["params"]!["diagnostics"]!.AsArray());
            // The other open document still serves requests after the first one closes.
            var utilHover = client.Request("textDocument/hover", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = utilUri },
                ["position"] = Position(utilText, "helper", 1),
            });
            Assert.Contains("fn helper(x: float) -> float", utilHover["result"]!["contents"]!["value"]!.GetValue<string>());

            Assert.True(client.Request("shutdown", null).ContainsKey("result"));
            client.Notify("exit", null);
            Assert.Equal(0, client.WaitForExit());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void VeyraLspJsonRpcSurfacesInvalidManifestDiagnostics()
    {
        var root = NewTempProject("invalid toml = [\n");
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "fn main() {\n    x = 1\n    print(x)\n}\n";
            File.WriteAllText(path, text);
            var uri = new Uri(path).AbsoluteUri;
            using var client = new RpcClient(LocateCliDll(), "lsp", "--stdio");
            client.Request("initialize", new JsonObject
            {
                ["processId"] = null,
                ["rootUri"] = new Uri(root).AbsoluteUri,
                ["capabilities"] = new JsonObject(),
            });
            client.Notify("initialized", new JsonObject());
            client.Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "veyra", ["version"] = 1, ["text"] = text },
            });
            var diagnostics = client.WaitForNotification("textDocument/publishDiagnostics", "main.vey", 8000);
            Assert.NotNull(diagnostics);
            Assert.NotEmpty(diagnostics!["params"]!["diagnostics"]!.AsArray());
            Assert.Contains("veyra", diagnostics["params"]!["diagnostics"]!.AsArray().Select(d => d!["source"]?.GetValue<string>()));
            Assert.True(client.Request("shutdown", null).ContainsKey("result"));
            client.Notify("exit", null);
            Assert.Equal(0, client.WaitForExit());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LspReportsUsingDiagnosticsAndCompletionsFromModules()
    {
        var root = NewTempProject();
        try
        {
            var path = Path.Combine(root, "src", "main.vey");
            var text = "namespace Alpha {\n    public fn greet() -> string { return \"a\" }\n}\nnamespace Beta {\n    public fn greet() -> string { return \"b\" }\n}\nusing Alpha\nusing Beta\nusing std.math\nfn main() {\n    print(greet())\n    print(sqrt(9.0))\n}\nmain()\n";
            File.WriteAllText(path, text);
            var (workspace, features) = Open((path, text));
            var diagnostics = features.DiagnosticsFor(path);
            var diagnostic = Assert.Single(diagnostics, d => JsonSerializer.SerializeToNode(d, JsonRpcConnection.JsonOptions)!["code"]?.GetValue<string>() == "VEY3120");
            var node = JsonSerializer.SerializeToNode(diagnostic, JsonRpcConnection.JsonOptions)!;
            Assert.Contains("ambiguous", node["message"]!.GetValue<string>());

            var completionOffset = text.IndexOf("    print(greet())", StringComparison.Ordinal);
            var labels = Labels(features.Complete(path, completionOffset));
            Assert.Contains("sqrt", labels);
            Assert.Contains("pi", labels);
        }
        finally { Directory.Delete(root, true); }
    }
}
