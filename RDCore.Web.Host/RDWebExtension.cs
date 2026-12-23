using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RDCore.SDK.Client;
using RDCore.SDK.Extensibility;
using RDCore.SDK.Extensibility.Diagnostics;
using RDCore.SDK.Server;
using RDCore.SDK.Server.Configuration;
using RDCore.SDK.Server.Services;
using RDCore.SDK.Server.Services.States;
using RDCore.Web.Diagnostics;

namespace RDCore.Web.Host;

// RDCore.Web.Host as the platform starts it (SdkCommandLine.IsServerLaunch): the RDWeb extension, over the pipe the platform names.
internal sealed class RDWebExtensionHost() : RDCorePlatformServerHost<RDWebExtensionApp>();

// the RDWeb extension: a diagnostics provider of the RDW codes, which runs RDWeb's analyzers on what the language server pushes down: each document, and the modules of each project.
internal sealed class RDWebExtensionApp(
    IOptions<SdkAppOptions> options,
    IServerStateProvider serverStateProvider,
    IHealthCheckService<RDWebExtensionApp> healthCheckService,
    ILanguageServerProtocolTransportLayer transportLayer,
    ILogger<RDWebExtensionApp> logger)
    : RDCoreExtensionServerApp(options, serverStateProvider, healthCheckService, transportLayer, logger)
{
    // every analyzer of RDCore.Web.
    internal static IReadOnlyList<IModuleAnalyzer> ModuleAnalyzers { get; } = [
        new ImplicitBodyBindingAnalyzer(), new SeveralBodyParametersAnalyzer(), new MemberNotRoundTrippedAnalyzer(),
        new NonObjectFactoryParameterAnalyzer(), new StatusCodeOutOfRangeAnalyzer(), new MalformedKeptMachineKeyAnalyzer(),
    ];

    // every analyzer of RDCore.Web that is given all the modules of a project at once.
    internal static IReadOnlyList<IProjectModulesAnalyzer> ProjectModulesAnalyzers { get; } = [new DuplicateServiceNameAnalyzer()];

    protected override IReadOnlyList<IModuleAnalyzer> Analyzers => ModuleAnalyzers;

    protected override void ConfigureHandlers(IRDCoreLSPHandlerConfigurationBuilder builder)
    {
        base.ConfigureHandlers(builder);
        builder.WithHandler<ProjectModulesAnalyzerDiagnosticsHandler>();
    }

    // the base registers the diagnostics factory the handler makes its diagnostics with.
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        foreach (var analyzer in ProjectModulesAnalyzers)
        {
            services.AddSingleton(analyzer);
        }
    }
}
