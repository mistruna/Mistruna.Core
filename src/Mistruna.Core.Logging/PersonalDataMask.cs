using System.Collections.Frozen;
using Serilog.Core;
using Serilog.Events;

namespace Mistruna.Core.Logging;

/// <summary>
/// The last guard against personal data and secrets in the logs: values with these names are replaced. Texts of exceptions and values
/// inside of objects are not looked at, so code still must not log them.
/// </summary>
internal sealed class PersonalDataMask : ILogEventEnricher
{
    private static readonly FrozenSet<string> Names = new[]
    {
        "Email", "Phone", "PhoneNumber", "Username", "Password", "Token", "AccessToken", "RefreshToken", "Secret", "Authorization", "Cookie",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly ScalarValue Mask = new("***");

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        List<string>? found = null;
        foreach (var name in logEvent.Properties.Keys)
        {
            if (Names.Contains(name))
            {
                (found ??= []).Add(name);
            }
        }

        found?.ForEach(name => logEvent.AddOrUpdateProperty(new LogEventProperty(name, Mask)));
    }
}
