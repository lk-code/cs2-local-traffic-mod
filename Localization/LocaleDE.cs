using System.Collections.Generic;
using Colossal;

namespace LocalTrafficOnly.Localization
{
    /// <summary>German (de-DE) localization source for the mod ("Anliegerzone").</summary>
    public sealed class LocaleDE : IDictionarySource
    {
        /// <summary>Returns the German key/value pairs for all mod strings.</summary>
        public IEnumerable<KeyValuePair<string, string>> ReadEntries(
            IList<IDictionaryEntryError> errors,
            Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                { LocaleKeys.UpgradeName, "Anliegerzone" },
                { LocaleKeys.UpgradeTooltip, "Markiert diese Straße als Anliegerstraße. Fahrzeuge dürfen sie nur nutzen, wenn ihre Fahrt in derselben Zone beginnt oder endet. Stadt-, Versorgungs- und Einsatzfahrzeuge sind ausgenommen. Autobahnen können nicht markiert werden." },
                { LocaleKeys.InfoViewTitle, "Anliegerzone" },
                { LocaleKeys.InfoViewTooltip, "Hebt Anliegerstraßen und ihre Zonen hervor." },
            };
        }

        /// <inheritdoc/>
        public void Unload()
        {
        }
    }
}
