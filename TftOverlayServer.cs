using System;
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
    private string snapshot = "null";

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
        Volatile.Write(ref snapshot, json ?? "null");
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

            using (client)
            {
                try { Respond(client.GetStream()); }
                catch (IOException) { }
                catch (SocketException) { }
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
            Write(stream, "200 OK", "application/json; charset=utf-8",
                Encoding.UTF8.GetBytes(Volatile.Read(ref snapshot)));
        else
            Write(stream, "404 Not Found", "text/plain", new byte[0]);
    }

    private static string ReadHeaders(NetworkStream stream)
    {
        // OBS only needs two small GET endpoints. Bound header size and read time.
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
        listener.Stop();
        worker.GetAwaiter().GetResult();
    }
}
