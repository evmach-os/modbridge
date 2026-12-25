using System.Collections.Immutable;

namespace ModBridge.Studio.Language;

/// <summary>Mapeia as tags do Roslyn (<c>WellKnownTags</c>) para nomes de <c>CompletionItemKind</c> do Monaco.</summary>
internal static class CompletionKinds
{
    /// <summary>Tipo padrão quando nenhuma tag é reconhecida.</summary>
    public const string Default = "Text";

    /// <summary>Primeira tag reconhecida (tags de acessibilidade são ignoradas).</summary>
    public static string FromTags(ImmutableArray<string> tags)
    {
        if (tags.IsDefaultOrEmpty)
        {
            return Default;
        }

        foreach (var tag in tags)
        {
            var kind = FromTag(tag);
            if (kind is not null)
            {
                return kind;
            }
        }

        return Default;
    }

    private static string? FromTag(string tag) => tag switch
    {
        "Class" => "Class",
        "Record" => "Class",
        "Structure" => "Struct",
        "RecordStruct" => "Struct",
        "Interface" => "Interface",
        "Enum" => "Enum",
        "EnumMember" => "EnumMember",
        "Delegate" => "Function",
        "Method" => "Method",
        "ExtensionMethod" => "Method",
        "Property" => "Property",
        "Field" => "Field",
        "Event" => "Event",
        "Constant" => "Constant",
        "Local" => "Variable",
        "Parameter" => "Variable",
        "RangeVariable" => "Variable",
        "Label" => "Text",
        "Namespace" => "Module",
        "Module" => "Module",
        "Assembly" => "Module",
        "Project" => "Module",
        "NuGet" => "Module",
        "Keyword" => "Keyword",
        "Intrinsic" => "Keyword",
        "Snippet" => "Snippet",
        "Operator" => "Operator",
        "TypeParameter" => "TypeParameter",
        "Reference" => "Reference",
        "File" => "File",
        "Folder" => "Folder",
        "Error" => "Issue",
        "Warning" => "Issue",
        _ => null,
    };
}
