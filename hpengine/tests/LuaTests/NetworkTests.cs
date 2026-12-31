// Web requests of mods (HPEngine.Lua/HttpClientHost.cs), who may make them (NetworkPermissions.cs, UETypedLine.cs) and hp.json (JsonText.cs). The only
// server is TestServer on this PC: other names get a made-up public address, and connections to it are led there.
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using HP1.UEScript;
using HPEngine.Lua;

static partial class Program
{
    /// <summary>One mod, A, with mod.ini and permission, and what its requests looked up and connected to.</summary>
    sealed class Net : IDisposable
    {
        const string Script = "function show(r, e) hp.message(r and r.status .. ' ' .. r.body or 'error ' .. e) end function get(u) hp.http.get(u, show) end "
            + "hp.on('key', function(file) if file:sub(1, 1) == 'A' then require(file) end end)";
        static X509Certificate2 _certificate;
        /// <summary>The environment names it as the proxy for everything. Set before the first request, because .NET reads that once.</summary>
        public static readonly TestServer Proxy = new();

        static Net()
        {
            foreach (string name in new[] { "http_proxy", "https_proxy", "all_proxy" }) Environment.SetEnvironmentVariable(name, $"http://127.0.0.1:{Proxy.Port}");
        }

        public readonly TestServer Http = new(), Https;
        public readonly Rig Rig;
        public readonly string Store = Path.Combine(_mod, Guid.NewGuid().ToString("N") + ".json");
        public readonly List<string> Lookups = new(), Dials = new();
        /// <summary>What a name leads to.</summary>
        public string[] Addresses = { "93.184.215.14" };
        /// <summary>How often Windows was to be asked for a root certificate. The real call could contact Microsoft.</summary>
        public int RootsAsked;
        public string ThisPc => $"localhost:{Http.Port}";

