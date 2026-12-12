using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class TftOverlayServer : IDisposable
{
    private readonly TcpListener listener;
    private readonly string host;
    private readonly byte[] page;
    private readonly Task worker;
    private readonly object gate = new object();
    private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
    private string snapshot = "null";
    private long revision;
    private int eventStreams;
    private bool stopping;

    public TftOverlayServer(int port)
    {
        host = "127.0.0.1:" + port;
        using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("TftOverlay.html"))
        using (var buffer = new MemoryStream())
        {
            if (resource == null)
                throw new InvalidOperationException("Build with the embedded TftOverlay.html resource.");
            resource.CopyTo(buffer);
            page = buffer.ToArray();
        }

        listener = new TcpListener(IPAddress.Loopback, port);
        listener.ExclusiveAddressUse = true;
        try { listener.Start(); }
        catch (SocketException error)
        {
            listener.Stop();
            throw new InvalidOperationException("Could not start the OBS overlay at http://" + host + "/ " + error.Message, error);
        }

        worker = Task.Factory.StartNew(Serve, TaskCreationOptions.LongRunning);
        Console.Error.WriteLine("OBS overlay: http://" + host + "/");
    }

    public void SetSnapshot(string json)
    {
        lock (gate)
        {
            string next = json ?? "null";
            if (stopping || string.Equals(snapshot, next, StringComparison.Ordinal))
                return;
            snapshot = next;
            revision++;
            Monitor.PulseAll(gate);
        }
    }

    public static void Preview(int port, string json)
    {
        using (var stop = new ManualResetEvent(false))
        using (var server = new TftOverlayServer(port))
        {
            ConsoleCancelEventHandler cancel = (sender, args) => { args.Cancel = true; stop.Set(); };
            Console.CancelKeyPress += cancel;
            try
            {
                server.SetSnapshot(json);
                stop.WaitOne();
            }
            finally { Console.CancelKeyPress -= cancel; }
        }
    }

    private void Serve()
    {
        while (true)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch (SocketException) { break; }
            catch (InvalidOperationException) { break; }

            lock (gate)
            {
                if (stopping || clients.Count >= 16)
                {
                    client.Close();
                    continue;
                }
                clients.Add(client);
            }
            Task.Factory.StartNew(() => HandleClient(client), TaskCreationOptions.LongRunning);
        }
    }

    private void HandleClient(TcpClient client)
    {
        try { Respond(client.GetStream()); }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        finally
        {
            client.Close();
            lock (gate)
            {
                clients.Remove(client);
                Monitor.PulseAll(gate);
            }
        }
    }

    private void Respond(NetworkStream stream)
    {
        string headers = ReadHeaders(stream);
        if (headers == null)
            return;

        string[] lines = headers.Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] request = lines[0].Split(' ');
        bool trustedHost = Array.Exists(lines, line =>
            line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(line.Substring(5).Trim(), host, StringComparison.OrdinalIgnoreCase));

        if (request.Length != 3 || !trustedHost)
            Write(stream, "400 Bad Request", "text/plain", new byte[0]);
        else if (request[0] != "GET")
            Write(stream, "405 Method Not Allowed", "text/plain", new byte[0]);
        else if (request[1] == "/")
            Write(stream, "200 OK", "text/html; charset=utf-8", page);
        else if (request[1] == "/snapshot")
        {
            string current;
            lock (gate)
                current = snapshot;
            Write(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(current));
        }
        else if (request[1] == "/events")
            StreamEvents(stream);
        else
            Write(stream, "404 Not Found", "text/plain", new byte[0]);
    }

    private void StreamEvents(NetworkStream stream)
    {
        bool accepted;
        lock (gate)
        {
            accepted = !stopping && eventStreams < 8;
            if (accepted)
                eventStreams++;
        }
        if (!accepted)
        {
            Write(stream, "503 Service Unavailable", "text/plain", new byte[0]);
            return;
        }

        try
        {
            stream.WriteTimeout = 2000;
            WriteUtf8(stream, "HTTP/1.1 200 OK\r\nConnection: close\r\nCache-Control: no-store\r\n" +
                "Content-Type: text/event-stream; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\n\r\n" +
                "retry: 1000\n\n");

            long sentRevision = -1;
            while (true)
            {
                string data = null;
                var heartbeat = Stopwatch.StartNew();
                lock (gate)
                {
                    while (!stopping && revision == sentRevision && heartbeat.ElapsedMilliseconds < 10000)
                        Monitor.Wait(gate, Math.Max(1, 10000 - (int)heartbeat.ElapsedMilliseconds));
                    if (stopping)
                        return;
                    if (revision != sentRevision)
                    {
                        data = snapshot;
                        sentRevision = revision;
                    }
                }

                // Socket writes stay outside the snapshot lock.
                if (data == null)
                    WriteUtf8(stream, ": heartbeat\n\n");
                else
                    WriteUtf8(stream, "data: " + data.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\ndata: ") + "\n\n");
            }
        }
        finally
        {
            lock (gate)
                eventStreams--;
        }
    }

    private static void WriteUtf8(NetworkStream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string ReadHeaders(NetworkStream stream)
    {
        // Bound header size and read time before dispatching a request.
        var buffer = new byte[8192];
        var clock = Stopwatch.StartNew();
        int length = 0;
        while (length < buffer.Length && clock.ElapsedMilliseconds < 2000)
        {
            stream.ReadTimeout = Math.Max(1, 2000 - (int)clock.ElapsedMilliseconds);
            int received = stream.Read(buffer, length, buffer.Length - length);
            if (received == 0)
                return null;

            int start = Math.Max(0, length - 3);
            length += received;
            for (int i = start; i + 3 < length; i++)
                if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                    return Encoding.ASCII.GetString(buffer, 0, i);
        }
        return null;
    }

    private static void Write(NetworkStream stream, string status, string type, byte[] body)
    {
        byte[] headers = Encoding.ASCII.GetBytes(
            "HTTP/1.1 " + status + "\r\nConnection: close\r\nCache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length + "\r\n\r\n");
        stream.WriteTimeout = 2000;
        stream.Write(headers, 0, headers.Length);
        stream.Write(body, 0, body.Length);
    }

    public void Dispose()
    {
        lock (gate)
        {
            stopping = true;
            Monitor.PulseAll(gate);
        }
        listener.Stop();
        worker.GetAwaiter().GetResult();
        lock (gate)
        {
            foreach (TcpClient client in clients)
                client.Close();
            while (clients.Count > 0)
                Monitor.Wait(gate);
        }
    }
}
