using System.Text.Json;
using System.Text.Json.Nodes;
using Deadsmile.Core;

namespace Deadsmile.Worker;

internal static class Program
{
    private static async Task<int> Main()
    {
        LauncherLog.Initialize();
        using var host = new LauncherHost();
        string? line;
        while ((line = await Console.In.ReadLineAsync()) is not null)
        {
            long id = 0;
            string command = "";
            try
            {
                using var request = JsonDocument.Parse(line);
                var root = request.RootElement;
                id = root.TryGetProperty("id", out var idValue) ? idValue.GetInt64() : 0;
                command = root.TryGetProperty("command", out var commandValue) ? commandValue.GetString() ?? "" : "";
                var payload = root.TryGetProperty("payload", out var data)
                    ? JsonNode.Parse(data.GetRawText()) as JsonObject ?? new JsonObject()
                    : new JsonObject();
                try
                {
                    var result = await host.Execute(command, payload);
                    await Reply(new { id, ok = true, data = result });
                }
                catch (Exception ex)
                {
                    var code = ex is LauncherException launcher ? launcher.Code : "INTERNAL_ERROR";
                    LauncherLog.Error("Worker", "command failed; command=" + command + "; code=" + code, ex);
                    await Reply(new { id, ok = false, error = code });
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Error("Worker", "invalid RPC message", ex);
                await Reply(new { id, ok = false, error = "INVALID_REQUEST" });
            }
        }
        return 0;
    }

    private static async Task Reply<T>(T value)
    {
        // The worker protocol is line-delimited JSON. Storage.JsonOptions is intentionally
        // indented for files, so never use it for stdout RPC frames.
        var rpcOptions = new JsonSerializerOptions(Storage.JsonOptions) { WriteIndented = false };
        await Console.Out.WriteLineAsync(JsonSerializer.Serialize(value, rpcOptions));
        await Console.Out.FlushAsync();
    }
}