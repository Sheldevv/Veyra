using Veyra.Core;
using Veyra.Core.Diagnostics;
using Veyra.Core.Syntax;
using Veyra.Parsing;
using Veyra.Profiles;
using Xunit;

namespace Veyra.Parser.Tests;

public class ParserTests
{
    private static ParseResult Parse(string text, string profileName = "Default")
    {
        var profile = new ProfileRegistry().Resolve(profileName, new DiagnosticBag())!;
        return ParserFactory.Parse(new SourceText(text, "test.vey"), profile);
    }

    private static void AssertParses(string text, string profileName = "Default")
    {
        var result = Parse(text, profileName);
        Assert.True(!result.HasErrors, string.Join("\n", result.Diagnostics.Select(d => d.Format())));
    }

    [Fact]
    public void ParsesVariablesAndConstants()
    {
        var result = Parse("const name: string = \"Sheldi\"\nage: uint = 13\ninferred = 67");
        Assert.False(result.HasErrors);
        var statements = result.Unit.TopLevelStatements.Cast<VariableDeclarationStatement>().ToList();
        Assert.Equal(3, statements.Count);
        Assert.True(statements[0].IsConst);
        Assert.Equal("string", Assert.IsType<NamedTypeNode>(statements[0].Type).Name);
        Assert.Equal("uint", Assert.IsType<NamedTypeNode>(statements[1].Type).Name);
        Assert.False(statements[1].IsConst);
        Assert.True(statements[2].IsImplicit);
        Assert.Null(statements[2].Type);
        Assert.NotNull(statements[2].Initializer);
    }

    [Fact]
    public void ParsesFunctionsWithExpressionAndBlockBodies()
    {
        var result = Parse("fn greet(name: string) = print(`Hello, ${name}!`)\nfn add(a: int, b: int) -> int {\n    return a + b\n}");
        Assert.False(result.HasErrors);
        var functions = result.Unit.Declarations.Cast<FunctionDeclaration>().ToList();
        Assert.Equal(2, functions.Count);
        Assert.NotNull(functions[0].ExpressionBody);
        Assert.Null(functions[0].BlockBody);
        Assert.Single(functions[0].Parameters);
        Assert.Equal("string", Assert.IsType<NamedTypeNode>(functions[0].Parameters[0].Type).Name);
        var add = functions[1];
        Assert.Equal(2, add.Parameters.Count);
        Assert.Equal("int", Assert.IsType<NamedTypeNode>(add.ReturnType).Name);
        Assert.NotNull(add.BlockBody);
        var ret = Assert.IsType<ReturnStatement>(add.BlockBody!.Statements.Single());
        Assert.IsType<BinaryExpression>(ret.Value);
    }

    [Fact]
    public void ParsesClassesInheritanceAndOverrides()
    {
        var result = Parse(
            "class Animal(name: string) {\n    health = 100\n    fn speak() { print(self.name) }\n}\n" +
            "class Dog(name: string) extends Animal(name) {\n    override fn speak() { print(\"Woof!\") }\n}");
        Assert.False(result.HasErrors);
        var classes = result.Unit.Declarations.Cast<ClassDeclaration>().ToList();
        Assert.Equal(2, classes.Count);
        Assert.True(classes[0].HasPrimaryParameterList);
        Assert.Equal("name", classes[0].PrimaryParameters.Single().Name);
        Assert.Single(classes[0].Fields);
        Assert.Single(classes[0].Methods);
        var dog = classes[1];
        Assert.Equal("Animal", Assert.IsType<NamedTypeNode>(dog.BaseType).Name);
        Assert.Single(dog.BaseArguments);
        var speak = dog.Methods.Single();
        Assert.True(speak.IsOverride);
        Assert.Equal("speak", speak.Name);
    }