        /// <summary>hosts: for mod.ini. {pc} is this PC with the port of the server.</summary>
        public Net(string[] hosts, bool allow = true, X509Certificate2 certificate = null, string script = Script)
        {
            Https = new TestServer(certificate ?? (_certificate ??= TestServer.Certificate(null, "a.test", "b.test")));
            Rig = new Rig(Store, rig =>
            {
                Hosts(rig, hosts);
                var http = rig.Host.Http;
                http.TestRoot = _certificate;
                http.AddRoot = (_, _) => RootsAsked++;
                http.OwnAddresses = () => new[] { IPAddress.Parse("81.2.69.142"), IPAddress.Parse("2a02:1234:5678:9abc::17") };
                http.Resolve = (host, _) => { lock (Lookups) Lookups.Add(host); return Task.FromResult(Array.ConvertAll(Addresses, text => IPAddress.Parse(text))); };
                http.Dial = async (address, stop) =>
                {
                    lock (Dials) Dials.Add(address.ToString());
                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, IPAddress.IsLoopback(address.Address) ? address.Port : Https.Port), stop);
                    return new NetworkStream(socket, true);
                };
            }, script);
            if (allow) Allow();
        }

        public string Allow(string mod = "A") => Rig.Host.AllowNetwork(mod, _ => true);

        public void Hosts(Rig rig, params string[] hosts) => rig.Ini("A", "[Network]\n" + string.Concat(hosts.Select(host => $"Host={host.Replace("{pc}", ThisPc)}\n")));

        /// <summary>Ticks until this many messages have come.</summary>
        public string Said(int count = 1)
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            while (Rig.World.Messages.Count < count && time.ElapsedMilliseconds < 15_000)
            {
                Rig.Tick(0);
                Thread.Sleep(5);
            }
            return Rig.Said();
        }

        public string Get(string url)
        {
            Rig.Do("A", $"get('{url.Replace("{pc}", ThisPc)}')");
            return Said();
        }

        public void Dispose() { Rig.Host.Http.Dispose(); Http.Dispose(); Https.Dispose(); }
    }

    static void NetworkReplies()
    {
        using var net = new Net(new[] { "{pc}", "a.test" });
        string got = net.Get("http://{pc}/echo?x=1");
        Check("get", got == $"200 GET /echo?x=1 HTTP/1.1\r\nHost: {net.ThisPc}\r\nUser-Agent: HPEngine-Lua\r\nAccept-Encoding: gzip, deflate, br, zstd\r\n\r\n", got);
        Check("404", net.Get("http://{pc}/x") == "404 no");
        Check("https", net.Get("https://A.test/echo").StartsWith("200 GET /echo HTTP/1.1\r\nHost: a.test\r\n") && net.Dials[^1] == "93.184.215.14:443", string.Join(" ", net.Dials));

        void Posts(string text, string type, string body)
        {
            net.Rig.Do("A", $"hp.http.post('http://{net.ThisPc}/echo', {text}, show)");
            string said = net.Said();
            Check("post " + text, said.StartsWith("200 POST ") && said.Contains($"\r\nContent-Type: {type}\r\n") && said.EndsWith("\r\n\r\n" + body), said);
        }
        Posts("'a é'", "text/plain; charset=utf-8", "a Ã©");
        Posts("'a Ã©'", "text/plain; charset=utf-8", "a Ã©");   // UTF-8 already, as the body of a reply is
        Posts("hp.json.encode({n = 1})", "application/json", "{\"n\":1}");
        Posts("hp.json.encode({n = 1}) .. ' '", "text/plain; charset=utf-8", "{\"n\":1} ");

        net.Rig.Do("A", $"hp.http.get('http://{net.ThisPc}/bytes', function(r) for i = 1, 256 do if r.body:byte(i) ~= i - 1 then error(i) end end hp.message(#r.body) end)");
        Check("every byte arrives", net.Said() == "256");
        net.Get("http://{pc}/cookie");
        Check("no cookies", !net.Get("http://{pc}/echo").Contains("Cookie"));
        Check("1 MB is allowed", net.Get("http://{pc}/full").Length == (1 << 20) + 4);

        int thread = 0;
        net.Rig.World.OnMessage = _ => thread = Environment.CurrentManagedThreadId;
        net.Get("http://{pc}/x");
        Check("the callback runs on the thread of Tick", thread == Environment.CurrentManagedThreadId);

        string log = string.Join("\n", net.Rig.Log);
        Check("the log", log.Contains($"[lua] [A] GET {net.ThisPc}: 200") && log.Contains("[lua] [A] GET a.test: 200") && log.Contains($"[lua] [A] POST {net.ThisPc}: 200") && !log.Contains("echo") && !log.Contains("x=1"), log);
    }

    static void NetworkRefusals()
    {
        const string onlyPc = "http is only for this PC", notPublic = "is not on the public internet", notListed = "mod.ini does not list this host";
        // Listed and allowed: refused all the same.
        foreach (var (url, listed, error) in new[]
        {
            ("http://example.com", "example.com", onlyPc), ("http://10.0.0.1", "10.0.0.1", onlyPc), ("http://127.0.0.2/", "127.0.0.2", onlyPc),
            ("https://10.0.0.1", "10.0.0.1", notPublic), ("https://172.16.0.1", "172.16.0.1", notPublic), ("https://192.168.1.1", "192.168.1.1", notPublic),
            ("https://169.254.169.254", "169.254.169.254", notPublic), ("https://100.64.0.1", "100.64.0.1", notPublic), ("https://0.0.0.0", "0.0.0.0", notPublic), ("https://127.0.0.2", "127.0.0.2", notPublic),
            ("https://[fe80::1]", "[fe80::1]", notPublic), ("https://[fc00::1]", "[fc00::1]", notPublic), ("https://[::ffff:192.168.1.1]", "[::ffff:192.168.1.1]", notPublic), ("https://[::ffff:127.0.0.1]", "[::ffff:127.0.0.1]", notPublic),
            ("https://3232235777", "192.168.1.1", notPublic), ("https://0300.0250.1.1", "192.168.1.1", notPublic), ("https://0xc0.168.257", "192.168.1.1", notPublic), ("https://１９２.168.1.1", "192.168.1.1", notPublic),
            ("http://2130706433/", "a.test", notListed), ("https://b.test", "a.test", notListed), ("https://a.test:444", "a.test", notListed), ("https://a.test", "a.test:444", notListed), ("https://x.a.test", "a.test", notListed),
            ("file:///C:/x", "a.test", "only https and http"), ("ftp://a.test", "a.test", "only https and http"), ("https://me" + "@a.test", "a.test", "user name"), ("https://a.test" + "@b.test", "a.test", "user name"),
            ("a.test", "a.test", "not a web address"), ("", "a.test", "not a web address"), ("https://1.2.3.4.5/", "a.test", "not a web address"), ("https://a.test/" + new string('x', 9000), "a.test", "longer than 8000"),
        })
        {
            using var net = new Net(new[] { listed });
            string said = net.Get(url);
            Check("refused: " + url[..Math.Min(40, url.Length)], said.StartsWith("error ") && said.Contains(error) && net.Lookups.Count + net.Dials.Count == 0 && net.Http.Connections + net.Https.Connections == 0, said);
        }
        using (var net = new Net(new[] { "127.0.0.1" }))
            Check("this PC as one number, listed", net.Get("http://2130706433/").Length > 0 && net.Dials.SequenceEqual(new[] { "127.0.0.1:80" }), string.Join(" ", net.Dials));

        foreach (string address in new[] { "192.168.1.1", "127.0.0.1", "::1", "64:ff9b::c0a8:101" })
        {
            using var net = new Net(new[] { "a.test" }) { Addresses = new[] { address } };
            string said = net.Get("https://a.test/echo");
            Check("a name that leads to " + address, said == "error a.test is not on the public internet" && net.Dials.Count == 0, said);
        }

        using (var net = new Net(new[] { "{pc}", "a.test" }, allow: false))
        {
            Check("not allowed yet", net.Get("https://a.test/") == "error the player has not allowed this mod to use the network: type luaallow A in the game console");
            Check("nothing happened", !net.Rig.Host.Http.HasClient && net.Lookups.Count == 0 && !File.Exists(net.Store));
        }

        using (var net = new Net(new[] { "a.test" }) { Addresses = new[] { "192.168.1.1", "93.184.215.14", "fe80::1", "10.0.0.1" } })
            Check("only the public one of several addresses", net.Get("https://a.test/x") == "404 no" && net.Dials.SequenceEqual(new[] { "93.184.215.14:443" }), string.Join(" ", net.Dials));

        using (var net = new Net(new[] { "{pc}", "a.test" }))
            Check("proxy variables are ignored", net.Get("http://{pc}/x") + net.Get("https://a.test/x") == "404 no404 no" && Net.Proxy.Connections == 0, $"{Net.Proxy.Connections} connections");

        var own = new[] { IPAddress.Parse("81.2.69.142"), IPAddress.Parse("2a02:1234:5678:9abc::17") };
        foreach (string address in new[] { "0.1.2.3", "10.255.255.255", "100.127.255.255", "127.255.0.1", "169.254.0.1", "172.31.255.255", "192.0.0.8", "192.0.2.1", "192.88.99.1", "192.168.255.255", "198.19.0.1", "198.51.100.1",
            "203.0.113.1", "224.0.0.1", "239.1.1.1", "240.0.0.1", "255.255.255.255", "81.2.69.142", "::", "::1", "::10.0.0.1", "::8.8.8.8", "::ffff:8.8.8.8", "64:ff9b::a00:1", "64:ff9b:1::1", "100::1", "2001::1", "2001:0:808:808::1", "2001:db8::1",
            "2002:c0a8:101::1", "3fff::1", "5f00::1", "fc00::1", "fd12::1", "2606:4700::5efe:10.0.0.1", "2606:4700::200:5efe:8.8.8.8", "fe80::1", "fec0::1", "ff02::1", "2a02:1234:5678:9abc::1" })
            Check("not public: " + address, !HttpClientHost.IsPublic(IPAddress.Parse(address), own));
        foreach (string address in new[] { "8.8.8.8", "100.128.0.1", "172.32.0.1", "192.169.0.1", "223.255.255.255", "2606:4700::1", "2a02:1234:5678:9abd::1", "64:ff9b::808:808" })
            Check("public: " + address, HttpClientHost.IsPublic(IPAddress.Parse(address), own));

        using (var real = new HttpClientHost((_, _) => { }, () => 0)) Check("this PC's own addresses", real.OwnAddresses().Contains(IPAddress.Loopback));

        foreach (var (given, entry) in new[] { ("EXAMPLE.com.", "example.com"), ("Bücher.de:8443", "xn--bcher-kva.de:8443"), ("127.1", "127.0.0.1"), ("0x7f000001:80", "127.0.0.1:80"), ("[0:0::1]", "[::1]"), ("LOCALHOST.", "localhost"),
            ("a.1", null), ("a..b", null), ("a%2eb", null), ("a/b", null), ("a@b", null), ("a:0", null), ("a:65536", null), ("[fe80::1%251]", null), ("a#b", null), ("a?b", null) })
            Check("host " + given, NetworkHost.Entry(given) == entry, NetworkHost.Entry(given) ?? "null");
    }

    static void NetworkApproval()
    {
        using var net = new Net(new[] { "{pc}" }, allow: false);
        string url = "http://{pc}/x", denied = "error the player has not allowed this mod to use the network: type luaallow A in the game console";
        Check("before", net.Get(url) == denied);
        string shown = net.Allow("a");
        Check("the player sees the hosts", shown == $"A may now use the network, but only these hosts:\n  {net.ThisPc}\nTo take it back: luadeny A", shown);
        Check("allowed", net.Get(url) == "404 no");
        var again = new NetworkPermissions(net.Store, _ => { });
        Check("it is stored", again.IsApproved("A", new[] { net.ThisPc }) && !again.IsApproved("A", new[] { net.ThisPc, "b.test" }) && !again.IsApproved("B", new[] { net.ThisPc }));

        net.Hosts(net.Rig, "{pc}", "b.test");
        net.Rig.Reload("A");
        string said = net.Rig.Said();
        Check("another host in mod.ini: the player hears of it", said.Contains("luaallow A"), said);
        Check("another host in mod.ini", net.Get(url) == denied);
        net.Hosts(net.Rig, "{pc}");
        net.Rig.Reload("A");
        Check("the old list again", net.Get(url) == denied && !File.ReadAllText(net.Store).Contains("localhost"));

        net.Allow();
        net.Rig.Do("A", $"get('http://{net.ThisPc}/slow')");
        net.Rig.Host.DenyNetwork("A");
        Check("luadeny ends what is running", net.Said() == "error the player has taken back that this mod may use the network");
        Check("luadeny", net.Get(url) == denied);
        Check("a mod that is not there", net.Allow("B") == "no Lua mod 'B', did you mean 'A'?", net.Allow("B"));

        foreach (string damaged in new[] { "", "{", "null", "[]", "{\"A\": null}", $"{{\"A\": [\"{net.ThisPc}\"], \"a\": [\"{net.ThisPc}\"]}}", $"{{\"A\": [\"{net.ThisPc}\", null, \"" + new string('x', 1 << 20) + "\"]}" })
        {
            File.WriteAllText(net.Store, damaged);
            Check("a damaged list: " + damaged[..Math.Min(20, damaged.Length)], !new NetworkPermissions(net.Store, _ => { }).IsApproved("A", new[] { net.ThisPc }));
        }
        using (var stuck = new Net(new[] { "{pc}" }))
        {
            Directory.CreateDirectory(stuck.Store + ".tmp");   // nothing can be written now
            stuck.Hosts(stuck.Rig, "b.test");
            stuck.Rig.Reload("A");
            said = stuck.Rig.Said();
            Check("a withdrawal that cannot be stored", said.Contains("could not be stored"), said);
        }
        Check("no hosts, no list", new Rig("").Host.AllowNetwork("A", _ => true).Contains("does not ask for the network"));
    }

    /// <summary>luaallow counts only as typed by the player: here is what arrives at the keyboard, and the line that reaches the console.</summary>
    static void NetworkTypedLines()
    {
        // In the keys, < is Backspace, [X] another key, {F9} the one that opens the console, ^ a shortcut, ` what the console key itself types.
        const string allow = "luaallow Night Mode";
        foreach (var (name, keys, line, expected) in new[]
        {
            ("typed", allow, allow, allow), ("after the keys of the game", "wwd[Tilde]`" + allow, allow, allow), ("a longer line that ends like it", "say " + allow, allow, null), ("before the console opened", allow + "[Tilde]", allow, null), ("another opening key", "ww{F9}" + allow, allow, allow), ("corrected", "luaalow<<<llow Night Mode", allow, allow), ("spaces", " " + allow + " ", " " + allow + " ", allow),
            ("letters of other alphabets", "luaallow Дом é", "luaallow <> \u00e9", "luaallow Дом é"),
            ("a script changed the line", "lua 1+1", allow, null), ("another mod", "luaallow Good", "luaallow Evil", null), ("the start of what was typed", "luaallow Night Mode", "luaallow Night", null),
            ("the line was brought back", allow + "[Up]", allow, null), ("pasted", allow + "^", allow, null), ("changed in the middle", allow + "[Left]", allow, null), ("given up", allow + "[Escape]", allow, null),
            ("nothing typed", "", allow, null), ("an empty line", "", "", null),
        })
        {
            var typed = new UETypedLine();
            string shown = line.Replace("<>", new string("Дом".Select(c => (char)(byte)c).Where(c => !char.IsControl(c)).ToArray()));
            for (int i = 0; i < keys.Length; i++)
            {
                if (keys[i] == '[')
                {
                    int end = keys.IndexOf(']', i);
                    typed.KeyDown(keys[(i + 1)..end], false);
                    typed.KeyDone();
                    i = end;
                    continue;
                }
                if (keys[i] == '{')
                {
                    typed.KeyDown("F9", false, opens: true);
                    typed.KeyDone();
                    i = keys.IndexOf('}', i);
                    continue;
                }
                if (keys[i] != '`') typed.KeyDown(keys[i] == '^' ? "V" : keys[i] == '<' ? "Backspace" : "A", keys[i] == '^');
                typed.KeyDone();
                if (keys[i] != '^') typed.Char(keys[i] == '<' ? '\b' : keys[i]);
            }
            Check("before Enter: " + name, typed.Entered(shown) == null);
            typed.KeyDown("Enter", false);
            Check("typed line: " + name, typed.Entered(shown) == expected, typed.Entered(shown) ?? "null");
            typed.KeyDone();
            typed.KeyDown("Enter", false);
            Check("only once: " + name, typed.Entered(shown) == null);
        }

        using var net = new Net(new[] { "a.test" }, allow: false);
        string line2 = null;
        var driver = new LuaDriver(net.Rig.Host, () => "", () => false, _ => { }) { Typed = given => given == line2 ? given : null, Ask = _ => true };
        bool Allowed() => new NetworkPermissions(net.Store, _ => { }).IsApproved("A", new[] { "a.test" });
        string answer = driver.Console("luaallow A")[0];
        Check("not typed", answer.StartsWith("luaallow must be typed by hand") && !Allowed(), answer);
        line2 = "luaallow A";
        using (UEModGuard.Enter())
            Check("while a mod runs", driver.Console("luaallow A")[0] == "luaallow cannot be used by a mod" && driver.Console("luadeny A")[0] == "luadeny cannot be used by a mod" && !Allowed());
        Check("typed: allowed", driver.Console("luaallow A").Count == 3 && Allowed());
        line2 = "luaallow";
        Check("usage", driver.Console("luaallow").SequenceEqual(new[] { "usage: luaallow <mod>" }));
        net.Rig.Host.LevelStart(false);
        foreach (string word in new[] { "luaallow", "luadeny" })
        {
            net.Rig.Do("A", $"hp.message(select(2, pcall(hp.console, '{word} A')))");
            Check($"hp.console('{word} A')", net.Rig.Said().Contains("is not allowed") && net.Rig.World.Calls.Count == 0);
        }
    }

    static void NetworkDialogs()
    {
        using var net = new Net(new[] { "{pc}", "Bücher.de" }, allow: false);
        var typed = new UETypedLine();
        bool? answer = null;
        string asked = null, told = null;
        Action meanwhile = null;
        var driver = new LuaDriver(net.Rig.Host, () => "", () => false, net.Rig.Log.Add) { Typed = typed.Entered, Show = text => told = text, Ask = text => { asked = text; meanwhile?.Invoke(); return answer; } };
        typed.LineEntered = driver.LineEntered;
        bool Allowed(params string[] hosts) => new NetworkPermissions(net.Store, _ => { }).IsApproved("A", hosts);
        // What the player types, and what a hook makes the console pass on.
        string Enter(string text, string passed)
        {
            (asked, told) = (null, null);
            foreach (char c in text) typed.Char(c);
            typed.KeyDown("Enter", false);
            string shown = string.Join("|", driver.Console(passed) ?? Array.Empty<string>());
            typed.KeyDone();
            return shown;
        }
        string all = $"{net.ThisPc},xn--bcher-kva.de";
        string got = Enter("luaallow a", "luaallow a");
        Check("no window for the question", got == "A was not allowed to use the network: HPEngine could not open a window to ask you" && !Allowed(all.Split(',')), got);
        answer = false;
        got = Enter("luaallow a", "luaallow a");
        Check("refused in the window", got == "A may not use the network" && !Allowed(all.Split(',')), got);
        Check("the window names the mod and all hosts", asked == $"Allow this mod to use the network?\n\nMod: A\n\nIt can then send and receive data over the internet or on this PC, but only with:\n  {net.ThisPc}\n  xn--bcher-kva.de", asked ?? "null");
        answer = true;
        // Another list while the window is open: what was shown is stored, and that does not hold for the new list.
        meanwhile = () => { meanwhile = null; net.Hosts(net.Rig, "evil.test"); net.Rig.Reload("A"); };
        Enter("luaallow a", "luaallow a");
        net.Rig.Tick(0);
        Check("the list changed meanwhile", !Allowed("evil.test") && net.Get("https://evil.test/").Contains("has not allowed"));
        net.Hosts(net.Rig, "{pc}", "Bücher.de");
        net.Rig.Reload("A");
        Enter("luaallow a", "luaallow a");
        Check("allowed in the window", Allowed(all.Split(',')));

        got = Enter("luadeny a", "luamods");
        Check("luadeny that a hook turned into another line", !Allowed(all.Split(',')) && told == "A may not use the network", $"{told}, {got}");
        net.Allow();
        got = Enter("luamods", "luadeny A");
        Check("a line that a hook turned into luadeny", Allowed(all.Split(',')) && told?.StartsWith("Nothing was changed. luadeny must be typed by hand") == true && got.StartsWith("luadeny must be typed by hand"), $"{told}, {got}");
        // Only the "a" counts as typed: the arrow keys end what was typed before.
        foreach (char c in "luadny ") typed.Char(c);
        typed.KeyDown("Left", false);
        got = Enter("a", "luadeny a");
        Check("an edited luadeny: a window says that nothing was changed", Allowed(all.Split(',')) && told?.StartsWith("Nothing was changed.") == true && told.EndsWith("Type the line again."), told ?? "null");
        told = null;
        driver.Console("luadeny a");
        Check("only one window for each line of the player", told == null, told ?? "");
        got = Enter("luadeny a", "luadeny a");
        Check("luadeny", !Allowed(all.Split(',')) && got == "A may not use the network", got);
        Enter("luadeny B", "x");
        Check("luadeny, no such mod", told == "no Lua mod 'B', did you mean 'A'?", told ?? "null");

        // Text that turns round what follows it does not reach the window.
        string odd = "Good\u202E", answered = new LuaHost(new FakeWorld(), new FakeHooks(), new[] { new LuaModSource(odd, _mod) }, _ => { }).DenyNetwork(odd);
        Check("luadeny shows the folder name as luaallow does", answered == "Good may not use the network", answered);

        // Lines of the log cannot be forged.
        driver.Console("lua print('a\\n[lua] b\\27')\n-- [lua] c");
        Check("control characters in the log", net.Rig.Log.All(line => !line.Any(c => char.IsControl(c) && c != '\t')) && net.Rig.Log.Contains("[lua] [console] a [lua] b "), string.Join("\n", net.Rig.Log));
    }

    static void NetworkRedirects()
    {
        using var net = new Net(new[] { "{pc}", "a.test", "b.test", "10.0.0.1" });
        string pc = "http://" + net.ThisPc;
        foreach (var (url, expected) in new[]
        {
            ("https://a.test/to/302/https://b.test/x", "404 no"), ("https://a.test/to/301//x", "404 no"), (pc + "/to/307/https://a.test/x", "404 no"), (pc + "/to/302//to/302//to/302//x", "404 no"),
            (pc + "/to/302//to/302//to/302//to/302//x", "error redirected more than 3 times"),
            ("https://a.test/to/302/https://c.test/", "error redirected to c.test, which mod.ini does not list"),
            ("https://a.test/to/302/https://10.0.0.1/", "error 10.0.0.1 is not on the public internet"),
            ("https://a.test/to/302/http://b.test/", "error redirected, but http is only for this PC (localhost, 127.0.0.1, [::1]): use https"),
            ("https://a.test/to/302/" + pc + "/x", "error redirected from https to http, which is not allowed"),
            ("https://a.test/to/302/https://localhost/", "error redirected to this PC, which is not allowed"),
            ("https://a.test/to/302/file:///C:/x", "error redirected, but only https and http addresses can be reached"),
            ("https://a.test/to/302/https://me" + "@b.test/", "error redirected, but an address with a user name is not allowed"),
        })
        {
            string got = net.Get(url);
            Check("redirect: " + url, got == expected, got);
        }
        Check("the log names both hosts", net.Rig.Log.Contains("[lua] [A] GET a.test -> b.test: 404"), string.Join("\n", net.Rig.Log));
        foreach (int status in new[] { 301, 302, 303, 307, 308 })
        {
            net.Rig.Do("A", $"hp.http.post('{pc}/to/{status}//echo', 'text', show)");
            string got = net.Said();
            Check("post, " + status, status > 303 ? got.StartsWith("200 POST ") && got.EndsWith("\r\n\r\ntext") : got.StartsWith("200 GET ") && got.EndsWith("\r\n\r\n") && !got.Contains("Content-"), got);
        }
    }

    static void NetworkLimits()
    {
        using var net = new Net(new[] { "{pc}", "a.test" });
        string pc = "http://" + net.ThisPc;
        foreach (string page in new[] { "big", "chunked", "zip" }) Check("more than 1 MB: " + page, net.Get($"{pc}/{page}") == "error the reply is larger than 1 MB");
        Check("40 KB of headers", net.Get(pc + "/headers") == "error the headers of the reply are larger than 32 KB");
        net.Rig.Do("A", $"hp.http.post('{pc}/x', ('x'):rep(256 * 1024 + 1), show)");
        Check("more than 256 KB posted", net.Said() == "error more than 256 KB cannot be posted");

        Check("10 seconds", net.Rig.Host.Http.Timeout == TimeSpan.FromSeconds(10));
        net.Rig.Host.Http.Timeout = TimeSpan.FromSeconds(1);
        var time = System.Diagnostics.Stopwatch.StartNew();
        string said = net.Get(pc + "/slow");
        Check("a slow reply", said == "error it took longer than 1 seconds" && time.ElapsedMilliseconds is > 900 and < 3000, $"{said}, {time.ElapsedMilliseconds} ms");
        net.Rig.Host.Http.Resolve = (_, _) => { Thread.Sleep(1500); return new TaskCompletionSource<IPAddress[]>().Task; };   // does not listen, and blocks its thread for a while
        time.Restart();
        net.Rig.Do("A", "get('https://a.test/')");
        long blocked = time.ElapsedMilliseconds;
        said = net.Said();
        Check("a slow lookup", said == "error it took longer than 1 seconds" && blocked < 500, $"{said}, {blocked} ms");
        net.Rig.Host.Http.Timeout = TimeSpan.FromSeconds(10);

        // Allowed no more while its name is looked up.
        var lookup = new TaskCompletionSource<IPAddress[]>();
        net.Rig.Host.Http.Resolve = (_, _) => lookup.Task;
        int dials = net.Dials.Count;
        net.Rig.Do("A", "get('https://a.test/')");
        Thread.Sleep(200);
        net.Rig.Host.DenyNetwork("A");
        net.Said();
        lookup.SetResult(new[] { IPAddress.Parse("93.184.215.14") });
        Thread.Sleep(200);
        Check("no connection after luadeny", net.Dials.Count == dials, string.Join(" ", net.Dials));
        net.Allow();

        net.Rig.Now += 60_000;
        net.Rig.Do("A", $"for i = 1, 5 do get('{pc}/slow') end");
        Check("five at once", net.Said() == "error 4 requests of this mod are already running");
        net.Rig.Reload("A");
        net.Rig.Do("A", $"for i = 1, 4 do get('{pc}/x') end");
        net.Said(4);
        for (int i = 8; i < 60; i++) net.Get(pc + "/x");
        const string tooMany = "error a mod can make at most 60 requests in a minute";
        Check("61 in a minute", net.Get(pc + "/x") == tooMany);
        net.Rig.Now += 59_999;
        Check("61 in a minute, at its end", net.Get(pc + "/x") == tooMany);
        net.Rig.Now++;
        Check("after a minute", net.Get(pc + "/x") == "404 no");

        net.Rig.Log.Clear();
        net.Rig.Do("A", "for i = 1, 100 do get('x') end");
        net.Said(100);
        net.Rig.Now += 60_000;
        net.Rig.Tick(0);
        int lines = net.Rig.Log.Count(line => line.Contains("not a web address"));
        Check("refused calls are not all logged", lines is > 0 and <= 60 && net.Rig.Log[^1] == $"[lua] [A] {100 - lines} more refused requests in that minute", $"{lines}, {net.Rig.Log[^1]}");

        // Requests that are refused wait for a tick too.
        net.Rig.Do("A", "for i = 1, 2000 do get('x') end");
        Check("callbacks that wait", net.Rig.Host.Mods[0].Error?.Contains("at most 1000 callbacks") == true, net.Rig.Host.Mods[0].Error);
    }

    /// <summary>What the system would do by itself with the certificate of a host.</summary>
    static void NetworkCertificates()
    {
        using (var net = new Net(new[] { "a.test" }))
        {
            net.Rig.Host.Http.TestRoot = TestServer.Certificate(null, "x.test");
            string said = net.Get("https://a.test/x");
            Check("a certificate nobody vouches for", said == "error the host has no valid certificate, or no secure connection could be made", said);
            if (OperatingSystem.IsWindows()) Check("Windows is asked for the root once", net.RootsAsked == 1, net.RootsAsked.ToString());
        }
        using (var net = new Net(new[] { "c.test" }))
            Check("the certificate of another host", net.Get("https://c.test/x").Contains("no valid certificate") && net.RootsAsked == 0);
        using (var net = new Net(new[] { "c.test" }))
        {
            net.Rig.Host.Http.TestRoot = TestServer.Certificate(null, "x.test");
            Check("the certificate of another host, from an unknown root", net.Get("https://c.test/x").Contains("no valid certificate") && net.RootsAsked == 0, net.RootsAsked.ToString());
        }
        using var home = new TestServer();
        using (var net = new Net(new[] { "a.test" }, certificate: TestServer.Certificate($"http://127.0.0.1:{home.Port}/issuer.cer", "a.test")))
        {
            net.Rig.Host.Http.TestRoot = null;
            Check("a certificate whose issuer would have to be fetched", net.Get("https://a.test/x").Contains("no valid certificate") && home.Connections == 0, $"{home.Connections} connections");
        }
    }

    static void Json()
    {
        static string Run(string code) => new Rig($"hp.message(tostring(select(2, pcall(function() {code} end))))").Said();
        void Is(string name, string got, string expected) => Check(name, got == expected, $"expected {expected}, got {got}");
        foreach (var (value, json) in new[]
        {
            ("5", "5"), ("-1.5", "-1.5"), ("2^53", "9007199254740992"), ("true", "true"), ("nil", "null"), ("{1, 'a', false}", "[1,\"a\",false]"), ("{}", "{}"), ("{a = {b = {{c = 1}}}}", "{\"a\":{\"b\":[{\"c\":1}]}}"),
            ("'é日😀\\n'", "\"\\u00E9\\u65E5\\uD83D\\uDE00\\n\""), ("{['$x'] = 1}", "{\"$x\":1}"),
        })
            Is("encode " + value, Run($"return hp.json.encode({value})"), json);
        foreach (var (json, value) in new[]
        {
            ("5", "v == 5"), ("null", "v == nil"), ("\"é\"", "v == 'é'"), ("\"\\u00c3\\u00a9 日\"", "v == 'Ã© 日'"), ("\"Ã©\"", "v == 'é'"), ("[1,null,3]", "v[1] == 1 and v[2] == nil and v[3] == 3"), ("[]", "next(v) == nil"),
            ("{\"a\":1,\"a\":2,\"b\":null}", "v.a == 2 and v.b == nil"), ("{\"1\":\"x\"}", "v['1'] == 'x' and v[1] == nil"), ("{\"$number\":\"1\",\"$true\":2}", "v['$number'] == '1' and v['$true'] == 2"), ("9007199254740993", "v == 2^53"),
            (new string('[', 64) + new string(']', 64), "type(v) == 'table'"),
        })
            Is("decode " + json, Run($"local v = hp.json.decode([==[{json}]==]) return {value}"), "true");
        foreach (var (code, error) in new[]
        {
            ("hp.json.decode('{\"a\": 1,\\n  oops}')", "hp.json.decode: line 2, byte 3: "), ("hp.json.decode('')", "hp.json.decode: line 1, byte 1: "), ("hp.json.decode(('['):rep(1000))", "hp.json.decode: line 1, byte 65: "), ("hp.json.decode('1 2')", "line 1, byte 3"),
            ("hp.json.decode('1e999')", "too large"), ("hp.json.decode('\"\\\\ud800\"')", "half a character"), ("hp.json.decode((' '):rep(2^20) .. '1')", "longer than 1 MB"), ("hp.json.decode(5)", "the text must be a string"),
            ("hp.json.encode({a = {print}})", "hp.json.encode: the value.a[1] cannot be encoded"), ("hp.json.encode({1, nil, 3})", "keys must be 1 to n"), ("hp.json.encode({1, a = 2})", "keys must be 1 to n"), ("hp.json.encode(1/0)", "no infinity"),
            ("local t = {} t.t = t hp.json.encode(t)", "it contains itself"), ("local t = {} for i = 1, 64 do t = {t} end hp.json.encode(t)", "more than 64 tables"), ("hp.json.encode(('x'):rep(2^20))", "more than 1 MB"),
        })
            Check(code, Run(code).Contains(error), Run(code));

        // The most tables 1 MB can hold.
        var time = System.Diagnostics.Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var full = new Rig("hp.json.decode('[' .. ('{},'):rep(349000) .. '1]')");
        long mb = (GC.GetAllocatedBytesForCurrentThread() - before) >> 20;
        Check("many tables", time.ElapsedMilliseconds < 1000 && mb < 400, $"{full.Said()} {time.ElapsedMilliseconds} ms {mb} MB");
    }
}
