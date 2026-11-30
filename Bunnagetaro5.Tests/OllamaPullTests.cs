using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Bunnagetaro5.Services;
using Xunit;

namespace Bunnagetaro5.Tests;

/// <summary>モデルを入れる・消す（/api/pull・/api/delete）。作り物の HTTP で、1行ずつの進み具合・error 行・
/// success が来ない・やめる・削除の成功と 404 を確かめる。</summary>
public class OllamaPullTests : IDisposable
{
    private readonly List<HttpClient> _clients = new();

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public readonly List<(string Method, string Uri, string Body)> Requests = new();
        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.Method.Method, request.RequestUri!.ToString(), body));
            return _respond(request);
        }
    }

    /// <summary>与えた行を返したあと、止まったまま待つ（ct でやめると OperationCanceledException）。</summary>
    private sealed class HangingStream : Stream
    {
        private readonly byte[] _head;
        private int _pos;
        public HangingStream(string head) => _head = Encoding.UTF8.GetBytes(head);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_pos < _head.Length)
            {
                int n = Math.Min(buffer.Length, _head.Length - _pos);
                _head.AsMemory(_pos, n).CopyTo(buffer);
                _pos += n;
                return n;
            }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private StubHandler Use(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var h = new StubHandler(respond);
        _clients.Add(new HttpClient(h));
        OllamaClient.SetHttp(_clients[^1]);
        return h;
    }

    public void Dispose()
    {
        foreach (var c in _clients) c.Dispose();
        _clients.Clear();
    }

    private sealed class ListProgress : IProgress<OllamaClient.PullProgress>
    {
        public readonly List<OllamaClient.PullProgress> Items = new();
        public void Report(OllamaClient.PullProgress value) => Items.Add(value);
    }

    private static HttpResponseMessage Ndjson(params string[] lines) =>
        new(HttpStatusCode.OK) { Content = new StringContent(string.Join("\n", lines) + "\n", Encoding.UTF8, "application/x-ndjson") };

    private const string Url = "http://test.ollama.local";

    [Fact]
    public async Task Pull_1行ずつ進み具合を知らせ_層を足した割合を出す()
    {
        var stub = Use(_ => Ndjson(
            """{"status":"pulling manifest"}""",
            """{"status":"pulling aaa","digest":"sha256:aaa","total":1000,"completed":250}""",
            """{"status":"pulling bbb","digest":"sha256:bbb","total":3000}""",
            """{"status":"pulling aaa","digest":"sha256:aaa","total":1000,"completed":1000}""",
            """{"status":"pulling bbb","digest":"sha256:bbb","total":3000,"completed":1000}""",
            """{"status":"verifying sha256 digest"}""",
            """{"status":"writing manifest"}""",
            """{"status":"success"}"""));
        var pr = new ListProgress();

        await OllamaClient.PullModelAsync(Url + "/", "  qwen3-vl:8b ", pr);

        // 送ったもの: POST /api/pull {"model":..., "stream":true}（名前の前後の空白は落とす）
        Assert.Equal("POST", stub.Requests[0].Method);
        Assert.Equal(Url + "/api/pull", stub.Requests[0].Uri);
        var payload = JsonNode.Parse(stub.Requests[0].Body)!;
        Assert.Equal("qwen3-vl:8b", payload["model"]!.GetValue<string>());
        Assert.True(payload["stream"]!.GetValue<bool>());

        Assert.Equal(8, pr.Items.Count);
        Assert.Null(pr.Items[0].Fraction);                       // まだ大きさが分からない
        Assert.Equal(0.25, pr.Items[1].Fraction);                // 250 / 1000
        Assert.Equal(0.0625, pr.Items[2].Fraction!.Value, 4);    // 層 bbb が増えて 250 / 4000
        Assert.Equal(0.25, pr.Items[3].Fraction!.Value, 4);      // 1000 / 4000
        Assert.Equal(0.5, pr.Items[4].Fraction!.Value, 4);       // 2000 / 4000
    }

    [Fact]
    public async Task Pull_全体の割合は層ごとの_completed_total_の合計()
    {
        Use(_ => Ndjson(
            """{"status":"pulling aaa","digest":"sha256:aaa","total":1000,"completed":1000}""",
            """{"status":"pulling bbb","digest":"sha256:bbb","total":3000,"completed":1000}""",
            """{"status":"success"}"""));
        var pr = new ListProgress();
        await OllamaClient.PullModelAsync(Url, "m", pr);

        Assert.Equal(3, pr.Items.Count);
        Assert.Equal(1.0, pr.Items[0].Fraction);                 // 層 aaa だけが見えている間は 1000/1000
        Assert.Equal(2000, pr.Items[1].Completed);
        Assert.Equal(4000, pr.Items[1].Total);
        Assert.Equal(0.5, pr.Items[1].Fraction);
        Assert.Equal("success", pr.Items[2].Status);
    }

    [Fact]
    public async Task Pull_error_の行はその文で失敗する()
    {
        Use(_ => Ndjson(
            """{"status":"pulling manifest"}""",
            """{"error":"pull model manifest: file does not exist"}"""));
        var ex = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.PullModelAsync(Url, "nope"));
        Assert.Equal("pull model manifest: file does not exist", ex.Message);
    }

    [Fact]
    public async Task Pull_successが来ないで終わったら失敗()
    {
        Use(_ => Ndjson("""{"status":"pulling manifest"}""", """{"status":"pulling aaa","digest":"sha256:aaa","total":10,"completed":5}"""));
        await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.PullModelAsync(Url, "m"));
    }

    [Fact]
    public async Task Pull_HTTPが200でない時はerrorの文を出す()
    {
        Use(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        { Content = new StringContent("""{"error":"disk full"}""") });
        var ex = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.PullModelAsync(Url, "m"));
        Assert.Contains("500", ex.Message);
        Assert.Contains("disk full", ex.Message);
    }

    [Fact]
    public async Task Pull_空の名前は送らずに失敗する()
    {
        var stub = Use(_ => Ndjson("""{"status":"success"}"""));
        await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.PullModelAsync(Url, "   "));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task Pull_途中でやめるとOllamaCancelledException()
    {
        Use(_ => new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StreamContent(new HangingStream("""{"status":"pulling aaa","digest":"sha256:aaa","total":10,"completed":5}""" + "\n")) });
        using var cts = new CancellationTokenSource();
        var pr = new ListProgress();
        var task = OllamaClient.PullModelAsync(Url, "m", pr, cts.Token);
        // 最初の進み具合が届いたら止める
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (pr.Items.Count == 0 && sw.ElapsedMilliseconds < 5000) await Task.Delay(10);
        Assert.Single(pr.Items);
        cts.Cancel();
        await Assert.ThrowsAsync<OllamaCancelledException>(() => task);
    }

    [Fact]
    public async Task Pull_始める前にやめていたら何も送らない()
    {
        var stub = Use(_ => Ndjson("""{"status":"success"}"""));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OllamaCancelledException>(() => OllamaClient.PullModelAsync(Url, "m", null, cts.Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public void FormatPull_状態ごとの文()
    {
        Assert.Equal("manifest 取得中", OllamaClient.FormatPull(new("pulling manifest", 0, 0, null)));
        long gb = 1024L * 1024 * 1024;
        long total = (long)(5.3 * gb), done = (long)(1.2 * gb);
        var p = new OllamaClient.PullProgress("pulling aaa", done, total, (double)done / total);
        Assert.Equal("ダウンロード中 1.2 / 5.3 GB（23%）", OllamaClient.FormatPull(p));
        Assert.Equal("確かめ中", OllamaClient.FormatPull(new("verifying sha256 digest", total, total, 1.0)));
        Assert.Equal("書き込み中", OllamaClient.FormatPull(new("writing manifest", total, total, 1.0)));
        Assert.Equal("完了", OllamaClient.FormatPull(new("success", total, total, 1.0)));
    }

    // ---- 消す ----

    [Fact]
    public async Task Delete_成功はDELETEでmodelを送る()
    {
        var stub = Use(_ => new HttpResponseMessage(HttpStatusCode.OK));
        await OllamaClient.DeleteModelAsync(Url + "/", " qwen3-vl:8b ");
        Assert.Equal("DELETE", stub.Requests[0].Method);
        Assert.Equal(Url + "/api/delete", stub.Requests[0].Uri);
        Assert.Equal("qwen3-vl:8b", JsonNode.Parse(stub.Requests[0].Body)!["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task Delete_404はそのモデルはありません()
    {
        Use(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":"model 'x' not found"}""") });
        var ex = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.DeleteModelAsync(Url, "x"));
        Assert.Contains("x", ex.Message);
        Assert.DoesNotContain("HTTP", ex.Message);
    }

    [Fact]
    public async Task Delete_ほかの失敗はHTTP番号と文()
    {
        Use(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("""{"error":"boom"}""") });
        var ex = await Assert.ThrowsAsync<OllamaException>(() => OllamaClient.DeleteModelAsync(Url, "x"));
        Assert.Contains("500", ex.Message);
        Assert.Contains("boom", ex.Message);
    }
}