    [Fact]
    public void ParsesStructsAndEnums()
    {
        var result = Parse(
            "struct Vector2 {\n    x: float\n    y: float\n}\n" +
            "enum Direction {\n    North, South, East, West\n}\n" +
            "enum Status: byte {\n    Pending = 0,\n    Running = 1,\n    Completed = 2\n}");
        Assert.False(result.HasErrors);
        var structure = Assert.Single(result.Unit.Declarations.OfType<StructDeclaration>());
        Assert.Equal(2, structure.Fields.Count);
        Assert.Equal("float", Assert.IsType<NamedTypeNode>(structure.Fields[0].Type).Name);
        var enums = result.Unit.Declarations.OfType<EnumDeclaration>().ToList();
        Assert.Equal(2, enums.Count);
        Assert.Equal(new[] { "North", "South", "East", "West" }, enums[0].Members.Select(m => m.Name));
        Assert.Equal("byte", Assert.IsType<NamedTypeNode>(enums[1].UnderlyingType).Name);
        Assert.Equal(3, enums[1].Members.Count);
        Assert.NotNull(enums[1].Members[2].Value);
    }

    [Fact]
    public void ParsesControlFlow()
    {
        var result = Parse(
            "health = 100\nplayers = [\"a\"]\n" +
            "if health >= 60 {\n    print(\"Senior\")\n} else if health >= 18 {\n    print(\"Adult\")\n} else {\n    print(\"Underage\")\n}\n" +
            "while health > 0 {\n    health--\n}\n" +
            "loop print(\"Forever!\")\n" +
            "loop {\n    break\n}\n" +
            "for (player in players) {\n    print(player)\n}\n" +
            "switch 1 {\n    case 1:\n        print(\"one\")\n    default:\n        print(\"other\")\n}");
        Assert.False(result.HasErrors);
        var statements = result.Unit.TopLevelStatements;
        var ifStatement = Assert.IsType<IfStatement>(statements[2]);
        Assert.NotNull(ifStatement.Else);
        var nested = Assert.IsType<IfStatement>(ifStatement.Else!);
        Assert.NotNull(nested.Else);
        Assert.IsType<WhileStatement>(statements[3]);
        Assert.IsType<LoopStatement>(statements[4]);
        Assert.IsType<LoopStatement>(statements[5]);
        var forIn = Assert.IsType<ForInStatement>(statements[6]);
        Assert.Equal("player", forIn.VariableName);
        var switchStatement = Assert.IsType<SwitchStatement>(statements[7]);
        Assert.True(switchStatement.HasDefault);
        Assert.Equal(2, switchStatement.Cases.Count);
        Assert.Single(switchStatement.Cases[0].Statements);
    }

    [Fact]
    public void ParsesMatchExpression()
    {
        var result = Parse("result = 5\nmatch result {\n    5 => print(\"five\"),\n    _ => print(\"other\")\n}");
        Assert.False(result.HasErrors);
        var match = Assert.IsType<MatchExpression>(Assert.IsType<ExpressionStatement>(result.Unit.TopLevelStatements[1]).Expression);
        Assert.Equal(2, match.Arms.Count);
        Assert.IsType<LiteralPattern>(match.Arms[0].Pattern);
        Assert.IsType<WildcardPattern>(match.Arms[1].Pattern);
    }

    [Fact]
    public void ParsesCollectionSyntaxAndDistinguishesSetsFromDicts()
    {
        var result = Parse(
            "numbers: int[] = [6, 7]\n" +
            "fixed: byte[3] = [67, 69, 255]\n" +
            "zeros: int[10]\n" +
            "empty: int[]\n" +
            "holes = [6, \"7\"]\n" +
            "set = {6, 7}\n" +
            "const settings = {\n    width: 1080,\n    height: 720\n}");
        Assert.False(result.HasErrors);
        var statements = result.Unit.TopLevelStatements.Cast<VariableDeclarationStatement>().ToList();
        var listType = Assert.IsType<ListTypeNode>(statements[0].Type);
        Assert.Equal("int", Assert.IsType<NamedTypeNode>(listType.ElementType).Name);
        Assert.IsType<ListLiteralExpression>(statements[0].Initializer);
        var fixedType = Assert.IsType<FixedArrayTypeNode>(statements[1].Type);
        Assert.Equal("byte", Assert.IsType<NamedTypeNode>(fixedType.ElementType).Name);
        Assert.Equal("3", Assert.IsType<LiteralExpression>(fixedType.Size).RawText);
        Assert.Equal("10", Assert.IsType<LiteralExpression>(Assert.IsType<FixedArrayTypeNode>(statements[2].Type).Size).RawText);
        Assert.IsType<ListTypeNode>(statements[3].Type);
        Assert.Null(statements[3].Initializer);
        Assert.IsType<ListLiteralExpression>(statements[4].Initializer);
        Assert.IsType<SetLiteralExpression>(statements[5].Initializer);
        Assert.True(statements[6].IsConst);
        var dict = Assert.IsType<DictLiteralExpression>(statements[6].Initializer);
        Assert.Equal(new[] { "width", "height" }, dict.Entries.Select(e => e.Key));
    }

