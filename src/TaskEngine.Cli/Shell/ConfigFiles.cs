using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Config;

/// <summary>Reads and writes <c>.taskengine/config.json</c> on disk.</summary>
public static class ConfigFiles
{
    public static EngineConfig Load(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, EngineConfig.RelativePath);
        if (!File.Exists(path))
        {
            throw new EngineException($"No configuration at {path}. Run `task-engine init --owner OWNER --name NAME` first.");
        }
        var config = EngineJson.Deserialize<EngineConfig>(File.ReadAllText(path), path);
        config.Validate(path);
        return config;
    }

    public static void Save(EngineConfig config, string repositoryRoot)
    {
        config.Validate(EngineConfig.RelativePath);
        StateFiles.WriteAtomic(Path.Combine(repositoryRoot, EngineConfig.RelativePath), EngineJson.Serialize(config));
    }
}
