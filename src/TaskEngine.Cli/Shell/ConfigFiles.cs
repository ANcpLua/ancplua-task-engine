using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.State;
using Fprog;

namespace Ancplua.TaskEngine.Config;

public static class ConfigFiles
{
    public static Result<EngineConfig, string> Load(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, EngineConfig.RelativePath);
        if (!File.Exists(path))
            return new Error<string>($"No configuration at {path}. Run `task-engine init --owner OWNER --name NAME` first.");
        return EngineJson.Deserialize<EngineConfig>(File.ReadAllText(path), path)
            .Bind(config => config.Validate(path));
    }

    public static Result<EngineConfig, string> Save(EngineConfig config, string repositoryRoot) =>
        config.Validate(EngineConfig.RelativePath)
            .Map(valid => Write(valid, repositoryRoot));

    private static EngineConfig Write(EngineConfig config, string repositoryRoot)
    {
        StateFiles.WriteAtomic(Path.Combine(repositoryRoot, EngineConfig.RelativePath), EngineJson.Serialize(config));
        return config;
    }
}
