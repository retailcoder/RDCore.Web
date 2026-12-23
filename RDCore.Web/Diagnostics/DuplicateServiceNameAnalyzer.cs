using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using RDCore.SDK.Extensibility.Diagnostics;
using RDCore.SDK.Model.Source;
using RDCore.SDK.Platform.Protocol;
using RDCore.SDK.Workspace;
using RDCore.Web.Hosting;
using RDCore.Web.Services;

namespace RDCore.Web.Diagnostics;

/// <summary>
/// <c>RDW00005</c> (<see cref="RDWebDiagnostics.DuplicateServiceName"/>): two classes of a project declare one service name with <c>'@Service</c>.
/// </summary>
/// <remarks>
/// A service's name is the type a parameter declares to be given it, so a parameter declared as that type could be given an object of any of the classes: the
/// host refuses the program (<see cref="RDWebServiceReader.Distinct"/>). It is reported at the <c>'@Service</c> of each class that declares the name, as an
/// error, with the others' as related locations. Names are compared as the host compares them, without regard to case (<strong>MS-VBAL §3.3.5</strong>). A
/// <c>'@Service</c> that the host refuses for another reason declares no name here.
/// </remarks>
public sealed class DuplicateServiceNameAnalyzer : IProjectModulesAnalyzer
{
    /// <inheritdoc/>
    public IReadOnlyList<RDCoreDiagnosticCode> Codes => [RDWebDiagnostics.DuplicateServiceName];

    /// <inheritdoc/>
    public IEnumerable<AnalyzerFinding> Analyze(ProjectModulesAnalysisContext context)
    {
        var declared = context.Modules.Select(Declared).OfType<Declaration>();
        foreach (var shared in RDWebServiceReader.SharedNames(declared, declaration => declaration.Service))
        {
            foreach (var declaration in shared)
            {
                var others = shared.Where(other => !ReferenceEquals(other, declaration)).ToArray();
                yield return new AnalyzerFinding(RDWebDiagnostics.DuplicateServiceName, declaration.Range, DiagnosticSeverity.Error,
                    AnalyzerMessages.Format(RDWebResources.DuplicateServiceName_Message, declaration.Service.Name,
                        string.Join(", ", others.Select(other => other.Service.ClassName))))
                {
                    Document = declaration.Module.Document,
                    // a block's module has an address that is no file: the link is to the file the block is in.
                    Related = [.. others.Select(other => new RelatedFinding(RDCoreDocument.FileOf(other.Module.Document), other.Range,
                        AnalyzerMessages.Format(RDWebResources.DuplicateServiceName_Related, other.Service.ClassName)))],
                };
            }
        }
    }

    private sealed record class Declaration(ModuleAnalysisContext Module, RDWebService Service, SourceRange Range);

    // the service a module declares, at its '@Service; none for a module that declares none, or whose '@Service the host refuses.
    private static Declaration? Declared(ModuleAnalysisContext module)
    {
        if (RDWebServiceReader.AnnotationOf(module.ParseResult) is not { } annotation)
        {
            return null;
        }

        try
        {
            return RDWebServiceReader.Read(module.ParseResult, module.ModuleName, module.ModuleKind) is { } service
                ? new Declaration(module, service, annotation.SourceLocation.Range)
                : null;
        }
        catch (Exception refused) when (refused is RDWebServiceException or RDWebStartupException)
        {
            return null;
        }
    }
}
