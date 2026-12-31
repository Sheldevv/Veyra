using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
            _ = Task.Run(() => { try { _process.StandardError.ReadToEnd(); } catch { } });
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
            Assert.True(capabilities.ContainsKey("definitionProvider"));
            Assert.True(capabilities.ContainsKey("referencesProvider"));
            Assert.True(capabilities.ContainsKey("renameProvider"));
            Assert.True(capabilities.ContainsKey("signatureHelpProvider"));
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
