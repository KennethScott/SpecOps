using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace SpecOps.E2E;

public static class PageExtensions
{
    /// <summary>Opens an app page and waits until it's interactive (see <see cref="SpecOpsApp.WaitForInteractiveAsync"/>).</summary>
    public static async Task GotoInteractiveAsync(this IPage page, string url)
    {
        ArgumentNullException.ThrowIfNull(page);
        await page.GotoAsync(url);
        await SpecOpsApp.WaitForInteractiveAsync(page);
    }

    /// <summary>
    /// Imitates a slow, uneven connection: from the next page load, Blazor's messages arrive late but in order.
    /// </summary>
    public static Task DelayServerMessagesAsync(this IPage page, int maxMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(page);
        return page.RouteWebSocketAsync(new Regex("/_blazor"), browser =>
        {
            var server = browser.ConnectToServer();
            browser.OnMessage(Delayed(server));
            server.OnMessage(Delayed(browser));
        });

        Action<IWebSocketFrame> Delayed(IWebSocketRoute target)
        {
            var messages = Channel.CreateUnbounded<IWebSocketFrame>();
            _ = Task.Run(async () =>
            {
                await foreach (var message in messages.Reader.ReadAllAsync())
                {
                    await Task.Delay(Random.Shared.Next(maxMilliseconds + 1));
                    if (message.Binary is { } bytes)
                    {
                        target.Send(bytes);
                    }
                    else
                    {
                        target.Send(message.Text!);
                    }
                }
            });
            return message => messages.Writer.TryWrite(message);
        }
    }
}
