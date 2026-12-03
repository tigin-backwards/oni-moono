using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// Moono's sandbox (src/OniMoono.Host/Sandbox, its plain .NET parts compiled in here): the
    /// access lists it edits, the plan and its grant list, the revoke, the policy and allowlist,
    /// the network broker, and the block log.
    public class SandboxTests
    {
        const string Container = "S-1-15-2-1111111111-2222222222-3333333333-444444444-555555555-666666666-777777777";
        const string User = "S-1-5-21-1-2-3-1001";

        static byte[] Sid(string s) => Sids.Parse(s);

        [Fact]
        public void SidsRoundTrip()
        {
            foreach (var s in new[] { Container, User, "S-1-15-2-2", "S-1-5-18" })
                Assert.Equal(s, Sids.Format(Sids.Parse(s)));
        }

        static Acl Sample()
        {
            var acl = new Acl();
            acl.Entries.Add(new Acl.Entry { Type = Acl.AccessDenied, Flags = 0, Body = Acl.Entry.Allow(Sid("S-1-5-32-546"), 0x1, 0).Body });
            acl.Entries.Add(Acl.Entry.Allow(Sid(User), 0x1F01FF, Acl.ObjectInherit | Acl.ContainerInherit));
            acl.Entries.Add(Acl.Entry.Allow(Sid("S-1-5-18"), 0x1F01FF, Acl.Inherited | Acl.ObjectInherit));
            return acl;
        }

        [Fact]
        public void AclsRoundTripByteForByte()
        {
            var bytes = Sample().ToBytes();
            Assert.Equal(bytes, Acl.Parse(bytes).ToBytes());
            Assert.Equal(3, Acl.Parse(bytes).Entries.Count);
        }

        /// The container's entry goes after the explicit denies, before the inherited entries.
        [Fact]
        public void GrantKeepsWindowsOrder()
        {
            var acl = Sample();
            acl.Grant(Sid(Container), 0x1200A9, Acl.ObjectInherit | Acl.ContainerInherit);
            Assert.Equal(Acl.AccessDenied, acl.Entries[0].Type);
            Assert.True(acl.Entries[1].IsFor(Sid(Container)));
            Assert.Equal(0x1200A9u, acl.Entries[1].Mask);
            Assert.Equal(Acl.Inherited | Acl.ObjectInherit, acl.Entries[3].Flags);
            // Granting again replaces the entry.
            acl.Grant(Sid(Container), 0x1301BF, 0);
            Assert.Equal(1, acl.CountFor(Sid(Container)));
            Assert.Equal(0x1301BFu, acl.Entries.Single(e => e.IsFor(Sid(Container))).Mask);
        }

        /// Revoke removes the container's own entries only: nobody else's, and no inherited one.
        [Fact]
        public void RevokeLeavesNothingOfTheContainers()
        {
            var acl = Sample();
            var before = acl.ToBytes();
            acl.Grant(Sid(Container), 0x1301BF, Acl.ObjectInherit | Acl.ContainerInherit);
            acl.Entries.Add(Acl.Entry.Allow(Sid(Container), 0x1200A9, Acl.Inherited));
            Assert.Equal(1, acl.Revoke(Sid(Container)));
            Assert.Equal(0, acl.CountFor(Sid(Container)));
            acl.Entries.RemoveAt(acl.Entries.Count - 1);
            Assert.Equal(before, acl.ToBytes());
            Assert.Equal(0, acl.Revoke(Sid(Container)));
        }

        [Fact]
        public void ExplicitOnlyDropsInheritedEntries()
        {
            var acl = Sample().ExplicitOnly();
            Assert.Equal(2, acl.Entries.Count);
            Assert.All(acl.Entries, e => Assert.Equal(0, e.Flags & Acl.Inherited));
        }

        /// Program Files' read for every LPAC process is a generic right on an inherit-only entry
        /// plus the file rights on the folder: only the latter counts for the folder.
        [Fact]
        public void AllowsMapsGenericRightsAndSkipsInheritOnly()
        {
            var arap = Sid(Sids.AllRestrictedPackages);
            var acl = new Acl();
            acl.Entries.Add(Acl.Entry.Allow(arap, 0xA0000000, Acl.InheritOnly | Acl.ObjectInherit | Acl.ContainerInherit));
            Assert.False(acl.Allows(arap, SandboxPlan.ReadExecute));
            acl.Entries.Add(Acl.Entry.Allow(arap, 0xA0000000, Acl.Inherited));
            Assert.True(acl.Allows(arap, SandboxPlan.ReadExecute));
            Assert.False(acl.Allows(arap, SandboxPlan.Modify));
        }

        static SandboxInputs Inputs(int steamPid = 4242, IReadOnlyList<PolicyFolder> folders = null, Func<string, bool> readable = null, Func<string, string> programs = null) =>
            new(@"C:\Users\p\AppData\Local\oni-moono\versioned\player\2026.12.01.01", @"C:\Program Files (x86)\Steam\steamapps\common\OxygenNotIncluded",
                @"C:\Program Files (x86)\Steam\steamapps\workshop\content\457140", @"C:\Users\p\Documents\Klei\OxygenNotIncluded",
                @"C:\Users\p\AppData\LocalLow\Klei\Oxygen Not Included", @"Software\Klei\Oxygen Not Included", steamPid, 1, folders ?? [],
                readable ?? (d => d.StartsWith(@"C:\Program Files", StringComparison.Ordinal)), programs ?? (_ => null));

        /// The grant list as shipped (docs/SANDBOX.md's table).
        [Fact]
        public void PlanGrantsTheGameItsFoldersAndSteamItsObjects()
        {
            var plan = SandboxPlan.Make(Inputs());
            var list = plan.Grants.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)).ToList();
            Assert.Equal(
            [
                (GrantKind.Folder, @"C:\Users\p\AppData\Local\oni-moono\versioned\player\2026.12.01.01", SandboxPlan.ReadExecute, true),
                (GrantKind.Folder, @"C:\Users\p\Documents\Klei\OxygenNotIncluded", SandboxPlan.Modify, true),
                (GrantKind.Folder, @"C:\Users\p\AppData\LocalLow\Klei\Oxygen Not Included", SandboxPlan.Modify, true),
                (GrantKind.Key, "", SandboxPlan.ReadControl, false),
                (GrantKind.Key, @"Software\Klei\Oxygen Not Included", SandboxPlan.KeyAll, false),
                (GrantKind.Key, @"Software\Valve\Steam\ActiveProcess", SandboxPlan.KeyRead, false),
                (GrantKind.Process, "4242", SandboxPlan.SteamProcess, false),
                (GrantKind.Section, @"\Sessions\1\BaseNamedObjects\Steam3Master_SharedMemFile", 0x2u, false),
                (GrantKind.Event, @"\Sessions\1\BaseNamedObjects\Steam3Master_SharedMemLock", 0x100000u, false),
                (GrantKind.Event, @"\Sessions\1\BaseNamedObjects\Steam3Master_SharedMemConnect", 0x2u, false),
            ], list);
            Assert.Equal(2, plan.AlreadyReadable.Count);
            Assert.Equal(3, plan.Links.Count);
            Assert.All(plan.Links, l => Assert.Equal(@"\Sessions\1\BaseNamedObjects\" + l.Name, l.Target));
            Assert.All(plan.Grants.Skip(5), g => Assert.True(g.Steam));
        }

        [Fact]
        public void WithoutSteamNothingOfSteamsIsGranted()
        {
            var plan = SandboxPlan.Make(Inputs(steamPid: 0));
            Assert.DoesNotContain(plan.Grants, g => g.Steam);
            Assert.Empty(plan.Links);
        }

        /// A folder of the policy's is shared to read; to write only when it holds no program.
        [Fact]
        public void APolicyFolderWithProgramsIsNotSharedForWriting()
        {
            var plan = SandboxPlan.Make(Inputs(folders: [new(@"D:\Music", true), new(@"D:\Tools", true), new(@"D:\Read", false)],
                programs: d => d == @"D:\Tools" ? @"D:\Tools\x.exe" : null));
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Music" && g.Access == SandboxPlan.Modify);
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Tools" && g.Access == SandboxPlan.ReadExecute);
            Assert.Contains(plan.Grants, g => g.Target == @"D:\Read" && g.Access == SandboxPlan.ReadExecute);
            Assert.Single(plan.Refused);
            Assert.Contains("x.exe", plan.Refused[0]);
        }

        [Fact]
        public void ProgramFilesAreFound()
        {
            var dir = Directory.CreateTempSubdirectory("moono-sandbox-");
            try
            {
                File.WriteAllText(Path.Combine(dir.FullName, "song.ogg"), "");
                Assert.Null(ProgramFiles.FirstIn(dir.FullName));
                Directory.CreateDirectory(Path.Combine(dir.FullName, "sub"));
                File.WriteAllText(Path.Combine(dir.FullName, "sub", "run.BAT"), "");
                Assert.EndsWith("run.BAT", ProgramFiles.FirstIn(dir.FullName));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        /// The ledger keeps the folders kept between starts and the run's grants.
        [Fact]
        public void TheLedgerRoundTrips()
        {
            var plan = SandboxPlan.Make(Inputs());
            var ledger = new GrantLedger(Container, plan.Grants.Where(g => g.Kept).ToList(), plan.Grants.Where(g => !g.Kept).ToList());
            var back = GrantLedger.Parse(ledger.ToJson());
            Assert.NotNull(back);
            Assert.Equal(Container, back.Sid);
            Assert.Equal(ledger.Kept.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)), back.Kept.Select(g => (g.Kind, g.Target, g.Access, g.Inherit)));
            Assert.Equal(ledger.Run.Select(g => (g.Kind, g.Target)), back.Run.Select(g => (g.Kind, g.Target)));
            Assert.Null(GrantLedger.Parse("not json"));
            // An older ledger's list: all a run's.
            var older = GrantLedger.Parse($$"""{ "sid": "{{Container}}", "grants": [ { "kind": "Folder", "target": "C:\\x" } ] }""");
            Assert.Single(older.Run);
            Assert.Empty(older.Kept);
        }

        /// Folders are kept between starts; keys, Steam's process and objects are a run's.
        [Fact]
        public void OnlyFoldersAreKept()
        {
            var plan = SandboxPlan.Make(Inputs());
            Assert.All(plan.Grants, g => Assert.Equal(g.Kind == GrantKind.Folder, g.Kept));
            Assert.All(plan.Grants.Where(g => g.Steam), g => Assert.False(g.Kept));
        }

        /// A start revokes the run's grants an earlier launcher left, and the kept folders its
        /// plan no longer has the same; the others stay.
        [Fact]
        public void StaleGrantsAreRevokedAndTheRestKept()
        {
            var plan = SandboxPlan.Make(Inputs()).Grants;
            var keptFolder = plan.First(g => g.Kept);
            var gone = new Grant(GrantKind.Folder, @"D:\Removed", SandboxPlan.ReadExecute, true, "");
            var changed = keptFolder with { Access = SandboxPlan.Modify };
            var leftRun = new Grant(GrantKind.Process, "1234", SandboxPlan.SteamProcess, false, "");
            var earlier = new GrantLedger(Container, [keptFolder with { Target = keptFolder.Target.ToUpperInvariant() }, gone], [leftRun]);
            var stale = GrantLedger.Stale(earlier, Container, plan);
            Assert.Equal([leftRun.Target, gone.Target], stale.Select(s => s.Grant.Target));
            // A kept grant whose rights changed is revoked (and the plan's made again).
            Assert.Contains(GrantLedger.Stale(new GrantLedger(Container, [changed], []), Container, plan), s => s.Grant == changed);
            // Another profile's: everything.
            Assert.Equal(3, GrantLedger.Stale(earlier, "S-1-15-2-1-2-3-4-5-6-7", plan).Count);
            Assert.Empty(GrantLedger.Stale(null, Container, plan));
        }

        /// A kept grant counts only exactly as it was made.
        [Fact]
        public void HoldsChecksTheContainersEntryExactly()
        {
            const byte flags = Acl.ObjectInherit | Acl.ContainerInherit;
            var acl = Sample();
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
            acl.Grant(Sid(Container), SandboxPlan.Modify, flags);
            Assert.True(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.ReadExecute, flags));
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, 0));
            acl.Entries.Add(new Acl.Entry { Type = Acl.AccessDenied, Body = Acl.Entry.Allow(Sid(Container), 0x1, 0).Body });
            Assert.False(acl.Holds(Sid(Container), SandboxPlan.Modify, flags));
        }

        [Fact]
        public void PolicyRoundTripsAndRefusesBadEntries()
        {
            var policy = SandboxPolicy.Parse("""
                { "version": 1, "enabled": true, "hosts": ["api.example.com", "https://example.org/files/", "*.cdn.example.net"],
                  "openHosts": ["example.org"], "folders": [ { "path": "D:\\Music", "access": "read-write" } ] }
                """);
            Assert.True(policy.Enabled);
            Assert.True(policy.UseDefaults);
            Assert.Equal(3, policy.Hosts.Count);
            Assert.Equal(new PolicyFolder(@"D:\Music", true), policy.Folders.Single());
            var again = SandboxPolicy.Parse(policy.ToJson());
            Assert.Equal(policy.Hosts, again.Hosts);
            Assert.Equal(policy.Folders, again.Folders);
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "hosts": ["ex*ample.com"] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "hosts": ["ftp://example.com/"] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "folders": [ { "path": "relative", "access": "read" } ] }"""));
            Assert.Throws<FormatException>(() => SandboxPolicy.Parse("""{ "version": 99 }"""));
            Assert.False(new SandboxPolicy().Enabled);
        }

        [Theory]
        [InlineData("https://login.kleientertainment.com/login/LoginViaSteam", true)]
        [InlineData("http://motd.klei.com/motd.json/?game=oni", true)]
        [InlineData("https://login.kleientertainment.com:8443/x", false)]
        [InlineData("https://evil.example/", false)]
        [InlineData("https://login.kleientertainment.com.evil.example/", false)]
        [InlineData("https://user:pw@motd.klei.com/", false)]
        [InlineData("ftp://motd.klei.com/", false)]
        [InlineData("https://example.org/files/a.zip", true)]
        [InlineData("https://example.org/files", true)]
        [InlineData("https://example.org/filesystem", false)]
        [InlineData("http://example.org/files/a.zip", false)]
        [InlineData("https://a.cdn.example.net/x", true)]
        [InlineData("https://cdn.example.net/x", false)]
        [InlineData("https://api.github.com/repos/tigin-backwards/oni-moono/releases", true)]
        [InlineData("https://api.github.com/repos/someone/else", false)]
        public void TheAllowlistMatches(string url, bool allowed)
        {
            var policy = SandboxPolicy.Parse("""{ "hosts": ["https://example.org/files", "*.cdn.example.net"] }""");
            Assert.Equal(allowed, Allowlist.Match(new Uri(url), policy.FetchEntries()) != null);
        }

        [Fact]
        public void WithoutDefaultsKleiIsBlocked()
        {
            var policy = SandboxPolicy.Parse("""{ "useDefaults": false }""");
            Assert.Null(Allowlist.Match(new Uri("https://login.kleientertainment.com/"), policy.FetchEntries()));
            Assert.Empty(policy.OpenEntries());
        }

        [Theory]
        [InlineData(null, false, null, false, "None")]
        [InlineData(null, true, null, true, "None")]
        [InlineData("on", false, null, true, "None")]
        [InlineData("off", true, null, false, "None")]
        [InlineData(null, false, true, true, "TurnOn")]
        [InlineData(null, true, false, true, "AskToTurnOff")]
        [InlineData(null, true, true, true, "None")]
        [InlineData(null, false, false, false, "None")]
        public void TheGameOnlyAsks(string commandLine, bool policy, bool? requested, bool sandboxed, string change)
        {
            var d = SandboxStart.Decide(true, commandLine, policy, requested, null);
            Assert.Equal((sandboxed, change), (d.Sandboxed, d.PolicyChange.ToString()));
            Assert.False(SandboxStart.Decide(false, "on", true, true, null).Sandboxed);
            Assert.False(SandboxStart.Decide(true, "on", true, true, "a check run").Sandboxed);
        }

        [Fact]
        public void TheLimiterTellsFiveThenCounts()
        {
            var limiter = new BlockLimiter();
            var t = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 5; i++) Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide("file x", t).How);
            Assert.Equal(BlockLimiter.Telling.Quiet, limiter.Decide("file x", t.AddMinutes(1)).How);
            Assert.Equal(BlockLimiter.Telling.Quiet, limiter.Decide("file x", t.AddMinutes(2)).How);
            Assert.Equal((BlockLimiter.Telling.Count, 3), limiter.Decide("file x", t.AddMinutes(11)));
            Assert.Equal(BlockLimiter.Telling.Full, limiter.Decide("file y", t.AddMinutes(11)).How);
        }

        [Fact]
        public void AttributionNamesTheModsFirstFrame()
        {
            string mods = @"C:\Users\p\Documents\Klei\OxygenNotIncluded\mods";
            var own = new[] { @"C:\game\OxygenNotIncluded_Data", @"C:\moono\player\", @"C:\Program Files\dotnet\shared" };
            var frames = new List<BlockFrame>
            {
                new("System.IO.File.Open", "System.Private.CoreLib", @"C:\Program Files\dotnet\shared\System.Private.CoreLib.dll"),
                new("DMD<Game.Update>", "", null),
                new("EvilMod.Patches.Postfix", "EvilMod", mods + @"\Steam\123456\EvilMod.dll"),
                new("Game.Update", "Assembly-CSharp", @"C:\game\OxygenNotIncluded_Data\Managed\Assembly-CSharp.dll"),
            };
            var (who, mod, assembly, workshop, trace) = SandboxBlocks.Attribute(frames, mods, own);
            Assert.Equal("123456 (Workshop 123456, EvilMod)", who);
            Assert.Equal(("123456", "EvilMod", "123456"), (mod, assembly, workshop));
            Assert.StartsWith("at EvilMod.Patches.Postfix", trace[0]);
            Assert.Equal(2, trace.Count);
            Assert.StartsWith("the game or Moono", SandboxBlocks.Attribute(frames.Take(2).ToList(), mods, own).Who);
            Assert.StartsWith("unknown", SandboxBlocks.Attribute(null, mods, own).Who);
            // A mod loaded from bytes (no file): its assembly's name.
            Assert.Equal("Loaded (Loaded)", SandboxBlocks.Attribute([new("Loaded.X.Y", "Loaded", null)], mods, own).Who);
        }

        [Fact]
        public void RefusalExceptionsAreClassified()
        {
            Assert.Equal(("file", @"C:\Users\p\Desktop\x.txt"), Take(new UnauthorizedAccessException(@"Access to the path 'C:\Users\p\Desktop\x.txt' is denied.")));
            // Told at RegistryKey's calls instead, with the key.
            Assert.Null(SandboxBlocks.Classify(new UnauthorizedAccessException(@"Access to the registry key 'HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run' is denied.")).Kind);
            Assert.Equal("network", SandboxBlocks.Classify(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.AccessDenied)).Kind);
            Assert.Null(SandboxBlocks.Classify(new IOException("disk full")).Kind);
            static (string, string) Take(Exception e) => SandboxBlocks.Classify(e) is var c ? (c.Kind, c.Target) : default;
        }

        [Fact]
        public void PlayerLogLinesPointToTheBlockLogOncePerKind()
        {
            var lines = new List<string>();
            SandboxBlocks.Reset();
            SandboxBlocks.Log = lines.Add;
            SandboxBlocks.BlockLogPath = @"C:\Users\p\AppData\Local\oni-moono\sandbox\blocked.jsonl";
            var sent = new List<JsonObject>();
            SandboxBlocks.Send = sent.Add;
            try
            {
                SandboxBlocks.Report("process", "cmd.exe /c x", "the sandbox starts no programs", frames: [new("Mod.Run", "Mod", null)]);
                SandboxBlocks.Report("process", "cmd.exe /c y", "the sandbox starts no programs", frames: [new("Mod.Run", "Mod", null)]);
                Assert.StartsWith("sandbox blocked: process cmd.exe /c x by Mod (Mod)", lines[0]);
                Assert.Contains("(all blocks: " + SandboxBlocks.BlockLogPath + ")", lines[0]);
                Assert.DoesNotContain("all blocks", lines[1]);
                Assert.Equal(2, sent.Count);
                Assert.Equal("Mod", sent[0]["who"]!.GetValue<string>().Split(' ')[0]);
            }
            finally
            {
                SandboxBlocks.Send = null;
                SandboxBlocks.BlockLogPath = null;
                SandboxBlocks.Log = _ => { };
                SandboxBlocks.Reset();
            }
        }

        [Fact]
        public void TheBlockLogLimitsAndRotates()
        {
            var dir = Directory.CreateTempSubdirectory("moono-sandbox-");
            try
            {
                var path = Path.Combine(dir.FullName, "blocked.jsonl");
                var log = new BlockLog(path);
                for (int i = 0; i < 8; i++) log.Add(new JsonObject { ["kind"] = "network", ["target"] = "evil.example", ["who"] = "Mod" });
                var lines = File.ReadAllLines(path);
                Assert.Equal(5, lines.Length);
                var first = JsonNode.Parse(lines[0])!.AsObject();
                Assert.Equal("evil.example", first["target"]!.GetValue<string>());
                Assert.NotNull(first["time"]);
                File.WriteAllText(path, new string('x', (int)BlockLog.MostBytes + 1));
                log.Add(new JsonObject { ["kind"] = "file", ["target"] = "a" });
                Assert.True(File.Exists(path + ".1"));
                Assert.Single(File.ReadAllLines(path));
            }
            finally
            {
                dir.Delete(true);
            }
        }

        /// A stand-in network: answers by URL.
        sealed class Network(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
        {
            public readonly List<HttpRequestMessage> Seen = new();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Seen.Add(request);
                return Task.FromResult(answer(request));
            }
        }

        static (BrokerService, Network, BlockLog, List<string>) Broker(Func<HttpRequestMessage, HttpResponseMessage> answer, string policyJson = "{}")
        {
            var policy = SandboxPolicy.Parse(policyJson);
            var network = new Network(answer);
            var log = new List<string>();
            var blocks = new BlockLog(null);
            return (new BrokerService(network, policy.FetchEntries, policy.OpenEntries, blocks, log.Add), network, blocks, log);
        }

        static JsonObject Get(string url, bool redirects = true) => new()
        {
            ["op"] = "http", ["method"] = "GET", ["url"] = url, ["redirects"] = redirects,
            ["headers"] = new JsonArray(new JsonArray("Authorization", "secret"), new JsonArray("Host", "x")),
            ["caller"] = new JsonObject { ["who"] = "Some Mod (Workshop 1, Some)" },
        };

        [Fact]
        public async Task TheBrokerFetchesAnAllowedHost()
        {
            var (broker, network, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") });
            var (header, body) = await broker.Http(Get("https://motd.klei.com/motd.json/?game=oni"), [], TestContext.Current.CancellationToken);
            Assert.True(header["ok"]!.GetValue<bool>());
            Assert.Equal(200, header["status"]!.GetValue<int>());
            Assert.Equal("hello", Encoding.UTF8.GetString(body));
            Assert.Single(network.Seen);
            Assert.False(network.Seen[0].Headers.Contains("Host") && network.Seen[0].Headers.Host == "x");
        }

        /// A blocked host stays blocked: the network never sees it, and the launcher's log has it.
        [Fact]
        public async Task TheBrokerRefusesAHostNotAllowed()
        {
            var (broker, network, _, log) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var (header, _) = await broker.Http(Get("https://evil.example/upload"), [], TestContext.Current.CancellationToken);
            Assert.False(header["ok"]!.GetValue<bool>());
            Assert.Equal("blocked", header["error"]!.GetValue<string>());
            Assert.Equal("evil.example", header["host"]!.GetValue<string>());
            Assert.Empty(network.Seen);
            Assert.Contains(log, l => l.StartsWith("sandbox blocked: network https://evil.example/upload by Some Mod", StringComparison.Ordinal));
        }

        /// A redirect to a host not allowed is refused, not followed.
        [Fact]
        public async Task TheBrokerRefusesARedirectToABlockedHost()
        {
            var (broker, network, _, _) = Broker(r => r.RequestUri!.Host == "motd.klei.com"
                ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example/steal") } }
                : new HttpResponseMessage(HttpStatusCode.OK));
            var (header, _) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.Equal("blocked", header["error"]!.GetValue<string>());
            Assert.Contains("redirect from motd.klei.com", header["why"]!.GetValue<string>());
            Assert.Single(network.Seen);
        }

        /// A redirect between allowed hosts is followed, without the Authorization header.
        [Fact]
        public async Task TheBrokerFollowsAnAllowedRedirectWithoutCredentials()
        {
            var (broker, network, _, _) = Broker(r => r.RequestUri!.Host == "motd.klei.com"
                ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://klei-motd.klei.com/a.png") } }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
            var (header, body) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.True(header["ok"]!.GetValue<bool>());
            Assert.Equal("https://klei-motd.klei.com/a.png", header["url"]!.GetValue<string>());
            Assert.Equal([1, 2, 3], body);
            Assert.True(network.Seen[0].Headers.Contains("Authorization"));
            Assert.False(network.Seen[1].Headers.Contains("Authorization"));
            // Without redirects the 302 itself is the answer.
            (header, _) = await broker.Http(Get("https://motd.klei.com/x", redirects: false), [], TestContext.Current.CancellationToken);
            Assert.Equal(302, header["status"]!.GetValue<int>());
        }

        [Fact]
        public async Task TheBrokerRefusesAnAnswerTooLarge()
        {
            var big = new ByteArrayContent([]);
            big.Headers.ContentLength = (long)BrokerProtocol.MostResponseBody + 1;
            var (broker, _, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = big });
            var (header, _) = await broker.Http(Get("https://motd.klei.com/x"), [], TestContext.Current.CancellationToken);
            Assert.Equal("too-large", header["error"]!.GetValue<string>());
        }

        [Fact]
        public void TheBrokerOpensOnlyAllowedPages()
        {
            var (broker, _, _, _) = Broker(r => new HttpResponseMessage(HttpStatusCode.OK));
            var opened = new List<string>();
            broker.OpenPage = opened.Add;
            Assert.True(broker.Open(new JsonObject { ["url"] = "https://forums.kleientertainment.com/klei-bug-tracker/oni/" })["ok"]!.GetValue<bool>());
            Assert.Equal("blocked", broker.Open(new JsonObject { ["url"] = "https://evil.example/" })["error"]!.GetValue<string>());
            Assert.Equal("blocked", broker.Open(new JsonObject { ["url"] = "file:///C:/Windows/System32/cmd.exe" })["error"]!.GetValue<string>());
            Assert.Single(opened);
        }

        [Fact]
        public void ProtocolMessagesRoundTripAndRefuseOversizedParts()
        {
            var stream = new MemoryStream();
            BrokerProtocol.Write(stream, new JsonObject { ["op"] = "http" }, [1, 2, 3]);
            stream.Position = 0;
            var (header, body) = BrokerProtocol.Read(stream, 10);
            Assert.Equal("http", header["op"]!.GetValue<string>());
            Assert.Equal([1, 2, 3], body);
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => BrokerProtocol.Read(stream, 2));
        }
    }
}
