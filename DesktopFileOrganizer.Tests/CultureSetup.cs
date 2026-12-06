using System.Globalization;
using System.Runtime.CompilerServices;

internal static class CultureSetup
{
    [ModuleInitializer]
    internal static void Apply()
    {
        var name = Environment.GetEnvironmentVariable("DFO_TEST_CULTURE");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }
}