    [Fact]
    public void ParsesImportsOfAllThreeKinds()
    {
        var result = Parse("import std\nimport System.IO\nimport \"raylib.h\" @link(\"raylib\")");
        Assert.False(result.HasErrors);
        Assert.Equal(3, result.Unit.Imports.Count);
        Assert.Equal(ImportKind.StandardLibrary, result.Unit.Imports[0].Kind);
        Assert.Equal(ImportKind.DotNetNamespace, result.Unit.Imports[1].Kind);
        Assert.Equal("System.IO", result.Unit.Imports[1].Target);
        Assert.Equal(ImportKind.NativeLibrary, result.Unit.Imports[2].Kind);
        Assert.Equal("raylib.h", result.Unit.Imports[2].Target);
        Assert.Equal("raylib", result.Unit.Imports[2].LibraryName);
    }

    [Fact]
    public void ParsesTryCatchFinallyAndThrow()
    {
        var result = Parse(
            "try {\n    throw new Error(\"Something went wrong!\")\n} catch (FileNotFoundError error) {\n    print(error.message)\n} finally {\n    print(\"Finished\")\n}");
        Assert.False(result.HasErrors);
        var tryStatement = Assert.IsType<TryStatement>(result.Unit.TopLevelStatements.Single());
        Assert.NotNull(tryStatement.FinallyBlock);
        var catchClause = Assert.Single(tryStatement.Catches);
        Assert.Equal("FileNotFoundError", Assert.IsType<NamedTypeNode>(catchClause.Type).Name);
        Assert.Equal("error", catchClause.VariableName);
        var throwStatement = Assert.IsType<ThrowStatement>(tryStatement.TryBlock.Statements.Single());
        var newExpression = Assert.IsType<NewExpression>(throwStatement.Value);
        Assert.Equal("Error", Assert.IsType<NamedTypeNode>(newExpression.Type).Name);
    }

    [Fact]
    public void ParsesLambdasAndOptionalParentheses()
    {
        var result = Parse("double = (x: int) => x * 2\nprint(double(4))\nif age >= 60 { print(\"Senior\") }");
        Assert.False(result.HasErrors);
        var declaration = Assert.IsType<VariableDeclarationStatement>(result.Unit.TopLevelStatements[0]);
        var lambda = Assert.IsType<LambdaExpression>(declaration.Initializer);
        Assert.True(lambda.HasParentheses);
        Assert.Single(lambda.Parameters);
        Assert.IsType<BinaryExpression>(lambda.ExpressionBody);
        Assert.IsType<IfStatement>(result.Unit.TopLevelStatements[2]);
    }

