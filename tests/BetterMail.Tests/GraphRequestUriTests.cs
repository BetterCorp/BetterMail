using System.Net;
using BetterMail.Core;
using BetterMail.Microsoft365;

namespace BetterMail.Tests;

public sealed class GraphRequestUriTests
{
    [Theory]
    [InlineData("me/messages?$skiptoken=opaque%2Bvalue", "https://graph.microsoft.com/v1.0/me/messages?$skiptoken=opaque%2Bvalue")]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages?$deltatoken=opaque", "https://graph.microsoft.com/v1.0/me/messages?$deltatoken=opaque")]
    public void PreservesGraphContinuations(string endpoint, string expected) =>
        Assert.Equal(expected, GraphRequestUri.Resolve(endpoint).AbsoluteUri);

    [Theory]
    [InlineData("https://example.com/v1.0/me/messages")]
    [InlineData("http://graph.microsoft.com/v1.0/me/messages")]
    [InlineData("https://graph.microsoft.com:8443/v1.0/me/messages")]
    [InlineData("https://graph.microsoft.com.example.com/v1.0/me/messages")]
    [InlineData("https://graph.microsoft.com@example.com/v1.0/me/messages")]
    [InlineData("https://user@graph.microsoft.com/v1.0/me/messages")]
    [InlineData("//example.com/v1.0/me/messages")]
    [InlineData("https://graph.microsoft.com/v1.0/me/messages#fragment")]
    public async Task RejectsUntrustedSyncCursorBeforeAcquiringTokenOrSending(string cursor)
    {
        var tokenRequests = 0;
        var handler = new RecordingHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/") };
        var provider = new Microsoft365MailProvider((_, _) =>
        {
            tokenRequests++;
            return Task.FromResult("test-token");
        }, client);
        var account = new MailAccount(Microsoft365AuthService.Id, "account", "tenant", "user@example.com", "User", ProviderCapabilities.Mail);
        var mailbox = new Mailbox(account.AccountId, account.EmailAddress, "Primary");

        await Assert.ThrowsAsync<InvalidOperationException>(() => provider.SyncFolderAsync(
            account, mailbox, "inbox", cursor, TestContext.Current.CancellationToken));

        Assert.Equal(0, tokenRequests);
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData("https://example.com/v1.0/me/mailFolders", false)]
    [InlineData("https://graph.microsoft.com/v1.0/me/mailFolders?$skiptoken=opaque%2Bvalue", true)]
    public async Task ValidatesServerPaginationBeforeSendingCredentials(string nextLink, bool allowed)
    {
        var tokenRequests = 0;
        var handler = new RecordingHandler(nextLink);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://graph.microsoft.com/v1.0/") };
        var provider = new Microsoft365MailProvider((_, _) =>
        {
            tokenRequests++;
            return Task.FromResult("test-token");
        }, client);
        var account = new MailAccount(Microsoft365AuthService.Id, "account", "tenant", "user@example.com", "User", ProviderCapabilities.Mail);
        var mailbox = new Mailbox(account.AccountId, account.EmailAddress, "Primary");

        if (allowed)
        {
            Assert.Empty(await provider.GetFoldersAsync(account, mailbox, TestContext.Current.CancellationToken));
            Assert.Equal(nextLink, handler.RequestUris[1].AbsoluteUri);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetFoldersAsync(
                account, mailbox, TestContext.Current.CancellationToken));
        }

        // Successful discovery also resolves the five optional well-known folder aliases.
        Assert.Equal(allowed ? 7 : 1, handler.Requests);
        Assert.Equal(handler.Requests, tokenRequests);
    }

    private sealed class RecordingHandler(string? nextLink = null) : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            RequestUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Requests == 1 && nextLink is not null
                    ? System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        ["value"] = Array.Empty<object>(),
                        ["@odata.nextLink"] = nextLink
                    })
                    : request.RequestUri!.Query == "?$select=id"
                        ? "{\"id\":\"alias\"}"
                        : "{\"value\":[]}")
            });
        }
    }
}
