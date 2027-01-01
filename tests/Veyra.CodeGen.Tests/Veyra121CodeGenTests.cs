using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Types;
using Veyra.IR;
using Veyra.Parsing;
using Veyra.Profiles;
using Veyra.Semantics;
using Xunit;

namespace Veyra.CodeGen.Tests;

public class Veyra121CodeGenTests
{
    private sealed record Generated(string Source, IrModule Module, SemanticModel Model);

    private static Generated Generate(string source)
    {
        var profile = new ProfileRegistry().Resolve("Default", new DiagnosticBag())!;
        var parse = ParserFactory.Parse(new SourceText(source, "test.vey"), profile);
        var bag = new DiagnosticBag();
        bag.AddRange(parse.Diagnostics);
        var runtime = Path.Combine(AppContext.BaseDirectory, "Veyra.Runtime.dll");
        var model = SemanticAnalyzer.Analyze(parse.Unit, bag, new SemanticOptions
        {
            RuntimeAssemblyPath = File.Exists(runtime) ? runtime : null,
        });
        if (bag.HasErrors)
            throw new Xunit.Sdk.XunitException("Unexpected semantic errors:\n" + string.Join("\n", bag.Items.Select(d => d.Format())));
        var module = IrBuilder.Lower(parse.Unit, model, "TestApp", emitEntryPoint: true);
        return new Generated(new CSharpCodeGenerator().Generate(module), module, model);
    }

    [Fact]
    public void EmitsDecimalNumberAndPowerRuntimeCalls()
    {
        var generated = Generate("fn main() {\n    price: decimal = 19.99\n    total: decimal = price ** 2\n    n: number = 10\n    print(total)\n    print(n + 2)\n    print(2 ** 3 ** 2)\n}\n");
        Assert.Contains("decimal price = 19.99m;", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraNumber", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.Pow((decimal)(", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.Pow((global::Veyra.Runtime.VeyraNumber)(", generated.Source);
    }

    [Fact]
    public void EmitsAllocationFreeRangeIterationAndRangeCalls()
    {
        var generated = Generate("fn main() {\n    for (i in 0..=3) { print(i) }\n    for (j in range(3, 0, -1)) { print(j) }\n}\n");
        Assert.Contains("foreach (var __vy_item", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.Range(((long)(0)), ((long)(3)), 1L, true)", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraRuntime.Range(((long)(3)), ((long)(0)), ((long)((-1))), false)", generated.Source);
        Assert.DoesNotContain("ToEnumerable(global::Veyra.Runtime.VeyraRuntime.Range", generated.Source);
    }

    [Fact]
    public void PacksVariadicArgumentsIntoListAndPassesExistingListsDirectly()
    {
        var generated = Generate(
            "fn Sum(...values: int) -> int { return values.length }\n" +
            "fn main() {\n" +
            "    arr: int[] = [1, 2]\n" +
            "    print(Sum(1, 2, 3))\n" +
            "    print(Sum(arr))\n" +
            "    print(Sum())\n" +
            "}\n");
        Assert.Contains("new global::Veyra.Runtime.VeyraList<int> { 1, 2, 3 }", generated.Source);
        Assert.Contains("Sum(arr)", generated.Source);
        Assert.Contains("new global::Veyra.Runtime.VeyraList<int> {  }", generated.Source);
    }

    [Fact]
    public void EmitsTypedInputRuntimeCallsForAllForms()
    {
        var generated = Generate(
            "using std.io\n" +
            "fn main() {\n" +
            "    name = input(\"Name: \")\n" +
            "    age = input<uint>(\"Age: \")\n" +
            "    price = input(\"Price: \", decimal)\n" +
            "    inferred: bool = input(\"Enabled: \")\n" +
            "    amount = input<number>(\"Amount: \")\n" +
            "}\n");
        Assert.Contains("global::Veyra.Runtime.VeyraInput.Read<string>(\"Name: \")", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraInput.Read<uint>(\"Age: \")", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraInput.Read<decimal>(\"Price: \")", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraInput.Read<bool>(\"Enabled: \")", generated.Source);
        Assert.Contains("global::Veyra.Runtime.VeyraInput.Read<global::Veyra.Runtime.VeyraNumber>(\"Amount: \")", generated.Source);
    }
}
