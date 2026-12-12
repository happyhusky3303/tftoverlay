using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class TftSnapshotPublisher : IDisposable
{
    private readonly BlockingCollection<string> pending;
    private readonly CancellationTokenSource stop;
    private readonly HttpClient client;
    private readonly Task sender;
    private readonly TftOverlayServer overlay;
    private string previous;

    public TftSnapshotPublisher(Uri postUrl, TftOverlayServer overlay = null)
    {
        this.overlay = overlay;
        if (postUrl == null)
            return;

        pending = new BlockingCollection<string>(32);
        stop = new CancellationTokenSource();
        client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        client.Timeout = TimeSpan.FromSeconds(5);
        sender = Task.Run(() => SendPending(postUrl));
    }

    public void Reset()
    {
        previous = null;
        if (overlay != null)
            overlay.SetSnapshot(null);
    }

    public void Publish(string json)
    {
        if (string.Equals(previous, json, StringComparison.Ordinal))
            return;

        Console.WriteLine(json);
        previous = json;
        if (overlay != null)
            overlay.SetSnapshot(json);
        if (pending != null && !pending.TryAdd(json))
            Console.Error.WriteLine("Snapshot upload queue is full. The snapshot was printed locally.");
    }

    private async Task SendPending(Uri postUrl)
    {
        try
        {
            foreach (string json in pending.GetConsumingEnumerable(stop.Token))
            {
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, postUrl))
                    {
                        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                        using (HttpResponseMessage response = await client.SendAsync(
                            request, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                                Console.Error.WriteLine("Snapshot upload returned HTTP " + (int)response.StatusCode + ".");
                        }
                    }
                }
                catch (HttpRequestException)
                {
                    Console.Error.WriteLine("Snapshot upload failed due to a network error.");
                }
                catch (OperationCanceledException)
                {
                    if (stop.IsCancellationRequested)
                        throw;
                    Console.Error.WriteLine("Snapshot upload timed out.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Snapshot upload stopped before the queue drained.");
        }
    }

    public void Dispose()
    {
        if (pending == null)
            return;

        pending.CompleteAdding();
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            sender.GetAwaiter().GetResult();
        }
        finally
        {
            client.Dispose();
            stop.Dispose();
            pending.Dispose();
        }
    }
}
