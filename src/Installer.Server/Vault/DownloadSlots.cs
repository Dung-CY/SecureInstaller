namespace Installer.Server.Vault;

/// <summary>The one pool of download slots shared by package blobs and the (unauthenticated) app release zip,
/// so pre-login downloads cannot starve signed-in clients.</summary>
public sealed class DownloadSlots(int count)
{
    readonly SemaphoreSlim _slots = new(count);

    /// <summary>The file with Range support, or 503 + Retry-After when every slot is taken. The slot is freed when the response has been written or has failed.</summary>
    public IResult Serve(string path, HttpContext ctx)
    {
        if (!_slots.Wait(0))
        {
            ctx.Response.Headers.RetryAfter = "10";
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        return new SlotFile(Results.File(path, "application/octet-stream", enableRangeProcessing: true), _slots);
    }

    sealed class SlotFile(IResult inner, SemaphoreSlim slots) : IResult
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            try { await inner.ExecuteAsync(ctx); }
            finally { slots.Release(); }
        }
    }
}
