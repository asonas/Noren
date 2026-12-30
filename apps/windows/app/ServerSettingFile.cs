using System.Text.Json;
using Noren.Core;

namespace Noren;

internal sealed class ServerSettingFile : IServerSetting
{
    private readonly string path = Path.Combine(AppPaths.Data, "connection.json");
    public string? Server
    {
        get
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(path));
                return json.RootElement.GetProperty("server").GetString();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
            { return null; }
        }
        set
        {
            Directory.CreateDirectory(AppPaths.Data);
            if (value is null) { File.Delete(path); return; }
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Create(temporary))
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("server", value);
                    writer.WriteEndObject();
                    writer.Flush();
                    stream.Flush(true);
                }
                File.Move(temporary, path, true);
            }
            finally { File.Delete(temporary); }
        }
    }
}
