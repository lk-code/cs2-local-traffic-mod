using System.Collections.Generic;
using Colossal;

namespace LocalTrafficOnly.Localization
{
    /// <summary>English (en-US) localization source for the mod.</summary>
    public sealed class LocaleEN : IDictionarySource
    {
        /// <summary>Returns the English key/value pairs for all mod strings.</summary>
        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors,
            Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                { LocaleKeys.UpgradeName, "Local Traffic Only" },
                { LocaleKeys.UpgradeTooltip, "Mark this street as resident-access-only. Vehicles may only use it if their trip starts or ends inside the same zone. City, service and emergency vehicles are exempt. Highways cannot be marked." },
                { LocaleKeys.InfoViewTitle, "Local Traffic Only" },
                { LocaleKeys.InfoViewTooltip, "Highlights resident-access-only streets and their zones." },
            };
        }

        /// <inheritdoc/>
        public void Unload()
        {
        }
    }
}
