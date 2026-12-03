using System.Collections.ObjectModel;
using System.Xml.Serialization;
using MediathekView.Api.Models.Enums;

namespace MediathekView.Api.Models;

/// <summary>
/// Defines a filter for the search.
/// </summary>
/// <remarks>
/// <see cref="XmlTypeAttribute"/> is set explicitly to avoid an XmlSerializer type-mapping
/// collision with the upstream plugin's identically-named type when both are loaded side by
/// side - see the remarks on <c>Jellyfin.Plugin.MediathekViewDL.CuriousApe2020Fork.Configuration.PluginConfiguration</c> for the full explanation.
/// This type is reachable from the plugin configuration via
/// <c>SearchSettings.Criteria</c> in the plugin.
/// </remarks>
[XmlType(TypeName = "MediathekViewDLForkQueryFieldsDto")]
public record QueryFieldsDto
{
    /// <summary>
    /// Gets the fields to search in.
    /// </summary>
    public Collection<QueryFieldType> Fields { get; init; } = new();

    /// <summary>
    /// Gets or sets the search query.
    /// </summary>
    public string Query { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether this is an exclusion filter (NOT).
    /// </summary>
    public bool IsExclude { get; set; }
}
