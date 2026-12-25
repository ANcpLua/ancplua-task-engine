using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine;

/// <summary>JSON settings shared by every file the engine reads or writes.</summary>
public static class EngineJson
{
    /// <summary>
    /// Deterministic output (two-space indent, <c>\n</c>, nulls written, readable Unicode) and strict
    /// input: unknown members, missing required members and nulls in non-nullable members fail.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        NumberHandling = JsonNumberHandling.Strict,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";

    public static T Deserialize<T>(string json, string source)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options)
                ?? throw new EngineException($"{source}: the file holds JSON null.");
        }
        catch (JsonException e)
        {
            throw new EngineException($"{source}: {e.Message}", e);
        }
    }
}

/// <summary>The engine's name and version as they appear in every export.</summary>
public static class EngineInfo
{
    public const string Name = "ancplua-task-engine";

    public static string Version { get; } =
        typeof(EngineInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The engine assembly has no informational version.");

    public static GeneratorInfo Generator => new(Name, Version);
}

/// <summary>A failure the CLI reports as a message, without a stack trace.</summary>
public class EngineException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>String-only enum converter that rejects numeric enum values.</summary>
internal sealed class StrictStringEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(allowIntegerValues: false)
    where TEnum : struct, Enum;
