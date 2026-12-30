using System.Globalization;

namespace Veyra.Runtime;

/// <summary>Standard library functions made available by <c>import std</c>.</summary>
public static class Std
{
    // Console and files
    public static string readLine() => Console.ReadLine() ?? "";
    public static string readFile(string path) => File.ReadAllText(path);
    public static void writeFile(string path, string contents) => File.WriteAllText(path, contents);
    public static void appendFile(string path, string contents) => File.AppendAllText(path, contents);
    public static bool fileExists(string path) => File.Exists(path);
    public static bool directoryExists(string path) => Directory.Exists(path);
    public static void deleteFile(string path) => File.Delete(path);

    // Math
    public static double sqrt(double x) => Math.Sqrt(x);
    public static double pow(double x, double y) => Math.Pow(x, y);
    public static int abs(int x) => Math.Abs(x);
    public static double abs(double x) => Math.Abs(x);
    public static double floor(double x) => Math.Floor(x);
    public static double ceil(double x) => Math.Ceiling(x);
    public static double round(double x) => Math.Round(x);
    public static int min(int x, int y) => Math.Min(x, y);
    public static double min(double x, double y) => Math.Min(x, y);
    public static int max(int x, int y) => Math.Max(x, y);
    public static double max(double x, double y) => Math.Max(x, y);
    public static double random() => Random.Shared.NextDouble();

    // Time and process
    public static long now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static void sleep(int milliseconds) => Thread.Sleep(milliseconds);
    public static void exit(int code) => Environment.Exit(code);
    public static void panic(string message) => throw new VeyraError(message);
    public static void assert(bool condition)
    {
        if (!condition) throw new VeyraError("Assertion failed.");
    }

    public static void assert(bool condition, string message)
    {
        if (!condition) throw new VeyraError(message);
    }

    // Conversions
    public static int parseInt(string value) => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
    public static double parseFloat(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
    public static string toString(object? value) => VeyraRuntime.FormatValue(value);
}
