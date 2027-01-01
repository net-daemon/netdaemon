using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNet.Testcontainers.Containers;

namespace NetDaemon.Tests.Integration.Helpers.HomeAssistantTestContainer;

/// <summary>
/// Testcontainers container wrapper for Home Assistant integration tests.
/// </summary>
public class HomeAssistantContainer : DockerContainer
{
    private readonly HomeAssistantConfiguration _configuration;

    /// <summary>
    /// Gets the mapped Home Assistant HTTP port.
    /// </summary>
    public ushort Port => GetMappedPublicPort(8123);

    private HttpClient? _client;

    /// <summary>
    /// Gets the HTTP client configured for the Home Assistant container.
    /// </summary>
    public HttpClient Client => _client ??= new HttpClient
    {
        BaseAddress = new Uri($"http://localhost:{Port}")
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="HomeAssistantContainer"/> class.
    /// </summary>
    /// <param name="configuration">The Home Assistant container configuration.</param>
    public HomeAssistantContainer(HomeAssistantConfiguration configuration) : base(configuration)
    {
        _configuration = configuration;
    }

    /// <summary>
    /// Completes Home Assistant onboarding for the test user.
    /// </summary>
    /// <returns>The Home Assistant authorization result.</returns>
    public async Task<HomeAssistantAuthorizeResult> DoOnboarding()
    {
        var onboardingResult = await Client.PostAsync("/api/onboarding/users", JsonContent.Create(new
        {
            client_id = _configuration.ClientId,
            name = "foobar",
            username = _configuration.Username,
            password = _configuration.Password,
            language = "en-GB"
        }));

        onboardingResult.EnsureSuccessStatusCode();

        return (await onboardingResult.Content.ReadFromJsonAsync<HomeAssistantAuthorizeResult>())!;
    }
    /// <summary>
    /// Adds integrations required by the integration tests.
    /// </summary>
    /// <param name="token">The Home Assistant API access token.</param>
    /// <param name="mqttBrokerSettings">The MQTT broker settings used by Home Assistant.</param>
    public async Task AddIntegrations(string token, MqttBrokerSettings mqttBrokerSettings)
    {
        AddAuthorizationHeaders(token);
        await AddLocalCalendarIntegration();
        await AddMqttIntegration(mqttBrokerSettings);
    }

    private void AddAuthorizationHeaders(string token)
    {
        Client.DefaultRequestHeaders.Clear();
        Client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        Client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

    }
    private async Task AddLocalCalendarIntegration()
    {
        var result = await Client.PostAsync("/api/config/config_entries/flow", JsonContent.Create(new
        {
            handler = "local_calendar",
            show_advanced_options = true
        }));
        if (result.IsSuccessStatusCode)
        {
            var stream = await result.Content.ReadAsStreamAsync();
            var json = await JsonSerializer.DeserializeAsync<JsonElement>(stream);
            var flowId = json.GetProperty("flow_id").GetString();
            _ = await Client.PostAsync($"/api/config/config_entries/flow/{flowId}", JsonContent.Create(new
            {
                calendar_name = "cal"
            }));
        }
    }

    private async Task AddMqttIntegration(MqttBrokerSettings mqttBrokerSettings)
    {
        var submitFlow = await SubmitMqttIntegration(mqttBrokerSettings);
        var flowType = submitFlow.GetProperty("type").GetString();
        if (flowType != "create_entry")
        {
            throw new InvalidOperationException($"Home Assistant MQTT integration setup failed: {submitFlow}");
        }
    }

    private async Task<JsonElement> SubmitMqttIntegration(MqttBrokerSettings mqttBrokerSettings)
    {
        var result = await Client.PostAsync("/api/config/config_entries/flow", JsonContent.Create(new
        {
            handler = "mqtt",
            show_advanced_options = true
        }));

        await EnsureSuccessStatusCode(result, "starting MQTT config flow");
        var flowStep = await result.Content.ReadFromJsonAsync<JsonElement>();
        var flowId = flowStep.GetProperty("flow_id").GetString()
                     ?? throw new InvalidOperationException("Home Assistant did not return an MQTT config flow id.");

        // Home Assistant 2027.1 and later first ask how to connect to the broker, earlier versions go straight to the broker form.
        if (flowStep.GetProperty("type").GetString() == "menu")
        {
            var menuResult = await Client.PostAsync($"/api/config/config_entries/flow/{flowId}", JsonContent.Create(new
            {
                next_step_id = "broker"
            }));
            await EnsureSuccessStatusCode(menuResult, "selecting the MQTT broker connection");
            flowStep = await menuResult.Content.ReadFromJsonAsync<JsonElement>();
        }

        // The fields in the broker form differ between Home Assistant versions, and unknown fields are rejected.
        var formFields = flowStep.GetProperty("data_schema").EnumerateArray()
            .Select(field => field.GetProperty("name").GetString())
            .ToHashSet();

        var brokerSettings = new Dictionary<string, object>
        {
            ["broker"] = mqttBrokerSettings.Host,
            ["port"] = mqttBrokerSettings.Port
        };

        if (formFields.Contains("protocol"))
        {
            brokerSettings["protocol"] = "3.1.1";
        }

        if (formFields.Contains("other_settings"))
        {
            brokerSettings["other_settings"] = new Dictionary<string, object>
            {
                ["set_client_cert"] = false,
                ["set_ca_cert"] = "off",
                ["transport"] = "tcp"
            };
        }

        var submitResult = await Client.PostAsync($"/api/config/config_entries/flow/{flowId}", JsonContent.Create(brokerSettings));
        await EnsureSuccessStatusCode(submitResult, "submitting MQTT config flow");
        return await submitResult.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task EnsureSuccessStatusCode(HttpResponseMessage response, string operation)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var content = await response.Content.ReadAsStringAsync();
        throw new HttpRequestException($"Home Assistant returned {(int)response.StatusCode} ({response.StatusCode}) while {operation}: {content}");
    }

    /// <summary>
    /// Generates a Home Assistant API token from an authorization code.
    /// </summary>
    /// <param name="authCode">The Home Assistant authorization code.</param>
    /// <returns>The generated Home Assistant token result.</returns>
    public async Task<HomeAssistantTokenResult> GenerateApiToken(string authCode)
    {
        var tokenResponse = await Client.PostAsync("/auth/token", new FormUrlEncodedContent(
            new Dictionary<string, string>()
            {
                { "grant_type", "authorization_code" },
                { "code", authCode },
                { "client_id", _configuration.ClientId },
            }));

        tokenResponse.EnsureSuccessStatusCode();
        return (await tokenResponse.Content.ReadFromJsonAsync<HomeAssistantTokenResult>())!;
    }
}

/// <summary>
/// Authorization result returned by Home Assistant onboarding.
/// </summary>
/// <param name="AuthCode">The authorization code.</param>
public record HomeAssistantAuthorizeResult(
    [property:JsonPropertyName("auth_code")][property:JsonRequired]string AuthCode);

/// <summary>
/// Token result returned by the Home Assistant token endpoint.
/// </summary>
/// <param name="AccessToken">The API access token.</param>
/// <param name="TokenType">The token type.</param>
/// <param name="RefreshToken">The refresh token.</param>
/// <param name="ExpiresIn">The token lifetime in seconds.</param>
/// <param name="HaAuthProvider">The Home Assistant authentication provider.</param>
public record HomeAssistantTokenResult(
    [property:JsonPropertyName("access_token")][property:JsonRequired]string AccessToken,
    [property:JsonPropertyName("token_type")][property:JsonRequired]string TokenType,
    [property:JsonPropertyName("refresh_token")][property:JsonRequired]string RefreshToken,
    [property:JsonPropertyName("expires_in")][property:JsonRequired]int ExpiresIn,
    [property:JsonPropertyName("ha_auth_provider")][property:JsonRequired]string HaAuthProvider);

/// <summary>
/// MQTT broker settings used to configure Home Assistant.
/// </summary>
/// <param name="Host">The broker host name visible from Home Assistant.</param>
/// <param name="Port">The broker port visible from Home Assistant.</param>
public record MqttBrokerSettings(string Host, int Port);