    [Fact]
    public void ParsesUsingDirectivesAliasesAndStdImports()
    {
        var result = Parse(
            "import System\nimport std.math\nimport std.io as input\nusing System.IO\nusing System.Numerics as Num\nusing Alias = System.Text\nusing std.text\nusing Game.Core\n\nfn main() {\n    print(1)\n}\nmain()\n");
        Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics.Select(d => d.Format())));
        Assert.Equal(3, result.Unit.Imports.Count);
        Assert.Equal("std.math", result.Unit.Imports[1].Target);
        Assert.Equal(ImportKind.StandardLibrary, result.Unit.Imports[1].Kind);
        Assert.Equal("std.io", result.Unit.Imports[2].Target);
        Assert.Equal("input", result.Unit.Imports[2].Alias);
        Assert.Equal(5, result.Unit.Usings.Count);
        Assert.Equal("System.IO", result.Unit.Usings[0].Target);
        Assert.Null(result.Unit.Usings[0].Alias);
        Assert.Equal("System.Numerics", result.Unit.Usings[1].Target);
        Assert.Equal("Num", result.Unit.Usings[1].Alias);
        Assert.Equal("System.Text", result.Unit.Usings[2].Target);
        Assert.Equal("Alias", result.Unit.Usings[2].Alias);
        Assert.Equal("std.text", result.Unit.Usings[3].Target);
        Assert.Equal("Game.Core", result.Unit.Usings[4].Target);
    }

    [Fact]
    public void RejectsUsingDirectivesInsideFunctions()
    {
        var result = Parse("fn main() {\n    using System.IO\n}");
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "VEY2110");
    }

    [Fact]
    public void PreservesComments()
    {
        var result = Parse("// hello\n/* block */\nfn main() {\n    print(1) // trailing\n}");
        Assert.False(result.HasErrors);
        Assert.True(result.Comments.Count >= 3);
        Assert.Contains(result.Comments, c => c.Text.Contains("block"));
    }

    [Fact]
    public void ReportsMissingBraceWithSourceLocation()
    {
        var result = Parse("fn main() {\n    print(\"x\")\n");
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Span.FilePath == "test.vey" && d.Span.Line >= 2);
    }

    [Fact]
    public void PythonProfileParsesLayoutSyntax()
    {
        var result = Parse(
            "import std\n\ndef add(a: int, b: int) -> int:\n    return a + b\n\ndef classify(n: int) -> string:\n    if n > 10:\n        return \"big\"\n    elif n > 5:\n        return \"medium\"\n    else:\n        return \"small\"\n\nitems = [1, 2, 3]\nfor x in items:\n    print(x)\n\nwhile False:\n    break\n\ntry:\n    raise Error(\"bad\")\nexcept Error as e:\n    print(e.message)\n", "Python");
        Assert.True(!result.HasErrors, string.Join("\n", result.Diagnostics.Select(d => d.Format())));
        Assert.Equal(2, result.Unit.Declarations.OfType<FunctionDeclaration>().Count());
        Assert.Contains(result.Unit.TopLevelStatements, s => s is ForInStatement);
        Assert.Contains(result.Unit.TopLevelStatements, s => s is WhileStatement);
        Assert.Contains(result.Unit.TopLevelStatements, s => s is TryStatement);
    }

    [Fact]
    public void LuaProfileParsesKeywordSyntax()
    {
        var result = Parse(
            "import std\n\nfunction add(a: int, b: int) -> int\n    return a + b\nend\n\nitems = [1, 2, 3]\ntotal = 0\nfor x in items do\n    total += x\nend\n\nif total > 3 then\n    print(total)\nelseif total == 3 then\n    print(\"three\")\nelse\n    print(\"small\")\nend\n\nwhile False do\n    break\nend\n\ntry\n    throw Error(\"bad\")\ncatch Error e\n    print(e.message)\nfinally\n    print(\"done\")\nend\n", "Lua");
        Assert.True(!result.HasErrors, string.Join("\n", result.Diagnostics.Select(d => d.Format())));
        Assert.Single(result.Unit.Declarations.OfType<FunctionDeclaration>());
        Assert.Contains(result.Unit.TopLevelStatements, s => s is ForInStatement);
        Assert.Contains(result.Unit.TopLevelStatements, s => s is IfStatement);
        Assert.Contains(result.Unit.TopLevelStatements, s => s is TryStatement);
    }

    [Fact]
    public async Task StrayClosingBraceReportsErrorAndTerminates()
    {
        var task = Task.Run(() => Parse("import std\n\nfn main() {\n    print(\"ok\")\n}\n}"));
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(task, completed);
        var result = await task;
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Code == "VEY2015");
    }
}
