using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HPEngine.Lua
{
    /// <summary>
    /// The web requests of all mods. This is a security boundary: a mod reaches only the hosts on its list, once the player has allowed them, and
    /// nothing in the player's home network, whatever those hosts answer and whatever their names lead to.
    ///
    /// Send, Cancel and DeliverDue are for the game-logic thread and never wait. The rest runs on threads of the pool, which do not keep the
    /// game from ending.
    /// </summary>
    sealed class HttpClientHost : IDisposable
    {
        internal const int MaxPosted = 256 << 10;
        /// <summary>In place of a text to post that is longer.</summary>
        internal static readonly byte[] TooLong = new byte[MaxPosted + 1];
        const int MaxReply = 1 << 20, MaxAddress = 8000, MaxHeadersKb = 32;
        const int MaxRedirects = 3, MaxAtOnce = 4, MaxPerMinute = 60;
        const long Minute = 60_000;

        /// <summary>An error that the script gets as it is.</summary>
        sealed class RequestException : Exception
        {
            public RequestException(string message) : base(message) { }
        }

        /// <summary>Host: in normal form, as in Address, which is what is connected to.</summary>
        readonly record struct Target(Uri Address, string Host)
        {
            public bool IsThisPc => NetworkHost.IsThisPc(Host);
            public bool IsSecure => Address.Scheme == Uri.UriSchemeHttps;
            public bool IsListed(IReadOnlyList<string> hosts) => NetworkHost.IsListed(hosts, Host, Address.Port, Address.IsDefaultPort);
            public string Shown => Address == null ? "?" : Address.IsDefaultPort ? Host : $"{Host}:{Address.Port}";
        }

        sealed class Request
        {
            public string Mod, Method;
            public Target Target;
            public IReadOnlyList<string> Hosts;
            public byte[] Body;
            public bool Json;
            public Action<int, byte[], string> Done;
            /// <summary>Null for one that was refused before it began.</summary>
            public CancellationTokenSource Stop;
            /// <summary>Why it was cancelled, if the script is to hear of it.</summary>
            public string Withdrawn;
            /// <summary>For the log: the hosts it was led to.</summary>
            public string Trail;
        }

        readonly record struct Result(Request Request, int Status, byte[] Reply, string Error);

        readonly Action<string, string> _log;
        /// <summary>Real time in milliseconds.</summary>
        readonly Func<long> _clock;
        readonly Lazy<HttpMessageInvoker> _client;
        /// <summary>Not delivered yet. Only the game-logic thread touches it.</summary>
        readonly List<Request> _open = new();
        readonly ConcurrentQueue<Result> _results = new();

        /// <summary>One mod's last minute. A reload does not forget it.</summary>
        sealed class Traffic
        {
            /// <summary>When its requests began.</summary>
            public readonly Queue<long> Begun = new();
            /// <summary>Since when refused requests are counted, how many the log has, and how many it was spared.</summary>
            public long Since;
            public int Logged, Hidden;
        }
        readonly Dictionary<string, Traffic> _traffic = new(StringComparer.OrdinalIgnoreCase);
        static readonly HttpRequestOptionsKey<CancellationToken> StopKey = new("stop");

        // For tests, before the first request.
        internal TimeSpan Timeout = TimeSpan.FromSeconds(10);
        internal Func<string, CancellationToken, Task<IPAddress[]>> Resolve = Dns.GetHostAddressesAsync;
        internal Func<IPEndPoint, CancellationToken, Task<Stream>> Dial = DialSocket;
        internal Func<IReadOnlyList<IPAddress>> OwnAddresses = AddressesOfThisPc;
        /// <summary>Trusted instead of the system's certificates.</summary>
        internal X509Certificate2 TestRoot;
        internal Action<X509Certificate2, X509Certificate2Collection> AddRoot = WindowsRoots.Add;
        internal bool HasClient => _client.IsValueCreated;

        /// <param name="log">Gets the mod and a line about each request.</param>
        public HttpClientHost(Action<string, string> log, Func<long> clock)
        {
            (_log, _clock) = (log, clock);
            _client = new(NewClient);
        }

        // ---- game-logic thread ----

        /// <summary>
        /// Begins a request. done(status, reply, error) runs in a later DeliverDue, also for a request that is refused, but not after Cancel. json: whether the
        /// body is JSON.
        /// </summary>
        public void Send(string mod, IReadOnlyList<string> hosts, bool approved, string method, string url, byte[] body, bool json, Action<int, byte[], string> done)
        {
            var request = new Request { Mod = mod, Method = method, Hosts = hosts, Json = json, Done = done };
            _open.Add(request);
            try
            {
                request.Target = Read(url, null);
                request.Trail = request.Target.Shown;
                if (!request.Target.IsListed(hosts)) throw new RequestException($"mod.ini does not list this host: it needs the line Host={request.Target.Shown} under [Network]");
                if (!approved) throw new RequestException($"the player has not allowed this mod to use the network: type luaallow {mod} in the game console");
                if (body?.Length > MaxPosted) throw new RequestException($"more than {MaxPosted >> 10} KB cannot be posted");
                if (_open.Count(r => r.Stop != null && Same(r.Mod, mod)) >= MaxAtOnce) throw new RequestException($"{MaxAtOnce} requests of this mod are already running");
                var begun = TrafficOf(mod).Begun;
                long now = _clock();
                while (begun.TryPeek(out long first) && now - first >= Minute) begun.Dequeue();
                if (begun.Count >= MaxPerMinute) throw new RequestException($"a mod can make at most {MaxPerMinute} requests in a minute");
                begun.Enqueue(now);
                request.Body = body;
            }
            catch (RequestException e)
            {
                _results.Enqueue(new(request, 0, null, e.Message));
                return;
            }
            request.Stop = new CancellationTokenSource(Timeout);
            var stop = request.Stop.Token;
            _ = Task.Run(() => Run(request, stop), CancellationToken.None);
        }

        /// <summary>Ends all requests of a mod. Without a reason nobody hears of them again, else the script gets it as the error.</summary>
        public void Cancel(string mod, string reason = null)
        {
            foreach (var request in _open.Where(r => Same(r.Mod, mod)).ToArray())
            {
                if (request.Stop != null) _ = request.Stop.CancelAsync();
                if (reason == null) Close(request, "cancelled");
                else if (request.Stop != null)
                {
                    request.Withdrawn = reason;
                    _results.Enqueue(new(request, 0, null, reason));
                }
            }
        }

        /// <summary>Hands over what has come in, until goOn says no: the rest waits for the next time. What a callback begins is not among it.</summary>
        public void DeliverDue(Func<bool> goOn)
        {
            foreach (var (mod, traffic) in _traffic) EndMinute(mod, traffic);
            for (int count = _results.Count; count > 0 && goOn() && _results.TryDequeue(out var result); count--)
            {
                var request = result.Request;
                if (!_open.Contains(request)) continue;
                string error = request.Withdrawn ?? result.Error;
                Close(request, error ?? result.Status.ToString());
                if (error == null) request.Done(result.Status, result.Reply, null);
                else request.Done(0, null, error);
            }
        }

        void Close(Request request, string result)
        {
            _open.Remove(request);
            if (request.Stop == null)
            {
                var traffic = TrafficOf(request.Mod);
                EndMinute(request.Mod, traffic);
                if (traffic.Logged == 0) traffic.Since = _clock();
                if (traffic.Logged == MaxPerMinute)
                {
                    traffic.Hidden++;
                    return;
                }
                traffic.Logged++;
            }
            _log(request.Mod, $"{request.Method} {Volatile.Read(ref request.Trail) ?? "?"}: {result}");
        }

        Traffic TrafficOf(string mod) => _traffic.TryGetValue(mod, out var traffic) ? traffic : _traffic[mod] = new();

        void EndMinute(string mod, Traffic traffic)
        {
            if (traffic.Logged == 0 || _clock() - traffic.Since < Minute) return;
            if (traffic.Hidden > 0) _log(mod, $"{traffic.Hidden} more refused requests in that minute");
            traffic.Logged = traffic.Hidden = 0;
        }

        public void Dispose()
        {
            foreach (var request in _open) _ = request.Stop?.CancelAsync();
            _open.Clear();
            if (_client.IsValueCreated) _client.Value.Dispose();
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---- addresses ----

        /// <summary>The address of a request, or of a redirect from another one. A RequestException for one that is never allowed.</summary>
        static Target Read(string url, Uri from)
        {
            const string bad = "this is not a web address";
            if (url.Length > MaxAddress) throw new RequestException($"the address is longer than {MaxAddress} characters");
            if (!(from == null ? Uri.TryCreate(url, UriKind.Absolute, out var given) : Uri.TryCreate(from, url, out given))) throw new RequestException(bad);
            if (given.Scheme != Uri.UriSchemeHttps && given.Scheme != Uri.UriSchemeHttp) throw new RequestException("only https and http addresses can be reached");
            if (given.UserInfo.Length > 0) throw new RequestException("an address with a user name is not allowed");
            if (NetworkHost.Normal(given.Host) is not string host) throw new RequestException(bad);
            var target = new Target(new UriBuilder(given) { Host = host, Fragment = "" }.Uri, host);
            if (NetworkHost.Normal(target.Address.Host) != host) throw new RequestException(bad);
            if (!target.IsSecure && !target.IsThisPc) throw new RequestException("http is only for this PC (localhost, 127.0.0.1, [::1]): use https");
            return target;
        }

        static readonly IPNetwork[] NotPublic = Array.ConvertAll(new[]
        {
            // This network, private, shared by a provider's customers, this PC, link-local, private
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12",
            // Protocols, documentation, AS112, AMT, 6to4 relays, private, AS112, benchmarks, documentation
            "192.0.0.0/24", "192.0.2.0/24", "192.31.196.0/24", "192.52.193.0/24", "192.88.99.0/24", "192.168.0.0/16", "192.175.48.0/24", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24",
            // Multicast, reserved and broadcast
            "224.0.0.0/4", "240.0.0.0/4",
            // Protocols with Teredo, documentation, 6to4, AS112, the old test network, documentation
            "2001::/23", "2001:db8::/32", "2002::/16", "2620:4f:8000::/48", "3ffe::/16", "3fff::/20",
        }, text => IPNetwork.Parse(text));
        /// <summary>Everything else of IPv6 is special or not given out. The second carries an IPv4 address in its last 32 bits (NAT64).</summary>
        static readonly IPNetwork Unicast6 = IPNetwork.Parse("2000::/3"), Nat64 = IPNetwork.Parse("64:ff9b::/96");

        /// <summary>
        /// Whether an address is on the public internet. own: those of this PC. What shares their first 64 bits is in the same home, although its IPv6
        /// address looks public.
        /// </summary>
        internal static bool IsPublic(IPAddress address, IReadOnlyList<IPAddress> own)
        {
            if (address.IsIPv4MappedToIPv6) return false;
            if (address.AddressFamily == AddressFamily.InterNetwork) return !NotPublic.Any(net => net.Contains(address)) && !own.Contains(address);
            var bytes = address.GetAddressBytes();
            if (Nat64.Contains(address)) return IsPublic(new IPAddress(bytes.AsSpan(12)), own);
            // ISATAP: the last 32 bits are an IPv4 address that the packets would go to.
            if (bytes[8] is 0 or 2 && bytes[9] == 0 && bytes[10] == 0x5e && bytes[11] == 0xfe) return false;
            return address.ScopeId == 0 && Unicast6.Contains(address) && !NotPublic.Any(net => net.Contains(address))
                && !own.Any(mine => mine.AddressFamily == AddressFamily.InterNetworkV6 && mine.GetAddressBytes().AsSpan(0, 8).SequenceEqual(bytes.AsSpan(0, 8)));
        }

        static IReadOnlyList<IPAddress> AddressesOfThisPc()
            => NetworkInterface.GetAllNetworkInterfaces().SelectMany(card => card.GetIPProperties().UnicastAddresses).Select(own => own.Address).ToArray();

        // ---- pool threads ----

        HttpMessageInvoker NewClient()
        {
            // Only makes the check stricter: certificates name addresses where the system would fetch missing ones, and those can be in the home network.
            var policy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };
            if (TestRoot != null)
            {
                policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                policy.CustomTrustStore.Add(TestRoot);
            }
            return new HttpMessageInvoker(new SocketsHttpHandler
            {
                UseProxy = false,
                UseCookies = false,
                AllowAutoRedirect = false,
                Credentials = null,
                PreAuthenticate = false,
                ActivityHeadersPropagator = null,
                AutomaticDecompression = DecompressionMethods.All,
                MaxResponseHeadersLength = MaxHeadersKb,
                MaxResponseDrainSize = 0,
                PooledConnectionLifetime = TimeSpan.Zero,   // a connection for each request, so that each is checked
                SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy, RemoteCertificateValidationCallback = IsTrusted },
                ConnectCallback = Connect,
            });
        }

        /// <summary>
        /// .NET's own check decides. Only when it knows no root for the certificate, Windows gets the chance to add one that it trusts, and the same
        /// check runs once more.
        /// </summary>
        bool IsTrusted(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
        {
            if (errors == SslPolicyErrors.None) return true;
            if (!OperatingSystem.IsWindows() || errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is not X509Certificate2 own || chain == null
                || chain.ChainStatus.Any(status => status.Status is not (X509ChainStatusFlags.PartialChain or X509ChainStatusFlags.UntrustedRoot))) return false;
            AddRoot(own, chain.ChainPolicy.ExtraStore);
            using var again = new X509Chain { ChainPolicy = chain.ChainPolicy.Clone() };
            return again.Build(own);
        }

        async Task Run(Request request, CancellationToken stop)
        {
            Result result;
            try
            {
                // WaitAsync: also if something in there does not listen to the token.
                var (status, reply) = await Follow(request, stop).WaitAsync(stop);
                result = new(request, status, reply, null);
            }
            catch (Exception e) { result = new(request, 0, null, Describe(e)); }
            _results.Enqueue(result);
        }

        /// <summary>Sends the request and follows redirects.</summary>
        async Task<(int Status, byte[] Reply)> Follow(Request request, CancellationToken stop)
        {
            var target = request.Target;
            string method = request.Method;
            var body = request.Body;
            for (int redirects = 0; ; redirects++)
            {
                using var message = new HttpRequestMessage(new HttpMethod(method), target.Address) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
                message.Options.Set(StopKey, stop);
                message.Headers.TryAddWithoutValidation("User-Agent", "HPEngine-Lua");
                if (body != null)
                {
                    message.Content = new ByteArrayContent(body);
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", request.Json ? "application/json" : "text/plain; charset=utf-8");
                }
                using var response = await _client.Value.SendAsync(message, stop);
                int status = (int)response.StatusCode;
                if (status is not (301 or 302 or 303 or 307 or 308) || !response.Headers.NonValidated.TryGetValues("Location", out var locations)) return (status, await ReadReply(response, stop));
                if (redirects == MaxRedirects) throw new RequestException($"redirected more than {MaxRedirects} times");
                target = Redirected(request, target, locations.First());
                Volatile.Write(ref request.Trail, $"{request.Trail} -> {target.Shown}");
                if (status > 303) continue;
                method = "GET";
                body = null;
            }
        }

        static Target Redirected(Request request, Target from, string location)
        {
            Target to;
            try { to = Read(location, from.Address); }
            catch (RequestException e) { throw new RequestException("redirected, but " + e.Message); }
            if (from.IsSecure && !to.IsSecure) throw new RequestException("redirected from https to http, which is not allowed");
            if (to.IsThisPc && !from.IsThisPc) throw new RequestException("redirected to this PC, which is not allowed");
            if (!to.IsListed(request.Hosts)) throw new RequestException($"redirected to {to.Shown}, which mod.ini does not list");
            return to;
        }

        static async Task<byte[]> ReadReply(HttpResponseMessage response, CancellationToken stop)
        {
            using var stream = await response.Content.ReadAsStreamAsync(stop);
            var reply = new MemoryStream();
            var buffer = new byte[16 << 10];
            while (await stream.ReadAsync(buffer, stop) is > 0 and var count)
            {
                if (reply.Length + count > MaxReply) throw new RequestException($"the reply is larger than {MaxReply >> 20} MB");
                reply.Write(buffer, 0, count);
            }
            return reply.ToArray();
        }

        /// <summary>Looks the name up, checks every address, and connects to one that was checked.</summary>
        async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken stop)
        {
            // The handler's token does not end with the request.
            if (!context.InitialRequestMessage.Options.TryGetValue(StopKey, out var ended)) throw new InvalidOperationException("a request without its token");
            using var both = CancellationTokenSource.CreateLinkedTokenSource(stop, ended);
            stop = both.Token;
            string host = NetworkHost.Normal(context.DnsEndPoint.Host.Contains(':') ? $"[{context.DnsEndPoint.Host.Trim('[', ']')}]" : context.DnsEndPoint.Host);
            IPAddress[] addresses;
            if (host == "localhost") addresses = new[] { IPAddress.Loopback, IPAddress.IPv6Loopback };   // not looked up: the answer could be another PC
            else if (IPAddress.TryParse(host, out var literal)) addresses = new[] { literal };
            else
            {
                try { addresses = await Resolve(host, stop).WaitAsync(stop); }
                catch (SocketException) { throw new RequestException($"{host} was not found"); }
            }
            if (!NetworkHost.IsThisPc(host))
            {
                var own = OwnAddresses();
                addresses = addresses.Where(address => IsPublic(address, own)).ToArray();
                if (addresses.Length == 0) throw new RequestException($"{host} is not on the public internet");
            }
            // IPv4 first: where IPv6 does not work, trying it can take all the time there is.
            foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6))
            {
                stop.ThrowIfCancellationRequested();
                try { return await Dial(new IPEndPoint(address, context.DnsEndPoint.Port), stop); }
                catch (SocketException) { }
            }
            throw new RequestException($"cannot connect to {host}");
        }

        static async Task<Stream> DialSocket(IPEndPoint address, CancellationToken stop)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, stop);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        /// <summary>The error for the script. Texts of .NET stay out: they can hold parts of the reply and names of this PC.</summary>
        string Describe(Exception e)
        {
            for (var inner = e; inner != null; inner = inner.InnerException)
            {
                if (inner is RequestException) return inner.Message;
                if (inner is AuthenticationException) return "the host has no valid certificate, or no secure connection could be made";
                if (inner is HttpRequestException { HttpRequestError: HttpRequestError.ConfigurationLimitExceeded }) return $"the headers of the reply are larger than {MaxHeadersKb} KB";
            }
            return e is OperationCanceledException ? $"it took longer than {Timeout.TotalSeconds:0} seconds" : "the connection was lost, or the reply was not understood";
        }
    }
}
