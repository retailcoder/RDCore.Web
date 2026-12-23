using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using RDCore.SDK.Extensibility.Diagnostics;
using RDCore.SDK.Model.AST;
using RDCore.SDK.Model.AST.Abstract;
using RDCore.SDK.Model.AST.Declarations;
using RDCore.SDK.Model.AST.Directives;
using RDCore.SDK.Model.AST.Expressions;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Workspace;
using RDCore.Web.Diagnostics;
using RDCore.Web.Endpoints;

namespace RDCore.Web.Tests.Diagnostics;

/// <summary>
/// <c>RDW00005</c> (<see cref="DuplicateServiceNameAnalyzer"/>): two classes of a project that declare one service name with <c>'@Service</c>, each reported
/// at its annotation, in its own module, with the others as related locations. The parses are built as the parser builds them: each annotation inside the
/// comment line that holds it.
/// </summary>
[TestClass]
public sealed class DuplicateServiceNameTests
{
    private static readonly Uri ProjectFile = new("file:///c:/app/.rdproj");
    private static readonly SourceRange Annotation = new(1, 0, 1, 30);
    private static int _next;

    private static Uri FileOf(string module, string extension = "cls") => new($"file:///c:/app/{module}.{extension}");

    private static SyntaxNodeId Id(Uri file) => new(file.ToString(), [Interlocked.Increment(ref _next)]);

    private static SourceLocation Line(Uri file, int line, int end = 40) => new() { Uri = file, Range = new SourceRange(line, 0, line, end) };

    // a module as the language server sends it down: its '@Service, when it has one, on line 1 with the arguments, and its Implements statements on line 2.
    private static ModuleAnalysisContext Module(string name, Uri address, ModuleType kind, ExpressionNode[]? serviceArguments, params string[] implemented)
    {
        SyntaxNode[] trivia = serviceArguments is null
            ? []
            : [new CommentTriviaNode(Id(address), Line(address, 1), "'@Service"),
                new AnnotationTriviaNode(Id(address), Line(address, 1, 30), RDWebAnnotations.Service, [.. serviceArguments])];
        SyntaxNode[] children =
            [.. implemented.Select(type => new ImplementsDirectiveNode(Id(address), Line(address, 2), new SimpleNameExpressionNode(Id(address), Line(address, 2), type)))];
        var parse = new ModuleParseResult
        {
            SyntaxTree = new ModuleNode(Id(address), new SourceLocation { Uri = address, Range = new SourceRange(0, 0, 30, 0) }, [.. children]),
            Trivia = [.. trivia],
        };
        return new ModuleAnalysisContext(address, parse, null) { ModuleName = name, ModuleKind = kind };
    }

    private static LiteralExpressionNode Literal(VBTypedValue value)
        => new(Id(ProjectFile), Line(ProjectFile, 1), value);

    private static ExpressionNode[] Strings(params string[] arguments) => [.. arguments.Select(argument => Literal(new VBStringValue(argument)))];

    private static ModuleAnalysisContext Class(string name, string[] serviceArguments, params string[] implemented)
        => Module(name, FileOf(name), ModuleType.ClassModule, Strings(serviceArguments), implemented);

    private static AnalyzerFinding[] Findings(params ModuleAnalysisContext[] modules)
        => [.. new DuplicateServiceNameAnalyzer().Analyze(new ProjectModulesAnalysisContext(ProjectFile, new RDCoreProject { Name = "App" }, modules))];

    private static AnalyzerFinding Of(AnalyzerFinding[] findings, string module) => findings.Single(finding => finding.Document == FileOf(module));

