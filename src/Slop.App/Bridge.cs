using System.Text.Json;
using System.Windows.Threading;
using Slop.Core.Common;
using Slop.Core.Speech;

namespace Slop.App;

/// <summary>
/// Connects the page with the program through window messages. There is no local web server,
/// so other programs and web sites cannot reach the agent.
/// </summary>
internal sealed class Bridge : IDisposable
{
    private readonly AppServices _services;
    private readonly AppApi _api;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string> _post;
    private readonly CancellationTokenSource _closing = new();

    public Bridge(AppServices services, MainWindow window, Dispatcher dispatcher, Action<string> post)
    {
        _services = services;
        _api = new AppApi(services, window);
        _dispatcher = dispatcher;
        _post = post;
        services.EventPublished += SendEvent;
    }

    /// <param name="files">Paths of files the user has dropped or picked. They come from the browser, not from the page.</param>
    public void Receive(string json, IReadOnlyList<string> files)
    {
        var request = JsonSerializer.Deserialize<Request>(json, Json.App);
        if (request != null)
        {
            _ = Task.Run(() => AnswerAsync(request, files));
        }
    }

    public void Dispose()
    {
        _services.EventPublished -= SendEvent;
        _closing.Cancel();
    }

    private async Task AnswerAsync(Request request, IReadOnlyList<string> files)
    {
        try
        {
            var result = await _api.CallAsync(request.Method, request.Params, files, _closing.Token);
            Send(new { id = request.Id, result });
        }
        catch (OperationCanceledException)
        {
            Send(new { id = request.Id, error = "Действие отменено.", isCancelled = true });
        }
        catch (Exception exception)
        {
            if (exception is not UserException)
            {
                _services.Log.Add(ActivityLog.Error, $"{request.Method}: {exception.Message}");
            }

            Send(new { id = request.Id, error = exception.Message, needsSpeech = exception is SpeechModelMissingException });
        }
    }

    private void SendEvent(string name, object content) => Send(new { @event = name, content });

    private void Send(object message)
    {
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        var json = JsonSerializer.Serialize(message, Json.App);
        _dispatcher.BeginInvoke(() =>
        {
            if (!_closing.IsCancellationRequested)
            {
                _post(json);
            }
        });
    }

    private sealed record Request
    {
        public int Id { get; init; }
        public string Method { get; init; } = "";
        public JsonElement Params { get; init; }
    }
}
