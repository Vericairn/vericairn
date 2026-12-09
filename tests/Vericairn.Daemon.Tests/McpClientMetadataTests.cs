// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vericairn.Daemon.Tests;

public sealed class McpClientMetadataTests
{
    private const string ClientId = "https://client.example/registration.json";
    private static readonly string[] Redirects = ["https://client.example/callback"];

    [Fact]
    public void ChatGptDocumentSupportsPublicAuthentication()
    {
        const string client = "https://chatgpt.com/oauth/client.json";
        using JsonDocument document = ReadFixture("chatgpt-client.json");

        McpClientMetadata metadata = Assert.IsType<McpClientMetadata>(
            McpClientMetadata.Parse(document.RootElement, client, dynamic: false));
        Assert.Equal(client, metadata.Id);
        Assert.Equal("ChatGPT", metadata.Name);
        Assert.Equal(["https://chatgpt.com/connector_platform_oauth_redirect"], metadata.Redirects);
    }

    [Fact]
    public void ClaudeCodeDocumentInfersNativeApplicationType()
    {
        const string client = "https://claude.ai/oauth/claude-code-client-metadata";
        using JsonDocument document = ReadFixture("claude-code-client.json");

        McpClientMetadata metadata = Assert.IsType<McpClientMetadata>(
            McpClientMetadata.Parse(document.RootElement, client, dynamic: false));
        Assert.Equal(client, metadata.Id);
        Assert.Equal("Claude Code", metadata.Name);
        Assert.Equal("native", metadata.ApplicationType);
        Assert.Equal(["http://localhost/callback", "http://127.0.0.1/callback"], metadata.Redirects);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("web", false)]
    [InlineData("native", true)]
    public void MixedRedirectsRequireExplicitNativeApplicationType(string? application, bool accepted)
    {
        string[] redirects = ["http://localhost/callback", Redirects[0]];
        JsonElement document = CreateDocument("""{"token_endpoint_auth_method":"none"}""", redirects, application);
        McpClientMetadata? metadata = McpClientMetadata.Parse(document, ClientId, dynamic: false);
        if (!accepted)
        {
            Assert.Null(metadata);
            return;
        }

        Assert.NotNull(metadata);
        Assert.Equal("native", metadata.ApplicationType);
        Assert.Equal(redirects, metadata.Redirects);
    }

    [Theory]
    [InlineData("""{"token_endpoint_auth_method":"none"}""")]
    [InlineData("""{"token_endpoint_auth_methods_supported":["none"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt","token_endpoint_auth_methods_supported":["none","private_key_jwt"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"tls_client_auth","token_endpoint_auth_methods_supported":["none","tls_client_auth"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":["none"]}""")]
    public void MetadataDocumentsAcceptExplicitPublicAuthentication(string authentication)
    {
        Assert.NotNull(McpClientMetadata.Parse(CreateDocument(authentication), ClientId, dynamic: false));
    }

