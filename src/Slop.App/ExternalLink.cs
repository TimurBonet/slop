using System.Diagnostics;

namespace Slop.App;

internal static class ExternalLink
{
    /// <summary>
    /// Opens web pages only: an answer of the model may contain a link such as file:// or ms-settings:,
    /// which would start a program.
    /// </summary>
    public static void Open(string address)
    {
        var isWebPage = Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        if (isWebPage)
        {
            using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
        }
    }
}
