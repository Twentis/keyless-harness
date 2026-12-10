using Microsoft.Extensions.Hosting;

namespace KeylessHarness;

/// <summary>
/// The program decides itself when to stop (/exit, the window closing, Ctrl+C, SIGTERM). The default console lifetime
/// would hook process exit and wait for the web host there, which blocks Environment.Exit.
/// </summary>
public sealed class NullLifetime : IHostLifetime
{
    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
