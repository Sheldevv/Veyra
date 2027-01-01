using System.Diagnostics;
using Veyra.Cli;
using Veyra.Core.Configuration;
using Xunit;

namespace Veyra.Integration.Tests;

/// <summary>End-to-end tests for Veyra 1.2.1 language and standard library features.</summary>
public class Veyra121Tests
{
    private sealed record Outcome(int ExitCode, string StdOut, string StdErr);

    private static Outcome RunSource(string source, string? stdin = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), "veyra-121-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var sourceFile = Path.Combine(directory, "main.vey");
            File.WriteAllText(sourceFile, source);
            var compiled = CompilerPipeline.Compile(new PipelineOptions
            {
                SourceFile = sourceFile,
                ProjectDirectory = directory,
                ProfileOverride = "Default",
                AssemblyName = "ItApp121",
                RuntimeAssemblyPath = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll"),
            });
            if (!compiled.Success)
            {
                var messages = string.Join("\n", compiled.Diagnostics.Items.Select(d => d.Format()));
                return new Outcome(1, "", messages);
            }
            var host = DotNetManager.ResolveDotNetHost(directory);
            var start = new ProcessStartInfo(host)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                WorkingDirectory = directory,
            };
            start.ArgumentList.Add(compiled.OutputAssemblyPath!);
            using var process = Process.Start(start)!;
            if (stdin is not null) process.StandardInput.Write(stdin);
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return new Outcome(process.ExitCode, stdout.Replace("\r\n", "\n"), stderr.Replace("\r\n", "\n"));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private static string Output(string source, string? stdin = null)
    {
        var outcome = RunSource(source, stdin);
        Assert.True(outcome.ExitCode == 0, $"exit={outcome.ExitCode}\nstdout={outcome.StdOut}\nstderr={outcome.StdErr}");
        return outcome.StdOut.TrimEnd('\n');
    }

    private static void AssertCompileError(string source, string fragment)
    {
        var outcome = RunSource(source);
        Assert.NotEqual(0, outcome.ExitCode);
        Assert.Contains(fragment, outcome.StdErr + outcome.StdOut, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DecimalLiteralsArithmeticPrecisionAndConversionsWork()
    {
        var output = Output(
            "using std\n" +
            "fn main() {\n" +
            "    price: decimal = 19.99\n" +
            "    tax: decimal = 0.08\n" +
            "    total: decimal = price * (1 + tax)\n" +
            "    print(total)\n" +
            "    print(-price)\n" +
            "    print(decimal(19) / decimal(4))\n" +
            "    print(decimal(2) ** 10)\n" +
            "    print(total == 21.5892m)\n" +
            "    print(total > price)\n" +
            "}\n");
        Assert.Equal("21.5892\n-19.99\n4.75\n1024\ntrue\ntrue", output);
    }

    [Fact]
    public void NumberRepresentationSupportsIntegersFloatsDecimalsAndCollections()
    {
        var output = Output(
            "using std\n" +
            "fn show(value: number) -> string { return toString(value) }\n" +
            "fn main() {\n" +
            "    a: number = 10\n" +
            "    b: number = 3.14\n" +
            "    c: number = 255u\n" +
            "    d: number = 1.25m\n" +
            "    values: number[] = [a, b, c, d]\n" +
            "    print(a + b)\n" +
            "    print(a / 3)\n" +
            "    print(c + 1)\n" +
            "    print(d + 0.5m)\n" +
            "    print(a ** 3)\n" +
            "    print(values.length)\n" +
            "    print(show(c))\n" +
            "    print(a > 2)\n" +
            "}\n");
        Assert.Equal("13.14\n3\n256\n1.75\n1000\n4\n255\ntrue", output);
    }

    [Fact]
    public void RangesSupportAllSyntaxesNegativeStepsEmptyRangesNestingAndControlFlow()
    {
        var output = Output(
            "using std\n" +
            "fn main() {\n" +
            "    result: int = 0\n" +
            "    for (i in 0..5) { result += i }\n" +
            "    print(result)\n" +
            "    for (i in 0...3) { print(i) }\n" +
            "    for (i in 0..=2) { print(i) }\n" +
            "    for (i in 0 until 3) { print(i) }\n" +
            "    for (i in range(3)) { print(i) }\n" +
            "    for (i in range(5, 0, -2)) { print(i) }\n" +
            "    for (i in range(0, 6, 2)) { print(i) }\n" +
            "    for (i in range(5, 0)) { print(\"never\") }\n" +
            "    count: int = 0\n" +
            "    for (i in 0..10) {\n" +
            "        if i == 2 { continue }\n" +
            "        if i == 5 { break }\n" +
            "        count += 1\n" +
            "    }\n" +
            "    print(count)\n" +
            "    for (i in 1..=3) {\n" +
            "        for (j in 1..=2) { print(i * 10 + j) }\n" +
            "    }\n" +
            "}\n");
        Assert.Equal("10\n0\n1\n2\n0\n1\n2\n0\n1\n2\n0\n1\n2\n5\n3\n1\n0\n2\n4\n4\n11\n12\n21\n22\n31\n32", output);
    }

    [Fact]
    public void ExponentiationHonoursPrecedenceAssociativityUnaryMinusAndTypes()
    {
        var output = Output(
            "using std\n" +
            "fn main() {\n" +
            "    print(2 ** 3)\n" +
            "    print(16 ** 2)\n" +
            "    print(2 ** 3 ** 2)\n" +
            "    print(2 * 3 ** 2)\n" +
            "    print(-2 ** 2)\n" +
            "    print((-2) ** 2)\n" +
            "    print(2 ** -1)\n" +
            "    print(2.5 ** 3)\n" +
            "    print(decimal(2) ** 10)\n" +
            "    print(decimal(2) ** -2)\n" +
            "    n: number = 3\n" +
            "    print(n ** 4)\n" +
            "    print(16 ** 49 > 1000.0)\n" +
            "}\n");
        Assert.Equal("8\n256\n512\n18\n-4\n4\n0.5\n15.625\n1024\n0.25\n81\ntrue", output);
    }

    [Fact]
    public void VariadicFunctionsSupportStarAndParamsZeroArgsMethodsListsAndOverloads()
    {
        var output = Output(
            "using std\n" +
            "fn Sum(...values: int) -> int {\n" +
            "    result: int = 0\n" +
            "    for (value in values) { result += value }\n" +
            "    return result\n" +
            "}\n" +
            "fn Join(params parts: string[]) -> string {\n" +
            "    result: string = \"\"\n" +
            "    for (part in parts) { result += part }\n" +
            "    return result\n" +
            "}\n" +
            "fn Describe(value: int) -> string { return \"fixed\" }\n" +
            "fn Describe(...values: int) -> string { return \"variadic\" }\n" +
            "fn Pick(...values: int) -> string { return \"int\" }\n" +
            "fn Pick(...values: string) -> string { return \"string\" }\n" +
            "class Stats(base: int) {\n" +
            "    fn AddAll(...values: int) -> int {\n" +
            "        result: int = self.base\n" +
            "        for (value in values) { result += value }\n" +
            "        return result\n" +
            "    }\n" +
            "}\n" +
            "fn main() {\n" +
            "    values: int[] = [4, 5]\n" +
            "    print(Sum())\n" +
            "    print(Sum(1, 2, 3))\n" +
            "    print(Sum(values))\n" +
            "    print(Join(\"a\", \"b\", \"c\"))\n" +
            "    print(Describe(1))\n" +
            "    print(Describe())\n" +
            "    print(Pick(1, 2))\n" +
            "    print(Pick(\"a\"))\n" +
            "    stats = Stats(10)\n" +
            "    print(stats.AddAll(1, 2, 3))\n" +
            "}\n");
        Assert.Equal("0\n6\n9\nabc\nfixed\nvariadic\nint\nstring\n16", output);
    }

    [Fact]
    public void InputFormsReadTypedValuesAndRejectInvalidInput()
    {
        var source =
            "using std\nusing std.io\n" +
            "fn main() {\n" +
            "    name = input(\"Name: \")\n" +
            "    age = input<uint>(\"Age: \")\n" +
            "    price = input(\"Price: \", decimal)\n" +
            "    ratio = input<float>(\"Ratio: \")\n" +
            "    enabled = input(\"Enabled: \", bool)\n" +
            "    amount = input<number>(\"Amount: \")\n" +
            "    inferred: uint = input(\"Inferred: \")\n" +
            "    print(name)\n" +
            "    print(age)\n" +
            "    print(price)\n" +
            "    print(ratio)\n" +
            "    print(enabled)\n" +
            "    print(amount + 1)\n" +
            "    print(inferred)\n" +
            "}\n";
        var output = Output(source, "Ada\n30\n4.50\n2.5\ntrue\n7.25\n41\n");
        Assert.Equal("Name: Age: Price: Ratio: Enabled: Amount: Inferred: Ada\n30\n4.50\n2.5\ntrue\n8.25\n41", output);

        var invalid = RunSource(source, "Ada\nnot-a-number\n");
        Assert.NotEqual(0, invalid.ExitCode);
        Assert.Contains("Invalid uint value", invalid.StdErr + invalid.StdOut);
        Assert.DoesNotContain("\n0\n", invalid.StdOut);

        var empty = RunSource(source, "\n\n");
        Assert.NotEqual(0, empty.ExitCode);
        Assert.Contains("Age: ", empty.StdOut);
        Assert.Contains("Invalid uint value: input was empty", empty.StdErr + empty.StdOut);

        var eof = RunSource(source, "");
        Assert.NotEqual(0, eof.ExitCode);
        Assert.Contains("EOF", eof.StdErr + eof.StdOut);

        var invalidBool = RunSource(source, "Ada\n30\n4.50\n2.5\nmaybe\n");
        Assert.NotEqual(0, invalidBool.ExitCode);
        Assert.Contains("Invalid bool value", invalidBool.StdErr + invalidBool.StdOut);
    }

    [Fact]
    public void TypedInputFormsShareBehaviourAndFinalObjectiveSampleRuns()
    {
        var output = Output(
            "using std\nusing std.io\n" +
            "fn Sum(...values: decimal) -> decimal {\n" +
            "    result: decimal = 0\n" +
            "    for (value in values) { result += value }\n" +
            "    return result\n" +
            "}\n" +
            "fn main() {\n" +
            "    name = input(\"Name: \")\n" +
            "    count = input<uint>(\"How many numbers? \")\n" +
            "    total: decimal = 0\n" +
            "    for (i in 0..count) {\n" +
            "        value = input<decimal>(`Number ${i + 1}: `)\n" +
            "        total += value ** 2\n" +
            "    }\n" +
            "    print(`Hello, ${name}!`)\n" +
            "    print(`Sum: ${Sum(1, 2, 3)}`)\n" +
            "    print(`Total squared: ${total}`)\n" +
            "}\n", "Ada\n3\n1.5\n2.5\n3\n");
        Assert.Equal("Name: How many numbers? Number 1: Number 2: Number 3: Hello, Ada!\nSum: 6\nTotal squared: 17.50", output);

        var token = Output("using std.io\nfn main() { print(input(\"Age: \", uint)) }\n", "30\n");
        var generic = Output("using std.io\nfn main() { print(input<uint>(\"Age: \")) }\n", "30\n");
        Assert.Equal(token, generic);
        Assert.Contains("30", token);
    }

    [Fact]
    public void CompileTimeDiagnosticsCoverNewFeatures()
    {
        AssertCompileError("fn main() { for (i in range(0, 10, 0)) { print(i) } }", "VEY3125");
        AssertCompileError("fn main() { for (i in 0.5..10) { print(i) } }", "Range start must be an integer");
        AssertCompileError("fn Bad(...a: int, b: int) {}\nfn main() {}", "last parameter");
        AssertCompileError("fn Bad(...a: int, ...b: int) {}\nfn main() {}", "more than one variadic");
        AssertCompileError("fn Pick(...a: int) {}\nfn Pick(...a: string) {}\nfn main() { Pick() }", "ambiguous");
        AssertCompileError("using std.io\nfn main() { x = input<void>(\"x\") }", "does not support type");
        AssertCompileError("using std.io\nfn main() { x = input(\"x\", list) }", "supported types");
        AssertCompileError("fn main() { x = input(\"x\") }", "using std.io");
        AssertCompileError("fn main() { x: decimal = 1.0 + 2.0m }", "Operator '+'");
        AssertCompileError("fn main() { x = \"a\" ** 2 }", "requires numeric operands");
    }
}
