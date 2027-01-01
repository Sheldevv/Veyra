using Veyra.Runtime;

namespace Veyra.Std;

/// <summary>
/// JavaScript interoperability for browser-wasm applications. The browser publish target
/// installs the runtime delegates below; desktop builds keep the API available at compile
/// time but report an actionable error if it is called outside browser-wasm.
/// </summary>
public static class Browser
{
    private static Func<string, string, string>? _invokeString;
    private static Func<string, string, bool>? _invokeBool;
    private static Func<string, string, double>? _invokeNumber;
    private static Func<string, string, int>? _invokeInt;
    private static Action<string, string, string>? _invokeAsync;

    /// <summary>Called by the generated browser entry point to connect the .NET JS interop bridge.</summary>
    public static void Configure(
        Func<string, string, string> invokeString,
        Func<string, string, bool> invokeBool,
        Func<string, string, double> invokeNumber,
        Func<string, string, int> invokeInt,
        Action<string, string, string> invokeAsync)
    {
        _invokeString = invokeString;
        _invokeBool = invokeBool;
        _invokeNumber = invokeNumber;
        _invokeInt = invokeInt;
        _invokeAsync = invokeAsync;
    }

    private static InvalidOperationException Unavailable() => new(
        "JavaScript interop is only available in applications published with 'veyra publish --runtime browser-wasm'. " +
        "Use another target for desktop builds.");

    private static VeyraError CallError(string name, Exception error)
    {
        var message = error.Message;
        var marker = message.IndexOf(": ", StringComparison.Ordinal);
        if (error.GetType().Name.Contains("JSException", StringComparison.Ordinal) && marker >= 0)
            message = message[(marker + 2)..];
        return new VeyraError($"JavaScript call '{name}' failed: {message}");
    }

    private static T Run<T>(string name, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (VeyraError)
        {
            throw;
        }
        catch (Exception error)
        {
            throw CallError(name, error);
        }
    }

    private static string NormalizeArgs(string? argsJson) =>
        string.IsNullOrWhiteSpace(argsJson) ? "[]" : argsJson!;

    /// <summary>Calls a synchronous JavaScript function and returns its JSON result.</summary>
    public static string call(string name) => call(name, "[]");

    /// <summary>Calls a synchronous JavaScript function with a JSON argument array and returns its JSON result.</summary>
    public static string call(string name, string argsJson)
    {
        if (_invokeString is null) throw Unavailable();
        if (string.IsNullOrWhiteSpace(name)) throw new VeyraError("JavaScript function name must not be empty.");
        return Run(name, () => _invokeString(name, NormalizeArgs(argsJson)));
    }

    /// <summary>Calls a synchronous JavaScript function and returns its JSON result as text, unquoting JSON strings.</summary>
    public static string callText(string name, string argsJson)
    {
        var result = call(name, argsJson);
        if (result.Length >= 2 && result[0] == '"' && result[^1] == '"')
        {
            try { return System.Text.Json.JsonSerializer.Deserialize<string>(result) ?? ""; }
            catch { return result; }
        }
        return result;
    }

    /// <summary>Calls a synchronous JavaScript function with no arguments and returns its result as text.</summary>
    public static string callText(string name) => callText(name, "[]");

    /// <summary>Calls a synchronous JavaScript function and converts its result to bool.</summary>
    public static bool callBool(string name, string argsJson)
    {
        if (_invokeBool is null) throw Unavailable();
        if (string.IsNullOrWhiteSpace(name)) throw new VeyraError("JavaScript function name must not be empty.");
        return Run(name, () => _invokeBool(name, NormalizeArgs(argsJson)));
    }

    /// <summary>Calls a synchronous JavaScript function and converts its result to a number.</summary>
    public static double callNumber(string name, string argsJson)
    {
        if (_invokeNumber is null) throw Unavailable();
        if (string.IsNullOrWhiteSpace(name)) throw new VeyraError("JavaScript function name must not be empty.");
        return Run(name, () => _invokeNumber(name, NormalizeArgs(argsJson)));
    }

    /// <summary>Calls a synchronous JavaScript function and converts its result to an integer.</summary>
    public static int callInt(string name, string argsJson)
    {
        if (_invokeInt is null) throw Unavailable();
        if (string.IsNullOrWhiteSpace(name)) throw new VeyraError("JavaScript function name must not be empty.");
        return Run(name, () => _invokeInt(name, NormalizeArgs(argsJson)));
    }

    /// <summary>
    /// Starts an asynchronous JavaScript call. When the promise settles, the named Veyra function
    /// is called with a JSON object: <c>{"ok":true,"value":...}</c> or <c>{"ok":false,"error":"..."}</c>.
    /// </summary>
    public static void callAsync(string name, string argsJson, string callback)
    {
        if (_invokeAsync is null) throw Unavailable();
        if (string.IsNullOrWhiteSpace(name)) throw new VeyraError("JavaScript function name must not be empty.");
        if (string.IsNullOrWhiteSpace(callback)) throw new VeyraError("JavaScript async callback function name must not be empty.");
        _invokeAsync(name, NormalizeArgs(argsJson), callback);
    }
}
