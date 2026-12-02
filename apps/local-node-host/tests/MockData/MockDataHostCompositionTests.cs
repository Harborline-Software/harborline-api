using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using Xunit;

namespace Harborline.Api.LocalNodeHost.Tests.MockData;

/// <summary>
/// T-1311 — the composed node serves the mock dataset in place of the pack navigation when
/// <c>LocalNode:MockData:Enabled</c> is on in Development, and serves none of it otherwise.
/// </summary>
[Collection("Harborline process environment")]
public sealed class MockDataHostCompositionTests
{
    private const string Token = "t-1311-mock-data-token";

    [Fact]
    public async Task Development_node_with_mock_data_serves_the_dataset_and_its_navigation()
    {
        await WithNodeAsync(mockData: true, async client =>
        {
            using var navigation = await client.GetAsync("/api/local-node/navigation/workspaces");
            Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
            using var json = JsonDocument.Parse(await navigation.Content.ReadAsStringAsync());
            Assert.Equal("mock-data", json.RootElement.GetProperty("pack").GetProperty("packId").GetString());

            using var page = await client.GetAsync("/api/local-node/pages/todo.list");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        });
    }

    [Fact]
    public async Task Node_without_mock_data_serves_none_of_it()
    {
        await WithNodeAsync(mockData: false, async client =>
        {
            using var page = await client.GetAsync("/api/local-node/pages/todo.list");
            Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
            using var navigation = await client.GetAsync("/api/local-node/navigation/workspaces");
            Assert.Equal(HttpStatusCode.OK, navigation.StatusCode);
            Assert.DoesNotContain("mock-data", await navigation.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        });
    }

    private static async Task WithNodeAsync(bool mockData, Func<HttpClient, Task> verify)
    {
        string[] keys = ["DOTNET_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT", "ASPNETCORE_URLS", "LocalNode__HealthPort",
            "LocalNode__RootSeedHex", "LocalNode__MockData__Enabled"];
        var previous = keys.ToDictionary(key => key, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        var dataDirectory = Path.Combine(Path.GetTempPath(), $"harborline-t1311-mock-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDirectory);
        try
        {
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", "Development");
            Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Development");
            Environment.SetEnvironmentVariable("ASPNETCORE_URLS", "http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("LocalNode__HealthPort", "0");
            Environment.SetEnvironmentVariable("LocalNode__RootSeedHex", new string('7', 64));
            Environment.SetEnvironmentVariable("LocalNode__MockData__Enabled", mockData ? "true" : "false");

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            // StartAsync honours the token itself and unwinds the composition before it throws.
            var baseUri = await LocalNodeHostRuntime.StartAsync(Token, dataDirectory, timeout.Token);
            using var client = new HttpClient { BaseAddress = baseUri };
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            await verify(client);
        }
        finally
        {
            try
            {
                // A no-op when nothing is running; otherwise waits for the composition to unwind.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await LocalNodeHostRuntime.StopAsync(timeout.Token);
            }
            finally
            {
                foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
                try { Directory.Delete(dataDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
