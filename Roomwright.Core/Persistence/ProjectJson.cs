using System.Text.Json;
using System.Text.Json.Serialization;
using Roomwright.Core.Model;
using Roomwright.Core.Plan;

namespace Roomwright.Core.Persistence;

/// <summary>Project file format: indented JSON, camelCase, enums as strings. Source-generated so it trims safely on WebAssembly.</summary>
public static class ProjectJson
{
    public static string Serialize(Project project) => JsonSerializer.Serialize(project, ProjectJsonContext.Default.Project);

    /// <summary>Parses a project file. Throws <see cref="JsonException"/> on malformed content.</summary>
    public static Project Deserialize(string json)
    {
        var project = JsonSerializer.Deserialize(json, ProjectJsonContext.Default.Project)
            ?? throw new JsonException("The project file is empty.");
        if (project.FormatVersion > 1)
        {
            throw new JsonException($"This project was saved by a newer version (format {project.FormatVersion}).");
        }
        if (project.Schemes.IsDefaultOrEmpty)
        {
            project = project with { Schemes = [Scheme.CreateDefault("scheme-a", "Scheme A")], ActiveSchemeId = "scheme-a" };
        }
        if (project.Schemes.All(s => s.Id != project.ActiveSchemeId))
        {
            project = project with { ActiveSchemeId = project.Schemes[0].Id };
        }
        return WallGraph.SyncRooms(project);
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    IgnoreReadOnlyProperties = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(Project))]
internal sealed partial class ProjectJsonContext : JsonSerializerContext;
