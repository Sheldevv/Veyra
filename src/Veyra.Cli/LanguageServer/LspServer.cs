using System.Text.Json.Nodes;
using Veyra.Core;
using Veyra.Core.Configuration;
using Veyra.Core.Diagnostics;

namespace Veyra.LanguageServer;

/// <summary>Editor-independent Language Server Protocol implementation over stdio JSON-RPC.</summary>
public sealed class LspServer
{
    private readonly JsonRpcConnection _rpc;
    private readonly TextWriter _log;
    private readonly VeyraWorkspace _workspace;
    private readonly LanguageFeatures _features;
    private readonly object _diagnosticsLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _pendingDiagnostics = new(StringComparer.Ordinal);
    private readonly object _requestLock = new();
    private readonly Dictionary<string, CancellationTokenSource> _pendingRequests = new(StringComparer.Ordinal);
    private bool _initializeReceived;
    private bool _shutdownRequested;

    public LspServer(Stream input, Stream output, TextWriter? log = null)
    {
        _log = log ?? TextWriter.Null;
        _rpc = new JsonRpcConnection(input, output);
        _workspace = new VeyraWorkspace(_log);
        _features = new LanguageFeatures(_workspace);
        LogStartup(_log);
    }

    private static void LogStartup(TextWriter log)
    {
        var executable = Environment.ProcessPath ?? "<unknown>";
        var serverAssembly = typeof(LspServer).Assembly;
        var assembly = serverAssembly.Location;
        var informational = serverAssembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion ?? "";
        var assemblyHash = "";
        try
        {
            if (!string.IsNullOrEmpty(assembly) && File.Exists(assembly))
                assemblyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(assembly))).ToLowerInvariant();
        }
        catch { /* logging must never crash the server */ }
        var args = string.Join(" ", Environment.GetCommandLineArgs().Skip(1));
        Log(log, $"startup version={Veyra.Cli.Program.Version} executable='{executable}' assembly='{assembly}' assemblySha256='{assemblyHash}' informationalVersion='{informational}' args='{args}' cwd='{Directory.GetCurrentDirectory()}' runtime={Environment.Version}");
    }

    private static void LogWorkspaceStartup(TextWriter log, VeyraWorkspace workspace, string rootPath)
    {
        var projectRoot = workspace.FindProjectRoot(rootPath);
        var manifestPath = projectRoot is null ? null : Path.Combine(projectRoot, VeyraManifest.FileName);
        var manifestExists = manifestPath is not null && File.Exists(manifestPath);
        var targetFramework = "<none>";
        var manifestErrors = "";
        if (manifestExists)
        {
            var bag = new DiagnosticBag();
            var manifest = VeyraManifest.Load(manifestPath!, bag);
            if (manifest is not null) targetFramework = manifest.TargetFramework;
            var errors = bag.Items.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            if (errors.Count > 0) manifestErrors = " errors='" + string.Join(" | ", errors.Select(e => e.Message)) + "'";
        }
        var assetsPath = projectRoot is null ? "<none>" : Veyra.Cli.PackageManager.ProjectAssetsPath(projectRoot);
        var assetsExists = projectRoot is not null && File.Exists(assetsPath);
        Log(log, $"workspace root='{rootPath}' project root='{projectRoot ?? "<none>"}' manifest='{manifestPath ?? "<none>"}' found={manifestExists} target framework='{targetFramework}'{manifestErrors}");
        Log(log, $"nuget assets='{assetsPath}' found={assetsExists}");
    }

    public VeyraWorkspace Workspace => _workspace;

    public LanguageFeatures Features => _features;

    private static void Log(TextWriter log, string message)
    {
        try { log.WriteLine("[veyra-lsp] " + message); log.Flush(); } catch { /* logging must never crash the server */ }
    }

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            JsonObject? message;
            try
            {
                message = await _rpc.ReadMessageAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (JsonRpcException ex)
            {
                _rpc.RespondError(null, ex.Code, ex.Message);
                continue;
            }
            catch (IOException)
            {
                break;
            }
            if (message is null) break;
            var hasMethod = message.TryGetPropertyValue("method", out var methodNode);
            var hasId = message.TryGetPropertyValue("id", out var idNode);
            if (!hasMethod)
            {
                // A response to a server-initiated request (none are sent currently) or an invalid request.
                if (hasId) _rpc.RespondError(idNode, -32600, "Invalid Request: missing method.");
                continue;
            }
            string? method = null;
            if (methodNode is JsonValue methodValue && methodValue.TryGetValue<string>(out var parsedMethod)) method = parsedMethod;
            if (method is null)
            {
                if (hasId) _rpc.RespondError(idNode, -32600, "Invalid Request: method must be a string.");
                continue;
            }
            var @params = message["params"] as JsonObject;
            if (!hasId)
            {
                try
                {
                    var exit = HandleNotification(method, @params);
                    if (exit) break;
                }
                catch (Exception ex)
                {
                    Log(_log, $"notification {method} failed: {ex}");
                }
                continue;
            }
            if (method == "shutdown")
            {
                if (!_initializeReceived)
                {
                    _rpc.RespondError(idNode, -32002, "Server has not been initialized.");
                    continue;
                }
                if (_shutdownRequested)
                {
                    _rpc.RespondError(idNode, -32600, "Invalid Request: server is already shutting down.");
                    continue;
                }
                _shutdownRequested = true;
                _rpc.Respond(idNode, null);
                continue;
            }
            if (method == "initialize")
            {
                if (_initializeReceived)
                {
                    _rpc.RespondError(idNode, -32600, "Invalid Request: server has already been initialized.");
                    continue;
                }
                try
                {
                    var result = await HandleRequestAsync(method, @params, cancellationToken).ConfigureAwait(false);
                    _initializeReceived = true;
                    _rpc.Respond(idNode, result);
                }
                catch (JsonRpcException ex)
                {
                    _rpc.RespondError(idNode, ex.Code, ex.Message);
                }
                catch (Exception ex)
                {
                    Log(_log, $"initialize failed: {ex}");
                    _rpc.RespondError(idNode, -32603, ex.Message);
                }
                continue;
            }
            if (!_initializeReceived)
            {
                _rpc.RespondError(idNode, -32002, "Server has not been initialized.");
                continue;
            }
            if (_shutdownRequested)
            {
                _rpc.RespondError(idNode, -32600, "Invalid Request: server is shutting down.");
                continue;
            }
            var idKey = idNode?.ToJsonString() ?? "null";
            var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_requestLock) _pendingRequests[idKey] = requestCts;
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await HandleRequestAsync(method, @params, requestCts.Token).ConfigureAwait(false);
                    if (requestCts.IsCancellationRequested)
                        _rpc.RespondError(idNode, -32800, "Request cancelled.");
                    else
                        _rpc.Respond(idNode, result);
                }
                catch (OperationCanceledException)
                {
                    _rpc.RespondError(idNode, -32800, "Request cancelled.");
                }
                catch (JsonRpcException ex)
                {
                    _rpc.RespondError(idNode, ex.Code, ex.Message);
                }
                catch (Exception ex)
                {
                    Log(_log, $"request {method} failed: {ex}");
                    _rpc.RespondError(idNode, -32603, ex.Message);
                }
                finally
                {
                    lock (_requestLock)
                    {
                        if (_pendingRequests.TryGetValue(idKey, out var existing) && ReferenceEquals(existing, requestCts))
                            _pendingRequests.Remove(idKey);
                    }
                    requestCts.Dispose();
                }
            }, CancellationToken.None);
        }
        return _shutdownRequested ? 0 : 1;
    }

    private bool HandleNotification(string method, JsonObject? @params)
    {
        if (method == "exit") return true;
        if (!_initializeReceived || _shutdownRequested) return false;
        switch (method)
        {
            case "initialized":
                PublishAllOpenDiagnostics();
                break;
            case "textDocument/didOpen":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                var text = doc["text"]?.GetValue<string>() ?? "";
                var version = doc["version"]?.GetValue<int>() ?? 0;
                _workspace.Open(uri, path, text, version);
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didChange":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                var version = doc["version"]?.GetValue<int>() ?? 0;
                var changes = new List<JsonContentChange>();
                if (@params?["contentChanges"] is JsonArray array)
                {
                    foreach (var changeNode in array)
                    {
                        if (changeNode is not JsonObject change) continue;
                        var item = new JsonContentChange { Text = change["text"]?.GetValue<string>() ?? "" };
                        if (change["range"] is JsonObject range) item.Range = ParseRange(range);
                        changes.Add(item);
                    }
                }
                _workspace.Change(uri, path, changes, version);
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didSave":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                _workspace.Save(path, @params?["text"]?.GetValue<string>());
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            }
            case "textDocument/didClose":
            {
                var doc = @params?["textDocument"] as JsonObject;
                if (doc is null) break;
                var uri = doc["uri"]?.GetValue<string>() ?? "";
                var path = UriToPath(uri);
                CancelPending(path);
                _workspace.Close(path);
                _workspace.Invalidate();
                _rpc.Notify("textDocument/publishDiagnostics", new { uri, diagnostics = Array.Empty<object>() });
                ScheduleDiagnosticsAll();
                break;
            }
            case "$/cancelRequest":
                CancelRequest(@params?["id"]);
                break;
            case "$/setTrace":
            {
                var traceValue = @params?["value"]?.GetValue<string>() ?? "off";
                Log(_log, "trace=" + traceValue);
                break;
            }
            case "workspace/didChangeConfiguration":
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
            case "workspace/didChangeWatchedFiles":
                _workspace.Invalidate();
                ScheduleDiagnosticsAll();
                break;
        }
        return false;
    }

    private void CancelRequest(JsonNode? idNode)
    {
        if (idNode is null) return;
        var key = idNode.ToJsonString();
        CancellationTokenSource? pending = null;
        lock (_requestLock)
        {
            _pendingRequests.TryGetValue(key, out pending);
        }
        if (pending is null) return;
        try { pending.Cancel(); } catch { /* the request may already have completed */ }
    }

    private async Task<object?> HandleRequestAsync(string method, JsonObject? @params, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (method)
        {
            case "initialize":
            {
                var root = @params?["rootUri"]?.GetValue<string>() ?? @params?["rootPath"]?.GetValue<string>();
                if (string.IsNullOrEmpty(root) && @params?["workspaceFolders"] is JsonArray folders && folders.Count > 0)
                    root = folders[0]?["uri"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(root))
                {
                    var rootPath = root!.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? UriToPath(root) : root;
                    _workspace.SetWorkspaceRoot(rootPath);
                    Log(_log, $"initialize root={rootPath}");
                    LogWorkspaceStartup(_log, _workspace, rootPath);
                }
                else
                {
                    var workingDirectory = Directory.GetCurrentDirectory();
                    _workspace.SetWorkspaceRoot(workingDirectory);
                    Log(_log, $"initialize root=<current directory> '{workingDirectory}'");
                    LogWorkspaceStartup(_log, _workspace, workingDirectory);
                }
                return new
                {
                    capabilities = new
                    {
                        textDocumentSync = new { openClose = true, change = 2, save = new { includeText = true } },
                        completionProvider = new { triggerCharacters = new[] { ".", ":" }, resolveProvider = false },
                        hoverProvider = true,
                        definitionProvider = true,
                        referencesProvider = true,
                        renameProvider = new { prepareProvider = true },
                        signatureHelpProvider = new { triggerCharacters = new[] { "(", "," } },
                        documentSymbolProvider = true,
                        documentFormattingProvider = true,
                        documentRangeFormattingProvider = true,
                        semanticTokensProvider = new
                        {
                            legend = LanguageFeatures.SemanticTokensLegend,
                            full = true,
                            range = true,
                        },
                    },
                    serverInfo = new { name = "Veyra Language Server", version = Veyra.Cli.Program.Version },
                };
            }
            case "shutdown":
                _shutdownRequested = true;
                return null;
            case "textDocument/completion":
                return WithPosition(@params, (path, map, pos) => _features.Complete(path, map.OffsetOf(pos)));
            case "textDocument/hover":
                return WithPosition(@params, (path, map, pos) => _features.Hover(path, map.OffsetOf(pos)));
            case "textDocument/definition":
                return WithPosition(@params, (path, map, pos) => _features.Definition(path, map.OffsetOf(pos)));
            case "textDocument/references":
            {
                var include = @params?["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true;
                return WithPosition(@params, (path, map, pos) => _features.References(path, map.OffsetOf(pos), include));
            }
            case "textDocument/prepareRename":
                return WithPosition(@params, (path, map, pos) => _features.PrepareRename(path, map.OffsetOf(pos)));
            case "textDocument/rename":
            {
                var newName = @params?["newName"]?.GetValue<string>() ?? "";
                return WithPosition(@params, (path, map, pos) => _features.Rename(path, map.OffsetOf(pos), newName));
            }
            case "textDocument/signatureHelp":
                return WithPosition(@params, (path, map, pos) => _features.SignatureHelp(path, map.OffsetOf(pos)));
            case "textDocument/documentSymbol":
            {
                var path = DocumentPath(@params);
                return path is null ? Array.Empty<object>() : _features.DocumentSymbols(path);
            }
            case "textDocument/formatting":
            {
                var path = DocumentPath(@params);
                return path is null ? Array.Empty<object>() : _features.Format(path);
            }
            case "textDocument/rangeFormatting":
            {
                var path = DocumentPath(@params);
                return path is null ? Array.Empty<object>() : _features.Format(path);
            }
            case "textDocument/semanticTokens/full":
            {
                var path = DocumentPath(@params);
                return path is null ? new { data = Array.Empty<int>() } : _features.SemanticTokens(path);
            }
            case "textDocument/semanticTokens/range":
            {
                var path = DocumentPath(@params);
                if (path is null) return new { data = Array.Empty<int>() };
                var range = @params?["range"] is JsonObject r ? ParseRange(r) : new LspRange(new LspPosition(0, 0), new LspPosition(int.MaxValue, 0));
                return _features.SemanticTokensRange(path, range.Start, range.End);
            }
            default:
                throw new JsonRpcException(-32601, $"Method not found: '{method}'.");
        }
    }

    private object? WithPosition(JsonObject? @params, Func<string, LineMap, LspPosition, object?> action)
    {
        var path = DocumentPath(@params);
        if (path is null) return null;
        var snapshot = _workspace.GetSnapshot(path);
        var text = TextFor(snapshot, path);
        var map = new LineMap(text);
        var position = @params?["position"] is JsonObject pos ? ParsePosition(pos) : new LspPosition(0, 0);
        return action(path, map, position);
    }

    private static string TextFor(AnalysisSnapshot snapshot, string path)
    {
        foreach (var file in snapshot.Files)
        {
            if (AnalysisSnapshot.PathsEqual(file, path) && snapshot.Parsed.TryGetValue(file, out var parsed))
                return parsed.Source.Text;
        }
        return "";
    }

    private string? DocumentPath(JsonObject? @params)
    {
        var uri = @params?["textDocument"]?["uri"]?.GetValue<string>();
        return string.IsNullOrEmpty(uri) ? null : UriToPath(uri!);
    }

    public static string UriToPath(string uri)
    {
        if (uri.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var local = new Uri(uri).LocalPath;
                local = NormalizeFileUriLocalPath(local, OperatingSystem.IsWindows());
                return Path.GetFullPath(local);
            }
            catch
            {
                // fall through
            }
        }
        return uri;
    }

    /// <summary>
    /// VS Code writes Windows file URIs with an encoded drive colon, for example
    /// <c>file:///c%3A/Users/me/project</c>. <see cref="Uri.LocalPath"/> can return
    /// <c>/c:/Users/me/project</c> for that form, so remove the leading separator before
    /// resolving it against the Windows file system.
    /// </summary>
    internal static string NormalizeFileUriLocalPath(string localPath, bool windows)
    {
        if (windows && localPath.Length >= 3 && localPath[0] is '/' or '\\' &&
            char.IsAsciiLetter(localPath[1]) && localPath[2] == ':')
        {
            return localPath[1..];
        }
        return localPath;
    }

    private static LspPosition ParsePosition(JsonObject node) =>
        new(node["line"]?.GetValue<int>() ?? 0, node["character"]?.GetValue<int>() ?? 0);

    private static LspRange ParseRange(JsonObject node)
    {
        var start = node["start"] is JsonObject s ? ParsePosition(s) : new LspPosition(0, 0);
        var end = node["end"] is JsonObject e ? ParsePosition(e) : new LspPosition(0, 0);
        return new LspRange(start, end);
    }

    // -----------------------------------------------------------------------
    // Diagnostics publishing (debounced, version-checked)
    // -----------------------------------------------------------------------

    private void PublishAllOpenDiagnostics()
    {
        foreach (var doc in _workspace.OpenDocuments)
        {
            CancelPending(doc.Path);
            var cts = new CancellationTokenSource();
            lock (_diagnosticsLock) _pendingDiagnostics[doc.Path] = cts;
            _ = PublishAfterDelayAsync(doc.Uri, doc.Path, cts.Token);
        }
    }

    private void ScheduleDiagnosticsAll()
    {
        foreach (var doc in _workspace.OpenDocuments)
        {
            if (string.IsNullOrEmpty(doc.Uri)) continue;
            CancelPending(doc.Path);
            var cts = new CancellationTokenSource();
            lock (_diagnosticsLock) _pendingDiagnostics[doc.Path] = cts;
            _ = PublishAfterDelayAsync(doc.Uri, doc.Path, cts.Token);
        }
    }

    private void CancelPending(string path)
    {
        lock (_diagnosticsLock)
        {
            if (_pendingDiagnostics.TryGetValue(path, out var old))
            {
                try { old.Cancel(); } catch { /* ignore */ }
                _pendingDiagnostics.Remove(path);
            }
        }
    }

    private async Task PublishAfterDelayAsync(string uri, string path, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;
            var open = _workspace.OpenDocuments.FirstOrDefault(d => AnalysisSnapshot.PathsEqual(d.Path, path));
            if (open is null) return;
            var diagnostics = _features.DiagnosticsFor(path);
            // Never publish stale diagnostics: make sure the document still has the version we analyzed.
            var current = _workspace.OpenDocuments.FirstOrDefault(d => AnalysisSnapshot.PathsEqual(d.Path, path));
            if (current is null || current.Version != open.Version) return;
            _rpc.Notify("textDocument/publishDiagnostics", new { uri, version = current.Version, diagnostics });
        }
        catch (OperationCanceledException)
        {
            // A newer change superseded this diagnostic run.
        }
        catch (Exception ex)
        {
            Log(_log, $"diagnostics failed for {path}: {ex}");
        }
    }
}
