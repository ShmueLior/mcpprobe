namespace McpProbe.Linting;

/// <summary>Which kind of MCP item a lint finding is about.</summary>
public enum LintTargetKind
{
    /// <summary>A tool.</summary>
    Tool = 0,

    /// <summary>A prompt.</summary>
    Prompt = 1,

    /// <summary>A resource from <c>resources/list</c>.</summary>
    Resource = 2,

    /// <summary>A resource template from <c>resources/templates/list</c>.</summary>
    ResourceTemplate = 3,

    /// <summary>The server itself, for example its initialize <c>instructions</c>.</summary>
    Server = 4,
}
