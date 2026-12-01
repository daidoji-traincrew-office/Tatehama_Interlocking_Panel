// The transport test supplies an already connected local HubConnection.
// Real browser authentication and token storage must never run in this test project.
namespace Tatehama_Interlocking_Panel.Communication;

internal sealed class AuthenticationSession : IAsyncDisposable
{
    public AuthenticationSession(Uri _) => throw new NotSupportedException("Authentication is outside this transport test.");
    public Task AuthenticateAsync(CancellationToken _) => throw new NotSupportedException();
    public Task<string> GetAccessTokenAsync(CancellationToken _) => throw new NotSupportedException();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
