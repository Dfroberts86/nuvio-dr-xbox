using System;
using System.Collections.Generic;
using System.Linq;

namespace Nuvio.Core.Models
{
    public class Addon
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Description { get; set; }
        public string Logo { get; set; }
        public string Background { get; set; }
        public string BaseUrl { get; set; } = string.Empty;
        public List<AddonCatalogDescriptor> Catalogs { get; set; } = new List<AddonCatalogDescriptor>();
        public List<string> Types { get; set; } = new List<string>();
        public List<AddonResource> Resources { get; set; } = new List<AddonResource>();
        public List<string> IdPrefixes { get; set; } = new List<string>();
        public AddonBehaviorHints BehaviorHints { get; set; }
        public bool Enabled { get; set; } = true;

        // True when the manifest names this resource at all, regardless of
        // its declared types/idPrefixes. Some addons declare a stream
        // resource with narrow type/prefix lists but still answer stream
        // requests outside them, so callers may query anyway.
        public bool DeclaresResource(string resourceName)
        {
            return Resources.Any(r => string.Equals(r.Name, resourceName, StringComparison.OrdinalIgnoreCase));
        }

        public bool SupportsResource(string resourceName, string type = null, string id = null)
        {
            if (!Enabled) return false;
            // Some addons omit the resources array entirely; don't filter
            // those out - query them and let the response decide.
            if (Resources.Count == 0) return true;
            var matchingResources = Resources
                .Where(r => string.Equals(r.Name, resourceName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matchingResources.Count == 0) return false;

            return matchingResources.Any(res =>
            {
                if (!string.IsNullOrEmpty(type))
                {
                    var supportedTypes = (res.Types != null && res.Types.Count > 0) ? res.Types : Types;
                    if (supportedTypes.Count > 0 && !supportedTypes.Any(t => string.Equals(t, type, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                }

                if (!string.IsNullOrEmpty(id))
                {
                    var prefixes = (res.IdPrefixes != null && res.IdPrefixes.Count > 0) ? res.IdPrefixes : IdPrefixes;
                    if (prefixes != null && prefixes.Count > 0 && !prefixes.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                }

                return true;
            });
        }
    }

    public class AddonCatalogDescriptor
    {
        public string Type { get; set; } = "movie";
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<AddonCatalogExtra> Extra { get; set; } = new List<AddonCatalogExtra>();
        public List<string> ExtraRequired { get; set; } = new List<string>();
        public int? PageSize { get; set; }
        public bool ShowInHome { get; set; } = true;
        public bool HasExplicitShowInHome { get; set; }

        public bool SupportsExtra(string name) =>
            Extra.Any(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) ||
            ExtraRequired.Any(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase));

        public bool IsSearchOnly =>
            Extra.Any(e => string.Equals(e.Name, "search", StringComparison.OrdinalIgnoreCase) && e.IsRequired) ||
            ExtraRequired.Any(e => string.Equals(e, "search", StringComparison.OrdinalIgnoreCase));

        public bool SupportsSearch => SupportsExtra("search");

        public bool SupportsSkip => SupportsExtra("skip");

        /// <summary>
        /// Defaults for required catalog extras that can be sent as URL arguments.
        /// Search and skip are request controls, never auto-filled catalog extras.
        /// </summary>
        public Dictionary<string, string> GetRequiredExtraDefaults()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in ExtraRequired ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(name) ||
                    string.Equals(name, "search", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "skip", StringComparison.OrdinalIgnoreCase))
                    continue;
                var rich = Extra.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                if (rich != null && !string.IsNullOrWhiteSpace(rich.DefaultValue))
                    result[rich.Name] = rich.DefaultValue.Trim();
            }
            foreach (var e in Extra ?? new List<AddonCatalogExtra>())
            {
                if (e == null || !e.IsRequired || string.IsNullOrWhiteSpace(e.Name) ||
                    string.Equals(e.Name, "search", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Name, "skip", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(e.DefaultValue))
                    result[e.Name] = e.DefaultValue.Trim();
                else
                    result.Remove(e.Name);
            }
            return result;
        }

        public bool HasRequiredExtraWithoutDefault()
        {
            var defaults = GetRequiredExtraDefaults();
            foreach (var name in ExtraRequired ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(name) ||
                    string.Equals(name, "search", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "skip", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!defaults.ContainsKey(name)) return true;
            }
            foreach (var e in Extra ?? new List<AddonCatalogExtra>())
            {
                if (e == null || !e.IsRequired || string.IsNullOrWhiteSpace(e.Name) ||
                    string.Equals(e.Name, "search", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(e.Name, "skip", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!defaults.ContainsKey(e.Name)) return true;
            }
            return Extra.Any(e => string.Equals(e.Name, "search", StringComparison.OrdinalIgnoreCase) && e.IsRequired);
        }

        public bool IsHomeRequestEligible()
        {
            if (HasExplicitShowInHome) return ShowInHome && !HasRequiredExtraWithoutDefault();
            return !HasRequiredExtraWithoutDefault();
        }

        public List<string> GenreOptions =>
            Extra.FirstOrDefault(e => string.Equals(e.Name, "genre", StringComparison.OrdinalIgnoreCase))?.Options
            ?? new List<string>();
    }

    public class AddonCatalogExtra
    {
        public string Name { get; set; } = string.Empty;
        public bool IsRequired { get; set; }
        public List<string> Options { get; set; } = new List<string>();
        public string DefaultValue { get; set; }
    }

    public class AddonResource
    {
        public string Name { get; set; } = string.Empty;
        public List<string> Types { get; set; } = new List<string>();
        public List<string> IdPrefixes { get; set; } = new List<string>();
    }

    public class AddonBehaviorHints
    {
        public bool? Configurable { get; set; }
        public bool? ConfigurationRequired { get; set; }
    }

    public class InstalledAddonConfig
    {
        public string Url { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
    }
}
