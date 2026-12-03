#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;

namespace OniMoono.Host.Sandbox
{
    /// The sandboxed game's HTTP (docs/SANDBOX.md, "The network broker"). The sandbox has no
    /// network; every .NET HTTP request (HttpClient, HttpWebRequest, WebClient: all end in
    /// SocketsHttpHandler, as does the engine's UnityWebRequest) is sent by the launcher instead,
    /// which checks its URL and each redirect against the policy. The handler's redirect, cookie
    /// and decompression settings still apply. A refused request fails as an unreachable host
    /// does (HttpRequestException), with a `sandbox blocked: network` line. Raw sockets fail.
    internal static class SandboxNet
    {
        public static void Install(Harmony harmony)
        {
            var handler = typeof(SocketsHttpHandler);
            var args = new[] { typeof(HttpRequestMessage), typeof(CancellationToken) };
            harmony.Patch(AccessTools.Method(handler, "SendAsync", args), prefix: new HarmonyMethod(typeof(SandboxNet), nameof(SendAsyncPrefix)));
            harmony.Patch(AccessTools.Method(handler, "Send", args), prefix: new HarmonyMethod(typeof(SandboxNet), nameof(SendPrefix)));
        }

        static bool SendAsyncPrefix(SocketsHttpHandler __instance, HttpRequestMessage request, CancellationToken cancellationToken, ref Task<HttpResponseMessage> __result)
        {
            var caller = SandboxBlocks.Caller(1);
            __result = Send(__instance, request, caller, cancellationToken);
            return false;
        }

        static bool SendPrefix(SocketsHttpHandler __instance, HttpRequestMessage request, CancellationToken cancellationToken, ref HttpResponseMessage __result)
        {
            var caller = SandboxBlocks.Caller(1);
            __result = Send(__instance, request, caller, cancellationToken).GetAwaiter().GetResult();
            return false;
        }

        static async Task<HttpResponseMessage> Send(SocketsHttpHandler handler, HttpRequestMessage request, (string Who, JsonObject Record) caller, CancellationToken cancel)
        {
            var url = request.RequestUri ?? throw new InvalidOperationException("the request has no URL");
            byte[] body = request.Content != null ? await request.Content.ReadAsByteArrayAsync(cancel).ConfigureAwait(false) : [];
            var headers = new JsonArray();
            foreach (var h in request.Headers) foreach (var v in h.Value) headers.Add(new JsonArray(h.Key, v));
            if (request.Content != null) foreach (var h in request.Content.Headers) foreach (var v in h.Value) headers.Add(new JsonArray(h.Key, v));
            if (handler.UseCookies && handler.CookieContainer.GetCookieHeader(url) is { Length: > 0 } cookies) headers.Add(new JsonArray("Cookie", cookies));
            var header = new JsonObject
            {
                ["op"] = "http", ["method"] = request.Method.Method, ["url"] = url.AbsoluteUri, ["headers"] = headers,
                ["redirects"] = handler.AllowAutoRedirect, ["maxRedirects"] = handler.MaxAutomaticRedirections,
                ["timeoutMs"] = BrokerService.MostTimeoutMs, ["caller"] = caller.Record,
            };
            (JsonObject Header, byte[] Body) answer;
            try
            {
                answer = await Task.Run(() => BrokerClient.Call(header, body, cancel), cancel).ConfigureAwait(false);
            }
            catch (Exception e) when (e is System.IO.IOException or TimeoutException or ObjectDisposedException or System.IO.InvalidDataException)
            {
                cancel.ThrowIfCancellationRequested();
                throw new HttpRequestException($"Moono's sandbox could not reach its launcher for {url.Host}: {e.Message}", e);
            }
            var h2 = answer.Header;
            if (h2["ok"]?.GetValue<bool>() != true)
            {
                var message = h2["message"]?.GetValue<string>() ?? "the launcher refused the request";
                if (h2["error"]?.GetValue<string>() == "blocked")
                    SandboxBlocks.Report("network", h2["host"]?.GetValue<string>() ?? url.Host, h2["why"]?.GetValue<string>() ?? "", toLauncher: false, caller: caller.Record);
                throw new HttpRequestException(message);
            }
            var final = new Uri(h2["url"]!.GetValue<string>());
            var response = new HttpResponseMessage((HttpStatusCode)h2["status"]!.GetValue<int>())
            {
                ReasonPhrase = h2["reason"]?.GetValue<string>(),
                RequestMessage = request,
                Content = new ByteArrayContent(answer.Body),
            };
            if (Version.TryParse(h2["version"]?.GetValue<string>(), out var version)) response.Version = version;
            request.RequestUri = final;
            foreach (var pair in (h2["headers"] as JsonArray ?? new JsonArray()).OfType<JsonArray>())
            {
                var name = pair[0]!.GetValue<string>();
                var value = pair[1]!.GetValue<string>();
                response.Headers.TryAddWithoutValidation(name, value);
                if (handler.UseCookies && name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    try { handler.CookieContainer.SetCookies(final, value); }
                    catch (CookieException) { }
                }
            }
            foreach (var pair in (h2["contentHeaders"] as JsonArray ?? new JsonArray()).OfType<JsonArray>())
                response.Content.Headers.TryAddWithoutValidation(pair[0]!.GetValue<string>(), pair[1]!.GetValue<string>());
            return response;
        }
    }
}
