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
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
