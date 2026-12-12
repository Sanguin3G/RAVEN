namespace Raven.Api.Tests;

/// <summary>Answers HTTP requests from a function, for provider adapters under test.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> respond;

    public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => this.respond = request => Task.FromResult(respond(request));

    private StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond, bool _) => this.respond = respond;

    public static StubHandler Async(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) => new(respond, true);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
}
