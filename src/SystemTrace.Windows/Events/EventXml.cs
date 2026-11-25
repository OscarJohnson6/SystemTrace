using System.Globalization;
using System.Xml.Linq;

namespace SystemTrace.Windows.Events;

/// <summary>
/// Extracts the payload fields from an event's XML. Modern providers name their fields
/// (&lt;Data Name="BugcheckCode"&gt;); classic providers such as Application Error leave
/// them unnamed, so those are keyed by position ("0", "1", ...).
/// </summary>
internal static class EventXml
{
    public static Dictionary<string, string> ParseData(string xml)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        var root = XElement.Parse(xml);

        var eventData = root.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
        if (eventData is not null)
        {
            var index = 0;
            foreach (var element in eventData.Elements().Where(e => e.Name.LocalName == "Data"))
            {
                var name = element.Attribute("Name")?.Value;
                data[string.IsNullOrEmpty(name) ? index.ToString(CultureInfo.InvariantCulture) : name] = element.Value;
                index++;
            }

            return data;
        }

        // Some providers use <UserData><SomeEvent><Field>value</Field>...</SomeEvent></UserData>.
        var userData = root.Elements().FirstOrDefault(e => e.Name.LocalName == "UserData")?.Elements().FirstOrDefault();
        if (userData is not null)
        {
            foreach (var element in userData.Elements())
            {
                data[element.Name.LocalName] = element.Value;
            }
        }

        return data;
    }
}
