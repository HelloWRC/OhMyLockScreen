using OhMyLockScreen.Shared.Models.Http;

namespace OhMyLockScreen.Services.Http;

internal static class HttpRootPage
{
    private static readonly byte[] Html = """
        <!doctype html>
        <html lang="en">
        <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>OMLS</title>
            <style>
                body {
                    display: grid;
                    place-items: center;
                    min-height: 100dvh;
                    margin: 0;
                    font: 600 min(64px, 12vw) / 1.2 "Segoe UI", system-ui, sans-serif;
                    white-space: nowrap;
                }
            </style>
        </head>
        <body>Hello, OMLS!</body>
        </html>
        """u8.ToArray();

    public static Task HandleAsync(LocalHttpContext context)
    {
        context.Response.Headers.Set("Cache-Control", "no-store");
        return context.Response.WriteBytesAsync(200, "text/html; charset=utf-8", Html, context.RequestAborted).AsTask();
    }
}
