using PastePlus.Core.Services;
using Xunit;

namespace PastePlus.Tests;

public sealed class TranslationEndpointPolicyTests
{
    [Theory]
    [InlineData("https://api.openai.com", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.openai.com/v1/chat/completions/", "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://api.deepseek.com/chat/completions", "https://api.deepseek.com/chat/completions")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode/v1", "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4", "https://open.bigmodel.cn/api/paas/v4/chat/completions")]
    [InlineData("https://example.com/custom-proxy", "https://example.com/custom-proxy")]
    [InlineData("https://my-azure.openai.azure.com/openai/deployments/gpt4/chat/completions?api-version=2024-06-01", "https://my-azure.openai.azure.com/openai/deployments/gpt4/chat/completions?api-version=2024-06-01")]
    [InlineData("http://127.0.0.1:11434/v1", "http://127.0.0.1:11434/v1/chat/completions")]
    [InlineData("http://localhost:1234", "http://localhost:1234/v1/chat/completions")]
    public void NormalizesValidEndpoints(string input, string expected)
    {
        var ok = TranslationEndpointPolicy.TryNormalize(input, out var uri, out var error);

        Assert.True(ok, error);
        Assert.NotNull(uri);
        Assert.Null(error);
        Assert.Equal(expected, uri!.AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("http://api.openai.com/v1")]
    [InlineData("ftp://api.openai.com/v1")]
    [InlineData("https://user:pass@api.openai.com/v1")]
    public void RejectsInvalidOrInsecureEndpoints(string? input)
    {
        var ok = TranslationEndpointPolicy.TryNormalize(input, out var uri, out var error);

        Assert.False(ok);
        Assert.Null(uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void UsesAuthorityAsCredentialKey()
    {
        Assert.True(TranslationEndpointPolicy.TryNormalize("https://api.openai.com/v1", out var openai, out _));
        Assert.True(TranslationEndpointPolicy.TryNormalize("http://127.0.0.1:11434/v1", out var local, out _));

        Assert.Equal("api.openai.com", TranslationEndpointPolicy.CredentialKey(openai!));
        Assert.Equal("127.0.0.1:11434", TranslationEndpointPolicy.CredentialKey(local!));
    }

    [Fact]
    public void ExtractsErrorMessagesFromApiResponses()
    {
        Assert.Equal("Incorrect API key provided", TranslationEndpointPolicy.TryExtractErrorMessage("""{"error":{"message":"Incorrect API key provided"}}"""));
        Assert.Equal("Rate limit exceeded", TranslationEndpointPolicy.TryExtractErrorMessage("""{"message":"Rate limit\nexceeded"}"""));
        Assert.Equal("Invalid model", TranslationEndpointPolicy.TryExtractErrorMessage("""{"detail":"Invalid model"}"""));
        Assert.Null(TranslationEndpointPolicy.TryExtractErrorMessage("not json"));
        Assert.Null(TranslationEndpointPolicy.TryExtractErrorMessage(""));

        var longMsg = new string('x', 300);
        var extracted = TranslationEndpointPolicy.TryExtractErrorMessage("{\"error\":{\"message\":\"" + longMsg + "\"}}");
        Assert.NotNull(extracted);
        Assert.True(extracted!.Length <= 241);
        Assert.EndsWith("…", extracted);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1/models")]
    [InlineData("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", "https://dashscope.aliyuncs.com/compatible-mode/v1/models")]
    [InlineData("https://open.bigmodel.cn/api/paas/v4/chat/completions", "https://open.bigmodel.cn/api/paas/v4/models")]
    [InlineData("https://api.deepseek.com/chat/completions", "https://api.deepseek.com/models")]
    [InlineData("http://127.0.0.1:11434/v1/chat/completions", "http://127.0.0.1:11434/v1/models")]
    [InlineData("https://example.com/custom", "https://example.com/custom/models")]
    public void DerivesModelsEndpointFromChatEndpoint(string chatUrl, string expectedModelsUrl)
    {
        Assert.True(TranslationEndpointPolicy.TryDeriveModelsEndpoint(new Uri(chatUrl), out var modelsUri));
        Assert.NotNull(modelsUri);
        Assert.Equal(expectedModelsUrl, modelsUri!.AbsoluteUri);
    }

    [Fact]
    public void ParsesDeduplicatesAndSortsModelIds()
    {
        var openAiBody = """{"object":"list","data":[{"id":"gpt-4.1-mini"},{"id":"deepseek-chat"},{"id":"GPT-4.1-MINI"},{"id":"  "},{"id":"claude-sonnet-4"}]}""";
        var openAiModels = TranslationEndpointPolicy.ParseModelIds(openAiBody);
        Assert.Equal(["claude-sonnet-4", "deepseek-chat", "gpt-4.1-mini"], openAiModels);

        var ollamaBody = """{"models":[{"name":"qwen2.5:7b"},{"name":"llama3.2:3b"}]}""";
        var ollamaModels = TranslationEndpointPolicy.ParseModelIds(ollamaBody);
        Assert.Equal(["llama3.2:3b", "qwen2.5:7b"], ollamaModels);

        Assert.Empty(TranslationEndpointPolicy.ParseModelIds(""));
        Assert.Empty(TranslationEndpointPolicy.ParseModelIds("not json"));
    }
}
