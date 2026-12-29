// A small web server for the tests of web requests, on 127.0.0.1 and a free port: http, or https with a certificate of its own.
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

sealed class TestServer : IDisposable
{
    readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    readonly SslStreamCertificateContext _certificate;
    readonly CancellationTokenSource _stop = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    /// <summary>Connections so far.</summary>
    public int Connections;

    public TestServer(X509Certificate2 certificate = null)
    {
        // offline: this side fetches no certificates either.
        if (certificate != null) _certificate = SslStreamCertificateContext.Create(certificate, null, offline: true);
        _listener.Start();
        _ = Accept();
    }

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }

    async Task Accept()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref Connections);
                _ = Task.Run(() => Serve(client));
            }
        }
        catch (Exception) { }   // stopped
    }

    async Task Serve(TcpClient client)
    {
        try
        {
            using (client)
            {
                Stream stream = client.GetStream();
                if (_certificate != null)
                {
                    var secure = new SslStream(stream);
                    await secure.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificateContext = _certificate }, _stop.Token);
                    stream = secure;
                }
                var read = new List<byte>();
                var one = new byte[1];
                while (!(read.Count > 3 && read[^1] == 10 && read[^3] == 10) && await stream.ReadAsync(one) == 1) read.Add(one[0]);
                string head = Encoding.Latin1.GetString(read.ToArray());
                string length = head.Split("\r\n").FirstOrDefault(line => line.StartsWith("Content-Length: "));
                var body = new byte[length == null ? 0 : int.Parse(length.Split(' ')[1])];
                await stream.ReadExactlyAsync(body);
                await Answer(stream, head, Encoding.Latin1.GetString(body));
                await stream.FlushAsync();
            }
        }
        catch (Exception) { }   // the other side went away, or did not trust the certificate
    }

    /// <summary>
    /// /echo: the request itself. /bytes: every byte once. /to/[status]/[address]: a redirect. /slow: never ends. /big, /chunked, /zip: 2 MB in three ways.
    /// /full: 1 MB. /headers: 40 KB of them. /cookie: sets one. Anything else: 404 with "no".
    /// </summary>
    async Task Answer(Stream stream, string head, string body)
    {
        string path = head.Split(' ')[1];
        async Task Send(string status, string headers, byte[] content, bool length = true)
            => await stream.WriteAsync(Encoding.Latin1.GetBytes($"HTTP/1.1 {status}\r\n{headers}{(length ? $"Content-Length: {content.Length}\r\n" : "")}Connection: close\r\n\r\n").Concat(content).ToArray());
        switch (path.Split('/', '?')[1])
        {
            case "echo": await Send("200 OK", "", Encoding.Latin1.GetBytes(head + body)); break;
            case "bytes": await Send("200 OK", "", Enumerable.Range(0, 256).Select(i => (byte)i).ToArray()); break;
            case "to": await Send(path.Split('/')[2] + " Moved", $"Location: {path.Split('/', 4)[3]}\r\n", new byte[0]); break;
            case "slow":
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\n"u8.ToArray());
                for (int i = 0; i < 1000; i++) { await stream.WriteAsync(new byte[1]); await Task.Delay(50, _stop.Token); }
                break;
            case "big": await Send("200 OK", "", new byte[2 << 20]); break;
            case "full": await Send("200 OK", "", new byte[1 << 20]); break;
            case "chunked": await Send("200 OK", "Transfer-Encoding: chunked\r\n", Encoding.Latin1.GetBytes("200000\r\n").Concat(new byte[2 << 20]).Concat(Encoding.Latin1.GetBytes("\r\n0\r\n\r\n")).ToArray(), length: false); break;
            case "zip":
                var packed = new MemoryStream();
                using (var zip = new GZipStream(packed, CompressionLevel.Optimal)) zip.Write(new byte[2 << 20]);
                await Send("200 OK", "Content-Encoding: gzip\r\n", packed.ToArray());
                break;
            case "headers": await Send("200 OK", string.Concat(Enumerable.Range(0, 40).Select(i => $"X{i}: {new string('x', 1000)}\r\n")), new byte[0]); break;
            case "cookie": await Send("200 OK", "Set-Cookie: a=b\r\n", new byte[0]); break;
            default: await Send("404 Not Found", "", "no"u8.ToArray()); break;
        }
    }

    /// <summary>A certificate for these names that vouches for itself. from: an address where that of its missing issuer is said to be.</summary>
    public static X509Certificate2 Certificate(string from, params string[] names)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=LuaTests", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var alternatives = new SubjectAlternativeNameBuilder();
        foreach (string name in names) alternatives.AddDnsName(name);
        request.CertificateExtensions.Add(alternatives.Build());
        var (start, end) = (DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        X509Certificate2 made;
        if (from == null) made = request.CreateSelfSigned(start, end);
        else
        {
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, new[] { from }));
            using var issuer = RSA.Create(2048);
            made = request.Create(new X500DistinguishedName("CN=Nobody"), X509SignatureGenerator.CreateForRSA(issuer, RSASignaturePadding.Pkcs1), start, end, new byte[] { 1, 2, 3 }).CopyWithPrivateKey(key);
        }
        // Windows cannot use a key that is only in memory for this.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    /// <summary>For the case network in the real game: writes its port to a file and serves until it is stopped, or for five minutes.</summary>
    public static int Serve(string portFile)
    {
        using var server = new TestServer();
        File.WriteAllText(portFile + ".tmp", server.Port.ToString());
        File.Move(portFile + ".tmp", portFile);
        Thread.Sleep(TimeSpan.FromMinutes(5));
        return 0;
    }
}
