using Slop.Core.Files;
using Slop.Core.Speech;

namespace Slop.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        // Codecs wait for each other, so a helper must not work on the only thread of the window.
        return arguments.FirstOrDefault() switch
        {
            FileWorker.Argument => Task.Run(() => FileWorker.RunAsync(arguments[1..])).GetAwaiter().GetResult(),
            SpeechWorker.Argument => Task.Run(() => SpeechWorker.RunAsync(arguments[1..])).GetAwaiter().GetResult(),
            _ => new App().Run(),
        };
    }
}
