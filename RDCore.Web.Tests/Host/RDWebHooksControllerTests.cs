using Microsoft.AspNetCore.Builder;
using RDCore.Web.Host;
using RDCore.Web.Tests.Hosting;
using System.Net;
using System.Text.Json.Nodes;

namespace RDCore.Web.Tests.Host;

/// <summary>
/// The hooks of a controller, in a program whose hooks are all it has that the dispatch needs: the composition <c>rdc compose</c> wrote from
/// <c>Samples/RDWebHooks</c>, whose only controller, <c>GreetingsController</c>, Implements <c>RDWeb.IRequestHook</c> and <c>RDWeb.IErrorHook</c>, and
/// whose action returns a <c>String</c>.
/// </summary>
[TestClass]
public sealed class RDWebHooksControllerTests
{
    // Fixtures/Compose-Fixtures.ps1 rewrites it from the project's source.
    private static readonly string Composition = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RDWebHooks.rdcomposition");

    private static RDWebHostApplication s_host = null!;
    private static RunningApplication s_app = null!;

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static async Task StartAsync(TestContext context)
    {
        s_host = await RDWebHostApplication.CreateAsync(
            new WebApplicationOptions
            {
                Args = ["--RDWeb:Composition", Composition],
                ContentRootPath = AppContext.BaseDirectory,
                EnvironmentName = "Production",
            },
            context.CancellationToken);
        s_host.Application.Urls.Add("http://127.0.0.1:0");
        s_app = await RunningApplication.StartAsync(s_host.Application, _ => { }, context.CancellationToken);
    }

    [ClassCleanup]
    public static async Task StopAsync()
    {
        await s_app.DisposeAsync();
        await s_host.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, string? MediaType, JsonNode? Body)> GetAsync(string path, string? client)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        if (client is not null)
        {
            message.Headers.Add("X-Client", client);
        }

        using var response = await s_app.Client.SendAsync(message, TestContext.CancellationToken);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType,
            JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.CancellationToken)));
    }

    [TestMethod]
    public async Task ARequestHookThatGivesAResult_IsTheResponse()
    {
        var (status, mediaType, body) = await GetAsync("api/greetings/ada", client: null);

        Assert.AreEqual(HttpStatusCode.BadRequest, status, "with no X-Client header, OnRequest answers instead of the action");
        Assert.AreEqual("application/problem+json", mediaType);
        Assert.AreEqual("X-Client is missing.", (string?)body!["detail"]);
    }

    [TestMethod]
    public async Task ARequestHookThatGivesNothing_LetsTheActionAnswer()
    {
        var (status, _, body) = await GetAsync("api/greetings/ada", client: "tests");

        Assert.AreEqual(HttpStatusCode.OK, status);
        Assert.AreEqual("Hello, ada.", (string?)body);
    }

    [TestMethod]
    public async Task AnErrorHook_AnswersTheActionsRunTimeError()
    {
        var (status, mediaType, body) = await GetAsync("api/greetings/nobody", client: "tests");

        Assert.AreEqual((HttpStatusCode)422, status, "OnError's result, where a controller with no error hook answers 500");
        Assert.AreEqual("application/problem+json", mediaType);
        Assert.AreEqual("Error 5: Nobody has no name.", (string?)body!["detail"], "the number and the description the action raised");
    }
}