    [Theory]
    [InlineData("""{"token_endpoint_auth_method":"tls_client_auth","token_endpoint_auth_methods_supported":["none"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":["private_key_jwt"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":[]}""")]
    public void MetadataDocumentsRejectConflictingAuthenticationDeclarations(string authentication)
    {
        Assert.Null(McpClientMetadata.Parse(CreateDocument(authentication), ClientId, dynamic: false));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt"}""")]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt","token_endpoint_auth_methods_supported":["private_key_jwt"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"client_secret_post","token_endpoint_auth_methods_supported":["none"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"client_secret_jwt","token_endpoint_auth_methods_supported":["none"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"none","token_endpoint_auth_methods_supported":["none","client_secret_basic"]}""")]
    [InlineData("""{"token_endpoint_auth_method":"none","client_secret":null}""")]
    [InlineData("""{"token_endpoint_auth_methods_supported":["none"],"client_secret_expires_at":0}""")]
    public void MetadataDocumentsRequirePublicAuthenticationAndRejectClientSecrets(string authentication)
    {
        Assert.Null(McpClientMetadata.Parse(CreateDocument(authentication), ClientId, dynamic: false));
    }

    [Theory]
    [InlineData("grant_types", """["authorization_code"]""", true)]
    [InlineData("grant_types", """["client_credentials","authorization_code","refresh_token"]""", true)]
    [InlineData("grant_types", """["client_credentials","refresh_token"]""", false)]
    [InlineData("grant_types", """["client_credentials"]""", false)]
    [InlineData("grant_types", """["AUTHORIZATION_CODE"]""", false)]
    [InlineData("grant_types", "[]", false)]
    [InlineData("grant_types", "null", false)]
    [InlineData("grant_types", """["authorization_code",1]""", false)]
    [InlineData("response_types", """["token","code"]""", true)]
    [InlineData("response_types", """["token"]""", false)]
    [InlineData("response_types", "[]", false)]
    [InlineData("response_types", "\"code\"", false)]
    [InlineData("response_types", """["code",null]""", false)]
    public void MetadataDocumentsRequireCodeInEachExplicitGrantOrResponseDeclaration(string field, string value, bool accepted)
    {
        JsonElement document = CreateDocument($$"""{"token_endpoint_auth_method":"none","{{field}}":{{value}}}""");
        Assert.Equal(accepted, McpClientMetadata.Parse(document, ClientId, dynamic: false) is not null);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"token_endpoint_auth_method":"none"}""", true)]
    [InlineData("""{"token_endpoint_auth_method":"private_key_jwt","token_endpoint_auth_methods_supported":["none"]}""", false)]
    [InlineData("""{"token_endpoint_auth_method":"none","client_secret":null}""", false)]
    public void DynamicRegistrationAcceptsOnlyItsPublicDefaultOrExplicitNone(string authentication, bool accepted)
    {
        Assert.Equal(accepted, McpClientMetadata.Parse(CreateDocument(authentication), "dynamic-client", dynamic: true) is not null);
    }

    [Fact]
    public void DynamicRegistrationDefaultsToWebAndAppliesTheWebRedirectRules()
    {
        const string client = "dynamic-client";
        const string loopback = "http://localhost:3000/callback";
        static JsonElement OmittedApplicationType(string redirect) => JsonSerializer.SerializeToElement(new
        {
            client_name = "Test client",
            redirect_uris = new[] { redirect },
            token_endpoint_auth_method = "none",
        });

        McpClientMetadata registration = Assert.IsType<McpClientMetadata>(
            McpClientMetadata.Parse(OmittedApplicationType("https://client.example/callback"), client, dynamic: true));
        Assert.Equal("web", registration.ApplicationType);
        Assert.Null(McpClientMetadata.Parse(OmittedApplicationType(loopback), client, dynamic: true));

        JsonElement native = JsonSerializer.SerializeToElement(new
        {
            client_name = "Test client",
            redirect_uris = new[] { loopback },
            application_type = "native",
        });
        Assert.Equal("native", McpClientMetadata.Parse(native, client, dynamic: true)?.ApplicationType);
    }

    [Theory]
    [InlineData('\u061c')]
    [InlineData('\u200f')]
    [InlineData('\u202e')]
    [InlineData('\u2067')]
    public void ClientNamesRejectBidirectionalControls(char control)
    {
        static JsonElement Document(string name) => JsonSerializer.SerializeToElement(new
        {
            client_id = ClientId,
            client_name = name,
            redirect_uris = Redirects,
            token_endpoint_auth_method = "none",
        });

        Assert.Null(McpClientMetadata.Parse(Document("Example " + control + " client"), ClientId, dynamic: false));
        Assert.NotNull(McpClientMetadata.Parse(Document("مثال"), ClientId, dynamic: false));
    }

    private static JsonDocument ReadFixture(string filename) =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", filename)));

    private static JsonElement CreateDocument(string metadata, string[]? redirects = null, string? application = null)
    {
        JsonObject document = JsonNode.Parse(metadata)!.AsObject();
        document["client_id"] = ClientId;
        document["client_name"] = "Test client";
        document["redirect_uris"] = JsonSerializer.SerializeToNode(redirects ?? Redirects);
        if (application is not null) document["application_type"] = application;
        return JsonSerializer.SerializeToElement(document);
    }
}
