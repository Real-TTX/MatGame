using System.Text;

namespace MatGame.Web;

/// <summary>Game documents can come from static files, embedded streams or Razor pages, without a shared layout.</summary>
public sealed class GamePageScripts(RequestDelegate next)
{
    private const string Script = """<script defer src="/js/game-fps.js"></script>""";

    public async Task InvokeAsync(HttpContext context, GameHost host)
    {
        var request = context.Request;
        var path = request.Path.Value;
        // Only buffer navigation to game pages. Leave assets, APIs, SignalR and downloads on the streaming path.
        if (!HttpMethods.IsGet(request.Method) || string.IsNullOrEmpty(path)
            || (Path.HasExtension(path) && !path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            || host.FindByPath(request.Path) is null || Identity.IsMachineRequest(request)
            || context.WebSockets.IsWebSocketRequest || request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var response = context.Response;
        var output = response.Body;
        using var buffer = new MemoryStream();
        try
        {
            response.Body = buffer;
            await next(context);
        }
        finally
        {
            response.Body = output;
        }

        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        if (response.StatusCode == StatusCodes.Status200OK
            && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true
            && !response.Headers.ContainsKey("Content-Encoding") && !response.Headers.ContainsKey("Content-Disposition"))
        {
            var html = Encoding.UTF8.GetString(bytes.Span);
            var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (end >= 0 && !html.Contains("/js/game-fps.js", StringComparison.Ordinal))
            {
                bytes = Encoding.UTF8.GetBytes(html.Insert(end, Script));
                response.ContentLength = bytes.Length;
                response.Headers.Remove("ETag");
                response.Headers.Remove("Last-Modified");
                response.Headers.Remove("Accept-Ranges");
            }
        }

        if (!bytes.IsEmpty)
        {
            await output.WriteAsync(bytes, context.RequestAborted);
        }
    }
}
