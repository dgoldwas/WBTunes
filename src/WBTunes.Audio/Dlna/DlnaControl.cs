using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using WBTunes.Core;

namespace WBTunes.Audio.Dlna;

/// <summary>A UPnP action failure, sent back as a SOAP fault with this error code.</summary>
public sealed class UpnpException(int code, string description) : Exception(description)
{
    public int Code { get; } = code;
    public const int InvalidAction = 401, InvalidArgs = 402, ActionFailed = 501, NoSuchObject = 701, InvalidConnection = 706;
}

/// <summary>SOAP actions of the ContentDirectory, ConnectionManager and X_MS_MediaReceiverRegistrar services.</summary>
static class DlnaControl
{
    /// <summary>Most clients ask for 0 (everything) or a few hundred; a reply is held to this many objects so it stays a sensible size.</summary>
    public const int MaxBrowseCount = 500;

    /// <summary>The action and its arguments from a SOAP request. The action comes from SOAPACTION, or from the body when that is missing.</summary>
    public static (string Action, Dictionary<string, string> Arguments) Parse(string body, string? soapAction)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true };
        XDocument document;
        try { using var reader = XmlReader.Create(new StringReader(body), settings); document = XDocument.Load(reader); }
        catch (XmlException ex) { throw new UpnpException(UpnpException.InvalidArgs, "The request isn't valid XML: " + ex.Message); }
        // Envelope → Body → the action → its arguments
        var element = document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Body")?.Elements().FirstOrDefault();
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var argument in element?.Elements() ?? Enumerable.Empty<XElement>()) arguments[argument.Name.LocalName] = argument.Value;
        var action = element?.Name.LocalName;
        var named = soapAction?.Trim().Trim('"') is { } header && header.LastIndexOf('#') is var hash and >= 0 ? header[(hash + 1)..] : null;
        return (named is { Length: > 0 } ? named : action ?? throw new UpnpException(UpnpException.InvalidAction, "No action was given."), arguments);
    }

    public static string Envelope(string serviceType, string action, IEnumerable<(string Name, string Value)> results)
    {
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>")
            .Append($"<u:{action}Response xmlns:u=\"{serviceType}\">");
        foreach (var (name, value) in results) xml.Append('<').Append(name).Append('>').Append(DidlWriter.Escape(value)).Append("</").Append(name).Append('>');
        return xml.Append($"</u:{action}Response></s:Body></s:Envelope>").ToString();
    }

    public static string Fault(int code, string description) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><s:Fault>" +
        "<faultcode>s:Client</faultcode><faultstring>UPnPError</faultstring><detail><UPnPError xmlns=\"urn:schemas-upnp-org:control-1-0\">" +
        $"<errorCode>{code.ToString(CultureInfo.InvariantCulture)}</errorCode><errorDescription>{DidlWriter.Escape(description)}</errorDescription></UPnPError></detail></s:Fault></s:Body></s:Envelope>";

    public static IReadOnlyList<(string, string)> ContentDirectory(DlnaCatalog catalog, string action, IReadOnlyDictionary<string, string> arguments, string baseUrl)
    {
        switch (action)
        {
            case "Browse":
            {
                var id = Argument(arguments, "ObjectID");
                var flag = Argument(arguments, "BrowseFlag");
                var start = Count(arguments, "StartingIndex");
                var requested = Count(arguments, "RequestedCount");
                var count = requested == 0 ? MaxBrowseCount : Math.Min(requested, MaxBrowseCount);
                DlnaPage page;
                try
                {
                    page = flag switch
                    {
                        "BrowseMetadata" => start == 0 ? catalog.BrowseMetadata(id) : throw new UpnpException(UpnpException.InvalidArgs, "BrowseMetadata takes StartingIndex 0."),
                        "BrowseDirectChildren" => catalog.BrowseChildren(id, start, count),
                        _ => throw new UpnpException(UpnpException.InvalidArgs, $"Unknown BrowseFlag {flag}.")
                    };
                }
                catch (DlnaNoSuchObjectException) { throw new UpnpException(UpnpException.NoSuchObject, "No such object"); }
                return new[]
                {
                    ("Result", DidlWriter.Write(page.Objects, baseUrl)),
                    ("NumberReturned", page.Objects.Count.ToString(CultureInfo.InvariantCulture)),
                    ("TotalMatches", page.TotalMatches.ToString(CultureInfo.InvariantCulture)),
                    ("UpdateID", page.UpdateId.ToString(CultureInfo.InvariantCulture)),
                };
            }
            case "GetSearchCapabilities": return new[] { ("SearchCaps", "") };
            case "GetSortCapabilities": return new[] { ("SortCaps", "") };
            case "GetSystemUpdateID": return new[] { ("Id", catalog.UpdateId.ToString(CultureInfo.InvariantCulture)) };
            default: throw new UpnpException(UpnpException.InvalidAction, $"ContentDirectory has no action {action}.");
        }
    }

    public static IReadOnlyList<(string, string)> ConnectionManager(string action, IReadOnlyDictionary<string, string> arguments) => action switch
    {
        "GetProtocolInfo" => new[] { ("Source", DlnaFormats.SourceProtocolInfo()), ("Sink", "") },
        "GetCurrentConnectionIDs" => new[] { ("ConnectionIDs", "0") },
        "GetCurrentConnectionInfo" => Argument(arguments, "ConnectionID").Trim() == "0"
            ? new[] { ("RcsID", "-1"), ("AVTransportID", "-1"), ("ProtocolInfo", ""), ("PeerConnectionManager", ""), ("PeerConnectionID", "-1"), ("Direction", "Output"), ("Status", "OK") }
            : throw new UpnpException(UpnpException.InvalidConnection, "Invalid connection reference"),
        _ => throw new UpnpException(UpnpException.InvalidAction, $"ConnectionManager has no action {action}.")
    };

    /// <summary>Windows Media Player and Xbox ask this before browsing; every device is allowed, as everything on the local network is.</summary>
    public static IReadOnlyList<(string, string)> Registrar(string action, IReadOnlyDictionary<string, string> arguments) => action switch
    {
        "IsAuthorized" or "IsValidated" => new[] { ("Result", "1") },
        "RegisterDevice" => new[] { ("RegistrationRespMsg", "") },
        _ => throw new UpnpException(UpnpException.InvalidAction, $"X_MS_MediaReceiverRegistrar has no action {action}.")
    };

    static string Argument(IReadOnlyDictionary<string, string> arguments, string name) =>
        arguments.TryGetValue(name, out var value) ? value : throw new UpnpException(UpnpException.InvalidArgs, $"{name} is missing.");

    static int Count(IReadOnlyDictionary<string, string> arguments, string name) =>
        uint.TryParse(Argument(arguments, name).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? (int)Math.Min(value, int.MaxValue)
            : throw new UpnpException(UpnpException.InvalidArgs, $"{name} isn't a number.");
}