    [TestMethod]
    public void TwoClassesOfOneServiceName_AreEachReported_AsAnError_AtTheirAnnotation_WithTheOtherAsRelated()
    {
        var findings = Findings(Class("SystemClock", ["IClock"], "IClock"), Class("FrozenClock", ["IClock"], "IClock"), Class("Orders", []));

        Assert.HasCount(2, findings);
        foreach (var (finding, other) in new[] { (Of(findings, "SystemClock"), "FrozenClock"), (Of(findings, "FrozenClock"), "SystemClock") })
        {
            Assert.AreEqual(RDWebDiagnostics.DuplicateServiceName, finding.Code);
            Assert.AreEqual(DiagnosticSeverity.Error, finding.Severity);
            Assert.AreEqual(Annotation, finding.Range);
            StringAssert.Contains(finding.Message, "IClock");
            StringAssert.Contains(finding.Message, other);
            var related = finding.Related.Single();
            Assert.AreEqual(FileOf(other), related.Document);
            Assert.AreEqual(Annotation, related.Range);
            StringAssert.Contains(related.Message, other);
        }
    }

    // the class's own name, when '@Service has no argument, and another class's written name.
    [TestMethod]
    [DataRow("Clock")]
    [DataRow("CLOCK")]
    public void AClassesOwnName_AndAnotherClassesNamedService_AreOneName(string named)
        => Assert.HasCount(2, Findings(Class("Clock", []), Class("FrozenClock", [named], "Clock")));

    [TestMethod]
    public void ANameWrittenWithoutQuotes_IsTheSameNameAsTheString()
    {
        var written = Module("FrozenClock", FileOf("FrozenClock"), ModuleType.ClassModule,
            [new SimpleNameExpressionNode(Id(ProjectFile), Line(ProjectFile, 1), "IClock")], "IClock");

        Assert.HasCount(2, Findings(Class("SystemClock", ["IClock"], "IClock"), written));
    }

    [TestMethod]
    public void ThreeClassesOfOneName_AreEachRelatedToTheTwoOthers()
    {
        var findings = Findings(Class("A", ["IClock"], "IClock"), Class("B", ["IClock"], "IClock"), Class("C", ["IClock"], "IClock"));

        Assert.HasCount(3, findings);
        Assert.IsTrue(findings.All(finding => finding.Related.Count == 2 && finding.Related.All(related => related.Document != finding.Document)));
    }

    // the host refuses each of these for another reason: it declares no name, and the pair beside it is still reported.
    [TestMethod]
    [DataRow("a standard module")]
    [DataRow("a type not implemented")]
    [DataRow("an unknown lifetime")]
    [DataRow("a number as the name")]
    public void AServiceTheHostRefuses_DeclaresNoName_AndHidesNoOtherFinding(string refused)
    {
        var third = refused switch
        {
            "a standard module" => Module("Clocks", FileOf("Clocks", "bas"), ModuleType.StdModule, Strings("IClock")),
            "a type not implemented" => Class("NoClock", ["IClock"]),
            "an unknown lifetime" => Class("NoClock", ["IClock", "Forever"], "IClock"),
            _ => Module("NoClock", FileOf("NoClock"), ModuleType.ClassModule, [Literal(new VBLongValue(42))], "IClock"),
        };

        var findings = Findings(third, Class("SystemClock", ["IClock"], "IClock"), Class("FrozenClock", ["IClock"], "IClock"));

        CollectionAssert.AreEquivalent(new[] { FileOf("SystemClock"), FileOf("FrozenClock") }, findings.Select(finding => finding.Document).ToArray());
    }

    // a block's module has an address under its file's: the finding is the module's, and the link to it is to the file.
    [TestMethod]
    public void AClassInABlock_IsRelatedByItsFile()
    {
        var file = FileOf("Clocks", "vbs");
        var block = RDCoreDocument.BlockUri(file, "FrozenClock");
        var frozen = Module("FrozenClock", block, ModuleType.ClassModule, Strings("IClock"), "IClock");

        var findings = Findings(Class("SystemClock", ["IClock"], "IClock"), frozen);

        Assert.AreEqual(file, Of(findings, "SystemClock").Related.Single().Document);
        Assert.IsTrue(findings.Any(finding => finding.Document == block));
    }

    [TestMethod]
    public void ClassesOfDistinctServiceNames_AreNotReported()
        => Assert.IsEmpty(Findings(Class("SystemClock", ["IClock"], "IClock"), Class("SqlOrders", ["IOrders"], "IOrders"), Class("Orders", [])));
}
