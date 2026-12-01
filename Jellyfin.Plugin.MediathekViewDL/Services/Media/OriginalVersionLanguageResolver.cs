using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Media;

/// <inheritdoc/>
public class OriginalVersionLanguageResolver : IOriginalVersionLanguageResolver
{
    private readonly IEnumerable<IBroadcasterOriginalVersionLanguageResolver> _broadcasterResolvers;
    private readonly OriginalVersionLanguageCache _cache;
    private readonly ILogger<OriginalVersionLanguageResolver> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OriginalVersionLanguageResolver"/> class.
    /// </summary>
    /// <param name="broadcasterResolvers">Every registered broadcaster-specific resolver.</param>
    /// <param name="cache">The server-wide store of earlier broadcaster answers.</param>
    /// <param name="logger">The logger.</param>
    public OriginalVersionLanguageResolver(
        IEnumerable<IBroadcasterOriginalVersionLanguageResolver> broadcasterResolvers,
        OriginalVersionLanguageCache cache,
        ILogger<OriginalVersionLanguageResolver> logger)
    {
        _broadcasterResolvers = broadcasterResolvers;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<string?> TryGetOriginalVersionLanguageAsync(string? itemWebsiteUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(itemWebsiteUrl))
        {
            _logger.LogWarning("Cannot look up original-version language: no website URL was provided for this item.");
            return null;
        }

        var key = itemWebsiteUrl.Trim();
        if (_cache.TryGet(key, out var remembered))
        {
            _logger.LogDebug(
                "Original-version language for '{Url}' taken from earlier lookup ({Outcome}: '{Language}').",
                key,
                remembered.Outcome,
                remembered.Language ?? "(none)");
            return remembered.Language;
        }

        foreach (var resolver in _broadcasterResolvers)
        {
            if (!resolver.CanResolve(key))
            {
                continue;
            }

            var lookup = await resolver.LookUpOriginalVersionLanguageAsync(key, cancellationToken).ConfigureAwait(false);
            _cache.Remember(key, lookup);
            return lookup.Language;
        }

        _logger.LogInformation("Skipping original-version language lookup for '{Url}': no broadcaster resolver recognizes this URL.", key);
        return null;
    }
}
