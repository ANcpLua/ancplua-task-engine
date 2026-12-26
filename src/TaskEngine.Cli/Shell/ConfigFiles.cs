using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.State;
using Fprog;

namespace Ancplua.TaskEngine.Config;

/// <summary>Reads and writes <c>.taskengine/config.json</c> on disk.</summary>
public static class ConfigFiles
{
    public static Result<EngineConfig, string> Load(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, EngineConfig.RelativePath);
        if (!File.Exists(path))
        {
            return new Error<string>($"No configuration at {path}. Run `task-engine init --owner OWNER --name NAME` first.");
        }
        return EngineJson.DeserializeConfig(File.ReadAllText(path), path) switch
        {
            Ok<EngineConfig> ok => ok.Value.Validate(path),
            Error<string> error => new Error<string>(error.Reason),
        };
    }

    public static Result<EngineConfig, string> Save(EngineConfig config, string repositoryRoot) =>
        config.Validate(EngineConfig.RelativePath) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<EngineConfig> ok => Write(ok.Value, repositoryRoot),
        };

    private static Result<EngineConfig, string> Write(EngineConfig config, string repositoryRoot)
    {
        StateFiles.WriteAtomic(Path.Combine(repositoryRoot, EngineConfig.RelativePath), EngineJson.SerializeConfig(config));
        return new Ok<EngineConfig>(config);
    }
}
