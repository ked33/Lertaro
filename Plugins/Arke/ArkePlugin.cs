using System.Reflection;
using Lertaro.PluginSdk.Abstractions;
using Lertaro.PluginSdk.Abstractions.Plugins;
using Lertaro.PluginSdk.Services;

namespace Lertaro.Plugins.Arke;

public sealed class ArkePlugin : IPlugin, IConfigurable, ITranslationProvider
{
    internal const string PluginId = "Lertaro.Plugins.Arke";

    private static readonly Dictionary<string, Dictionary<string, string>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock = new();

    public string Name => "Arke";

    public string Description => TranslationService.Get("Arke_PluginDesc");

    public IReadOnlyList<string> SupportedCultures =>
        TranslationService.GetSupportedCultures(Assembly.GetExecutingAssembly());

    public IReadOnlyDictionary<string, string> GetTranslations(string cultureName)
    {
        lock (CacheLock)
        {
            if (Cache.TryGetValue(cultureName, out var cached))
                return cached;

            var translations = TranslationService.LoadEmbeddedTranslations(
                Assembly.GetExecutingAssembly(), cultureName, "Plugin");
            Cache[cultureName] = translations;
            return translations;
        }
    }

    public PluginConfigSchema GetConfigSchema() => new()
    {
        Fields =
        [
            new()
            {
                Key = "EnableInlineSearch",
                LabelKey = "Plugins_Arke_EnableInlineSearch",
                DescriptionKey = "Plugins_Arke_EnableInlineSearchDesc",
                FieldType = ConfigFieldType.Boolean,
                DefaultValue = true
            },
            new()
            {
                Key = "EnableQuickNav",
                LabelKey = "Plugins_Arke_EnableQuickNav",
                DescriptionKey = "Plugins_Arke_EnableQuickNavDesc",
                FieldType = ConfigFieldType.Boolean,
                DefaultValue = true
            }
        ]
    };
}
