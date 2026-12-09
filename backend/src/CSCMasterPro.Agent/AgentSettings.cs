using System.Text.Json;

namespace CSCMasterPro.Agent;

/// The agent's settings on this PC: %LOCALAPPDATA%\CSCMasterPro\agent.json.
public class AgentSettings
{
    /// The server, e.g. https://csc.example.com (or http://localhost:5080 while developing).
    public string ServerUrl { get; set; } = "http://localhost:5080";
    /// From Config > Storage > "Create agent key" in the web app.
    public string Key { get; set; } = "";
    /// Where application images are kept on this PC (one folder per application).
    public string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CSC Applications");
    /// This PC's agent id: made at first start and kept. A per-PC key makes the server answer with its own id (kept here
    /// instead). The web app on this PC learns it from http://127.0.0.1:47821/whoami and sends it with its calls, so the
    /// server talks to THIS agent only.
    public string AgentId { get; set; } = "";
    /// This PC's name as the server shows it (set by the server; empty: the PC name).
    public string Label { get; set; } = "";
    /// OCR language files; empty: the tessdata folder next to the program.
    public string TessdataPath { get; set; } = "";

    public static string FilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CSCMasterPro", "agent.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public bool IsComplete => ServerUrl.Length > 0 && Key.Length > 0;

    public static AgentSettings Load()
    {
        try
        {
            var s = File.Exists(FilePath) ? JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(FilePath)) ?? new() : new();
            if (!Guid.TryParse(s.AgentId, out _))
            {
                s.AgentId = Guid.NewGuid().ToString();
                if (File.Exists(FilePath)) s.Save();   // a new install saves at the end of setup
            }
            return s;
        }
        catch (JsonException)
        {
            return new() { AgentId = Guid.NewGuid().ToString() };
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
