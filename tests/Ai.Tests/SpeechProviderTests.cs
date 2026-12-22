using System.Net;
using System.Text;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>The speech calls of OpenRouter with a stub handler: no network, no database.</summary>
public class SpeechProviderTests
{
    private const string Key = "sk-or-test-key-not-real-0001";

    private sealed class Stub(HttpStatusCode status, Func<HttpContent> content) : HttpMessageHandler
    {
        public int Calls; public HttpRequestMessage? Last; public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++; Last = request;
            if (request.Content is not null) Body = await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = content() };
        }
    }

    private static HttpContent Sound(byte[] bytes, string type)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.TryAddWithoutValidation("Content-Type", type);
        return content;
    }

    private static OpenRouterProvider Provider(Stub stub) => new(_ => Task.FromResult<string?>(Key), stub);

    [Fact]
    public async Task The_speech_request_has_exactly_the_fields_of_the_contract_and_the_key_only_in_the_header()
    {
        var stub = new Stub(HttpStatusCode.OK, () => Sound([9, 8], "audio/mpeg"));
        var sound = await Provider(stub).SpeakAsync(new AiSpeechRequest("a/b:free", "Hello", "mp3", "v1", "calm", 1.5, new AiSpeechClip("audio/wav", "AAAA", "said")), default);

        Assert.Equal(new byte[] { 9, 8 }, sound.Bytes);
        Assert.Equal("audio/mpeg", sound.ContentType);
        Assert.Equal((HttpMethod.Post, "https://openrouter.ai/api/v1/audio/speech"), (stub.Last!.Method, stub.Last.RequestUri!.ToString()));
        Assert.Equal("Bearer " + Key, stub.Last.Headers.Authorization!.ToString());
        Assert.DoesNotContain(Key, stub.Body);
        Assert.Equal("""{"model":"a/b:free","input":"Hello","response_format":"mp3","voice":"v1","instructions":"calm","speed":1.5,"input_references":[{"type":"input_audio","input_audio":{"data":"data:audio/wav;base64,AAAA"}},{"type":"text","text":"said"}]}""", stub.Body);

        await Provider(stub).SpeakAsync(new AiSpeechRequest("a/b:free", "Hello", "pcm"), default);
        Assert.Equal("""{"model":"a/b:free","input":"Hello","response_format":"pcm"}""", stub.Body);
    }

    [Theory]
    [InlineData("application/json", 2)]
    [InlineData("text/html", 2)]
    [InlineData("audio/mpeg", 0)]
    [InlineData("audio/mpeg", OpenRouterProvider.MaxSoundBytes + 1)]
    public async Task An_answer_that_is_not_sound_is_empty_or_too_large_is_a_provider_error(string type, int bytes)
    {
        var stub = new Stub(HttpStatusCode.OK, () => Sound(new byte[bytes], type));
        var e = await Assert.ThrowsAsync<AiProviderException>(() => Provider(stub).SpeakAsync(new AiSpeechRequest("a/b:free", "x", "mp3"), default));
        Assert.Equal(("provider_error", true), (e.Code, e.Answered));
        Assert.Equal(1, stub.Calls);
    }

    /// <summary>A stream without a length that never ends: the limit has to hold while reading.</summary>
    private sealed class Endless : Stream
    {
        public long Given;
        public override int Read(byte[] buffer, int offset, int count) { Given += count; Assert.True(Given < 2L * OpenRouterProvider.MaxSoundBytes, "read on past the limit"); return count; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_size_limit_holds_while_reading_an_answer_without_a_length()
    {
        var stub = new Stub(HttpStatusCode.OK, () => { var c = new StreamContent(new Endless()); c.Headers.TryAddWithoutValidation("Content-Type", "audio/pcm"); return c; });
        var e = await Assert.ThrowsAsync<AiProviderException>(() => Provider(stub).SpeakAsync(new AiSpeechRequest("a/b:free", "x", "pcm"), default));
        Assert.Equal("provider_error", e.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "plan_limit")]
    [InlineData(HttpStatusCode.BadRequest, "provider_error")]
    [InlineData(HttpStatusCode.Redirect, "provider_error")]
    public async Task A_refusal_has_its_code_and_is_never_retried(HttpStatusCode status, string code)
    {
        var stub = new Stub(status, () => new StringContent("""{"error":{"message":"no"}}""", Encoding.UTF8, "application/json"));
        var e = await Assert.ThrowsAsync<AiProviderException>(() => Provider(stub).SpeakAsync(new AiSpeechRequest("a/b:free", "x", "mp3"), default));
        Assert.Equal((code, false), (e.Code, e.Answered));
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task The_speech_model_list_reads_what_a_model_takes_and_only_the_id_makes_it_free()
    {
        const string body = """
            {"data":[
              {"id":"a/all:free","name":"All","input_modalities":[{"type":"text"},{"type":"audio","supported_inputs":{"references":{"min":1,"max":1}}}],
               "output_modalities":[{"type":"speech","supported_parameters":{"voice":{"type":"unknown"},"response_format":{"type":"enum","values":["mp3","pcm"]},"speed":{"type":"range","min":0.5,"max":2},"instructions":{"type":"unknown"}}}]},
              {"id":"b/paid","name":"Paid","pricing":{"prompt":"0","completion":"0"},"input_modalities":[{"type":"text"}],
               "output_modalities":[{"type":"speech","supported_parameters":{"voice":{"type":"enum","values":["anna","ben"]},"response_format":{"type":"enum","values":["pcm"]}}}]}
            ]}
            """;
        var stub = new Stub(HttpStatusCode.OK, () => new StringContent(body, Encoding.UTF8, "application/json"));
        var models = await Provider(stub).ListSpeechModelsAsync(default);

        Assert.Equal("https://openrouter.ai/api/v1/audio/speech/models", stub.Last!.RequestUri!.ToString());
        var all = models.Single(m => m.Id == "a/all:free");
        Assert.Equal((true, true, true, 0.5, 2.0), (all.Free, all.Clip, all.Instructions, all.SpeedMin!.Value, all.SpeedMax!.Value));
        Assert.Equal(["mp3", "pcm"], all.Formats);
        Assert.Empty(all.Voices!);
        var paid = models.Single(m => m.Id == "b/paid");
        Assert.Equal((false, false, false, (double?)null), (paid.Free, paid.Clip, paid.Instructions, paid.SpeedMin));
        Assert.Equal(["anna", "ben"], paid.Voices!);
    }
}
