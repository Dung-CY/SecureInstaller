namespace Installer.Server.Vault;

/// <summary>A pool of download slots. Signed-in package blobs use <see cref="DownloadSlots"/>; the unauthenticated app release zip uses
/// its own <see cref="OpenDownloadSlots"/>, so a slow reader before login can never take a signed-in client's slot.</summary>
public class DownloadSlots(int count)
{
    readonly SemaphoreSlim _slots = new(count);

    public bool TryTake() => _slots.Wait(0);
    public void Release() => _slots.Release();

    /// <summary>The file with Range support, or 503 + Retry-After when every slot is taken. The slot is freed when the response has been written or has failed.</summary>
    public IResult Serve(string path, HttpContext ctx)
    {
        if (!TryTake())
        {
            ctx.Response.Headers.RetryAfter = "10";
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        return new SlotFile(Results.File(path, "application/octet-stream", enableRangeProcessing: true), this);
    }

    sealed class SlotFile(IResult inner, DownloadSlots slots) : IResult
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            try { await inner.ExecuteAsync(ctx); }
            finally { slots.Release(); }
        }
    }
}

/// <summary>The pool for downloads that need no login (the app release zip), the same size as the signed-in one.</summary>
public sealed class OpenDownloadSlots(int count) : DownloadSlots(count);
